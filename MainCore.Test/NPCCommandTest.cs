using FluentResults;
using MainCore.Commands.Features.NPC;
using MainCore.Services;
using MainCore.Test.Parsers;
using Microsoft.Playwright;

namespace MainCore.Test
{
    public sealed class NPCCommandTest
    {
        private sealed class Scenario
        {
            public readonly IChromeBrowser Browser = Substitute.For<IChromeBrowser>();
            public readonly IPage Page = Substitute.For<IPage>();
            public readonly ILocator Inputs = Substitute.For<ILocator>();
            public readonly ILocator Distribute = Substitute.For<ILocator>();
            public readonly ILocator Redeem = Substitute.For<ILocator>();
            public readonly ILocator[] Fields = Enumerable.Range(0, 4)
                .Select(_ => Substitute.For<ILocator>()).ToArray();
            public readonly List<string> Events = [];

            public int InputCount = 4;
            public int DistributeCount = 1;
            public bool Visible;
            public bool? VisibleAfterInputs;
            public bool RemoveWhenCheckingVisibility;
            public int FailedInput = -1;
            public bool FailDistribute;
            public bool FailRedeem;

            public Scenario()
            {
                Browser.CurrentPage.Returns(Page);
                Page.Locator(".exchangeResources #npc tbody td.sel input", Arg.Any<PageLocatorOptions>())
                    .Returns(Inputs);
                Page.Locator(".exchangeResources p#submitText button.gold", Arg.Any<PageLocatorOptions>())
                    .Returns(_ =>
                    {
                        Events.Add("locate distribute");
                        return Distribute;
                    });
                Page.Locator("#npc_market_button", Arg.Any<PageLocatorOptions>()).Returns(Redeem);
                Inputs.CountAsync().Returns(_ => InputCount);
                for (var i = 0; i < Fields.Length; i++)
                    Inputs.Nth(i).Returns(Fields[i]);
                Distribute.CountAsync().Returns(_ =>
                {
                    Events.Add("count distribute");
                    return DistributeCount;
                });
                Distribute.IsVisibleAsync(Arg.Any<LocatorIsVisibleOptions>()).Returns(_ =>
                {
                    Events.Add("check visibility");
                    if (RemoveWhenCheckingVisibility) DistributeCount = 0;
                    return Visible;
                });
                Browser.Input(Arg.Any<ILocator>(), Arg.Any<string>(), Arg.Any<string>())
                    .Returns(call =>
                    {
                        var index = Array.IndexOf(Fields, call.Arg<ILocator>());
                        Events.Add($"input {index}: {call.ArgAt<string>(1)}");
                        if (index == FailedInput) return Result.Fail("input failed");
                        if (index == 3 && VisibleAfterInputs.HasValue)
                            Visible = VisibleAfterInputs.Value;
                        return Result.Ok();
                    });
                Browser.Click(Arg.Any<ILocator>(), Arg.Any<string>()).Returns(call =>
                {
                    var locator = call.Arg<ILocator>();
                    if (ReferenceEquals(locator, Distribute))
                    {
                        Events.Add("click distribute");
                        return FailDistribute ? Result.Fail("distribute failed") : Result.Ok();
                    }

                    if (ReferenceEquals(locator, Redeem))
                    {
                        Events.Add("click redeem");
                        return FailRedeem ? Result.Fail("redeem failed") : Result.Ok();
                    }

                    throw new InvalidOperationException("Unexpected click locator.");
                });
            }

            public async Task<Result> Run() =>
                await new NPCCommand.HandleBehavior().HandleAsync(
                    new NPCCommand.Command(Browser, [10, 20, 30, 40]), CancellationToken.None);
        }

        [Theory]
        [InlineData(true, false)]
        [InlineData(false, true)]
        public async Task ChecksCurrentVisibilityOnlyAfterAllInputs(bool initiallyVisible, bool visibleAfterInputs)
        {
            var scenario = new Scenario { Visible = initiallyVisible, VisibleAfterInputs = visibleAfterInputs };

            var result = await scenario.Run();

            result.IsSuccess.ShouldBeTrue();
            var expected = new List<string>
            {
                "input 0: 10", "input 1: 20", "input 2: 30", "input 3: 40",
                "locate distribute", "count distribute", "check visibility"
            };
            if (visibleAfterInputs)
                expected.AddRange(["locate distribute", "click distribute"]);
            else
                expected.Add("count distribute");
            expected.Add("click redeem");
            scenario.Events.ShouldBe(expected);
            await scenario.Browser.Received(visibleAfterInputs ? 1 : 0)
                .Click(scenario.Distribute, Arg.Any<string>());
            await scenario.Browser.Received(1).Click(scenario.Redeem, Arg.Any<string>());
        }

        [Theory]
        [InlineData(0)]
        [InlineData(2)]
        public async Task MissingOrAmbiguousDistributeIsClickedAndFailureStopsRedeem(int count)
        {
            var scenario = new Scenario { DistributeCount = count, FailDistribute = true };

            var result = await scenario.Run();

            result.IsFailed.ShouldBeTrue();
            result.Errors.ShouldContain(error => error.Message == "distribute failed");
            scenario.Events.ShouldBe(new[]
            {
                "input 0: 10", "input 1: 20", "input 2: 30", "input 3: 40",
                "locate distribute", "count distribute", "locate distribute", "click distribute"
            });
            await scenario.Distribute.DidNotReceive().IsVisibleAsync(Arg.Any<LocatorIsVisibleOptions>());
            await scenario.Browser.DidNotReceive().Click(scenario.Redeem, Arg.Any<string>());
        }

        [Fact]
        public async Task DistributeRemovedDuringVisibilityCheckIsNotTreatedAsHidden()
        {
            var scenario = new Scenario { RemoveWhenCheckingVisibility = true, FailDistribute = true };

            var result = await scenario.Run();

            result.IsFailed.ShouldBeTrue();
            result.Errors.ShouldContain(error => error.Message == "distribute failed");
            await scenario.Browser.Received(1).Click(scenario.Distribute, Arg.Any<string>());
            await scenario.Browser.DidNotReceive().Click(scenario.Redeem, Arg.Any<string>());
        }

        [Fact]
        public async Task VisibleDistributeClickFailureStopsRedeem()
        {
            var scenario = new Scenario { Visible = true, FailDistribute = true };

            var result = await scenario.Run();

            result.IsFailed.ShouldBeTrue();
            result.Errors.ShouldContain(error => error.Message == "distribute failed");
            await scenario.Browser.Received(1).Click(scenario.Distribute, Arg.Any<string>());
            await scenario.Browser.DidNotReceive().Click(scenario.Redeem, Arg.Any<string>());
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        public async Task InputFailureStopsBeforeDistributeAndRedeem(int failedInput)
        {
            var scenario = new Scenario { FailedInput = failedInput };

            var result = await scenario.Run();

            result.IsFailed.ShouldBeTrue();
            result.Errors.ShouldContain(error => error.Message == "input failed");
            scenario.Events.ShouldBe(Enumerable.Range(0, failedInput + 1)
                .Select(i => $"input {i}: {(i + 1) * 10}").ToArray());
            await scenario.Browser.DidNotReceive().Click(Arg.Any<ILocator>(), Arg.Any<string>());
        }

        [Theory]
        [InlineData(0)]
        [InlineData(3)]
        [InlineData(5)]
        public async Task IncorrectInputCountStopsBeforeAnyInputOrClick(int count)
        {
            var scenario = new Scenario { InputCount = count };

            var result = await scenario.Run();

            result.IsFailed.ShouldBeTrue();
            result.Errors.ShouldContain(error => error.Message.Contains($"found {count}"));
            scenario.Events.ShouldBeEmpty();
            await scenario.Browser.DidNotReceive()
                .Input(Arg.Any<ILocator>(), Arg.Any<string>(), Arg.Any<string>());
            await scenario.Browser.DidNotReceive().Click(Arg.Any<ILocator>(), Arg.Any<string>());
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task RedeemFailureIsPropagated(bool visible)
        {
            var scenario = new Scenario { Visible = visible, FailRedeem = true };

            var result = await scenario.Run();

            result.IsFailed.ShouldBeTrue();
            result.Errors.ShouldContain(error => error.Message == "redeem failed");
            await scenario.Browser.Received(visible ? 1 : 0).Click(scenario.Distribute, Arg.Any<string>());
            await scenario.Browser.Received(1).Click(scenario.Redeem, Arg.Any<string>());
            scenario.Events.Last().ShouldBe("click redeem");
        }
    }

    public sealed class NPCCommandPageTest(PlaywrightFixture fixture) : ParserTestBase(fixture)
    {
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task UsesVisibilityUpdatedByLastInput(bool hideDistribute)
        {
            await using var context = await CreateContextAsync();
            var page = await context.NewPageAsync();
            await page.SetContentAsync($$"""
                <div class="exchangeResources">
                  <table id="npc"><tbody><tr>
                    <td class="sel"><input></td><td class="sel"><input></td>
                    <td class="sel"><input></td><td class="sel"><input
                      oninput="document.querySelector('#submitText button').style.display = '{{(hideDistribute ? "none" : "block")}}'"></td>
                  </tr></tbody></table>
                  <p id="submitText"><button class="gold" style="display: {{(hideDistribute ? "block" : "none")}}"
                    onclick="window.distributed = (window.distributed || 0) + 1">Distribute</button></p>
                </div>
                <button id="npc_market_button" onclick="window.redeemed = (window.redeemed || 0) + 1">Redeem</button>
                """);
            var browser = Substitute.For<IChromeBrowser>();
            browser.CurrentPage.Returns(page);
            browser.Input(Arg.Any<ILocator>(), Arg.Any<string>(), Arg.Any<string>()).Returns(async call =>
            {
                await call.Arg<ILocator>().FillAsync(call.ArgAt<string>(1));
                return Result.Ok();
            });
            browser.Click(Arg.Any<ILocator>(), Arg.Any<string>()).Returns(async call =>
            {
                await call.Arg<ILocator>().ClickAsync();
                return Result.Ok();
            });

            var result = await new NPCCommand.HandleBehavior().HandleAsync(
                new NPCCommand.Command(browser, [10, 20, 30, 40]), CancellationToken.None);

            result.IsSuccess.ShouldBeTrue();
            (await page.EvaluateAsync<int>("window.distributed || 0")).ShouldBe(hideDistribute ? 0 : 1);
            (await page.EvaluateAsync<int>("window.redeemed || 0")).ShouldBe(1);
        }
    }
}
