namespace MainCore.UI.ViewModels.Tabs.Villages
{
    public static class VillageSettingViewModelExtension
    {
        public static void TriggerTask(this AppDbContext context, TaskManager taskManager, AccountId accountId, VillageId villageId, Dictionary<VillageSettingEnums, int> settings)
        {
            if (settings.Keys.Any(key => key is VillageSettingEnums.CelebrationEnable or
                VillageSettingEnums.CelebrationGreat or VillageSettingEnums.CelebrationUseHeroResources or
                VillageSettingEnums.CelebrationQueueTwoGreat))
            {
                var task = new CelebrationTask.Task(accountId, villageId);
                if (!task.CanStart(context))
                    taskManager.Remove<CelebrationTask.Task>(accountId, villageId);
                else if (!taskManager.IsExist<CelebrationTask.Task>(accountId, villageId))
                    taskManager.Add(task);
            }

            if (settings.Keys.Any(key => key is VillageSettingEnums.SmithyUpgradeEnable or
                VillageSettingEnums.SmithyUpgradeTroop or VillageSettingEnums.SmithyUpgradeTargetLevel or
                VillageSettingEnums.UseHeroResourceForBuilding))
            {
                var task = new SmithyUpgradeTask.Task(accountId, villageId);
                if (task.CanStart(context))
                {
                    taskManager.AddOrUpdate(task);
                }
                else taskManager.Remove<SmithyUpgradeTask.Task>(accountId, villageId);
            }

            if (settings.Keys.Any(key => key is VillageSettingEnums.EvasionEnable or
                VillageSettingEnums.EvasionTrainTroop or VillageSettingEnums.EvasionResourceVillage or
                VillageSettingEnums.EvasionTroopEnable or VillageSettingEnums.EvasionX or
                VillageSettingEnums.EvasionY or VillageSettingEnums.EvasionLeadSeconds))
            {
                taskManager.RemoveEvasion(accountId, villageId);
                if (new CheckIncomingTroopsTask.Task(accountId).CanStart(context))
                    taskManager.EnsureIncomingScan(accountId);
                else taskManager.Remove<CheckIncomingTroopsTask.Task>(accountId);
                taskManager.UpdateScheduledMonitoring(accountId, context);
            }

            if (settings.ContainsKey(VillageSettingEnums.CompleteImmediately))
            {
                if (settings[VillageSettingEnums.CompleteImmediately] == 1)
                {
                    var task = new InstantUpgradeTask.Task(accountId, villageId);
                    if (task.CanStart(context) && !taskManager.IsExist<InstantUpgradeTask.Task>(accountId, villageId))
                    {
                        taskManager.Add(task);
                    }
                }
                else
                {
                    taskManager.Remove<InstantUpgradeTask.Task>(accountId, villageId);
                }
            }

            if (settings.ContainsKey(VillageSettingEnums.TrainTroopEnable))
            {
                if (settings[VillageSettingEnums.TrainTroopEnable] == 1)
                {
                    var task = new TrainTroopTask.Task(accountId, villageId);
                    if (task.CanStart(context) && !taskManager.IsExist<TrainTroopTask.Task>(accountId, villageId))
                    {
                        taskManager.Add(task);
                    }
                }
                else
                {
                    taskManager.Remove<TrainTroopTask.Task>(accountId, villageId);
                }
            }

            if (settings.ContainsKey(VillageSettingEnums.AutoNPCEnable))
            {
                if (settings[VillageSettingEnums.AutoNPCEnable] == 1)
                {
                    var task = new NpcTask.Task(accountId, villageId);
                    if (task.CanStart(context) && !taskManager.IsExist<NpcTask.Task>(accountId, villageId))
                    {
                        taskManager.Add(task);
                    }
                }
                else
                {
                    taskManager.Remove<NpcTask.Task>(accountId, villageId);
                }
            }

            if (settings.ContainsKey(VillageSettingEnums.AutoRefreshEnable))
            {
                if (settings[VillageSettingEnums.AutoRefreshEnable] == 1)
                {
                    var task = new UpdateVillageTask.Task(accountId, villageId);
                    if (task.CanStart(context) && !taskManager.IsExist<UpdateVillageTask.Task>(accountId, villageId))
                    {
                        taskManager.Add(task);
                    }
                }
                else
                {
                    taskManager.Remove<UpdateVillageTask.Task>(accountId, villageId);
                }
            }

            if (settings.ContainsKey(VillageSettingEnums.AutoClaimQuestEnable))
            {
                if (settings[VillageSettingEnums.AutoClaimQuestEnable] == 1)
                {
                    var task = new ClaimVillageQuestTask.Task(accountId, villageId);
                    if (task.CanStart(context) && !taskManager.IsExist<ClaimVillageQuestTask.Task>(accountId, villageId))
                    {
                        taskManager.Add(task);
                    }
                }
                else
                {
                    taskManager.Remove<ClaimVillageQuestTask.Task>(accountId, villageId);
                }
            }
        }
    }
}