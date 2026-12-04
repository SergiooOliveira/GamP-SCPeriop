using GamP_SCPeriop.Server.Data;
using GamP_SCPeriop.Server.Services;
using GamP_SCPeriop.Shared.Data;
using GamP_SCPeriop.Shared.Entity.Model;
using GamP_SCPeriop.Shared.Enum;
using Microsoft.EntityFrameworkCore;

namespace GamP_SCPeriop.Tests
{
    /// <summary>
    /// Student A's module copy: "Tirar sangue" (graded Consistente) and "Higiene" in Prática Assistida (open),
    /// a theory item, and "Suturar" in Prática Supervisionada, whose stage already ended. Another enrollment has its own copy.
    /// </summary>
    public class SubParameterServiceTests : IDisposable
    {
        private static readonly DateTime Today = DateTime.Today;

        private readonly AppDbContext db = TestDb.Create();
        private readonly SubParameterService service;
        private readonly Enrollment enrollment, other;
        private readonly ModuleComponent bloodDraw, hygiene, theory, closedItem, otherItem;

        public SubParameterServiceTests()
        {
            service = new SubParameterService(db);

            enrollment = new Enrollment { StudentId = 1, PathwayId = 1, SupervisorId = 2 };
            other = new Enrollment { StudentId = 3, PathwayId = 1, SupervisorId = 2 };
            var copy = new Module { Title = "Copy" };
            var otherCopy = new Module { Title = "Other copy" };
            db.AddRange(enrollment, other, copy, otherCopy);
            db.SaveChanges();

            bloodDraw = Item(copy, "Tirar sangue", ModuleStage.PraticaAssistida, 50);
            hygiene = Item(copy, "Higiene", ModuleStage.PraticaAssistida, 50);
            theory = Item(copy, "Manual", ModuleStage.Teorica, 0);
            closedItem = Item(copy, "Suturar", ModuleStage.PraticaSupervisionada, 100);
            otherItem = Item(otherCopy, "Tirar sangue", ModuleStage.PraticaAssistida, 100);
            db.ModuleStageTimelines.AddRange(
                new ModuleStageTimelineDto { ModuleId = copy.Id, Stage = ModuleStage.PraticaAssistida, StartDate = Today.AddDays(-5), EndDate = Today.AddDays(5) },
                new ModuleStageTimelineDto { ModuleId = copy.Id, Stage = ModuleStage.PraticaSupervisionada, StartDate = Today.AddDays(-20), EndDate = Today.AddDays(-1) });
            db.EnrollmentModules.AddRange(
                new EnrollmentModule { EnrollmentId = enrollment.Id, ModuleId = copy.Id },
                new EnrollmentModule { EnrollmentId = other.Id, ModuleId = otherCopy.Id });
            db.ComponentEvaluations.Add(new ComponentEvaluation { EnrollmentId = enrollment.Id, ModuleComponentId = bloodDraw.Id, Status = ComponentStatus.Consistente });
            db.SaveChanges();
        }

        private ModuleComponent Item(Module module, string title, ModuleStage stage, float weight)
        {
            var item = new ModuleComponent { ModuleId = module.Id, Title = title, Stage = stage, Weight = weight, IsFromTemplate = true };
            db.ModuleComponents.Add(item);
            db.SaveChanges();
            return item;
        }

        private List<ModuleComponent> ChildrenOf(ModuleComponent parent) =>
            db.ModuleComponents.AsNoTracking().Where(c => c.ParentComponentId == parent.Id).OrderBy(c => c.OrderIndex).ToList();

        private int Progress() => db.Enrollments.AsNoTracking().Single(e => e.Id == enrollment.Id).ProgressPercentage;

        [Fact]
        public async Task Adding_splits_the_item_and_its_own_grade_stops_counting()
        {
            await EvaluationRules.RecalculateEnrollmentProgressAsync(db, enrollment.Id);
            db.SaveChanges();
            Assert.Equal(33, Progress()); // 1 of 3: Tirar sangue Consistente; Higiene and Suturar pending

            var (created, error) = await service.AddAsync(enrollment.Id, bloodDraw.Id, "  Escolher o cateter correto ", Today);
            await service.AddAsync(enrollment.Id, bloodDraw.Id, "Garrotar", Today);
            await service.AddAsync(enrollment.Id, bloodDraw.Id, "Puncionar", Today);

            Assert.Null(error);
            Assert.Equal("Escolher o cateter correto", created!.Title);
            var children = ChildrenOf(bloodDraw);
            Assert.Equal(new[] { "Escolher o cateter correto", "Garrotar", "Puncionar" }, children.Select(c => c.Title));
            Assert.All(children, c => { Assert.Equal(ModuleStage.PraticaAssistida, c.Stage); Assert.False(c.IsFromTemplate); });
            Assert.Equal(100f, children.Sum(c => c.Weight), 2);
            Assert.Equal(0, Progress()); // 0 of 5: the 3 steps, Higiene, Suturar
        }

        [Fact]
        public async Task Only_open_graded_main_items_of_this_enrollment_can_be_split()
        {
            Assert.NotNull((await service.AddAsync(enrollment.Id, bloodDraw.Id, " ", Today)).Error);
            Assert.NotNull((await service.AddAsync(enrollment.Id, theory.Id, "x", Today)).Error);
            Assert.NotNull((await service.AddAsync(enrollment.Id, closedItem.Id, "x", Today)).Error);
            Assert.NotNull((await service.AddAsync(enrollment.Id, otherItem.Id, "x", Today)).Error); // another student's copy
            Assert.NotNull((await service.AddAsync(enrollment.Id, bloodDraw.Id, new string('x', 201), Today)).Error);

            var (step, _) = await service.AddAsync(enrollment.Id, bloodDraw.Id, "Garrotar", Today);
            Assert.NotNull((await service.AddAsync(enrollment.Id, step!.Id, "x", Today)).Error); // no third level

            Assert.Single(db.ModuleComponents.Where(c => c.ParentComponentId != null));
            Assert.Empty(ChildrenOf(otherItem));
        }

        [Fact]
        public async Task Removing_deletes_its_grade_and_rebalances_the_rest()
        {
            var (a, _) = await service.AddAsync(enrollment.Id, bloodDraw.Id, "A", Today);
            var (b, _) = await service.AddAsync(enrollment.Id, bloodDraw.Id, "B", Today);
            db.ComponentEvaluations.Add(new ComponentEvaluation { EnrollmentId = enrollment.Id, ModuleComponentId = b!.Id, Status = ComponentStatus.Consistente });
            db.SaveChanges();

            Assert.Null(await service.RemoveAsync(enrollment.Id, b.Id, Today));

            Assert.False(db.ComponentEvaluations.Any(e => e.ModuleComponentId == b.Id));
            Assert.Equal(100f, ChildrenOf(bloodDraw).Single().Weight);

            // Last step removed: the item is graded on its own again, with the grade it had
            Assert.Null(await service.RemoveAsync(enrollment.Id, a!.Id, Today));
            Assert.Equal(33, Progress());
        }

        [Fact]
        public async Task Template_items_and_main_items_cannot_be_removed_here()
        {
            var templateStep = new ModuleComponent { ModuleId = bloodDraw.ModuleId, Title = "Do molde", Stage = bloodDraw.Stage, Weight = 100, IsFromTemplate = true, ParentComponentId = bloodDraw.Id };
            db.ModuleComponents.Add(templateStep);
            db.SaveChanges();

            Assert.NotNull(await service.RemoveAsync(enrollment.Id, templateStep.Id, Today));
            Assert.NotNull(await service.RemoveAsync(enrollment.Id, hygiene.Id, Today));
            Assert.Equal(6, db.ModuleComponents.Count());
        }

        [Fact]
        public void Weights_always_add_up_to_100()
        {
            var three = Enumerable.Range(0, 3).Select(_ => new ModuleComponent()).ToList();
            SubParameterService.SplitWeights(three);
            Assert.Equal(new[] { 33.34f, 33.33f, 33.33f }, three.Select(c => c.Weight));
            Assert.Equal(100f, three.Sum(c => c.Weight), 2);
        }

        public void Dispose() => db.Dispose();
    }
}
