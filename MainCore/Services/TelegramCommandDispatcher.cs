using System.Globalization;

using MainCore.Infrasturecture.Extensions;

namespace MainCore.Services
{
    [RegisterSingleton<TelegramCommandDispatcher>]
    public sealed class TelegramCommandDispatcher(
        IDbContextFactory<AppDbContext> contextFactory, TaskManager taskManager, RxQueue rxQueue)
    {
        private sealed record Command(string Name, int Arguments, string Usage, string Description, bool OptionalTime = false);

        private static readonly Command[] Commands =
        [
            new("tbs_command", 0, "/tbs_command", "Show available commands."),
            new("accounts", 0, "/accounts", "List account IDs and status."),
            new("status", 1, "/status <account-id>", "Show status and queued tasks."),
            new("farm_lists", 1, "/farm_lists <account-id>", "List saved farm list IDs and Active settings."),
            new("active", 2, "/active <account-id> <farm-list-id>", "Set the saved farm list Active (does not start farming)."),
            new("deactive", 2, "/deactive <account-id> <farm-list-id>", "Set the saved farm list Inactive."),
            new("active_oasis", 2, "/active_oasis <account-id> <farm-list-id>", "Queue activation of safe disabled oasis targets using saved Check oasis settings."),
            new("deactive_oasis", 2, "/deactive_oasis <account-id> <farm-list-id>", "Queue deactivation of unsafe active oasis targets using saved Check oasis settings."),
            new("check_oasis", 2, "/check_oasis <account-id> <farm-list-id>", "Check all oasis targets: activate safe or empty targets and deactivate unsafe targets."),
            new("hero_farm", 2, "/hero_farm <account-id> <farm-list-id>", "Queue Hero clear oasis using saved settings."),
            new("pause", 1, "/pause <account-id>", "Pause an online account."),
            new("resume", 1, "/resume <account-id>", "Resume a paused account; does not log in an offline account."),
            new("sleep", 1, "/sleep <account-id> [time(minutes)]", "Sleep now, optionally waking after the given minutes.", true),
            new("wakeup", 1, "/wakeup <account-id> [time(minutes)]", "Wake now, optionally sleeping again after the given minutes.", true),
            new("onsleep", 2, "/onsleep <account-id> <time(minutes)>", "Schedule sleep after the given minutes if the account is active."),
            new("onwakeup", 2, "/onwakeup <account-id> <time(minutes)>", "Schedule wakeup after the given minutes if the account is sleeping."),
            new("start_farm", 1, "/start_farm <account-id>", "Queue Start farm list using saved settings."),
            new("stop_farm", 1, "/stop_farm <account-id>", "Remove Start farm list; an in-progress send may finish."),
        ];

        public async Task<string> Execute(string text, CancellationToken cancellationToken)
        {
            var parts = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) return "Send /tbs_command for available commands.";
            var name = parts[0].TrimStart('/').Replace('-', '_').ToLowerInvariant();
            var command = Commands.SingleOrDefault(x => x.Name == name);
            if (!parts[0].StartsWith('/') || command is null)
                return "Unknown command. Send /tbs_command for available commands.";
            if (parts.Length < command.Arguments + 1 ||
                parts.Length > command.Arguments + 1 + (command.OptionalTime ? 1 : 0))
                return $"Usage: {command.Usage}";
            if (command.Arguments == 0 && name == "tbs_command")
                return "[TBS] Commands\n" + string.Join("\n", Commands.Select(x => $"{x.Usage} - {x.Description}")) +
                    "\nSend commands as plain text." +
                    "\nUse /accounts, then /farm_lists <account-id> to find IDs. Queued tasks wait while paused/offline.";

            using var context = contextFactory.CreateDbContext();
            if (name is "active" or "deactive" or "active_oasis" or "deactive_oasis" or "check_oasis")
            {
                if (!TryId(parts[1], out var ownerValue) || !TryId(parts[2], out var farmValue))
                    return $"Usage: {command.Usage}. IDs must be positive integers.";
                if (!context.Accounts.Any(x => x.Id == ownerValue))
                    return "Account not found. Send /accounts.";
                var farm = context.FarmLists.AsNoTracking().SingleOrDefault(x => x.Id == farmValue && x.AccountId == ownerValue);
                if (farm is null) return "Farm list not found for this account. Send /farm_lists <account-id>.";
                cancellationToken.ThrowIfCancellationRequested();
                var ownerId = new AccountId(farm.AccountId);
                if (name is "active" or "deactive")
                {
                    var active = name == "active";
                    var updated = context.FarmLists.Where(x => x.Id == farmValue && x.AccountId == farm.AccountId)
                        .ExecuteUpdate(x => x.SetProperty(f => f.IsActive, active));
                    if (updated == 0) return "Farm list no longer exists.";
                    rxQueue.Enqueue(new FarmsModified(ownerId));
                    return $"Farm list {farmValue}: {Label(farm.Name)} - {(active ? "Active" : "Inactive")} (account {farm.AccountId}).";
                }

                var ownerQueue = taskManager.GetTaskQueue(ownerId);
                lock (ownerQueue)
                {
                    if (ownerQueue.Status is StatusEnums.Starting or StatusEnums.Pausing or StatusEnums.Stopping)
                        return $"Account is {ownerQueue.Status}. Wait and try again.";
                    if (!context.FarmOasisSettings.Any(x => x.FarmId == farmValue))
                        return "Save Check oasis settings for this farm list in TBS first.";
                    var activate = name == "active_oasis";
                    var synchronize = name == "check_oasis";
                    var action = synchronize ? "synchronize all" : activate ? "activate safe disabled" : "deactivate unsafe active";
                    if (!taskManager.TryAdd(new CheckFarmTargetOasisTask.Task(ownerId, new FarmId(farmValue), activate, synchronize, farm.Name)))
                        return $"The {action} oasis check is already queued for farm list {farmValue}. Its schedule was not changed.";
                    return $"Queued {action} oasis check for farm list {farmValue}, account {farm.AccountId}, using saved Check oasis settings. Current status: {ownerQueue.Status}.";
                }
            }
            if (name == "accounts")
            {
                var accounts = context.Accounts.AsNoTracking().OrderBy(x => x.Id).ToList();
                return accounts.Count == 0 ? "No accounts saved in TBS." :
                    "[TBS] Accounts\n" + string.Join("\n", accounts.Select(x =>
                        $"{x.Id}: {Label(x.Username)} - {taskManager.GetStatus(new AccountId(x.Id))}"));
            }

            if (!TryId(parts[1], out var accountValue)) return $"Usage: {command.Usage}. IDs must be positive integers.";
            var accountId = new AccountId(accountValue);
            if (!context.Accounts.Any(x => x.Id == accountValue)) return "Account not found. Send /accounts.";
            cancellationToken.ThrowIfCancellationRequested();
            var queue = taskManager.GetTaskQueue(accountId);
            if (name == "farm_lists")
            {
                var farms = context.FarmLists.AsNoTracking().Where(x => x.AccountId == accountValue).OrderBy(x => x.Id).ToList();
                return farms.Count == 0 ? "No saved farm lists. Load farm lists in TBS first." :
                    $"[TBS] Farm lists for account {accountValue}\n" +
                    string.Join("\n", farms.Select(x => $"{x.Id}: {Label(x.Name)} - {(x.IsActive ? "Active" : "Inactive")}"));
            }
            if (name == "pause")
            {
                lock (queue)
                {
                    if (queue.Status != StatusEnums.Online) return $"Cannot pause: account is {queue.Status}.";
                    taskManager.SetStatus(accountId, StatusEnums.Pausing);
                }
                await taskManager.StopCurrentTask(accountId);
                return $"Account {accountValue} paused.";
            }
            lock (queue)
            {
                if (name == "status")
                    return $"[TBS] Account {accountValue}: {queue.Status}\nTasks: {queue.Tasks.Count}\n" +
                        string.Join("\n", queue.Tasks.OrderBy(x => x.ExecuteAt).Take(20)
                            .Select(x => $"{Label(x.Description)} - {x.Stage}"));
                if (queue.Status is StatusEnums.Starting or StatusEnums.Pausing or StatusEnums.Stopping)
                    return $"Account is {queue.Status}. Wait and try again.";
                switch (name)
                {
                    case "resume":
                        if (queue.Status != StatusEnums.Paused) return $"Cannot resume: account is {queue.Status}. Log in using TBS if offline.";
                        taskManager.SetStatus(accountId, StatusEnums.Online);
                        return $"Account {accountValue} resumed.";
                    case "sleep":
                    case "wakeup":
                    case "onsleep":
                    case "onwakeup":
                        if (queue.Status != StatusEnums.Online)
                            return $"Cannot {name}: account is {queue.Status}.";
                        TimeSpan? minutes = null;
                        if (parts.Length > 2)
                        {
                            if (!TryMinutes(parts[2], out var parsedMinutes))
                                return $"Usage: {command.Usage}. Time must be a positive number of minutes.";
                            minutes = parsedMinutes;
                        }

                        var sleepTask = queue.Tasks.OfType<SleepTask.Task>().FirstOrDefault();
                        if (sleepTask is null) return "No sleep task is queued for this account.";
                        if (name is "sleep" or "onsleep")
                        {
                            if (sleepTask.Stage == StageEnums.Executing)
                                return "Account is already sleeping.";
                            if (name == "onsleep")
                            {
                                sleepTask.ExecuteAt = DateTime.Now.Add(minutes!.Value);
                                rxQueue.Enqueue(new TasksModified(accountId));
                                return $"Account {accountValue} will sleep in {(int)minutes.Value.TotalMinutes} minutes.";
                            }
                            sleepTask.SetNextSleepDuration(minutes);
                            sleepTask.ExecuteAt = DateTime.Now;
                            rxQueue.Enqueue(new TasksModified(accountId));
                            return minutes is null
                                ? $"Account {accountValue} will sleep now using its saved sleep duration."
                                : $"Account {accountValue} will sleep now and wake in {(int)minutes.Value.TotalMinutes} minutes.";
                        }

                        if (sleepTask.Stage != StageEnums.Executing)
                            return "Account is not sleeping.";
                        var wakeUpAt = DateTimeOffset.Now.Add(name == "wakeup"
                            ? TimeSpan.Zero
                            : minutes!.Value);
                        sleepTask.RequestWakeUp(
                            wakeUpAt, name == "wakeup" ? minutes : null, resetNextWorkDuration: name == "wakeup");
                        return name == "wakeup"
                            ? minutes is null
                                ? $"Account {accountValue} will wake up now."
                                : $"Account {accountValue} will wake up now and sleep again in {(int)minutes.Value.TotalMinutes} minutes."
                            : $"Account {accountValue} will wake up in {(int)minutes!.Value.TotalMinutes} minutes.";
                    case "start_farm":
                        if (!context.BooleanByName(accountId, AccountSettingEnums.UseStartAllButton) &&
                            !context.FarmLists.Any(x => x.AccountId == accountValue && x.IsActive))
                            return "No active farm lists and Start all is disabled. Save farming settings in TBS first.";
                        if (!taskManager.TryAdd(new StartFarmListTask.Task(accountId)))
                            return "Start farm list is already queued. Its schedule was not changed.";
                        return $"Queued Start farm list for account {accountValue}. Current status: {queue.Status}.";
                    case "stop_farm":
                        var removed = queue.Tasks.RemoveAll(x => x is StartFarmListTask.Task);
                        rxQueue.Enqueue(new TasksModified(accountId));
                        return removed == 0 ? "No Start farm list task queued." :
                            "Removed Start farm list. A send already in progress may finish; raids already sent are not canceled.";
                    case "hero_farm":
                        if (!TryId(parts[2], out var farmValue)) return $"Usage: {command.Usage}. IDs must be positive integers.";
                        if (!context.FarmLists.Any(x => x.Id == farmValue && x.AccountId == accountValue))
                            return "Farm list does not belong to this account. Send /farm_lists <account-id>.";
                        var settings = context.HeroOasisSettings.AsNoTracking().SingleOrDefault(x => x.FarmId == farmValue);
                        if (settings is null) return "Save Hero clear oasis settings for this farm list in TBS first.";
                        var validation = HeroOasisSettings.Validate(settings);
                        if (validation.IsFailed)
                            return "Invalid saved hero settings: " + string.Join("; ", validation.Errors.Select(x => x.Message));
                        if (settings.UseTroop)
                        {
                            var troopSettings = OasisRaidSettings.Read(context, accountId, new FarmId(farmValue));
                            if (troopSettings.IsFailed)
                                return "Invalid saved Clear oasis settings: " + string.Join("; ", troopSettings.Errors.Select(x => x.Message));
                        }
                        return taskManager.TryAddHeroClearOasis(accountId, new FarmId(farmValue))
                            ? $"Queued Hero clear oasis for account {accountValue}, farm list {farmValue}. Current status: {queue.Status}."
                            : "A Hero clear oasis task already exists for this account, or the farm list no longer exists.";
                    default:
                        return "Unknown command. Send /tbs_command.";
                }
            }
        }

        private static bool TryId(string value, out int id) =>
            int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out id) && id > 0;

        private static bool TryMinutes(string value, out TimeSpan duration)
        {
            duration = default;
            if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var minutes) || minutes <= 0)
                return false;
            if (minutes > (DateTime.MaxValue - DateTime.Now).TotalMinutes) return false;
            duration = TimeSpan.FromMinutes(minutes);
            return true;
        }

        private static string Label(string value) =>
            new string(value.Replace('\n', ' ').Replace('\r', ' ').Take(200).ToArray());
    }
}
