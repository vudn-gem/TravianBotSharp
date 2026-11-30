namespace MainCore.Infrasturecture.Extensions
{
    public static class SaveVillageSettingExtension
    {
        extension(AppDbContext context)
        {
            public void SaveVillageSetting(VillageId villageId, Dictionary<VillageSettingEnums, int> settings)
            {
                if (settings.Count == 0) return;
                foreach (var setting in settings)
                {
                    var trackedSetting = context.VillagesSetting.Local
                        .FirstOrDefault(x => x.VillageId == villageId.Value && x.Setting == setting.Key);
                    if (trackedSetting is not null)
                    {
                        trackedSetting.Value = setting.Value;
                        continue;
                    }

                    context.VillagesSetting
                        .Where(x => x.VillageId == villageId.Value)
                        .Where(x => x.Setting == setting.Key)
                        .ExecuteUpdate(x => x.SetProperty(x => x.Value, setting.Value));
                }
            }
        }
    }
}