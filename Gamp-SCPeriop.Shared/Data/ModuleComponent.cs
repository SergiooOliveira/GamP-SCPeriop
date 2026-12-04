using GamP_SCPeriop.Shared.Enum;
using System.ComponentModel.DataAnnotations.Schema;

namespace GamP_SCPeriop.Shared.Data
{
    public class ModuleComponent
    {
        public int Id { get; set; }
        public string Title { get; set; } = string.Empty;
        public int ModuleId { get; set; }
        public string? Description { get; set; }
        public string? PdfFilePath { get; set; }
        public ModuleStage Stage { get; set; }
        public float Weight { get; set; } = 1;
        public bool IsFromTemplate { get; set; }

        // Who added it to a student's copy (null = came from the pathway/template)
        public int? CreatedById { get; set; }

        // In a student's copy: the pathway component it was cloned from (null for items added later, and for old copies)
        public int? OriginalComponentId { get; set; }
        public int OrderIndex { get; set; } = 0;
        public int? ParentComponentId { get; set; }
        public ModuleComponent? ParentComponent { get; set; }
        public List<ModuleComponent> SubComponents { get; set; } = new();

        [NotMapped]
        public ComponentStatus Status { get; set; } = ComponentStatus.Pending;

        // Filled in by the evaluation endpoints: when this grade was given, and whether the stage's
        // evaluation period (its end date) is over, which makes the grade final
        [NotMapped]
        public DateTime? EvaluatedAt { get; set; }

        [NotMapped]
        public bool IsGradeLocked { get; set; }

        public Module? Module { get; set; }

    }
}
