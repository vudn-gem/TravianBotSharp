using FluentResults;
using Immediate.Handlers.Shared;
using MainCore.Commands.Navigate;
using MainCore.Commands.Features.UseHeroItem;
using MainCore.Entities;
using MainCore.Enums;
using MainCore.Errors;
using MainCore.Infrasturecture.Extensions;
using MainCore.Infrasturecture.Persistence;
using MainCore.Services;
using MainCore.Tasks;
using MainCore.Test.Parsers;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Playwright;

namespace MainCore.Test
{
    public sealed class SmithyUpgradeTaskTest(PlaywrightFixture fixture) : ParserTestBase(fixture)
    {
        [Theory]
        [InlineData("available", true, true)]
        [InlineData("target", false, false)]
        [InlineData("queue", false, true)]
        [InlineData("queue-no-timer", false, false)]
        [InlineData("blocked", false, true)]
        [InlineData("wrong-action", false, true)]
        [InlineData("changed", false, true)]
        [InlineData("click-failure", true, false)]
        [InlineData("click-exception", true, false)]
        [InlineData("disabled", false, false)]
        [InlineData("invalid", false, false)]
        public async Task RespectsTargetQueueButtonAndChangedSettings(string scenario, bool clicked, bool scheduled)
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
                [VillageSettingEnums.Tribe] = (int)TribeEnums.Huns,
                [VillageSettingEnums.SmithyUpgradeEnable] = scenario == "disabled" ? 0 : 1,
                [VillageSettingEnums.SmithyUpgradeTroop] = (int)TroopEnums.Mercenary,
                [VillageSettingEnums.SmithyUpgradeTargetLevel] = scenario == "invalid" ? 21 : 5,
            });
            database.SaveChanges();
            var factory = Substitute.For<IDbContextFactory<AppDbContext>>();
            factory.CreateDbContext().Returns(_ => new AppDbContext(options));

            await using var context = await CreateContextAsync();
            var page = await context.NewPageAsync();
            var level = scenario == "target" ? 5 : 4;
            var slot = scenario == "wrong-action" ? 2 : 1;
            var button = scenario == "blocked" ? "<button class='gold exchange'>Exchange</button>" :
                $"""<button type="button" class="green contracting" onclick="window.location.href='/building?id=13&amp;action=research&amp;t=t{slot}&amp;checksum=test'">Improve</button>""";
            var queue = scenario is "queue" or "queue-no-timer"
                ? scenario == "queue"
                    ? "<table class='under_progress'><tbody><tr><td class='desc'><img class='unit u61'></td><td class='dur'><span class='timer' value='600'></span></td></tr></tbody></table>"
                    : "<table class='under_progress'><tbody><tr><td class='desc'><img class='unit u61'></td><td class='dur'></td></tr></tbody></table>"
                : "";
            await page.SetContentAsync($"""
                <div id="build" class="gid13"><div class="researches"><div class="research">
                <div class="title"><img class="unit u61"><span class="level">Level {level}</span></div>
                <div class="cta">{button}</div></div></div>{queue}</div>
                """);
            var browser = Substitute.For<IChromeBrowser>();
            browser.CurrentPage.Returns(page);
            browser.Click(Arg.Any<ILocator>(), Arg.Any<string>()).Returns(async _ =>
            {
                if (scenario == "available")
                    await page.EvaluateAsync("""
                        () => document.querySelector('#build').insertAdjacentHTML('beforeend',
                        `<table class="under_progress"><tbody><tr><td class="desc"><img class="unit u61"></td><td class="dur"><span class="timer" value="900"></span></td></tr></tbody></table>`)
                        """);
                return scenario == "click-failure" ? Retry.Error : Result.Ok();
            });
            browser.Wait(Arg.Any<ILocator>(), Arg.Any<string>()).Returns(async call =>
            {
                await call.Arg<ILocator>().WaitForAsync(new() { Timeout = 1000 });
                return Result.Ok();
            });
            if (scenario == "click-exception")
                browser.Click(Arg.Any<ILocator>(), Arg.Any<string>()).Returns(
                    Task.FromException<Result>(new PlaywrightException("Unknown outcome")));
            var navigate = Substitute.For<IHandler<ToBuildingByTypeCommand.Command, Result>>();
            navigate.HandleAsync(Arg.Any<ToBuildingByTypeCommand.Command>(), Arg.Any<CancellationToken>()).Returns(_ =>
            {
                if (scenario == "changed")
                {
                    database.SaveVillageSetting(new(1), new() { [VillageSettingEnums.SmithyUpgradeTroop] = (int)TroopEnums.Spotter });
                    database.SaveChanges();
                }
                return Result.Ok();
            });
            var task = new SmithyUpgradeTask.Task(new(1), new(1));
            var initialExecuteAt = task.ExecuteAt;
            var handler = new SmithyUpgradeTask.HandleBehavior(
                new SmithyUpgradeTask(factory, navigate, Substitute.For<IHandler<UseSmithyHeroResourceCommand.Command, Result>>(),
                    browser, Substitute.For<Serilog.ILogger>()));

            var result = await handler.HandleAsync(task, CancellationToken.None);
            if (scenario is "click-failure" or "click-exception" or "invalid" or "queue-no-timer")
            {
                result.HasError<Stop>().ShouldBeTrue();
                result.HasError<Retry>().ShouldBeFalse();
            }
            else result.IsSuccess.ShouldBeTrue();
            if (clicked) await browser.Received(1).Click(Arg.Any<ILocator>(), Arg.Any<string>());
            else await browser.DidNotReceive().Click(Arg.Any<ILocator>(), Arg.Any<string>());
            (task.ExecuteAt > initialExecuteAt.AddMinutes(4)).ShouldBe(scheduled);
            if (scenario == "queue")
                (task.ExecuteAt - initialExecuteAt).TotalSeconds.ShouldBeInRange(599, 603);
            if (scenario == "available")
                (task.ExecuteAt - initialExecuteAt).TotalSeconds.ShouldBeInRange(899, 903);
        }

        [Theory]
        [InlineData("off", false)]
        [InlineData("off", true)]
        [InlineData("success", false)]
        [InlineData("success", true)]
        [InlineData("insufficient", false)]
        [InlineData("changed", false)]
        [InlineData("building-changed", false)]
        [InlineData("unrelated", true)]
        public async Task UsesHeroOnlyWhenEnabledAndSchedulesResourceWait(string scenario, bool buildingHeroEnabled)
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
                [VillageSettingEnums.Tribe] = (int)TribeEnums.Huns,
                [VillageSettingEnums.SmithyUpgradeEnable] = 1,
                [VillageSettingEnums.SmithyUpgradeTroop] = (int)TroopEnums.Mercenary,
                [VillageSettingEnums.SmithyUpgradeTargetLevel] = 5,
                [VillageSettingEnums.SmithyUseHeroResources] = scenario == "off" ? 0 : 1,
                [VillageSettingEnums.UseHeroResourceForBuilding] = buildingHeroEnabled ? 1 : 0,
            });
            database.SaveChanges();
            var factory = Substitute.For<IDbContextFactory<AppDbContext>>();
            factory.CreateDbContext().Returns(_ => new AppDbContext(options));
            await using var context = await CreateContextAsync();
            var page = await context.NewPageAsync();
            var message = scenario == "unrelated" ? "Smithy level too low" :
                "Resources missing <span class='timer' value='1800'></span>";
            await page.SetContentAsync($"""
                <div id="build" class="gid13"><div class="researches"><div class="research">
                <div class="title"><img class="unit u61"><span class="level">Level 4</span></div>
                <div class="resourceWrapper charges"><div class="resource transfer fillUp"></div></div>
                <div class="cta" id="cta"></div><div class="errorMessage">{message}</div>
                </div></div></div>
                """);
            var browser = Substitute.For<IChromeBrowser>();
            browser.CurrentPage.Returns(page);
            browser.Click(Arg.Any<ILocator>(), Arg.Any<string>()).Returns(Result.Ok());
            var navigate = Substitute.For<IHandler<ToBuildingByTypeCommand.Command, Result>>();
            navigate.HandleAsync(Arg.Any<ToBuildingByTypeCommand.Command>(), Arg.Any<CancellationToken>()).Returns(Result.Ok());
            var hero = Substitute.For<IHandler<UseSmithyHeroResourceCommand.Command, Result>>();
            async Task<Result> Transfer()
            {
                if (scenario == "insufficient") return Result.Fail(new SmithyHeroResourcesUnavailable());
                if (scenario == "changed")
                {
                    database.SaveVillageSetting(new(1), new() { [VillageSettingEnums.SmithyUseHeroResources] = 0 });
                    database.SaveChanges();
                }
                if (scenario == "building-changed")
                {
                    database.SaveVillageSetting(new(1), new() { [VillageSettingEnums.UseHeroResourceForBuilding] = 1 });
                    database.SaveChanges();
                }
                await page.EvaluateAsync("""
                    () => document.querySelector('#cta').innerHTML =
                    `<button type="button" class="green contracting" onclick="window.location.href='/building?id=13&amp;action=research&amp;t=t1&amp;checksum=test'">Improve</button>`
                    """);
                return Result.Ok();
            }
            hero.HandleAsync(Arg.Any<UseSmithyHeroResourceCommand.Command>(), Arg.Any<CancellationToken>())
                .Returns(_ => new ValueTask<Result>(Transfer()));
            var task = new SmithyUpgradeTask.Task(new(1), new(1));
            var start = task.ExecuteAt;
            var handler = new SmithyUpgradeTask.HandleBehavior(
                new SmithyUpgradeTask(factory, navigate, hero, browser, Substitute.For<Serilog.ILogger>()));
            (await handler.HandleAsync(task, CancellationToken.None)).IsSuccess.ShouldBeTrue();
            if (scenario is "off" or "unrelated")
                await hero.DidNotReceive().HandleAsync(Arg.Any<UseSmithyHeroResourceCommand.Command>(), Arg.Any<CancellationToken>());
            else
                await hero.Received(1).HandleAsync(Arg.Any<UseSmithyHeroResourceCommand.Command>(), Arg.Any<CancellationToken>());
            if (scenario is "success" or "building-changed")
                await browser.Received(1).Click(Arg.Any<ILocator>(), Arg.Any<string>());
            else
                await browser.DidNotReceive().Click(Arg.Any<ILocator>(), Arg.Any<string>());
            if (scenario is "off" or "insufficient")
                (task.ExecuteAt > start.AddMinutes(29)).ShouldBeTrue();
        }

        [Theory]
        [InlineData(true, 10, "0:10:01", "valid", "special")]
        [InlineData(true, 10, "0:10:00", "valid", "normal")]
        [InlineData(true, 10, "0:09:59", "valid", "normal")]
        [InlineData(true, 10, "25:00:00", "valid", "special")]
        [InlineData(true, 10, "invalid", "valid", "normal")]
        [InlineData(true, 0, "invalid", "valid", "special")]
        [InlineData(false, 0, "0:20:00", "valid", "normal")]
        [InlineData(true, -1, "0:20:00", "valid", "normal")]
        [InlineData(true, 0, "0:20:00", "missing", "normal")]
        [InlineData(true, 0, "0:20:00", "disabled", "normal")]
        [InlineData(true, 0, "0:20:00", "wrong-troop", "normal")]
        [InlineData(true, 0, "0:20:00", "ambiguous", "normal")]
        [InlineData(true, 0, "0:20:00", "video-success", "special")]
        [InlineData(true, 0, "0:20:00", "video-failure", "special")]
        public async Task SelectsSpecialOnlyWhenEligibleAndSafe(bool enabled, int minimum, string duration,
            string specialKind, string expected)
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
                [VillageSettingEnums.Tribe] = (int)TribeEnums.Huns,
                [VillageSettingEnums.SmithyUpgradeEnable] = 1,
                [VillageSettingEnums.SmithyUpgradeTroop] = (int)TroopEnums.Mercenary,
                [VillageSettingEnums.SmithyUpgradeTargetLevel] = 5,
                [VillageSettingEnums.UseSpecialUpgrade] = enabled ? 1 : 0,
                [VillageSettingEnums.SpecialUpgradeMinimumMinutes] = minimum,
            });
            database.SaveChanges();
            var factory = Substitute.For<IDbContextFactory<AppDbContext>>();
            factory.CreateDbContext().Returns(_ => new AppDbContext(options));

            await using var context = await CreateContextAsync();
            var page = await context.NewPageAsync();
            var troop = specialKind == "wrong-troop" ? "t2" : "t1";
            var disabled = specialKind == "disabled" ? "disabled" : "";
            var special = $$"""<button type="submit" class="purple contracting {{disabled}}" id="special" onclick='useVideoFeature({"t":"{{troop}}","skipsLeft":0,"skipsRequired":1}); return false;'>Faster</button>""";
            if (specialKind == "missing") special = "";
            if (specialKind == "ambiguous") special += special;
            await page.SetContentAsync($"""
                <div id="build" class="gid13"><div class="researches"><div class="research">
                <div class="title"><img class="unit u61"><span class="level">Level 4</span></div>
                <div class="cta"><div class="inlineIcon duration"><span class="value">{duration}</span></div>
                <button type="button" class="green contracting" id="normal" onclick="window.location.href='/building?id=13&amp;action=research&amp;t=t1&amp;checksum=test'">Improve</button></div>
                <div class="cta">{special}</div></div></div></div>
                """);
            var browser = Substitute.For<IChromeBrowser>();
            browser.CurrentPage.Returns(page);
            string? clicked = null;
            browser.Click(Arg.Any<ILocator>(), Arg.Any<string>()).Returns(async call =>
            {
                var id = await call.Arg<ILocator>().GetAttributeAsync("id");
                clicked ??= id;
                if (specialKind is not ("video-success" or "video-failure")) return Retry.Error;
                if (id == "special")
                    await page.EvaluateAsync("""
                        () => document.body.insertAdjacentHTML('beforeend',
                        '<div id="videoFeature" class="infoScreen"><label class="checkbox"><input name="preference"></label><div class="buttonWrapper"><button id="watch">Watch</button></div></div>')
                        """);
                if (id == "watch")
                    await page.EvaluateAsync("""
                        () => document.querySelector('#build').insertAdjacentHTML('beforeend',
                        '<table class="under_progress"><tbody><tr><td class="desc"><img class="unit u61"></td></tr></tbody></table>')
                        """);
                return Result.Ok();
            });
            browser.Wait(Arg.Any<ILocator>(), Arg.Any<string>()).Returns(async call =>
            {
                if (specialKind == "video-failure") return Retry.Error;
                await call.Arg<ILocator>().WaitForAsync(new() { Timeout = 1000 });
                return Result.Ok();
            });
            var navigate = Substitute.For<IHandler<ToBuildingByTypeCommand.Command, Result>>();
            navigate.HandleAsync(Arg.Any<ToBuildingByTypeCommand.Command>(), Arg.Any<CancellationToken>()).Returns(Result.Ok());
            var handler = new SmithyUpgradeTask.HandleBehavior(
                new SmithyUpgradeTask(factory, navigate, Substitute.For<IHandler<UseSmithyHeroResourceCommand.Command, Result>>(),
                    browser, Substitute.For<Serilog.ILogger>()));
            var task = new SmithyUpgradeTask.Task(new(1), new(1));
            var start = task.ExecuteAt;
            var result = await handler.HandleAsync(task, CancellationToken.None);
            clicked.ShouldBe(expected);
            if (specialKind == "video-success")
            {
                result.IsSuccess.ShouldBeTrue();
                (task.ExecuteAt > start.AddMinutes(4)).ShouldBeTrue();
                await browser.Received(3).Click(Arg.Any<ILocator>(), Arg.Any<string>());
                await browser.Received(2).Wait(Arg.Any<ILocator>(), Arg.Any<string>());
            }
            else
            {
                result.HasError<Stop>().ShouldBeTrue();
                result.HasError<Retry>().ShouldBeFalse();
            }
        }
    }
}
