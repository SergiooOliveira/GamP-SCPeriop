using GamP_SCPeriop.Server.Data;
using GamP_SCPeriop.Shared.Data;
using GamP_SCPeriop.Shared.Enum;
using Microsoft.EntityFrameworkCore;

namespace GamP_SCPeriop.Server.Services
{
    /// <summary>
    /// Lets whoever grades a student (their supervisor, or Support) break one of that student's items into
    /// smaller steps, e.g. "Tirar sangue" -> "Escolher o cateter correto". Only that student's copy changes.
    /// Once an item has sub-parameters, the sub-parameters are graded instead of the item (EvaluationRules).
    /// The caller checks who may grade the enrollment; this class checks what may change.
    /// </summary>
    public class SubParameterService
    {
        public const int MaxTitleLength = 200;

        private readonly AppDbContext _context;

        public SubParameterService(AppDbContext context)
        {
            _context = context;
        }

        /// <returns>The new sub-parameter, or an error message for the user</returns>
        public async Task<(ModuleComponent? Created, string? Error)> AddAsync(int enrollmentId, int parentId, string? title, DateTime today)
        {
            title = title?.Trim();
            if (string.IsNullOrEmpty(title)) return (null, "Escreva o nome do sub-parâmetro.");
            if (title.Length > MaxTitleLength) return (null, $"O nome tem no máximo {MaxTitleLength} caracteres.");

            var parent = await FindInEnrollmentAsync(enrollmentId, parentId);
            if (parent == null) return (null, "Este item não pertence a este percurso.");
            if (parent.ParentComponentId != null) return (null, "Só os parâmetros principais podem ser divididos.");
            if (parent.Stage == ModuleStage.Teorica || parent.Weight <= 0) return (null, "Este item não é avaliado: não pode ser dividido.");
            if (await IsStageClosedAsync(parent, today)) return (null, StageClosedMessage);

            var siblings = await _context.ModuleComponents.Where(c => c.ParentComponentId == parentId).ToListAsync();
            var child = new ModuleComponent
            {
                ModuleId = parent.ModuleId,
                Title = title,
                Stage = parent.Stage,
                ParentComponentId = parent.Id,
                IsFromTemplate = false,
                OrderIndex = siblings.Count == 0 ? 0 : siblings.Max(s => s.OrderIndex) + 1,
                Weight = 1
            };
            _context.ModuleComponents.Add(child);
            SplitWeights(siblings.Where(s => s.Weight > 0).Append(child).ToList());
            await _context.SaveChangesAsync();

            await RecalculateProgressAsync(enrollmentId); // the item's own grade stops counting, its sub-parameters start
            return (child, null);
        }

        /// <returns>An error message for the user, or null when it worked</returns>
        public async Task<string?> RemoveAsync(int enrollmentId, int componentId, DateTime today)
        {
            var component = await FindInEnrollmentAsync(enrollmentId, componentId);
            if (component == null) return "Este item não pertence a este percurso.";
            if (component.ParentComponentId == null || component.IsFromTemplate)
                return "Só pode remover sub-parâmetros acrescentados a este estudante.";
            if (await IsStageClosedAsync(component, today)) return StageClosedMessage;

            _context.ComponentEvaluations.RemoveRange(
                await _context.ComponentEvaluations.Where(ce => ce.ModuleComponentId == componentId).ToListAsync());
            _context.ModuleComponents.Remove(component);

            var siblings = await _context.ModuleComponents
                .Where(c => c.ParentComponentId == component.ParentComponentId && c.Id != componentId)
                .ToListAsync();
            SplitWeights(siblings.Where(s => s.Weight > 0).ToList());
            await _context.SaveChangesAsync();

            await RecalculateProgressAsync(enrollmentId);
            return null;
        }

        /// <summary>
        /// Sub-parameter weights add up to 100% inside their item (as the builder requires): split it evenly,
        /// any rounding left over goes to the first
        /// </summary>
        public static void SplitWeights(List<ModuleComponent> graded)
        {
            if (graded.Count == 0) return;

            var each = (float)Math.Round(100.0 / graded.Count, 2);
            foreach (var c in graded) c.Weight = each;
            graded[0].Weight = (float)Math.Round(100 - each * (graded.Count - 1), 2);
        }

        private const string StageClosedMessage = "O período de avaliação desta fase já terminou: já não é possível alterar os parâmetros.";

        private Task<ModuleComponent?> FindInEnrollmentAsync(int enrollmentId, int componentId) =>
            _context.EnrollmentModules
                .Where(em => em.EnrollmentId == enrollmentId)
                .SelectMany(em => em.Module!.Components)
                .FirstOrDefaultAsync(c => c.Id == componentId);

        private async Task<bool> IsStageClosedAsync(ModuleComponent component, DateTime today)
        {
            var endDate = await _context.ModuleStageTimelines
                .Where(t => t.ModuleId == component.ModuleId && t.Stage == component.Stage)
                .Select(t => t.EndDate)
                .FirstOrDefaultAsync();
            return EvaluationWindow.HasEnded(endDate, today);
        }

        private async Task RecalculateProgressAsync(int enrollmentId)
        {
            await EvaluationRules.RecalculateEnrollmentProgressAsync(_context, enrollmentId);
            await _context.SaveChangesAsync();
        }
    }
}
