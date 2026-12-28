using System.Collections.ObjectModel;
using System.Globalization;

using MainCore.Infrasturecture.Extensions;
using MainCore.UI.Models.Output;
using MainCore.UI.ViewModels.Abstract;
using MainCore.UI.ViewModels.UserControls;

namespace MainCore.UI.ViewModels.Tabs
{
    using Result = FluentResults.Result;

    using ReactiveUI.Primitives;
    using ReactiveUI.Primitives.Concurrency;
    using ReactiveUI.Primitives.Signals;

    [RegisterSingleton<ConquestViewModel>]
    public partial class ConquestViewModel : AccountTabViewModelBase
    {
        private readonly IDbContextFactory<AppDbContext> _contextFactory;
        private readonly TaskManager _taskManager;
        private readonly DialogService _dialogService;
        private readonly ChromeManager _chromeManager;
        private readonly ILogger _logger;
        private TribeEnums _originTribe;
        private TribeEnums _selectedTaskTribe;
        private ConquestTask.Task? _loadedTaskWaveTask;
        private ConquestTask.Task? _editingConquestTask;

        public ListBoxItemViewModel Villages { get; } = new();
        [Reactive]
        private IReadOnlyList<ConquestTaskRow> _conquests = [];

        [Reactive]
        private ConquestTaskRow? _selectedConquest;

        [Reactive]
        private bool _canEditSelectedTaskWaves;

        [Reactive]
        private bool _isEditingConquest;

        [Reactive]
        private string _actionButtonText = "Action";

        public sealed record ConquestTaskRow(
            ConquestTask.Task Task, string Origin, string Target, int Waves,
            DateTime PrepareAt, DateTime SendAt, DateTime ArrivalAt,
            string Status, int Attempts, string LastError);

        public ObservableCollection<ConquestWaveViewModel> TaskWaves { get; } = [];

        public void RefreshConquests()
        {
            RxSchedulers.MainThreadScheduler.Schedule(
                state: this,
                action: static (_, @this) =>
                {
                    var selected = @this.SelectedConquest?.Task;
                    @this.Conquests = @this._taskManager.GetConquests(@this.AccountId).Select(task =>
                        new ConquestTaskRow(task, task.OriginName, task.Target, task.WaveCount,
                            task.PrepareAt, task.SendAt, task.ArrivalAt, task.Status,
                            task.Attempts, task.LastError)).ToList();
                    @this.SelectedConquest = @this.Conquests.FirstOrDefault(
                        row => ReferenceEquals(row.Task, selected));
                    @this.CanEditSelectedTaskWaves = @this.SelectedConquest is { } row &&
                        @this._taskManager.CanEditConquestWaves(@this.AccountId, row.Task);
                    return ReactiveUI.Primitives.Disposables.EmptyDisposable.Instance;
                });
        }

        [ReactiveCommand]
        private async Task CancelConquest()
        {
            var row = SelectedConquest;
            if (row is null)
            {
                await _dialogService.SendMessage("Warning", "Select a conquest task to cancel.");
                return;
            }
            if (!_taskManager.CancelConquest(AccountId, row.Task))
                await _dialogService.SendMessage("Warning",
                    "This task cannot be canceled: it has finished or confirmation was already attempted. Check the game if confirmation was attempted.");
            RefreshConquests();
        }

        [ReactiveCommand]
        private async Task CancelAllConquests()
        {
            if (!_taskManager.HasScheduledConquests(AccountId))
            {
                await _dialogService.SendMessage("Information", "There are no scheduled conquest tasks to cancel.");
                return;
            }
            if (!await _dialogService.SendConfirm("Cancel all conquest tasks",
                "Cancel all scheduled conquest tasks? Canceled tasks remain in saved history. Tasks whose confirmation was already attempted cannot be canceled."))
                return;

            var result = _taskManager.CancelAllConquests(AccountId);
            RefreshConquests();
            if (result.Skipped > 0)
                await _dialogService.SendMessage("Warning",
                    $"Cancellation requested for {result.Canceled} task(s). {result.Skipped} task(s) could not be canceled because they are finished or confirmation is locked.");
            else
                await _dialogService.SendMessage("Information", $"Cancellation requested for {result.Canceled} task(s).");
        }

        [ReactiveCommand(RunInBackground = true)]
        private async Task TestNetworkDelay()
        {
            if (AccountId == AccountId.Empty || Villages.SelectedItem is null)
            {
                await _dialogService.SendMessage("Warning", "Select an account and origin village first.");
                return;
            }
            if (!TryParseCoordinate(TargetX, out var targetX) || !TryParseCoordinate(TargetY, out var targetY))
            {
                await _dialogService.SendMessage("Warning", "Enter valid target coordinates before testing network delay.");
                return;
            }
            if (_taskManager.IsExecuting(AccountId))
            {
                await _dialogService.SendMessage("Warning", "Wait for the current account task to finish before running a delay test.");
                return;
            }
            var villageId = new VillageId(Villages.SelectedItem.Id);
            var villageName = Villages.SelectedItem.Content;
            if (!await _dialogService.SendConfirm("Live network delay test",
                $"This sends a REAL Attack: Normal with one available non-Catapult, non-Hero troop from {villageName} to ({targetX}|{targetY}). The troop may be lost. Continue?"))
                return;

            var browser = _chromeManager.Get(AccountId);
            if (!browser.IsInitialized || browser.CurrentPage.IsClosed)
            {
                await _dialogService.SendMessage("Warning", "The selected account is not logged in.");
                return;
            }

            try
            {
                var result = await ConquestDelayTester.Run(browser, villageId, targetX, targetY);
                if (result.IsFailed)
                {
                    await _dialogService.SendMessage("Warning",
                        string.Join(Environment.NewLine, result.Errors.Select(error => error.Message)));
                    return;
                }

                var measurement = result.Value;
                var rallyPointRows = measurement.RallyPointRows.Count == 0
                    ? "No outgoing attack rows were detected."
                    : string.Join(Environment.NewLine, measurement.RallyPointRows);
                await _dialogService.SendMessage("Information",
                    $"Attack sent using troop t{measurement.TroopIndex}. Timing details (local time):\n" +
                    $"Send button clicked: {measurement.SendButtonClickedAt:yyyy-MM-dd HH:mm:ss.fff zzz}\n" +
                    $"Send request ({measurement.SendRequestMethod ?? "not observed"}): {FormatLocalTime(measurement.SendRequestStartedAt)} -> server response {FormatLocalTime(measurement.SendResponseAt)} " +
                    $"({FormatMilliseconds(measurement.SendRequestLatency)}; request to Confirm form ready {FormatMilliseconds(measurement.SendToConfirmForm)})\n" +
                    $"Confirm troop form ready: {measurement.ConfirmFormReadyAt:yyyy-MM-dd HH:mm:ss.fff zzz}\n" +
                    $"Final Confirm clicked by TBS: {measurement.ConfirmClickAt:yyyy-MM-dd HH:mm:ss.fff zzz}\n" +
                    $"Confirm request ({measurement.ConfirmRequestMethod ?? "not observed"}): {FormatLocalTime(measurement.ConfirmRequestStartedAt)} -> server response {FormatLocalTime(measurement.ConfirmResponseAt)} " +
                    $"({FormatMilliseconds(measurement.ConfirmRequestLatency)} request-to-response)\n" +
                    $"Rally Point row matching the target observed: {FormatLocalTime(measurement.RallyPointDisplayedAt)} " +
                    $"({FormatMilliseconds(measurement.ConfirmToRallyPoint)} after Confirm click)\n" +
                    $"Rally Point rows:\n{rallyPointRows}\n\n" +
                    "Request-to-response includes server processing and round-trip network time; it is not one-way latency. " +
                    "The Network delay field was not changed automatically.");
            }
            catch (Exception ex) when (ex is PlaywrightException or TimeoutException or UriFormatException)
            {
                await _dialogService.SendMessage("Warning",
                    $"The test could not verify its result. Check the game before retrying. {ex.Message}");
            }
        }

        private static string FormatLocalTime(DateTimeOffset? value) =>
            value?.ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture) ?? "not observed";

        private static string FormatMilliseconds(TimeSpan? value) =>
            value is { } duration
                ? $"{duration.TotalMilliseconds.ToString("F0", CultureInfo.InvariantCulture)} ms"
                : "not measured";

        [ReactiveCommand]
        private async Task EditSelectedConquest()
        {
            var task = SelectedConquest?.Task;
            if (task is null)
            {
                await _dialogService.SendMessage("Warning", "Select a conquest task to edit.");
                return;
            }
            if (!_taskManager.CanEditConquestPlan(AccountId, task))
            {
                await _dialogService.SendMessage("Warning",
                    "This plan cannot be edited while executing or canceling, after confirmation was attempted, or after it completed or failed.");
                return;
            }

            if (await LoadPlanToForm(task))
            {
                _editingConquestTask = task;
                IsEditingConquest = true;
                ActionButtonText = "Confirm task update";
            }
        }

        [ReactiveCommand]
        private async Task DuplicateSelectedConquest()
        {
            var task = SelectedConquest?.Task;
            if (task is null)
            {
                await _dialogService.SendMessage("Warning", "Select a conquest task to duplicate.");
                return;
            }
            if (!await LoadPlanToForm(task)) return;
            _editingConquestTask = null;
            IsEditingConquest = false;
            ActionButtonText = "Action";
            PlanPreview = "Duplicated task loaded into the plan form. Update the arrival time before adding it.";
        }

        [ReactiveCommand]
        private async Task AddNewTask()
        {
            if (Villages.Items.Count == 0)
            {
                await _dialogService.SendMessage("Warning", "Add or load a village before creating a conquest task.");
                return;
            }

            _editingConquestTask = null;
            IsEditingConquest = false;
            ActionButtonText = "Action";
            Villages.SelectedItem ??= Villages.Items[0];
            TargetX = "";
            TargetY = "";
            ArrivalDate = DateTime.Today.AddDays(1);
            ArrivalTime = "13:00:00";
            SlowestTroopSpeed = ConquestTask.Task.DefaultSlowestTroopSpeed.ToString(CultureInfo.InvariantCulture);
            BootsPercent = ConquestTask.Task.DefaultBootsPercent.ToString(CultureInfo.InvariantCulture);
            ArtifactMultiplier = ConquestTask.Task.DefaultArtifactMultiplier.ToString(CultureInfo.InvariantCulture);
            DelaySeconds = "0.4";
            PrepareSeconds = ConquestTask.Task.DefaultPrepareSeconds.ToString(CultureInfo.InvariantCulture);
            TroopWaves.Clear();
            var wave = new ConquestWaveViewModel(1);
            wave.SetTribe(_originTribe);
            TroopWaves.Add(wave);
            PlanPreview = "Choose target coordinates and enter troops to plan a new attack.";
        }

        [ReactiveCommand]
        private Task CancelPlanEdit()
        {
            _editingConquestTask = null;
            IsEditingConquest = false;
            ActionButtonText = "Action";
            return Task.CompletedTask;
        }

        [ReactiveCommand]
        private async Task DeleteSelectedConquest()
        {
            var task = SelectedConquest?.Task;
            if (task is null)
            {
                await _dialogService.SendMessage("Warning", "Select a conquest task to delete.");
                return;
            }
            if (!await _dialogService.SendConfirm("Delete conquest task",
                $"Delete this task and remove it from saved history?\n{task.Description}"))
                return;
            if (!_taskManager.DeleteConquest(AccountId, task))
            {
                await _dialogService.SendMessage("Warning",
                    "This task is running or its confirmation outcome is locked. Wait for it to finish before deleting it.");
                return;
            }
            if (ReferenceEquals(_editingConquestTask, task))
                await CancelPlanEdit();
            RefreshConquests();
        }

        [ReactiveCommand]
        private async Task DeleteAllConquests()
        {
            if (_taskManager.HasScheduledConquests(AccountId) &&
                !await _dialogService.SendConfirm("Delete all conquest tasks",
                    "This account has scheduled conquest tasks. Delete all scheduled tasks and all saved conquest history?"))
                return;

            if (!_taskManager.DeleteAllConquests(AccountId))
            {
                await _dialogService.SendMessage("Warning",
                    "At least one conquest task is running or confirmation is locked. No tasks were deleted.");
                return;
            }
            await CancelPlanEdit();
            RefreshConquests();
        }

        [Reactive]
        private int _originX;

        [Reactive]
        private int _originY;

        [Reactive]
        private int _tournamentSquareLevel;

        [Reactive]
        private string _tournamentSquareText = "Tournament Square level: 0";

        [Reactive]
        private string _originCoordinates = "";

        [Reactive]
        private string _targetX = "";

        [Reactive]
        private string _targetY = "";

        public ObservableCollection<ConquestWaveViewModel> TroopWaves { get; } = [new(1)];

        [Reactive]
        private string _slowestTroopSpeed = ConquestTask.Task.DefaultSlowestTroopSpeed.ToString(CultureInfo.InvariantCulture);

        [Reactive]
        private string _bootsPercent = ConquestTask.Task.DefaultBootsPercent.ToString(CultureInfo.InvariantCulture);

        [Reactive]
        private string _artifactMultiplier = ConquestTask.Task.DefaultArtifactMultiplier.ToString(CultureInfo.InvariantCulture);

        [Reactive]
        private string _delaySeconds = "0.4";

        [Reactive]
        private string _prepareSeconds = ConquestTask.Task.DefaultPrepareSeconds.ToString(CultureInfo.InvariantCulture);

        [Reactive]
        private DateTime? _arrivalDate = DateTime.Today.AddDays(1);

        [Reactive]
        private string _arrivalTime = "13:00:00";

        [Reactive]
        private string _planPreview = "Choose a village and enter target coordinates to calculate the plan.";

        public ConquestViewModel(
            IDbContextFactory<AppDbContext> contextFactory,
            TaskManager taskManager,
            DialogService dialogService,
            RxQueue rxQueue,
            ChromeManager chromeManager,
            ILogger logger)
        {
            _contextFactory = contextFactory;
            _taskManager = taskManager;
            _dialogService = dialogService;
            _chromeManager = chromeManager;
            _logger = logger;

            LoadVillagesCommand
                .ObserveOn(RxSchedulers.MainThreadScheduler)
                .Subscribe(Villages.Load);

            LoadVillageDetailCommand
                .ObserveOn(RxSchedulers.MainThreadScheduler)
                .Subscribe(detail =>
                {
                    if (detail is null)
                    {
                        SetTroopTribe(TribeEnums.Any);
                        OriginCoordinates = "";
                        OriginX = 0;
                        OriginY = 0;
                        TournamentSquareLevel = 0;
                        TournamentSquareText = "Tournament Square level: 0";
                        return;
                    }

                    OriginCoordinates = $"({detail.X}|{detail.Y})";
                    SetTroopTribe(detail.Tribe);
                    OriginX = detail.X;
                    OriginY = detail.Y;
                    TournamentSquareLevel = detail.TournamentSquareLevel;
                    TournamentSquareText = $"Tournament Square level: {detail.TournamentSquareLevel}";
                });

            this.WhenAnyValue(vm => vm.Villages.SelectedItem)
                .Select(item => item?.Id ?? 0)
                .InvokeCommand(LoadVillageDetailCommand);

            this.WhenAnyValue(vm => vm.SelectedConquest)
                .Subscribe(row =>
                {
                    var task = row?.Task;
                    LoadSelectedTaskWaves(task);
                    if (_editingConquestTask is not null && !ReferenceEquals(task, _editingConquestTask))
                    {
                        _editingConquestTask = null;
                        IsEditingConquest = false;
                        ActionButtonText = "Action";
                    }
                });

            rxQueue.GetObservable<VillagesModified>()
                .InvokeCommand(VillagesModifiedCommand);

            VillagesModifiedCommand
                .Where(changed => changed)
                .Select(_ => AccountId)
                .Throttle(TimeSpan.FromMilliseconds(1000), RxSchedulers.TaskpoolScheduler)
                .ObserveOn(RxSchedulers.TaskpoolScheduler)
                .InvokeCommand(LoadVillagesCommand);
        }

        protected override async Task Load(AccountId accountId)
        {
            RxSchedulers.MainThreadScheduler.Schedule(_ => RefreshConquests());
            await LoadVillagesCommand.Execute(accountId);
        }

        protected override Task OnAccountContextInvalidated()
        {
            RxSchedulers.MainThreadScheduler.Schedule(
                state: this,
                action: static (_, @this) =>
                {
                    @this.Villages.Load([]);
                    @this.Conquests = [];
                    @this.SelectedConquest = null;
                    @this.CanEditSelectedTaskWaves = false;
                    @this._editingConquestTask = null;
                    @this.IsEditingConquest = false;
                    @this.ActionButtonText = "Action";
                    @this.TaskWaves.Clear();
                    @this.ImportRows.Clear();
                    @this._importAccount = AccountId.Empty;
                    @this.ImportSummary = "Choose an Excel workbook to preview its plans.";
                    @this._loadedTaskWaveTask = null;
                    @this.SetTroopTribe(TribeEnums.Any);
                    @this.OriginCoordinates = "";
                    @this.OriginX = 0;
                    @this.OriginY = 0;
                    @this.TournamentSquareLevel = 0;
                    @this.TournamentSquareText = "Tournament Square level: 0";
                    return ReactiveUI.Primitives.Disposables.EmptyDisposable.Instance;
                });
            return Task.CompletedTask;
        }

        [ReactiveCommand(RunInBackground = true)]
        public bool VillagesModified(VillagesModified notification) =>
            IsActive && notification.AccountId == AccountId;

        [ReactiveCommand(RunInBackground = true)]
        private List<ListBoxItem> LoadVillages(AccountId accountId)
        {
            using var context = _contextFactory.CreateDbContext();
            return context.Villages
                .Where(village => village.AccountId == accountId.Value)
                .OrderBy(village => village.Name)
                .Select(village => new ListBoxItem
                {
                    Id = village.Id,
                    Content = $"{village.Name} ({village.X}|{village.Y})",
                })
                .ToList();
        }

        [ReactiveCommand(RunInBackground = true)]
        private VillageDetail? LoadVillageDetail(int villageId)
        {
            if (villageId <= 0 || AccountId == AccountId.Empty) return null;

            using var context = _contextFactory.CreateDbContext();
            var detail = context.Villages
                .Where(village => village.Id == villageId && village.AccountId == AccountId.Value)
                .Select(village => new VillageDetail(
                    village.X,
                    village.Y,
                    village.Buildings
                        .Where(building => building.Type == BuildingEnums.TournamentSquare)
                        .Max(building => (int?)building.Level) ?? 0))
                .SingleOrDefault();
            return detail is null ? null : detail with
            {
                Tribe = (TribeEnums)context.ByName(new VillageId(villageId), VillageSettingEnums.Tribe),
            };
        }

        private void SetTroopTribe(TribeEnums tribe)
        {
            _originTribe = tribe;
            foreach (var wave in TroopWaves) wave.SetTribe(tribe);
        }

        private void LoadSelectedTaskWaves(ConquestTask.Task? task)
        {
            if (ReferenceEquals(task, _loadedTaskWaveTask)) return;
            _loadedTaskWaveTask = task;
            TaskWaves.Clear();
            if (task is null)
            {
                _selectedTaskTribe = TribeEnums.Any;
                CanEditSelectedTaskWaves = false;
                return;
            }

            using var context = _contextFactory.CreateDbContext();
            _selectedTaskTribe = context.Villages.Any(village =>
                village.Id == task.VillageId.Value && village.AccountId == AccountId.Value)
                ? (TribeEnums)context.ByName(task.VillageId, VillageSettingEnums.Tribe)
                : TribeEnums.Any;
            foreach (var (wave, index) in task.Waves.Select((wave, index) => (wave, index)))
                TaskWaves.Add(ConquestWaveViewModel.FromWave(wave, index + 1, _selectedTaskTribe));
            CanEditSelectedTaskWaves = _taskManager.CanEditConquestWaves(AccountId, task);
        }

        private async Task<bool> LoadPlanToForm(ConquestTask.Task task)
        {
            var village = Villages.Items.FirstOrDefault(item => item.Id == task.VillageId.Value);
            if (village is null)
            {
                await _dialogService.SendMessage("Warning",
                    "The task's origin village is not available in this account.");
                return false;
            }

            Villages.SelectedItem = village;
            TargetX = task.TargetX.ToString(CultureInfo.InvariantCulture);
            TargetY = task.TargetY.ToString(CultureInfo.InvariantCulture);
            ArrivalDate = task.ArrivalAt.Date;
            ArrivalTime = FormatArrivalTime(task.ArrivalAt);
            SlowestTroopSpeed = task.SlowestTroopSpeed.ToString(CultureInfo.InvariantCulture);
            BootsPercent = task.BootsPercent.ToString(CultureInfo.InvariantCulture);
            ArtifactMultiplier = task.ArtifactMultiplier.ToString(CultureInfo.InvariantCulture);
            DelaySeconds = task.DelaySeconds.ToString(CultureInfo.InvariantCulture);
            PrepareSeconds = task.PrepareSeconds.ToString(CultureInfo.InvariantCulture);

            TroopWaves.Clear();
            using (var context = _contextFactory.CreateDbContext())
            {
                _originTribe = context.Villages.Any(item =>
                    item.Id == task.VillageId.Value && item.AccountId == AccountId.Value)
                    ? (TribeEnums)context.ByName(task.VillageId, VillageSettingEnums.Tribe)
                    : TribeEnums.Any;
            }
            foreach (var (wave, index) in task.Waves.Select((wave, index) => (wave, index)))
                TroopWaves.Add(ConquestWaveViewModel.FromWave(wave, index + 1, _originTribe));
            PlanPreview = $"Loaded {task.Status.ToLowerInvariant()} task into the plan form.";
            return true;
        }

        [ReactiveCommand]
        private async Task CalculatePlan()
        {
            var result = TryBuildPlan();
            if (result.IsFailed)
            {
                PlanPreview = string.Join(Environment.NewLine, result.Errors.Select(error => error.Message));
                await _dialogService.SendMessage("Warning", PlanPreview);
                return;
            }

            var plan = result.Value;
            PlanPreview =
                $"Distance: {plan.Calculation.Distance:F2} fields | Travel: {plan.Calculation.TravelTime:hh\\:mm\\:ss}" +
                $"{Environment.NewLine}Prepare: {ConquestTask.Task.CalculatePrepareAt(plan.Calculation.SendAt, plan.PrepareSeconds, DateTime.Now):yyyy-MM-dd HH:mm:ss.fff}" +
                $"{Environment.NewLine}Send: {plan.Calculation.SendAt:yyyy-MM-dd HH:mm:ss.fff}" +
                $"{Environment.NewLine}Arrive: {plan.ArrivalAt:yyyy-MM-dd HH:mm:ss.fff} | Waves: {plan.Waves.Count}";
        }

        [ReactiveCommand]
        private async Task AddWave()
        {
            if (TroopWaves.Count >= ConquestWave.MaxWaves)
            {
                await _dialogService.SendMessage("Warning", $"Wave Builder supports at most {ConquestWave.MaxWaves} waves.");
                return;
            }
            var wave = new ConquestWaveViewModel(TroopWaves.Count + 1);
            wave.SetTribe(_originTribe);
            TroopWaves.Add(wave);
        }

        public async Task RemoveWaveFromEditor(ConquestWaveViewModel wave)
        {
            if (TroopWaves.Remove(wave))
            {
                RenumberWaves(TroopWaves);
                return;
            }

            if (!TaskWaves.Contains(wave)) return;
            if (!CanEditTaskWavesNow())
            {
                await _dialogService.SendMessage("Warning",
                    "Only a waiting conquest task that has not started can have its waves changed.");
                return;
            }
            TaskWaves.Remove(wave);
            RenumberWaves(TaskWaves);
        }

        [ReactiveCommand]
        private async Task CopyWave()
        {
            if (TroopWaves.Count == 0)
            {
                await _dialogService.SendMessage("Warning", "Add a wave before copying.");
                return;
            }
            if (TroopWaves.Count >= ConquestWave.MaxWaves)
            {
                await _dialogService.SendMessage("Warning", $"Wave Builder supports at most {ConquestWave.MaxWaves} waves.");
                return;
            }
            TroopWaves.Add(TroopWaves[^1].Copy(TroopWaves.Count + 1));
        }

        [ReactiveCommand]
        private async Task AddTaskWave()
        {
            if (!CanEditTaskWavesNow())
            {
                await _dialogService.SendMessage("Warning",
                    "Only a waiting conquest task that has not started can have its waves changed.");
                return;
            }
            if (TaskWaves.Count >= ConquestWave.MaxWaves)
            {
                await _dialogService.SendMessage("Warning", $"Wave Builder supports at most {ConquestWave.MaxWaves} waves.");
                return;
            }
            var wave = new ConquestWaveViewModel(TaskWaves.Count + 1);
            wave.SetTribe(_selectedTaskTribe);
            TaskWaves.Add(wave);
        }

        [ReactiveCommand]
        private async Task SaveTaskWaves()
        {
            var task = SelectedConquest?.Task;
            if (task is null) return;
            if (!CanEditTaskWavesNow())
            {
                await _dialogService.SendMessage("Warning",
                    "Only a waiting conquest task that has not started can have its waves changed.");
                return;
            }

            if (TaskWaves.Count is < 1 or > ConquestWave.MaxWaves)
            {
                await _dialogService.SendMessage("Warning",
                    $"A conquest task must contain 1 to {ConquestWave.MaxWaves} waves.");
                return;
            }

            var waves = new List<ConquestWave>();
            foreach (var row in TaskWaves)
            {
                if (row.IsDraft)
                {
                    await _dialogService.SendMessage("Warning", $"Wave {row.Number} is empty. Add troops or remove the wave.");
                    return;
                }
                var built = row.BuildWave();
                if (built.IsFailed)
                {
                    await _dialogService.SendMessage("Warning",
                        string.Join(Environment.NewLine, built.Errors.Select(error => error.Message)));
                    return;
                }
                waves.Add(built.Value);
            }

            if (!_taskManager.UpdateConquestWaves(AccountId, task, waves))
            {
                CanEditSelectedTaskWaves = false;
                await _dialogService.SendMessage("Warning",
                    "This task is no longer waiting and its waves cannot be changed.");
                return;
            }

            await _dialogService.SendMessage("Information", "Conquest waves saved.");
            RefreshConquests();
        }

        private bool CanEditTaskWavesNow()
        {
            var task = SelectedConquest?.Task;
            CanEditSelectedTaskWaves = task is not null &&
                _taskManager.CanEditConquestWaves(AccountId, task);
            return CanEditSelectedTaskWaves;
        }

        private static void RenumberWaves(IEnumerable<ConquestWaveViewModel> waves)
        {
            var number = 1;
            foreach (var wave in waves) wave.SetNumber(number++);
        }

        [ReactiveCommand]
        private async Task Action()
        {
            var result = TryBuildPlan();
            if (result.IsFailed)
            {
                await _dialogService.SendMessage("Warning", string.Join(Environment.NewLine, result.Errors.Select(error => error.Message)));
                return;
            }

            var plan = result.Value;
            var task = new ConquestTask.Task(
                AccountId,
                plan.VillageId,
                plan.TargetX,
                plan.TargetY,
                plan.Waves,
                plan.ArrivalAt,
                plan.Calculation.SendAt,
                plan.DelaySeconds,
                plan.SlowestTroopSpeed,
                plan.BootsPercent,
                plan.ArtifactMultiplier,
                plan.PrepareSeconds)
            {
                OriginName = Villages.SelectedItem?.Content ?? plan.VillageId.Value.ToString(),
            };
            var editingTask = _editingConquestTask;
            var succeeded = editingTask is null
                ? _taskManager.TryAdd(task)
                : _taskManager.UpdateConquestPlan(AccountId, editingTask, task);
            if (!succeeded && editingTask is not null)
            {
                await _dialogService.SendMessage("Warning",
                    "This task is no longer editable. It may have started or been confirmed.");
                return;
            }
            if (succeeded && editingTask is not null)
            {
                _editingConquestTask = null;
                IsEditingConquest = false;
                ActionButtonText = "Action";
            }
            RefreshConquests();

            if (!succeeded)
            {
                await _dialogService.SendMessage("Warning", "This identical conquest plan is already in the task list.");
                return;
            }

            await _dialogService.SendMessage(
                "Information",
                $"{(editingTask is null ? "Added" : "Updated")} conquest task. Scheduled to prepare at {task.PrepareAt:yyyy-MM-dd HH:mm:ss.fff}.");
        }

        private Result<PlannedConquest> TryBuildPlan()
        {
            if (AccountId == AccountId.Empty)
                return Result.Fail("Select an account.");
            if (Villages.SelectedItem is null)
                return Result.Fail("Select an origin village.");
            if (!TryParseCoordinate(TargetX, out var targetX) || !TryParseCoordinate(TargetY, out var targetY))
                return Result.Fail("Target coordinates must be whole numbers between -200 and 200.");
            if (!double.TryParse(SlowestTroopSpeed, NumberStyles.Float, CultureInfo.InvariantCulture, out var speed) ||
                !double.TryParse(BootsPercent, NumberStyles.Float, CultureInfo.InvariantCulture, out var boots) ||
                !double.TryParse(ArtifactMultiplier, NumberStyles.Float, CultureInfo.InvariantCulture, out var artifact) ||
                !double.TryParse(DelaySeconds, NumberStyles.Float, CultureInfo.InvariantCulture, out var delay))
                return Result.Fail("Speed, boots, artifact, and delay values must be valid numbers (use '.' for decimals).");
            if (!int.TryParse(PrepareSeconds, NumberStyles.Integer, CultureInfo.InvariantCulture, out var prepareSeconds) ||
                prepareSeconds < 0)
                return Result.Fail("Prepare time must be a non-negative whole number of seconds.");
            var time = ParseArrivalTime(ArrivalTime);
            if (ArrivalDate is null || time is null)
                return Result.Fail("Choose an arrival date and enter the time as HH:mm:ss or HH:mm:ss.fff.");

            if (TroopWaves.Count is < 1 or > ConquestWave.MaxWaves)
                return Result.Fail($"Wave Builder supports 1 to {ConquestWave.MaxWaves} waves.");
            var waves = new List<ConquestWave>();
            foreach (var row in TroopWaves)
            {
                if (row.IsDraft) continue;
                var wave = row.BuildWave();
                if (wave.IsFailed) return Result.Fail(wave.Errors);
                waves.Add(wave.Value);
            }
            if (waves.Count == 0)
                return Result.Fail("Enter troops in at least one wave. Empty draft waves are ignored.");

            using var context = _contextFactory.CreateDbContext();
            var village = context.Villages
                .Where(item => item.Id == Villages.SelectedItem.Id && item.AccountId == AccountId.Value)
                .Select(item => new VillageDetail(
                    item.X,
                    item.Y,
                    item.Buildings
                        .Where(building => building.Type == BuildingEnums.TournamentSquare)
                        .Max(building => (int?)building.Level) ?? 0))
                .SingleOrDefault();
            if (village is null)
                return Result.Fail("Selected village no longer belongs to this account.");

            var arrivalAt = ArrivalDate.Value.Date.Add(time.Value.ToTimeSpan());
            if (arrivalAt <= DateTime.Now)
                return Result.Fail("Arrival time must be in the future.");

            var calculation = ConquestPlanner.Calculate(
                village.X,
                village.Y,
                targetX,
                targetY,
                speed,
                village.TournamentSquareLevel,
                boots,
                artifact,
                delay,
                arrivalAt);
            if (calculation.IsFailed) return Result.Fail(calculation.Errors);

            return Result.Ok(new PlannedConquest(
                new VillageId(Villages.SelectedItem.Id),
                targetX,
                targetY,
                arrivalAt,
                calculation.Value,
                delay,
                speed,
                boots,
                artifact,
                prepareSeconds,
                waves));
        }

        private static TimeOnly? ParseArrivalTime(string input) =>
            TimeOnly.TryParseExact(input, ["H:mm:ss", "HH:mm:ss", "H:mm:ss.fff", "HH:mm:ss.fff"],
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) ? time : null;

        private static string FormatArrivalTime(DateTime arrival) =>
            arrival.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);

        private static bool TryParseCoordinate(string input, out int coordinate) =>
            int.TryParse(input, NumberStyles.Integer, CultureInfo.InvariantCulture, out coordinate) &&
            coordinate is >= -200 and <= 200;

        public sealed record VillageDetail(int X, int Y, int TournamentSquareLevel)
        {
            public TribeEnums Tribe { get; init; }
        }

        private sealed record PlannedConquest(
            VillageId VillageId,
            int TargetX,
            int TargetY,
            DateTime ArrivalAt,
            ConquestPlanCalculation Calculation,
            double DelaySeconds,
            double SlowestTroopSpeed,
            double BootsPercent,
            double ArtifactMultiplier,
            int PrepareSeconds,
            IReadOnlyList<ConquestWave> Waves);
    }
}
