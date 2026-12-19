using MainCore.Commands.Misc;
using MainCore.Behaviors;
using MainCore.Entities;
using MainCore.Enums;
using MainCore.Infrasturecture.Extensions;
using MainCore.Infrasturecture.Persistence;
using MainCore.Services;
using MainCore.Tasks;
using MainCore.UI.Models.Input;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using ReactiveUI.Builder;

namespace MainCore.Test
{
    public sealed class SleepFarmListTest
    {
        [Theory]
        [InlineData(false, false, false)]
        [InlineData(true, false, false)]
        [InlineData(true, true, false)]
        [InlineData(false, true, false)]
        [InlineData(false, true, true)]
        public async Task SleepUsesEachAccountsSettingAndPreservesSchedule(bool keep, bool otherKeeps, bool missingSetting)
        {
            await using var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
            using var database = new AppDbContext(options);
            database.Database.EnsureCreated();
            database.Accounts.AddRange(
                new Account { Id = 1, Username = "one", Server = "https://example.com" },
                new Account { Id = 2, Username = "two", Server = "https://example.com" });
            database.SaveChanges();
            database.FillAccountSettings();
            database.SaveAccountSetting(new(1), new() { [AccountSettingEnums.KeepFarmListDuringSleep] = keep ? 1 : 0 });
            database.SaveAccountSetting(new(2), new() { [AccountSettingEnums.KeepFarmListDuringSleep] = otherKeeps ? 1 : 0 });
            if (missingSetting)
                database.AccountsSetting.Where(x => x.AccountId == 1 && x.Setting == AccountSettingEnums.KeepFarmListDuringSleep)
                    .ExecuteDelete();

            var factory = Substitute.For<IDbContextFactory<AppDbContext>>();
            factory.CreateDbContext().Returns(_ => new AppDbContext(options));
            var logger = Substitute.For<Serilog.ILogger>();
            var outbox = new ReportNotificationOutbox(Path.Combine(Path.GetTempPath(), $"tbs-unused-{Guid.NewGuid():N}.db"));
            var manager = new TaskManager(new RxQueue(factory), factory, logger,
                new ReportMonitor(outbox, logger), new IncomingTroopsMonitor(outbox, TimeProvider.System));
            var scheduled = DateTime.Now.AddHours(2);
            var farm = new StartFarmListTask.Task(new(1)) { ExecuteAt = scheduled };
            var otherFarm = new StartFarmListTask.Task(new(2)) { ExecuteAt = scheduled };
            manager.Add(farm);
            manager.Add(otherFarm);
            var browser = Substitute.For<IChromeBrowser>();
            var notifier = new SleepNotificationService(factory, outbox, logger);
            var openBrowser = new OpenBrowserCommand.Handler(
                new OpenBrowserCommand.HandleBehavior(new OpenBrowserCommand(browser, factory)),
                new CommandLoggingBehavior<OpenBrowserCommand.Command, ValueTuple>(logger),
                new AccountDataLoggingBehavior<OpenBrowserCommand.Command, ValueTuple>(new DataService()));
            var handler = new SleepTask.HandleBehavior(
                new SleepTask(factory, browser, logger, openBrowser, manager, notifier));
            var sleep = new SleepTask.Task(new(1));
            sleep.RequestWakeUp(DateTimeOffset.Now.AddSeconds(-1), null);

            // With no access configured, wake-up stops before any network call.
            var result = await handler.HandleAsync(sleep, CancellationToken.None);
            result.IsFailed.ShouldBeTrue();
            await browser.Received(1).Shutdown();
            var tasks = manager.GetTaskList(new(1)).OfType<StartFarmListTask.Task>().ToList();
            tasks.Count.ShouldBe(keep ? 1 : 0);
            if (keep)
            {
                tasks.Single().ShouldBeSameAs(farm);
                farm.ExecuteAt.ShouldBe(scheduled);
            }
            manager.GetTaskList(new(2)).OfType<StartFarmListTask.Task>().Single().ShouldBeSameAs(otherFarm);
            otherFarm.ExecuteAt.ShouldBe(scheduled);
        }

        [Fact]
        public void SettingDefaultsOffAndRoundTripsIndependently()
        {
            RxAppBuilder.CreateReactiveUIBuilder().WithCoreServices().BuildApp();
            AppDbContext.AccountDefaultSettings[AccountSettingEnums.KeepFarmListDuringSleep].ShouldBe(0);
            var input = new AccountSettingInput();
            input.Set([]);
            input.KeepFarmListDuringSleep.ShouldBeFalse();
            input.KeepFarmListDuringSleep = true;
            var saved = input.Get();
            saved[AccountSettingEnums.KeepFarmListDuringSleep].ShouldBe(1);
            input.Set(saved);
            input.KeepFarmListDuringSleep.ShouldBeTrue();
            input.Set([]);
            input.KeepFarmListDuringSleep.ShouldBeFalse();
        }
    }
}
