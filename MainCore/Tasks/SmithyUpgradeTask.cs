using MainCore.Commands.Navigate;
using MainCore.Commands.Features.UseHeroItem;
using MainCore.Infrasturecture.Extensions;
using MainCore.Tasks.Base;

namespace MainCore.Tasks
{
    [Handler]
    public sealed partial class SmithyUpgradeTask(
        IDbContextFactory<AppDbContext> contextFactory,
        IHandler<ToBuildingByTypeCommand.Command, Result> toBuildingCommand,
        IHandler<UseSmithyHeroResourceCommand.Command, Result> useHeroResourceCommand,
        IChromeBrowser browser,
        ILogger logger)
    {
        private const int RetryMinutes = 5;

        public sealed class Task(AccountId accountId, VillageId villageId) : VillageTask(accountId, villageId)
        {
            protected override string TaskName => "Smithy troop upgrade";

            public override bool CanStart(AppDbContext context) =>
                context.BooleanByName(VillageId, VillageSettingEnums.SmithyUpgradeEnable);
        }

        private sealed record Settings(bool Enabled, TroopEnums Troop, int Target, TribeEnums Tribe,
            bool UseSpecialUpgrade, int MinimumMinutes, bool UseHeroResources);

        private Settings ReadSettings(VillageId villageId)
        {
            using var context = contextFactory.CreateDbContext();
            var minimumKey = VillageSettingEnums.SpecialUpgradeMinimumMinutes;
            var minimum = context.ByName(villageId, [minimumKey])
                .GetValueOrDefault(minimumKey, AppDbContext.VillageDefaultSettings[minimumKey]);
            return new Settings(
                context.BooleanByName(villageId, VillageSettingEnums.SmithyUpgradeEnable),
                (TroopEnums)context.ByName(villageId, VillageSettingEnums.SmithyUpgradeTroop),
                context.ByName(villageId, VillageSettingEnums.SmithyUpgradeTargetLevel),
                (TribeEnums)context.ByName(villageId, VillageSettingEnums.Tribe),
                context.BooleanByName(villageId, VillageSettingEnums.UseSpecialUpgrade),
                minimum,
                context.BooleanByName(villageId, VillageSettingEnums.SmithyUseHeroResources));
        }

        private async ValueTask<Result> HandleAsync(Task task, CancellationToken cancellationToken)
        {
            var settings = ReadSettings(task.VillageId);
            if (!settings.Enabled) return Result.Ok();
            var troops = settings.Tribe.GetInfantryTroops()
                .Concat(settings.Tribe.GetCavalryTroops()).Concat(settings.Tribe.GetSiegeTroops());
            if (!troops.Contains(settings.Troop) || settings.Target is < 1 or > 20)
                return Stop.Error.WithError("Invalid Smithy troop or target level; check village settings.");

            var result = await toBuildingCommand.HandleAsync(new(task.VillageId, BuildingEnums.Smithy), cancellationToken);
            if (result.IsFailed)
            {
                if (!result.HasError<MissingBuilding>()) return result;
                return RetryLater(task, "Smithy is missing.");
            }

            var state = await SmithyUpgradeParser.Read(browser.CurrentPage, settings.Troop);
            if (state.IsFailed)
                return RetryLater(task, string.Join("; ", state.Errors.Select(error => error.Message)));

            cancellationToken.ThrowIfCancellationRequested();
            if (ReadSettings(task.VillageId) != settings)
                return RetryLater(task, "Smithy settings changed during navigation.");

            if (state.Value.ResearchInProgress)
            {
                if (state.Value.ResearchWait is not { } researchWait)
                    return Stop.Error.WithError("Smithy research is in progress but its completion countdown is missing or invalid.");
                return RetryLater(task, "Smithy research is already in progress.", researchWait);
            }

            if (state.Value.Level >= settings.Target)
            {
                logger.Information("Smithy upgrade target reached for {Troop}: level {Level}.",
                    settings.Troop, state.Value.Level);
                return Result.Ok();
            }
            var levelBeforeUpgrade = state.Value.Level;

            var button = state.Value.UpgradeButton;
            if (await button.CountAsync() != 1 || !await button.IsEnabledAsync() ||
                await button.EvaluateAsync<bool>("el => el.classList.contains('disabled')"))
            {
                var wait = await SmithyUpgradeParser.ResourceWait(state.Value, DateTime.Now);
                if (settings.UseHeroResources && await SmithyUpgradeParser.IsResourceShortage(state.Value) &&
                    await state.Value.FillUp.CountAsync() > 0)
                {
                    result = await useHeroResourceCommand.HandleAsync(
                        new(state.Value.FillUp, state.Value.Resources, () => ReadSettings(task.VillageId) == settings),
                        cancellationToken);
                    if (result.HasError<SmithyHeroResourcesUnavailable>())
                        return RetryLater(task, "Hero resources or storage capacity are insufficient.", wait);
                    if (result.HasError<Skip>())
                        return RetryLater(task, "Smithy settings changed during Hero resource transfer.");
                    if (result.IsFailed) return result;

                    state = await SmithyUpgradeParser.Read(browser.CurrentPage, settings.Troop);
                    if (state.IsFailed)
                        return RetryLater(task, string.Join("; ", state.Errors.Select(error => error.Message)));
                    cancellationToken.ThrowIfCancellationRequested();
                    if (ReadSettings(task.VillageId) != settings)
                        return RetryLater(task, "Smithy settings changed after Hero resource transfer.");
                    if (state.Value.ResearchInProgress || state.Value.Level >= settings.Target)
                        return RetryLater(task, "Smithy state changed after Hero resource transfer.");
                    button = state.Value.UpgradeButton;
                    if (await button.CountAsync() != 1 || !await button.IsEnabledAsync() ||
                        await button.EvaluateAsync<bool>("el => el.classList.contains('disabled')"))
                        return RetryLater(task, state.Value.BlockedReason ?? "Smithy upgrade remains unavailable after Hero transfer.");
                }
                else return RetryLater(task, state.Value.BlockedReason ?? "Normal Smithy upgrade is unavailable.", wait);
            }
            var action = await button.GetAttributeAsync("onclick") ?? "";
            var unitSlot = ((int)settings.Troop - 1) % 10 + 1;
            if (!System.Text.RegularExpressions.Regex.IsMatch(action, @"[?&]action=research(?:&|['""])") ||
                !System.Text.RegularExpressions.Regex.IsMatch(action, $@"[?&]t=t{unitSlot}(?:&|['""])"))
                return RetryLater(task, "Normal Smithy upgrade action is missing or does not match the selected troop.");

            var useSpecial = settings.UseSpecialUpgrade && settings.MinimumMinutes >= 0 &&
                (settings.MinimumMinutes == 0 || state.Value.Duration > TimeSpan.FromMinutes(settings.MinimumMinutes));
            if (settings.UseSpecialUpgrade && settings.MinimumMinutes < 0)
                logger.Warning("Invalid special upgrade minimum time {Minutes}; using the normal Smithy upgrade.", settings.MinimumMinutes);
            else if (settings.UseSpecialUpgrade && settings.MinimumMinutes > 0 && state.Value.Duration is null)
                logger.Warning("Could not read the normal Smithy upgrade duration; using the normal upgrade.");

            if (useSpecial)
            {
                var special = state.Value.SpecialButton;
                var specialAction = await special.CountAsync() == 1 ? await special.GetAttributeAsync("onclick") : null;
                if (specialAction is not null && await special.IsEnabledAsync() &&
                    !await special.EvaluateAsync<bool>("el => el.classList.contains('disabled')") &&
                    System.Text.RegularExpressions.Regex.IsMatch(specialAction,
                        $@"^\s*useVideoFeature\s*\(\s*\{{\s*[""']t[""']\s*:\s*[""']t{unitSlot}[""']"))
                    button = special;
                else
                {
                    useSpecial = false;
                    logger.Warning("Special Smithy upgrade button is unavailable or invalid; using the normal upgrade.");
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (ReadSettings(task.VillageId) != settings)
                return RetryLater(task, "Smithy settings changed before the upgrade.");

            try
            {
                result = await browser.Click(button);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return Stop.Error.WithError($"Smithy upgrade click outcome is uncertain; check the game before resuming: {exception.Message}");
            }
            if (result.IsFailed)
                return Stop.Error.WithError("Smithy upgrade click failed or is uncertain; check the game before resuming: " +
                    string.Join("; ", result.Errors.Select(error => error.Message)));

            if (useSpecial)
            {
                try
                {
                    result = await VideoFeature.Watch(browser, cancellationToken);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    return Stop.Error.WithError($"Special Smithy upgrade outcome is uncertain; check the game before resuming: {exception.Message}");
                }
                if (result.IsFailed)
                    return Stop.Error.WithError("Special Smithy upgrade was not confirmed; check the game before resuming: " +
                        string.Join("; ", result.Errors.Select(error => error.Message)));
            }

            var queued = browser.CurrentPage.Locator(
                $"#build.gid13 table.under_progress tbody tr:has(td.desc img.unit.u{(int)settings.Troop})");
            result = await browser.Wait(queued);
            if (result.IsFailed)
                return Stop.Error.WithError("Smithy upgrade started but its completion could not be confirmed; check the game before resuming: " +
                    string.Join("; ", result.Errors.Select(error => error.Message)));

            state = await SmithyUpgradeParser.Read(browser.CurrentPage, settings.Troop);
            if (state.IsFailed)
                return Stop.Error.WithError("Smithy upgrade started but its completion countdown could not be read; check the game before resuming: " +
                    string.Join("; ", state.Errors.Select(error => error.Message)));
            if (!state.Value.ResearchInProgress || state.Value.ResearchWait is not { } completionWait)
                return Stop.Error.WithError("Smithy upgrade started but its completion countdown could not be confirmed; check the game before resuming.");

            logger.Information("Started Smithy upgrade for {Troop} from level {Level}.",
                settings.Troop, levelBeforeUpgrade);
            task.ExecuteAt = DateTime.Now.Add(completionWait);
            return Result.Ok();
        }

        private Result RetryLater(Task task, string reason, TimeSpan? wait = null)
        {
            logger.Warning("Smithy upgrade in village {VillageId} deferred: {Reason}", task.VillageId.Value, reason);
            task.ExecuteAt = DateTime.Now.Add(wait ?? TimeSpan.FromMinutes(RetryMinutes));
            return Result.Ok();
        }
    }
}
