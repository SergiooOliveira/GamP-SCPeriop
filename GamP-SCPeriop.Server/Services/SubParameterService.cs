using GamP_SCPeriop.Server.Data;
using GamP_SCPeriop.Shared.Data;
using GamP_SCPeriop.Shared.Enum;
using Microsoft.EntityFrameworkCore;

namespace GamP_SCPeriop.Server.Services
{
    /// <summary>
    /// Lets whoever grades a student (their supervisor, or Support) break one of that student's items into
    /// smaller steps, e.g. "Tirar sangue" -> "Escolher o cateter correto". Only that student's copy changes.
    /// These are descriptive sub-parameters (weight 0): guidance only, never graded, so the item keeps its own grade.
    /// Graded sub-parameters are the teacher's, in the pathway builder.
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
                Weight = 0 // descriptive
            };
            _context.ModuleComponents.Add(child);
            await _context.SaveChangesAsync();
            return (child, null);
        }

        /// <returns>An error message for the user, or null when it worked</returns>
        public async Task<string?> RemoveAsync(int enrollmentId, int componentId, DateTime today)
        {
            var component = await FindInEnrollmentAsync(enrollmentId, componentId);
            if (component == null) return "Este item não pertence a este percurso.";
            if (component.ParentComponentId == null || component.IsFromTemplate || component.Weight > 0)
                return "Só pode remover sub-parâmetros descritivos acrescentados a este estudante.";
            if (await IsStageClosedAsync(component, today)) return StageClosedMessage;

            _context.ComponentEvaluations.RemoveRange(
                await _context.ComponentEvaluations.Where(ce => ce.ModuleComponentId == componentId).ToListAsync());
            _context.ModuleComponents.Remove(component);
            await _context.SaveChangesAsync();
            return null;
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
    }
}
