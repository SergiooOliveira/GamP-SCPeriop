using GamP_SCPeriop.Server.Data;
using GamP_SCPeriop.Shared.Data;
using GamP_SCPeriop.Shared.Data.Template;
using GamP_SCPeriop.Shared.Entity.Model;
using GamP_SCPeriop.Shared.Enum;
using Microsoft.EntityFrameworkCore;

namespace GamP_SCPeriop.Server.Services
{
    /// <summary>
    /// Permanent parameters: a supervisor proposes one, the pathway's teacher rejects it or forwards it to Support,
    /// and Support adds it to a template. Existing pathways never change; pathways created afterwards from that
    /// template get it as a graded parameter. Permission checks are done by the controller (AccessService).
    /// </summary>
    public class ParameterProposalService
    {
        private const string RequestsPage = "/extension-requests";

        private readonly AppDbContext _context;

        public ParameterProposalService(AppDbContext context)
        {
            _context = context;
        }

        public async Task<(ParameterProposalDto? Result, string? Error)> CreateAsync(ParameterProposalCreateDto dto, int proposedById)
        {
            var title = dto.Title?.Trim();
            if (string.IsNullOrEmpty(title)) return (null, "Escreva o nome do parâmetro.");
            if (title.Length > ParameterProposal.MaxTitleLength) return (null, "O nome do parâmetro é demasiado longo.");
            if (dto.Stage == ModuleStage.Teorica) return (null, "A componente teórica não é avaliada: escolha uma fase prática.");

            var belongsToEnrollment = await _context.EnrollmentModules
                .AnyAsync(em => em.EnrollmentId == dto.EnrollmentId && em.ModuleId == dto.ModuleId);
            if (!belongsToEnrollment) return (null, "Este módulo não pertence a esta inscrição.");

            var proposal = new ParameterProposal
            {
                EnrollmentId = dto.EnrollmentId,
                ModuleId = dto.ModuleId,
                Stage = dto.Stage,
                Title = title,
                Reason = string.IsNullOrWhiteSpace(dto.Reason) ? null : dto.Reason.Trim(),
                ProposedById = proposedById,
                CreatedAt = DateTime.UtcNow
            };
            _context.ParameterProposals.Add(proposal);

            var teacherId = await _context.Enrollments.Where(e => e.Id == dto.EnrollmentId).Select(e => e.Pathway!.ProfessorId).SingleAsync();
            var proposer = await NameOfAsync(proposedById);
            var moduleTitle = await _context.Modules.Where(m => m.Id == dto.ModuleId).Select(m => m.Title).SingleAsync();
            Notify(teacherId, proposedById, "Proposta de novo parâmetro",
                $"{proposer} propõe \"{title}\" em \"{dto.Stage.DisplayName()}\" ({moduleTitle}) para os próximos percursos.", RequestsPage);

            await _context.SaveChangesAsync();
            return (await ToDtoAsync(proposal.Id), null);
        }

        /// <summary>
        /// Teacher agrees: Support decides whether and where it goes in a template
        /// </summary>
        public async Task<(ParameterProposalDto? Result, string? Error)> ForwardAsync(int id, string? note, int teacherId)
        {
            var proposal = await _context.ParameterProposals.FirstOrDefaultAsync(p => p.Id == id);
            if (proposal == null) return (null, "Proposta não encontrada.");
            if (proposal.Status != ParameterProposalStatus.Pending) return (null, "Esta proposta já foi tratada.");

            proposal.Status = ParameterProposalStatus.Forwarded;
            proposal.TeacherNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();

            var teacher = await NameOfAsync(teacherId);
            var supportIds = await _context.Users.Where(u => u.Role == UserRole.Support).Select(u => u.Id).ToListAsync();
            foreach (var supportId in supportIds)
                Notify(supportId, teacherId, "Proposta para um molde",
                    $"{teacher} propõe adicionar \"{proposal.Title}\" ao molde.", RequestsPage);

            await _context.SaveChangesAsync();
            return (await ToDtoAsync(proposal.Id), null);
        }

        public async Task<(ParameterProposalDto? Result, string? Error)> RejectAsync(int id, string? note, int decidedById)
        {
            var proposal = await _context.ParameterProposals.FirstOrDefaultAsync(p => p.Id == id);
            if (proposal == null) return (null, "Proposta não encontrada.");
            if (proposal.Status is not (ParameterProposalStatus.Pending or ParameterProposalStatus.Forwarded))
                return (null, "Esta proposta já foi tratada.");

            var wasForwarded = proposal.Status == ParameterProposalStatus.Forwarded;
            Decide(proposal, ParameterProposalStatus.Rejected, note, decidedById);

            var message = $"A proposta \"{proposal.Title}\" não foi adicionada." + (proposal.DecisionNote == null ? "" : $" {proposal.DecisionNote}");
            Notify(proposal.ProposedById, decidedById, "Proposta de parâmetro recusada", message, RequestsPage);
            if (wasForwarded) await NotifyTeacherAsync(proposal, decidedById, "Proposta de parâmetro recusada", message);

            await _context.SaveChangesAsync();
            return (await ToDtoAsync(proposal.Id), null);
        }

        /// <summary>
        /// Support adds the parameter to a template module, as a graded main item of the proposed stage.
        /// The stage's other parameters are scaled down so the stage keeps its total (and their relative weights).
        /// </summary>
        public async Task<(ParameterProposalDto? Result, string? Error)> AcceptAsync(int id, int moduleTemplateId, string? title, int supportId)
        {
            var proposal = await _context.ParameterProposals.FirstOrDefaultAsync(p => p.Id == id);
            if (proposal == null) return (null, "Proposta não encontrada.");
            if (proposal.Status != ParameterProposalStatus.Forwarded) return (null, "Só propostas enviadas pelo professor podem ser adicionadas.");

            var moduleTemplate = await _context.ModuleTemplates
                .Include(m => m.ComponentTemplates)
                .FirstOrDefaultAsync(m => m.Id == moduleTemplateId);
            if (moduleTemplate == null) return (null, "Módulo do molde não encontrado.");

            var finalTitle = string.IsNullOrWhiteSpace(title) ? proposal.Title : title.Trim();
            if (finalTitle.Length > ParameterProposal.MaxTitleLength) return (null, "O nome do parâmetro é demasiado longo.");

            var siblings = moduleTemplate.ComponentTemplates
                .Where(c => c.Stage == proposal.Stage && c.ParentComponentTemplateId == null && c.Weight > 0)
                .ToList();
            var total = siblings.Any() ? siblings.Sum(c => c.Weight) : 100f;
            var shrink = siblings.Count / (float)(siblings.Count + 1);
            foreach (var sibling in siblings)
                sibling.Weight = (float)Math.Round(sibling.Weight * shrink, 2);

            var added = new ComponentTemplate
            {
                Title = finalTitle,
                Stage = proposal.Stage,
                Weight = (float)Math.Round(total - siblings.Sum(c => c.Weight), 2), // takes the rounding remainder
                OrderIndex = moduleTemplate.ComponentTemplates.Where(c => c.Stage == proposal.Stage).Select(c => c.OrderIndex).DefaultIfEmpty(-1).Max() + 1,
                ModuleTemplateId = moduleTemplate.Id
            };
            _context.ComponentTemplates.Add(added);
            await _context.SaveChangesAsync();

            Decide(proposal, ParameterProposalStatus.Added, null, supportId);
            proposal.AddedComponentTemplateId = added.Id;

            var message = $"\"{finalTitle}\" foi adicionado ao molde: os próximos percursos criados a partir dele já o incluem.";
            Notify(proposal.ProposedById, supportId, "Parâmetro adicionado ao molde", message, RequestsPage);
            await NotifyTeacherAsync(proposal, supportId, "Parâmetro adicionado ao molde", message);

            await _context.SaveChangesAsync();
            return (await ToDtoAsync(proposal.Id), null);
        }

        /// <summary>
        /// Proposals as shown on screen, newest first
        /// </summary>
        public async Task<List<ParameterProposalDto>> ListAsync(IQueryable<ParameterProposal> proposals)
        {
            var rows = await proposals
                .OrderByDescending(p => p.CreatedAt)
                .Select(p => new
                {
                    Proposal = p,
                    StudentName = p.Enrollment!.Student!.FullName,
                    PathwayTitle = p.Enrollment.Pathway!.Title,
                    ModuleTitle = _context.Modules.Where(m => m.Id == p.ModuleId).Select(m => m.Title).FirstOrDefault(),
                    ProposedByName = _context.Users.Where(u => u.Id == p.ProposedById).Select(u => u.FullName).FirstOrDefault()
                })
                .ToListAsync();

            return rows.Select(x => new ParameterProposalDto
            {
                Id = x.Proposal.Id,
                EnrollmentId = x.Proposal.EnrollmentId,
                StudentName = x.StudentName,
                PathwayTitle = x.PathwayTitle,
                ModuleTitle = x.ModuleTitle ?? string.Empty,
                Stage = x.Proposal.Stage,
                Title = x.Proposal.Title,
                Reason = x.Proposal.Reason,
                ProposedByName = x.ProposedByName ?? string.Empty,
                Status = x.Proposal.Status,
                TeacherNote = x.Proposal.TeacherNote,
                DecisionNote = x.Proposal.DecisionNote,
                CreatedAt = x.Proposal.CreatedAt
            }).ToList();
        }

        private async Task<ParameterProposalDto> ToDtoAsync(int id) =>
            (await ListAsync(_context.ParameterProposals.Where(p => p.Id == id))).Single();

        private static void Decide(ParameterProposal proposal, ParameterProposalStatus status, string? note, int decidedById)
        {
            proposal.Status = status;
            proposal.DecisionNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
            proposal.DecidedById = decidedById;
            proposal.DecidedAt = DateTime.UtcNow;
        }

        private async Task NotifyTeacherAsync(ParameterProposal proposal, int senderId, string title, string message)
        {
            var teacherId = await _context.Enrollments.Where(e => e.Id == proposal.EnrollmentId).Select(e => e.Pathway!.ProfessorId).SingleAsync();
            Notify(teacherId, senderId, title, message, RequestsPage);
        }

        private Task<string> NameOfAsync(int userId) =>
            _context.Users.Where(u => u.Id == userId).Select(u => u.FullName).SingleAsync();

        private void Notify(int receiverId, int senderId, string title, string message, string url) =>
            _context.Notifications.Add(new Notification
            {
                ReceiverId = receiverId,
                SenderId = senderId,
                Title = title,
                Message = message,
                TargetUrl = url,
                CreatedAt = DateTime.UtcNow
            });
    }
}
