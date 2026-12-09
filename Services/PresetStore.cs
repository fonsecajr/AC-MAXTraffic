using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using AceTraffic.Models;

namespace AceTraffic.Services;

public static class PresetStore
{
    private static readonly string ConfigPath = Path.Combine(AppContext.BaseDirectory, "user_profile.json");

    public static IReadOnlyList<TrafficProfile> BuiltInPresets { get; } =
    [
        new TrafficProfile
        {
            Name = "Stock Kunos",
            Subtitle = "Default ACE limits (~20 cap on Medium)",
            StressCars = 0,
            MaxTotalCars = 80,
            MetersPerCar = 50.0,
            MinLocalCars = 0,
            FastSpawnFill = false,
            TightSpawnSpacing = false,
            SpeedMultiplier = 1.0,
            HighwayBoost = 1.0,
            SpawnBoost = true,
            LaneChanges = true,
            TrafficRage = true,
            BodyDynamics = true,
            CenterOnCamera = true,
            SpeedSpread = 0.0,
            FollowDecel = 6.5,
            AwarenessHeadway = 1.5,
            LaneChangeCooldown = 8.0,
            LaneChangeMinAdvantage = 8.0,
            DebugLog = false
        },
        new TrafficProfile
        {
            Name = "Lively Eifel (2.5x)",
            Subtitle = "50 live cars + overtaking speed variety",
            StressCars = 50,
            MaxTotalCars = 80,
            MetersPerCar = 25.0,
            MinLocalCars = 35,
            FastSpawnFill = true,
            SpawnBoost = true,
            LaneChanges = true,
            TrafficRage = true,
            BodyDynamics = true,
            CenterOnCamera = true,
            SpeedSpread = 0.20,
            FollowDecel = 6.5,
            AwarenessHeadway = 1.4,
            LaneChangeCooldown = 5.0,
            LaneChangeMinAdvantage = 6.0,
            DebugLog = true
        },
        new TrafficProfile
        {
            Name = "Rush Hour (4x)",
            Subtitle = "80 live cars, busy multi-lane weaving",
            StressCars = 80,
            MaxTotalCars = 100,
            MetersPerCar = 16.0,
            MinLocalCars = 60,
            FastSpawnFill = true,
            SpawnBoost = true,
            LaneChanges = true,
            TrafficRage = true,
            BodyDynamics = true,
            CenterOnCamera = true,
            SpeedSpread = 0.28,
            FollowDecel = 7.0,
            AwarenessHeadway = 1.3,
            LaneChangeCooldown = 4.0,
            LaneChangeMinAdvantage = 5.0,
            DebugLog = true
        },
        new TrafficProfile
        {
            Name = "Autobahn Jam (5x)",
            Subtitle = "105 live cars, dense fast-flowing traffic",
            StressCars = 105,
            MaxTotalCars = 125,
            MetersPerCar = 12.0,
            MinLocalCars = 90,
            FastSpawnFill = true,
            TightSpawnSpacing = true,
            SpeedMultiplier = 1.25,
            HighwayBoost = 2.5,
            SpawnBoost = true,
            LaneChanges = true,
            TrafficRage = true,
            BodyDynamics = true,
            CenterOnCamera = true,
            SpeedSpread = 0.32,
            FollowDecel = 7.5,
            AwarenessHeadway = 1.2,
            LaneChangeCooldown = 3.5,
            LaneChangeMinAdvantage = 5.0,
            DebugLog = true
        },
        new TrafficProfile
        {
            Name = "Max Engine Cap",
            Subtitle = "125 live cars (ACE 128 awareness slot max)",
            StressCars = 125,
            MaxTotalCars = 125,
            MetersPerCar = 8.0,
            MinLocalCars = 120,
            FastSpawnFill = true,
            SpawnBoost = true,
            LaneChanges = true,
            TrafficRage = true,
            BodyDynamics = true,
            CenterOnCamera = true,
            SpeedSpread = 0.35,
            FollowDecel = 8.0,
            AwarenessHeadway = 1.1,
            LaneChangeCooldown = 3.0,
            LaneChangeMinAdvantage = 4.0,
            DebugLog = true
        }
    ];

    public static TrafficProfile LoadLastOrDefault()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                var loaded = JsonSerializer.Deserialize<TrafficProfile>(File.ReadAllText(ConfigPath));
                if (loaded != null)
                {
                    if (loaded.StressCars > 125) loaded.StressCars = 125;
                    return loaded;
                }
            }
        }
        catch { }

        return Clone(BuiltInPresets[2]); // Default to Rush Hour (80 live cars)
    }

    public static void SaveLast(TrafficProfile profile)
    {
        try
        {
            var json = JsonSerializer.Serialize(profile, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(ConfigPath, json);
        }
        catch { }
    }

    public static TrafficProfile Clone(TrafficProfile p) => new()
    {
        Name = p.Name,
        Subtitle = p.Subtitle,
        StressCars = p.StressCars,
        MaxTotalCars = p.MaxTotalCars,
        MetersPerCar = p.MetersPerCar,
        MinLocalCars = p.MinLocalCars,
        FastSpawnFill = p.FastSpawnFill,
        TightSpawnSpacing = p.TightSpawnSpacing,
        SpeedMultiplier = p.SpeedMultiplier,
        HighwayBoost = p.HighwayBoost,
        SpawnBoost = p.SpawnBoost,
        LaneChanges = p.LaneChanges,
        TrafficRage = p.TrafficRage,
        BodyDynamics = p.BodyDynamics,
        CenterOnCamera = p.CenterOnCamera,
        SpeedSpread = p.SpeedSpread,
        FollowDecel = p.FollowDecel,
        AwarenessHeadway = p.AwarenessHeadway,
        LaneChangeCooldown = p.LaneChangeCooldown,
        LaneChangeMinAdvantage = p.LaneChangeMinAdvantage,
        DebugLog = p.DebugLog
    };
}
