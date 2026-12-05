using GamP_SCPeriop.Server.Data;
using GamP_SCPeriop.Shared.Data;
using GamP_SCPeriop.Shared.Entity.Model;
using GamP_SCPeriop.Shared.Enum;
using Microsoft.EntityFrameworkCore;
using System.Globalization;

namespace GamP_SCPeriop.Server.Services
{
    /// <summary>
    /// Who is editing, as resolved by the controller (Support, Teacher or Supervisor)
    /// </summary>
    public record Editor(int UserId, UserRole Role)
    {
        public bool IsSupervisor => Role == UserRole.Supervisor;
    }

    /// <summary>
    /// Edits one student's copy of a module as a tree. Supervisors may only add descriptive items (weight 0) and remove
    /// the ones they added, never in a stage that has ended; teachers and Support may change anything, as long as the
    /// graded weights of each stage (and of each group's sub-items) total 100%. Only this student's copy changes.
    /// </summary>
    public class ModuleEditService
    {
        public const string NotDescriptive = "Os supervisores só podem acrescentar itens descritivos.";
        public const string NotOwn = "Só pode remover os itens que acrescentou.";
        public const string OnlyTeacher = "Só o professor pode alterar ou remover este item.";
        public const string EmptyTitle = "Escreva um nome para todos os itens.";
        public const int MaxTitleLength = 200;

        private static readonly ModuleStage[] SupervisorStages =
            { ModuleStage.ObservacaoPassiva, ModuleStage.ObservacaoParticipada, ModuleStage.PraticaAssistida, ModuleStage.PraticaSupervisionada };
        private static readonly ModuleStage[] AllStages = new[] { ModuleStage.Teorica }.Concat(SupervisorStages).ToArray();
        private static readonly CultureInfo Portuguese = CultureInfo.GetCultureInfo("pt-PT");

        private readonly AppDbContext _context;

        public ModuleEditService(AppDbContext context)
        {
            _context = context;
        }

        /// <returns>The student's module as a tree for this editor, or null if the module is not in the enrollment</returns>
        public async Task<ModuleTreeDto?> LoadAsync(int enrollmentId, int moduleId, Editor editor, DateTime today)
        {
            var module = await LoadModuleAsync(enrollmentId, moduleId);
            return module == null ? null : BuildTree(module, editor, today);
        }

        /// <returns>An error message for the user, or null when saved</returns>
        public async Task<string?> SaveAsync(int enrollmentId, int moduleId, ModuleTreeDto edited, Editor editor, DateTime today)
        {
            var module = await LoadModuleAsync(enrollmentId, moduleId);
            if (module == null) return "Este módulo não pertence a este percurso.";

            var existing = module.Components.ToDictionary(c => c.Id);
            var allowed = editor.IsSupervisor ? SupervisorStages : AllStages;
            var stages = edited.Stages.Where(s => allowed.Contains(s.Stage)).ToList(); // supervisors never touch Teórica
            var sentStages = stages.Select(s => s.Stage).ToHashSet();
            var seen = new HashSet<int>();

            // 1. Check everything before changing anything
            foreach (var stage in stages)
            {
                var ended = EvaluationWindow.HasEnded(EndOf(module, stage.Stage), today);
                foreach (var item in stage.Items)
                {
                    var error = Check(item, null, stage.Stage, ended, depth: 1);
                    if (error != null) return error;
                }
            }

            var removed = existing.Values.Where(c => sentStages.Contains(c.Stage) && !seen.Contains(c.Id)).ToList();
            if (editor.IsSupervisor)
            {
                foreach (var c in removed)
                {
                    if (c.CreatedById != editor.UserId) return NotOwn;
                    if (EvaluationWindow.HasEnded(EndOf(module, c.Stage), today)) return StageEnded(c.Stage);
                }
            }
            else
            {
                // a stage that came off 100% only blocks the save when this save changes its weights
                foreach (var stage in stages.Where(s => WeightsChanged(s, existing, removed)))
                {
                    var error = CheckWeights(stage);
                    if (error != null) return error;
                }
            }

            // 2. Apply
            if (!editor.IsSupervisor)
            {
                if (!string.IsNullOrWhiteSpace(edited.Title)) module.Title = edited.Title.Trim();
                module.Weight = Round(edited.Weight);
            }

            if (removed.Any())
            {
                var removedIds = removed.Select(c => c.Id).ToList();
                _context.ComponentEvaluations.RemoveRange(
                    await _context.ComponentEvaluations.Where(ce => removedIds.Contains(ce.ModuleComponentId)).ToListAsync());
                _context.ModuleComponents.RemoveRange(removed.OrderByDescending(c => c.ParentComponentId.HasValue));
            }

            foreach (var stage in stages)
                Apply(stage.Items, null, stage.Stage);

            await _context.SaveChangesAsync();
            await EvaluationRules.RecalculateEnrollmentProgressAsync(_context, enrollmentId);
            await _context.SaveChangesAsync();
            return null;

            string? Check(ItemTreeDto item, int? parentId, ModuleStage stage, bool ended, int depth)
            {
                var title = item.Title?.Trim();
                if (string.IsNullOrEmpty(title)) return EmptyTitle;
                if (title.Length > MaxTitleLength) return $"Os nomes têm no máximo {MaxTitleLength} caracteres.";
                if (depth > 2 && item.Children.Any()) return "Os sub-parâmetros não podem ter sub-parâmetros.";

                if (item.Id is int id)
                {
                    if (!existing.TryGetValue(id, out var c) || c.Stage != stage) return "Este item não pertence a este módulo.";
                    seen.Add(id);

                    if (editor.IsSupervisor)
                    {
                        var own = c.CreatedById == editor.UserId;
                        var changed = c.Title != title || Math.Abs(c.Weight - item.Weight) > 0.001f || c.ParentComponentId != parentId;
                        if (changed && !own) return OnlyTeacher;
                        if (changed && ended) return StageEnded(stage);
                        if (own && item.Weight != 0) return NotDescriptive;
                    }
                }
                else if (editor.IsSupervisor)
                {
                    if (item.Weight != 0) return NotDescriptive;
                    if (ended) return StageEnded(stage);
                }

                foreach (var child in item.Children)
                {
                    var error = Check(child, item.Id, stage, ended, depth + 1);
                    if (error != null) return error;
                }
                return null;
            }

            void Apply(List<ItemTreeDto> items, ModuleComponent? parent, ModuleStage stage)
            {
                for (int i = 0; i < items.Count; i++)
                {
                    var item = items[i];
                    var isNew = item.Id == null;
                    var c = isNew
                        ? new ModuleComponent { ModuleId = module.Id, Stage = stage, IsFromTemplate = false, CreatedById = editor.UserId }
                        : existing[item.Id!.Value];
                    if (isNew) _context.ModuleComponents.Add(c);

                    if (isNew || !editor.IsSupervisor || c.CreatedById == editor.UserId)
                    {
                        c.Title = item.Title.Trim();
                        c.Weight = editor.IsSupervisor ? 0 : Round(item.Weight);
                    }
                    c.OrderIndex = i;
                    c.ParentComponent = parent;
                    if (parent == null) c.ParentComponentId = null;

                    Apply(item.Children, c, stage);
                }
            }
        }

        private static bool WeightsChanged(StageTreeDto stage, IReadOnlyDictionary<int, ModuleComponent> existing, IEnumerable<ModuleComponent> removed)
        {
            IEnumerable<ItemTreeDto> All(IEnumerable<ItemTreeDto> items) => items.SelectMany(i => new[] { i }.Concat(All(i.Children)));
            return removed.Any(c => c.Stage == stage.Stage && c.Weight > 0)
                || All(stage.Items).Any(i => i.Id is int id && existing.TryGetValue(id, out var c) ? Math.Abs(c.Weight - i.Weight) > 0.001f : i.Weight > 0);
        }

        /// <summary>Graded main items of a stage, and graded sub-items of each group, must total 100% (descriptive items never count)</summary>
        public static string? CheckWeights(StageTreeDto stage)
        {
            var graded = stage.Items.Where(i => i.Weight > 0).ToList();
            if (graded.Any() && !IsHundred(graded.Sum(i => i.Weight)))
                return $"Os pesos de \"{stage.Stage.DisplayName()}\" têm de somar 100% (estão em {Format(graded.Sum(i => i.Weight))}%).";

            foreach (var item in stage.Items)
            {
                var children = item.Children.Where(c => c.Weight > 0).ToList();
                if (children.Any() && !IsHundred(children.Sum(c => c.Weight)))
                    return $"Os sub-parâmetros de \"{item.Title.Trim()}\" têm de somar 100% (estão em {Format(children.Sum(c => c.Weight))}%).";
            }
            return null;
        }

        private static ModuleTreeDto BuildTree(Module module, Editor editor, DateTime today)
        {
            var components = module.Components;
            var stages = editor.IsSupervisor ? SupervisorStages : AllStages;

            return new ModuleTreeDto
            {
                ModuleId = module.Id,
                Title = module.Title,
                Weight = module.Weight,
                Stages = stages.Select(stage =>
                {
                    var locked = editor.IsSupervisor && EvaluationWindow.HasEnded(EndOf(module, stage), today);
                    return new StageTreeDto
                    {
                        Stage = stage,
                        Locked = locked,
                        Items = ChildrenOf(null, stage).Select(c => ToItem(c, locked)).ToList()
                    };
                }).ToList()
            };

            IEnumerable<ModuleComponent> ChildrenOf(int? parentId, ModuleStage stage) => components
                .Where(c => c.ParentComponentId == parentId && (parentId != null || c.Stage == stage))
                .OrderBy(c => c.OrderIndex).ThenBy(c => c.Id);

            ItemTreeDto ToItem(ModuleComponent c, bool stageLocked)
            {
                var own = c.CreatedById == editor.UserId;
                return new ItemTreeDto
                {
                    Id = c.Id,
                    Title = c.Title,
                    Weight = c.Weight,
                    Locked = editor.IsSupervisor && (!own || stageLocked),
                    CanRemove = !editor.IsSupervisor || (own && !stageLocked),
                    Children = ChildrenOf(c.Id, c.Stage).Select(child => ToItem(child, stageLocked)).ToList()
                };
            }
        }

        private async Task<Module?> LoadModuleAsync(int enrollmentId, int moduleId)
        {
            var inEnrollment = await _context.EnrollmentModules.AnyAsync(em => em.EnrollmentId == enrollmentId && em.ModuleId == moduleId);
            if (!inEnrollment) return null;

            return await _context.Modules
                .Include(m => m.Components)
                .Include(m => m.StageTimelines)
                .FirstOrDefaultAsync(m => m.Id == moduleId);
        }

        private static DateTime? EndOf(Module module, ModuleStage stage) =>
            module.StageTimelines?.FirstOrDefault(t => t.Stage == stage)?.EndDate;

        private static string StageEnded(ModuleStage stage) => $"A fase \"{stage.DisplayName()}\" já terminou: não pode ser alterada.";
        private static bool IsHundred(float sum) => Math.Abs(sum - 100f) <= 0.01f;
        private static float Round(float value) => (float)Math.Round(value, 2);
        private static string Format(float value) => Math.Round(value, 2).ToString("0.##", Portuguese);
    }
}
