using System.Reflection;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Generators.Ragfair;
using SPTarkov.Server.Core.Helpers.Server;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Spt.Tables;

namespace Sani.Server;

/// <summary>A place where a crate can lie: metres, and degrees around each axis.</summary>
public record CrateSpot
{
    public string Place { get; init; } = "";
    public float[] Position { get; init; } = [];
    public float[] Rotation { get; init; } = [];
}

/// <summary>Puts full crates at the checkpoints and bases listed in crates.json.</summary>
[Injectable(TypePriority = OnLoadOrder.Preload + 21)]
public class CrateLoot(
    LocationTable locationTable,
    ModHelper modHelper,
    SaniConfigStore store,
    ISptLogger<CrateLoot> logger) : IOnLoad
{
    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        var chance = store.Config.Items.CrateSpawnChance / 100;
        if (chance <= 0)
        {
            return Task.CompletedTask;
        }

        Dictionary<string, List<CrateSpot>> maps;
        try
        {
            var folder = modHelper.GetAbsolutePathToModFolder(Assembly.GetExecutingAssembly());
            maps = modHelper.GetJsonDataFromFile<Dictionary<string, List<CrateSpot>>>(folder, "crates.json") ?? [];
        }
        catch (Exception ex)
        {
            logger.Error($"[2B11 Sani] Could not read crates.json, no crates will spawn: {ex.Message}");
            return Task.CompletedTask;
        }

        foreach (var (map, spots) in maps)
        {
            if (locationTable.GetLocation(map)?.LooseLoot is not { } looseLoot)
            {
                logger.Warning($"[2B11 Sani] Map {map} not found, no crates will spawn there");
                continue;
            }

            // The server changes what it picks, so every raid gets new ones.
            looseLoot.AddTransformer(loot =>
            {
                if (loot != null)
                {
                    loot.Spawnpoints = [.. loot.Spawnpoints ?? [], .. spots.Select((spot, i) => CreateSpawnpoint($"sani_crate_{map}_{i}", spot, chance))];
                }

                return loot;
            });
        }

        return Task.CompletedTask;
    }

    // "Always" points are drawn one by one by their own chance, on top of the map's usual loot.
    private static Spawnpoint CreateSpawnpoint(string id, CrateSpot spot, double chance)
    {
        var items = CreateCrate(id);
        return new Spawnpoint
        {
            LocationId = id,
            Probability = chance,
            Template = new SpawnpointTemplate
            {
                Id = id,
                IsContainer = false,
                UseGravity = false,
                RandomRotation = false,
                Position = ToVector(spot.Position),
                Rotation = ToVector(spot.Rotation),
                IsAlwaysSpawn = true,
                IsGroupPosition = false,
                GroupPositions = [],
                Root = items[0].Id,
                Items = items,
            },
            ItemDistribution = [new LooseLootItemDistribution { ComposedKey = new ComposedKey { Key = id }, RelativeProbability = 1 }],
        };
    }

    private static List<SptLootItem> CreateCrate(string key)
    {
        var crate = new SptLootItem
        {
            Id = new MongoId(), Template = SaniMod.Crate, ComposedKey = key, Upd = new Upd { StackObjectsCount = 1 }
        };
        return
        [
            crate,
            .. Enumerable.Range(0, SaniMod.RoundsPerCrate).Select(i => new SptLootItem
            {
                Id = new MongoId(),
                Template = SaniMod.Round,
                ParentId = crate.Id,
                SlotId = SaniMod.CrateGrid,
                Location = new ItemLocationOrIndex(new ItemLocation { X = i, Y = 0 }),
                Upd = new Upd { StackObjectsCount = 1 },
            })
        ];
    }

    private static Vector3 ToVector(float[] values) => new() { X = values[0], Y = values[1], Z = values[2] };
}

/// <summary>Fills the crates on the flea market; the server only offers empty containers.</summary>
public class FullCratePatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod() =>
        typeof(RagfairAssortGenerator).GetMethod(nameof(RagfairAssortGenerator.GenerateRagfairAssortItems))!;

    [PatchPostfix]
    public static void Postfix(IEnumerable<List<Item>> __result)
    {
        foreach (var offer in __result.Where(items => items.Count == 1 && items[0].Template == SaniMod.Crate))
        {
            offer.AddRange(Enumerable.Range(0, SaniMod.RoundsPerCrate).Select(i => new Item
            {
                Id = new MongoId(),
                Template = SaniMod.Round,
                ParentId = offer[0].Id,
                SlotId = SaniMod.CrateGrid,
                Location = new ItemLocationOrIndex(new ItemLocation { X = i, Y = 0 }),
                Upd = new Upd { StackObjectsCount = 1 },
            }).ToList());
        }
    }
}
