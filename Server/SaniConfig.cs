namespace Sani.Server;

/// <summary>Contents of config.json, also served to the client.</summary>
public record SaniConfig
{
    public MortarSettings Mortar { get; init; } = new();
    public ExplosionSettings Explosion { get; init; } = new();
    public ItemSettings Items { get; init; } = new();
}

public record MortarSettings
{
    /// <summary>Closest point the mortar can hit, in metres (barrel at its steepest).</summary>
    public double MinRange { get; init; } = 40;

    /// <summary>Farthest point the mortar can hit, in metres (barrel at its lowest).</summary>
    public double MaxRange { get; init; } = 800;

    /// <summary>Seconds between two shots.</summary>
    public double ReloadSeconds { get; init; } = 4;

    /// <summary>Seconds it takes to put a round in the barrel, once you press fire. 0 skips it.</summary>
    public double LoadSeconds { get; init; } = 1.5;

    /// <summary>How far rounds land off target, in percent of the range.</summary>
    public double DispersionPercent { get; init; } = 1;

    /// <summary>Speed of A/D, in degrees per second.</summary>
    public double TraverseSpeed { get; init; } = 25;

    /// <summary>Speed of W/S, in degrees per second.</summary>
    public double ElevationSpeed { get; init; } = 8;

    /// <summary>Flight speed: 1 is roughly realistic, 2 halves the time in the air.</summary>
    public double FlightSpeed { get; init; } = 1.5;

    /// <summary>Seconds it takes to set the mortar up.</summary>
    public double SetUpSeconds { get; init; } = 4;

    /// <summary>Seconds it takes to pack the mortar up again.</summary>
    public double PickUpSeconds { get; init; } = 4;

    /// <summary>Seconds it takes to put an ammo crate down.</summary>
    public double CrateSetUpSeconds { get; init; } = 1.6;

    /// <summary>Seconds it takes to pick an ammo crate up.</summary>
    public double CratePickUpSeconds { get; init; } = 1.6;

    /// <summary>How far from the mortar an ammo crate can stand to supply it, in metres.</summary>
    public double CrateRange { get; init; } = 5;

    /// <summary>Seconds a target marked with a rangefinder stays visible.</summary>
    public double MarkSeconds { get; init; } = 60;

    /// <summary>How close to a mortar you have to be to see marked targets, in metres.</summary>
    public double MarkViewRange { get; init; } = 10;

    /// <summary>Fire without using up rounds.</summary>
    public bool UnlimitedRounds { get; init; } = false;

    /// <summary>Refuse to fire when something is in the way of the barrel.</summary>
    public bool SafetyChecks { get; init; } = false;

    /// <summary>Aim on a view of the map from above. Without it there is only the range and direction on the panel.</summary>
    public bool AllowAiming { get; init; } = true;

    /// <summary>Add some light to the view from above, so that players can see the ground at night.</summary>
    public bool LightUpView { get; init; } = false;
}

public record ExplosionSettings
{
    /// <summary>Full damage within this distance, in metres.</summary>
    public double FullDamageRadius { get; init; } = 3.5;

    /// <summary>Damage fades to nothing at this distance, in metres.</summary>
    public double Radius { get; init; } = 18;

    /// <summary>Damage to every body part in the full damage radius.</summary>
    public double Damage { get; init; } = 110;

    public int Fragments { get; init; } = 45;

    /// <summary>Ammo the fragments behave like (the 82 mm shells of the game's own artillery).</summary>
    public string FragmentId { get; init; } = "66ec2aa6daf127599c0c31f1";

    /// <summary>How far away the blast still stuns, in metres.</summary>
    public double ContusionRadius { get; init; } = 28;
}

public record ItemSettings
{
    /// <summary>Trader that sells the mortar and its rounds (Prapor). Empty to not sell them.</summary>
    public string TraderId { get; init; } = "54cb50c76803fa8b248b4571";

    public int TraderLoyaltyLevel { get; init; } = 3;
    public int MortarPriceRoubles { get; init; } = 420000;
    public int RoundPriceRoubles { get; init; } = 38000;
    public double MortarWeight { get; init; } = 15;
    public double RoundWeight { get; init; } = 6;

    /// <summary>Weight of an empty crate.</summary>
    public double CrateWeight { get; init; } = 1;

    /// <summary>How much lighter rounds are while they are in a crate, in percent.</summary>
    public double CrateWeightReduction { get; init; } = 83;

    /// <summary>Buy full crates and sell empty ones on the flea market.</summary>
    public bool CrateOnFleaMarket { get; init; } = true;

    /// <summary>What an empty crate is worth to traders and on the flea market.</summary>
    public int CratePriceRoubles { get; init; } = 15000;

    /// <summary>Chance that there is a crate, in percent, for each of the places in crates.json.</summary>
    public double CrateSpawnChance { get; init; } = 25;
}
