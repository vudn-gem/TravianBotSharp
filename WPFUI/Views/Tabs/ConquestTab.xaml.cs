using System;

using MainCore.UI.ViewModels.Tabs;

using ReactiveUI;

namespace WPFUI.Views.Tabs
{
    using ReactiveUI.Primitives;

    public class ConquestTabBase : ReactiveUserControl<ConquestViewModel>
    {
    }

    public partial class ConquestTab : ConquestTabBase
    {
        private async void DeleteWaveButton_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            if (sender is System.Windows.Controls.Button { DataContext: MainCore.UI.ViewModels.UserControls.ConquestWaveViewModel wave } &&
                ViewModel is { } viewModel)
                await viewModel.RemoveWaveFromEditor(wave);
        }

        private void EditConquestButton_Click(object sender, System.Windows.RoutedEventArgs e) =>
            ConquestSections.SelectedIndex = 1;

        private void DuplicateConquestButton_Click(object sender, System.Windows.RoutedEventArgs e) =>
            ConquestSections.SelectedIndex = 1;

        private void AddNewTaskButton_Click(object sender, System.Windows.RoutedEventArgs e) =>
            ConquestSections.SelectedIndex = 1;

        public ConquestTab()
        {
            InitializeComponent();
            ConquestSections.Items.Remove(ManageTasksTab);
            ConquestSections.Items.Insert(0, ManageTasksTab);
            ConquestSections.SelectedIndex = 0;
            var refreshTimer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(1),
            };
            refreshTimer.Tick += (_, _) => ViewModel?.RefreshConquests();
            Loaded += (_, _) =>
            {
                ViewModel?.RefreshConquests();
                refreshTimer.Start();
            };
            Unloaded += (_, _) => refreshTimer.Stop();
            this.WhenActivated(disposables =>
            {
                this.OneWayBind(ViewModel, vm => vm.Villages.Items, view => view.OriginVillage.ItemsSource).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.Conquests, view => view.ConquestTasks.ItemsSource).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.ImportRows, view => view.ExcelImportRows.ItemsSource).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.ImportSummary, view => view.ExcelImportSummary.Text).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.ImportExcelCommand, view => view.ImportExcelButton).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.ConfirmExcelImportCommand, view => view.ConfirmExcelImportButton).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.SelectedConquest, view => view.ConquestTasks.SelectedItem).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.CancelConquestCommand, view => view.CancelConquestButton).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.CancelAllConquestsCommand, view => view.CancelAllConquestsButton).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.EditSelectedConquestCommand, view => view.EditConquestButton).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.DuplicateSelectedConquestCommand, view => view.DuplicateConquestButton).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.AddNewTaskCommand, view => view.AddNewTaskButton).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.DeleteSelectedConquestCommand, view => view.DeleteConquestButton).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.DeleteAllConquestsCommand, view => view.DeleteAllConquestsButton).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.CancelPlanEditCommand, view => view.CancelPlanEditButton).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.Villages.SelectedItem, view => view.OriginVillage.SelectedItem).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.TargetX, view => view.TargetX.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.TargetY, view => view.TargetY.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.ArrivalDate, view => view.ArrivalDate.SelectedDate).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.ArrivalTime, view => view.ArrivalTime.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.SlowestTroopSpeed, view => view.SlowestTroopSpeed.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.BootsPercent, view => view.BootsPercent.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.ArtifactMultiplier, view => view.ArtifactMultiplier.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.DelaySeconds, view => view.DelaySeconds.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.PrepareSeconds, view => view.PrepareSeconds.Text).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.TroopWaves, view => view.TroopWaves.ItemsSource).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.TaskWaves, view => view.TaskWaves.ItemsSource).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.AddWaveCommand, view => view.AddWaveButton).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.CopyWaveCommand, view => view.CopyWaveButton).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.AddTaskWaveCommand, view => view.AddTaskWaveButton).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.SaveTaskWavesCommand, view => view.SaveTaskWavesButton).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.OriginCoordinates, view => view.OriginCoordinates.Text).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.TournamentSquareText, view => view.TournamentSquareLevel.Text).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.PlanPreview, view => view.PlanPreview.Text).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.CalculatePlanCommand, view => view.CalculatePlanButton).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.TestNetworkDelayCommand, view => view.TestNetworkDelayButton).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.ActionCommand, view => view.ActionButton).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.ActionButtonText, view => view.ActionButton.Content).DisposeWith(disposables);
            });
        }
    }
}
