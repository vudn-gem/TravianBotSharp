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
    }
}
