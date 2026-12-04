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

        private async Task<int> RecalculatedProgress()
        {
            await EvaluationRules.RecalculateEnrollmentProgressAsync(db, enrollment.Id);
            db.SaveChanges();
            return Progress();
        }

        [Fact]
        public async Task Added_steps_are_descriptive_and_the_item_keeps_its_grade()
        {
            Assert.Equal(33, await RecalculatedProgress()); // 1 of 3: Tirar sangue Consistente; Higiene and Suturar pending

            var (created, error) = await service.AddAsync(enrollment.Id, bloodDraw.Id, "  Escolher o cateter correto ", Today);
            await service.AddAsync(enrollment.Id, bloodDraw.Id, "Garrotar", Today);

            Assert.Null(error);
            Assert.Equal("Escolher o cateter correto", created!.Title);
            var children = ChildrenOf(bloodDraw);
            Assert.Equal(new[] { "Escolher o cateter correto", "Garrotar" }, children.Select(c => c.Title));
            Assert.All(children, c => { Assert.Equal(0f, c.Weight); Assert.Equal(ModuleStage.PraticaAssistida, c.Stage); Assert.False(c.IsFromTemplate); });

            var all = db.ModuleComponents.AsNoTracking().ToList();
            Assert.True(EvaluationRules.IsGradable(all.Single(c => c.Id == bloodDraw.Id), all));
            Assert.All(children, c => Assert.False(EvaluationRules.IsGradable(c, all)));
            Assert.Equal(33, await RecalculatedProgress()); // unchanged
        }

        [Fact]
        public async Task A_teachers_graded_sub_parameter_still_turns_the_item_into_a_header()
        {
            db.ModuleComponents.Add(new ModuleComponent { ModuleId = bloodDraw.ModuleId, Title = "Puncionar", Stage = bloodDraw.Stage, Weight = 100, ParentComponentId = bloodDraw.Id });
            db.SaveChanges();

            var all = db.ModuleComponents.AsNoTracking().ToList();
            Assert.False(EvaluationRules.IsGradable(all.Single(c => c.Id == bloodDraw.Id), all));
            Assert.Equal(0, await RecalculatedProgress()); // 0 of 3: Puncionar, Higiene, Suturar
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
        public async Task Only_descriptive_steps_added_for_this_student_can_be_removed()
        {
            var (step, _) = await service.AddAsync(enrollment.Id, bloodDraw.Id, "Garrotar", Today);
            var templateStep = new ModuleComponent { ModuleId = bloodDraw.ModuleId, Title = "Do molde", Stage = bloodDraw.Stage, Weight = 0, IsFromTemplate = true, ParentComponentId = hygiene.Id };
            var teachersGradedStep = new ModuleComponent { ModuleId = bloodDraw.ModuleId, Title = "Do professor", Stage = bloodDraw.Stage, Weight = 100, IsFromTemplate = false, ParentComponentId = hygiene.Id };
            db.ModuleComponents.AddRange(templateStep, teachersGradedStep);
            db.SaveChanges();

            Assert.NotNull(await service.RemoveAsync(enrollment.Id, templateStep.Id, Today));
            Assert.NotNull(await service.RemoveAsync(enrollment.Id, teachersGradedStep.Id, Today));
            Assert.NotNull(await service.RemoveAsync(enrollment.Id, hygiene.Id, Today));
            Assert.NotNull(await service.RemoveAsync(other.Id, step!.Id, Today)); // through another enrollment

            Assert.Null(await service.RemoveAsync(enrollment.Id, step.Id, Today));
            Assert.Empty(ChildrenOf(bloodDraw));
            Assert.Equal(2, ChildrenOf(hygiene).Count);
        }

        public void Dispose() => db.Dispose();
    }
}
