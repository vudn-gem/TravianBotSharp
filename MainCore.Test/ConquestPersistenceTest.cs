using MainCore.Entities;
using MainCore.Infrasturecture.Persistence;
using MainCore.Models;
using MainCore.Services;
using MainCore.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace MainCore.Test
{
    public class ConquestPersistenceTest
    {
        private static readonly DateTime Now = new(2026, 11, 12, 18, 0, 0);

        private static ConquestTask.Task CreateTask() => new(
            new AccountId(1), new VillageId(2), -3, 34,
            [new ConquestWave([19, 0, 0, 0, 0, 0, 0, 20, 0, 0, 0], 44, 41)],
            Now.AddDays(1).AddHours(2), Now.AddDays(1), 0.4, 6, 25, 1.5, 300)
        {
            OriginName = "Home (-10|24)",
            Attempts = 1,
        };

        [Fact]
        public void PlanSurvivesClosingAndReopeningDatabase()
        {
            var path = Path.Combine(Path.GetTempPath(), $"tbs-conquest-{Guid.NewGuid():N}.db");
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite($"Data Source={path};Pooling=False").Options;
            try
            {
                var original = CreateTask();
                using (var context = new AppDbContext(options))
                {
                    // This is also the upgrade path for an existing database.
                    context.InitializeConquestPlans();
                    context.InitializeConquestPlans();
                    context.ConquestPlans.Add(ConquestPlanPersistence.Capture(original));
                    context.SaveChanges();
                }
                using (var context = new AppDbContext(options))
                {
                    var restored = ConquestPlanPersistence.Restore(context.ConquestPlans.Single(), Now, true);
                    restored.PlanId.ShouldBe(original.PlanId);
                    restored.Key.ShouldBe(original.Key);
                    restored.OriginName.ShouldBe(original.OriginName);
                    restored.PrepareAt.ShouldBe(original.PrepareAt);
                    restored.PrepareSeconds.ShouldBe(300);
                    restored.DelaySeconds.ShouldBe(0.4);
                    restored.SlowestTroopSpeed.ShouldBe(6);
                    restored.BootsPercent.ShouldBe(25);
                    restored.ArtifactMultiplier.ShouldBe(1.5);
                    restored.Attempts.ShouldBe(1);
                    restored.Waves[0].CatapultTarget1.ShouldBe(44);
                    restored.Waves[0].CatapultTarget2.ShouldBe(41);
                    restored.Status.ShouldBe("Scheduled");
                    restored.IsFinished.ShouldBeFalse();
                }
            }
            finally { File.Delete(path); }
        }

        [Fact]
        public void LegacyPlansUseConquestFormDefaultsForMissingTravelSettings()
        {
            var task = new ConquestTask.Task(new(1), new(2), -3, 34, CreateTask().Waves,
                Now.AddDays(1).AddHours(2), Now.AddDays(1), 0.4,
                slowestTroopSpeed: null, bootsPercent: null, artifactMultiplier: null);
            task.SlowestTroopSpeed.ShouldBe(ConquestTask.Task.DefaultSlowestTroopSpeed);
            task.BootsPercent.ShouldBe(ConquestTask.Task.DefaultBootsPercent);
            task.ArtifactMultiplier.ShouldBe(ConquestTask.Task.DefaultArtifactMultiplier);

            var plan = ConquestPlanPersistence.Capture(task);
            plan.SlowestTroopSpeed = null;
            plan.BootsPercent = null;
            plan.ArtifactMultiplier = null;
            plan.PrepareSeconds = null;
            var restored = ConquestPlanPersistence.Restore(plan, Now, ownsVillage: true);
            restored.SlowestTroopSpeed.ShouldBe(6);
            restored.BootsPercent.ShouldBe(0);
            restored.ArtifactMultiplier.ShouldBe(1);
            restored.PrepareSeconds.ShouldBe(120);
        }

        [Fact]
        public void LegacyDatabaseGainsPrepareSecondsColumnWithoutChangingExistingPlans()
        {
            var path = Path.Combine(Path.GetTempPath(), $"tbs-conquest-legacy-{Guid.NewGuid():N}.db");
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite($"Data Source={path};Pooling=False").Options;
            try
            {
                using (var context = new AppDbContext(options))
                {
                    context.InitializeConquestPlans();
                    context.ConquestPlans.Add(ConquestPlanPersistence.Capture(CreateTask()));
                    context.SaveChanges();
                    context.Database.ExecuteSqlRaw("""ALTER TABLE "ConquestPlans" DROP COLUMN "PrepareSeconds" """);
                    context.InitializeConquestPlans();
                    context.InitializeConquestPlans();
                }
                using (var context = new AppDbContext(options))
                {
                    var plan = context.ConquestPlans.Single();
                    plan.PrepareSeconds.ShouldBeNull();
                    ConquestPlanPersistence.Restore(plan, Now, true).PrepareSeconds.ShouldBe(120);
                }
            }
            finally { File.Delete(path); }
        }

        [Fact]
        public void RestoredPlanKeepsConfiguredLeadEvenWhenOriginalPreparationWasImmediate()
        {
            var send = DateTime.Now.AddMinutes(5);
            var original = new ConquestTask.Task(new(1), new(2), -3, 34, CreateTask().Waves,
                send.AddHours(1), send, 0.4, prepareSeconds: 600);
            original.PrepareAt.ShouldBeLessThan(send);
            var restored = ConquestPlanPersistence.Restore(
                ConquestPlanPersistence.Capture(original), DateTime.Now, true);
            restored.PrepareSeconds.ShouldBe(600);
            restored.PrepareAt.ShouldBe(original.PrepareAt);
            restored.ExecuteAt.ShouldBeLessThan(send);

            var futureSend = DateTime.Now.AddHours(1);
            var future = new ConquestTask.Task(new(1), new(2), -3, 34, CreateTask().Waves,
                futureSend.AddHours(1), futureSend, 0.4, prepareSeconds: 300);
            var futureRestored = ConquestPlanPersistence.Restore(
                ConquestPlanPersistence.Capture(future), DateTime.Now, true);
            futureRestored.ExecuteAt.ShouldBe(futureSend.AddSeconds(-300));
        }

        [Theory]
        [InlineData("Confirming", "Check in game")]
        [InlineData("Canceling", "Canceled")]
        [InlineData("Past", "Expired")]
        [InlineData("Attempts", "Failed")]
        [InlineData("Missing village", "Failed")]
        [InlineData("Completed", "Completed")]
        [InlineData("Failed", "Failed")]
        public void UnsafeOrFinishedPlansAreNeverRequeued(string scenario, string expectedStatus)
        {
            var plan = ConquestPlanPersistence.Capture(CreateTask());
            if (scenario == "Confirming") plan.ConfirmationAttempted = true;
            if (scenario == "Canceling") plan.CancelRequested = true;
            if (scenario == "Past") plan.SendAt = Now;
            if (scenario == "Attempts") plan.Attempts = 2;
            if (scenario is "Completed" or "Failed")
            {
                plan.IsFinished = true;
                plan.Status = scenario;
            }
            var restored = ConquestPlanPersistence.Restore(plan, Now, scenario != "Missing village");
            restored.Status.ShouldBe(expectedStatus);
            restored.IsFinished.ShouldBeTrue();
        }

        [Fact]
        public void ManagerRestoresOnceAndPersistsCancellationAcrossRestarts()
        {
            var path = Path.Combine(Path.GetTempPath(), $"tbs-conquest-queue-{Guid.NewGuid():N}.db");
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite($"Data Source={path};Pooling=False").Options;
            try
            {
                using (var context = new AppDbContext(options))
                {
                    context.Database.EnsureCreated();
                    context.Accounts.Add(new Account { Id = 1, Username = "test", Server = "https://example.com" });
                    context.Villages.Add(new Village { Id = 2, AccountId = 1, Name = "Home" });
                    context.SaveChanges();
                }
                var factory = Substitute.For<IDbContextFactory<AppDbContext>>();
                factory.CreateDbContext().Returns(_ => new AppDbContext(options));
                var logger = Substitute.For<Serilog.ILogger>();
                TaskManager CreateManager()
                {
                    var outbox = new ReportNotificationOutbox(Path.Combine(Path.GetTempPath(), $"tbs-unused-{Guid.NewGuid():N}.db"));
                    return new TaskManager(new RxQueue(factory), factory, logger,
                        new ReportMonitor(outbox, logger), new IncomingTroopsMonitor(outbox, TimeProvider.System));
                }
                var task = new ConquestTask.Task(new(1), new(2), -3, 34, CreateTask().Waves,
                    DateTime.Now.AddDays(1).AddHours(2), DateTime.Now.AddDays(1), 0.4);
                CreateManager().TryAdd(task).ShouldBeTrue();

                var restarted = CreateManager();
                restarted.RestoreConquests();
                restarted.RestoreConquests();
                var accountId = new AccountId(1);
                restarted.GetConquests(accountId).Count.ShouldBe(1);
                restarted.GetTaskList(accountId).Count.ShouldBe(1);
                restarted.GetStatus(accountId).ShouldBe(MainCore.Enums.StatusEnums.Offline);
                restarted.CancelConquest(accountId, restarted.GetConquests(accountId).Single()).ShouldBeTrue();

                var nextRestart = CreateManager();
                nextRestart.RestoreConquests();
                nextRestart.GetTaskList(accountId).ShouldBeEmpty();
                nextRestart.GetConquests(accountId).Single().Status.ShouldBe("Canceled");
            }
            finally { File.Delete(path); }
        }

        [Fact]
        public void ManagerUpdatesAndDeletesConquestPlanFromSavedHistory()
        {
            var path = Path.Combine(Path.GetTempPath(), $"tbs-conquest-edit-{Guid.NewGuid():N}.db");
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite($"Data Source={path};Pooling=False").Options;
            try
            {
                using (var context = new AppDbContext(options))
                {
                    context.Database.EnsureCreated();
                    context.InitializeConquestPlans();
                    context.Accounts.Add(new Account { Id = 1, Username = "test", Server = "https://example.com" });
                    context.Villages.Add(new Village { Id = 2, AccountId = 1, Name = "Home" });
                    context.SaveChanges();
                }

                var factory = Substitute.For<IDbContextFactory<AppDbContext>>();
                factory.CreateDbContext().Returns(_ => new AppDbContext(options));
                var logger = Substitute.For<Serilog.ILogger>();
                var outbox = new ReportNotificationOutbox(Path.Combine(Path.GetTempPath(), $"tbs-unused-{Guid.NewGuid():N}.db"));
                var manager = new TaskManager(new RxQueue(factory), factory, logger,
                    new ReportMonitor(outbox, logger), new IncomingTroopsMonitor(outbox, TimeProvider.System));
                var originalSend = DateTime.Now.AddDays(1);
                var original = new ConquestTask.Task(new(1), new(2), -3, 34, CreateTask().Waves,
                    originalSend.AddHours(2), originalSend, 0.4, prepareSeconds: 120);
                manager.TryAdd(original).ShouldBeTrue();

                var updatedSend = DateTime.Now.AddDays(2);
                var replacement = new ConquestTask.Task(
                    new(1), new(2), -8, 41,
                    [new ConquestWave([21, 0, 0, 0, 0, 0, 0, 20, 0, 0, 0], 4, 25)],
                    updatedSend.AddHours(1), updatedSend, 0.7, 5, 15, 2, 60)
                {
                    OriginName = "Changed origin",
                };
                manager.UpdateConquestPlan(new AccountId(1), original, replacement).ShouldBeTrue();
                replacement.PlanId.ShouldBe(original.PlanId);
                manager.GetConquests(new AccountId(1)).Single().ShouldBeSameAs(replacement);
                manager.GetTaskList(new AccountId(1)).OfType<ConquestTask.Task>().Single().ShouldBeSameAs(replacement);
                replacement.ExecuteAt.ShouldBe(updatedSend.AddSeconds(-60));
                using (var context = new AppDbContext(options))
                {
                    var saved = context.ConquestPlans.Single();
                    saved.TargetX.ShouldBe(-8);
                    saved.TargetY.ShouldBe(41);
                    saved.SlowestTroopSpeed.ShouldBe(5);
                    saved.BootsPercent.ShouldBe(15);
                    saved.ArtifactMultiplier.ShouldBe(2);
                    saved.PrepareSeconds.ShouldBe(60);
                }

                var duplicateSend = updatedSend.AddMinutes(10);
                var duplicate = new ConquestTask.Task(
                    replacement.AccountId, replacement.VillageId, replacement.TargetX, replacement.TargetY,
                    replacement.Waves, replacement.ArrivalAt.AddMinutes(10), duplicateSend,
                    replacement.DelaySeconds, replacement.SlowestTroopSpeed, replacement.BootsPercent,
                    replacement.ArtifactMultiplier, 150);
                manager.TryAdd(duplicate).ShouldBeTrue();
                duplicate.ExecuteAt.ShouldBe(duplicateSend.AddSeconds(-150));
                var restarted = new TaskManager(new RxQueue(factory), factory, logger,
                    new ReportMonitor(outbox, logger), new IncomingTroopsMonitor(outbox, TimeProvider.System));
                restarted.RestoreConquests();
                var restored = restarted.GetConquests(new AccountId(1));
                restored.Single(task => task.PlanId == replacement.PlanId).PrepareSeconds.ShouldBe(60);
                restored.Single(task => task.PlanId == duplicate.PlanId).PrepareSeconds.ShouldBe(150);
                restored.Single(task => task.PlanId == duplicate.PlanId).ExecuteAt.ShouldBe(duplicateSend.AddSeconds(-150));
                manager.DeleteConquest(new AccountId(1), duplicate).ShouldBeTrue();

                manager.DeleteConquest(new AccountId(1), replacement).ShouldBeTrue();
                manager.GetConquests(new AccountId(1)).ShouldBeEmpty();
                using (var context = new AppDbContext(options))
                    context.ConquestPlans.ShouldBeEmpty();

                var scheduledAgain = new ConquestTask.Task(
                    new(1), new(2), 3, 5, CreateTask().Waves,
                    DateTime.Now.AddDays(3), DateTime.Now.AddDays(3).AddHours(-1), 0.4);
                manager.TryAdd(scheduledAgain).ShouldBeTrue();
                scheduledAgain.Stage = MainCore.Enums.StageEnums.Executing;
                manager.DeleteAllConquests(new AccountId(1)).ShouldBeFalse();
                manager.GetConquests(new AccountId(1)).ShouldContain(scheduledAgain);
                using (var context = new AppDbContext(options))
                    context.ConquestPlans.Count().ShouldBe(1);
                scheduledAgain.Stage = MainCore.Enums.StageEnums.Waiting;
                manager.DeleteAllConquests(new AccountId(1)).ShouldBeTrue();
                manager.GetConquests(new AccountId(1)).ShouldBeEmpty();
                manager.GetTaskList(new AccountId(1)).OfType<ConquestTask.Task>().ShouldBeEmpty();
                using (var context = new AppDbContext(options))
                    context.ConquestPlans.ShouldBeEmpty();
            }
            finally { File.Delete(path); }
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void EditingCanceledOrMissingPlanSchedulesReplacement(bool canceled)
        {
            using var connection = new SqliteConnection("Data Source=:memory:");
            connection.Open();
            var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
            using (var context = new AppDbContext(options))
            {
                context.Database.EnsureCreated();
                context.Accounts.Add(new Account { Id = 1, Username = "test", Server = "https://example.com" });
                context.Villages.Add(new Village { Id = 2, AccountId = 1, Name = "Home" });
                context.SaveChanges();
            }
            var factory = Substitute.For<IDbContextFactory<AppDbContext>>();
            factory.CreateDbContext().Returns(_ => new AppDbContext(options));
            var logger = Substitute.For<Serilog.ILogger>();
            var outbox = new ReportNotificationOutbox(Path.Combine(Path.GetTempPath(), $"tbs-unused-{Guid.NewGuid():N}.db"));
            var manager = new TaskManager(new RxQueue(factory), factory, logger,
                new ReportMonitor(outbox, logger), new IncomingTroopsMonitor(outbox, TimeProvider.System));
            var accountId = new AccountId(1);
            var send = DateTime.Now.AddDays(1);
            var original = new ConquestTask.Task(accountId, new(2), -3, 34, CreateTask().Waves,
                send.AddHours(1), send, 0.4);
            manager.TryAdd(original).ShouldBeTrue();
            if (canceled)
                manager.CancelConquest(accountId, original).ShouldBeTrue();
            else
                manager.GetTaskQueue(accountId).Tasks.Remove(original).ShouldBeTrue();

            manager.CanEditConquestPlan(accountId, original).ShouldBeTrue();
            var replacement = new ConquestTask.Task(accountId, new(2), -4, 34, original.Waves,
                send.AddHours(2), send.AddHours(1), 0.4);
            manager.UpdateConquestPlan(accountId, original, replacement).ShouldBeTrue();
            manager.GetTaskList(accountId).OfType<ConquestTask.Task>().Single().ShouldBeSameAs(replacement);
            manager.GetConquests(accountId).Single().ShouldBeSameAs(replacement);
            using var saved = new AppDbContext(options);
            saved.ConquestPlans.Single().Status.ShouldBe("Scheduled");
            original.ConfirmationAttempted = true;
            manager.CanEditConquestPlan(accountId, original).ShouldBeFalse();
        }

        [Fact]
        public void AccountRestartPreservesScheduledConquestAndRemovesOtherTasks()
        {
            using var connection = new SqliteConnection("Data Source=:memory:");
            connection.Open();
            var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
            using (var context = new AppDbContext(options))
            {
                context.Database.EnsureCreated();
                context.Accounts.Add(new Account { Id = 1, Username = "test", Server = "https://example.com" });
                context.Villages.Add(new Village { Id = 2, AccountId = 1, Name = "Home" });
                context.SaveChanges();
            }
            var factory = Substitute.For<IDbContextFactory<AppDbContext>>();
            factory.CreateDbContext().Returns(_ => new AppDbContext(options));
            var logger = Substitute.For<Serilog.ILogger>();
            var outbox = new ReportNotificationOutbox(Path.Combine(Path.GetTempPath(), $"tbs-unused-{Guid.NewGuid():N}.db"));
            var manager = new TaskManager(new RxQueue(factory), factory, logger,
                new ReportMonitor(outbox, logger), new IncomingTroopsMonitor(outbox, TimeProvider.System));
            var accountId = new AccountId(1);
            var send = DateTime.Now.AddDays(1);
            var task = new ConquestTask.Task(accountId, new(2), -3, 34, CreateTask().Waves,
                send.AddHours(1), send, 0.4);
            manager.TryAdd(task).ShouldBeTrue();
            var completed = new ConquestTask.Task(accountId, new(2), -4, 34, CreateTask().Waves,
                send.AddHours(1), send, 0.4);
            manager.TryAdd(completed).ShouldBeTrue();
            completed.Status = "Completed";
            completed.IsFinished = true;
            completed.Persist?.Invoke();
            manager.Add(new SleepTask.Task(accountId));

            manager.Clear(accountId);

            manager.GetTaskList(accountId).Single().ShouldBeSameAs(task);
            task.CancelRequested.ShouldBeFalse();
            task.IsFinished.ShouldBeFalse();
            manager.GetConquests(accountId).ShouldContain(completed);
            using var saved = new AppDbContext(options);
            saved.ConquestPlans.Single(plan => plan.Id == task.PlanId).Status.ShouldBe("Scheduled");
        }
    }
}
