using System.Text.RegularExpressions;
using System.Globalization;

namespace MainCore.Parsers
{
    public static class SmithyUpgradeParser
    {
        public sealed record State(int Level, bool ResearchInProgress, ILocator UpgradeButton,
            ILocator SpecialButton, TimeSpan? Duration, TimeSpan? ResearchWait, string? BlockedReason,
            ILocator FillUp, ILocator Resources, ILocator ResourceTimer);

        public static async Task<Result<State>> Read(IPage page, TroopEnums troop)
        {
            if (await page.Locator("#build.gid13").CountAsync() != 1)
                return Result.Fail("The current page is not the Smithy.");

            var row = page.Locator($"#build.gid13 .researches > .research:has(.title img.unit.u{(int)troop})");
            if (await row.CountAsync() != 1)
                return Result.Fail($"Smithy troop {troop} is missing or ambiguous; check its research and Smithy level.");

            var level = row.Locator(".title .level");
            if (await level.CountAsync() != 1)
                return Result.Fail($"Smithy level for {troop} is missing or ambiguous.");
            var match = Regex.Match(await level.InnerTextAsync(), @"^[^\d+\-]*([0-9]{1,2})[^\d+\-]*$");
            if (!match.Success || !int.TryParse(match.Groups[1].Value, out var currentLevel) ||
                currentLevel is < 0 or > 20)
                return Result.Fail($"Smithy level for {troop} is invalid.");

            var buttons = row.Locator(".cta button[type=button].green.contracting:not(.gold):not(.purple)");
            if (await buttons.CountAsync() > 1)
                return Result.Fail($"Smithy upgrade button for {troop} is ambiguous.");
            var special = row.Locator(".cta button[type=submit].purple.contracting:not(.gold)");
            var durationNode = row.Locator(".cta:has(button[type=button].green.contracting) .duration .value");
            var duration = await durationNode.CountAsync() == 1
                ? ParseDuration(await durationNode.InnerTextAsync())
                : null;
            var errors = row.Locator(".errorMessage");
            var reason = await errors.CountAsync() > 0 ? await errors.First.InnerTextAsync() : null;
            var queue = page.Locator("#build.gid13 table.under_progress tbody tr");
            var queueCount = await queue.CountAsync();
            TimeSpan? researchWait = null;
            var validCountdowns = queueCount > 0;
            for (var i = 0; i < queueCount; i++)
            {
                var timer = queue.Nth(i).Locator("td.dur .timer");
                if (await timer.CountAsync() != 1)
                {
                    validCountdowns = false;
                    break;
                }

                var value = await timer.GetAttributeAsync("data-value") ?? await timer.GetAttributeAsync("value");
                if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) || seconds < 0)
                {
                    validCountdowns = false;
                    break;
                }

                var remaining = TimeSpan.FromSeconds(seconds + 1L);
                if (researchWait is null || remaining < researchWait.Value)
                    researchWait = remaining;
            }

            if (!validCountdowns) researchWait = null;
            return Result.Ok(new State(currentLevel, queueCount > 0, buttons, special, duration, researchWait, reason,
                row.Locator(".resourceWrapper.charges .resource.transfer.fillUp"),
                row.Locator(".resourceWrapper.charges .resource"),
                row.Locator(".errorMessage .timer")));
        }

        public static async Task<TimeSpan?> ResourceWait(State state, DateTime now)
        {
            if (await state.ResourceTimer.CountAsync() == 1)
            {
                var timer = state.ResourceTimer;
                var value = await timer.GetAttributeAsync("data-value") ?? await timer.GetAttributeAsync("value");
                if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) && seconds > 0)
                    return TimeSpan.FromSeconds(seconds + 1L);
            }

            var match = Regex.Match(state.BlockedReason ?? "",
                @"^\s*Enough resources on\s+(\d{1,2})/(\d{1,2})\s+at\s+(\d{1,2}):(\d{2})\.\s*$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (!match.Success) return null;
            var month = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            var day = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
            var hour = int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture);
            var minute = int.Parse(match.Groups[4].Value, CultureInfo.InvariantCulture);
            if (month is < 1 or > 12 || hour > 23 || minute > 59) return null;
            var year = now.Year;
            if (month < now.Month && now.Month == 12 && month == 1) year++;
            if (day < 1 || day > DateTime.DaysInMonth(year, month)) return null;
            var target = new DateTime(year, month, day, hour, minute, 0).AddMinutes(1);
            return target > now ? target - now : null;
        }

        public static async Task<bool> IsResourceShortage(State state) =>
            await state.ResourceTimer.CountAsync() == 1 ||
            Regex.IsMatch(state.BlockedReason ?? "", @"^\s*Enough resources on\b",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static TimeSpan? ParseDuration(string value)
        {
            var text = value.Trim();
            var parts = text.Split(':');
            if (parts.Length == 3 &&
                int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var hours) &&
                int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var minutes) &&
                int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) &&
                minutes < 60 && seconds < 60)
            {
                var elapsedSeconds = hours * 3600L + minutes * 60L + seconds;
                if (elapsedSeconds <= TimeSpan.MaxValue.Ticks / TimeSpan.TicksPerSecond)
                    return TimeSpan.FromTicks(elapsedSeconds * TimeSpan.TicksPerSecond);
            }

            return TimeSpan.TryParseExact(text, "d\\.hh\\:mm\\:ss", CultureInfo.InvariantCulture, out var elapsed)
                ? elapsed
                : null;
        }
    }
}
