using GamP_SCPeriop.Server.Services;
using GamP_SCPeriop.Shared.Entity.Model;
using GamP_SCPeriop.Shared.Enum;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GamP_SCPeriop.Server.Controllers
{
    /// <summary>
    /// "Editar" on the evaluation page: one student's copy of a module, edited by its supervisor (descriptive additions),
    /// its teacher or Support; "Propor permanentemente" saves and sends the module up the chain.
    /// </summary>
    [Route("api/[controller]")]
    [ApiController]
    [Authorize(Roles = Roles.Staff)]
    public class ModuleEditController : ControllerBase
    {
        private readonly AccessService _access;
        private readonly ModuleEditService _edits;
        private readonly ModuleProposalService _proposals;

        public ModuleEditController(AccessService access, ModuleEditService edits, ModuleProposalService proposals)
        {
            _access = access;
            _edits = edits;
            _proposals = proposals;
        }

        [HttpGet("enrollment/{enrollmentId}/module/{moduleId}")]
        public async Task<ActionResult<ModuleTreeDto>> Get(int enrollmentId, int moduleId)
        {
            var editor = await EditorForAsync(enrollmentId);
            if (editor == null) return Forbid();

            var tree = await _edits.LoadAsync(enrollmentId, moduleId, editor, Today);
            return tree == null ? NotFound() : Ok(tree);
        }

        [HttpPut("enrollment/{enrollmentId}/module/{moduleId}")]
        public async Task<IActionResult> Save(int enrollmentId, int moduleId, ModuleTreeDto tree)
        {
            var editor = await EditorForAsync(enrollmentId);
            if (editor == null) return Forbid();

            var error = await _edits.SaveAsync(enrollmentId, moduleId, tree, editor, Today);
            return error == null ? NoContent() : BadRequest(error);
        }

        /// <summary>
        /// Saves first, then proposes: a supervisor's proposal goes to the teacher, anyone else's to Support
        /// </summary>
        [HttpPost("enrollment/{enrollmentId}/module/{moduleId}/propose")]
        public async Task<ActionResult<ProposeResultDto>> Propose(int enrollmentId, int moduleId, ModuleTreeDto tree)
        {
            var editor = await EditorForAsync(enrollmentId);
            if (editor == null) return Forbid();

            var saveError = await _edits.SaveAsync(enrollmentId, moduleId, tree, editor, Today);
            if (saveError != null) return BadRequest(saveError);

            var (_, error) = await _proposals.ProposeAsync(enrollmentId, moduleId, editor);
            if (error != null) return BadRequest(error);
            return Ok(new ProposeResultDto { SentTo = editor.IsSupervisor ? "professor" : "suporte" });
        }

        private async Task<Editor?> EditorForAsync(int enrollmentId)
        {
            var userId = User.GetUserId();
            if (User.IsSupport())
                return await _access.CanManageEnrollmentAsync(User, enrollmentId) ? new Editor(userId, UserRole.Support) : null;
            if (User.IsInRole(Roles.Teacher))
                return await _access.CanManageEnrollmentAsync(User, enrollmentId) ? new Editor(userId, UserRole.Teacher) : null;
            return await _access.CanGradeEnrollmentAsync(User, enrollmentId) ? new Editor(userId, UserRole.Supervisor) : null;
        }

        private static DateTime Today => EvaluationWindow.TodayInPortugal(DateTime.UtcNow);
    }
}
