using System.Globalization;
using System.Text.RegularExpressions;

namespace MainCore.Commands.Features.UseHeroItem
{
    [Handler]
    public sealed partial class UseSmithyHeroResourceCommand(IChromeBrowser browser)
    {
        public sealed record Command(ILocator FillUp, ILocator Resources, Func<bool> Validate);

        private static readonly string[] Names = ["lumber", "clay", "iron", "crop"];

        private async ValueTask<Result> HandleAsync(Command command, CancellationToken cancellationToken)
        {
            if (await command.Resources.CountAsync() != 4 || await command.FillUp.CountAsync() < 1)
                return Stop.Error.WithError("Smithy resource costs or transfer controls are missing.");
            var costs = new long[4];
            for (var i = 0; i < costs.Length; i++)
            {
                var resource = command.Resources.Nth(i);
                var value = resource.Locator(".value");
                if (await resource.Locator($"i.r{i + 1}Big").CountAsync() != 1 ||
                    await value.CountAsync() != 1 || !TryNumber(await value.InnerTextAsync(), out costs[i]))
                    return Stop.Error.WithError("Smithy resource costs are invalid or ambiguous.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (!command.Validate()) return Skip.Error.WithError("Smithy settings changed before opening the Hero transfer.");
            var result = await browser.Click(command.FillUp.First);
            if (result.IsFailed) return result;
            var dialog = InventoryParser.GetResourceTransferDialog(browser.CurrentPage);
            result = await browser.Wait(dialog);
            if (result.IsFailed) return result;
            if (await dialog.CountAsync() != 1)
                return Stop.Error.WithError("Hero resource transfer dialog is ambiguous.");

            var missing = false;
            var anyTransfer = false;
            foreach (var (name, index) in Names.Select((name, index) => (name, index)))
            {
                var row = dialog.Locator($".resourceRow:has(input[name='{name}'])");
                var input = row.Locator($"input[name='{name}']");
                var header = row.Locator(".resourceRowHeader > div:nth-child(2)");
                var inventory = row.Locator(".heroItem .count");
                if (await row.CountAsync() != 1 || await input.CountAsync() != 1 ||
                    await header.CountAsync() != 1 || await inventory.CountAsync() > 1)
                    return Stop.Error.WithError($"Hero {name} transfer data is missing or ambiguous.");
                var parts = (await header.InnerTextAsync()).Split('→');
                if (parts.Length != 2 || !TryNumber(parts[0], out var current) ||
                    !TryNumber(parts[1], out var limit) ||
                    !long.TryParse(await input.InputValueAsync(), NumberStyles.None, CultureInfo.InvariantCulture, out var selected))
                    return Stop.Error.WithError($"Hero {name} transfer data is invalid.");
                var needed = Math.Max(0, costs[index] - current);
                var available = 0L;
                if (await inventory.CountAsync() == 1 && !TryNumber(await inventory.InnerTextAsync(), out available))
                    return Stop.Error.WithError($"Hero {name} inventory is invalid.");
                if (limit < costs[index] || selected != needed || available < needed)
                    missing = true;
                anyTransfer |= needed > 0;
            }

            if (missing || !anyTransfer)
            {
                result = await browser.Refresh();
                if (result.IsFailed) return result;
                return Result.Fail(new SmithyHeroResourcesUnavailable());
            }

            var confirm = InventoryParser.GetResourceConfirmButton(browser.CurrentPage);
            if (await confirm.CountAsync() != 1 || !await confirm.IsEnabledAsync())
                return Stop.Error.WithError("Hero resource transfer confirmation is missing or disabled.");
            cancellationToken.ThrowIfCancellationRequested();
            if (!command.Validate()) return Skip.Error.WithError("Smithy settings changed before confirming the Hero transfer.");
            try
            {
                result = await browser.Click(confirm);
                if (result.IsSuccess) result = await browser.WaitPageChanged("&reload=auto");
                if (result.IsSuccess) result = await browser.WaitPageChanged(@"^(?!.*reload=auto).*");
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return Stop.Error.WithError($"Hero resource transfer outcome is uncertain; check the game: {exception.Message}");
            }
            return result.IsSuccess ? Result.Ok() :
                Stop.Error.WithError("Hero resource transfer outcome is uncertain; check the game: " +
                    string.Join("; ", result.Errors.Select(error => error.Message)));
        }

        private static bool TryNumber(string text, out long number)
        {
            var cleaned = Regex.Replace(text, @"[\s,.\u200e\u200f\u202a-\u202e\u2066-\u2069]", "");
            return long.TryParse(cleaned, NumberStyles.None, CultureInfo.InvariantCulture, out number);
        }
    }
}
