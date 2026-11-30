using System.Text.Json;

using MainCore.Infrasturecture.Extensions;

namespace MainCore.UI.ViewModels.Tabs.Villages
{
    public static class FixJobsExtension
    {
        private const int FirstInfrastructureLocation = 19;
        private const int LastInfrastructureLocation = 40;
        private static readonly HashSet<int> ReservedLocations = [26, 39, 40];

        private static readonly Dictionary<ResourcePlanEnums, BuildingEnums[]> FieldTypes = new()
        {
            [ResourcePlanEnums.AllResources] =
                [BuildingEnums.Woodcutter, BuildingEnums.ClayPit, BuildingEnums.IronMine, BuildingEnums.Cropland],
            [ResourcePlanEnums.ExcludeCrop] =
                [BuildingEnums.Woodcutter, BuildingEnums.ClayPit, BuildingEnums.IronMine],
            [ResourcePlanEnums.OnlyCrop] = [BuildingEnums.Cropland],
        };

        public static List<JobDto> FixJobs(this AppDbContext context, VillageId villageId, List<JobDto> jobs)
        {
            var buildings = context.GetLayoutBuildings(villageId);
            var plans = jobs.Where(job => job.Type == JobTypeEnums.NormalBuild)
                .Select(job => JsonSerializer.Deserialize<NormalBuildPlan>(job.Content)
                    ?? throw new JsonException("Building job must contain a plan."))
                .ToList();

            var mapping = MapLocations(buildings, plans);
            var results = new List<JobDto>();
            var planIndex = 0;
            foreach (var job in jobs)
            {
                if (job.Type == JobTypeEnums.NormalBuild)
                {
                    var plan = plans[planIndex++];
                    if (!mapping.TryGetValue((plan.Location, plan.Type), out var destination))
                        continue;
                    plan.Location = destination.Location;
                    plan.Type = destination.Type;
                    if (!IsValidPlan(buildings, plan)) continue;
                    results.Add(new JobDto
                    {
                        Id = job.Id, Position = job.Position, Type = job.Type,
                        Content = JsonSerializer.Serialize(plan),
                    });
                }
                else if (job.Type == JobTypeEnums.ResourceBuild)
                {
                    var plan = JsonSerializer.Deserialize<ResourceBuildPlan>(job.Content)
                        ?? throw new JsonException("Resource job must contain a plan.");
                    if (!FieldTypes.TryGetValue(plan.Plan, out var types))
                        throw new JsonException("Resource job has an unknown plan type.");
                    var fields = buildings.Where(x => types.Contains(x.Type)).ToList();
                    if (fields.All(x => x.Level >= plan.Level)) continue;
                    foreach (var field in fields.Where(x => x.Level < plan.Level))
                        field.JobLevel = plan.Level;
                    results.Add(job);
                }
                else
                {
                    throw new JsonException("Building job has an unknown type.");
                }
            }
            return results;
        }

        private static Dictionary<(int Location, BuildingEnums Type), (int Location, BuildingEnums Type)>
            MapLocations(List<BuildingItem> buildings, List<NormalBuildPlan> plans)
        {
            var mapping = new Dictionary<(int, BuildingEnums), (int, BuildingEnums)>();
            var reserved = new HashSet<int>();
            var keys = plans.Select(x => (x.Location, x.Type)).Distinct().ToList();

            foreach (var key in keys)
            {
                if (key.Type.IsWall())
                {
                    var wall = buildings.Find(x => x.Location == 40 && x.Type.IsWall());
                    if (wall is not null && reserved.Add(wall.Location))
                        mapping[key] = (wall.Location, wall.Type);
                    continue;
                }

                var existing = buildings.Find(x => x.Location == key.Location && x.Type == key.Type);
                if (existing is not null && reserved.Add(existing.Location))
                    mapping[key] = (existing.Location, key.Type);
            }

            foreach (var key in keys)
            {
                if (mapping.ContainsKey(key) || key.Type.IsResourceField() ||
                    key.Type.IsWall() || key.Type.IsMultipleBuilding())
                    continue;
                if (mapping.Keys.Any(mapped => mapped.Item2 == key.Type)) continue;
                var existing = buildings.Find(x => x.Type == key.Type && !reserved.Contains(x.Location));
                if (existing is not null)
                {
                    mapping[key] = (existing.Location, key.Type);
                    reserved.Add(existing.Location);
                }
            }

            foreach (var key in keys)
            {
                if (mapping.ContainsKey(key) || key.Type.IsResourceField() || key.Type.IsWall() ||
                    key.Location < FirstInfrastructureLocation || key.Location > LastInfrastructureLocation)
                    continue;
                if (!key.Type.IsMultipleBuilding() &&
                    (buildings.Any(x => x.Type == key.Type) ||
                     mapping.Keys.Any(mapped => mapped.Item2 == key.Type)))
                    continue;
                var site = buildings.Find(x => x.Location == key.Location && x.Type == BuildingEnums.Site);
                if (site is not null && reserved.Add(site.Location))
                    mapping[key] = (site.Location, key.Type);
            }

            foreach (var key in keys)
            {
                if (mapping.ContainsKey(key)) continue;
                if (key.Type.IsWall() || ReservedLocations.Contains(key.Location)) continue;
                var sourceSlotExists = buildings.Any(x => x.Location == key.Location);
                if (!sourceSlotExists) continue;
                if (key.Type.IsResourceField() != (key.Location < FirstInfrastructureLocation) ||
                    key.Location < 1 || key.Location > LastInfrastructureLocation)
                    continue;
                if (!key.Type.IsResourceField() && !key.Type.IsMultipleBuilding() &&
                    (buildings.Any(x => x.Type == key.Type) ||
                     mapping.Keys.Any(mapped => mapped.Item2 == key.Type)))
                    continue;

                var targetLevel = plans.Where(plan => (plan.Location, plan.Type) == key)
                    .Max(plan => plan.Level);
                var candidates = key.Type.IsResourceField()
                    ? buildings.Where(x => x.Type == key.Type && !reserved.Contains(x.Location) &&
                        x.Level < targetLevel).ToList()
                    : buildings.Where(x => x.Type == BuildingEnums.Site &&
                        x.Location >= FirstInfrastructureLocation && x.Location <= LastInfrastructureLocation &&
                        !ReservedLocations.Contains(x.Location) && !reserved.Contains(x.Location)).ToList();
                if (candidates.Count == 0) continue;
                var selected = candidates[Random.Shared.Next(candidates.Count)];
                mapping[key] = (selected.Location, key.Type);
                reserved.Add(selected.Location);
            }
            return mapping;
        }

        private static bool IsValidPlan(List<BuildingItem> buildings, NormalBuildPlan plan)
        {
            var building = buildings.Find(x => x.Location == plan.Location);
            if (building is null) return false;
            if (building.Type != BuildingEnums.Site)
            {
                if (building.Type != plan.Type || building.Level >= plan.Level) return false;
            }
            else
            {
                building.Type = plan.Type;
            }
            building.JobLevel = plan.Level;
            return true;
        }
    }
}
