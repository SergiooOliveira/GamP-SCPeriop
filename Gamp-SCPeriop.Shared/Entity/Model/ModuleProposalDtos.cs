using GamP_SCPeriop.Shared.Data;
using GamP_SCPeriop.Shared.Enum;
using System.ComponentModel.DataAnnotations;

namespace GamP_SCPeriop.Shared.Entity.Model
{
    public class ModuleProposalDto
    {
        public int Id { get; set; }
        public int EnrollmentId { get; set; }
        public string ModuleTitle { get; set; } = string.Empty;
        public string StudentName { get; set; } = string.Empty;
        public string PathwayTitle { get; set; } = string.Empty;
        public string ProposedByName { get; set; } = string.Empty;
        public UserRole ProposerRole { get; set; }
        public ProposalStatus Status { get; set; }
        public string? TeacherNote { get; set; }
        public int ChangeCount { get; set; }
        public DateTime CreatedAt { get; set; }
        public int? ModuleTemplateId { get; set; } // the template module it would go into, when the pathway knows its template
    }

    public class ModuleProposalDetailDto : ModuleProposalDto
    {
        public ModuleTreeDto Snapshot { get; set; } = new();
    }

    public class ProposalNoteDto
    {
        [MaxLength(ModuleProposal.MaxNoteLength)]
        public string? Note { get; set; }
    }

    public class ProposeResultDto
    {
        public string SentTo { get; set; } = string.Empty; // "professor" or "suporte"
    }

    /// <summary>
    /// A template module plus every proposal waiting for a module with the same name
    /// </summary>
    public class TemplateMergeDto
    {
        public int ModuleTemplateId { get; set; }
        public string TemplateTitle { get; set; } = string.Empty;
        public ModuleTreeDto Template { get; set; } = new();
        public List<ModuleProposalDetailDto> Proposals { get; set; } = new();
    }

    public class DecisionDto
    {
        public int ProposalId { get; set; }
        public string Key { get; set; } = string.Empty;
        public bool Accepted { get; set; }
    }

    public class TemplateMergeRequestDto
    {
        public ModuleTreeDto Template { get; set; } = new();
        public List<DecisionDto> Decisions { get; set; } = new();
    }

    public class TemplateModuleOptionDto
    {
        public int Id { get; set; }
        public string TemplateTitle { get; set; } = string.Empty;
        public string ModuleTitle { get; set; } = string.Empty;
    }
}
