using FluentResults;
using Immediate.Handlers.Shared;
using MainCore.Commands.Features.UseHeroItem;
using MainCore.Commands.Navigate;
using MainCore.Entities;
using MainCore.Enums;
using MainCore.Errors;
using MainCore.Infrasturecture.Extensions;
using MainCore.Infrasturecture.Persistence;
using MainCore.Parsers;
using MainCore.Services;
using MainCore.Tasks;
using MainCore.Test.Parsers;
using MainCore.UI.Models.Input;
using MainCore.UI.ViewModels.Tabs.Villages;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Playwright;
using ReactiveUI.Builder;

namespace MainCore.Test
{
    public sealed class CelebrationTaskTest(PlaywrightFixture fixture) : ParserTestBase(fixture)
    {
        [Theory]
        [InlineData("small")]
        [InlineData("great")]
        [InlineData("queue")]
        [InlineData("low-level")]
        [InlineData("missing")]
        [InlineData("blocked")]
        [InlineData("hero-off")]
        [InlineData("hero-insufficient")]
        [InlineData("hero-success")]
        [InlineData("hero-great-success")]
        [InlineData("hero-unrelated")]
        [InlineData("changed")]
        [InlineData("wrong-action")]
        [InlineData("ambiguous")]
        [InlineData("click-failure")]
        [InlineData("no-confirmation")]
        [InlineData("disabled")]
        public async Task RespectsSettingsQueueResourcesAndConfirmation(string scenario)
        {
            await using var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
            using var database = new AppDbContext(options);
            database.Database.EnsureCreated();
            database.Accounts.Add(new Account { Id = 1, Username = "test", Server = "https://example.com" });
            database.Villages.Add(new Village { Id = 1, AccountId = 1, Name = "Origin" });
            database.SaveChanges();
            database.FillVillageSettings();
            var great = scenario is "great" or "low-level" or "hero-great-success";
            database.SaveVillageSetting(new(1), new()
            {
                [VillageSettingEnums.CelebrationEnable] = scenario == "disabled" ? 0 : 1,
                [VillageSettingEnums.CelebrationGreat] = great ? 1 : 0,
                [VillageSettingEnums.CelebrationUseHeroResources] =
                    scenario is "hero-insufficient" or "hero-success" or "hero-great-success" or "hero-unrelated" ? 1 : 0,
            });
            database.SaveChanges();
            var factory = Substitute.For<IDbContextFactory<AppDbContext>>();
            factory.CreateDbContext().Returns(_ => new AppDbContext(options));

            await using var context = await CreateContextAsync();
            var page = await context.NewPageAsync();
            var blocked = scenario is "blocked" or "hero-off" or "hero-insufficient" or "hero-success" or "hero-great-success" or "hero-unrelated";
            var smallAction = scenario == "wrong-action" ? 2 : 1;
            var smallButton = Button(smallAction, "small");
            if (scenario == "ambiguous") smallButton += Button(1, "duplicate");
            var message = scenario == "hero-unrelated" ? "Requirements not met" :
                "Enough resources on 12/20 at 02:43.<span class='timer' value='1800'></span>";
            var unavailable = blocked
                ? $"<div class='resourceWrapper charges'><div class='resource transfer fillUp'></div></div><div class='cta' id='cta'></div><div class='errorMessage'>{message}</div>"
                : $"<div class='cta' id='cta'>{smallButton}</div>";
            var small = scenario == "hero-great-success" ? $"<div class='cta'>{smallButton}</div>" : unavailable;
            var greatRow = scenario == "hero-great-success" ? unavailable : $"<div class='cta'>{Button(2, "great")}</div>";
            var queue = scenario == "queue" ? Queue(3600) : "";
            await page.SetContentAsync($"""
                <div id="build" class="gid24 level{(scenario == "low-level" ? 9 : 10)}">
                <div class="build_details researches">{(scenario == "low-level" ? "" :
                    $"<div class='research'>{small}</div><div class='research'>{greatRow}</div>")}</div>{queue}</div>
                """);

            var browser = Substitute.For<IChromeBrowser>();
            browser.CurrentPage.Returns(page);
            string? clicked = null;
            browser.Click(Arg.Any<ILocator>(), Arg.Any<string>()).Returns(async call =>
            {
                clicked = await call.Arg<ILocator>().GetAttributeAsync("id");
                if (scenario == "click-failure") return Retry.Error;
                if (scenario != "no-confirmation")
                    await page.EvaluateAsync($"() => document.querySelector('#build').insertAdjacentHTML('beforeend', `{Queue(7200)}`)");
                return Result.Ok();
            });
            browser.Wait(Arg.Any<ILocator>(), Arg.Any<string>()).Returns(Result.Ok());
            var navigate = Substitute.For<IHandler<ToBuildingByTypeCommand.Command, Result>>();
            navigate.HandleAsync(Arg.Any<ToBuildingByTypeCommand.Command>(), Arg.Any<CancellationToken>()).Returns(_ =>
            {
                if (scenario == "changed")
                {
                    database.SaveVillageSetting(new(1), new() { [VillageSettingEnums.CelebrationGreat] = 1 });
                    database.SaveChanges();
                }
                return scenario == "missing" ? Result.Fail(MissingBuilding.Error(BuildingEnums.TownHall)) : Result.Ok();
            });
            var hero = Substitute.For<IHandler<UseSmithyHeroResourceCommand.Command, Result>>();
            async Task<Result> Transfer()
            {
                if (scenario == "hero-insufficient") return Result.Fail(new SmithyHeroResourcesUnavailable());
                await page.EvaluateAsync($"() => document.querySelector('#cta').innerHTML = `{Button(great ? 2 : 1, great ? "great" : "small")}`");
                return Result.Ok();
            }
            hero.HandleAsync(Arg.Any<UseSmithyHeroResourceCommand.Command>(), Arg.Any<CancellationToken>())
                .Returns(_ => new ValueTask<Result>(Transfer()));
            var task = new CelebrationTask.Task(new(1), new(1));
            var start = task.ExecuteAt;
            var handler = new CelebrationTask.HandleBehavior(
                new CelebrationTask(factory, navigate, hero, browser, Substitute.For<Serilog.ILogger>()));
            var result = await handler.HandleAsync(task, CancellationToken.None);

            if (scenario is "missing" or "low-level") result.HasError<Skip>().ShouldBeTrue();
            else if (scenario is "wrong-action" or "ambiguous" or "click-failure" or "no-confirmation")
                result.HasError<Stop>().ShouldBeTrue();
            else result.IsSuccess.ShouldBeTrue();
            clicked.ShouldBe(scenario switch
            {
                "small" or "hero-success" or "click-failure" or "no-confirmation" => "small",
                "great" or "hero-great-success" => "great",
                _ => null
            });
            if (scenario is "hero-insufficient" or "hero-success" or "hero-great-success")
                await hero.Received(1).HandleAsync(Arg.Any<UseSmithyHeroResourceCommand.Command>(), Arg.Any<CancellationToken>());
            else await hero.DidNotReceive().HandleAsync(Arg.Any<UseSmithyHeroResourceCommand.Command>(), Arg.Any<CancellationToken>());
            if (scenario == "queue") (task.ExecuteAt - start).TotalSeconds.ShouldBeInRange(3599, 3602);
            if (scenario is "small" or "great" or "hero-success" or "hero-great-success")
                (task.ExecuteAt - start).TotalSeconds.ShouldBeInRange(7199, 7202);
            if (scenario is "blocked" or "hero-off" or "hero-insufficient")
                (task.ExecuteAt - start).TotalSeconds.ShouldBeInRange(1799, 1802);
        }

        [Fact]
        public async Task ParsesDatesAndRejectsInvalidCountdowns()
        {
            await using var context = await CreateContextAsync();
            var page = await context.NewPageAsync();
            await page.SetContentAsync("""
                <div id="build" class="gid24 level1"><div class="build_details researches">
                <div class="research"><div class="errorMessage">Enough resources on 01/01 at 00:01.</div></div>
                </div></div>
                """);
            var state = await CelebrationParser.Read(page, false);
            state.IsSuccess.ShouldBeTrue();
            var now = new DateTime(2026, 12, 19, 18, 30, 30);
            (await CelebrationParser.ResourceWait(state.Value, now))
                .ShouldBe(new DateTime(2027, 1, 1, 0, 2, 0).Subtract(now));
            await page.EvaluateAsync($"() => document.querySelector('#build').insertAdjacentHTML('beforeend', `{Queue(-1)}`)");
            (await CelebrationParser.Read(page, false)).IsFailed.ShouldBeTrue();
        }

        [Fact]
        public void CelebrationSettingsDefaultOffAndRoundTrip()
        {
            RxAppBuilder.CreateReactiveUIBuilder().WithCoreServices().BuildApp();
            var settings = AppDbContext.VillageDefaultSettings.ToDictionary();
            settings[VillageSettingEnums.CelebrationEnable].ShouldBe(0);
            settings[VillageSettingEnums.CelebrationGreat].ShouldBe(0);
            settings[VillageSettingEnums.CelebrationUseHeroResources].ShouldBe(0);
            settings[VillageSettingEnums.CelebrationQueueTwoGreat].ShouldBe(0);
            settings[VillageSettingEnums.CelebrationEnable] = 1;
            settings[VillageSettingEnums.CelebrationGreat] = 1;
            settings[VillageSettingEnums.CelebrationUseHeroResources] = 1;
            settings[VillageSettingEnums.CelebrationQueueTwoGreat] = 1;
            var input = new VillageSettingInput();
            input.Set(settings);
            var saved = input.Get();
            saved[VillageSettingEnums.CelebrationEnable].ShouldBe(1);
            saved[VillageSettingEnums.CelebrationGreat].ShouldBe(1);
            saved[VillageSettingEnums.CelebrationUseHeroResources].ShouldBe(1);
            saved[VillageSettingEnums.CelebrationQueueTwoGreat].ShouldBe(1);
        }

        [Theory]
        [InlineData("empty-plus", true, 2, 3601)]
        [InlineData("empty-plus", false, 2, 3601)]
        [InlineData("one-plus", true, 1, 3601)]
        [InlineData("one-plus", false, 1, 3601)]
        [InlineData("two-plus", true, 0, 3601)]
        [InlineData("two-plus", false, 0, 3601)]
        [InlineData("empty-no-plus", true, 1, 3601)]
        [InlineData("empty-no-plus", false, 1, 3601)]
        [InlineData("one-no-plus", true, 0, 3601)]
        [InlineData("one-no-plus", false, 0, 3601)]
        [InlineData("one-no-plus-shortage", true, 0, 3601)]
        [InlineData("one-no-plus-shortage", false, 0, 3601)]
        [InlineData("one-shortage", true, 0, 1801)]
        [InlineData("one-shortage", false, 0, 1801)]
        [InlineData("one-hero", true, 1, 3601)]
        [InlineData("one-hero", false, 1, 3601)]
        [InlineData("one-no-confirmation", true, 1, 0)]
        [InlineData("one-no-confirmation", false, 1, 0)]
        [InlineData("one-disabled", true, 0, 3601)]
        [InlineData("one-disabled", false, 0, 3601)]
        public async Task QueuesSelectedCelebrationsOnlyWhenAvailable(string scenario, bool great, int expectedClicks, int expectedSeconds)
        {
            await using var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
            using var database = new AppDbContext(options);
            database.Database.EnsureCreated();
            database.Accounts.Add(new Account { Id = 1, Username = "test", Server = "https://example.com" });
            database.Villages.Add(new Village { Id = 1, AccountId = 1, Name = "Origin" });
            database.SaveChanges();
            database.FillVillageSettings();
            database.SaveVillageSetting(new(1), new()
            {
                [VillageSettingEnums.CelebrationEnable] = 1,
                [VillageSettingEnums.CelebrationGreat] = great ? 1 : 0,
                [VillageSettingEnums.CelebrationQueueTwoGreat] = scenario == "one-disabled" ? 0 : 1,
                [VillageSettingEnums.CelebrationUseHeroResources] = scenario is "one-hero" or "one-no-plus-shortage" ? 1 : 0,
            });
            database.SaveChanges();
            var factory = Substitute.For<IDbContextFactory<AppDbContext>>();
            factory.CreateDbContext().Returns(_ => new AppDbContext(options));
            await using var context = await CreateContextAsync();
            var page = await context.NewPageAsync();
            var initialCount = scenario.StartsWith("empty") ? 0 : scenario == "two-plus" ? 2 : 1;
            var queue = initialCount == 0 ? "" : Queue(3600);
            if (initialCount == 2) queue = $"<table class='under_progress'><tbody>{QueueRow(3600)}{QueueRow(7200)}</tbody></table>";
            var blocked = scenario is "one-no-plus" or "one-no-plus-shortage" or "one-shortage" or "one-hero";
            var reason = scenario == "one-no-plus" ? "There is already a celebration going on." :
                "Enough resources on 12/20 at 02:43.<span class='timer' value='1800'></span>";
            var selectedContent = blocked
                ? $"<div class='resourceWrapper charges'><div class='resource transfer fillUp'></div></div><div class='cta' id='cta'></div><div class='errorMessage'>{reason}</div>" +
                  (scenario == "one-no-plus-shortage" ? "<div class='errorMessage'>There is already a celebration going on.</div>" : "")
                : $"<div class='cta' id='cta'>{Button(great ? 2 : 1, great ? "great" : "small")}</div>";
            var smallContent = great ? $"<div class='cta'>{Button(1, "small")}</div>" : selectedContent;
            var greatContent = great ? selectedContent : $"<div class='cta'>{Button(2, "great")}</div>";
            await page.SetContentAsync($"""
                <div id="build" class="gid24 level{(great ? 10 : 1)}"><div class="build_details researches">
                <div class="research">{smallContent}</div>
                {(great ? $"<div class='research'>{greatContent}</div>" : "")}</div>{queue}</div>
                """);
            var browser = Substitute.For<IChromeBrowser>();
            browser.CurrentPage.Returns(page);
            var clicks = 0;
            browser.Click(Arg.Any<ILocator>(), Arg.Any<string>()).Returns(async _ =>
            {
                clicks++;
                (await _.Arg<ILocator>().GetAttributeAsync("id")).ShouldBe(great ? "great" : "small");
                if (scenario != "one-no-confirmation")
                {
                    var seconds = initialCount + clicks == 1 ? 3600 : 7200;
                    var markup = initialCount + clicks == 1 ? Queue(seconds) : QueueRow(seconds);
                    var selector = initialCount + clicks == 1 ? "#build" : "#build table.under_progress tbody";
                    await page.EvaluateAsync($"() => document.querySelector('{selector}').insertAdjacentHTML('beforeend', `{markup}`)");
                    if (scenario == "empty-no-plus")
                        await page.EvaluateAsync("() => document.querySelector('#cta').innerHTML = `<div class='errorMessage'>There is already a celebration going on.</div>`");
                }
                return Result.Ok();
            });
            browser.Wait(Arg.Any<ILocator>(), Arg.Any<string>()).Returns(Result.Ok());
            var navigate = Substitute.For<IHandler<ToBuildingByTypeCommand.Command, Result>>();
            navigate.HandleAsync(Arg.Any<ToBuildingByTypeCommand.Command>(), Arg.Any<CancellationToken>()).Returns(Result.Ok());
            var hero = Substitute.For<IHandler<UseSmithyHeroResourceCommand.Command, Result>>();
            async Task<Result> Transfer()
            {
                await page.EvaluateAsync($"() => document.querySelector('#cta').innerHTML = `{Button(great ? 2 : 1, great ? "great" : "small")}`");
                return Result.Ok();
            }
            hero.HandleAsync(Arg.Any<UseSmithyHeroResourceCommand.Command>(), Arg.Any<CancellationToken>())
                .Returns(_ => new ValueTask<Result>(Transfer()));
            var task = new CelebrationTask.Task(new(1), new(1));
            var start = task.ExecuteAt;
            var handler = new CelebrationTask.HandleBehavior(
                new CelebrationTask(factory, navigate, hero, browser, Substitute.For<Serilog.ILogger>()));
            var result = await handler.HandleAsync(task, CancellationToken.None);
            clicks.ShouldBe(expectedClicks);
            if (scenario == "one-no-confirmation") result.HasError<Stop>().ShouldBeTrue();
            else
            {
                result.IsSuccess.ShouldBeTrue();
                (task.ExecuteAt - start).TotalSeconds.ShouldBeInRange(expectedSeconds - 2, expectedSeconds + 2);
            }
            if (scenario == "one-hero")
                await hero.Received(1).HandleAsync(Arg.Any<UseSmithyHeroResourceCommand.Command>(), Arg.Any<CancellationToken>());
            else await hero.DidNotReceive().HandleAsync(Arg.Any<UseSmithyHeroResourceCommand.Command>(), Arg.Any<CancellationToken>());
        }

        [Fact]
        public async Task ChangingTypePreservesScheduledTimeAndUsesNewType()
        {
            RxAppBuilder.CreateReactiveUIBuilder().WithCoreServices().BuildApp();
            await using var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
            using var database = new AppDbContext(options);
            database.Database.EnsureCreated();
            database.Accounts.Add(new Account { Id = 1, Username = "test", Server = "https://example.com" });
            database.Villages.Add(new Village { Id = 1, AccountId = 1, Name = "Origin" });
            database.SaveChanges();
            database.FillVillageSettings();
            var factory = Substitute.For<IDbContextFactory<AppDbContext>>();
            factory.CreateDbContext().Returns(_ => new AppDbContext(options));
            var logger = Substitute.For<Serilog.ILogger>();
            var outbox = new ReportNotificationOutbox(Path.Combine(Path.GetTempPath(), $"tbs-unused-{Guid.NewGuid():N}.db"));
            var manager = new TaskManager(new RxQueue(factory), factory, logger,
                new ReportMonitor(outbox, logger), new IncomingTroopsMonitor(outbox, TimeProvider.System));
            var account = new AccountId(1);
            var village = new VillageId(1);
            var settings = new Dictionary<VillageSettingEnums, int> { [VillageSettingEnums.CelebrationEnable] = 1 };
            database.SaveVillageSetting(village, settings);
            database.SaveChanges();
            database.TriggerTask(manager, account, village, settings);
            var task = manager.GetTaskList(account).OfType<CelebrationTask.Task>().Single();
            task.ExecuteAt = DateTime.Now.AddHours(1);
            var scheduled = task.ExecuteAt;

            settings = new() { [VillageSettingEnums.CelebrationGreat] = 1 };
            database.SaveVillageSetting(village, settings);
            database.SaveChanges();
            database.TriggerTask(manager, account, village, settings);
            var preserved = manager.GetTaskList(account).OfType<CelebrationTask.Task>().Single();
            preserved.ShouldBeSameAs(task);
            preserved.ExecuteAt.ShouldBe(scheduled);
            settings = new() { [VillageSettingEnums.CelebrationQueueTwoGreat] = 1 };
            database.SaveVillageSetting(village, settings);
            database.SaveChanges();
            database.TriggerTask(manager, account, village, settings);
            manager.GetTaskList(account).OfType<CelebrationTask.Task>().Single().ExecuteAt.ShouldBe(scheduled);
            settings = new() { [VillageSettingEnums.CelebrationQueueTwoGreat] = 0 };
            database.SaveVillageSetting(village, settings);
            database.SaveChanges();
            database.TriggerTask(manager, account, village, settings);

            await using var browserContext = await CreateContextAsync();
            var page = await browserContext.NewPageAsync();
            await page.SetContentAsync($"""
                <div id="build" class="gid24 level10"><div class="build_details researches">
                <div class="research"><div class="cta">{Button(1, "small")}</div></div>
                <div class="research"><div class="cta">{Button(2, "great")}</div></div></div></div>
                """);
            var browser = Substitute.For<IChromeBrowser>();
            browser.CurrentPage.Returns(page);
            string? clicked = null;
            browser.Click(Arg.Any<ILocator>(), Arg.Any<string>()).Returns(async call =>
            {
                clicked = await call.Arg<ILocator>().GetAttributeAsync("id");
                await page.EvaluateAsync($"() => document.querySelector('#build').insertAdjacentHTML('beforeend', `{Queue(7200)}`)");
                return Result.Ok();
            });
            browser.Wait(Arg.Any<ILocator>(), Arg.Any<string>()).Returns(Result.Ok());
            var navigate = Substitute.For<IHandler<ToBuildingByTypeCommand.Command, Result>>();
            navigate.HandleAsync(Arg.Any<ToBuildingByTypeCommand.Command>(), Arg.Any<CancellationToken>()).Returns(Result.Ok());
            var handler = new CelebrationTask.HandleBehavior(
                new CelebrationTask(factory, navigate, Substitute.For<IHandler<UseSmithyHeroResourceCommand.Command, Result>>(),
                    browser, logger));
            (await handler.HandleAsync(preserved, CancellationToken.None)).IsSuccess.ShouldBeTrue();
            clicked.ShouldBe("great");
            settings = new() { [VillageSettingEnums.CelebrationEnable] = 0 };
            database.SaveVillageSetting(village, settings);
            database.SaveChanges();
            database.TriggerTask(manager, account, village, settings);
            manager.GetTaskList(account).OfType<CelebrationTask.Task>().ShouldBeEmpty();
        }

        private static string Button(int action, string id) =>
            $"""<button type="button" class="green" id="{id}" onclick="window.location.href='/building?id=24&amp;action=celebration&amp;do={action}&amp;t=1'">Hold</button>""";

        private static string Queue(int seconds) =>
            $"""<table class="under_progress"><tbody>{QueueRow(seconds)}</tbody></table>""";

        private static string QueueRow(int seconds) =>
            $"""<tr><td class="dur"><span class="timer" value="{seconds}"></span></td></tr>""";
    }
}
