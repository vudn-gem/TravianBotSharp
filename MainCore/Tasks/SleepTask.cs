using MainCore.Commands.Misc;
using MainCore.Infrasturecture.Extensions;
using MainCore.Services;
using MainCore.Tasks.Base;
using MainCore.UI.ViewModels.UserControls;

namespace MainCore.Tasks
{
    [Handler]
    public sealed partial class SleepTask(
        IDbContextFactory<AppDbContext> contextFactory,
        IChromeBrowser browser,
        ILogger logger,
        OpenBrowserCommand.Handler openBrowserCommand,
        TaskManager taskManager,
        SleepNotificationService sleepNotificationService,
        TimeProvider timeProvider)
    {
        private static readonly TimeSpan ConquestWakeLead = TimeSpan.FromMinutes(30);

        public sealed class Task(AccountId accountId) : AccountTask(accountId)
        {
            private TimeSpan? _nextSleepDuration;
            private TimeSpan? _nextWorkDuration;
            private DateTimeOffset? _requestedWakeUpAt;

            protected override string TaskName => "Sleep";

            public void SetNextSleepDuration(TimeSpan? duration)
            {
                lock (this) _nextSleepDuration = duration;
            }

            public TimeSpan GetSleepDuration(TimeSpan fallback)
            {
                lock (this)
                {
                    var duration = _nextSleepDuration ?? fallback;
                    _nextSleepDuration = null;
                    return duration;
                }
            }

            public void RequestWakeUp(
                DateTimeOffset wakeUpAt, TimeSpan? nextWorkDuration, bool resetNextWorkDuration = false)
            {
                lock (this)
                {
                    _requestedWakeUpAt = wakeUpAt;
                    if (nextWorkDuration is not null || resetNextWorkDuration)
                        _nextWorkDuration = nextWorkDuration;
                }
            }

            public DateTimeOffset GetWakeUpAt(DateTimeOffset fallback)
            {
                lock (this) return _requestedWakeUpAt ?? fallback;
            }

            public bool IsWakeUpDue(DateTimeOffset defaultWakeUpAt, DateTimeOffset now)
            {
                lock (this)
                {
                    var wakeUpAt = _requestedWakeUpAt ?? defaultWakeUpAt;
                    if (wakeUpAt > now) return false;
                    _requestedWakeUpAt = null;
                    return true;
                }
            }

            public TimeSpan GetWorkDuration(TimeSpan fallback)
            {
                lock (this)
                {
                    var duration = _nextWorkDuration ?? fallback;
                    _nextWorkDuration = null;
                    return duration;
                }
            }
        }

        private async ValueTask<Result> HandleAsync(
            Task task,
            CancellationToken cancellationToken)
        {
            var conquestPreparation = taskManager.GetNextConquestPreparation(task.AccountId);
            if (conquestPreparation is { } preparation &&
                preparation <= timeProvider.GetLocalNow().LocalDateTime.Add(ConquestWakeLead))
            {
                task.ExecuteAt = preparation.AddSeconds(1);
                return Result.Ok();
            }

            using (var context = contextFactory.CreateDbContext())
            {
                if (!context.BooleanByName(task.AccountId, AccountSettingEnums.KeepFarmListDuringSleep))
                    taskManager.Remove<StartFarmListTask.Task>(task.AccountId);
            }
            await browser.Shutdown();
            if (cancellationToken.IsCancellationRequested) return Cancel.Error;
            var sleepDuration = task.GetSleepDuration(GetSleepDuration(task.AccountId));
            var expectedWakeUp = timeProvider.GetLocalNow().Add(sleepDuration);
            sleepNotificationService.NotifySleep(task.AccountId, sleepDuration, expectedWakeUp);
            var sleepResult = await Sleep(task, expectedWakeUp, cancellationToken);
            if (sleepResult.IsFailed) return sleepResult;
            cancellationToken.ThrowIfCancellationRequested();

            var (_, isFailed, access, errors) = await GetAccess(task.AccountId);
            if (isFailed) return Result.Fail(errors);
            cancellationToken.ThrowIfCancellationRequested();
            await openBrowserCommand.HandleAsync(new(task.AccountId, access), cancellationToken);

            var activityDuration = task.GetWorkDuration(GetWorkDuration(task.AccountId));
            task.ExecuteAt = timeProvider.GetLocalNow().LocalDateTime.Add(activityDuration);
            sleepNotificationService.NotifyWakeUp(task.AccountId, access.Username, activityDuration);
            return Result.Ok();
        }

        private async Task<Result<AccessDto>> GetAccess(AccountId accountId)
        {
            using var context = contextFactory.CreateDbContext();
            return await context.GetValidAccess(accountId);
        }

        private async Task<Result> Sleep(Task task, DateTimeOffset expectedWakeUp, CancellationToken cancellationToken)
        {
            int lastMinute = 0;
            var nextConquestCheck = DateTime.MinValue;
            while (true)
            {
                if (cancellationToken.IsCancellationRequested) return Cancel.Error;

                var now = timeProvider.GetLocalNow();
                var wakeUpAt = task.GetWakeUpAt(expectedWakeUp);
                if (task.IsWakeUpDue(expectedWakeUp, now))
                    return Result.Ok();
                if (now.LocalDateTime >= nextConquestCheck)
                {
                    var conquestPreparation = taskManager.GetNextConquestPreparation(task.AccountId);
                    if (conquestPreparation is { } preparation &&
                        preparation <= now.LocalDateTime.Add(ConquestWakeLead))
                        return Result.Ok();
                    nextConquestCheck = now.LocalDateTime.AddMinutes(1);
                    if (conquestPreparation is { } nextPreparation &&
                        nextPreparation - ConquestWakeLead < nextConquestCheck)
                        nextConquestCheck = nextPreparation - ConquestWakeLead;
                }
                var timeRemaining = wakeUpAt - now;
                try
                {
                    await System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
                }
                catch (TaskCanceledException)
                {
                    return Cancel.Error;
                }

                var currentMinute = (int)timeRemaining.TotalMinutes;
                if (lastMinute != currentMinute)
                {
                    logger.Information("Chrome will reopen in {CurrentMinute} mins", currentMinute);
                    lastMinute = currentMinute;
                }
            }
        }

        private TimeSpan GetSleepDuration(AccountId accountId)
        {
            using var context = contextFactory.CreateDbContext();
            var sleepSeconds = context.ByName(
                accountId,
                AccountSettingEnums.SleepTimeMin,
                AccountSettingEnums.SleepTimeMax,
                60);
            return TimeSpan.FromSeconds(sleepSeconds);
        }

        private TimeSpan GetWorkDuration(AccountId accountId)
        {
            using var context = contextFactory.CreateDbContext();
            var workSeconds = context.ByName(
                accountId,
                AccountSettingEnums.WorkTimeMin,
                AccountSettingEnums.WorkTimeMax,
                60);
            return TimeSpan.FromSeconds(workSeconds);
        }
    }
}