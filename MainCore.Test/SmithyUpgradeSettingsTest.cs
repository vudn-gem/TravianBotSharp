using MainCore.Enums;
using MainCore.Infrasturecture.Persistence;
using MainCore.UI.Models.Input;
using MainCore.UI.Models.Validators;
using ReactiveUI.Builder;

namespace MainCore.Test
{
    public sealed class SmithyUpgradeSettingsTest
    {
        [Fact]
        public void DefaultsAndRoundTripPreserveTroopAndTarget()
        {
            RxAppBuilder.CreateReactiveUIBuilder().WithCoreServices().BuildApp();
            var settings = AppDbContext.VillageDefaultSettings.ToDictionary();
            settings[VillageSettingEnums.SmithyUpgradeEnable].ShouldBe(0);
            settings[VillageSettingEnums.SmithyUpgradeTargetLevel].ShouldBe(20);
            settings[VillageSettingEnums.Tribe] = (int)TribeEnums.Huns;
            settings[VillageSettingEnums.SmithyUpgradeEnable] = 1;
            settings[VillageSettingEnums.SmithyUpgradeTroop] = (int)TroopEnums.HunCatapult;
            settings[VillageSettingEnums.SmithyUpgradeTargetLevel] = 12;

            var input = new VillageSettingInput();
            input.Set(settings);
            input.SmithyUpgradeTroop.Get().ShouldBe(TroopEnums.HunCatapult);
            input.SmithyUpgradeTroop.Items.Any(item => item.Troop == TroopEnums.Legionnaire).ShouldBeFalse();
            var saved = input.Get();
            saved[VillageSettingEnums.SmithyUpgradeEnable].ShouldBe(1);
            saved[VillageSettingEnums.SmithyUpgradeTroop].ShouldBe((int)TroopEnums.HunCatapult);
            saved[VillageSettingEnums.SmithyUpgradeTargetLevel].ShouldBe(12);
            new VillageSettingInputValidator().Validate(input).IsValid.ShouldBeTrue();
        }

        [Theory]
        [InlineData(0, TroopEnums.Mercenary)]
        [InlineData(21, TroopEnums.Mercenary)]
        [InlineData(1, TroopEnums.None)]
        public void EnabledUpgradeRequiresValidLevelAndTroop(int level, TroopEnums troop)
        {
            RxAppBuilder.CreateReactiveUIBuilder().WithCoreServices().BuildApp();
            var settings = AppDbContext.VillageDefaultSettings.ToDictionary();
            settings[VillageSettingEnums.Tribe] = (int)TribeEnums.Huns;
            settings[VillageSettingEnums.SmithyUpgradeEnable] = 1;
            settings[VillageSettingEnums.SmithyUpgradeTroop] = (int)troop;
            settings[VillageSettingEnums.SmithyUpgradeTargetLevel] = level;
            var input = new VillageSettingInput();
            input.Set(settings);
            new VillageSettingInputValidator().Validate(input).IsValid.ShouldBeFalse();
        }
    }
}
