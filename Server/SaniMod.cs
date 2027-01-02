using System.Reflection;
using System.Text.Json;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Helpers.Server;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Spt.Config;
using SPTarkov.Server.Core.Models.Spt.Mod;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Services.Modding.Custom;
using SPTarkov.Server.Core.Utils;

namespace Sani.Server;

public record ModMetadata : IModMetadata
{
    public string ModGuid { get; init; } = "com.hazeofdream.sani";
    public string Name { get; init; } = "2B11 Sani";
    public string Author { get; init; } = "Haze_of_dream";
    public List<string>? Contributors { get; init; }
    public SemanticVersioning.Version Version { get; init; } = new("1.0.3");
    public SemanticVersioning.Range SptVersion { get; init; } = new("~5.0.0");
    public List<string>? Incompatibilities { get; init; }
    public Dictionary<string, SemanticVersioning.Range>? ModDependencies { get; init; }
    public string? Url { get; init; }
    public bool HasPrepatcher { get; init; } = false;
    public string License { get; init; } = "MIT";
}

[Injectable(InjectionType.Singleton)]
public class SaniConfigStore
{
    public SaniConfig Config { get; set; } = new();
}

[Injectable(TypePriority = OnLoadOrder.Preload + 20)]
public class SaniMod(
    CustomItemService customItemService,
    TemplateTable templateTable,
    TradersTable tradersTable,
    PmcConfig pmcConfig,
    ItemConfig itemConfig,
    ModHelper modHelper,
    SaniConfigStore store,
    ISptLogger<SaniMod> logger) : IOnLoad
{
    // The client uses the same ids for the items.
    private static readonly MongoId Mortar = new("6770d2b11a5a4e1f3c7b0a01");
    public static readonly MongoId Round = new("6770d2b11a5a4e1f3c7b0a02");
    public static readonly MongoId Crate = new("6770d2b11a5a4e1f3c7b0a03");
    private const string CrateGridId = "6770d2b11a5a4e1f3c7b0a04";
    public const string CrateGrid = "main";
    public const int RoundsPerCrate = 4;
    private static readonly MongoId MortarOffer = new("6770d2b11a5a4e1f3c7b0a11");
    private static readonly MongoId RoundOffer = new("6770d2b11a5a4e1f3c7b0a12");

    private static readonly MongoId Shell30Mm = new("5d0379a886f77420407aa271");
    private static readonly MongoId OtherBarter = new("590c745b86f7743cc433c5f2");
    private static readonly MongoId AmmoCase = new("5aafbde786f774389d0cbc0f");
    private static readonly MongoId SimpleContainer = new("5795f317245977243854e041");
    private static readonly MongoId Roubles = new("5449016a4bdc2d6f028b456f");
    private static readonly MongoId DefaultInventory = new("55d7217a4bdc2d86028b456d");
    private const string SpecialEquipmentHandbook = "5b47574386f77428ca22b345";
    private const string ContainerHandbook = "5b5f6fa186f77409407a7eb7";

    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        store.Config = LoadConfig();
        var items = store.Config.Items;

        AddItem(Mortar, "item_sani_mortar_2b11", "sani/mortar_2b11.bundle", 5, 4, items.MortarWeight, "container_metal",
            items.MortarPriceRoubles, MortarOffer, new LocaleDetails
            {
                Name = "2B11 \"Sani\" 120mm mortar",
                ShortName = "2B11",
                Description = "A Soviet 120mm mortar. Carry it on your sling or back and take it in your hands like a weapon, " +
                              "or choose Deploy in its menu, then pick a spot with open sky. Man it to turn the barrel with " +
                              "A/D and raise or lower it with W/S, or right-click to aim on a view of the area from above. " +
                              "It fires 120mm OF-843B rounds from your gear and from ammo crates you put down next to it."
            });
        AddItem(Round, "item_sani_round_120mm", "sani/round_120mm.bundle", 1, 3, items.RoundWeight, "ammo_launcher",
            items.RoundPriceRoubles, RoundOffer, new LocaleDetails
            {
                Name = "120mm OF-843B mortar round",
                ShortName = "OF-843B",
                Description = "A high-explosive fragmentation round for 120mm mortars such as the 2B11 \"Sani\"."
            });
        AddCrate(items);
        AllowInWeaponSlots();

        return Task.CompletedTask;
    }

    private void AddCrate(ItemSettings settings)
    {
        var price = Math.Max(1, settings.CratePriceRoubles);
        var isCreated = Create(new NewItemFromCloneDetails
        {
            ItemTplToClone = AmmoCase,
            ParentId = SimpleContainer,
            NewId = Crate,
            NewItemName = "item_sani_crate_120mm",
            OverrideProperties = new TemplateItemProperties
            {
                Width = 4,
                Height = 3,
                Weight = Math.Max(0, settings.CrateWeight),
                ItemSound = "container_case",
                Prefab = new Prefab { Path = "sani/crate_120mm.bundle", Rcid = "" },
                BackgroundColor = "blue",
                ExaminedByDefault = true,
                DiscardLimit = -1,
                CanSellOnRagfair = settings.CrateOnFleaMarket,
                Grids =
                [
                    new Grid
                    {
                        Name = CrateGrid,
                        Id = CrateGridId,
                        Parent = Crate,
                        Prototype = "55d329c24bdc2d892f8b4567",
                        Properties = new GridProperties
                        {
                            Filters = [new GridFilter { Filter = [Round], ExcludedFilter = [] }],
                            CellsH = RoundsPerCrate,
                            CellsV = 3,
                            MinCount = 0,
                            MaxCount = 0,
                            MaxWeight = 0,
                            IsSortingTable = false,
                        },
                    }
                ],
            },
            Locales = new Dictionary<string, LocaleDetails>
            {
                ["en"] = new LocaleDetails
                {
                    Name = "Crate of 120mm OF-843B mortar rounds",
                    ShortName = "120mm crate",
                    Description = "A wooden crate for four 120mm mortar rounds. Choose Deploy in its menu to put it down near a " +
                                  "2B11 \"Sani\": it opens, and whoever is on the mortar loads from it."
                }
            },
            HandbookParentId = ContainerHandbook,
            HandbookPriceRoubles = price,
            AddToHandbook = true,
            AddToFleaPriceDb = settings.CrateOnFleaMarket,
            FleaPriceRoubles = price,
        });

        if (isCreated && settings.CrateOnFleaMarket)
        {
            new FullCratePatch().Enable();
        }
    }

    private void AllowInWeaponSlots()
    {
        foreach (var slot in templateTable.Items[DefaultInventory].Properties?.Slots ?? [])
        {
            if (slot.Name is "FirstPrimaryWeapon" or "SecondPrimaryWeapon")
            {
                slot.Properties?.Filters?.FirstOrDefault()?.Filter?.Add(Mortar);
            }
        }
    }

    // config.json is written on first start rather than shipped, so updates keep the user's settings.
    private SaniConfig LoadConfig()
    {
        var folder = modHelper.GetAbsolutePathToModFolder(Assembly.GetExecutingAssembly());
        var path = System.IO.Path.Combine(folder, "config.json");
        try
        {
            if (File.Exists(path))
            {
                var config = modHelper.GetJsonDataFromFile<SaniConfig>(folder, "config.json") ?? new SaniConfig();
                Save(config, path);
                return Clamp(config);
            }

            Save(new SaniConfig(), path);
        }
        catch (Exception ex)
        {
            logger.Warning($"[2B11 Sani] Could not read config.json, using defaults: {ex.Message}");
        }

        return new SaniConfig();
    }

    // Also adds settings that are new in this version to an existing file.
    private static void Save(SaniConfig config, string path)
    {
        var json = JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true });
        if (!File.Exists(path) || File.ReadAllText(path) != json)
        {
            File.WriteAllText(path, json);
        }
    }

    private static SaniConfig Clamp(SaniConfig config)
    {
        var (mortar, explosion) = (config.Mortar, config.Explosion);
        var minRange = Math.Clamp(mortar.MinRange, 15, 500);
        var fullDamage = Math.Clamp(explosion.FullDamageRadius, 0, 50);
        return config with
        {
            Mortar = mortar with
            {
                MinRange = minRange,
                MaxRange = Math.Clamp(mortar.MaxRange, minRange + 50, 3000),
                ReloadSeconds = Math.Clamp(mortar.ReloadSeconds, 0.5, 120),
                LoadSeconds = Math.Clamp(mortar.LoadSeconds, 0, 10),
                DispersionPercent = Math.Clamp(mortar.DispersionPercent, 0, 20),
                TraverseSpeed = Math.Clamp(mortar.TraverseSpeed, 1, 180),
                ElevationSpeed = Math.Clamp(mortar.ElevationSpeed, 1, 90),
                FlightSpeed = Math.Clamp(mortar.FlightSpeed, 0.25, 10),
                SetUpSeconds = Math.Clamp(mortar.SetUpSeconds, 0.5, 120),
                PickUpSeconds = Math.Clamp(mortar.PickUpSeconds, 0.5, 120),
                CrateSetUpSeconds = Math.Clamp(mortar.CrateSetUpSeconds, 0.5, 120),
                CratePickUpSeconds = Math.Clamp(mortar.CratePickUpSeconds, 0.5, 120),
                CrateRange = Math.Clamp(mortar.CrateRange, 2.5, 25),
                MarkSeconds = Math.Clamp(mortar.MarkSeconds, 5, 600),
                MarkViewRange = Math.Clamp(mortar.MarkViewRange, 2, 100),
            },
            Explosion = explosion with
            {
                FullDamageRadius = fullDamage,
                Radius = Math.Clamp(explosion.Radius, fullDamage + 0.5, 150),
                Damage = Math.Clamp(explosion.Damage, 0, 5000),
                Fragments = Math.Clamp(explosion.Fragments, 0, 300),
                ContusionRadius = Math.Clamp(explosion.ContusionRadius, 0, 200),
            },
            Items = config.Items with
            {
                CrateWeightReduction = Math.Clamp(config.Items.CrateWeightReduction, 0, 100),
                CrateSpawnChance = Math.Clamp(config.Items.CrateSpawnChance, 0, 100),
            },
        };
    }

    private void AddItem(MongoId id, string name, string bundle, int width, int height, double weight, string sound,
        int price, MongoId offer, LocaleDetails text)
    {
        price = Math.Max(1, price);
        var isCreated = Create(new NewItemFromCloneDetails
        {
            ItemTplToClone = Shell30Mm,
            // The game puts a SPEC tag on everything under special equipment.
            ParentId = OtherBarter,
            NewId = id,
            NewItemName = name,
            OverrideProperties = new TemplateItemProperties
            {
                Width = width,
                Height = height,
                Weight = Math.Max(0, weight),
                ItemSound = sound,
                Prefab = new Prefab { Path = bundle, Rcid = "" },
                BackgroundColor = "blue",
                ExaminedByDefault = true,
                DiscardLimit = -1,
                InsuranceDisabled = true,
            },
            Locales = new Dictionary<string, LocaleDetails> { ["en"] = text },
            HandbookParentId = SpecialEquipmentHandbook,
            HandbookPriceRoubles = price,
            AddToHandbook = true,
            AddToFleaPriceDb = true,
            FleaPriceRoubles = price,
        });

        if (isCreated)
        {
            AddToTrader(id, offer, price);
        }
    }

    private bool Create(NewItemFromCloneDetails details)
    {
        var result = customItemService.CreateItemFromClone(details);
        if (!result.Success)
        {
            logger.Error($"[2B11 Sani] Could not create {details.NewItemName}: {string.Join("; ", result.Errors ?? [])}");
            return false;
        }

        pmcConfig.GlobalLootBlacklist.Add(details.NewId);
        // Random quests would hand them out.
        itemConfig.RewardItemBlacklist.Add(details.NewId);
        return true;
    }

    private void AddToTrader(MongoId item, MongoId offer, int price)
    {
        var settings = store.Config.Items;
        if (string.IsNullOrWhiteSpace(settings.TraderId))
        {
            return;
        }

        if (!MongoId.IsValidMongoId(settings.TraderId) ||
            !tradersTable.TryGetValue(new MongoId(settings.TraderId), out var trader) || trader.Assort is not { } assort)
        {
            logger.Warning($"[2B11 Sani] Trader {settings.TraderId} not found, {item} will not be sold");
            return;
        }

        assort.Items ??= [];
        assort.BarterScheme ??= new();
        assort.LoyalLevelItems ??= new();
        assort.Items.Add(new Item
        {
            Id = offer,
            Template = item,
            ParentId = "hideout",
            SlotId = "hideout",
            Upd = new Upd { UnlimitedCount = true, StackObjectsCount = 9999999 },
        });
        assort.BarterScheme[offer] = [[new BarterScheme { Count = price, Template = Roubles }]];
        assort.LoyalLevelItems[offer] = Math.Clamp(settings.TraderLoyaltyLevel, 1, 4);
    }
}

[Injectable]
public class SaniRouter(JsonUtil jsonUtil, SaniConfigStore store) : StaticRouter(jsonUtil,
[
    new RouteAction<EmptyRequestData>("/sani/config",
        (_, _, _, _, _) => new ValueTask<string>(jsonUtil.Serialize(store.Config, false) ?? "{}"))
]);
