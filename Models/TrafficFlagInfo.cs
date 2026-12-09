using System;
using System.Collections.Generic;

namespace AceTraffic.Models;

public enum TrafficFlagType
{
    Unknown,
    Bool,
    Int32,
    Double
}

public sealed class TrafficFlagInfo
{
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public TrafficFlagType Type { get; set; }
    public long CurrentValueRva { get; set; }
    public long DefaultValueRva { get; set; }

    public bool DefaultBool { get; set; }
    public int DefaultInt { get; set; }
    public double DefaultDouble { get; set; }

    public string DefaultDisplay => Type switch
    {
        TrafficFlagType.Bool => DefaultBool ? "true" : "false",
        TrafficFlagType.Int32 => DefaultInt.ToString(),
        TrafficFlagType.Double => DefaultDouble.ToString("0.##"),
        _ => "?"
    };
}

public sealed class ScanResult
{
    public string ExePath { get; set; } = string.Empty;
    public long FileSize { get; set; }
    public DateTime LastWriteUtc { get; set; }
    public long FastSpawnPatchRva { get; set; }      // RVA of `cmove eax, r8d` (41 0F 44 C0) in TrafficManager::Update
    public long CloseSpawnPatchRva { get; set; }     // RVA of `cmove rax, r11` (49 0F 44 C3) to keep 150m min spawn radius
    public long TightSpacingPatchRva { get; set; }   // RVA of `vmovss xmm9, [rbp+0xe0]` (C5 7A 10 8D E0 00 00 00)
    public long Float12Rva { get; set; }             // RVA of 12.0f constant in .rdata
    public long SpeedMulPatchRva { get; set; }       // RVA of `vmulss xmm1, xmm3, [rbp+0xc0]` (Country base speed)
    public long HighwayRatioPatchRva { get; set; }   // RVA of 21-byte multi-lane ratio block (0x17E035B)
    public Dictionary<string, long> SpeedFloatRvas { get; set; } = new(); // "1.25".."3.0" -> .rdata RVA
    public long DespawnTriggerRva { get; set; }      // RVA of `jb` (72 0A) in despawn_radius check
    public long DebugLogLevelPatchRva { get; set; }  // RVA of `mov r8d, 1` (41 B8 01 00 00 00) in DumpDebugLog
    public long SpawnLogLevelPatchRva { get; set; }  // RVA of `mov r8d, 1` (41 B8 01 00 00 00) for Spawning/Failed log
    public Dictionary<string, TrafficFlagInfo> Flags { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class TrafficProfile
{
    public string Name { get; set; } = "Custom";
    public string Subtitle { get; set; } = string.Empty;

    // Core traffic density controls
    public int StressCars { get; set; } = 0;            // 0 = use normal scaling, >0 = force target live cars (max ~125)
    public int MaxTotalCars { get; set; } = 80;         // Global ceiling when StressCars == 0
    public double MetersPerCar { get; set; } = 50.0;    // Lower = denser on local roads
    public int MinLocalCars { get; set; } = 0;          // Floor for local road cap
    public bool FastSpawnFill { get; set; } = true;     // Keep 0.05s spawn rate + 150m min radius until full
    public bool TightSpawnSpacing { get; set; } = true; // 12m min spacing between spawned cars (Traffic Jam mode)
    public double SpeedMultiplier { get; set; } = 1.25;  // Country / secondary road speed (1.0..2.0)
    public double HighwayBoost { get; set; } = 2.0;      // Extra multiplier on multi-lane highways only (1.0..3.0)

    // Behavior & immersion
    public bool SpawnBoost { get; set; } = true;
    public bool LaneChanges { get; set; } = true;
    public bool TrafficRage { get; set; } = true;
    public bool BodyDynamics { get; set; } = true;
    public bool CenterOnCamera { get; set; } = true;
    public double SpeedSpread { get; set; } = 0.0;      // 0..0.4 (e.g. 0.25 = +/-25% speed variety for overtakes)
    public double FollowDecel { get; set; } = 6.5;      // m/s^2
    public double AwarenessHeadway { get; set; } = 1.5; // seconds
    public double LaneChangeCooldown { get; set; } = 8.0;
    public double LaneChangeMinAdvantage { get; set; } = 8.0;
    public bool DebugLog { get; set; } = true;          // Enables live car counter in app
}
