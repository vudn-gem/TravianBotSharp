using System.Diagnostics;
using System.Globalization;

using MainCore.Parsers;

namespace MainCore.Services
{
    public static class ConquestDelayTester
    {
        public sealed record Measurement(
            int TroopIndex,
            DateTimeOffset SendButtonClickedAt,
            string? SendRequestMethod,
            DateTimeOffset? SendRequestStartedAt,
            DateTimeOffset? SendResponseAt,
            DateTimeOffset ConfirmFormReadyAt,
            TimeSpan? SendRequestLatency,
            TimeSpan? SendToConfirmForm,
            DateTimeOffset ConfirmClickAt,
            string? ConfirmRequestMethod,
            DateTimeOffset? ConfirmRequestStartedAt,
            DateTimeOffset? ConfirmResponseAt,
            TimeSpan? ConfirmRequestLatency,
            DateTimeOffset? RallyPointDisplayedAt,
            TimeSpan? ConfirmToRallyPoint,
            IReadOnlyList<string> RallyPointRows);

        public static async Task<Result<Measurement>> Run(
            IChromeBrowser browser, VillageId villageId, int targetX, int targetY,
            CancellationToken cancellationToken = default)
        {
            Result<Measurement>? measurement = null;
            var result = await RallyPointSendTroopsTab.Run(browser, villageId, async page =>
            {
                measurement = await SendAndMeasure(browser, page, villageId, targetX, targetY, cancellationToken);
                return measurement.IsSuccess ? Result.Ok() : Result.Fail(measurement.Errors);
            }, cancellationToken);
            if (result.IsFailed) return Result.Fail(result.Errors);
            return measurement ?? Result.Fail("The Conquest delay test produced no measurement.");
        }

        private static async Task<Result<Measurement>> SendAndMeasure(
            IChromeBrowser browser, IPage page, VillageId villageId, int targetX, int targetY,
            CancellationToken cancellationToken)
        {
            var available = await EvasionTroopsParser.ReadAvailable(page, villageId, cancellationToken);
            if (available.IsFailed) return Result.Fail(available.Errors);

            var troopIndex = Array.FindIndex(available.Value, 0, 7, count => count > 0);
            if (troopIndex < 0)
                troopIndex = Array.FindIndex(available.Value, 8, 2, count => count > 0);
            if (troopIndex < 0)
                return Result.Fail("No available non-Hero troop can be used for the delay test.");

            var form = RallyPointSendTroopsTab.SendForm(page);
            foreach (var (name, coordinate) in new[] { ("x", targetX), ("y", targetY) })
            {
                var input = form.Locator($"input[name='{name}']");
                if (await input.CountAsync() != 1 || !await input.IsEnabledAsync() ||
                    await input.GetAttributeAsync("type") == "hidden")
                    return Result.Fail($"Rally Point coordinate field '{name}' is unavailable.");
                var inputResult = await browser.Input(input, coordinate.ToString(CultureInfo.InvariantCulture));
                if (inputResult.IsFailed) return inputResult;
            }

            var troopInput = form.Locator($"#troops input[name='troop[t{troopIndex + 1}]']");
            if (await troopInput.CountAsync() != 1 || !await troopInput.IsEnabledAsync())
                return Result.Fail("The selected troop field is unavailable.");
            var fillResult = await FarmTargetTroopsParser.FillSendTroopInput(browser, troopInput, 1);
            if (fillResult.IsFailed) return fillResult;

            var attackType = form.Locator("input[type='radio'][name='c'][value='3'], input[type='radio'][name='eventType'][value='3']");
            if (await attackType.CountAsync() != 1 || !await attackType.IsEnabledAsync())
                return Result.Fail("Rally Point Attack: Normal option is missing or disabled.");
            await attackType.CheckAsync();
            if (!await attackType.IsCheckedAsync())
                return Result.Fail("Rally Point Attack: Normal option could not be selected.");

            var sendButton = form.Locator("button[type='submit']");
            if (await sendButton.CountAsync() != 1 || !await sendButton.IsEnabledAsync())
                return Result.Fail("The Rally Point troop form submit button is missing, ambiguous or disabled.");
            var sendAction = await GetSameOriginAction(page, form);
            if (sendAction is null)
                return Result.Fail("The Rally Point troop form submits to an unexpected destination.");

            using var sendTrace = new PostRequestTrace(page, sendAction);
            sendTrace.Begin();
            var sendButtonClickedAt = DateTimeOffset.Now;
            await sendButton.ClickAsync();

            var confirmForm = page.Locator("#troopSendForm");
            await confirmForm.Locator("#confirmSendTroops").WaitForAsync();
            var confirmFormReadyAt = DateTimeOffset.Now;
            var sendRequest = sendTrace.End();
            if (await confirmForm.CountAsync() != 1 ||
                !await RallyPointSendTroopsTab.HasVillage(page, villageId))
                return Result.Fail("The confirmation form is missing or belongs to a different village.");

            var origin = new Uri(page.Url);
            var actionValue = await confirmForm.GetAttributeAsync("action");
            if (!Uri.TryCreate(origin, actionValue, out var action) ||
                action.Scheme != origin.Scheme || action.Authority != origin.Authority ||
                action.AbsolutePath != "/building" || HeroOasisParser.Query(action, "tt") != "2")
                return Result.Fail("The confirmation form submits to an unexpected destination.");

            foreach (var (name, coordinate) in new[] { ("x", targetX), ("y", targetY) })
            {
                var input = confirmForm.Locator($"input[type='hidden'][name='{name}']");
                if (await input.CountAsync() != 1 ||
                    await input.GetAttributeAsync("value") != coordinate.ToString(CultureInfo.InvariantCulture))
                    return Result.Fail("The confirmation target does not match the entered coordinates.");
            }

            var eventType = confirmForm.Locator("input[type='hidden'][name='eventType']");
            var village = confirmForm.Locator("input[type='hidden'][name='troops[0][villageId]']");
            if (await eventType.CountAsync() != 1 || await eventType.GetAttributeAsync("value") != "3" ||
                await village.CountAsync() != 1 ||
                await village.GetAttributeAsync("value") != villageId.Value.ToString(CultureInfo.InvariantCulture))
                return Result.Fail("The confirmation is not the expected normal attack from the selected village.");

            for (var index = 0; index < 10; index++)
            {
                var input = confirmForm.Locator($"input[type='hidden'][name='troops[0][t{index + 1}]']");
                if (await input.CountAsync() != 1 ||
                    await input.GetAttributeAsync("value") != (index == troopIndex ? "1" : "0"))
                    return Result.Fail("The confirmation troop count differs from the one-troop test.");
            }

            var confirm = confirmForm.Locator("#confirmSendTroops");
            if (await confirm.CountAsync() != 1 || !await confirm.IsEnabledAsync())
                return Result.Fail("The final Confirm button is unavailable.");

            using var confirmTrace = new PostRequestTrace(page, action);
            confirmTrace.Begin();
            var confirmClickAt = DateTimeOffset.Now;
            browser.Logger.Information(
                "Conquest delay test: final Confirm clicked at {ConfirmClickAt} for village {VillageId}, target ({X}|{Y})",
                confirmClickAt, villageId.Value, targetX, targetY);
            try
            {
                await confirm.ClickAsync();
                var confirmResponse = await confirmTrace.WaitForResponse(TimeSpan.FromSeconds(15), cancellationToken);
                var confirmRequest = confirmTrace.End();
                if (confirmResponse is null)
                {
                    browser.Logger.Warning(
                        "Conquest delay test: no server response observed within 15 seconds for target ({X}|{Y}); request method {Method}, started {RequestStartedAt}. Check the game before retrying",
                        targetX, targetY, confirmRequest.Method ?? "not observed", confirmRequest.RequestStartedAt);
                    return Result.Fail("No server response was observed within 15 seconds after final Confirm. The attack outcome is uncertain; check the game before retrying.");
                }
                if (confirmResponse.Status is < 200 or >= 400)
                    return Result.Fail($"The attack request returned HTTP {confirmResponse.Status} after {confirmResponse.Latency?.TotalMilliseconds:F0} ms. Check the game before retrying.");

                await page.WaitForLoadStateAsync(LoadState.DOMContentLoaded);
                if (await page.Locator("#troopSendForm").CountAsync() > 0 ||
                    await page.Locator("#content .errorMessage, #content .errorMessageContainer").CountAsync() > 0)
                    return Result.Fail($"The attack outcome could not be verified (request response: {confirmResponse?.Latency?.TotalMilliseconds:F0} ms). Check the game before retrying.");

                DateTimeOffset? rallyPointDisplayedAt = null;
                IReadOnlyList<string> rallyPointRows = [];
                var overview = page.Locator("#content.buildRallyPoint .rallyPointOverviewContainer");
                try
                {
                    await overview.WaitForAsync(new() { Timeout = 10_000 });
                    var outgoing = await OutgoingTroopsNavigation.Open(browser, villageId, cancellationToken);
                    if (outgoing.IsFailed)
                    {
                        browser.Logger.Warning(
                            "Conquest delay test: could not open outgoing troops after Confirm: {Errors}. Check the game before retrying",
                            string.Join("; ", outgoing.Errors.Select(error => error.Message)));
                        return Result.Fail(outgoing.Errors).WithError(
                            "Final Confirm was already clicked. Check the game before retrying; no automatic resend.");
                    }
                    await overview.WaitForAsync(new() { Timeout = 10_000 });
                    var tables = page.Locator("#content.buildRallyPoint .rallyPointOverviewContainer table.troop_details.outAttack, #content.buildRallyPoint .rallyPointOverviewContainer table.troop_details.outRaid");
                    var rows = await tables.EvaluateAllAsync<string[]>(
                        "nodes => nodes.map(node => (node.innerText || '').replace(/\\s+/g, ' ').trim())");
                    rallyPointRows = rows.Where(row => row.Length > 0).Select(row =>
                        row.Length > 400 ? row[..400] + "…" : row).ToArray();
                    var targetMarker = $"({targetX}|{targetY})";
                    if (rows.Any(row => row.Replace(" ", "", StringComparison.Ordinal).Contains(targetMarker, StringComparison.Ordinal)))
                        rallyPointDisplayedAt = DateTimeOffset.Now;
                    else
                        browser.Logger.Warning(
                            "Conquest delay test: Rally Point overview loaded, but no outgoing row matched target ({X}|{Y}); rows: {RallyPointRows}",
                            targetX, targetY, string.Join(" || ", rallyPointRows));
                }
                catch (TimeoutException)
                {
                    browser.Logger.Warning(
                        "Conquest delay test: attack confirmation completed, but Rally Point overview did not appear within 10 seconds for ({X}|{Y})",
                        targetX, targetY);
                }

                var measurement = new Measurement(
                    troopIndex + 1,
                    sendButtonClickedAt,
                    sendRequest.Method,
                    sendRequest.RequestStartedAt,
                    sendRequest.ResponseAt,
                    confirmFormReadyAt,
                    sendRequest.Latency,
                    sendRequest.RequestStartedAt is { } sendStarted ? confirmFormReadyAt - sendStarted : null,
                    confirmClickAt,
                    confirmRequest.Method,
                    confirmRequest.RequestStartedAt,
                    confirmResponse?.ResponseAt,
                    confirmResponse?.Latency,
                    rallyPointDisplayedAt,
                    rallyPointDisplayedAt is { } displayed ? displayed - confirmClickAt : null,
                    rallyPointRows);
                LogMeasurement(browser, villageId, targetX, targetY, measurement);
                return Result.Ok(measurement);
            }
            finally
            {
                confirmTrace.End();
            }
        }

        private static async Task<Uri?> GetSameOriginAction(IPage page, ILocator form)
        {
            var origin = new Uri(page.Url);
            return Uri.TryCreate(origin, await form.GetAttributeAsync("action"), out var action) &&
                action.Scheme == origin.Scheme && action.Authority == origin.Authority &&
                action.AbsolutePath == "/building" && HeroOasisParser.Query(action, "tt") == "2"
                ? action : null;
        }

        private static void LogMeasurement(
            IChromeBrowser browser, VillageId villageId, int targetX, int targetY, Measurement measurement)
        {
            browser.Logger.Information(
                "Conquest delay test timeline for village {VillageId}, target ({X}|{Y}), troop t{TroopIndex}: " +
                "Send clicked {SendClickedAt}; {SendRequestMethod} request started {SendRequestStartedAt}; server response {SendResponseAt} " +
                "(request-to-response {SendLatencyMs} ms); Confirm troop form ready {ConfirmFormReadyAt} " +
                "(request-to-form {SendToFormMs} ms); final Confirm clicked by TBS {ConfirmClickAt}; " +
                "Confirm {ConfirmRequestMethod} request started {ConfirmRequestStartedAt}; server response {ConfirmResponseAt} " +
                "(request-to-response {ConfirmLatencyMs} ms); matching Rally Point row displayed {RallyPointDisplayedAt} " +
                "(click-to-display {ConfirmToRallyPointMs} ms); outgoing rows: {RallyPointRows}",
                villageId.Value, targetX, targetY, measurement.TroopIndex,
                measurement.SendButtonClickedAt, measurement.SendRequestMethod ?? "request", measurement.SendRequestStartedAt, measurement.SendResponseAt,
                Milliseconds(measurement.SendRequestLatency), measurement.ConfirmFormReadyAt,
                Milliseconds(measurement.SendToConfirmForm), measurement.ConfirmClickAt,
                measurement.ConfirmRequestMethod ?? "request", measurement.ConfirmRequestStartedAt, measurement.ConfirmResponseAt,
                Milliseconds(measurement.ConfirmRequestLatency), measurement.RallyPointDisplayedAt,
                Milliseconds(measurement.ConfirmToRallyPoint), string.Join(" || ", measurement.RallyPointRows));
        }

        private static string Milliseconds(TimeSpan? value) =>
            value is { } duration ? duration.TotalMilliseconds.ToString("F0", CultureInfo.InvariantCulture) : "n/a";

        private sealed class PostRequestTrace : IDisposable
        {
            private readonly IPage _page;
            private readonly Uri _action;
            private readonly object _sync = new();
            private readonly TaskCompletionSource<ResponseResult> _response =
                new(TaskCreationOptions.RunContinuationsAsynchronously);
            private IRequest? _request;
            private string? _method;
            private DateTimeOffset? _requestStartedAt;
            private DateTimeOffset? _responseAt;
            private TimeSpan? _requestLatency;
            private long _requestStartedTimestamp;
            private bool _active;

            public PostRequestTrace(IPage page, Uri action)
            {
                _page = page;
                _action = action;
                _page.Request += OnRequest;
                _page.Response += OnResponse;
            }

            public void Begin()
            {
                lock (_sync)
                {
                    _request = null;
                    _method = null;
                    _requestStartedAt = null;
                    _responseAt = null;
                    _requestLatency = null;
                    _requestStartedTimestamp = 0;
                    _active = true;
                }
            }

            public async Task<ResponseResult?> WaitForResponse(TimeSpan timeout, CancellationToken cancellationToken)
            {
                try
                {
                    return await _response.Task.WaitAsync(timeout, cancellationToken);
                }
                catch (TimeoutException)
                {
                    return null;
                }
            }

            public RequestResult End()
            {
                lock (_sync)
                {
                    _active = false;
                    return new(_method, _requestStartedAt, _responseAt, _requestLatency);
                }
            }

            private void OnRequest(object? _, IRequest request)
            {
                if (!Uri.TryCreate(request.Url, UriKind.Absolute, out var requestUri) ||
                    requestUri.Scheme != _action.Scheme || requestUri.Authority != _action.Authority ||
                    requestUri.AbsolutePath != _action.AbsolutePath ||
                    HeroOasisParser.Query(requestUri, "tt") != HeroOasisParser.Query(_action, "tt"))
                    return;
                lock (_sync)
                {
                    if (!_active || _request is not null) return;
                    _request = request;
                    _method = request.Method;
                    _requestStartedAt = DateTimeOffset.Now;
                    _requestStartedTimestamp = Stopwatch.GetTimestamp();
                }
            }

            private void OnResponse(object? _, IResponse response)
            {
                lock (_sync)
                {
                    if (!_active || _request is null || !ReferenceEquals(response.Request, _request)) return;
                    _responseAt = DateTimeOffset.Now;
                    _requestLatency = Stopwatch.GetElapsedTime(_requestStartedTimestamp);
                    _response.TrySetResult(new(response.Status, _responseAt, _requestLatency));
                }
            }

            public void Dispose()
            {
                lock (_sync) _active = false;
                _page.Request -= OnRequest;
                _page.Response -= OnResponse;
            }

            public sealed record RequestResult(string? Method, DateTimeOffset? RequestStartedAt, DateTimeOffset? ResponseAt, TimeSpan? Latency);
            public sealed record ResponseResult(int Status, DateTimeOffset? ResponseAt, TimeSpan? Latency);
        }
    }
}
