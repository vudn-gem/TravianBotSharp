using MainCore.Commands.Features.UseHeroItem;
using MainCore.Commands.Navigate;
using MainCore.Infrasturecture.Extensions;
using MainCore.Tasks.Base;
using System.Text.RegularExpressions;

namespace MainCore.Tasks
{
    [Handler]
    public sealed partial class CelebrationTask(
        IDbContextFactory<AppDbContext> contextFactory,
        IHandler<ToBuildingByTypeCommand.Command, Result> toBuilding,
        IHandler<UseSmithyHeroResourceCommand.Command, Result> useHeroResources,
        IChromeBrowser browser,
        ILogger logger)
    {
        public sealed class Task(AccountId accountId, VillageId villageId) : VillageTask(accountId, villageId)
        {
            protected override string TaskName => "Town Hall celebration";
            public override bool CanStart(AppDbContext context) =>
                context.BooleanByName(VillageId, VillageSettingEnums.CelebrationEnable);
        }

        private sealed record Settings(bool Enabled, bool Great, bool UseHero, bool QueueTwo);

        private Settings ReadSettings(VillageId village)
        {
            using var context = contextFactory.CreateDbContext();
            return new(context.BooleanByName(village, VillageSettingEnums.CelebrationEnable),
                context.BooleanByName(village, VillageSettingEnums.CelebrationGreat),
                context.BooleanByName(village, VillageSettingEnums.CelebrationUseHeroResources),
                context.BooleanByName(village, VillageSettingEnums.CelebrationQueueTwoGreat));
        }

        private async ValueTask<Result> HandleAsync(Task task, CancellationToken cancellationToken)
        {
            var settings = ReadSettings(task.VillageId);
            if (!settings.Enabled) return Result.Ok();
            var result = await toBuilding.HandleAsync(new(task.VillageId, BuildingEnums.TownHall), cancellationToken);
            if (result.HasError<MissingBuilding>())
            {
                logger.Warning("Celebration skipped: Town Hall is missing in village {VillageId}.", task.VillageId.Value);
                return Skip.Error.WithError("Town Hall is missing.");
            }
            if (result.IsFailed) return result;

            var level = await CelebrationParser.ReadLevel(browser.CurrentPage);
            if (level.IsFailed) return Stop.Error.WithError(string.Join("; ", level.Errors.Select(x => x.Message)));
            if (settings.Great && level.Value < 10)
            {
                logger.Warning("Great celebration skipped: Town Hall level {Level} is below 10.", level.Value);
                return Skip.Error.WithError("Great celebration requires Town Hall level 10.");
            }
            var snapshot = await CelebrationParser.Read(browser.CurrentPage, settings.Great);
            if (snapshot.IsFailed) return Stop.Error.WithError(string.Join("; ", snapshot.Errors.Select(x => x.Message)));
            var state = snapshot.Value;
            var maximum = settings.QueueTwo ? 2 : 1;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (ReadSettings(task.VillageId) != settings)
                    return Schedule(task, TimeSpan.FromMinutes(5), "Celebration settings changed.");

                if (state.QueueCount >= maximum)
                    return Schedule(task, state.Ongoing!.Value, "Celebration queue is in progress.");
                if (state.QueueCount > 0 && CelebrationParser.IsQueueFull(state))
                    return Schedule(task, state.Ongoing!.Value, "Celebration queue is unavailable.");

                if (!await CanClick(state.Button))
                {
                    var shortage = await CelebrationParser.IsResourceShortage(state);
                    var wait = await CelebrationParser.ResourceWait(state, DateTime.Now) ?? TimeSpan.FromMinutes(5);
                    if (state.Ongoing is { } completion)
                        wait = shortage && wait < completion ? wait : completion;
                    if (settings.UseHero && shortage && await state.FillUp.CountAsync() > 0)
                    {
                        result = await useHeroResources.HandleAsync(
                            new(state.FillUp, state.Resources, () => ReadSettings(task.VillageId) == settings),
                            cancellationToken);
                        if (result.HasError<SmithyHeroResourcesUnavailable>())
                            return Schedule(task, wait, "Hero resources or storage are insufficient.");
                        if (result.HasError<Skip>())
                            return Schedule(task, TimeSpan.FromMinutes(5), "Celebration settings changed.");
                        if (result.IsFailed) return result;
                        snapshot = await CelebrationParser.Read(browser.CurrentPage, settings.Great);
                        if (snapshot.IsFailed) return Stop.Error.WithError(string.Join("; ", snapshot.Errors.Select(x => x.Message)));
                        state = snapshot.Value;
                        if (settings.Great && state.Level < 10) return Skip.Error.WithError("Great celebration requires Town Hall level 10.");
                        if (state.QueueCount >= maximum || state.QueueCount > 0 && CelebrationParser.IsQueueFull(state))
                            return Schedule(task, state.Ongoing!.Value, "Celebration queue is in progress.");
                        if (!await CanClick(state.Button))
                            return Schedule(task, wait, state.BlockedReason ?? "Celebration is unavailable after Hero transfer.");
                    }
                    else return Schedule(task, wait, state.BlockedReason ?? "Celebration is unavailable.");
                }

                var action = await state.Button.GetAttributeAsync("onclick") ?? "";
                var type = settings.Great ? 2 : 1;
                if (!Regex.IsMatch(action, @"[?&]action=celebration(?:&|['""])") ||
                    !Regex.IsMatch(action, $@"[?&]do={type}(?:&|['""])") ||
                    !Regex.IsMatch(action, @"[?&]t=1(?:&|['""])"))
                    return Stop.Error.WithError("Celebration action is missing or does not match the selected type.");
                cancellationToken.ThrowIfCancellationRequested();
                if (ReadSettings(task.VillageId) != settings)
                    return Schedule(task, TimeSpan.FromMinutes(5), "Celebration settings changed.");

                try
                {
                    result = await browser.Click(state.Button);
                    if (result.IsSuccess)
                        result = await browser.Wait(browser.CurrentPage.Locator("#build.gid24 table.under_progress tbody tr")
                            .Nth(state.QueueCount).Locator("td.dur .timer"));
                    if (result.IsFailed)
                        return Stop.Error.WithError("Celebration outcome is uncertain; check the game: " +
                            string.Join("; ", result.Errors.Select(x => x.Message)));
                    snapshot = await CelebrationParser.Read(browser.CurrentPage, settings.Great);
                    if (snapshot.IsFailed || snapshot.Value.QueueCount != state.QueueCount + 1)
                        return Stop.Error.WithError("Celebration started but its queue position could not be confirmed; check the game.");
                    state = snapshot.Value;
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    return Stop.Error.WithError($"Celebration outcome is uncertain; check the game: {exception.Message}");
                }
            }
        }

        private static async Task<bool> CanClick(ILocator button) =>
            await button.CountAsync() == 1 && await button.IsEnabledAsync() &&
            !await button.EvaluateAsync<bool>("el => el.classList.contains('disabled')");

        private Result Schedule(Task task, TimeSpan wait, string reason)
        {
            task.ExecuteAt = DateTime.Now.Add(wait);
            logger.Information("{Reason} Next celebration check at {Time}.", reason, task.ExecuteAt);
            return Result.Ok();
        }
    }
}
