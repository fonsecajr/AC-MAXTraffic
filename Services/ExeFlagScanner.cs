using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AceTraffic.Models;

namespace AceTraffic.Services;

public sealed class ExeFlagScanner
{
    private readonly record struct PeSection(string Name, uint VirtualAddress, uint VirtualSize, uint RawAddress, uint RawSize);

    private static readonly string CachePath = Path.Combine(
        AppContext.BaseDirectory,
        "flag_cache.json");

    public static string? AutoDetectAceExePath()
    {
        // 1. Check recent ACE logs in Saved Games\ACE\Logs
        try
        {
            var savedGames = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "Saved Games", "ACE", "Logs");
            if (Directory.Exists(savedGames))
            {
                var latestLog = Directory.GetFiles(savedGames, "log-*.txt")
                    .OrderByDescending(File.GetLastWriteTimeUtc)
                    .FirstOrDefault();
                if (latestLog != null)
                {
                    foreach (var line in File.ReadLines(latestLog).Take(40))
                    {
                        var match = Regex.Match(line, @"Module:\s+(.+?AssettoCorsaEVO\.exe)", RegexOptions.IgnoreCase);
                        if (match.Success)
                        {
                            var candidate = match.Groups[1].Value.Trim();
                            if (File.Exists(candidate))
                                return candidate;
                        }
                    }
                }
            }
        }
        catch { }

        // 2. Check Steam libraryfolders.vdf
        try
        {
            string[] steamRoots =
            [
                @"C:\Program Files (x86)\Steam",
                @"C:\Program Files\Steam"
            ];
            foreach (var steamRoot in steamRoots)
            {
                var direct = Path.Combine(steamRoot, "steamapps", "common", "Assetto Corsa EVO", "AssettoCorsaEVO.exe");
                if (File.Exists(direct))
                    return direct;

                var vdf = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
                if (File.Exists(vdf))
                {
                    var text = File.ReadAllText(vdf);
                    foreach (Match m in Regex.Matches(text, "\"path\"\\s+\"([^\"]+)\""))
                    {
                        var libPath = m.Groups[1].Value.Replace("\\\\", "\\");
                        var exe = Path.Combine(libPath, "steamapps", "common", "Assetto Corsa EVO", "AssettoCorsaEVO.exe");
                        if (File.Exists(exe))
                            return exe;
                    }
                }
            }
        }
        catch { }

        return null;
    }

    public static ScanResult Scan(string exePath, bool forceRescan = false)
    {
        if (!File.Exists(exePath))
            throw new FileNotFoundException("AssettoCorsaEVO.exe not found.", exePath);

        var fi = new FileInfo(exePath);

        if (!forceRescan && File.Exists(CachePath))
        {
            try
            {
                var cached = JsonSerializer.Deserialize<ScanResult>(File.ReadAllText(CachePath));
                if (cached != null &&
                    string.Equals(cached.ExePath, exePath, StringComparison.OrdinalIgnoreCase) &&
                    cached.FileSize == fi.Length &&
                    cached.LastWriteUtc == fi.LastWriteTimeUtc &&
                    cached.Flags.Count >= 10 &&
                    cached.FastSpawnPatchRva > 0 &&
                    cached.CloseSpawnPatchRva > 0 &&
                    cached.TightSpacingPatchRva > 0 &&
                    cached.Float12Rva > 0 &&
                    cached.SpeedMulPatchRva > 0 &&
                    cached.HighwayRatioPatchRva > 0 &&
                    cached.SpeedFloatRvas.Count >= 6 &&
                    cached.DespawnTriggerRva > 0 &&
                    cached.DebugLogLevelPatchRva > 0)
                {
                    return cached;
                }
            }
            catch { }
        }

        byte[] exe = File.ReadAllBytes(exePath);
        var (imageBase, sections) = ParsePeHeaders(exe);

        PeSection textSec = sections.First(s => s.Name == ".text");
        PeSection rdataSec = sections.First(s => s.Name == ".rdata");

        // Locate "ksPlatformCore\TrafficManager.cpp" in .rdata
        byte[] needle = Encoding.ASCII.GetBytes(@"ksPlatformCore\TrafficManager.cpp");
        int needleIdx = IndexOf(exe, needle, (int)rdataSec.RawAddress, (int)rdataSec.RawSize);
        if (needleIdx < 0)
            throw new InvalidOperationException("Could not find TrafficManager.cpp in AssettoCorsaEVO.exe.");

        // Walk back to start of null-terminated string (e.g., D:\TeamCity\acevo_source\ksPlatformCore\TrafficManager.cpp)
        int strStart = needleIdx;
        while (strStart > (int)rdataSec.RawAddress && exe[strStart - 1] != 0)
            strStart--;

        ulong trafficFileVa = RawToVa((uint)strStart, imageBase, sections);

        // Scan .text for `4C 8D 0D <disp32>` (lea r9, [rip + disp32]) pointing to trafficFileVa.
        // Each ABSL_FLAG static initializer follows:
        //   +00: 48 83 EC 38           sub rsp, 38h
        //   +04: 48 8D 05 <disp32>     lea rax, [def_val]
        //   +0B: 48 89 44 24 28        mov [rsp+28h], rax
        //   +10: 4C 8D 0D <disp32>     lea r9, [file_str]
        //   +17: 48 8D 05 <disp32>     lea rax, [cur_val]
        //   +1E: 4C 8D 05 <disp32>     lea r8, [help_str]
        //   +25: 48 89 44 24 20        mov [rsp+20h], rax
        //   +2A: 48 8D 15 <disp32>     lea rdx, [name_str]
        //   +31: 48 8D 0D <disp32>     lea rcx, [flag_obj]
        //   +38: E8 <disp32>           call FlagCtor
        var rawEntries = new List<(string Name, string Help, ulong CurVa, ulong DefVa, ulong CtorVa)>();

        int textStart = (int)textSec.RawAddress;
        int textEnd = textStart + (int)textSec.RawSize - 0x40;

        for (int i = textStart + 0x10; i < textEnd; i++)
        {
            if (exe[i] != 0x4C || exe[i + 1] != 0x8D || exe[i + 2] != 0x0D)
                continue;

            int disp = BinaryPrimitives.ReadInt32LittleEndian(exe.AsSpan(i + 3, 4));
            ulong insnVa = imageBase + textSec.VirtualAddress + (uint)(i - textStart);
            ulong targetVa = (ulong)((long)(insnVa + 7) + disp);

            if (targetVa != trafficFileVa)
                continue;

            int fnStart = i - 0x10;
            if (exe[fnStart] != 0x48 || exe[fnStart + 1] != 0x83 || exe[fnStart + 2] != 0xEC || exe[fnStart + 3] != 0x38)
                continue;
            if (exe[fnStart + 0x04] != 0x48 || exe[fnStart + 0x05] != 0x8D || exe[fnStart + 0x06] != 0x05)
                continue;
            if (exe[fnStart + 0x17] != 0x48 || exe[fnStart + 0x18] != 0x8D || exe[fnStart + 0x19] != 0x05)
                continue;
            if (exe[fnStart + 0x1E] != 0x4C || exe[fnStart + 0x1F] != 0x8D || exe[fnStart + 0x20] != 0x05)
                continue;
            if (exe[fnStart + 0x2A] != 0x48 || exe[fnStart + 0x2B] != 0x8D || exe[fnStart + 0x2C] != 0x15)
                continue;
            if (exe[fnStart + 0x38] != 0xE8)
                continue;

            ulong fnVa = imageBase + textSec.VirtualAddress + (uint)(fnStart - textStart);

            ulong defVa = ResolveRip(fnVa + 0x04, 7, exe, fnStart + 0x07);
            ulong curVa = ResolveRip(fnVa + 0x17, 7, exe, fnStart + 0x1A);
            ulong helpVa = ResolveRip(fnVa + 0x1E, 7, exe, fnStart + 0x21);
            ulong nameVa = ResolveRip(fnVa + 0x2A, 7, exe, fnStart + 0x2D);
            ulong ctorVa = ResolveRip(fnVa + 0x38, 5, exe, fnStart + 0x39);

            string name = ReadCString(exe, nameVa, imageBase, sections);
            string help = ReadCString(exe, helpVa, imageBase, sections);

            if (name.StartsWith("traffic_", StringComparison.OrdinalIgnoreCase))
            {
                rawEntries.Add((name, help, curVa, defVa, ctorVa));
            }
        }

        // Dynamically infer ctor -> TrafficFlagType from well-known anchor flags
        var ctorTypes = new Dictionary<ulong, TrafficFlagType>();
        foreach (var e in rawEntries)
        {
            if (e.Name is "traffic_max_total_cars" or "traffic_stress_cars" or "traffic_min_local_cars")
                ctorTypes[e.CtorVa] = TrafficFlagType.Int32;
            else if (e.Name is "traffic_meters_per_car" or "traffic_follow_decel" or "traffic_test_speed_spread")
                ctorTypes[e.CtorVa] = TrafficFlagType.Double;
            else if (e.Name is "traffic_lane_changes" or "traffic_rage" or "traffic_spawn_boost" or "traffic_debug_log")
                ctorTypes[e.CtorVa] = TrafficFlagType.Bool;
        }

        var result = new ScanResult
        {
            ExePath = exePath,
            FileSize = fi.Length,
            LastWriteUtc = fi.LastWriteTimeUtc
        };

        foreach (var e in rawEntries)
        {
            var type = ctorTypes.GetValueOrDefault(e.CtorVa, TrafficFlagType.Unknown);
            var info = new TrafficFlagInfo
            {
                Name = e.Name,
                Description = e.Help,
                Type = type,
                CurrentValueRva = (long)(e.CurVa - imageBase),
                DefaultValueRva = (long)(e.DefVa - imageBase)
            };

            int? defRaw = VaToRaw(e.DefVa, imageBase, sections);
            if (defRaw.HasValue)
            {
                switch (type)
                {
                    case TrafficFlagType.Bool:
                        info.DefaultBool = exe[defRaw.Value] != 0;
                        break;
                    case TrafficFlagType.Int32:
                        info.DefaultInt = BinaryPrimitives.ReadInt32LittleEndian(exe.AsSpan(defRaw.Value, 4));
                        break;
                    case TrafficFlagType.Double:
                        info.DefaultDouble = BinaryPrimitives.ReadDoubleLittleEndian(exe.AsSpan(defRaw.Value, 8));
                        break;
                }
            }

            result.Flags[info.Name] = info;
        }

        // Locate TrafficManager::Update spawn_delay selector:
        //   B8 A8 00 00 00       mov eax, 0xA8 (spawn_boost_delay)
        //   41 B8 1C 00 00 00    mov r8d, 0x1C (spawn_delay)
        //   48 3B CA             cmp rcx, rdx
        //   41 0F 44 C0          cmove eax, r8d  <-- +14 bytes
        byte[] spawnDelaySig =
        [
            0xB8, 0xA8, 0x00, 0x00, 0x00,
            0x41, 0xB8, 0x1C, 0x00, 0x00, 0x00,
            0x48, 0x3B, 0xCA,
            0x41, 0x0F, 0x44, 0xC0
        ];
        int patchIdx = IndexOf(exe, spawnDelaySig, (int)textSec.RawAddress, (int)textSec.RawSize);
        if (patchIdx >= 0)
        {
            ulong patchVa = RawToVa((uint)(patchIdx + 14), imageBase, sections);
            result.FastSpawnPatchRva = (long)(patchVa - imageBase);
        }

        // Locate CloseSpawnRadius selector:
        //   B8 9C 00 00 00    mov eax, 0x9C (spawn_boost_radius_min = 150m)
        //   84 C9             test cl, cl
        //   49 0F 44 C3       cmove rax, r11 (r11 = 0x48 = spawn_radius_min) <-- +7 bytes
        byte[] closeSpawnSig = [0xB8, 0x9C, 0x00, 0x00, 0x00, 0x84, 0xC9, 0x49, 0x0F, 0x44, 0xC3];
        int closeIdx = IndexOf(exe, closeSpawnSig, (int)textSec.RawAddress, (int)textSec.RawSize);
        if (closeIdx >= 0)
        {
            ulong closeVa = RawToVa((uint)(closeIdx + 7), imageBase, sections);
            result.CloseSpawnPatchRva = (long)(closeVa - imageBase);
        }

        // Locate TightSpawnSpacing (`vmovss xmm9, [rbp+0xe0]` inside TrafficSpawner::Spawn):
        //   4C 8D 7F 48              lea r15, [rdi+0x48]
        //   4C 89 7D 90              mov [rbp-0x70], r15
        //   C5 7A 10 8D E0 00 00 00  vmovss xmm9, dword ptr [rbp+0xe0] <-- +8 bytes
        byte[] tightSig = [0x4C, 0x8D, 0x7F, 0x48, 0x4C, 0x89, 0x7D, 0x90, 0xC5, 0x7A, 0x10, 0x8D, 0xE0, 0x00, 0x00, 0x00];
        int tightIdx = IndexOf(exe, tightSig, (int)textSec.RawAddress, (int)textSec.RawSize);
        if (tightIdx >= 0)
        {
            ulong tightVa = RawToVa((uint)(tightIdx + 8), imageBase, sections);
            result.TightSpacingPatchRva = (long)(tightVa - imageBase);
        }

        // Locate native despawn_radius check (`jb` = 72 0A) for clean Clear/Respawn Traffic:
        //   48 8B 8C 24 88 00 00 00  mov rcx, [rsp+0x88]
        //   C5 F8 2F 71 50           vcomiss xmm6, [rcx+0x50]
        //   72 0A                    jb +0x0A <-- +13 bytes
        byte[] despawnSig = [0x48, 0x8B, 0x8C, 0x24, 0x88, 0x00, 0x00, 0x00, 0xC5, 0xF8, 0x2F, 0x71, 0x50, 0x72, 0x0A];
        int despawnIdx = IndexOf(exe, despawnSig, (int)textSec.RawAddress, (int)textSec.RawSize);
        if (despawnIdx >= 0)
        {
            ulong despawnVa = RawToVa((uint)(despawnIdx + 13), imageBase, sections);
            result.DespawnTriggerRva = (long)(despawnVa - imageBase);
        }

        // Find 4-byte aligned float constants in .rdata (12.0f for spacing + 1.25..2.5f for Traffic Speed)
        result.Float12Rva = FindAlignedFloatRva(exe, rdataSec, imageBase, sections, 12.0f);

        // Locate SpeedFactor multiplier (`vmulss xmm1, xmm3, [rbp+0xc0]` inside TrafficSpawner::Spawn):
        //   C5 FA 58 DE              vaddss xmm3, xmm0, xmm6
        //   C5 E2 59 8D C0 00 00 00  vmulss xmm1, xmm3, [rbp+0xc0] <-- +4 bytes
        //   C5 FA 11 8F              vmovss [rdi+0xd4], xmm1
        byte[] speedSig = [0xC5, 0xFA, 0x58, 0xDE, 0xC5, 0xE2, 0x59, 0x8D, 0xC0, 0x00, 0x00, 0x00, 0xC5, 0xFA, 0x11, 0x8F];
        int speedIdx = IndexOf(exe, speedSig, (int)textSec.RawAddress, (int)textSec.RawSize);
        if (speedIdx >= 0)
        {
            ulong speedVa = RawToVa((uint)(speedIdx + 4), imageBase, sections);
            result.SpeedMulPatchRva = (long)(speedVa - imageBase);
        }

        foreach (var (key, val) in new (string, float)[] { ("1.25", 1.25f), ("1.5", 1.5f), ("1.75", 1.75f), ("2.0", 2.0f), ("2.5", 2.5f), ("3.0", 3.0f) })
        {
            long rva = FindAlignedFloatRva(exe, rdataSec, imageBase, sections, val);
            if (rva > 0) result.SpeedFloatRvas[key] = rva;
        }

        // Locate Multi-Lane Highway ratio block (21 bytes starting at +9):
        //   49 8B 45 18       mov rax, [r13+0x18]
        //   3B 78 34          cmp edi, [rax+0x34] (multi_lane_threshold)
        //   7C 15             jl +0x15 (country road -> skip)
        //   C5 FA 10 48 20 .. vmovss xmm1, [rax+0x20] .. vdivss xmm7, xmm0, xmm1 (21 bytes)
        byte[] hwSig =
        [
            0x49, 0x8B, 0x45, 0x18, 0x3B, 0x78, 0x34, 0x7C, 0x15,
            0xC5, 0xFA, 0x10, 0x48, 0x20,
            0xC4, 0xC1, 0x78, 0x2F, 0xC8,
            0x76, 0x09,
            0xC5, 0xFA, 0x10, 0x40, 0x30,
            0xC5, 0xFA, 0x5E, 0xF9
        ];
        int hwIdx = IndexOf(exe, hwSig, (int)textSec.RawAddress, (int)textSec.RawSize);
        if (hwIdx >= 0)
        {
            ulong hwVa = RawToVa((uint)(hwIdx + 9), imageBase, sections);
            result.HighwayRatioPatchRva = (long)(hwVa - imageBase);
        }

        // Locate SpawnLog level (`mov r8d, 1` shortly before LEA of "Spawning new car at {}, current car count {}")
        byte[] spStrBytes = Encoding.ASCII.GetBytes("Spawning new car at {}, current car count {}");
        int spStrIdx = IndexOf(exe, spStrBytes, (int)rdataSec.RawAddress, (int)rdataSec.RawSize);
        if (spStrIdx >= 0)
        {
            ulong spStrVa = RawToVa((uint)spStrIdx, imageBase, sections);
            for (int i = textStart + 0x80; i < textEnd; i++)
            {
                if (exe[i] != 0x48 || exe[i + 1] != 0x8D || exe[i + 2] != 0x05)
                    continue;
                int disp = BinaryPrimitives.ReadInt32LittleEndian(exe.AsSpan(i + 3, 4));
                ulong insnVa = imageBase + textSec.VirtualAddress + (uint)(i - textStart);
                if ((ulong)((long)(insnVa + 7) + disp) == spStrVa)
                {
                    byte[] movR8d1 = [0x41, 0xB8, 0x01, 0x00, 0x00, 0x00];
                    int lvIdx = IndexOf(exe, movR8d1, i - 0x70, 0x70);
                    if (lvIdx >= 0)
                    {
                        ulong lvVa = RawToVa((uint)lvIdx, imageBase, sections);
                        result.SpawnLogLevelPatchRva = (long)(lvVa - imageBase);
                    }
                    break;
                }
            }
        }

        // Locate DumpDebugLog log level (`mov r8d, 1` = 41 B8 01 00 00 00) shortly after LEA of "[traffic] t={:.1f} cars={} stopped={}"
        byte[] dbgStrBytes = Encoding.ASCII.GetBytes("[traffic] t={:.1f} cars={} stopped={}");
        int dbgStrIdx = IndexOf(exe, dbgStrBytes, (int)rdataSec.RawAddress, (int)rdataSec.RawSize);
        if (dbgStrIdx >= 0)
        {
            ulong dbgStrVa = RawToVa((uint)dbgStrIdx, imageBase, sections);
            for (int i = textStart; i < textEnd - 0x60; i++)
            {
                if (exe[i] != 0x48 || exe[i + 1] != 0x8D || exe[i + 2] != 0x05)
                    continue;
                int disp = BinaryPrimitives.ReadInt32LittleEndian(exe.AsSpan(i + 3, 4));
                ulong insnVa = imageBase + textSec.VirtualAddress + (uint)(i - textStart);
                if ((ulong)((long)(insnVa + 7) + disp) == dbgStrVa)
                {
                    byte[] movR8d1 = [0x41, 0xB8, 0x01, 0x00, 0x00, 0x00];
                    int lvIdx = IndexOf(exe, movR8d1, i, 0x70);
                    if (lvIdx >= 0)
                    {
                        ulong lvVa = RawToVa((uint)lvIdx, imageBase, sections);
                        result.DebugLogLevelPatchRva = (long)(lvVa - imageBase);
                    }
                    break;
                }
            }
        }

        try
        {
            var json = JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(CachePath, json);
        }
        catch { }

        return result;
    }

    private static ulong ResolveRip(ulong insnVa, uint insnLen, byte[] exe, int dispOffset)
    {
        int disp = BinaryPrimitives.ReadInt32LittleEndian(exe.AsSpan(dispOffset, 4));
        return (ulong)((long)(insnVa + insnLen) + disp);
    }

    private static (ulong ImageBase, List<PeSection> Sections) ParsePeHeaders(byte[] exe)
    {
        int peOff = BinaryPrimitives.ReadInt32LittleEndian(exe.AsSpan(0x3C, 4));
        ushort numSections = BinaryPrimitives.ReadUInt16LittleEndian(exe.AsSpan(peOff + 6, 2));
        ushort optSize = BinaryPrimitives.ReadUInt16LittleEndian(exe.AsSpan(peOff + 20, 2));
        ulong imageBase = BinaryPrimitives.ReadUInt64LittleEndian(exe.AsSpan(peOff + 24 + 24, 8));
        int secOff = peOff + 24 + optSize;

        var list = new List<PeSection>(numSections);
        for (int i = 0; i < numSections; i++)
        {
            int o = secOff + i * 40;
            string name = Encoding.ASCII.GetString(exe, o, 8).TrimEnd('\0');
            uint vSize = BinaryPrimitives.ReadUInt32LittleEndian(exe.AsSpan(o + 8, 4));
            uint vAddr = BinaryPrimitives.ReadUInt32LittleEndian(exe.AsSpan(o + 12, 4));
            uint rSize = BinaryPrimitives.ReadUInt32LittleEndian(exe.AsSpan(o + 16, 4));
            uint rAddr = BinaryPrimitives.ReadUInt32LittleEndian(exe.AsSpan(o + 20, 4));
            list.Add(new PeSection(name, vAddr, vSize, rAddr, rSize));
        }

        return (imageBase, list);
    }

    private static ulong RawToVa(uint raw, ulong imageBase, List<PeSection> sections)
    {
        foreach (var s in sections)
        {
            if (raw >= s.RawAddress && raw < s.RawAddress + s.RawSize)
                return imageBase + s.VirtualAddress + (raw - s.RawAddress);
        }
        throw new InvalidOperationException($"Raw offset 0x{raw:X} not inside any section.");
    }

    private static int? VaToRaw(ulong va, ulong imageBase, List<PeSection> sections)
    {
        ulong rva = va - imageBase;
        foreach (var s in sections)
        {
            if (rva >= s.VirtualAddress && rva < s.VirtualAddress + s.RawSize)
                return (int)(s.RawAddress + (rva - s.VirtualAddress));
        }
        return null; // BSS / zero-initialized
    }

    private static string ReadCString(byte[] exe, ulong va, ulong imageBase, List<PeSection> sections)
    {
        int? raw = VaToRaw(va, imageBase, sections);
        if (!raw.HasValue) return string.Empty;
        int end = Array.IndexOf(exe, (byte)0, raw.Value);
        if (end < 0) end = exe.Length;
        return Encoding.UTF8.GetString(exe, raw.Value, end - raw.Value);
    }

    private static long FindAlignedFloatRva(byte[] exe, PeSection rdataSec, ulong imageBase, List<PeSection> sections, float value)
    {
        Span<byte> fb = stackalloc byte[4];
        BinaryPrimitives.WriteSingleLittleEndian(fb, value);
        int start = ((int)rdataSec.RawAddress + 3) & ~3;
        int end = (int)rdataSec.RawAddress + (int)rdataSec.RawSize - 4;
        for (int i = start; i < end; i += 4)
        {
            if (exe[i] == fb[0] && exe[i + 1] == fb[1] && exe[i + 2] == fb[2] && exe[i + 3] == fb[3])
            {
                ulong va = RawToVa((uint)i, imageBase, sections);
                return (long)(va - imageBase);
            }
        }
        return 0;
    }

    private static int IndexOf(byte[] haystack, byte[] needle, int start, int length)
    {
        var span = haystack.AsSpan(start, length);
        int idx = span.IndexOf(needle);
        return idx < 0 ? -1 : start + idx;
    }
}
