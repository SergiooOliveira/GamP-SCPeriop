using GamP_SCPeriop.Server.Data;
using GamP_SCPeriop.Server.Services;
using GamP_SCPeriop.Shared.Entity.Model;
using GamP_SCPeriop.Shared.Enum;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GamP_SCPeriop.Server.Controllers
{
    /// <summary>
    /// Permanent parameters: the assigned supervisor proposes, the pathway's teacher rejects or forwards, Support adds it to a template
    /// </summary>
    [Route("api/[controller]")]
    [ApiController]
    [Authorize(Roles = Roles.Staff)]
    public class ParameterProposalController : ControllerBase
    {
        private readonly AppDbContext _context;
        private readonly AccessService _access;
        private readonly ParameterProposalService _proposals;

        public ParameterProposalController(AppDbContext context, AccessService access, ParameterProposalService proposals)
        {
            _context = context;
            _access = access;
            _proposals = proposals;
        }

        [HttpPost]
        public async Task<ActionResult<ParameterProposalDto>> Create(ParameterProposalCreateDto dto)
        {
            if (!await _access.CanGradeEnrollmentAsync(User, dto.EnrollmentId)) return Forbid();

            var (result, error) = await _proposals.CreateAsync(dto, User.GetUserId());
            return error == null ? Ok(result) : BadRequest(error);
        }

        /// <summary>
        /// Waiting for the teacher (own pathways; Support: all)
        /// </summary>
        [HttpGet("pending")]
        [Authorize(Roles = Roles.TeacherOrSupport)]
        public async Task<ActionResult<List<ParameterProposalDto>>> GetPending()
        {
            var userId = User.GetUserId();
            var isSupport = User.IsSupport();

            return Ok(await _proposals.ListAsync(_context.ParameterProposals
                .Where(p => p.Status == ParameterProposalStatus.Pending)
                .Where(p => isSupport || p.Enrollment!.Pathway!.ProfessorId == userId)));
        }

        /// <summary>
        /// Sent on by teachers, waiting for Support
        /// </summary>
        [HttpGet("forwarded")]
        [Authorize(Roles = Roles.Support)]
        public async Task<ActionResult<List<ParameterProposalDto>>> GetForwarded() =>
            Ok(await _proposals.ListAsync(_context.ParameterProposals.Where(p => p.Status == ParameterProposalStatus.Forwarded)));

        /// <summary>
        /// Every template module, for Support to choose where the parameter goes
        /// </summary>
        [HttpGet("template-modules")]
        [Authorize(Roles = Roles.Support)]
        public async Task<ActionResult<List<TemplateModuleOptionDto>>> GetTemplateModules() =>
            Ok(await _context.ModuleTemplates
                .OrderBy(m => m.PathwayTemplate!.Title).ThenBy(m => m.OrderIndex)
                .Select(m => new TemplateModuleOptionDto { Id = m.Id, TemplateTitle = m.PathwayTemplate!.Title, ModuleTitle = m.Title })
                .ToListAsync());

        [HttpPut("{id}/forward")]
        [Authorize(Roles = Roles.TeacherOrSupport)]
        public async Task<ActionResult<ParameterProposalDto>> Forward(int id, ParameterProposalNoteDto dto)
        {
            var enrollmentId = await EnrollmentOfAsync(id);
            if (enrollmentId == null) return NotFound();
            if (!await _access.CanManageEnrollmentAsync(User, enrollmentId.Value)) return Forbid();

            var (result, error) = await _proposals.ForwardAsync(id, dto.Note, User.GetUserId());
            return error == null ? Ok(result) : BadRequest(error);
        }

        /// <summary>
        /// The teacher rejects what is still with them; once forwarded, only Support decides
        /// </summary>
        [HttpPut("{id}/reject")]
        [Authorize(Roles = Roles.TeacherOrSupport)]
        public async Task<ActionResult<ParameterProposalDto>> Reject(int id, ParameterProposalNoteDto dto)
        {
            var proposal = await _context.ParameterProposals
                .Where(p => p.Id == id)
                .Select(p => new { p.EnrollmentId, p.Status })
                .FirstOrDefaultAsync();
            if (proposal == null) return NotFound();

            var allowed = proposal.Status == ParameterProposalStatus.Forwarded
                ? User.IsSupport()
                : await _access.CanManageEnrollmentAsync(User, proposal.EnrollmentId);
            if (!allowed) return Forbid();

            var (result, error) = await _proposals.RejectAsync(id, dto.Note, User.GetUserId());
            return error == null ? Ok(result) : BadRequest(error);
        }

        [HttpPut("{id}/accept")]
        [Authorize(Roles = Roles.Support)]
        public async Task<ActionResult<ParameterProposalDto>> Accept(int id, ParameterProposalAcceptDto dto)
        {
            var (result, error) = await _proposals.AcceptAsync(id, dto.ModuleTemplateId, dto.Title, User.GetUserId());
            return error == null ? Ok(result) : BadRequest(error);
        }

        private Task<int?> EnrollmentOfAsync(int proposalId) =>
            _context.ParameterProposals.Where(p => p.Id == proposalId).Select(p => (int?)p.EnrollmentId).FirstOrDefaultAsync();
    }
}
