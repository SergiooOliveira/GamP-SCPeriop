using GamP_SCPeriop.Shared.Enum;
using System.ComponentModel.DataAnnotations;

namespace GamP_SCPeriop.Shared.Data
{
    /// <summary>
    /// A supervisor proposes a new graded parameter for a module stage. The teacher rejects it or forwards it to
    /// Support, who adds it to a template: only pathways created from that template afterwards get it.
    /// </summary>
    public class ParameterProposal
    {
        public const int MaxTitleLength = 200;
        public const int MaxTextLength = 500;

        public int Id { get; set; }

        // Where the supervisor saw the need: one student's module copy
        public int EnrollmentId { get; set; }
        public Enrollment? Enrollment { get; set; }
        public int ModuleId { get; set; }
        public ModuleStage Stage { get; set; }

        [MaxLength(MaxTitleLength)]
        public string Title { get; set; } = string.Empty;

        [MaxLength(MaxTextLength)]
        public string? Reason { get; set; }

        public int ProposedById { get; set; }
        public ParameterProposalStatus Status { get; set; } = ParameterProposalStatus.Pending;

        [MaxLength(MaxTextLength)]
        public string? TeacherNote { get; set; }

        [MaxLength(MaxTextLength)]
        public string? DecisionNote { get; set; }

        public int? DecidedById { get; set; }
        public DateTime? DecidedAt { get; set; }
        public int? AddedComponentTemplateId { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }
}
