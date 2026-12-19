using FluentResults;
using MainCore.Commands.Features.UseHeroItem;
using MainCore.Enums;
using MainCore.Errors;
using MainCore.Parsers;
using MainCore.Services;
using MainCore.Test.Parsers;
using Microsoft.Playwright;

namespace MainCore.Test
{
    public sealed class SmithyHeroResourceTest(PlaywrightFixture fixture) : ParserTestBase(fixture)
    {
        [Theory]
        [InlineData("enough")]
        [InlineData("missing")]
        [InlineData("no-count")]
        [InlineData("capacity")]
        [InlineData("wrong-amount")]
        [InlineData("changed")]
        [InlineData("invalid")]
        [InlineData("uncertain")]
        public async Task ValidatesSelectedAmountsBeforeTransfer(string scenario)
        {
            await using var context = await CreateContextAsync();
            var page = await context.NewPageAsync();
            var selected = scenario == "wrong-amount" ? "999" : "60";
            var available = scenario == "missing" ? "59" : "1,000";
            var count = scenario == "no-count" ? "" : $"<div class='count'>{available}</div>";
            var limit = scenario == "capacity" ? "90" : "100";
            if (scenario == "invalid") selected = "abc";
            await page.SetContentAsync($"""
                <div id="build" class="gid13"><div class="researches"><div class="research">
                <div class="title"><img class="unit u61"><span class="level">Level 3</span></div>
                <div class="resourceWrapper charges">
                  <div class="resource transfer fillUp" id="fill"><i class="r1Big"></i><span class="value">100</span></div>
                  <div class="resource transfer"><i class="r2Big"></i><span class="value">100</span></div>
                  <div class="resource transfer"><i class="r3Big"></i><span class="value">100</span></div>
                  <div class="resource transfer"><i class="r4Big"></i><span class="value">100</span></div>
                </div></div></div></div>
                <div class="resourceTransferDialog">
                  <div class="resourceRow"><div class="resourceRowHeader"><div>Lumber</div><div>40 → <span>{limit}</span></div></div>
                  <div class="heroItem">{count}</div><input name="lumber" value="{selected}"></div>
                  <div class="resourceRow"><div class="resourceRowHeader"><div>Clay</div><div>100 → <span>100</span></div></div>
                  <div class="heroItem"><div class="count">10</div></div><input name="clay" value="0"></div>
                  <div class="resourceRow"><div class="resourceRowHeader"><div>Iron</div><div>120 → <span>120</span></div></div>
                  <div class="heroItem"><div class="count">10</div></div><input name="iron" value="0"></div>
                  <div class="resourceRow"><div class="resourceRowHeader"><div>Crop</div><div>100 → <span>100</span></div></div>
                  <div class="heroItem"><div class="count">10</div></div><input name="crop" value="0"></div>
                  <div class="actionButton"><button id="confirm">Transfer selected</button></div>
                </div>
                """);
            var browser = Substitute.For<IChromeBrowser>();
            browser.CurrentPage.Returns(page);
            var clicked = new List<string?>();
            browser.Click(Arg.Any<ILocator>(), Arg.Any<string>()).Returns(async call =>
            {
                var id = await call.Arg<ILocator>().GetAttributeAsync("id");
                clicked.Add(id);
                return id == "confirm" && scenario == "uncertain" ? Retry.Error : Result.Ok();
            });
            browser.Wait(Arg.Any<ILocator>(), Arg.Any<string>()).Returns(Result.Ok());
            browser.Refresh().Returns(Result.Ok());
            browser.WaitPageChanged(Arg.Any<string>()).Returns(Result.Ok());
            var state = (await SmithyUpgradeParser.Read(page, TroopEnums.Mercenary)).Value;
            var checks = 0;
            var handler = new UseSmithyHeroResourceCommand.HandleBehavior(new UseSmithyHeroResourceCommand(browser));
            var result = await handler.HandleAsync(new(state.FillUp, state.Resources,
                () => ++checks == 1 || scenario != "changed"), CancellationToken.None);

            if (scenario == "enough")
            {
                result.IsSuccess.ShouldBeTrue();
                clicked.ShouldBe(["fill", "confirm"]);
                await browser.Received(2).WaitPageChanged(Arg.Any<string>());
            }
            else
            {
                result.IsFailed.ShouldBeTrue();
                clicked.ShouldBe(scenario == "uncertain" ? ["fill", "confirm"] : ["fill"]);
                if (scenario is "missing" or "no-count" or "capacity" or "wrong-amount")
                {
                    result.HasError<SmithyHeroResourcesUnavailable>().ShouldBeTrue();
                    await browser.Received(1).Refresh();
                }
                if (scenario == "uncertain")
                {
                    result.HasError<Stop>().ShouldBeTrue();
                    result.HasError<Retry>().ShouldBeFalse();
                }
            }
        }

        [Fact]
        public async Task ParsesTimerAndDisplayedResourceTime()
        {
            await using var context = await CreateContextAsync();
            var page = await context.NewPageAsync();
            var now = new DateTime(2026, 12, 19, 18, 30, 30);
            foreach (var (message, timer, expected) in new[]
            {
                ("Enough resources on 12/19 at 18:53.", "", (TimeSpan?)TimeSpan.FromMinutes(23.5)),
                ("Enough resources on 01/01 at 00:01.", "", (TimeSpan?)new DateTime(2027, 1, 1, 0, 2, 0).Subtract(now)),
                ("unrecognized", "<span class='timer' value='600'></span>", (TimeSpan?)TimeSpan.FromSeconds(601)),
                ("unrecognized", "", null),
            })
            {
                await page.SetContentAsync($"""
                    <div id="build" class="gid13"><div class="researches"><div class="research">
                    <div class="title"><img class="unit u61"><span class="level">Level 3</span></div>
                    <div class="errorMessage">{message}{timer}</div></div></div></div>
                    """);
                var state = (await SmithyUpgradeParser.Read(page, TroopEnums.Mercenary)).Value;
                (await SmithyUpgradeParser.ResourceWait(state, now)).ShouldBe(expected);
            }
        }
    }
}
