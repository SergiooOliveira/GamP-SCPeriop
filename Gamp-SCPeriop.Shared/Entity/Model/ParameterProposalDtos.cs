using GamP_SCPeriop.Shared.Data;
using GamP_SCPeriop.Shared.Enum;
using System.ComponentModel.DataAnnotations;

namespace GamP_SCPeriop.Shared.Entity.Model
{
    public class ParameterProposalCreateDto
    {
        public int EnrollmentId { get; set; }
        public int ModuleId { get; set; }
        public ModuleStage Stage { get; set; }

        [MaxLength(ParameterProposal.MaxTitleLength)]
        public string Title { get; set; } = string.Empty;

        [MaxLength(ParameterProposal.MaxTextLength)]
        public string? Reason { get; set; }
    }

    /// <summary>
    /// Teacher forwarding or anyone rejecting: an optional note
    /// </summary>
    public class ParameterProposalNoteDto
    {
        [MaxLength(ParameterProposal.MaxTextLength)]
        public string? Note { get; set; }
    }

    /// <summary>
    /// Support adding the parameter to a template module (title may be reworded)
    /// </summary>
    public class ParameterProposalAcceptDto
    {
        public int ModuleTemplateId { get; set; }

        [MaxLength(ParameterProposal.MaxTitleLength)]
        public string? Title { get; set; }
    }

    public class ParameterProposalDto
    {
        public int Id { get; set; }
        public int EnrollmentId { get; set; }
        public string StudentName { get; set; } = string.Empty;
        public string PathwayTitle { get; set; } = string.Empty;
        public string ModuleTitle { get; set; } = string.Empty;
        public ModuleStage Stage { get; set; }
        public string Title { get; set; } = string.Empty;
        public string? Reason { get; set; }
        public string ProposedByName { get; set; } = string.Empty;
        public ParameterProposalStatus Status { get; set; }
        public string? TeacherNote { get; set; }
        public string? DecisionNote { get; set; }
        public DateTime CreatedAt { get; set; }
    }

    /// <summary>
    /// A template module Support can add the parameter to
    /// </summary>
    public class TemplateModuleOptionDto
    {
        public int Id { get; set; }
        public string TemplateTitle { get; set; } = string.Empty;
        public string ModuleTitle { get; set; } = string.Empty;
    }
}
