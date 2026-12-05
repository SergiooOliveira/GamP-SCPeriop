using GamP_SCPeriop.Server.Data;
using GamP_SCPeriop.Server.Services;
using GamP_SCPeriop.Shared.Data;
using GamP_SCPeriop.Shared.Entity.Model;
using GamP_SCPeriop.Shared.Enum;
using Microsoft.EntityFrameworkCore;

namespace GamP_SCPeriop.Tests
{
    /// <summary>
    /// Pathway (teacher T) with module "Instrumentação" (PA: "Mesa" 100). Student A (supervisor V) has a copy of it.
    /// </summary>
    public class ModuleProposalServiceTests : IDisposable
    {
        private readonly AppDbContext db = TestDb.Create();
        private readonly ModuleProposalService service;
        private readonly User support, teacher, supervisor, student;
        private readonly Enrollment enrollment;
        private readonly Module copy;

        public ModuleProposalServiceTests()
        {
            service = new ModuleProposalService(db);
            support = new User { FullName = "Suporte", Email = "s@t.pt", Role = UserRole.Support };
            teacher = new User { FullName = "Prof Ana", Email = "t@t.pt", Role = UserRole.Teacher };
            supervisor = new User { FullName = "Sup Rui", Email = "v@t.pt", Role = UserRole.Supervisor };
            student = new User { FullName = "Beatriz", Email = "a@t.pt", Role = UserRole.Student };
            db.Users.AddRange(support, teacher, supervisor, student);
            db.SaveChanges();

            var pathway = new Pathway { Title = "Bloco", ProfessorId = teacher.Id };
            db.Pathways.Add(pathway);
            db.SaveChanges();
            var baseMesa = new ModuleComponent { Title = "Mesa", Stage = ModuleStage.PraticaAssistida, Weight = 100 };
            var baseModule = new Module { Title = "Instrumentação", PathwayId = pathway.Id, Components = { baseMesa } };
            db.Modules.Add(baseModule);
            db.SaveChanges();

            enrollment = new Enrollment { StudentId = student.Id, PathwayId = pathway.Id, SupervisorId = supervisor.Id };
            db.Enrollments.Add(enrollment);
            copy = new Module
            {
                Title = "Instrumentação",
                OriginalModuleId = baseModule.Id,
                Components = { new ModuleComponent { Title = "Mesa", Stage = ModuleStage.PraticaAssistida, Weight = 100, OriginalComponentId = baseMesa.Id } }
            };
            db.Modules.Add(copy);
            db.SaveChanges();
            db.EnrollmentModules.Add(new EnrollmentModule { EnrollmentId = enrollment.Id, ModuleId = copy.Id });
            db.SaveChanges();
        }

        private Editor Sup => new(supervisor.Id, UserRole.Supervisor);
        private Editor Prof => new(teacher.Id, UserRole.Teacher);

        private void AddToCopy(string title, int createdBy)
        {
            db.ModuleComponents.Add(new ModuleComponent { ModuleId = copy.Id, Title = title, Stage = ModuleStage.PraticaAssistida, Weight = 0, CreatedById = createdBy });
            db.SaveChanges();
        }

        private async Task<int> ProposeAsync(Editor editor)
        {
            var (id, error) = await service.ProposeAsync(enrollment.Id, copy.Id, editor);
            Assert.Null(error);
            return id!.Value;
        }

        [Fact]
        public async Task Supervisor_proposal_goes_to_the_teacher()
        {
            AddToCopy("Verificar pontos de pressão", supervisor.Id);

            var id = await ProposeAsync(Sup);

            var proposal = await service.GetAsync(id);
            Assert.Equal(ProposalStatus.WithTeacher, proposal!.Status);
            Assert.Equal(UserRole.Supervisor, proposal.ProposerRole);
            Assert.Equal(1, proposal.ChangeCount);
            Assert.Contains(proposal.Snapshot.Stages.Single().Items, i => i.Title == "Verificar pontos de pressão" && i.Change == ItemChange.Added);
            var notification = await db.Notifications.SingleAsync();
            Assert.Equal(teacher.Id, notification.ReceiverId);
            Assert.Equal("/extension-requests", notification.TargetUrl);
        }

        [Fact]
        public async Task Teacher_proposal_goes_straight_to_support()
        {
            AddToCopy("Carro de anestesia", teacher.Id);

            var id = await ProposeAsync(Prof);

            Assert.Equal(ProposalStatus.WithSupport, (await service.GetAsync(id))!.Status);
            Assert.Equal(support.Id, (await db.Notifications.SingleAsync()).ReceiverId);
        }

        [Fact]
        public async Task Forward_only_from_teacher_to_support()
        {
            AddToCopy("Verificar pontos de pressão", supervisor.Id);
            var id = await ProposeAsync(Sup);

            Assert.Null(await service.ForwardAsync(id, "Concordo", teacher.Id));
            var forwarded = await service.GetAsync(id);
            Assert.Equal(ProposalStatus.WithSupport, forwarded!.Status);
            Assert.Equal("Concordo", forwarded.TeacherNote);
            Assert.Contains(db.Notifications, n => n.ReceiverId == support.Id);

            Assert.NotNull(await service.ForwardAsync(id, null, teacher.Id)); // never twice, never down
        }

        [Fact]
        public async Task Reject_notifies_the_proposer()
        {
            AddToCopy("Verificar pontos de pressão", supervisor.Id);
            var id = await ProposeAsync(Sup);

            Assert.Null(await service.RejectAsync(id, "Já está noutro módulo", teacher.Id));

            Assert.Equal(ProposalStatus.Rejected, (await service.GetAsync(id))!.Status);
            Assert.Contains(db.Notifications, n => n.ReceiverId == supervisor.Id && n.Message.Contains("Já está noutro módulo"));
            Assert.NotNull(await service.RejectAsync(id, null, teacher.Id));
        }

        [Fact]
        public async Task Nothing_changed_cannot_be_proposed()
        {
            var (id, error) = await service.ProposeAsync(enrollment.Id, copy.Id, Sup);

            Assert.Null(id);
            Assert.Equal("Não há alterações para propor.", error);
            Assert.Empty(db.ModuleProposals);
        }

        [Fact]
        public async Task A_second_proposal_from_the_same_copy_carries_only_what_is_new()
        {
            AddToCopy("Verificar pontos de pressão", supervisor.Id);
            await ProposeAsync(Sup);

            var (none, error) = await service.ProposeAsync(enrollment.Id, copy.Id, Sup);
            Assert.Null(none);
            Assert.Equal("Não há alterações para propor.", error);

            AddToCopy("Contar compressas", supervisor.Id);
            var second = (await service.GetAsync(await ProposeAsync(Sup)))!;

            Assert.Equal(1, second.ChangeCount);
            var items = second.Snapshot.Stages.Single().Items;
            Assert.Equal(ItemChange.Added, items.Single(i => i.Title == "Contar compressas").Change);
            Assert.Equal(ItemChange.None, items.Single(i => i.Title == "Verificar pontos de pressão").Change);
        }

        [Fact]
        public async Task A_child_added_to_an_already_proposed_group_is_proposed_on_its_own()
        {
            AddToCopy("Segurança do doente", supervisor.Id);
            await ProposeAsync(Sup);
            var group = await db.ModuleComponents.SingleAsync(c => c.Title == "Segurança do doente");
            db.ModuleComponents.Add(new ModuleComponent { ModuleId = copy.Id, ParentComponentId = group.Id, Title = "Verificar a pulseira", Stage = ModuleStage.PraticaAssistida, Weight = 0 });
            db.SaveChanges();

            var second = (await service.GetAsync(await ProposeAsync(Sup)))!;

            var child = ModuleProposalService.ChangedItems(second.Snapshot).Single();
            Assert.Equal("Verificar a pulseira", child.Title);
            Assert.Equal(ItemChange.Added, child.Change);
        }

        public void Dispose() => db.Dispose();
    }
}
