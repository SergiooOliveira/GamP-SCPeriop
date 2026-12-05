using GamP_SCPeriop.Server.Data;
using GamP_SCPeriop.Server.Services;
using GamP_SCPeriop.Shared.Data;
using GamP_SCPeriop.Shared.Entity.Model;
using GamP_SCPeriop.Shared.Enum;
using Microsoft.EntityFrameworkCore;

namespace GamP_SCPeriop.Tests
{
    /// <summary>
    /// Student A (supervisor V, teacher T). A's copy of "Instrumentação": Teórica "Leitura" (0),
    /// Observação Passiva (ended yesterday) "Observar" 100, Prática Assistida (in progress) "Mesa" 50 + "Contagem" 50.
    /// </summary>
    public class ModuleEditServiceTests : IDisposable
    {
        private static readonly DateTime Today = new(2026, 12, 5);

        private readonly AppDbContext db = TestDb.Create();
        private readonly ModuleEditService service;
        private readonly User teacher, supervisor, student;
        private readonly Enrollment enrollment;
        private readonly Module copy;
        private readonly ModuleComponent mesa, contagem, observar;

        public ModuleEditServiceTests()
        {
            service = new ModuleEditService(db);
            teacher = new User { FullName = "Prof", Email = "t@t.pt", Role = UserRole.Teacher };
            supervisor = new User { FullName = "Sup", Email = "v@t.pt", Role = UserRole.Supervisor };
            student = new User { FullName = "Aluna", Email = "a@t.pt", Role = UserRole.Student };
            db.Users.AddRange(teacher, supervisor, student);
            db.SaveChanges();

            var pathway = new Pathway { Title = "Bloco", ProfessorId = teacher.Id };
            db.Pathways.Add(pathway);
            db.SaveChanges();
            enrollment = new Enrollment { StudentId = student.Id, PathwayId = pathway.Id, SupervisorId = supervisor.Id };
            db.Enrollments.Add(enrollment);

            mesa = new ModuleComponent { Title = "Mesa", Stage = ModuleStage.PraticaAssistida, Weight = 50, OrderIndex = 0, IsFromTemplate = true };
            contagem = new ModuleComponent { Title = "Contagem", Stage = ModuleStage.PraticaAssistida, Weight = 50, OrderIndex = 1, IsFromTemplate = true };
            observar = new ModuleComponent { Title = "Observar", Stage = ModuleStage.ObservacaoPassiva, Weight = 100, IsFromTemplate = true };
            copy = new Module
            {
                Title = "Instrumentação",
                Weight = 100,
                Components = new List<ModuleComponent>
                {
                    new() { Title = "Leitura", Stage = ModuleStage.Teorica, Weight = 0, IsFromTemplate = true },
                    observar, mesa, contagem
                },
                StageTimelines = new List<ModuleStageTimelineDto>
                {
                    new() { Stage = ModuleStage.ObservacaoPassiva, StartDate = Today.AddDays(-6), EndDate = Today.AddDays(-1) },
                    new() { Stage = ModuleStage.PraticaAssistida, StartDate = Today.AddDays(-1), EndDate = Today.AddDays(5) }
                }
            };
            db.Modules.Add(copy);
            db.SaveChanges();
            db.EnrollmentModules.Add(new EnrollmentModule { EnrollmentId = enrollment.Id, ModuleId = copy.Id });
            db.SaveChanges();
        }

        private Editor Sup => new(supervisor.Id, UserRole.Supervisor);
        private Editor Prof => new(teacher.Id, UserRole.Teacher);

        private async Task<ModuleTreeDto> LoadAsync(Editor editor) =>
            (await service.LoadAsync(enrollment.Id, copy.Id, editor, Today))!;

        private static StageTreeDto Stage(ModuleTreeDto tree, ModuleStage stage) => tree.Stages.Single(s => s.Stage == stage);

        private async Task<List<ModuleComponent>> ComponentsAsync() =>
            await db.ModuleComponents.AsNoTracking().Where(c => c.ModuleId == copy.Id).ToListAsync();

        [Fact]
        public async Task Load_marks_locked_and_removable_items_per_role()
        {
            var tree = await LoadAsync(Sup);

            Assert.DoesNotContain(tree.Stages, s => s.Stage == ModuleStage.Teorica);
            Assert.True(Stage(tree, ModuleStage.ObservacaoPassiva).Locked);
            Assert.False(Stage(tree, ModuleStage.PraticaAssistida).Locked);
            Assert.All(Stage(tree, ModuleStage.PraticaAssistida).Items, i => { Assert.True(i.Locked); Assert.False(i.CanRemove); });

            var profTree = await LoadAsync(Prof);
            Assert.Contains(profTree.Stages, s => s.Stage == ModuleStage.Teorica);
            Assert.All(profTree.Stages, s => Assert.False(s.Locked));
            Assert.All(Stage(profTree, ModuleStage.PraticaAssistida).Items, i => { Assert.False(i.Locked); Assert.True(i.CanRemove); });
        }

        [Fact]
        public async Task Supervisor_adds_descriptive_items_and_sub_items()
        {
            var tree = await LoadAsync(Sup);
            var stage = Stage(tree, ModuleStage.PraticaAssistida);
            stage.Items[0].Children.Add(new ItemTreeDto { Title = "Verificar o instrumental" });
            stage.Items.Add(new ItemTreeDto { Title = "Verificar pontos de pressão", Children = { new ItemTreeDto { Title = "Calcanhares" } } });

            var error = await service.SaveAsync(enrollment.Id, copy.Id, tree, Sup, Today);

            Assert.Null(error);
            var added = (await ComponentsAsync()).Where(c => c.CreatedById == supervisor.Id).ToList();
            Assert.Equal(3, added.Count);
            Assert.All(added, c => { Assert.Equal(0, c.Weight); Assert.False(c.IsFromTemplate); Assert.Equal(ModuleStage.PraticaAssistida, c.Stage); });
            Assert.Equal(mesa.Id, added.Single(c => c.Title == "Verificar o instrumental").ParentComponentId);
            var group = added.Single(c => c.Title == "Verificar pontos de pressão");
            Assert.Equal(group.Id, added.Single(c => c.Title == "Calcanhares").ParentComponentId);
            Assert.Equal(4 + 3, (await ComponentsAsync()).Count); // nothing removed: Teórica (not shown to supervisors) is kept
        }

        [Fact]
        public async Task Supervisor_cannot_add_graded_or_touch_others_items()
        {
            var graded = await LoadAsync(Sup);
            Stage(graded, ModuleStage.PraticaAssistida).Items.Add(new ItemTreeDto { Title = "Novo", Weight = 10 });
            Assert.Equal("Os supervisores só podem acrescentar itens descritivos.", await service.SaveAsync(enrollment.Id, copy.Id, graded, Sup, Today));

            var renamed = await LoadAsync(Sup);
            Stage(renamed, ModuleStage.PraticaAssistida).Items[0].Title = "Mesa operatória";
            Assert.Equal("Só o professor pode alterar ou remover este item.", await service.SaveAsync(enrollment.Id, copy.Id, renamed, Sup, Today));

            var reweighted = await LoadAsync(Sup);
            Stage(reweighted, ModuleStage.PraticaAssistida).Items[0].Weight = 60;
            Assert.Equal("Só o professor pode alterar ou remover este item.", await service.SaveAsync(enrollment.Id, copy.Id, reweighted, Sup, Today));

            var deleted = await LoadAsync(Sup);
            Stage(deleted, ModuleStage.PraticaAssistida).Items.RemoveAt(1);
            Assert.Equal("Só pode remover os itens que acrescentou.", await service.SaveAsync(enrollment.Id, copy.Id, deleted, Sup, Today));

            var after = await ComponentsAsync();
            Assert.Equal(4, after.Count);
            Assert.Equal("Mesa", after.Single(c => c.Id == mesa.Id).Title);
            Assert.Equal(50, after.Single(c => c.Id == mesa.Id).Weight);
        }

        [Fact]
        public async Task Supervisor_removes_only_own_items()
        {
            var tree = await LoadAsync(Sup);
            Stage(tree, ModuleStage.PraticaAssistida).Items.Add(new ItemTreeDto { Title = "A minha nota" });
            await service.SaveAsync(enrollment.Id, copy.Id, tree, Sup, Today);

            var reloaded = await LoadAsync(Sup);
            var mine = Stage(reloaded, ModuleStage.PraticaAssistida).Items.Single(i => i.Title == "A minha nota");
            Assert.True(mine.CanRemove);
            Stage(reloaded, ModuleStage.PraticaAssistida).Items.Remove(mine);

            Assert.Null(await service.SaveAsync(enrollment.Id, copy.Id, reloaded, Sup, Today));
            Assert.DoesNotContain(await ComponentsAsync(), c => c.Title == "A minha nota");
        }

        [Fact]
        public async Task Supervisor_cannot_edit_an_ended_stage()
        {
            var tree = await LoadAsync(Sup);
            Stage(tree, ModuleStage.ObservacaoPassiva).Items.Add(new ItemTreeDto { Title = "Tarde demais" });

            var error = await service.SaveAsync(enrollment.Id, copy.Id, tree, Sup, Today);

            Assert.Equal("A fase \"Observação Passiva\" já terminou: não pode ser alterada.", error);
            Assert.DoesNotContain(await ComponentsAsync(), c => c.Title == "Tarde demais");
        }

        [Fact]
        public async Task Teacher_edits_graded_items_and_weights_must_total_100()
        {
            var bad = await LoadAsync(Prof);
            Stage(bad, ModuleStage.PraticaAssistida).Items.Add(new ItemTreeDto { Title = "Carro de anestesia", Weight = 20 });
            Assert.Equal("Os pesos de \"Prática Assistida\" têm de somar 100% (estão em 120%).", await service.SaveAsync(enrollment.Id, copy.Id, bad, Prof, Today));

            var good = await LoadAsync(Prof);
            var stage = Stage(good, ModuleStage.PraticaAssistida);
            stage.Items[0].Weight = 40;
            stage.Items[0].Title = "Mesa operatória";
            stage.Items[1].Weight = 40;
            stage.Items.Add(new ItemTreeDto { Title = "Carro de anestesia", Weight = 20, Children = { new ItemTreeDto { Title = "Verificar oxigénio", Weight = 100 } } });

            Assert.Null(await service.SaveAsync(enrollment.Id, copy.Id, good, Prof, Today));
            var after = await ComponentsAsync();
            Assert.Equal("Mesa operatória", after.Single(c => c.Id == mesa.Id).Title);
            Assert.Equal(20, after.Single(c => c.Title == "Carro de anestesia").Weight);
            Assert.Equal(teacher.Id, after.Single(c => c.Title == "Carro de anestesia").CreatedById);
        }

        [Fact]
        public async Task A_stage_already_off_100_only_blocks_when_its_weights_are_touched()
        {
            db.ModuleComponents.Single(c => c.Id == mesa.Id).Weight = 40;   // came this way, not this teacher's doing
            db.SaveChanges();

            var tree = await LoadAsync(Prof);
            Stage(tree, ModuleStage.Teorica).Items.Add(new ItemTreeDto { Title = "Descrever", Weight = 0 });
            Assert.Null(await service.SaveAsync(enrollment.Id, copy.Id, tree, Prof, Today));

            tree = await LoadAsync(Prof);
            Stage(tree, ModuleStage.PraticaAssistida).Items.Add(new ItemTreeDto { Title = "Pesado", Weight = 5 });
            Assert.Equal("Os pesos de \"Prática Assistida\" têm de somar 100% (estão em 95%).", await service.SaveAsync(enrollment.Id, copy.Id, tree, Prof, Today));
        }

        [Fact]
        public async Task Teacher_sub_items_of_a_group_must_total_100()
        {
            var tree = await LoadAsync(Prof);
            Stage(tree, ModuleStage.PraticaAssistida).Items[0].Children.Add(new ItemTreeDto { Title = "Parte", Weight = 60 });

            Assert.Equal("Os sub-parâmetros de \"Mesa\" têm de somar 100% (estão em 60%).", await service.SaveAsync(enrollment.Id, copy.Id, tree, Prof, Today));
        }

        [Fact]
        public async Task Removing_a_graded_item_deletes_its_grades_and_recalculates_progress()
        {
            db.ComponentEvaluations.Add(new ComponentEvaluation { EnrollmentId = enrollment.Id, ModuleComponentId = contagem.Id, Status = ComponentStatus.Consistente, EvaluatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();

            var tree = await LoadAsync(Prof);
            var stage = Stage(tree, ModuleStage.PraticaAssistida);
            stage.Items.RemoveAt(1);
            stage.Items[0].Weight = 100;

            Assert.Null(await service.SaveAsync(enrollment.Id, copy.Id, tree, Prof, Today));
            Assert.Empty(db.ComponentEvaluations);
            Assert.Equal(0, (await db.Enrollments.AsNoTracking().SingleAsync()).ProgressPercentage);
        }

        [Fact]
        public async Task Empty_titles_are_refused()
        {
            var tree = await LoadAsync(Sup);
            Stage(tree, ModuleStage.PraticaAssistida).Items.Add(new ItemTreeDto { Title = "  " });

            Assert.Equal("Escreva um nome para todos os itens.", await service.SaveAsync(enrollment.Id, copy.Id, tree, Sup, Today));
        }

        [Fact]
        public async Task Module_not_in_the_enrollment_is_not_loaded()
        {
            Assert.Null(await service.LoadAsync(enrollment.Id, 9999, Prof, Today));
        }

        public void Dispose() => db.Dispose();
    }
}
