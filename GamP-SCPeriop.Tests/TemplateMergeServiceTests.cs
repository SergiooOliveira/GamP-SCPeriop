using GamP_SCPeriop.Server.Data;
using GamP_SCPeriop.Server.Services;
using GamP_SCPeriop.Shared.Data;
using GamP_SCPeriop.Shared.Data.Template;
using GamP_SCPeriop.Shared.Entity.Model;
using GamP_SCPeriop.Shared.Enum;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace GamP_SCPeriop.Tests
{
    /// <summary>
    /// Template "Molde" › "Instrumentação" (PA: "Mesa" 50, "Contagem" 50). Two students in a pathway of teacher T,
    /// supervised by V1 and V2, who proposed overlapping changes.
    /// </summary>
    public class TemplateMergeServiceTests : IDisposable
    {
        private const ModuleStage PA = ModuleStage.PraticaAssistida;

        private readonly AppDbContext db = TestDb.Create();
        private readonly TemplateMergeService service;
        private readonly User support, teacher, v1, v2;
        private readonly PathwayTemplate template;
        private readonly ModuleTemplate moduleTemplate;
        private readonly Pathway pathway;
        private readonly Enrollment e1, e2;

        public TemplateMergeServiceTests()
        {
            service = new TemplateMergeService(db);
            support = new User { FullName = "Suporte", Email = "s@t.pt", Role = UserRole.Support };
            teacher = new User { FullName = "Prof Ana", Email = "t@t.pt", Role = UserRole.Teacher };
            v1 = new User { FullName = "Sup Rui", Email = "v1@t.pt", Role = UserRole.Supervisor };
            v2 = new User { FullName = "Sup Catarina", Email = "v2@t.pt", Role = UserRole.Supervisor };
            var s1 = new User { FullName = "Beatriz", Email = "a@t.pt", Role = UserRole.Student };
            var s2 = new User { FullName = "Diogo", Email = "b@t.pt", Role = UserRole.Student };
            db.Users.AddRange(support, teacher, v1, v2, s1, s2);

            moduleTemplate = new ModuleTemplate
            {
                Title = "Instrumentação",
                Weight = 100,
                ComponentTemplates =
                {
                    new() { Title = "Mesa", Stage = PA, Weight = 50, OrderIndex = 0 },
                    new() { Title = "Contagem", Stage = PA, Weight = 50, OrderIndex = 1 }
                }
            };
            template = new PathwayTemplate { Title = "Molde", ModuleTemplates = { moduleTemplate } };
            db.PathwayTemplates.Add(template);
            db.SaveChanges();

            pathway = new Pathway { Title = "Bloco", ProfessorId = teacher.Id };
            db.Pathways.Add(pathway);
            db.SaveChanges();
            e1 = new Enrollment { StudentId = s1.Id, PathwayId = pathway.Id, SupervisorId = v1.Id };
            e2 = new Enrollment { StudentId = s2.Id, PathwayId = pathway.Id, SupervisorId = v2.Id };
            db.Enrollments.AddRange(e1, e2);
            db.SaveChanges();
        }

        private ModuleProposal Proposal(Enrollment enrollment, User by, ProposalStatus status, string moduleTitle, params (string Title, string Key)[] added)
        {
            var snapshot = new ModuleTreeDto
            {
                Title = moduleTitle,
                Stages =
                {
                    new StageTreeDto
                    {
                        Stage = PA,
                        Items =
                        {
                            new ItemTreeDto { Id = 1, Title = "Mesa", Weight = 50 },
                            new ItemTreeDto { Id = 2, Title = "Contagem", Weight = 50 }
                        }
                    }
                }
            };
            foreach (var (title, key) in added)
                snapshot.Stages[0].Items.Add(new ItemTreeDto { Title = title, Weight = 0, Change = ItemChange.Added, Key = key });

            var proposal = new ModuleProposal
            {
                EnrollmentId = enrollment.Id,
                ModuleId = 1,
                ModuleTitle = moduleTitle,
                ProposedById = by.Id,
                ProposerRole = by.Role,
                Status = status,
                SnapshotJson = JsonSerializer.Serialize(snapshot)
            };
            db.ModuleProposals.Add(proposal);
            db.SaveChanges();
            return proposal;
        }

        private async Task<ModuleTreeDto> TemplateTreeAsync() => (await service.LoadAsync(moduleTemplate.Id))!.Template;

        private static StageTreeDto Stage(ModuleTreeDto tree) => tree.Stages.Single(s => s.Stage == PA);

        [Fact]
        public async Task Two_proposals_for_the_same_module_are_loaded_together()
        {
            Proposal(e1, v1, ProposalStatus.WithSupport, "Instrumentação", ("Apresentar-se pelo nome", "k1"));
            Proposal(e2, v2, ProposalStatus.WithSupport, "instrumentação", ("Dizer o nome ao doente", "k2"));
            Proposal(e2, v2, ProposalStatus.WithSupport, "Circulação", ("Outro módulo", "k3"));
            Proposal(e1, v1, ProposalStatus.WithTeacher, "Instrumentação", ("Ainda com o professor", "k4"));

            var merge = await service.LoadAsync(moduleTemplate.Id);

            Assert.Equal("Molde", merge!.TemplateTitle);
            Assert.Equal(2, merge.Proposals.Count);
            Assert.Equal(new[] { "Mesa", "Contagem" }, Stage(merge.Template).Items.Select(i => i.Title));
            Assert.All(Stage(merge.Template).Items, i => Assert.NotNull(i.Id));
        }

        [Fact]
        public async Task Proposals_from_another_template_with_the_same_module_name_are_left_out()
        {
            var other = new PathwayTemplate { Title = "Outro molde", ModuleTemplates = { new ModuleTemplate { Title = "Instrumentação" } } };
            db.PathwayTemplates.Add(other);
            db.SaveChanges();
            var otherPathway = new Pathway { Title = "Outro bloco", ProfessorId = teacher.Id, PathwayTemplateId = other.Id };
            pathway.PathwayTemplateId = template.Id;
            db.Pathways.Add(otherPathway);
            db.SaveChanges();
            var e3 = new Enrollment { StudentId = e1.StudentId, PathwayId = otherPathway.Id, SupervisorId = v2.Id };
            db.Enrollments.Add(e3);
            db.SaveChanges();

            var mine = Proposal(e1, v1, ProposalStatus.WithSupport, "Instrumentação", ("Deste molde", "k1"));
            Proposal(e3, v2, ProposalStatus.WithSupport, "Instrumentação", ("Do outro molde", "k2"));

            var merge = await service.LoadAsync(moduleTemplate.Id);

            Assert.Equal(mine.Id, merge!.Proposals.Single().Id);
            Assert.Equal(moduleTemplate.Id, (await new ModuleProposalService(db).GetAsync(mine.Id))!.ModuleTemplateId);
        }

        [Fact]
        public async Task Each_change_is_decided_independently()
        {
            var p1 = Proposal(e1, v1, ProposalStatus.WithSupport, "Instrumentação", ("Apresentar-se pelo nome", "k1"));
            var p2 = Proposal(e2, v2, ProposalStatus.WithSupport, "Instrumentação", ("Dizer o nome ao doente", "k2"));

            var tree = await TemplateTreeAsync();
            Stage(tree).Items.Add(new ItemTreeDto { Title = "Apresentar-se pelo nome", Weight = 0 });
            var error = await service.SaveAsync(moduleTemplate.Id, new TemplateMergeRequestDto
            {
                Template = tree,
                Decisions = { new() { ProposalId = p1.Id, Key = "k1", Accepted = true }, new() { ProposalId = p2.Id, Key = "k2", Accepted = false } }
            }, support.Id);

            Assert.Null(error);
            Assert.Equal(ProposalStatus.Closed, (await db.ModuleProposals.FindAsync(p1.Id))!.Status);
            Assert.Equal(ProposalStatus.Rejected, (await db.ModuleProposals.FindAsync(p2.Id))!.Status);
            Assert.Contains(db.Notifications, n => n.ReceiverId == v1.Id && n.Message.Contains("Adicionado: Apresentar-se pelo nome"));
            Assert.Contains(db.Notifications, n => n.ReceiverId == v2.Id && n.Message.Contains("Descartado: Dizer o nome ao doente"));
            Assert.Contains(db.Notifications, n => n.ReceiverId == teacher.Id);
            Assert.Contains(await db.ComponentTemplates.ToListAsync(), c => c.Title == "Apresentar-se pelo nome" && c.Weight == 0);
        }

        [Fact]
        public async Task Proposal_stays_open_until_all_its_changes_are_decided()
        {
            var p = Proposal(e1, v1, ProposalStatus.WithSupport, "Instrumentação", ("Primeiro", "a"), ("Segundo", "b"));

            var tree = await TemplateTreeAsync();
            Stage(tree).Items.Add(new ItemTreeDto { Title = "Primeiro", Weight = 0 });
            Assert.Null(await service.SaveAsync(moduleTemplate.Id, new TemplateMergeRequestDto
            {
                Template = tree,
                Decisions = { new() { ProposalId = p.Id, Key = "a", Accepted = true } }
            }, support.Id));

            Assert.Equal(ProposalStatus.WithSupport, (await db.ModuleProposals.FindAsync(p.Id))!.Status);
            var reloaded = (await service.LoadAsync(moduleTemplate.Id))!.Proposals.Single();
            var items = Stage(reloaded.Snapshot).Items;
            Assert.Equal(ChangeDecision.Accepted, items.Single(i => i.Key == "a").Decision);
            Assert.Equal(ChangeDecision.Pending, items.Single(i => i.Key == "b").Decision);
            Assert.Empty(db.Notifications);
        }

        [Fact]
        public async Task Template_extra_items_are_kept_and_save_refused_until_100()
        {
            var tree = await TemplateTreeAsync();
            Stage(tree).Items.Add(new ItemTreeDto { Title = "Carro de anestesia", Weight = 30 });
            Assert.Equal("Os pesos de \"Prática Assistida\" têm de somar 100% (estão em 130%).",
                await service.SaveAsync(moduleTemplate.Id, new TemplateMergeRequestDto { Template = tree }, support.Id));
            Assert.Equal(2, await db.ComponentTemplates.CountAsync());

            Stage(tree).Items[0].Weight = 35;
            Stage(tree).Items[1].Weight = 35;
            Assert.Null(await service.SaveAsync(moduleTemplate.Id, new TemplateMergeRequestDto { Template = tree }, support.Id));
            var saved = await db.ComponentTemplates.Where(c => c.Stage == PA).OrderBy(c => c.OrderIndex).ToListAsync();
            Assert.Equal(new[] { "Mesa", "Contagem", "Carro de anestesia" }, saved.Select(c => c.Title));
            Assert.Equal(new[] { 35f, 35f, 30f }, saved.Select(c => c.Weight));
        }

        [Fact]
        public async Task Existing_pathways_unchanged_and_new_pathway_gets_the_merge()
        {
            var existing = await new PathwayService(db).CreatePathwayAsync(new PathwayCreateDto { Title = "Antes", ProfessorId = teacher.Id, TemplateId = template.Id });

            var tree = await TemplateTreeAsync();
            Stage(tree).Items[0].Children.Add(new ItemTreeDto { Title = "Verificar o instrumental", Weight = 0 });
            Assert.Null(await service.SaveAsync(moduleTemplate.Id, new TemplateMergeRequestDto { Template = tree }, support.Id));

            var created = await new PathwayService(db).CreatePathwayAsync(new PathwayCreateDto { Title = "Depois", ProfessorId = teacher.Id, TemplateId = template.Id });
            async Task<List<string>> TitlesOf(int pathwayId) => await db.ModuleComponents
                .Where(c => db.Modules.Any(m => m.Id == c.ModuleId && m.PathwayId == pathwayId))
                .Select(c => c.Title).ToListAsync();

            Assert.DoesNotContain("Verificar o instrumental", await TitlesOf(existing.Id));
            Assert.Contains("Verificar o instrumental", await TitlesOf(created.Id));
            Assert.Equal(template.Id, created.PathwayTemplateId);
        }

        public void Dispose() => db.Dispose();
    }
}
