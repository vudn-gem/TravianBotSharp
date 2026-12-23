using System.Globalization;
using System.Text.RegularExpressions;

namespace MainCore.Parsers
{
    public static class CelebrationParser
    {
        public sealed record State(int Level, int QueueCount, TimeSpan? Ongoing, ILocator Row, ILocator Button,
            ILocator FillUp, ILocator Resources, ILocator ResourceTimer, string? BlockedReason);

        public static async Task<Result<int>> ReadLevel(IPage page)
        {
            var hall = page.Locator("#build.gid24");
            if (await hall.CountAsync() != 1)
                return Result.Fail("Town Hall page is missing or ambiguous.");
            var classes = await hall.GetAttributeAsync("class") ?? "";
            var matches = Regex.Matches(classes, @"(?:^|\s)level([0-9]+)(?=\s|$)");
            if (matches.Count != 1 || !int.TryParse(matches[0].Groups[1].Value, out var level) || level is < 1 or > 20)
                return Result.Fail("Town Hall level is missing or invalid.");
            return Result.Ok(level);
        }

        public static async Task<Result<State>> Read(IPage page, bool great)
        {
            var readLevel = await ReadLevel(page);
            if (readLevel.IsFailed) return Result.Fail(readLevel.Errors);
            var level = readLevel.Value;
            var hall = page.Locator("#build.gid24");
            var rows = hall.Locator(".build_details.researches > .research");
            var rowCount = await rows.CountAsync();
            if (rowCount < 1 || level >= 10 && rowCount != 2)
                return Result.Fail("Celebration options are missing or ambiguous.");
            var row = rows.Nth(great && level >= 10 ? 1 : 0);
            var button = row.Locator(".cta button[type=button].green:not(.gold):not(.purple)");
            if (await button.CountAsync() > 1)
                return Result.Fail("Celebration button is ambiguous.");

            var queue = hall.Locator("table.under_progress tbody tr");
            var count = await queue.CountAsync();
            TimeSpan? ongoing = null;
            for (var i = 0; i < count; i++)
            {
                var timer = queue.Nth(i).Locator("td.dur .timer");
                if (await timer.CountAsync() != 1)
                    return Result.Fail("Celebration countdown is missing or ambiguous.");
                var value = await timer.GetAttributeAsync("data-value") ?? await timer.GetAttributeAsync("value");
                if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) || seconds < 0)
                    return Result.Fail("Celebration countdown is invalid.");
                var remaining = TimeSpan.FromSeconds(seconds + 1L);
                if (ongoing is null || remaining < ongoing.Value) ongoing = remaining;
            }
            var error = row.Locator(".errorMessage");
            var reasons = await error.AllInnerTextsAsync();
            return Result.Ok(new State(level, count, ongoing, row, button,
                row.Locator(".resourceWrapper.charges .resource.transfer.fillUp"),
                row.Locator(".resourceWrapper.charges .resource"),
                row.Locator(".errorMessage .timer"),
                reasons.Count > 0 ? string.Join("\n", reasons) : null));
        }

        public static async Task<bool> IsResourceShortage(State state) =>
            await state.ResourceTimer.CountAsync() == 1 ||
            Regex.IsMatch(state.BlockedReason ?? "", @"^\s*Enough resources on\b",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Multiline);

        public static bool IsQueueFull(State state) =>
            Regex.IsMatch(state.BlockedReason ?? "", @"^\s*There is already a celebration going on\.\s*$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Multiline);

        public static async Task<TimeSpan?> ResourceWait(State state, DateTime now)
        {
            if (await state.ResourceTimer.CountAsync() == 1)
            {
                var value = await state.ResourceTimer.GetAttributeAsync("data-value") ??
                            await state.ResourceTimer.GetAttributeAsync("value");
                if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) && seconds > 0)
                    return TimeSpan.FromSeconds(seconds + 1L);
            }

            var match = Regex.Match(state.BlockedReason ?? "",
                @"^\s*Enough resources on\s+(\d{1,2})/(\d{1,2})\s+at\s+(\d{1,2}):(\d{2})\.\s*$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Multiline);
            if (!match.Success) return null;
            var month = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            var day = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
            var hour = int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture);
            var minute = int.Parse(match.Groups[4].Value, CultureInfo.InvariantCulture);
            if (month is < 1 or > 12 || hour > 23 || minute > 59) return null;
            var year = now.Year;
            if (month == 1 && now.Month == 12) year++;
            if (day < 1 || day > DateTime.DaysInMonth(year, month)) return null;
            var target = new DateTime(year, month, day, hour, minute, 0).AddMinutes(1);
            return target > now ? target - now : null;
        }
    }
}
