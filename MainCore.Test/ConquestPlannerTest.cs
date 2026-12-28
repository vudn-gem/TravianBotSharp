using MainCore.Services;
using MainCore.Tasks;

namespace MainCore.Test
{
    public class ConquestPlannerTest
    {
        [Theory]
        [InlineData(120)]
        [InlineData(60)]
        [InlineData(150)]
        [InlineData(300)]
        [InlineData(0)]
        public void PreparationUsesConfiguredLeadTime(int seconds)
        {
            var now = new DateTime(2026, 1, 1);
            var send = now.AddHours(1);
            ConquestTask.Task.CalculatePrepareAt(send, seconds, now).ShouldBe(send.AddSeconds(-seconds));
        }

        [Fact]
        public void PreparationStartsImmediatelyWhenLeadTimeHasPassed()
        {
            var now = new DateTime(2026, 1, 1);
            ConquestTask.Task.CalculatePrepareAt(now.AddSeconds(30), 120, now).ShouldBe(now);
            ConquestTask.Task.CalculatePrepareAt(now.AddSeconds(-1), int.MaxValue, now).ShouldBe(now);
            Should.Throw<ArgumentOutOfRangeException>(() =>
                ConquestTask.Task.CalculatePrepareAt(now.AddHours(1), -1, now));
        }

        [Theory]
        [InlineData(2999, false)]
        [InlineData(3000, false)]
        [InlineData(3001, true)]
        [InlineData(9999, true)]
        [InlineData(10000, true)]
        [InlineData(10001, true)]
        public void PreparationMustFinishMoreThanThreeSecondsBeforeSend(int milliseconds, bool expected)
        {
            var preparedAt = new DateTime(2030, 1, 1, 12, 0, 0, 123);
            ConquestTask.Task.CanLockAfterPreparation(preparedAt.AddMilliseconds(milliseconds), preparedAt)
                .ShouldBe(expected);
        }

        [Theory]
        [InlineData(0, 1000)]
        [InlineData(1, 999)]
        [InlineData(999, 1)]
        [InlineData(1000, 0)]
        [InlineData(1001, -1)]
        public void ConfirmationWindowTracksSystemTimeInMilliseconds(int elapsedMilliseconds, int remainingMilliseconds)
        {
            var sendAt = new DateTime(2030, 1, 1, 12, 0, 0, 123);
            ConquestTask.Task.RemainingConfirmationWindow(sendAt, sendAt.AddMilliseconds(elapsedMilliseconds))
                .ShouldBe(TimeSpan.FromMilliseconds(remainingMilliseconds));
        }

        [Fact]
        public void TaskSchedulesConfiguredPreparationTime()
        {
            var send = DateTime.Now.AddHours(1);
            var wave = new MainCore.Models.ConquestWave([1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0], 99, null);
            var task = new ConquestTask.Task(new(1), new(2), 0, 0, [wave], send.AddHours(1), send, 0,
                prepareSeconds: 300);
            task.PrepareSeconds.ShouldBe(300);
            task.PrepareAt.ShouldBe(send.AddSeconds(-300));
            task.ExecuteAt.ShouldBe(task.PrepareAt);
            var defaultTask = new ConquestTask.Task(new(1), new(2), 0, 0, [wave], send.AddHours(1), send, 0);
            defaultTask.PrepareSeconds.ShouldBe(60);
            defaultTask.PrepareAt.ShouldBe(send.AddSeconds(-60));
        }

        [Fact]
        public void DistanceWrapsAroundMapEdges()
        {
            var result = ConquestPlanner.Calculate(
                200, 0, -200, 0,
                slowestTroopSpeed: 6,
                tournamentSquareLevel: 0,
                bootsPercent: 0,
                artifactMultiplier: 1,
                delaySeconds: 0,
                arrivalAt: DateTime.Now.AddHours(1));

            result.IsSuccess.ShouldBeTrue();
            result.Value.Distance.ShouldBe(1);
        }

        [Fact]
        public void TravelTimeMatchesPlanFormula()
        {
            var arrivalAt = new DateTime(2026, 11, 13, 13, 0, 0);
            var result = ConquestPlanner.Calculate(
                -62, 108, -31, 105,
                slowestTroopSpeed: 6,
                tournamentSquareLevel: 15,
                bootsPercent: 0,
                artifactMultiplier: 1,
                delaySeconds: 0.4,
                arrivalAt: arrivalAt);

            result.IsSuccess.ShouldBeTrue();
            result.Value.TravelTime.ShouldBe(TimeSpan.FromSeconds(13671));
            result.Value.SendAt.ShouldBe(arrivalAt - TimeSpan.FromSeconds(13671.4));
        }

        [Fact]
        public void ParseTroopWavesSupportsCommaSeparatedAndMultilineInput()
        {
            const string firstWave = "19/0/0/0/0/0/0/1/0/0/0";
            var result = ConquestTask.ParseTroopWaves($"{firstWave},{firstWave}{Environment.NewLine}{firstWave}");

            result.IsSuccess.ShouldBeTrue();
            result.Value.Count.ShouldBe(3);
            result.Value[0].Count.ShouldBe(11);
        }

        [Theory]
        [InlineData("19/0/0")]
        [InlineData("19/-1/0/0/0/0/0/0/0/0/0")]
        [InlineData("0/0/0/0/0/0/0/0/0/0/0")]
        public void ParseTroopWavesRejectsInvalidWave(string input)
        {
            var result = ConquestTask.ParseTroopWaves(input);

            result.IsFailed.ShouldBeTrue();
        }
    }
}
