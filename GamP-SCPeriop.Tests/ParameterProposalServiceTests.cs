using GamP_SCPeriop.Server.Data;
using GamP_SCPeriop.Server.Services;
using GamP_SCPeriop.Shared.Data;
using GamP_SCPeriop.Shared.Data.Template;
using GamP_SCPeriop.Shared.Entity.Model;
using GamP_SCPeriop.Shared.Enum;
using Microsoft.EntityFrameworkCore;

namespace GamP_SCPeriop.Tests
{
    /// <summary>
    /// Template "Molde" with module "Instrumentação" (Prática Assistida: two parameters at 50/50).
    /// A pathway was already created from it; student A is enrolled with supervisor V; teacher T; Support S.
    /// </summary>
    public class ParameterProposalServiceTests : IDisposable
    {
        private readonly AppDbContext db = TestDb.Create();
        private readonly ParameterProposalService service;
        private readonly User support, teacher, supervisor, student;
        private readonly PathwayTemplate template;
        private readonly ModuleTemplate moduleTemplate;
        private readonly Enrollment enrollment;
        private readonly Module copy;

        public ParameterProposalServiceTests()
        {
            service = new ParameterProposalService(db);

            support = new User { FullName = "Suporte", Email = "s@t.pt", Role = UserRole.Support };
            teacher = new User { FullName = "Prof Ana", Email = "t@t.pt", Role = UserRole.Teacher };
            supervisor = new User { FullName = "Sup Rui", Email = "v@t.pt", Role = UserRole.Supervisor };
            student = new User { FullName = "Beatriz", Email = "a@t.pt", Role = UserRole.Student };
            db.Users.AddRange(support, teacher, supervisor, student);

            moduleTemplate = new ModuleTemplate
            {
                Title = "Instrumentação",
                Weight = 100,
                ComponentTemplates = new List<ComponentTemplate>
                {
                    new() { Title = "Mesa operatória", Stage = ModuleStage.PraticaAssistida, Weight = 50, OrderIndex = 0 },
                    new() { Title = "Contagem", Stage = ModuleStage.PraticaAssistida, Weight = 50, OrderIndex = 1 },
                    new() { Title = "Observar", Stage = ModuleStage.ObservacaoPassiva, Weight = 100, OrderIndex = 0 }
                }
            };
            template = new PathwayTemplate { Title = "Molde", ModuleTemplates = new List<ModuleTemplate> { moduleTemplate } };
            db.PathwayTemplates.Add(template);
            db.SaveChanges();

            var pathway = new Pathway { Title = "Bloco", ProfessorId = teacher.Id };
            db.Pathways.Add(pathway);
            db.SaveChanges();

            enrollment = new Enrollment { StudentId = student.Id, PathwayId = pathway.Id, SupervisorId = supervisor.Id };
            db.Enrollments.Add(enrollment);
            copy = new Module
            {
                Title = "Instrumentação",
                Components = new List<ModuleComponent>
                {
                    new() { Title = "Mesa operatória", Stage = ModuleStage.PraticaAssistida, Weight = 50 },
                    new() { Title = "Contagem", Stage = ModuleStage.PraticaAssistida, Weight = 50 }
                }
            };
            db.Modules.Add(copy);
            db.SaveChanges();
            db.EnrollmentModules.Add(new EnrollmentModule { EnrollmentId = enrollment.Id, ModuleId = copy.Id });
            db.SaveChanges();
        }

        private ParameterProposalCreateDto Proposal(ModuleStage stage = ModuleStage.PraticaAssistida, int? moduleId = null) => new()
        {
            EnrollmentId = enrollment.Id,
            ModuleId = moduleId ?? copy.Id,
            Stage = stage,
            Title = "Preparar o carro de anestesia",
            Reason = "Todos os estudantes têm dificuldade"
        };

        private async Task<ParameterProposalDto> CreateValidAsync()
        {
            var (result, error) = await service.CreateAsync(Proposal(), supervisor.Id);
            Assert.Null(error);
            return result!;
        }

        [Fact]
        public async Task Create_valid_notifies_teacher()
        {
            var proposal = await CreateValidAsync();

            Assert.Equal(ParameterProposalStatus.Pending, proposal.Status);
            Assert.Equal("Instrumentação", proposal.ModuleTitle);
            var notification = await db.Notifications.SingleAsync();
            Assert.Equal(teacher.Id, notification.ReceiverId);
            Assert.Equal("/extension-requests", notification.TargetUrl);
        }

        [Fact]
        public async Task Create_rejects_theory_empty_title_and_other_modules()
        {
            Assert.NotNull((await service.CreateAsync(Proposal(ModuleStage.Teorica), supervisor.Id)).Error);
            Assert.NotNull((await service.CreateAsync(Proposal(moduleId: 9999), supervisor.Id)).Error);
            var blank = Proposal(); blank.Title = "   ";
            Assert.NotNull((await service.CreateAsync(blank, supervisor.Id)).Error);
            Assert.Empty(db.ParameterProposals);
        }

        [Fact]
        public async Task Forward_sends_to_support()
        {
            var proposal = await CreateValidAsync();

            var (result, error) = await service.ForwardAsync(proposal.Id, "Faz sentido para todos os moldes", teacher.Id);

            Assert.Null(error);
            Assert.Equal(ParameterProposalStatus.Forwarded, result!.Status);
            Assert.Equal("Faz sentido para todos os moldes", result.TeacherNote);
            Assert.Contains(db.Notifications, n => n.ReceiverId == support.Id);
            Assert.NotNull((await service.ForwardAsync(proposal.Id, null, teacher.Id)).Error); // only once
        }

        [Fact]
        public async Task Reject_notifies_supervisor()
        {
            var proposal = await CreateValidAsync();

            var (result, error) = await service.RejectAsync(proposal.Id, "Já está coberto por outro parâmetro", teacher.Id);

            Assert.Null(error);
            Assert.Equal(ParameterProposalStatus.Rejected, result!.Status);
            Assert.Contains(db.Notifications, n => n.ReceiverId == supervisor.Id);
        }

        [Fact]
        public async Task Accept_only_after_forward()
        {
            var proposal = await CreateValidAsync();

            var (_, error) = await service.AcceptAsync(proposal.Id, moduleTemplate.Id, null, support.Id);

            Assert.NotNull(error);
            Assert.Equal(3, await db.ComponentTemplates.CountAsync());
        }

        [Fact]
        public async Task Accept_adds_graded_parameter_and_keeps_the_stage_at_100()
        {
            var proposal = await CreateValidAsync();
            await service.ForwardAsync(proposal.Id, null, teacher.Id);

            var (result, error) = await service.AcceptAsync(proposal.Id, moduleTemplate.Id, "Preparar o carro de anestesia (revisto)", support.Id);

            Assert.Null(error);
            Assert.Equal(ParameterProposalStatus.Added, result!.Status);
            var stage = await db.ComponentTemplates
                .Where(c => c.ModuleTemplateId == moduleTemplate.Id && c.Stage == ModuleStage.PraticaAssistida)
                .ToListAsync();
            Assert.Equal(3, stage.Count);
            Assert.Equal(100f, stage.Sum(c => c.Weight), 2);
            Assert.All(stage, c => Assert.True(c.Weight > 0));
            var added = stage.Single(c => c.Title == "Preparar o carro de anestesia (revisto)");
            Assert.Equal(2, added.OrderIndex);
            // other stages are untouched
            Assert.Equal(100f, (await db.ComponentTemplates.SingleAsync(c => c.Stage == ModuleStage.ObservacaoPassiva)).Weight);
            Assert.Contains(db.Notifications, n => n.ReceiverId == supervisor.Id && n.Title.Contains("adicionado"));
            Assert.Contains(db.Notifications, n => n.ReceiverId == teacher.Id && n.Title.Contains("adicionado"));
        }

        [Fact]
        public async Task Existing_pathways_stay_the_same_and_new_ones_get_it()
        {
            var proposal = await CreateValidAsync();
            await service.ForwardAsync(proposal.Id, null, teacher.Id);
            await service.AcceptAsync(proposal.Id, moduleTemplate.Id, null, support.Id);

            Assert.Equal(2, await db.ModuleComponents.CountAsync(c => c.ModuleId == copy.Id));

            var created = await new PathwayService(db).CreatePathwayAsync(new PathwayCreateDto
            {
                Title = "Novo percurso", ProfessorId = teacher.Id, TemplateId = template.Id
            });
            var titles = await db.ModuleComponents
                .Where(c => db.Modules.Any(m => m.Id == c.ModuleId && m.PathwayId == created.Id))
                .Select(c => c.Title)
                .ToListAsync();
            Assert.Contains("Preparar o carro de anestesia", titles);
        }

        public void Dispose() => db.Dispose();
    }
}
