using GamP_SCPeriop.Server.Data;
using GamP_SCPeriop.Shared.Data;
using GamP_SCPeriop.Shared.Data.Template;
using GamP_SCPeriop.Shared.Entity.Model;
using GamP_SCPeriop.Shared.Enum;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace GamP_SCPeriop.Server.Services
{
    /// <summary>
    /// Support merges every proposal waiting for a module into one template module: the merged module comes as a tree
    /// (composed on the merge page), and each proposed change is accepted or discarded on its own. A proposal is closed
    /// once all its changes are decided. Existing pathways never change; pathways created from the template afterwards do.
    /// </summary>
    public class TemplateMergeService
    {
        private static readonly ModuleStage[] Stages =
            { ModuleStage.Teorica, ModuleStage.ObservacaoPassiva, ModuleStage.ObservacaoParticipada, ModuleStage.PraticaAssistida, ModuleStage.PraticaSupervisionada };

        private readonly AppDbContext _context;
        private readonly ModuleProposalService _proposals;

        public TemplateMergeService(AppDbContext context)
        {
            _context = context;
            _proposals = new ModuleProposalService(context);
        }

        /// <summary>
        /// Every template module, for choosing where proposals go
        /// </summary>
        public Task<List<TemplateModuleOptionDto>> OptionsAsync() => _context.ModuleTemplates
            .OrderBy(m => m.PathwayTemplate!.Title).ThenBy(m => m.OrderIndex)
            .Select(m => new TemplateModuleOptionDto { Id = m.Id, TemplateTitle = m.PathwayTemplate!.Title, ModuleTitle = m.Title })
            .ToListAsync();

        public async Task<TemplateMergeDto?> LoadAsync(int moduleTemplateId)
        {
            var module = await _context.ModuleTemplates
                .Include(m => m.ComponentTemplates)
                .Include(m => m.PathwayTemplate)
                .FirstOrDefaultAsync(m => m.Id == moduleTemplateId);
            if (module == null) return null;

            var title = module.Title.ToLower();
            return new TemplateMergeDto
            {
                ModuleTemplateId = module.Id,
                TemplateTitle = module.PathwayTemplate?.Title ?? string.Empty,
                Template = ToTree(module),
                Proposals = await _proposals.DetailsAsync(_context.ModuleProposals
                    .Where(p => p.Status == ProposalStatus.WithSupport && p.ModuleTitle.ToLower() == title)
                    // same name in another template: not this one (pathways created before the label match by name)
                    .Where(p => p.Enrollment!.Pathway!.PathwayTemplateId == null || p.Enrollment.Pathway.PathwayTemplateId == module.PathwayTemplateId))
            };
        }

        /// <returns>An error message for the user, or null when saved</returns>
        public async Task<string?> SaveAsync(int moduleTemplateId, TemplateMergeRequestDto request, int supportId)
        {
            var module = await _context.ModuleTemplates
                .Include(m => m.ComponentTemplates)
                .FirstOrDefaultAsync(m => m.Id == moduleTemplateId);
            if (module == null) return "Módulo do molde não encontrado.";

            var existing = module.ComponentTemplates.ToDictionary(c => c.Id);
            var seen = new HashSet<int>();
            foreach (var stage in request.Template.Stages)
            {
                if (Flatten(stage.Items).Any(i => string.IsNullOrWhiteSpace(i.Title))) return ModuleEditService.EmptyTitle;
                if (Flatten(stage.Items).Any(i => i.Id is int id && !existing.ContainsKey(id))) return "Este item não pertence a este módulo.";
                var error = ModuleEditService.CheckWeights(stage);
                if (error != null) return error;
                foreach (var item in Flatten(stage.Items)) if (item.Id is int id) seen.Add(id);
            }

            // 1. The template module becomes the merged tree
            var sentStages = request.Template.Stages.Select(s => s.Stage).ToHashSet();
            var removed = module.ComponentTemplates.Where(c => sentStages.Contains(c.Stage) && !seen.Contains(c.Id)).ToList();
            _context.ComponentTemplates.RemoveRange(removed.OrderByDescending(c => c.ParentComponentTemplateId.HasValue));
            foreach (var stage in request.Template.Stages)
                Apply(stage.Items, null, stage.Stage);

            // 2. The decisions on each proposal
            foreach (var group in request.Decisions.GroupBy(d => d.ProposalId))
            {
                var proposal = await _context.ModuleProposals.FirstOrDefaultAsync(p => p.Id == group.Key && p.Status == ProposalStatus.WithSupport);
                if (proposal == null) continue;

                var snapshot = JsonSerializer.Deserialize<ModuleTreeDto>(proposal.SnapshotJson) ?? new ModuleTreeDto();
                var changes = ModuleProposalService.ChangedItems(snapshot).ToList();
                foreach (var decision in group)
                {
                    var change = changes.FirstOrDefault(c => c.Key == decision.Key);
                    if (change != null) change.Decision = decision.Accepted ? ChangeDecision.Accepted : ChangeDecision.Discarded;
                }
                proposal.SnapshotJson = JsonSerializer.Serialize(snapshot);

                if (changes.All(c => c.Decision != ChangeDecision.Pending))
                    await CloseAsync(proposal, changes, supportId);
            }

            await _context.SaveChangesAsync();
            return null;

            void Apply(List<ItemTreeDto> items, ComponentTemplate? parent, ModuleStage stage)
            {
                for (int i = 0; i < items.Count; i++)
                {
                    var item = items[i];
                    var c = item.Id is int id ? existing[id] : new ComponentTemplate { ModuleTemplateId = module.Id, Stage = stage };
                    if (item.Id == null) _context.ComponentTemplates.Add(c);

                    c.Title = item.Title.Trim();
                    c.Weight = (float)Math.Round(item.Weight, 2);
                    c.Stage = stage;
                    c.OrderIndex = i;
                    c.ParentComponentTemplate = parent;
                    if (parent == null) c.ParentComponentTemplateId = null;

                    Apply(item.Children, c, stage);
                }
            }
        }

        private async Task CloseAsync(ModuleProposal proposal, List<ItemTreeDto> changes, int supportId)
        {
            var added = changes.Where(c => c.Decision == ChangeDecision.Accepted).Select(c => c.Title).ToList();
            var discarded = changes.Where(c => c.Decision == ChangeDecision.Discarded).Select(c => c.Title).ToList();

            proposal.Status = added.Any() ? ProposalStatus.Closed : ProposalStatus.Rejected;
            proposal.DecidedById = supportId;
            proposal.DecidedAt = DateTime.UtcNow;

            var title = added.Any() ? "Proposta adicionada ao molde" : "Proposta recusada";
            var message = $"Alterações ao módulo \"{proposal.ModuleTitle}\"."
                + (added.Any() ? $" Adicionado: {string.Join(", ", added)}." : "")
                + (discarded.Any() ? $" Descartado: {string.Join(", ", discarded)}." : "")
                + (added.Any() ? " Os próximos percursos criados a partir do molde já incluem estas alterações." : "");

            _proposals.Notify(proposal.ProposedById, supportId, title, message);
            if (proposal.ProposerRole == UserRole.Supervisor)
            {
                var teacherId = await _context.Enrollments.Where(e => e.Id == proposal.EnrollmentId).Select(e => e.Pathway!.ProfessorId).SingleAsync();
                _proposals.Notify(teacherId, supportId, title, message);
            }
        }

        private static ModuleTreeDto ToTree(ModuleTemplate module)
        {
            var components = module.ComponentTemplates;
            return new ModuleTreeDto
            {
                ModuleId = module.Id,
                Title = module.Title,
                Weight = module.Weight,
                Stages = Stages.Select(stage => new StageTreeDto
                {
                    Stage = stage,
                    Items = ChildrenOf(null, stage).ToList()
                }).ToList()
            };

            IEnumerable<ItemTreeDto> ChildrenOf(int? parentId, ModuleStage stage) => components
                .Where(c => c.ParentComponentTemplateId == parentId && (parentId != null || c.Stage == stage))
                .OrderBy(c => c.OrderIndex).ThenBy(c => c.Id)
                .Select(c => new ItemTreeDto
                {
                    Id = c.Id,
                    Title = c.Title,
                    Weight = c.Weight,
                    CanRemove = true,
                    Children = ChildrenOf(c.Id, stage).ToList()
                });
        }

        private static IEnumerable<ItemTreeDto> Flatten(IEnumerable<ItemTreeDto> items) =>
            items.SelectMany(i => new[] { i }.Concat(Flatten(i.Children)));
    }
}
