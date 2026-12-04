using GamP_SCPeriop.Server.Services;
using GamP_SCPeriop.Shared.Data;
using GamP_SCPeriop.Shared.Enum;
using Microsoft.EntityFrameworkCore;

namespace GamP_SCPeriop.Tests
{
    public class EnrollmentCopyTests
    {
        [Fact]
        public async Task Enroll_copies_remember_their_original_component()
        {
            using var db = TestDb.Create();
            var teacher = new User { FullName = "Prof", Email = "t@t.pt", Role = UserRole.Teacher };
            var student = new User { FullName = "Aluna", Email = "a@t.pt", Role = UserRole.Student };
            db.Users.AddRange(teacher, student);
            await db.SaveChangesAsync();

            var pathway = new Pathway { Title = "Bloco", ProfessorId = teacher.Id };
            db.Pathways.Add(pathway);
            await db.SaveChangesAsync();

            var group = new ModuleComponent { Title = "Ghaf", Stage = ModuleStage.PraticaAssistida, Weight = 100 };
            var baseModule = new Module { Title = "Circulação", PathwayId = pathway.Id, Components = new List<ModuleComponent> { group } };
            db.Modules.Add(baseModule);
            await db.SaveChangesAsync();
            var child = new ModuleComponent { Title = "Débitos", Stage = ModuleStage.PraticaAssistida, Weight = 100, ModuleId = baseModule.Id, ParentComponentId = group.Id };
            db.ModuleComponents.Add(child);
            await db.SaveChangesAsync();

            var enrollment = await new PathwayService(db).EnrollStudentAsync(student.Id, pathway.Id);

            var copyModuleId = await db.EnrollmentModules.Where(em => em.EnrollmentId == enrollment.Id).Select(em => em.ModuleId).SingleAsync();
            var copies = await db.ModuleComponents.Where(c => c.ModuleId == copyModuleId).ToListAsync();
            var groupCopy = copies.Single(c => c.Title == "Ghaf");
            var childCopy = copies.Single(c => c.Title == "Débitos");
            Assert.Equal(group.Id, groupCopy.OriginalComponentId);
            Assert.Equal(child.Id, childCopy.OriginalComponentId);
            Assert.Equal(groupCopy.Id, childCopy.ParentComponentId);
        }
    }
}
