using MainCore.Enums;
using MainCore.Parsers;

namespace MainCore.Test.Parsers
{
    public sealed class SmithyUpgradeParserTest(PlaywrightFixture fixture) : ParserTestBase(fixture)
    {
        private static string Research(string level, string buttons = "", string error = "") => $"""
            <div class="research">
              <div class="information">
                <div class="title"><img class="unit u61"><span class="level">Level {level}</span></div>
                <div class="cta">{buttons}</div><div class="errorMessage">{error}</div>
              </div>
            </div>
            """;

        [Fact]
        public async Task SelectsOnlyNormalButtonForSelectedTroop()
        {
            await using var context = await CreateContextAsync();
            var page = await context.NewPageAsync();
            await page.SetContentAsync($"""
                <div id="build" class="gid13 level18">
                  <div class="build_details researches">
                    {Research("3", "<button type='button' class='textButtonV1 green contracting' id='normal'>Improve</button><button class='purple contracting'>Faster</button><button class='gold exchange'>Exchange</button>")}
                    <div class="research"><div class="title"><img class="unit u63"><span class="level">Level 4</span></div><div class="cta"><button type="button" class="green contracting"></button></div></div>
                  </div>
                </div>
                """);
            var result = await SmithyUpgradeParser.Read(page, TroopEnums.Mercenary);
            result.IsSuccess.ShouldBeTrue();
            result.Value.Level.ShouldBe(3);
            result.Value.ResearchInProgress.ShouldBeFalse();
            (await result.Value.UpgradeButton.CountAsync()).ShouldBe(1);
            (await result.Value.UpgradeButton.GetAttributeAsync("id")).ShouldBe("normal");
        }

        [Fact]
        public async Task DetectsResearchQueueAndBlockedUpgrade()
        {
            await using var context = await CreateContextAsync();
            var page = await context.NewPageAsync();
            await page.SetContentAsync($"""
                <div id="build" class="gid13">
                  <div class="researches">{Research("18", error: "Research is already being conducted.")}</div>
                  <table class="under_progress"><tbody>
                    <tr><td class="desc"><img class="unit u61"></td><td class="dur"><span class="timer" value="600"></span></td></tr>
                    <tr><td class="desc"><img class="unit u63"></td><td class="dur"><span class="timer" value="1200"></span></td></tr>
                  </tbody></table>
                </div>
                """);
            var result = await SmithyUpgradeParser.Read(page, TroopEnums.Mercenary);
            result.IsSuccess.ShouldBeTrue();
            result.Value.Level.ShouldBe(18);
            result.Value.ResearchInProgress.ShouldBeTrue();
            result.Value.ResearchWait.ShouldBe(TimeSpan.FromSeconds(601));
            result.Value.BlockedReason.ShouldBe("Research is already being conducted.");
            (await result.Value.UpgradeButton.CountAsync()).ShouldBe(0);
        }

        [Fact]
        public async Task LeavesResearchWaitUnsetWhenCountdownIsMissingOrInvalid()
        {
            await using var context = await CreateContextAsync();
            var page = await context.NewPageAsync();
            foreach (var timer in new[] { "", "<span class='timer' value='invalid'></span>" })
            {
                await page.SetContentAsync($"""
                    <div id="build" class="gid13"><div class="researches">{Research("3")}</div>
                    <table class="under_progress"><tbody><tr><td class="dur">{timer}</td></tr></tbody></table></div>
                    """);
                var result = await SmithyUpgradeParser.Read(page, TroopEnums.Mercenary);
                result.IsSuccess.ShouldBeTrue();
                result.Value.ResearchInProgress.ShouldBeTrue();
                result.Value.ResearchWait.ShouldBeNull();
            }
        }

        [Fact]
        public async Task ReadsMaxLevelWithoutAnUpgradeButton()
        {
            await using var context = await CreateContextAsync();
            var page = await context.NewPageAsync();
            await page.SetContentAsync($"<div id='build' class='gid13'><div class='researches'>{Research("20")}</div></div>");
            var result = await SmithyUpgradeParser.Read(page, TroopEnums.Mercenary);
            result.IsSuccess.ShouldBeTrue();
            result.Value.Level.ShouldBe(20);
            (await result.Value.UpgradeButton.CountAsync()).ShouldBe(0);
        }

        [Theory]
        [InlineData("")]
        [InlineData("21")]
        [InlineData("3 of 20")]
        [InlineData("-")]
        [InlineData("-1")]
        public async Task RejectsInvalidLevel(string level)
        {
            await using var context = await CreateContextAsync();
            var page = await context.NewPageAsync();
            await page.SetContentAsync($"<div id='build' class='gid13'><div class='researches'>{Research(level)}</div></div>");
            (await SmithyUpgradeParser.Read(page, TroopEnums.Mercenary)).IsFailed.ShouldBeTrue();
        }

        [Fact]
        public async Task RejectsMissingOrAmbiguousRowsAndButtons()
        {
            await using var context = await CreateContextAsync();
            var page = await context.NewPageAsync();
            foreach (var contents in new[]
            {
                "<div>Login</div>",
                "<div id='build' class='gid13'><div class='researches'></div></div>",
                $"<div id='build' class='gid13'><div class='researches'>{Research("1")}{Research("2")}</div></div>",
                $"<div id='build' class='gid13'><div class='researches'>{Research("1", "<button type='button' class='green contracting'></button><button type='button' class='green contracting'></button>")}</div></div>",
            })
            {
                await page.SetContentAsync(contents);
                (await SmithyUpgradeParser.Read(page, TroopEnums.Mercenary)).IsFailed.ShouldBeTrue();
            }
        }
    }
}
