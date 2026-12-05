using GamP_SCPeriop.Server.Data;
using GamP_SCPeriop.Shared.Data;
using GamP_SCPeriop.Shared.Entity.Model;
using GamP_SCPeriop.Shared.Enum;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace GamP_SCPeriop.Server.Services
{
    /// <summary>
    /// Proposals of a student's edited module as a permanent change. They only go up: a supervisor's proposal goes to the
    /// pathway's teacher (who rejects it or sends it on), a teacher's or Support's goes straight to Support.
    /// Permission checks are done by the controller (AccessService).
    /// </summary>
    public class ModuleProposalService
    {
        public const string RequestsPage = "/extension-requests";

        private readonly AppDbContext _context;

        public ModuleProposalService(AppDbContext context)
        {
            _context = context;
        }

        public async Task<(int? Id, string? Error)> ProposeAsync(int enrollmentId, int moduleId, Editor editor)
        {
            var copy = await _context.Modules.Include(m => m.Components).FirstOrDefaultAsync(m => m.Id == moduleId);
            if (copy == null || !await _context.EnrollmentModules.AnyAsync(em => em.EnrollmentId == enrollmentId && em.ModuleId == moduleId))
                return (null, "Este módulo não pertence a este percurso.");

            var baseComponents = copy.OriginalModuleId is int originalId
                ? await _context.ModuleComponents.Where(c => c.ModuleId == originalId).ToListAsync()
                : new List<ModuleComponent>();

            var snapshot = ModuleDiff.Snapshot(copy, copy.Components, baseComponents);
            var earlier = await _context.ModuleProposals.Where(p => p.ModuleId == moduleId).Select(p => p.SnapshotJson).ToListAsync();
            ModuleDiff.DropAlreadyProposed(snapshot, earlier.Select(json => JsonSerializer.Deserialize<ModuleTreeDto>(json)!));
            var changes = CountChanges(snapshot);
            if (changes == 0) return (null, "Não há alterações para propor.");

            var proposal = new ModuleProposal
            {
                EnrollmentId = enrollmentId,
                ModuleId = moduleId,
                ModuleTitle = copy.Title,
                ProposedById = editor.UserId,
                ProposerRole = editor.Role,
                Status = editor.IsSupervisor ? ProposalStatus.WithTeacher : ProposalStatus.WithSupport,
                SnapshotJson = JsonSerializer.Serialize(snapshot),
                CreatedAt = DateTime.UtcNow
            };
            _context.ModuleProposals.Add(proposal);

            var proposer = await NameOfAsync(editor.UserId);
            var message = $"{proposer} propõe {Changes(changes)} permanentes ao módulo \"{copy.Title}\".";
            if (editor.IsSupervisor)
                Notify(await TeacherOfAsync(enrollmentId), editor.UserId, "Proposta de alterações a um módulo", message);
            else
                await NotifySupportAsync(editor.UserId, "Proposta para um molde", message);

            await _context.SaveChangesAsync();
            return (proposal.Id, null);
        }

        /// <summary>
        /// The teacher agrees: Support decides what goes into the template
        /// </summary>
        public async Task<string?> ForwardAsync(int id, string? note, int teacherId)
        {
            var proposal = await _context.ModuleProposals.FirstOrDefaultAsync(p => p.Id == id);
            if (proposal == null) return "Proposta não encontrada.";
            if (proposal.Status != ProposalStatus.WithTeacher) return "Esta proposta já foi tratada.";

            proposal.Status = ProposalStatus.WithSupport;
            proposal.TeacherNote = Clean(note);

            var teacher = await NameOfAsync(teacherId);
            await NotifySupportAsync(teacherId, "Proposta para um molde",
                $"{teacher} enviou a proposta de alterações ao módulo \"{proposal.ModuleTitle}\".");

            await _context.SaveChangesAsync();
            return null;
        }

        public async Task<string?> RejectAsync(int id, string? note, int userId)
        {
            var proposal = await _context.ModuleProposals.FirstOrDefaultAsync(p => p.Id == id);
            if (proposal == null) return "Proposta não encontrada.";
            if (proposal.Status is not (ProposalStatus.WithTeacher or ProposalStatus.WithSupport)) return "Esta proposta já foi tratada.";

            var wasWithSupport = proposal.Status == ProposalStatus.WithSupport;
            proposal.Status = ProposalStatus.Rejected;
            proposal.DecisionNote = Clean(note);
            proposal.DecidedById = userId;
            proposal.DecidedAt = DateTime.UtcNow;

            var message = $"As alterações propostas ao módulo \"{proposal.ModuleTitle}\" não foram adicionadas."
                          + (proposal.DecisionNote == null ? "" : $" {proposal.DecisionNote}");
            Notify(proposal.ProposedById, userId, "Proposta recusada", message);
            if (wasWithSupport && proposal.ProposerRole == UserRole.Supervisor)
                Notify(await TeacherOfAsync(proposal.EnrollmentId), userId, "Proposta recusada", message);

            await _context.SaveChangesAsync();
            return null;
        }

        /// <summary>
        /// Proposals as shown in lists, newest first
        /// </summary>
        public async Task<List<ModuleProposalDto>> ListAsync(IQueryable<ModuleProposal> proposals) =>
            (await QueryAsync(proposals)).Select(x => (ModuleProposalDto)x).ToList();

        public async Task<ModuleProposalDetailDto?> GetAsync(int id) =>
            (await QueryAsync(_context.ModuleProposals.Where(p => p.Id == id))).SingleOrDefault();

        public async Task<List<ModuleProposalDetailDto>> DetailsAsync(IQueryable<ModuleProposal> proposals) =>
            await QueryAsync(proposals);

        private async Task<List<ModuleProposalDetailDto>> QueryAsync(IQueryable<ModuleProposal> proposals)
        {
            var rows = await proposals
                .OrderByDescending(p => p.CreatedAt)
                .Select(p => new
                {
                    Proposal = p,
                    StudentName = p.Enrollment!.Student!.FullName,
                    PathwayTitle = p.Enrollment.Pathway!.Title,
                    ProposedByName = _context.Users.Where(u => u.Id == p.ProposedById).Select(u => u.FullName).FirstOrDefault(),
                    ModuleTemplateId = _context.ModuleTemplates
                        .Where(m => m.PathwayTemplateId == p.Enrollment.Pathway.PathwayTemplateId && m.Title.ToLower() == p.ModuleTitle.ToLower())
                        .Select(m => (int?)m.Id).FirstOrDefault()
                })
                .ToListAsync();

            return rows.Select(x =>
            {
                var snapshot = JsonSerializer.Deserialize<ModuleTreeDto>(x.Proposal.SnapshotJson) ?? new ModuleTreeDto();
                return new ModuleProposalDetailDto
                {
                    Id = x.Proposal.Id,
                    EnrollmentId = x.Proposal.EnrollmentId,
                    ModuleTitle = x.Proposal.ModuleTitle,
                    StudentName = x.StudentName,
                    PathwayTitle = x.PathwayTitle,
                    ProposedByName = x.ProposedByName ?? string.Empty,
                    ProposerRole = x.Proposal.ProposerRole,
                    Status = x.Proposal.Status,
                    TeacherNote = x.Proposal.TeacherNote,
                    ChangeCount = CountChanges(snapshot),
                    CreatedAt = x.Proposal.CreatedAt,
                    ModuleTemplateId = x.ModuleTemplateId,
                    Snapshot = snapshot
                };
            }).ToList();
        }

        public static IEnumerable<ItemTreeDto> ChangedItems(ModuleTreeDto snapshot) =>
            snapshot.Stages.SelectMany(s => s.Items).SelectMany(Flatten).Where(i => i.Key != null);

        private static IEnumerable<ItemTreeDto> Flatten(ItemTreeDto item) => new[] { item }.Concat(item.Children.SelectMany(Flatten));

        private static int CountChanges(ModuleTreeDto snapshot) => ChangedItems(snapshot).Count();

        private static string Changes(int count) => count == 1 ? "1 alteração" : $"{count} alterações";

        private static string? Clean(string? note) => string.IsNullOrWhiteSpace(note) ? null : note.Trim();

        private Task<int> TeacherOfAsync(int enrollmentId) =>
            _context.Enrollments.Where(e => e.Id == enrollmentId).Select(e => e.Pathway!.ProfessorId).SingleAsync();

        private Task<string> NameOfAsync(int userId) =>
            _context.Users.Where(u => u.Id == userId).Select(u => u.FullName).SingleAsync();

        private async Task NotifySupportAsync(int senderId, string title, string message)
        {
            foreach (var supportId in await _context.Users.Where(u => u.Role == UserRole.Support).Select(u => u.Id).ToListAsync())
                Notify(supportId, senderId, title, message);
        }

        public void Notify(int receiverId, int senderId, string title, string message) =>
            _context.Notifications.Add(new Notification
            {
                ReceiverId = receiverId,
                SenderId = senderId,
                Title = title,
                Message = message,
                TargetUrl = RequestsPage,
                CreatedAt = DateTime.UtcNow
            });
    }
}
