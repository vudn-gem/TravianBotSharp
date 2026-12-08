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
    using ReactiveUI.Primitives.Signals;

    [RegisterSingleton<ConquestViewModel>]
    public partial class ConquestViewModel : AccountTabViewModelBase
    {
        private readonly IDbContextFactory<AppDbContext> _contextFactory;
        private readonly TaskManager _taskManager;
        private readonly DialogService _dialogService;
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
            var selected = SelectedConquest?.Task;
            Conquests = _taskManager.GetConquests(AccountId).Select(task => new ConquestTaskRow(
                task, task.OriginName, task.Target, task.WaveCount, task.PrepareAt,
                task.SendAt, task.ArrivalAt, task.Status, task.Attempts, task.LastError)).ToList();
            SelectedConquest = Conquests.FirstOrDefault(row => ReferenceEquals(row.Task, selected));
            CanEditSelectedTaskWaves = SelectedConquest is { } row &&
                _taskManager.CanEditConquestWaves(AccountId, row.Task);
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
                    "Only waiting, canceled, skipped, or expired tasks without a confirmation attempt can be edited.");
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
        private DateTime? _arrivalDate = DateTime.Today.AddDays(1);

        [Reactive]
        private string _arrivalTime = "13:00:00";

        [Reactive]
        private string _planPreview = "Choose a village and enter target coordinates to calculate the plan.";

        public ConquestViewModel(
            IDbContextFactory<AppDbContext> contextFactory,
            TaskManager taskManager,
            DialogService dialogService,
            RxQueue rxQueue)
        {
            _contextFactory = contextFactory;
            _taskManager = taskManager;
            _dialogService = dialogService;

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
            RefreshConquests();
            await LoadVillagesCommand.Execute(accountId);
        }

        protected override Task OnAccountContextInvalidated()
        {
            Villages.Load([]);
            Conquests = [];
            SelectedConquest = null;
            CanEditSelectedTaskWaves = false;
            _editingConquestTask = null;
            IsEditingConquest = false;
            ActionButtonText = "Action";
            TaskWaves.Clear();
            _loadedTaskWaveTask = null;
            SetTroopTribe(TribeEnums.Any);
            OriginCoordinates = "";
            OriginX = 0;
            OriginY = 0;
            TournamentSquareLevel = 0;
            TournamentSquareText = "Tournament Square level: 0";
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
            ArrivalTime = task.ArrivalAt.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            SlowestTroopSpeed = task.SlowestTroopSpeed.ToString(CultureInfo.InvariantCulture);
            BootsPercent = task.BootsPercent.ToString(CultureInfo.InvariantCulture);
            ArtifactMultiplier = task.ArtifactMultiplier.ToString(CultureInfo.InvariantCulture);
            DelaySeconds = task.DelaySeconds.ToString(CultureInfo.InvariantCulture);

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
                $"{Environment.NewLine}Send: {plan.Calculation.SendAt:yyyy-MM-dd HH:mm:ss}" +
                $"{Environment.NewLine}Arrive: {plan.ArrivalAt:yyyy-MM-dd HH:mm:ss} | Waves: {plan.Waves.Count}";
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

        [ReactiveCommand]
        private async Task RemoveWave(ConquestWaveViewModel wave)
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
                plan.ArtifactMultiplier)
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
                $"{(editingTask is null ? "Added" : "Updated")} conquest task. Scheduled to prepare at {(DateTime.Now > plan.Calculation.SendAt.AddMinutes(-2) ? DateTime.Now : plan.Calculation.SendAt.AddMinutes(-2)):yyyy-MM-dd HH:mm:ss}.");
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
            if (ArrivalDate is null ||
                !TimeOnly.TryParseExact(ArrivalTime, ["H:mm:ss", "HH:mm:ss"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
                return Result.Fail("Choose an arrival date and enter the time as HH:mm:ss.");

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

            var arrivalAt = ArrivalDate.Value.Date.Add(time.ToTimeSpan());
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
                waves));
        }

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
            IReadOnlyList<ConquestWave> Waves);
    }
}
