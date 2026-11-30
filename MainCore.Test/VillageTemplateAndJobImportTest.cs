using System.Text.Json;
using MainCore.DTO;
using MainCore.Entities;
using MainCore.Enums;
using MainCore.Infrasturecture.Extensions;
using MainCore.Infrasturecture.Persistence;
using MainCore.Models;
using MainCore.UI.ViewModels.Tabs.Villages;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace MainCore.Test
{
    public sealed class VillageTemplateAndJobImportTest
    {
        [Fact]
        public void AppliesTemplateValuesToNewUnsavedVillageSettings()
        {
            using var connection = new SqliteConnection("Data Source=:memory:");
            connection.Open();
            var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
            using var context = new AppDbContext(options);
            context.Database.EnsureCreated();
            context.Accounts.Add(new Account { Id = 1, Username = "one", Server = "https://example.com" });
            context.AccountsSetting.Add(new AccountSetting
            {
                AccountId = 1,
                Setting = AccountSettingEnums.Tribe,
                Value = (int)TribeEnums.Romans,
            });
            context.Villages.Add(new Village { Id = 10, AccountId = 1, Name = "new village" });
            context.SaveChanges();

            context.FillVillageSettings(new AccountId(1), new VillageId(10));
            var template = new Dictionary<VillageSettingEnums, int>
            {
                [VillageSettingEnums.TrainTroopEnable] = 1,
                [VillageSettingEnums.Tribe] = (int)TribeEnums.Gauls,
            };
            template.Remove(VillageSettingEnums.Tribe);
            context.SaveVillageSetting(new VillageId(10), template);
            context.SaveChanges();

            var settings = context.VillagesSetting
                .Where(x => x.VillageId == 10)
                .ToDictionary(x => x.Setting, x => x.Value);
            settings[VillageSettingEnums.TrainTroopEnable].ShouldBe(1);
            settings[VillageSettingEnums.Tribe].ShouldBe((int)TribeEnums.Romans);
        }

        [Fact]
        public void ImportRemapsResourceFieldJobsByTypeInsteadOfSourceSlot()
        {
            using var connection = new SqliteConnection("Data Source=:memory:");
            connection.Open();
            var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
            using var context = new AppDbContext(options);
            context.Database.EnsureCreated();
            context.Accounts.Add(new Account { Id = 1, Username = "one", Server = "https://example.com" });
            context.Villages.Add(new Village { Id = 10, AccountId = 1, Name = "destination" });
            context.Buildings.AddRange(
                new Building { VillageId = 10, Location = 1, Type = BuildingEnums.Cropland, Level = 1 },
                new Building { VillageId = 10, Location = 2, Type = BuildingEnums.IronMine, Level = 1 });
            context.SaveChanges();

            var jobs = new List<JobDto>
            {
                new()
                {
                    Type = JobTypeEnums.NormalBuild,
                    Content = JsonSerializer.Serialize(new NormalBuildPlan
                    {
                        Location = 1,
                        Type = BuildingEnums.IronMine,
                        Level = 5,
                    }),
                },
            };

            var imported = context.FixJobs(new VillageId(10), jobs);

            imported.Count.ShouldBe(1);
            JsonSerializer.Deserialize<NormalBuildPlan>(imported[0].Content)!.Location.ShouldBe(2);
        }

        [Fact]
        public void RandomImportUsesInfrastructureSlotsAndCanSelectTheLastFreeSlot()
        {
            using var connection = new SqliteConnection("Data Source=:memory:");
            connection.Open();
            var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
            using var context = new AppDbContext(options);
            context.Database.EnsureCreated();
            context.Accounts.Add(new Account { Id = 1, Username = "one", Server = "https://example.com" });
            context.Villages.Add(new Village { Id = 10, AccountId = 1, Name = "destination" });
            context.Buildings.AddRange(
                new Building { VillageId = 10, Location = 1, Type = BuildingEnums.Site },
                new Building { VillageId = 10, Location = 19, Type = BuildingEnums.Barracks },
                new Building { VillageId = 10, Location = 20, Type = BuildingEnums.Site });
            context.SaveChanges();
            var jobs = new List<JobDto>
            {
                new()
                {
                    Type = JobTypeEnums.NormalBuild,
                    Content = JsonSerializer.Serialize(new NormalBuildPlan
                    {
                        Location = 19,
                        Type = BuildingEnums.Academy,
                        Level = 1,
                    }),
                },
            };

            var imported = context.FixJobs(new VillageId(10), jobs);

            imported.Count.ShouldBe(1);
            JsonSerializer.Deserialize<NormalBuildPlan>(imported[0].Content)!.Location.ShouldBe(20);
        }

        [Fact]
        public void MatchesResourcesOneToOneAndPreservesExactSlotsBeforeFallback()
        {
            using var connection = new SqliteConnection("Data Source=:memory:");
            connection.Open();
            var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
            using var context = new AppDbContext(options);
            context.Database.EnsureCreated();
            context.Accounts.Add(new Account { Id = 1, Username = "one", Server = "https://example.com" });
            context.Villages.Add(new Village { Id = 10, AccountId = 1, Name = "destination" });
            context.Buildings.AddRange(
                new Building { VillageId = 10, Location = 1, Type = BuildingEnums.Cropland, Level = 0 },
                new Building { VillageId = 10, Location = 2, Type = BuildingEnums.IronMine, Level = 0 },
                new Building { VillageId = 10, Location = 3, Type = BuildingEnums.IronMine, Level = 0 },
                new Building { VillageId = 10, Location = 4, Type = BuildingEnums.Cropland, Level = 0 });
            context.SaveChanges();

            var jobs = new List<JobDto>
            {
                Job(1, BuildingEnums.IronMine, 1),
                Job(2, BuildingEnums.IronMine, 1),
                Job(1, BuildingEnums.IronMine, 2),
                Job(4, BuildingEnums.IronMine, 1),
            };
            var imported = context.FixJobs(new VillageId(10), jobs);
            var plans = imported.Select(x => JsonSerializer.Deserialize<NormalBuildPlan>(x.Content)!).ToList();

            plans.Select(x => x.Location).ShouldBe(new[] { 3, 2, 3 });
            plans.Select(x => x.Level).ShouldBe(new[] { 1, 1, 2 });
        }

        [Fact]
        public void PreservesInfrastructureSlotsAndReservesThemBeforeRandomFallback()
        {
            using var connection = new SqliteConnection("Data Source=:memory:");
            connection.Open();
            var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
            using var context = new AppDbContext(options);
            context.Database.EnsureCreated();
            context.Accounts.Add(new Account { Id = 1, Username = "one", Server = "https://example.com" });
            context.Villages.Add(new Village { Id = 10, AccountId = 1, Name = "destination" });
            context.Buildings.AddRange(
                new Building { VillageId = 10, Location = 19, Type = BuildingEnums.Barracks },
                new Building { VillageId = 10, Location = 20, Type = BuildingEnums.Site },
                new Building { VillageId = 10, Location = 21, Type = BuildingEnums.Site },
                new Building { VillageId = 10, Location = 22, Type = BuildingEnums.Warehouse, Level = 1 });
            context.SaveChanges();

            var imported = context.FixJobs(new VillageId(10),
            [
                Job(19, BuildingEnums.Academy, 1),
                Job(20, BuildingEnums.Marketplace, 1),
                Job(22, BuildingEnums.Warehouse, 2),
                Job(19, BuildingEnums.Academy, 2),
            ]);
            var plans = imported.Select(x => JsonSerializer.Deserialize<NormalBuildPlan>(x.Content)!).ToList();

            plans.Select(x => x.Location).ShouldBe(new[] { 21, 20, 22, 21 });
        }

        [Fact]
        public void AlreadyCompletedMappedResourceIsNotRedirectedToAnotherField()
        {
            using var connection = new SqliteConnection("Data Source=:memory:");
            connection.Open();
            var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
            using var context = new AppDbContext(options);
            context.Database.EnsureCreated();
            context.Accounts.Add(new Account { Id = 1, Username = "one", Server = "https://example.com" });
            context.Villages.Add(new Village { Id = 10, AccountId = 1, Name = "destination" });
            context.Buildings.AddRange(
                new Building { VillageId = 10, Location = 1, Type = BuildingEnums.IronMine, Level = 5 },
                new Building { VillageId = 10, Location = 2, Type = BuildingEnums.IronMine, Level = 0 });
            context.SaveChanges();

            context.FixJobs(new VillageId(10), [Job(1, BuildingEnums.IronMine, 3)]).ShouldBeEmpty();
        }

        [Fact]
        public void PreservesDistinctWarehousesAndDoesNotDuplicateUniqueBuildings()
        {
            using var connection = new SqliteConnection("Data Source=:memory:");
            connection.Open();
            var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
            using var context = new AppDbContext(options);
            context.Database.EnsureCreated();
            context.Accounts.Add(new Account { Id = 1, Username = "one", Server = "https://example.com" });
            context.Villages.Add(new Village { Id = 10, AccountId = 1, Name = "destination" });
            context.Buildings.AddRange(
                new Building { VillageId = 10, Location = 19, Type = BuildingEnums.Warehouse, Level = 1 },
                new Building { VillageId = 10, Location = 20, Type = BuildingEnums.Warehouse, Level = 2 },
                new Building { VillageId = 10, Location = 21, Type = BuildingEnums.Site },
                new Building { VillageId = 10, Location = 22, Type = BuildingEnums.Site });
            context.SaveChanges();

            var imported = context.FixJobs(new VillageId(10),
            [
                Job(19, BuildingEnums.Warehouse, 3),
                Job(20, BuildingEnums.Warehouse, 4),
                Job(21, BuildingEnums.Academy, 1),
                Job(22, BuildingEnums.Academy, 1),
            ]);

            imported.Select(x => JsonSerializer.Deserialize<NormalBuildPlan>(x.Content)!.Location)
                .ShouldBe(new[] { 19, 20, 21 });
        }

        private static JobDto Job(int location, BuildingEnums type, int level) => new()
        {
            Type = JobTypeEnums.NormalBuild,
            Content = JsonSerializer.Serialize(new NormalBuildPlan { Location = location, Type = type, Level = level }),
        };
    }
}
