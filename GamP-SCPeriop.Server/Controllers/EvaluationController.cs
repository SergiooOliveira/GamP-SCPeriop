using GamP_SCPeriop.Server.Data;
using GamP_SCPeriop.Server.Services;
using GamP_SCPeriop.Shared.Data;
using GamP_SCPeriop.Shared.Entity.Model;
using GamP_SCPeriop.Shared.Enum;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GamP_SCPeriop.Server.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    [Authorize]
    public class EvaluationController : ControllerBase
    {
        private readonly AppDbContext _context;
        private readonly BadgeService _badgeService;
        private readonly AccessService _access;
        private readonly SubParameterService _subParameters;

        public EvaluationController(AppDbContext context, BadgeService badgeService, AccessService access, SubParameterService subParameters)
        {
            _context = context;
            _badgeService = badgeService;
            _access = access;
            _subParameters = subParameters;
        }

        // Break one of this student's items into sub-parameters, or remove one added here: whoever grades the student
        [HttpPost("enrollment/{enrollmentId}/component/{parentId}/sub-parameters")]
        [Authorize(Roles = Roles.Staff)]
        public async Task<IActionResult> AddSubParameter(int enrollmentId, int parentId, [FromBody] string title)
        {
            if (!await _access.CanGradeEnrollmentAsync(User, enrollmentId)) return Forbid();

            var (_, error) = await _subParameters.AddAsync(enrollmentId, parentId, title, EvaluationWindow.TodayInPortugal(DateTime.UtcNow));
            return error == null ? Ok() : BadRequest(error);
        }

        [HttpDelete("enrollment/{enrollmentId}/sub-parameters/{componentId}")]
        [Authorize(Roles = Roles.Staff)]
        public async Task<IActionResult> RemoveSubParameter(int enrollmentId, int componentId)
        {
            if (!await _access.CanGradeEnrollmentAsync(User, enrollmentId)) return Forbid();

            var error = await _subParameters.RemoveAsync(enrollmentId, componentId, EvaluationWindow.TodayInPortugal(DateTime.UtcNow));
            return error == null ? Ok() : BadRequest(error);
        }

        // 1. CARREGAR A PÁGINA: Devolve o aluno, o percurso e as notas
        [HttpGet("enrollment/{id}")]
        [Authorize(Roles = Roles.Staff)]
        public async Task<ActionResult<List<EnrollmentModule>>> GetEnrollmentForEvaluation(int id)
        {
            if (!await _access.CanViewEnrollmentAsync(User, id)) return Forbid();

            // Vai buscar TODOS os módulos clonados que pertencem a esta inscrição
            var enrollmentModules = await _context.EnrollmentModules
                .Include(em => em.Enrollment)
                    .ThenInclude(e => e.Student)
                .Include(em => em.Enrollment)
                    .ThenInclude(e => e.Pathway)
                .Include(em => em.Module)
                    .ThenInclude(m => m.Components)
                .Include(em => em.Module)
                    .ThenInclude(m => m.StageTimelines)
                .Where(em => em.EnrollmentId == id)
                .ToListAsync();

            if (enrollmentModules == null || !enrollmentModules.Any()) return NotFound();

            var evaluations = await _context.ComponentEvaluations
                .Where(ce => ce.EnrollmentId == id)
                .ToListAsync();

            var today = EvaluationWindow.TodayInPortugal(DateTime.UtcNow);

            // Injeta as notas nas componentes (e se o período de avaliação da fase já terminou)
            foreach (var em in enrollmentModules)
            {
                if (em.Module?.Components != null)
                {
                    foreach (var component in em.Module.Components)
                    {
                        var eval = evaluations.FirstOrDefault(e => e.ModuleComponentId == component.Id);
                        var timeline = em.Module.StageTimelines?.FirstOrDefault(t => t.Stage == component.Stage);

                        component.Status = eval != null ? eval.Status : ComponentStatus.Pending;
                        component.EvaluatedAt = eval?.EvaluatedAt;
                        component.IsGradeLocked = EvaluationWindow.HasEnded(timeline?.EndDate, today);
                    }
                }
            }

            return Ok(enrollmentModules);
        }

        // 2. GRAVAR AVALIAÇÃO: Quando o professor clica num botão colorido
        [HttpPost]
        [Authorize(Roles = Roles.Staff)]
        public async Task<IActionResult> SaveEvaluations([FromBody] List<EvaluationRequestDto> requests)
        {
            if (requests == null || !requests.Any()) return BadRequest("Invalid evaluation requests.");

            int enrollmentId = requests.First().EnrollmentId;

            // Só o supervisor atribuído a este aluno (ou o suporte) avalia, e só componentes desta inscrição
            if (requests.Any(r => r.EnrollmentId != enrollmentId)) return BadRequest("Todas as avaliações têm de ser da mesma inscrição.");
            if (!User.IsSupport() && !User.IsInRole(Roles.Supervisor)) return Forbid(); // teachers only read grades
            if (!await _access.CanViewEnrollmentAsync(User, enrollmentId)) return Forbid();
            if (!await _context.Enrollments.AnyAsync(e => e.Id == enrollmentId && e.SupervisorId != null))
                return BadRequest("Esta inscrição ainda não tem supervisor atribuído: não é possível avaliar.");
            if (!await _access.CanGradeEnrollmentAsync(User, enrollmentId)) return Forbid();

            var componentIds = requests.Select(r => r.ModuleComponentId).Distinct().ToList();
            var components = await _context.EnrollmentModules
                .Where(em => em.EnrollmentId == enrollmentId)
                .SelectMany(em => em.Module!.Components)
                .Where(c => componentIds.Contains(c.Id))
                .Select(c => new { c.Id, c.ModuleId, c.Stage })
                .ToListAsync();
            if (components.Count != componentIds.Count) return BadRequest("Há componentes que não pertencem a esta inscrição.");

            // Each stage can only be graded (and re-graded) within its evaluation period: start date to end date
            var moduleIds = components.Select(c => c.ModuleId).Distinct().ToList();
            var timelines = await _context.ModuleStageTimelines
                .Where(t => moduleIds.Contains(t.ModuleId))
                .Select(t => new { t.ModuleId, t.Stage, t.StartDate, t.EndDate })
                .ToListAsync();
            var today = EvaluationWindow.TodayInPortugal(DateTime.UtcNow);

            var stageWindows = components
                .Select(c => timelines.FirstOrDefault(t => t.ModuleId == c.ModuleId && t.Stage == c.Stage))
                .ToList();
            if (stageWindows.Any(t => t == null || !EvaluationWindow.IsScheduled(t.StartDate, t.EndDate)))
                return BadRequest("As datas desta fase ainda não foram definidas pelo professor: ainda não é possível avaliar.");
            if (stageWindows.Any(t => EvaluationWindow.HasNotStarted(t!.StartDate, today)))
                return BadRequest("Não é possível avaliar uma fase que ainda não começou.");
            if (stageWindows.Any(t => EvaluationWindow.HasEnded(t!.EndDate, today)))
                return BadRequest("O período de avaliação desta fase já terminou: as avaliações são definitivas.");

            // 1. Load existing evaluations
            var existingEval = await _context.ComponentEvaluations
                .Where(ce => ce.EnrollmentId == enrollmentId)
                .ToDictionaryAsync(ce => ce.ModuleComponentId);

            // 2. Update or add evaluations in memory
            foreach (var req in requests)
            {
                if (existingEval.TryGetValue(req.ModuleComponentId, out var eval))
                {
                    // Only a real change updates the date (re-saving the same grade must not restart the week)
                    if (eval.Status == req.Status) continue;

                    eval.Status = req.Status;
                    eval.EvaluatedAt = DateTime.UtcNow;
                }
                else
                {
                    _context.ComponentEvaluations.Add(new ComponentEvaluation
                    {
                        EnrollmentId = req.EnrollmentId,
                        ModuleComponentId = req.ModuleComponentId,
                        Status = req.Status,
                        EvaluatedAt = DateTime.UtcNow
                    });
                }
            }

            // Save all grades in one single database trip
            await _context.SaveChangesAsync();

            // 3. Load Pathway and Enrollment structure
            var enrollmentModules = await _context.EnrollmentModules
                .Include(em => em.Enrollment)
                    .ThenInclude(e => e.Pathway)
                .Include(em => em.Module)
                    .ThenInclude(m => m.Components)
                .Where(em => em.EnrollmentId == enrollmentId)
                .ToListAsync();

            var enrollment = enrollmentModules.FirstOrDefault()?.Enrollment;

            if (enrollment != null)
            {
                // Reload updated evaluations for accurate calculations
                var allEvaluations = await _context.ComponentEvaluations
                    .Where(ce => ce.EnrollmentId == enrollmentId)
                    .ToListAsync();

                // 4. Global progress of the pathway (same rules as everywhere: see EvaluationRules)
                var allComponents = enrollmentModules
                    .SelectMany(em => em.Module?.Components ?? new List<ModuleComponent>())
                    .ToList();
                enrollment.ProgressPercentage = EvaluationRules.CalculateProgress(allComponents, allEvaluations);

                // 5. Discover changed modules
                var changedComponentsIds = requests.Select(r => r.ModuleComponentId).ToHashSet();
                var affectedModules = enrollmentModules
                    .Select(em => em.Module!)
                    .Where(m => m.Components.Any(c => changedComponentsIds.Contains(c.Id)))
                    .ToList();

                // 6. Module progress and badges ONLY for affected modules that have practice items
                foreach (var currentModule in affectedModules)
                {
                    if (!currentModule.Components.Any(c => EvaluationRules.CountsForProgress(c, currentModule.Components))) continue;

                    int modulePercentage = EvaluationRules.CalculateProgress(currentModule.Components, allEvaluations);
                    int badgeTargetModuleId = currentModule.OriginalModuleId ?? currentModule.Id;

                    await _badgeService.EvaluateModuleBadgeAsync(
                        enrollment.StudentId,
                        enrollment.Pathway!.ProfessorId,
                        badgeTargetModuleId,
                        enrollment.PathwayId,
                        modulePercentage);
                }

                await _badgeService.EvaluatePathwayBadgeAsync(
                    enrollment.StudentId,
                    enrollment.Pathway.ProfessorId,
                    enrollment.PathwayId,
                    enrollment.ProgressPercentage);

                _context.Notifications.Add(new Notification
                {
                    ReceiverId = enrollment.StudentId,
                    SenderId = User.GetUserId(),
                    Title = "Atualização de Avaliação 📊",
                    Message = $"O supervisor atualizou as tuas avaliações no percurso '{enrollment.Pathway.Title}'.",
                    TargetUrl = $"/pathway/{enrollment.PathwayId}",
                    CreatedAt = DateTime.UtcNow, // every other date is stored in UTC
                    IsRead = false
                });

                await _context.SaveChangesAsync();
            }

            return Ok();
        }

        [HttpGet("student/{studentId}/pdf")]
        public async Task<IActionResult> DownloadGlobalStudentPdf(int studentId)
        {
            if (!await _access.CanViewStudentAsync(User, studentId)) return Forbid();

            // Only the enrollments this user may see (a Teacher or Supervisor never gets other pathways' grades)
            var visibleEnrollmentIds = await _access.VisibleEnrollmentIdsAsync(User, studentId);

            // 1. Vai buscar a estrutura base (Grelha Limpa) e as Inscrições
            var enrollments = await _context.Enrollments
                .Include(e => e.Student)
                .Include(e => e.Pathway)
                    .ThenInclude(p => p.Modules)
                        .ThenInclude(m => m.Components)
                .Where(e => e.StudentId == studentId && visibleEnrollmentIds.Contains(e.Id))
                .ToListAsync();

            if (enrollments == null || !enrollments.Any())
                return NotFound("Nenhuma inscrição encontrada para este aluno.");

            // 2. Vai buscar TODAS as avaliações reais deste aluno
            // NOTA: Se a tua tabela se chamar algo diferente no AppDbContext (ex: StudentEvaluations), altera aqui
            var studentEvaluations = await _context.ComponentEvaluations
                .Where(ev => ev.Enrollment != null && ev.Enrollment.StudentId == studentId && visibleEnrollmentIds.Contains(ev.EnrollmentId))
                .ToListAsync();

            // 3. MAGIA: Cruzar a Grelha Limpa com as notas do aluno
            foreach (var enrollment in enrollments)
            {
                var evalsForThisEnrollment = studentEvaluations.Where(ev => ev.EnrollmentId == enrollment.Id).ToList();

                if (enrollment.Pathway?.Modules != null)
                {
                    foreach (var module in enrollment.Pathway.Modules)
                    {
                        if (module.Components != null)
                        {
                            foreach (var comp in module.Components)
                            {
                                // Procura se o professor deu alguma nota a este parâmetro
                                var eval = evalsForThisEnrollment.FirstOrDefault(ev => ev.ModuleComponentId == comp.Id);

                                if (eval != null)
                                {
                                    comp.Status = eval.Status; // Aplica a nota real
                                }
                                else
                                {
                                    comp.Status = ComponentStatus.Pending; // Se não tiver nota, marca como Pendente
                                }
                            }
                        }
                    }
                }
            }

            // 4. Agora sim, gerar o PDF com os dados preenchidos!
            var generator = new EvaluationPdfGenerator(enrollments);
            var pdfBytes = generator.GeneratePdf();

            var studentName = enrollments.First().Student?.DisplayShortName?.Replace(" ", " ") ?? "Aluno";
            var fileName = $"Relatorio_Avaliacao_{studentName}.pdf";

            return File(pdfBytes, "application/pdf", fileName);
        }
    }
}
