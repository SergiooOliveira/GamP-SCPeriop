using GamP_SCPeriop.Shared.Enum;
using System.ComponentModel.DataAnnotations;

namespace GamP_SCPeriop.Shared.Data
{
    public enum ProposalStatus { WithTeacher = 0, WithSupport = 1, Closed = 2, Rejected = 3 }

    /// <summary>
    /// A student's module, as edited by a supervisor or teacher, proposed as a permanent change for future pathways.
    /// It only travels up: Supervisor → Professor → Suporte. Suporte merges its changes into a template.
    /// </summary>
    public class ModuleProposal
    {
        public const int MaxTitleLength = 200;
        public const int MaxNoteLength = 500;

        public int Id { get; set; }

        public int EnrollmentId { get; set; }
        public Enrollment? Enrollment { get; set; }
        public int ModuleId { get; set; }

        [MaxLength(MaxTitleLength)]
        public string ModuleTitle { get; set; } = string.Empty;

        public int ProposedById { get; set; }
        public UserRole ProposerRole { get; set; }
        public ProposalStatus Status { get; set; }

        // The whole module with change markers (ModuleTreeDto as JSON)
        public string SnapshotJson { get; set; } = string.Empty;

        [MaxLength(MaxNoteLength)]
        public string? TeacherNote { get; set; }

        [MaxLength(MaxNoteLength)]
        public string? DecisionNote { get; set; }

        public int? DecidedById { get; set; }
        public DateTime? DecidedAt { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }
}
