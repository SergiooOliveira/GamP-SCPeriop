using GamP_SCPeriop.Server.Services;

namespace GamP_SCPeriop.Tests
{
    public class EvaluationWindowTests
    {
        private static readonly DateTime Day = new(2026, 12, 4);

        // A stage the teacher has not dated yet cannot be graded (nothing tells when it runs)
        [Fact]
        public void Only_stages_with_both_dates_are_scheduled()
        {
            Assert.True(EvaluationWindow.IsScheduled(Day, Day.AddDays(5)));
            Assert.False(EvaluationWindow.IsScheduled(null, Day.AddDays(5)));
            Assert.False(EvaluationWindow.IsScheduled(Day, null));
            Assert.False(EvaluationWindow.IsScheduled(null, null));
        }
    }
}
