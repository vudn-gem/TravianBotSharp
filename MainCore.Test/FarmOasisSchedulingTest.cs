using MainCore.Entities;
using MainCore.Enums;
using MainCore.Infrasturecture.Persistence;
using MainCore.Services;
using MainCore.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace MainCore.Test
{
    public sealed class FarmOasisSchedulingTest
    {
        [Fact]
        public void QueuesOneFarmAtATimeAndEnablesStartAllOnlyAfterTheLastFarm()
        {
            using var connection = new SqliteConnection("Data Source=:memory:");
            connection.Open();
            var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
            using (var context = new AppDbContext(options))
            {
                context.Database.EnsureCreated();
                context.Accounts.Add(new Account { Id = 1, Username = "one", Server = "https://example.com" });
                context.FarmLists.AddRange(
                    new Farm { Id = 20, AccountId = 1, Name = "second" },
                    new Farm { Id = 10, AccountId = 1, Name = "first" });
                context.FarmOasisSettings.AddRange(
                    new FarmOasisSetting { FarmId = 10 },
                    new FarmOasisSetting { FarmId = 20 });
                context.AccountsSetting.Add(new AccountSetting
                {
                    AccountId = 1,
                    Setting = AccountSettingEnums.UseStartAllButton,
                    Value = 0,
                });
                context.SaveChanges();
            }
            var factory = Substitute.For<IDbContextFactory<AppDbContext>>();
            factory.CreateDbContext().Returns(_ => new AppDbContext(options));
            var logger = Substitute.For<Serilog.ILogger>();
            var outbox = new ReportNotificationOutbox(
                Path.Combine(Path.GetTempPath(), $"tbs-unused-{Guid.NewGuid():N}.db"));
            var manager = new TaskManager(new RxQueue(factory), factory, logger,
                new ReportMonitor(outbox, logger), new IncomingTroopsMonitor(outbox, TimeProvider.System));
            var accountId = new AccountId(1);
            var interveningTask = new StartFarmListTask.Task(accountId)
            {
                ExecuteAt = DateTime.Now.AddMinutes(-1),
            };
            manager.Add(interveningTask);

            manager.ScheduleFarmOasis(accountId, activate: false, synchronize: true).ShouldBeNull();
            var first = manager.GetTaskList(accountId).OfType<CheckFarmTargetOasisTask.Task>().Single();
            first.FarmId.ShouldBe(new FarmId(10));
            first.Synchronize.ShouldBeTrue();
            first.ScheduleId.ShouldNotBeNull();

            manager.Remove(accountId, first);
            manager.CompleteFarmOasisSchedule(first, succeeded: true);
            var second = manager.GetTaskList(accountId).OfType<CheckFarmTargetOasisTask.Task>().Single();
            second.FarmId.ShouldBe(new FarmId(20));
            second.ExecuteAt.ShouldBeGreaterThan(interveningTask.ExecuteAt);
            using (var context = new AppDbContext(options))
                context.AccountsSetting.Single(x => x.AccountId == 1 &&
                    x.Setting == AccountSettingEnums.UseStartAllButton).Value.ShouldBe(0);

            manager.Remove(accountId, second);
            manager.CompleteFarmOasisSchedule(second, succeeded: true);
            using (var context = new AppDbContext(options))
                context.AccountsSetting.Single(x => x.AccountId == 1 &&
                    x.Setting == AccountSettingEnums.UseStartAllButton).Value.ShouldBe(1);
            manager.GetTaskList(accountId).OfType<CheckFarmTargetOasisTask.Task>().ShouldBeEmpty();
        }

        [Fact]
        public void FailedFarmStopsScheduleWithoutEnablingStartAll()
        {
            using var connection = new SqliteConnection("Data Source=:memory:");
            connection.Open();
            var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
            using (var context = new AppDbContext(options))
            {
                context.Database.EnsureCreated();
                context.Accounts.Add(new Account { Id = 1, Username = "one", Server = "https://example.com" });
                context.FarmLists.AddRange(
                    new Farm { Id = 10, AccountId = 1, Name = "first" },
                    new Farm { Id = 20, AccountId = 1, Name = "second" });
                context.FarmOasisSettings.AddRange(
                    new FarmOasisSetting { FarmId = 10 },
                    new FarmOasisSetting { FarmId = 20 });
                context.SaveChanges();
            }
            var factory = Substitute.For<IDbContextFactory<AppDbContext>>();
            factory.CreateDbContext().Returns(_ => new AppDbContext(options));
            var logger = Substitute.For<Serilog.ILogger>();
            var outbox = new ReportNotificationOutbox(
                Path.Combine(Path.GetTempPath(), $"tbs-unused-{Guid.NewGuid():N}.db"));
            var manager = new TaskManager(new RxQueue(factory), factory, logger,
                new ReportMonitor(outbox, logger), new IncomingTroopsMonitor(outbox, TimeProvider.System));
            var accountId = new AccountId(1);

            manager.ScheduleFarmOasis(accountId, activate: false, synchronize: false).ShouldBeNull();
            var first = manager.GetTaskList(accountId).OfType<CheckFarmTargetOasisTask.Task>().Single();
            manager.Remove(accountId, first);
            manager.CompleteFarmOasisSchedule(first, succeeded: false, "scan failed");

            manager.GetTaskList(accountId).OfType<CheckFarmTargetOasisTask.Task>().ShouldBeEmpty();
            using var verify = new AppDbContext(options);
            verify.AccountsSetting.Any(x => x.AccountId == 1 &&
                x.Setting == AccountSettingEnums.UseStartAllButton && x.Value == 1).ShouldBeFalse();
        }

        [Fact]
        public void SelectedFarmsAppendInOrderWithIndependentActionsAndNoPendingDuplicates()
        {
            using var fixture = new ScheduleFixture();
            var manager = fixture.Manager;
            var account = new AccountId(1);
            var other = new StartFarmListTask.Task(account) { ExecuteAt = DateTime.Now.AddMinutes(-1) };
            manager.Add(other);

            manager.ScheduleFarmOasis(account, new FarmId(20), false, false).ShouldBeNull();
            var first = manager.GetTaskList(account).OfType<CheckFarmTargetOasisTask.Task>().Single();
            manager.ScheduleFarmOasis(account, new FarmId(10), true, false).ShouldBeNull();
            manager.ScheduleFarmOasis(account, new FarmId(20), false, true).ShouldBeNull();
            manager.ScheduleFarmOasis(account, new FarmId(20), true, true).ShouldNotBeNull();
            manager.ScheduleFarmOasis(account, new FarmId(20), false, false).ShouldNotBeNull();
            manager.ScheduleFarmOasis(account, new FarmId(10), true, false).ShouldNotBeNull();
            manager.ScheduleFarmOasis(account, false, false).ShouldNotBeNull();
            manager.GetTaskList(account).OfType<CheckFarmTargetOasisTask.Task>().Count().ShouldBe(1);

            manager.Remove(account, first);
            manager.CompleteFarmOasisSchedule(first, true);
            var second = manager.GetTaskList(account).OfType<CheckFarmTargetOasisTask.Task>().Single();
            second.FarmId.ShouldBe(new FarmId(10));
            second.Activate.ShouldBeTrue();
            second.Synchronize.ShouldBeFalse();
            second.ExecuteAt.ShouldBeGreaterThan(other.ExecuteAt);
            fixture.StartAllEnabled(1).ShouldBeFalse();
            manager.ScheduleFarmOasis(account, new FarmId(20), false, false).ShouldBeNull();
            manager.CompleteFarmOasisSchedule(first, true);
            manager.GetTaskList(account).OfType<CheckFarmTargetOasisTask.Task>().Single().ShouldBeSameAs(second);

            manager.Remove(account, second);
            manager.CompleteFarmOasisSchedule(second, true);
            var third = manager.GetTaskList(account).OfType<CheckFarmTargetOasisTask.Task>().Single();
            third.FarmId.ShouldBe(new FarmId(20));
            third.Synchronize.ShouldBeTrue();
            manager.Remove(account, third);
            manager.CompleteFarmOasisSchedule(third, true);
            var fourth = manager.GetTaskList(account).OfType<CheckFarmTargetOasisTask.Task>().Single();
            fourth.FarmId.ShouldBe(new FarmId(20));
            fourth.Activate.ShouldBeFalse();
            fourth.Synchronize.ShouldBeFalse();
            fixture.StartAllEnabled(1).ShouldBeFalse();
            manager.Remove(account, fourth);
            manager.CompleteFarmOasisSchedule(fourth, true);
            fixture.StartAllEnabled(1).ShouldBeTrue();
            manager.ScheduleFarmOasis(account, new FarmId(10), false, false).ShouldBeNull();
        }

        [Fact]
        public void SelectedActionCanBeAppendedToAnAllFarmSchedule()
        {
            using var fixture = new ScheduleFixture();
            var manager = fixture.Manager;
            var account = new AccountId(2);
            manager.ScheduleFarmOasis(account, false, false).ShouldBeNull();
            manager.ScheduleFarmOasis(account, new FarmId(30), false, false).ShouldNotBeNull();
            manager.ScheduleFarmOasis(account, new FarmId(30), true, false).ShouldBeNull();
            var first = manager.GetTaskList(account).OfType<CheckFarmTargetOasisTask.Task>().Single();
            manager.Remove(account, first);
            manager.CompleteFarmOasisSchedule(first, true);
            fixture.StartAllEnabled(2).ShouldBeFalse();
            var second = manager.GetTaskList(account).OfType<CheckFarmTargetOasisTask.Task>().Single();
            second.FarmId.ShouldBe(new FarmId(30));
            second.Activate.ShouldBeTrue();
            manager.Remove(account, second);
            manager.CompleteFarmOasisSchedule(second, true);
            fixture.StartAllEnabled(2).ShouldBeTrue();
        }

        [Fact]
        public void SelectedScheduleValidatesOwnershipAndSettingsAndIsIsolatedByAccount()
        {
            using var fixture = new ScheduleFixture();
            var manager = fixture.Manager;
            var first = new AccountId(1);
            var second = new AccountId(2);
            manager.ScheduleFarmOasis(first, new FarmId(30), false, false).ShouldNotBeNull();
            manager.ScheduleFarmOasis(first, new FarmId(40), false, false).ShouldNotBeNull();
            manager.ScheduleFarmOasis(AccountId.Empty, new FarmId(10), false, false).ShouldNotBeNull();
            manager.ScheduleFarmOasis(first, new FarmId(10), false, false).ShouldBeNull();
            manager.ScheduleFarmOasis(second, new FarmId(30), true, false).ShouldBeNull();
            manager.GetTaskList(first).OfType<CheckFarmTargetOasisTask.Task>().Single().FarmId.ShouldBe(new FarmId(10));
            manager.GetTaskList(second).OfType<CheckFarmTargetOasisTask.Task>().Single().FarmId.ShouldBe(new FarmId(30));
        }

        [Fact]
        public void ClearAndFailureDiscardPendingEntriesAndIgnoreStaleCompletions()
        {
            using var fixture = new ScheduleFixture();
            var manager = fixture.Manager;
            var account = new AccountId(1);
            manager.ScheduleFarmOasis(account, new FarmId(10), false, false).ShouldBeNull();
            manager.ScheduleFarmOasis(account, new FarmId(20), false, true).ShouldBeNull();
            var old = manager.GetTaskList(account).OfType<CheckFarmTargetOasisTask.Task>().Single();
            manager.Clear(account);
            manager.CompleteFarmOasisSchedule(old, true);
            manager.GetTaskList(account).OfType<CheckFarmTargetOasisTask.Task>().ShouldBeEmpty();
            fixture.StartAllEnabled(1).ShouldBeFalse();

            manager.ScheduleFarmOasis(account, new FarmId(20), true, false).ShouldBeNull();
            manager.ScheduleFarmOasis(account, new FarmId(10), false, true).ShouldBeNull();
            var current = manager.GetTaskList(account).OfType<CheckFarmTargetOasisTask.Task>().Single();
            manager.CompleteFarmOasisSchedule(old, true);
            manager.Remove(account, current);
            manager.CompleteFarmOasisSchedule(current, false, "scan failed");
            manager.GetTaskList(account).OfType<CheckFarmTargetOasisTask.Task>().ShouldBeEmpty();
            fixture.StartAllEnabled(1).ShouldBeFalse();
            manager.ScheduleFarmOasis(account, new FarmId(10), false, true).ShouldBeNull();
        }

        [Fact]
        public void DirectTaskDoesNotUpdateScheduledTaskAndExistingDirectTaskBlocksNewSchedule()
        {
            using var fixture = new ScheduleFixture();
            var manager = fixture.Manager;
            var account = new AccountId(1);
            manager.ScheduleFarmOasis(account, new FarmId(10), false, false).ShouldBeNull();
            var scheduled = manager.GetTaskList(account).OfType<CheckFarmTargetOasisTask.Task>().Single();
            var originalTime = scheduled.ExecuteAt;
            var direct = new CheckFarmTargetOasisTask.Task(account, new FarmId(10)) { ExecuteAt = DateTime.Now.AddHours(1) };
            manager.AddOrUpdate(direct);
            manager.GetTaskList(account).OfType<CheckFarmTargetOasisTask.Task>().Count().ShouldBe(2);
            scheduled.ExecuteAt.ShouldBe(originalTime);
            manager.Remove(account, scheduled);
            manager.CompleteFarmOasisSchedule(scheduled, true);
            manager.ScheduleFarmOasis(account, new FarmId(20), false, false).ShouldNotBeNull();
        }

        private sealed class ScheduleFixture : IDisposable
        {
            private readonly SqliteConnection _connection = new("Data Source=:memory:");
            private readonly DbContextOptions<AppDbContext> _options;
            public TaskManager Manager { get; }

            public ScheduleFixture()
            {
                _connection.Open();
                _options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options;
                using (var context = new AppDbContext(_options))
                {
                    context.Database.EnsureCreated();
                    context.Accounts.AddRange(
                        new Account { Id = 1, Username = "one", Server = "https://example.com" },
                        new Account { Id = 2, Username = "two", Server = "https://example.com" });
                    context.FarmLists.AddRange(
                        new Farm { Id = 10, AccountId = 1, Name = "first" },
                        new Farm { Id = 20, AccountId = 1, Name = "second" },
                        new Farm { Id = 30, AccountId = 2, Name = "other account" },
                        new Farm { Id = 40, AccountId = 1, Name = "missing settings" });
                    context.FarmOasisSettings.AddRange(
                        new FarmOasisSetting { FarmId = 10 },
                        new FarmOasisSetting { FarmId = 20 },
                        new FarmOasisSetting { FarmId = 30 });
                    context.SaveChanges();
                }
                var factory = Substitute.For<IDbContextFactory<AppDbContext>>();
                factory.CreateDbContext().Returns(_ => new AppDbContext(_options));
                var logger = Substitute.For<Serilog.ILogger>();
                var outbox = new ReportNotificationOutbox(
                    Path.Combine(Path.GetTempPath(), $"tbs-unused-{Guid.NewGuid():N}.db"));
                Manager = new TaskManager(new RxQueue(factory), factory, logger,
                    new ReportMonitor(outbox, logger), new IncomingTroopsMonitor(outbox, TimeProvider.System));
            }

            public bool StartAllEnabled(int accountId)
            {
                using var context = new AppDbContext(_options);
                return context.AccountsSetting.Any(x => x.AccountId == accountId &&
                    x.Setting == AccountSettingEnums.UseStartAllButton && x.Value == 1);
            }

            public void Dispose() => _connection.Dispose();
        }
    }
}
