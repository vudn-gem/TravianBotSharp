using FluentResults;
using MainCore.Services;
using MainCore.Test.Parsers;
using Microsoft.Playwright;

namespace MainCore.Test
{
    public sealed class LostReportNavigationTest(PlaywrightFixture fixture) : ParserTestBase(fixture)
    {
        [Theory]
        [InlineData("valid", 1, 0, 0)]
        [InlineData("relative", 1, 0, 0)]
        [InlineData("missing", 0, 1, 0)]
        [InlineData("ambiguous", 0, 1, 0)]
        [InlineData("disabled", 0, 1, 0)]
        [InlineData("external", 0, 1, 0)]
        [InlineData("wrong-path", 0, 1, 0)]
        [InlineData("detail", 0, 1, 0)]
        [InlineData("failed-click", 1, 1, 0)]
        [InlineData("redirect", 1, 1, 0)]
        [InlineData("invalid-list", 1, 1, 0)]
        [InlineData("failed-fallback", 0, 1, 2)]
        [InlineData("invalid-fallback", 0, 1, 2)]
        [InlineData("failed-menu", 0, 1, 1)]
        public async Task UsesShortcutThenSameServerUrlThenReportsMenu(
            string mode, int expectedShortcutClicks, int expectedNavigations, int expectedMenuClicks)
        {
            await using var context = await CreateContextAsync();
            var page = await context.NewPageAsync();
            var listLoads = 0;
            var shortcut = mode switch
            {
                "missing" or "failed-fallback" or "invalid-fallback" or "failed-menu" => "",
                "external" => "<a href='https://other.example/report/offensive'>Lost Report</a>",
                "wrong-path" => "<a href='/report'>Lost Report</a>",
                "detail" => "<a href='/report/offensive?id=1'>Lost Report</a>",
                "disabled" => "<a class='disabled' href='/report/offensive'>Lost Report</a>",
                "ambiguous" => "<a href='/report/offensive'>Lost Report</a><a href='/report/offensive'>Lost Report</a>",
                "relative" => "<a href='/report/offensive'><span class='name'>Lost Report</span></a>",
                _ => "<a href='https://example.com/report/offensive'>Lost Report</a>",
            };
            await page.RouteAsync("https://example.com/**", async route =>
            {
                var uri = new Uri(route.Request.Url);
                if (uri.AbsolutePath == "/report/offensive")
                {
                    listLoads++;
                    if (mode == "redirect" && listLoads == 1)
                    {
                        await route.FulfillAsync(new() { Status = 302, Headers = new Dictionary<string, string> { ["Location"] = "/wrong" } });
                        return;
                    }
                }
                var invalid = uri.AbsolutePath == "/report/offensive" && listLoads == 1 &&
                    mode is "invalid-list" or "invalid-fallback";
                var table = uri.AbsolutePath == "/report/offensive" && !invalid
                    ? "<table><tr><td><input class='report' name='ids[]' value='10'></td><td class='sub newMessage'><img class='messageStatusUnread'><img class='iReport3'><div><a href='?id=10%7Ctoken'>lost</a></div></td></tr></table>"
                    : "";
                await route.FulfillAsync(new()
                {
                    ContentType = "text/html",
                    Body = $"""
                        <div id="sidebarBoxLinklist">{shortcut}</div>
                        <a class="reports" accesskey="5" href="/report">Reports</a>
                        <a class="tabItem" href="/report/offensive">Offensive</a>
                        {table}
                        """,
                });
            });
            await page.GotoAsync("https://example.com/farm");
            var browser = Substitute.For<IChromeBrowser>();
            browser.CurrentPage.Returns(page);
            browser.Logger.Returns(Substitute.For<Serilog.ILogger>());
            var shortcutClicks = 0;
            var menuClicks = 0;
            browser.Click(Arg.Any<ILocator>(), Arg.Any<string>()).Returns(async call =>
            {
                var locator = call.Arg<ILocator>();
                if (await locator.InnerTextAsync() == "Lost Report")
                {
                    shortcutClicks++;
                    if (mode == "failed-click") return Result.Fail("Click failed");
                }
                else menuClicks++;
                if (mode == "failed-menu" && menuClicks == 1) return Result.Fail("Reports menu failed");
                await locator.ClickAsync();
                return Result.Ok();
            });
            var navigations = new List<string>();
            browser.Navigate(Arg.Any<string>()).Returns(async call =>
            {
                var url = call.Arg<string>();
                navigations.Add(url);
                if (mode is "failed-fallback" or "failed-menu") return Result.Fail("Navigation failed");
                await page.GotoAsync(url);
                return Result.Ok();
            });

            var result = await LostReportNavigation.Open(browser, CancellationToken.None);

            result.IsSuccess.ShouldBe(mode != "failed-menu");
            if (result.IsSuccess) result.Value.Single().Id.ShouldBe("10");
            else result.Errors[0].Message.ShouldBe("Reports menu failed");
            shortcutClicks.ShouldBe(expectedShortcutClicks);
            menuClicks.ShouldBe(expectedMenuClicks);
            navigations.Count.ShouldBe(expectedNavigations);
            if (expectedNavigations > 0)
                navigations.Single().ShouldBe("https://example.com/report/offensive");
        }

        [Fact]
        public async Task CancellationPreventsNavigation()
        {
            var browser = Substitute.For<IChromeBrowser>();
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();

            await Should.ThrowAsync<OperationCanceledException>(
                () => LostReportNavigation.Open(browser, cancellation.Token));
        }
    }
}
