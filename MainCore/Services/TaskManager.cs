using System.Collections.Concurrent;

using MainCore.Infrasturecture.Extensions;
using MainCore.Services.Scheduling;
using MainCore.Tasks.Base;

namespace MainCore.Services
{
    [RegisterSingleton<TaskManager>]
    public sealed class TaskManager(
        RxQueue rxQueue,
        IDbContextFactory<AppDbContext> contextFactory,
        ILogger logger,
        ReportMonitor reportMonitor,
        IncomingTroopsMonitor incomingTroopsMonitor)
    {
        private readonly ConcurrentDictionary<AccountId, AccountSchedulerActor> _actors = [];
        private readonly ConcurrentDictionary<AccountId, List<ConquestTask.Task>> _conquestHistory = [];
        private readonly object _farmOasisScheduleLock = new();
        private readonly Dictionary<AccountId, FarmOasisScheduleRun> _farmOasisSchedules = [];

        private sealed record FarmOasisScheduleItem(FarmId Id, string Name, bool Activate, bool Synchronize);

        private sealed class FarmOasisScheduleRun(Guid id, List<FarmOasisScheduleItem> farms)
        {
            public Guid Id { get; } = id;
            public List<FarmOasisScheduleItem> Farms { get; } = farms;
            public int NextFarmIndex { get; set; } = 1;
            public CheckFarmTargetOasisTask.Task? CurrentTask { get; set; }
        }

        private void SaveConquest(ConquestTask.Task task)
        {
            lock (task)
            {
                using var context = contextFactory.CreateDbContext();
                var plan = ConquestPlanPersistence.Capture(task);
                var existing = context.ConquestPlans.Find(plan.Id);
                if (existing is null) context.ConquestPlans.Add(plan);
                else context.Entry(existing).CurrentValues.SetValues(plan);
                context.SaveChanges();
            }
        }

        public void RestoreConquests()
        {
            using var context = contextFactory.CreateDbContext();
            foreach (var plan in context.ConquestPlans.AsNoTracking().ToList())
            {
                var accountId = new AccountId(plan.AccountId);
                if (!context.Accounts.Any(account => account.Id == plan.AccountId)) continue;
                var history = _conquestHistory.GetOrAdd(accountId, _ => []);
                lock (history)
                {
                    if (history.Any(task => task.PlanId == plan.Id)) continue;
                    var ownsVillage = context.Villages.Any(village =>
                        village.Id == plan.VillageId && village.AccountId == plan.AccountId);
                    var task = ConquestPlanPersistence.Restore(plan, DateTime.Now, ownsVillage);
                    task.Persist = () => SaveConquest(task);
                    task.Persist();
                    history.Add(task);
                    if (!task.IsFinished) GetActor(accountId).Add(task, first: false);
                }
                rxQueue.Enqueue(new TasksModified(accountId));
            }
        }

        public List<ConquestTask.Task> GetConquests(AccountId accountId)
        {
            var history = _conquestHistory.GetOrAdd(accountId, _ => []);
            lock (history) return history.ToList();
        }

        public bool CancelConquest(AccountId accountId, ConquestTask.Task task)
        {
            var queue = GetTaskQueue(accountId);
            lock (queue)
            {
                if (task.AccountId != accountId || !queue.Tasks.Contains(task) || !task.RequestCancel())
                    return false;
                task.Status = "Canceling";
                if (task.Stage != StageEnums.Executing)
                {
                    queue.Tasks.Remove(task);
                    task.Status = "Canceled";
                    task.IsFinished = true;
                }
                task.Persist?.Invoke();
            }
            rxQueue.Enqueue(new TasksModified(accountId));
            return true;
        }

        public (int Canceled, int Skipped) CancelAllConquests(AccountId accountId)
        {
            var queue = GetTaskQueue(accountId);
            var canceled = 0;
            var skipped = 0;
            lock (queue)
            {
                foreach (var task in queue.Tasks.OfType<ConquestTask.Task>().ToList())
                {
                    if (task.AccountId != accountId || !task.RequestCancel())
                    {
                        skipped++;
                        continue;
                    }

                    task.Status = task.Stage == StageEnums.Executing ? "Canceling" : "Canceled";
                    if (task.Stage != StageEnums.Executing)
                    {
                        queue.Tasks.Remove(task);
                        task.IsFinished = true;
                    }
                    task.Persist?.Invoke();
                    canceled++;
                }
            }
            if (canceled > 0) rxQueue.Enqueue(new TasksModified(accountId));
            return (canceled, skipped);
        }

        public bool CanEditConquestPlan(AccountId accountId, ConquestTask.Task task)
        {
            var queue = GetTaskQueue(accountId);
            lock (queue)
            {
                if (task.AccountId != accountId ||
                    task.ConfirmationAttempted ||
                    task.Stage == StageEnums.Executing)
                    return false;

                var editableStatus = task.Status is "Scheduled" or "Waiting to retry" or
                    "Paused" or "Canceled" or "Skipped" or "Expired";
                if (!editableStatus || (!queue.Tasks.Contains(task) && !task.IsFinished))
                    return false;
                var history = _conquestHistory.GetOrAdd(accountId, _ => []);
                lock (history) return history.Contains(task);
            }
        }

        public bool UpdateConquestPlan(
            AccountId accountId, ConquestTask.Task original, ConquestTask.Task replacement)
        {
            if (replacement.AccountId != accountId ||
                replacement.Waves.Count is < 1 or > ConquestWave.MaxWaves ||
                replacement.Waves.Any(wave => wave.Validate().IsFailed) ||
                replacement.SendAt <= DateTime.Now)
                return false;

            var queue = GetTaskQueue(accountId);
            lock (queue)
            {
                if (original.AccountId != accountId ||
                    original.ConfirmationAttempted ||
                    original.Stage == StageEnums.Executing ||
                    original.Status is not ("Scheduled" or "Waiting to retry" or "Paused" or
                        "Canceled" or "Skipped" or "Expired"))
                    return false;

                var history = _conquestHistory.GetOrAdd(accountId, _ => []);
                lock (history)
                {
                    var historyIndex = history.IndexOf(original);
                    if (historyIndex < 0 ||
                        (!queue.Tasks.Contains(original) && !original.IsFinished) ||
                        queue.Tasks.OfType<ConquestTask.Task>()
                            .Any(existing => !ReferenceEquals(existing, original) && existing.Key == replacement.Key))
                        return false;

                    replacement.PlanId = original.PlanId;
                    replacement.Attempts = 0;
                    replacement.ConfirmationAttempted = false;
                    replacement.IsFinished = false;
                    replacement.Status = "Scheduled";
                    replacement.LastError = "";
                    replacement.Persist = () => SaveConquest(replacement);
                    replacement.Persist();

                    if (queue.Tasks.Remove(original))
                        GetActor(accountId).Add(replacement, first: false);
                    history[historyIndex] = replacement;
                }
            }
            rxQueue.Enqueue(new TasksModified(accountId));
            return true;
        }

        public bool HasScheduledConquests(AccountId accountId)
        {
            var queue = GetTaskQueue(accountId);
            lock (queue) return queue.Tasks.OfType<ConquestTask.Task>().Any();
        }

        public bool DeleteConquest(AccountId accountId, ConquestTask.Task task)
        {
            var queue = GetTaskQueue(accountId);
            lock (queue)
            {
                if (task.AccountId != accountId || task.Stage == StageEnums.Executing)
                    return false;

                var history = _conquestHistory.GetOrAdd(accountId, _ => []);
                lock (history)
                {
                    if (!history.Contains(task)) return false;
                    if (queue.Tasks.Contains(task) && !task.RequestCancel())
                        return false;

                    using var context = contextFactory.CreateDbContext();
                    context.ConquestPlans.Where(plan => plan.Id == task.PlanId).ExecuteDelete();
                    queue.Tasks.Remove(task);
                    history.Remove(task);
                }
            }
            rxQueue.Enqueue(new TasksModified(accountId));
            return true;
        }

        public bool DeleteAllConquests(AccountId accountId)
        {
            var queue = GetTaskQueue(accountId);
            lock (queue)
            {
                var scheduled = queue.Tasks.OfType<ConquestTask.Task>().ToList();
                if (scheduled.Any(task =>
                    task.Stage == StageEnums.Executing || task.ConfirmationAttempted))
                    return false;

                foreach (var task in scheduled) task.RequestCancel();

                using var context = contextFactory.CreateDbContext();
                context.ConquestPlans.Where(plan => plan.AccountId == accountId.Value).ExecuteDelete();
                foreach (var task in scheduled) queue.Tasks.Remove(task);
                var history = _conquestHistory.GetOrAdd(accountId, _ => []);
                lock (history) history.Clear();
            }
            rxQueue.Enqueue(new TasksModified(accountId));
            return true;
        }

        public bool CanEditConquestWaves(AccountId accountId, ConquestTask.Task task)
        {
            var queue = GetTaskQueue(accountId);
            lock (queue)
                return task.AccountId == accountId &&
                    queue.Tasks.Contains(task) &&
                    task.Stage == StageEnums.Waiting &&
                    task.Attempts == 0 &&
                    !task.ConfirmationAttempted &&
                    !task.CancelRequested &&
                    !task.IsFinished &&
                    task.SendAt > DateTime.Now;
        }

        public bool UpdateConquestWaves(
            AccountId accountId, ConquestTask.Task task, IReadOnlyList<ConquestWave> waves)
        {
            if (waves.Count is < 1 or > ConquestWave.MaxWaves ||
                waves.Any(wave => wave.Validate().IsFailed))
                return false;

            var queue = GetTaskQueue(accountId);
            lock (queue)
            {
                if (task.AccountId != accountId ||
                    !queue.Tasks.Contains(task) ||
                    task.Stage != StageEnums.Waiting ||
                    task.Attempts != 0 ||
                    task.ConfirmationAttempted ||
                    task.CancelRequested ||
                    task.IsFinished ||
                    task.SendAt <= DateTime.Now)
                    return false;

                lock (task)
                {
                    var originalWaves = task.Waves;
                    task.ReplaceWaves(waves);
                    try
                    {
                        task.Persist?.Invoke();
                    }
                    catch
                    {
                        task.ReplaceWaves(originalWaves);
                        throw;
                    }
                }
            }
            rxQueue.Enqueue(new TasksModified(accountId));
            return true;
        }

        public BaseTask? GetCurrentTask(AccountId accountId)
        {
            var tasks = GetTaskList(accountId);
            return tasks.Find(x => x.Stage == StageEnums.Executing);
        }

        public async Task StopCurrentTask(AccountId accountId)
        {
            var queue = GetTaskQueue(accountId);
            Task cancellation;
            lock (queue)
            {
                cancellation = queue.CancellationTokenSource?.CancelAsync() ?? Task.CompletedTask;
            }
            await cancellation;

            BaseTask? currentTask;
            do
            {
                currentTask = GetCurrentTask(accountId);
                if (currentTask is null) break;
                await Task.Delay(500);
            }
            while (currentTask.Stage != StageEnums.Waiting);
            SetStatus(accountId, StatusEnums.Paused);
        }

        public void AddOrUpdate<T>(T task, bool first = false) where T : AccountTask
        {
            if (!ValidateTaskOwnership(task))
            {
                return;
            }

            var actor = GetActor(task.AccountId);
            actor.AddOrUpdate(task, first);
        }

        public void Add<T>(T task, bool first = false) where T : AccountTask
        {
            if (!ValidateTaskOwnership(task))
            {
                return;
            }

            var actor = GetActor(task.AccountId);
            actor.Add(task, first);
            rxQueue.Enqueue(new TasksModified(task.AccountId));
        }

        public string? ScheduleFarmOasis(AccountId accountId, bool activate, bool synchronize)
        {
            if (accountId == AccountId.Empty) return "No account selected.";
            if (synchronize) activate = false;
            List<FarmOasisScheduleItem> farms;
            using (var context = contextFactory.CreateDbContext())
            {
                var farmLists = context.FarmLists
                    .Where(x => x.AccountId == accountId.Value)
                    .OrderBy(x => x.Id)
                    .Select(x => new
                    {
                        x.Id,
                        x.Name,
                        HasSettings = context.FarmOasisSettings.Any(setting => setting.FarmId == x.Id),
                    })
                    .ToList();
                if (farmLists.Count == 0)
                    return "No farm lists found for this account.";
                var missingSettings = farmLists.Where(x => !x.HasSettings).Select(x => x.Name).ToList();
                if (missingSettings.Count > 0)
                    return $"Oasis settings are missing for: {string.Join(", ", missingSettings)}.";
                farms = farmLists.Select(x =>
                    new FarmOasisScheduleItem(new FarmId(x.Id), x.Name, activate, synchronize)).ToList();
            }

            lock (_farmOasisScheduleLock)
            {
                if (_farmOasisSchedules.ContainsKey(accountId))
                    return "An oasis schedule is already running for this account.";

                if (GetTaskList(accountId).OfType<CheckFarmTargetOasisTask.Task>().Any())
                    return "An oasis task is already queued for this account.";

                var scheduleId = Guid.NewGuid();
                var run = new FarmOasisScheduleRun(scheduleId, farms);
                _farmOasisSchedules.Add(accountId, run);
                run.CurrentTask = CreateScheduledFarmOasisTask(accountId, run, 0);
                Add(run.CurrentTask);
            }

            return null;
        }

        public string? ScheduleFarmOasis(AccountId accountId, FarmId farmId, bool activate, bool synchronize)
        {
            if (accountId == AccountId.Empty) return "No account selected.";
            if (synchronize) activate = false;
            FarmOasisScheduleItem farm;
            using (var context = contextFactory.CreateDbContext())
            {
                var selected = context.FarmLists
                    .Where(x => x.Id == farmId.Value && x.AccountId == accountId.Value)
                    .Select(x => new
                    {
                        x.Name,
                        HasSettings = context.FarmOasisSettings.Any(setting => setting.FarmId == x.Id),
                    }).SingleOrDefault();
                if (selected is null)
                    return "Selected farm list no longer belongs to this account.";
                if (!selected.HasSettings)
                    return "Oasis settings are missing for the selected farm list.";
                farm = new(farmId, selected.Name, activate, synchronize);
            }

            lock (_farmOasisScheduleLock)
            {
                if (_farmOasisSchedules.TryGetValue(accountId, out var run))
                {
                    if (run.Farms.Skip(run.NextFarmIndex - 1).Any(item =>
                        item.Id == farm.Id && item.Activate == farm.Activate &&
                        item.Synchronize == farm.Synchronize))
                        return "This farm list and oasis action are already in the schedule.";
                    run.Farms.Add(farm);
                    return null;
                }

                if (GetTaskList(accountId).OfType<CheckFarmTargetOasisTask.Task>().Any())
                    return "An oasis task is already queued for this account.";

                run = new FarmOasisScheduleRun(Guid.NewGuid(), [farm]);
                _farmOasisSchedules.Add(accountId, run);
                run.CurrentTask = CreateScheduledFarmOasisTask(accountId, run, 0);
                Add(run.CurrentTask);
            }
            return null;
        }

        public void CompleteFarmOasisSchedule(
            CheckFarmTargetOasisTask.Task task, bool succeeded, string? error = null)
        {
            if (task.ScheduleId is not { } scheduleId) return;

            FarmOasisScheduleCompleted? notification = null;
            lock (_farmOasisScheduleLock)
            {
                if (!_farmOasisSchedules.TryGetValue(task.AccountId, out var run) ||
                    run.Id != scheduleId || !ReferenceEquals(run.CurrentTask, task))
                    return;

                if (!succeeded)
                {
                    _farmOasisSchedules.Remove(task.AccountId);
                    notification = new(task.AccountId, false,
                        $"Oasis schedule stopped at {task.Description}: {error ?? "task failed"}");
                }
                else if (run.NextFarmIndex < run.Farms.Count)
                {
                    run.CurrentTask = CreateScheduledFarmOasisTask(task.AccountId, run, run.NextFarmIndex);
                    run.NextFarmIndex++;
                    Add(run.CurrentTask);
                }
                else
                {
                    _farmOasisSchedules.Remove(task.AccountId);
                    SaveUseStartAllButton(task.AccountId);
                    notification = new(task.AccountId, true,
                        "Oasis schedule completed. Use Start all button is now enabled.");
                }
            }

            if (notification is not null)
            {
                rxQueue.Enqueue(notification);
            }
        }

        private static CheckFarmTargetOasisTask.Task CreateScheduledFarmOasisTask(
            AccountId accountId, FarmOasisScheduleRun run, int index)
        {
            var farm = run.Farms[index];
            return new CheckFarmTargetOasisTask.Task(
                accountId, farm.Id, farm.Activate, farm.Synchronize, farm.Name, run.Id);
        }

        private void SaveUseStartAllButton(AccountId accountId)
        {
            using var context = contextFactory.CreateDbContext();
            var setting = context.AccountsSetting.SingleOrDefault(x =>
                x.AccountId == accountId.Value &&
                x.Setting == AccountSettingEnums.UseStartAllButton);
            if (setting is null)
            {
                context.AccountsSetting.Add(new AccountSetting
                {
                    AccountId = accountId.Value,
                    Setting = AccountSettingEnums.UseStartAllButton,
                    Value = 1,
                });
            }
            else
            {
                setting.Value = 1;
            }
            context.SaveChanges();
        }

        public bool TryAdd<T>(T task) where T : AccountTask
        {
            if (!ValidateTaskOwnership(task))
            {
                return false;
            }

            var actor = GetActor(task.AccountId);
            var queue = actor.GetQueue();
            lock (queue)
            {
                if (queue.Tasks.OfType<T>().Any(existing => existing.Key == task.Key))
                    return false;
                if (task is ConquestTask.Task conquest)
                {
                    conquest.Persist = () => SaveConquest(conquest);
                    conquest.Persist();
                    var history = _conquestHistory.GetOrAdd(task.AccountId, _ => []);
                    lock (history) history.Add(conquest);
                }
                actor.Add(task, first: false);
            }
            rxQueue.Enqueue(new TasksModified(task.AccountId));
            return true;
        }

        public bool IsExist<T>(AccountId accountId) where T : BaseTask
        {
            var tasks = GetTaskList(accountId)
                .OfType<T>();
            return tasks.Any(x => x.Key == $"{accountId}");
        }

        public bool IsExist<T>(AccountId accountId, VillageId villageId) where T : BaseTask
        {
            var tasks = GetTaskList(accountId)
                .OfType<T>();
            return tasks.Any(x => x.Key == $"{accountId}-{villageId}");
        }

        public void Remove(AccountId accountId, BaseTask task)
        {
            if (task is ConquestTask.Task conquest)
            {
                if (!conquest.IsFinished)
                {
                    if (conquest.ConfirmationAttempted) conquest.Status = "Check in game";
                    else
                    {
                        conquest.RequestCancel();
                        conquest.Status = "Canceled";
                    }
                    conquest.IsFinished = true;
                }
                conquest.Persist?.Invoke();
            }
            var actor = GetActor(accountId);
            actor.Remove(task);
        }

        public ClearOasisRemovalResult RemoveClearOasis(AccountId accountId, FarmId farmId)
        {
            var queue = GetTaskQueue(accountId);
            lock (queue)
            {
                var task = queue.Tasks.OfType<ClearFarmOasisTask.Task>()
                    .FirstOrDefault(x => x.FarmId == farmId);
                if (task is null) return ClearOasisRemovalResult.NotFound;
                if (task.Stage == StageEnums.Executing) return ClearOasisRemovalResult.Executing;
                queue.Tasks.Remove(task);
            }
            rxQueue.Enqueue(new TasksModified(accountId));
            return ClearOasisRemovalResult.Removed;
        }

        public bool TryAddHeroClearOasis(AccountId accountId, FarmId farmId)
        {
            using var context = contextFactory.CreateDbContext();
            var farm = context.FarmLists.SingleOrDefault(x => x.Id == farmId.Value && x.AccountId == accountId.Value);
            if (farm is null)
                return false;
            var queue = GetTaskQueue(accountId);
            lock (queue)
            {
                if (queue.Tasks.OfType<HeroClearFarmOasisTask.Task>().Any()) return false;
                queue.Tasks.Add(new HeroClearFarmOasisTask.Task(accountId, farmId, farm.Name));
            }
            rxQueue.Enqueue(new TasksModified(accountId));
            return true;
        }

        public ClearOasisRemovalResult RemoveHeroClearOasis(AccountId accountId, FarmId farmId)
        {
            var queue = GetTaskQueue(accountId);
            lock (queue)
            {
                var task = queue.Tasks.OfType<HeroClearFarmOasisTask.Task>().SingleOrDefault(x => x.FarmId == farmId);
                if (task is null) return ClearOasisRemovalResult.NotFound;
                if (task.Stage == StageEnums.Executing) return ClearOasisRemovalResult.Executing;
                queue.Tasks.Remove(task);
            }
            rxQueue.Enqueue(new TasksModified(accountId));
            return ClearOasisRemovalResult.Removed;
        }

        public void Remove<T>(AccountId accountId) where T : AccountTask
        {
            var actor = GetActor(accountId);
            actor.Remove<T>();
        }

        public void Remove<T>(AccountId accountId, VillageId villageId) where T : VillageTask
        {
            var actor = GetActor(accountId);
            actor.Remove<T>(villageId);
        }

        public void Clear(AccountId accountId)
        {
            lock (_farmOasisScheduleLock)
            {
                _farmOasisSchedules.Remove(accountId);
                var queue = GetTaskQueue(accountId);
                lock (queue)
                {
                    queue.EvasionPlannedMovements.Clear();
                    queue.EvasionCompletedArrivals.Clear();
                    foreach (var task in queue.Tasks.OfType<ConquestTask.Task>())
                    {
                        if (task.RequestCancel())
                        {
                            task.Status = task.Stage == StageEnums.Executing ? "Canceling" : "Canceled";
                            task.IsFinished = task.Stage != StageEnums.Executing;
                        }
                        else if (task.ConfirmationAttempted && !task.IsFinished)
                        {
                            task.Status = "Check in game";
                        }
                        task.Persist?.Invoke();
                    }
                }
                GetActor(accountId).Clear();
            }
            reportMonitor.Reset(accountId);
            incomingTroopsMonitor.Reset(accountId);
        }

        public void ScheduleIncomingScan(AccountId accountId, DateTime executeAt)
        {
            AddOrUpdate(new CheckIncomingTroopsTask.Task(accountId) { ExecuteAt = executeAt });
        }

        public void EnsureIncomingScan(AccountId accountId)
        {
            var queue = GetTaskQueue(accountId);
            lock (queue)
            {
                if (!queue.Tasks.OfType<CheckIncomingTroopsTask.Task>().Any())
                    ScheduleIncomingScan(accountId, incomingTroopsMonitor.GetFallbackExecuteAt(accountId));
            }
        }

        public void ScheduleEvasionInspection(AccountId accountId, VillageId villageId)
        {
            AddOrUpdate(new InspectEvasionTask.Task(accountId, villageId) { ExpectIncoming = true });
        }

        public void RemoveEvasion(AccountId accountId, VillageId villageId, bool includeManualTests = true)
        {
            var queue = GetTaskQueue(accountId);
            lock (queue)
            {
                queue.Tasks.RemoveAll(task =>
                    task is InspectEvasionTask.Task inspection && inspection.VillageId == villageId ||
                    task is EvasionReadinessTask.Task readiness && readiness.VillageId == villageId &&
                        (includeManualTests || !readiness.ManualTest));
                queue.EvasionPlannedMovements.Remove(villageId);
                queue.EvasionCompletedArrivals.Remove(villageId);
            }
            incomingTroopsMonitor.ResetEvasion(accountId, villageId);
            rxQueue.Enqueue(new TasksModified(accountId));
        }

        public void UpdateScheduledMonitoring(AccountId accountId, AppDbContext context, bool reschedule = false)
        {
            var enabled = new ScheduledMonitoringTask.Task(accountId).CanStart(context);
            var executeAt = enabled ? ScheduledMonitoringTask.NextRun(context, accountId) : default;
            var queue = GetTaskQueue(accountId);
            lock (queue)
            {
                var existing = queue.Tasks.OfType<ScheduledMonitoringTask.Task>().FirstOrDefault();
                if (!enabled)
                {
                    if (existing is not null) queue.Tasks.Remove(existing);
                }
                else if (existing is null)
                {
                    queue.Tasks.Add(new ScheduledMonitoringTask.Task(accountId) { ExecuteAt = executeAt });
                }
                else if (reschedule && existing.Stage != StageEnums.Executing)
                {
                    existing.ExecuteAt = executeAt;
                }
            }
            rxQueue.Enqueue(new TasksModified(accountId));
        }

        public List<BaseTask> GetTaskList(AccountId accountId)
        {
            var actor = GetActor(accountId);
            return actor.GetTaskList();
        }

        public StatusEnums GetStatus(AccountId accountId)
        {
            var actor = GetActor(accountId);
            return actor.GetStatus();
        }

        public void SetStatus(AccountId accountId, StatusEnums status)
        {
            var actor = GetActor(accountId);
            if (actor.GetStatus() != status)
            {
                reportMonitor.Reset(accountId);
                incomingTroopsMonitor.Reset(accountId);
            }
            actor.SetStatus(status);
        }

        public bool IsExecuting(AccountId accountId)
        {
            var actor = GetActor(accountId);
            return actor.IsExecuting();
        }

        public TaskQueue GetTaskQueue(AccountId accountId)
        {
            var actor = GetActor(accountId);
            return actor.GetQueue();
        }

        private AccountSchedulerActor GetActor(AccountId accountId)
        {
            return _actors.GetOrAdd(accountId, static (id, state) => new AccountSchedulerActor(id, state), rxQueue);
        }

        private bool ValidateTaskOwnership(AccountTask task)
        {
            if (task.AccountId == AccountId.Empty)
            {
                var reason = $"Rejected {task.GetType().Name}: AccountId is empty";
                logger.Warning("{Reason}", reason);
                return false;
            }

            if (task is VillageTask villageTask)
            {
                using var context = contextFactory.CreateDbContext();
                var villageBelongToAccount = context.Villages
                    .Any(x => x.Id == villageTask.VillageId.Value && x.AccountId == task.AccountId.Value);

                if (!villageBelongToAccount)
                {
                    var reason = $"Rejected {task.GetType().Name}: village {villageTask.VillageId.Value} does not belong to account {task.AccountId.Value}";
                    logger.Warning("{Reason}", reason);
                    return false;
                }
            }
            return true;
        }
    }

    public enum ClearOasisRemovalResult
    {
        Removed,
        NotFound,
        Executing,
    }

    public class TaskQueue
    {
        public bool IsExecuting { get; set; } = false;
        public StatusEnums Status { get; set; } = StatusEnums.Offline;
        public CancellationTokenSource? CancellationTokenSource { get; set; }
        public List<BaseTask> Tasks { get; } = [];
        internal Dictionary<VillageId, HashSet<long>> EvasionPlannedMovements { get; } = [];
        internal Dictionary<VillageId, Dictionary<long, DateTime>> EvasionCompletedArrivals { get; } = [];
    }
}