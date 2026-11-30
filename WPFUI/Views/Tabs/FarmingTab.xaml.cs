using MainCore.UI.ViewModels.Tabs;

using ReactiveUI;


namespace WPFUI.Views.Tabs
{
    using ReactiveUI.Primitives;

    public class FarmingTabBase : ReactiveUserControl<FarmingViewModel>
    {
    }

    /// <summary>
    /// Interaction logic for FarmingTab.xaml
    /// </summary>
    public partial class FarmingTab : FarmingTabBase
    {
        public FarmingTab()
        {
            InitializeComponent();
            this.WhenActivated(d =>
            {
                this.BindCommand(ViewModel, vm => vm.SaveCommand, v => v.SaveButton).DisposeWith(d);
                this.BindCommand(ViewModel, vm => vm.StartCommand, v => v.StartButton).DisposeWith(d);
                this.BindCommand(ViewModel, vm => vm.StopCommand, v => v.StopButton).DisposeWith(d);
                this.BindCommand(ViewModel, vm => vm.ActiveFarmListCommand, v => v.ActiveButton).DisposeWith(d);
                this.BindCommand(ViewModel, vm => vm.DeactivateAllFarmListsCommand, v => v.DeactivateAllButton).DisposeWith(d);
                this.BindCommand(ViewModel, vm => vm.UpdateFarmListCommand, v => v.Load).DisposeWith(d);
                this.BindCommand(ViewModel, vm => vm.DeactiveOasisCommand, v => v.DeactiveOasisButton).DisposeWith(d);
                this.BindCommand(ViewModel, vm => vm.ActiveOasisCommand, v => v.ActiveOasisButton).DisposeWith(d);
                this.BindCommand(ViewModel, vm => vm.CheckOasisCommand, v => v.CheckOasisButton).DisposeWith(d);
                this.BindCommand(ViewModel, vm => vm.ScheduleSelectedDeactiveOasisCommand, v => v.ScheduleSelectedDeactiveOasisButton).DisposeWith(d);
                this.BindCommand(ViewModel, vm => vm.ScheduleSelectedActiveOasisCommand, v => v.ScheduleSelectedActiveOasisButton).DisposeWith(d);
                this.BindCommand(ViewModel, vm => vm.ScheduleSelectedCheckOasisCommand, v => v.ScheduleSelectedCheckOasisButton).DisposeWith(d);
                this.BindCommand(ViewModel, vm => vm.ScheduleDeactiveOasisCommand, v => v.ScheduleDeactiveOasisButton).DisposeWith(d);
                this.BindCommand(ViewModel, vm => vm.ScheduleActiveOasisCommand, v => v.ScheduleActiveOasisButton).DisposeWith(d);
                this.BindCommand(ViewModel, vm => vm.ScheduleCheckOasisCommand, v => v.ScheduleCheckOasisButton).DisposeWith(d);
                this.BindCommand(ViewModel, vm => vm.ClearOasisCommand, v => v.ClearOasisButton).DisposeWith(d);
                this.BindCommand(ViewModel, vm => vm.RemoveClearOasisCommand, v => v.RemoveClearOasisButton).DisposeWith(d);
                this.BindCommand(ViewModel, vm => vm.SaveOasisSettingsCommand, v => v.SaveOasisSettingsButton).DisposeWith(d);
                this.BindCommand(ViewModel, vm => vm.SaveCheckOasisSettingsCommand, v => v.SaveCheckOasisSettingsButton).DisposeWith(d);
                this.BindCommand(ViewModel, vm => vm.SaveHeroOasisSettingsCommand, v => v.SaveHeroOasisSettingsButton).DisposeWith(d);
                this.BindCommand(ViewModel, vm => vm.HeroClearOasisCommand, v => v.HeroClearOasisButton).DisposeWith(d);
                this.BindCommand(ViewModel, vm => vm.RemoveHeroClearOasisCommand, v => v.RemoveHeroClearOasisButton).DisposeWith(d);
                this.OneWayBind(ViewModel, vm => vm.HasHeroOasisSettings, v => v.HeroOasisSettingsGroup.IsEnabled).DisposeWith(d);
                this.OneWayBind(ViewModel, vm => vm.HeroOasisSettingInput.MinAnimal, v => v.HeroMinAnimal.ViewModel).DisposeWith(d);
                this.OneWayBind(ViewModel, vm => vm.HeroOasisSettingInput.SafeAnimal, v => v.HeroSafeAnimal.ViewModel).DisposeWith(d);
                this.OneWayBind(ViewModel, vm => vm.HeroOasisSettingInput.MaxAnimal, v => v.HeroMaxAnimal.ViewModel).DisposeWith(d);
                this.OneWayBind(ViewModel, vm => vm.HeroOasisSettingInput.SteppeRiders, v => v.HeroSteppeRiders.ViewModel).DisposeWith(d);
                this.OneWayBind(ViewModel, vm => vm.HeroOasisSettingInput.Marksmen, v => v.HeroMarksmen.ViewModel).DisposeWith(d);
                this.OneWayBind(ViewModel, vm => vm.HeroOasisSettingInput.Marauders, v => v.HeroMarauders.ViewModel).DisposeWith(d);
                this.Bind(ViewModel, vm => vm.HeroOasisSettingInput.UseTroop, v => v.HeroUseTroop.IsChecked).DisposeWith(d);
                this.Bind(ViewModel, vm => vm.HeroOasisSettingInput.ActivateOasisInRaidLists, v => v.HeroActivateOasisInRaidLists.IsChecked).DisposeWith(d);
                this.OneWayBind(ViewModel, vm => vm.HeroOasisSettingInput.MinHeroHealth, v => v.HeroMinHealth.ViewModel).DisposeWith(d);
                this.OneWayBind(ViewModel, vm => vm.HeroOasisSettingInput.MaxHeroHealthLost, v => v.HeroMaxHealthLost.ViewModel).DisposeWith(d);
                this.OneWayBind(ViewModel, vm => vm.HeroOasisSettingInput.MaxSubTroopLost, v => v.HeroMaxSubTroopLost.ViewModel).DisposeWith(d);
                this.Bind(ViewModel, vm => vm.HeroOasisSettingInput.Animals.AllowRat, v => v.HeroAllowRat.IsChecked).DisposeWith(d);
                this.Bind(ViewModel, vm => vm.HeroOasisSettingInput.Animals.AllowSpider, v => v.HeroAllowSpider.IsChecked).DisposeWith(d);
                this.Bind(ViewModel, vm => vm.HeroOasisSettingInput.Animals.AllowSnake, v => v.HeroAllowSnake.IsChecked).DisposeWith(d);
                this.Bind(ViewModel, vm => vm.HeroOasisSettingInput.Animals.AllowBat, v => v.HeroAllowBat.IsChecked).DisposeWith(d);
                this.Bind(ViewModel, vm => vm.HeroOasisSettingInput.Animals.AllowWildBoar, v => v.HeroAllowWildBoar.IsChecked).DisposeWith(d);
                this.Bind(ViewModel, vm => vm.HeroOasisSettingInput.Animals.AllowWolf, v => v.HeroAllowWolf.IsChecked).DisposeWith(d);
                this.Bind(ViewModel, vm => vm.HeroOasisSettingInput.Animals.AllowBear, v => v.HeroAllowBear.IsChecked).DisposeWith(d);
                this.Bind(ViewModel, vm => vm.HeroOasisSettingInput.Animals.AllowCrocodile, v => v.HeroAllowCrocodile.IsChecked).DisposeWith(d);
                this.Bind(ViewModel, vm => vm.HeroOasisSettingInput.Animals.AllowTiger, v => v.HeroAllowTiger.IsChecked).DisposeWith(d);
                this.Bind(ViewModel, vm => vm.HeroOasisSettingInput.Animals.AllowElephant, v => v.HeroAllowElephant.IsChecked).DisposeWith(d);

                this.OneWayBind(ViewModel, vm => vm.FarmLists.Items, v => v.FarmlistGrid.ItemsSource).DisposeWith(d);
                this.Bind(ViewModel, vm => vm.FarmLists.SelectedItem, v => v.FarmlistGrid.SelectedItem).DisposeWith(d);

                this.Bind(ViewModel, vm => vm.AccountSettingInput.UseStartAllButton, v => v.UseStartAllCheckbox.IsChecked).DisposeWith(d);
                this.OneWayBind(ViewModel, vm => vm.AccountSettingInput.TargetPerPhase, v => v.TargetPerPhase.ViewModel).DisposeWith(d);
                this.OneWayBind(ViewModel, vm => vm.HasOasisSettings, v => v.OasisSettingsGroup.IsEnabled).DisposeWith(d);
                this.OneWayBind(ViewModel, vm => vm.HasOasisSettings, v => v.CheckOasisSettingsGroup.IsEnabled).DisposeWith(d);
                this.OneWayBind(ViewModel, vm => vm.HasOasisSettings, v => v.DeactiveOasisButton.IsEnabled).DisposeWith(d);
                this.OneWayBind(ViewModel, vm => vm.HasOasisSettings, v => v.ActiveOasisButton.IsEnabled).DisposeWith(d);
                this.OneWayBind(ViewModel, vm => vm.HasOasisSettings, v => v.CheckOasisButton.IsEnabled).DisposeWith(d);
                this.OneWayBind(ViewModel, vm => vm.CheckOasisSettingInput.SafeAnimal, v => v.SafeAnimal.ViewModel).DisposeWith(d);
                this.Bind(ViewModel, vm => vm.CheckOasisSettingInput.AutoActive, v => v.CheckAutoActive.IsChecked).DisposeWith(d);
                this.Bind(ViewModel, vm => vm.CheckOasisSettingInput.AllowRat, v => v.CheckAllowRat.IsChecked).DisposeWith(d);
                this.Bind(ViewModel, vm => vm.CheckOasisSettingInput.AllowSpider, v => v.CheckAllowSpider.IsChecked).DisposeWith(d);
                this.Bind(ViewModel, vm => vm.CheckOasisSettingInput.AllowSnake, v => v.CheckAllowSnake.IsChecked).DisposeWith(d);
                this.Bind(ViewModel, vm => vm.CheckOasisSettingInput.AllowBat, v => v.CheckAllowBat.IsChecked).DisposeWith(d);
                this.Bind(ViewModel, vm => vm.CheckOasisSettingInput.AllowWildBoar, v => v.CheckAllowWildBoar.IsChecked).DisposeWith(d);
                this.Bind(ViewModel, vm => vm.CheckOasisSettingInput.AllowWolf, v => v.CheckAllowWolf.IsChecked).DisposeWith(d);
                this.Bind(ViewModel, vm => vm.CheckOasisSettingInput.AllowBear, v => v.CheckAllowBear.IsChecked).DisposeWith(d);
                this.Bind(ViewModel, vm => vm.CheckOasisSettingInput.AllowCrocodile, v => v.CheckAllowCrocodile.IsChecked).DisposeWith(d);
                this.Bind(ViewModel, vm => vm.CheckOasisSettingInput.AllowTiger, v => v.CheckAllowTiger.IsChecked).DisposeWith(d);
                this.Bind(ViewModel, vm => vm.CheckOasisSettingInput.AllowElephant, v => v.CheckAllowElephant.IsChecked).DisposeWith(d);
                this.Bind(ViewModel, vm => vm.FarmOasisSettingInput.AllowRat, v => v.AllowRatOasisCheckBox.IsChecked).DisposeWith(d);
                this.Bind(ViewModel, vm => vm.FarmOasisSettingInput.AllowSpider, v => v.AllowSpiderOasisCheckBox.IsChecked).DisposeWith(d);
                this.Bind(ViewModel, vm => vm.FarmOasisSettingInput.AllowSnake, v => v.AllowSnakeOasisCheckBox.IsChecked).DisposeWith(d);
                this.Bind(ViewModel, vm => vm.FarmOasisSettingInput.AllowBat, v => v.AllowBatOasisCheckBox.IsChecked).DisposeWith(d);
                this.Bind(ViewModel, vm => vm.FarmOasisSettingInput.AllowWildBoar, v => v.AllowWildBoarOasisCheckBox.IsChecked).DisposeWith(d);
                this.Bind(ViewModel, vm => vm.FarmOasisSettingInput.AllowWolf, v => v.AllowWolfOasisCheckBox.IsChecked).DisposeWith(d);
                this.Bind(ViewModel, vm => vm.FarmOasisSettingInput.AllowBear, v => v.AllowBearOasisCheckBox.IsChecked).DisposeWith(d);
                this.Bind(ViewModel, vm => vm.FarmOasisSettingInput.AllowCrocodile, v => v.AllowCrocodileOasisCheckBox.IsChecked).DisposeWith(d);
                this.Bind(ViewModel, vm => vm.FarmOasisSettingInput.AllowTiger, v => v.AllowTigerOasisCheckBox.IsChecked).DisposeWith(d);
                this.Bind(ViewModel, vm => vm.FarmOasisSettingInput.AllowElephant, v => v.AllowElephantOasisCheckBox.IsChecked).DisposeWith(d);
                this.Bind(ViewModel, vm => vm.FarmOasisSettingInput.SafetyFactor, v => v.OasisRaidSafetyFactor.Text).DisposeWith(d);
                this.OneWayBind(ViewModel, vm => vm.FarmOasisSettingInput.LimitAnimal, v => v.LimitAnimal.ViewModel).DisposeWith(d);
                this.Bind(ViewModel, vm => vm.FarmOasisSettingInput.AttackTroopIndex, v => v.OasisAttackTroop.SelectedIndex).DisposeWith(d);
                this.OneWayBind(ViewModel, vm => vm.FarmOasisSettingInput.RaidSteppeRiders, v => v.RaidSteppeRiders.ViewModel).DisposeWith(d);
                this.OneWayBind(ViewModel, vm => vm.FarmOasisSettingInput.RaidMarksmen, v => v.RaidMarksmen.ViewModel).DisposeWith(d);
                this.OneWayBind(ViewModel, vm => vm.FarmOasisSettingInput.RaidMarauders, v => v.RaidMarauders.ViewModel).DisposeWith(d);
                this.OneWayBind(ViewModel, vm => vm.AccountSettingInput.FarmInterval, v => v.FarmInterval.ViewModel).DisposeWith(d);

                this.Bind(ViewModel, vm => vm.ActiveText, v => v.ActiveButton.Content).DisposeWith(d);
            });
        }
    }
}
