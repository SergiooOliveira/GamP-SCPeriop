using GamP_SCPeriop.Server.Data;
using GamP_SCPeriop.Server.Services;
using GamP_SCPeriop.Shared.Data;
using GamP_SCPeriop.Shared.Entity.Model;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GamP_SCPeriop.Server.Controllers
{
    /// <summary>
    /// Reviewing module proposals: the teacher of the pathway sends them on or rejects them; Support merges them into templates
    /// </summary>
    [Route("api/[controller]")]
    [ApiController]
    [Authorize(Roles = Roles.TeacherOrSupport)]
    public class ModuleProposalController : ControllerBase
    {
        private readonly AppDbContext _context;
        private readonly AccessService _access;
        private readonly ModuleProposalService _proposals;
        private readonly TemplateMergeService _merge;

        public ModuleProposalController(AppDbContext context, AccessService access, ModuleProposalService proposals, TemplateMergeService merge)
        {
            _context = context;
            _access = access;
            _proposals = proposals;
            _merge = merge;
        }

        /// <summary>
        /// Waiting for a teacher (own pathways; Support: all)
        /// </summary>
        [HttpGet("with-teacher")]
        public async Task<ActionResult<List<ModuleProposalDto>>> WithTeacher()
        {
            var userId = User.GetUserId();
            var isSupport = User.IsSupport();
            return Ok(await _proposals.ListAsync(_context.ModuleProposals
                .Where(p => p.Status == ProposalStatus.WithTeacher)
                .Where(p => isSupport || p.Enrollment!.Pathway!.ProfessorId == userId)));
        }

        [HttpGet("with-support")]
        [Authorize(Roles = Roles.Support)]
        public async Task<ActionResult<List<ModuleProposalDto>>> WithSupport() =>
            Ok(await _proposals.ListAsync(_context.ModuleProposals.Where(p => p.Status == ProposalStatus.WithSupport)));

        [HttpGet("{id}")]
        public async Task<ActionResult<ModuleProposalDetailDto>> Get(int id)
        {
            var enrollmentId = await EnrollmentOfAsync(id);
            if (enrollmentId == null) return NotFound();
            if (!await _access.CanManageEnrollmentAsync(User, enrollmentId.Value)) return Forbid();
            return Ok(await _proposals.GetAsync(id));
        }

        [HttpPut("{id}/forward")]
        public async Task<IActionResult> Forward(int id, ProposalNoteDto dto)
        {
            var enrollmentId = await EnrollmentOfAsync(id);
            if (enrollmentId == null) return NotFound();
            if (!await _access.CanManageEnrollmentAsync(User, enrollmentId.Value)) return Forbid();

            var error = await _proposals.ForwardAsync(id, dto.Note, User.GetUserId());
            return error == null ? NoContent() : BadRequest(error);
        }

        /// <summary>
        /// The teacher rejects what is still with them; once with Support, only Support decides
        /// </summary>
        [HttpPut("{id}/reject")]
        public async Task<IActionResult> Reject(int id, ProposalNoteDto dto)
        {
            var proposal = await _context.ModuleProposals.Where(p => p.Id == id).Select(p => new { p.EnrollmentId, p.Status }).FirstOrDefaultAsync();
            if (proposal == null) return NotFound();

            var allowed = proposal.Status == ProposalStatus.WithSupport
                ? User.IsSupport()
                : await _access.CanManageEnrollmentAsync(User, proposal.EnrollmentId);
            if (!allowed) return Forbid();

            var error = await _proposals.RejectAsync(id, dto.Note, User.GetUserId());
            return error == null ? NoContent() : BadRequest(error);
        }

        [HttpGet("template-modules")]
        [Authorize(Roles = Roles.Support)]
        public async Task<ActionResult<List<TemplateModuleOptionDto>>> TemplateModules() => Ok(await _merge.OptionsAsync());

        [HttpGet("merge/{moduleTemplateId}")]
        [Authorize(Roles = Roles.Support)]
        public async Task<ActionResult<TemplateMergeDto>> GetMerge(int moduleTemplateId)
        {
            var merge = await _merge.LoadAsync(moduleTemplateId);
            return merge == null ? NotFound() : Ok(merge);
        }

        [HttpPut("merge/{moduleTemplateId}")]
        [Authorize(Roles = Roles.Support)]
        public async Task<IActionResult> SaveMerge(int moduleTemplateId, TemplateMergeRequestDto request)
        {
            var error = await _merge.SaveAsync(moduleTemplateId, request, User.GetUserId());
            return error == null ? NoContent() : BadRequest(error);
        }

        private Task<int?> EnrollmentOfAsync(int proposalId) =>
            _context.ModuleProposals.Where(p => p.Id == proposalId).Select(p => (int?)p.EnrollmentId).FirstOrDefaultAsync();
    }
}
