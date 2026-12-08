using FluentResults;
using MainCore.Entities;
using MainCore.Parsers;
using MainCore.Services;
using MainCore.Test.Parsers;
using Microsoft.Playwright;

namespace MainCore.Test
{
    public sealed class OutgoingTroopsNavigationTest(PlaywrightFixture fixture) : ParserTestBase(fixture)
    {
        [Theory]
        [InlineData("valid", false)]
        [InlineData("missing", true)]
        [InlineData("disabled", true)]
        [InlineData("external", true)]
        [InlineData("wrong-filter", true)]
        [InlineData("wrong-sort", true)]
        [InlineData("wrong-village", true)]
        [InlineData("failed-click", true)]
        [InlineData("wrong-fallback-village", true)]
        public async Task UsesOutgoingLinkOrVerifiedSameServerFallback(string mode, bool usesFallback)
        {
            await using var context = await CreateContextAsync();
            var page = await context.NewPageAsync();
            const string outgoingUrl = "https://example.com/building?id=16&tt=1&filter=2&sortOrder=latestSentFirst";
            var linkUrl = mode switch
            {
                "external" => outgoingUrl.Replace("example.com", "other.example"),
                "wrong-filter" => outgoingUrl.Replace("filter=2", "filter=1"),
                "wrong-sort" => outgoingUrl.Replace("latestSentFirst", "earliestArrivalFirst"),
                _ => outgoingUrl,
            };
            await page.RouteAsync("https://example.com/**", route =>
            {
                var fallback = route.Request.Url.Contains("newdid=", StringComparison.Ordinal);
                var village = mode == "wrong-fallback-village" ||
                    (mode == "wrong-village" && !fallback) ? 2 : 1;
                var link = mode is "missing" or "wrong-fallback-village" ? "" :
                    $"<a href='{linkUrl}' {(mode == "disabled" ? "class='disabled'" : "")}>Outgoing Troops</a>";
                return route.FulfillAsync(new()
                {
                    ContentType = "text/html",
                    Body = $"""
                        <div id="sidebarBoxLinklist">{link}</div>
                        <div id="sidebarBoxVillageList"><div class="listEntry village active" data-did="{village}"></div></div>
                        <div id="content" class="buildRallyPoint"><div class="rallyPointOverviewContainer"></div></div>
                        """,
                });
            });
            await page.GotoAsync("https://example.com/resources");
            var browser = Substitute.For<IChromeBrowser>();
            browser.CurrentPage.Returns(page);
            browser.Logger.Returns(Substitute.For<Serilog.ILogger>());
            var clicks = 0;
            browser.Click(Arg.Any<ILocator>(), Arg.Any<string>()).Returns(async call =>
            {
                clicks++;
                if (mode == "failed-click") return Result.Fail("Click failed");
                await call.Arg<ILocator>().ClickAsync();
                return Result.Ok();
            });
            var navigations = new List<string>();
            browser.Navigate(Arg.Any<string>()).Returns(async call =>
            {
                var url = call.Arg<string>();
                navigations.Add(url);
                await page.GotoAsync(url);
                return Result.Ok();
            });
            browser.Wait(Arg.Any<ILocator>(), Arg.Any<string>()).Returns(async call =>
            {
                await call.Arg<ILocator>().WaitForAsync();
                return Result.Ok();
            });

            var result = await OutgoingTroopsNavigation.Open(browser, new VillageId(1), CancellationToken.None);

            result.IsSuccess.ShouldBe(mode != "wrong-fallback-village");
            navigations.Count.ShouldBe(usesFallback ? 1 : 0);
            clicks.ShouldBe(mode is "valid" or "wrong-village" or "failed-click" ? 1 : 0);
            if (usesFallback)
            {
                var fallback = new Uri(navigations.Single());
                fallback.Host.ShouldBe("example.com");
                fallback.AbsolutePath.ShouldBe("/building");
                HeroOasisParser.Query(fallback, "id").ShouldBe("16");
                HeroOasisParser.Query(fallback, "tt").ShouldBe("1");
                HeroOasisParser.Query(fallback, "filter").ShouldBe("2");
                HeroOasisParser.Query(fallback, "sortOrder").ShouldBe("latestSentFirst");
                HeroOasisParser.Query(fallback, "newdid").ShouldBe("1");
            }
        }
    }
}
