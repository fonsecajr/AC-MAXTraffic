using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using AceTraffic.Models;

namespace AceTraffic.Services;

public sealed class AceMemoryBridge
{
    public const string AceSteamAppId = "3058630";

    private const uint PROCESS_VM_READ = 0x0010;
    private const uint PROCESS_VM_WRITE = 0x0020;
    private const uint PROCESS_VM_OPERATION = 0x0008;
    private const uint PROCESS_QUERY_INFORMATION = 0x0400;

    private const uint PAGE_EXECUTE_READWRITE = 0x40;

    private const uint TH32CS_SNAPMODULE = 0x00000008;
    private const uint TH32CS_SNAPMODULE32 = 0x00000010;

    private static readonly byte[] FastSpawnOriginal = [0x41, 0x0F, 0x44, 0xC0]; // cmove eax, r8d
    private static readonly byte[] CloseSpawnOriginal = [0x49, 0x0F, 0x44, 0xC3]; // cmove rax, r11
    private static readonly byte[] TightSpacingOriginal = [0xC5, 0x7A, 0x10, 0x8D, 0xE0, 0x00, 0x00, 0x00]; // vmovss xmm9, [rbp+0xe0]
    private static readonly byte[] SpeedMulOriginal = [0xC5, 0xE2, 0x59, 0x8D, 0xC0, 0x00, 0x00, 0x00];     // vmulss xmm1, xmm3, [rbp+0xc0]
    private static readonly byte[] HighwayRatioOriginal =
    [
        0xC5, 0xFA, 0x10, 0x48, 0x20,
        0xC4, 0xC1, 0x78, 0x2F, 0xC8,
        0x76, 0x09,
        0xC5, 0xFA, 0x10, 0x40, 0x30,
        0xC5, 0xFA, 0x5E, 0xF9
    ];
    private static readonly byte[] DespawnJbOriginal = [0x72, 0x0A];
    private static readonly byte[] Nop2 = [0x90, 0x90];
    private static readonly byte[] Nop4 = [0x90, 0x90, 0x90, 0x90];
    private static readonly byte[] DebugLogOriginal = [0x41, 0xB8, 0x01, 0x00, 0x00, 0x00]; // mov r8d, 1 (debug)
    private static readonly byte[] DebugLogInfo = [0x41, 0xB8, 0x02, 0x00, 0x00, 0x00];     // mov r8d, 2 (info)

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MODULEENTRY32W
    {
        public uint dwSize;
        public uint th32ModuleID;
        public uint th32ProcessID;
        public uint GlblcntUsage;
        public uint ProccntUsage;
        public IntPtr modBaseAddr;
        public uint modBaseSize;
        public IntPtr hModule;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szModule;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExePath;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadProcessMemory(IntPtr hProcess, IntPtr lpBaseAddress, byte[] lpBuffer, int nSize, out IntPtr lpNumberOfBytesRead);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteProcessMemory(IntPtr hProcess, IntPtr lpBaseAddress, byte[] lpBuffer, int nSize, out IntPtr lpNumberOfBytesWritten);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool VirtualProtectEx(IntPtr hProcess, IntPtr lpAddress, UIntPtr dwSize, uint flNewProtect, out uint lpflOldProtect);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Module32FirstW(IntPtr hSnapshot, ref MODULEENTRY32W lpme);

    public sealed record AttachedProcessInfo(int Pid, IntPtr BaseAddress, string ExePath);
    public sealed record ApplyResult(bool Success, int WrittenCount, int VerifiedStressCars, bool FastSpawnApplied, string Error);

    public static AttachedProcessInfo? FindRunningAce()
    {
        var procs = Process.GetProcessesByName("AssettoCorsaEVO");
        if (procs.Length == 0)
            return null;

        try
        {
            // Prefer the active game process (has a visible window, highest memory / newest)
            // so a leftover zombie AssettoCorsaEVO.exe never hijacks attachment.
            var p = procs
                .OrderByDescending(x => x.MainWindowHandle != IntPtr.Zero)
                .ThenByDescending(x => SafeWorkingSet(x))
                .ThenByDescending(x => SafeStartTime(x))
                .First();

            var snap = CreateToolhelp32Snapshot(TH32CS_SNAPMODULE | TH32CS_SNAPMODULE32, (uint)p.Id);
            if (snap == IntPtr.Zero || snap == new IntPtr(-1))
                return null;

            try
            {
                var me = new MODULEENTRY32W { dwSize = (uint)Marshal.SizeOf<MODULEENTRY32W>() };
                if (Module32FirstW(snap, ref me))
                {
                    return new AttachedProcessInfo(p.Id, me.modBaseAddr, me.szExePath);
                }
            }
            finally
            {
                CloseHandle(snap);
            }
        }
        finally
        {
            foreach (var proc in procs)
                proc.Dispose();
        }

        return null;
    }

    private static long SafeWorkingSet(Process p)
    {
        try { return p.WorkingSet64; } catch { return 0; }
    }

    private static DateTime SafeStartTime(Process p)
    {
        try { return p.StartTime; } catch { return DateTime.MinValue; }
    }

    public static TrafficProfile? ReadLiveProfile(AttachedProcessInfo proc, ScanResult scan)
    {
        var handle = OpenProcess(PROCESS_VM_READ | PROCESS_QUERY_INFORMATION, false, proc.Pid);
        if (handle == IntPtr.Zero)
            return null;

        try
        {
            var profile = new TrafficProfile { Name = "Live in ACE" };
            profile.StressCars = ReadInt(handle, proc.BaseAddress, scan, "traffic_stress_cars", 0);
            profile.MaxTotalCars = ReadInt(handle, proc.BaseAddress, scan, "traffic_max_total_cars", 80);
            profile.MetersPerCar = ReadDouble(handle, proc.BaseAddress, scan, "traffic_meters_per_car", 50.0);
            profile.MinLocalCars = ReadInt(handle, proc.BaseAddress, scan, "traffic_min_local_cars", 0);

            profile.SpawnBoost = ReadBool(handle, proc.BaseAddress, scan, "traffic_spawn_boost", true);
            profile.LaneChanges = ReadBool(handle, proc.BaseAddress, scan, "traffic_lane_changes", true);
            profile.TrafficRage = ReadBool(handle, proc.BaseAddress, scan, "traffic_rage", true);
            profile.BodyDynamics = ReadBool(handle, proc.BaseAddress, scan, "traffic_body_dynamics", true);
            profile.CenterOnCamera = ReadBool(handle, proc.BaseAddress, scan, "traffic_center_on_camera", true);

            profile.SpeedSpread = ReadDouble(handle, proc.BaseAddress, scan, "traffic_test_speed_spread", 0.0);
            profile.FollowDecel = ReadDouble(handle, proc.BaseAddress, scan, "traffic_follow_decel", 6.5);
            profile.AwarenessHeadway = ReadDouble(handle, proc.BaseAddress, scan, "traffic_awareness_headway_s", 1.5);
            profile.LaneChangeCooldown = ReadDouble(handle, proc.BaseAddress, scan, "traffic_lane_change_cooldown_s", 8.0);
            profile.LaneChangeMinAdvantage = ReadDouble(handle, proc.BaseAddress, scan, "traffic_lane_change_min_advantage_kmh", 8.0);
            profile.DebugLog = ReadBool(handle, proc.BaseAddress, scan, "traffic_debug_log", false);

            if (scan.FastSpawnPatchRva > 0)
            {
                byte[] buf = new byte[4];
                if (ReadProcessMemory(handle, IntPtr.Add(proc.BaseAddress, (int)scan.FastSpawnPatchRva), buf, 4, out _))
                    profile.FastSpawnFill = buf.SequenceEqual(Nop4);
            }
            if (scan.TightSpacingPatchRva > 0 && scan.Float12Rva > 0)
            {
                byte[] buf = new byte[8];
                if (ReadProcessMemory(handle, IntPtr.Add(proc.BaseAddress, (int)scan.TightSpacingPatchRva), buf, 8, out _))
                    profile.TightSpawnSpacing = buf.SequenceEqual(BuildTightSpacingPatch(scan));
            }

            return profile;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    public static ApplyResult ApplyLiveProfile(AttachedProcessInfo proc, ScanResult scan, TrafficProfile profile)
    {
        var handle = OpenProcess(PROCESS_VM_READ | PROCESS_VM_WRITE | PROCESS_VM_OPERATION | PROCESS_QUERY_INFORMATION, false, proc.Pid);
        if (handle == IntPtr.Zero)
        {
            int err = Marshal.GetLastWin32Error();
            return new ApplyResult(false, 0, 0, false,
                $"OpenProcess failed (Win32 error {err}). Try running ACE Traffic Controller as Administrator.");
        }

        try
        {
            int count = 0;
            if (WriteInt(handle, proc.BaseAddress, scan, "traffic_stress_cars", profile.StressCars)) count++;
            if (WriteInt(handle, proc.BaseAddress, scan, "traffic_max_total_cars", profile.MaxTotalCars)) count++;
            if (WriteDouble(handle, proc.BaseAddress, scan, "traffic_meters_per_car", profile.MetersPerCar)) count++;
            if (WriteInt(handle, proc.BaseAddress, scan, "traffic_min_local_cars", profile.MinLocalCars)) count++;

            if (WriteBool(handle, proc.BaseAddress, scan, "traffic_spawn_boost", profile.SpawnBoost)) count++;
            if (WriteBool(handle, proc.BaseAddress, scan, "traffic_lane_changes", profile.LaneChanges)) count++;
            if (WriteBool(handle, proc.BaseAddress, scan, "traffic_rage", profile.TrafficRage)) count++;
            if (WriteBool(handle, proc.BaseAddress, scan, "traffic_body_dynamics", profile.BodyDynamics)) count++;
            if (WriteBool(handle, proc.BaseAddress, scan, "traffic_center_on_camera", profile.CenterOnCamera)) count++;

            if (WriteDouble(handle, proc.BaseAddress, scan, "traffic_test_speed_spread", profile.SpeedSpread)) count++;
            if (WriteDouble(handle, proc.BaseAddress, scan, "traffic_follow_decel", profile.FollowDecel)) count++;
            if (WriteDouble(handle, proc.BaseAddress, scan, "traffic_awareness_headway_s", profile.AwarenessHeadway)) count++;
            if (WriteDouble(handle, proc.BaseAddress, scan, "traffic_lane_change_cooldown_s", profile.LaneChangeCooldown)) count++;
            if (WriteDouble(handle, proc.BaseAddress, scan, "traffic_lane_change_min_advantage_kmh", profile.LaneChangeMinAdvantage)) count++;
            if (WriteBool(handle, proc.BaseAddress, scan, "traffic_debug_log", profile.DebugLog)) count++;

            // Apply or restore Traffic Jam Mode patches (0.05s spawn rate + 150m min radius + 12m min spacing)
            bool fastSpawnActive = ApplyCodePatch(handle, proc.BaseAddress, scan.FastSpawnPatchRva, FastSpawnOriginal, Nop4, profile.FastSpawnFill);
            ApplyCodePatch(handle, proc.BaseAddress, scan.CloseSpawnPatchRva, CloseSpawnOriginal, Nop4, profile.FastSpawnFill);
            if (scan.TightSpacingPatchRva > 0 && scan.Float12Rva > 0)
            {
                ApplyCodePatch(handle, proc.BaseAddress, scan.TightSpacingPatchRva, TightSpacingOriginal, BuildTightSpacingPatch(scan), profile.TightSpawnSpacing);
            }

            // Apply or restore Country Road Speed Multiplier (1.0x = original, 1.25x..2.0x = .rdata float)
            if (scan.SpeedMulPatchRva > 0)
            {
                string key = FormatSpeedKey(profile.SpeedMultiplier);
                if (key != "1.0" && scan.SpeedFloatRvas.TryGetValue(key, out long floatRva) && floatRva > 0)
                {
                    ApplySpeedPatch(handle, proc.BaseAddress, scan.SpeedMulPatchRva, BuildSpeedMulPatch(scan.SpeedMulPatchRva, floatRva));
                }
                else
                {
                    ApplySpeedPatch(handle, proc.BaseAddress, scan.SpeedMulPatchRva, SpeedMulOriginal);
                }
            }

            // Apply or restore Multi-Lane Highway Boost (1.0x = original, 1.5x..3.0x = .rdata float)
            if (scan.HighwayRatioPatchRva > 0)
            {
                string hwKey = FormatSpeedKey(profile.HighwayBoost);
                if (hwKey != "1.0" && scan.SpeedFloatRvas.TryGetValue(hwKey, out long hwFloatRva) && hwFloatRva > 0)
                {
                    ApplyHighwayPatch(handle, proc.BaseAddress, scan.HighwayRatioPatchRva, BuildHighwayPatch(scan.HighwayRatioPatchRva, hwFloatRva));
                }
                else
                {
                    ApplyHighwayPatch(handle, proc.BaseAddress, scan.HighwayRatioPatchRva, HighwayRatioOriginal);
                }
            }

            // Apply or restore DumpDebugLog level patch (debug=1 -> info=2) for 1/sec LIVE CARS counter
            // Always restore SpawnLog to original debug level so log file stays lightweight
            ApplyCodePatch(handle, proc.BaseAddress, scan.DebugLogLevelPatchRva, DebugLogOriginal, DebugLogInfo, profile.DebugLog);
            ApplyCodePatch(handle, proc.BaseAddress, scan.SpawnLogLevelPatchRva, DebugLogOriginal, DebugLogInfo, false);

            // Verify readback
            int verifiedStress = ReadInt(handle, proc.BaseAddress, scan, "traffic_stress_cars", -1);
            if (verifiedStress != profile.StressCars)
            {
                return new ApplyResult(false, count, verifiedStress, fastSpawnActive,
                    $"Write verification failed (expected traffic_stress_cars={profile.StressCars}, read {verifiedStress}).");
            }

            return new ApplyResult(count > 0, count, verifiedStress, fastSpawnActive, string.Empty);
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    /// <summary>
    /// Briefly pulses the native despawn_radius branch (~250ms) so ACE cleanly despawns all existing
    /// traffic cars and immediately respawns at the new target count. Always restores original bytes.
    /// </summary>
    public static async System.Threading.Tasks.Task<bool> PulseClearTrafficAsync(AttachedProcessInfo proc, ScanResult scan)
    {
        if (scan.DespawnTriggerRva <= 0) return false;
        var handle = OpenProcess(PROCESS_VM_READ | PROCESS_VM_WRITE | PROCESS_VM_OPERATION | PROCESS_QUERY_INFORMATION, false, proc.Pid);
        if (handle == IntPtr.Zero) return false;

        try
        {
            if (!ApplyCodePatch(handle, proc.BaseAddress, scan.DespawnTriggerRva, DespawnJbOriginal, Nop2, true))
                return false;

            await System.Threading.Tasks.Task.Delay(250);
            return true;
        }
        finally
        {
            ApplyCodePatch(handle, proc.BaseAddress, scan.DespawnTriggerRva, DespawnJbOriginal, Nop2, false);
            CloseHandle(handle);
        }
    }

    public static string BuildCommandLineArgs(TrafficProfile p)
    {
        var inv = CultureInfo.InvariantCulture;
        var args = new List<string>
        {
            $"--traffic_stress_cars={p.StressCars}",
            $"--traffic_max_total_cars={p.MaxTotalCars}",
            $"--traffic_meters_per_car={p.MetersPerCar.ToString("0.##", inv)}",
            $"--traffic_min_local_cars={p.MinLocalCars}",
            $"--traffic_spawn_boost={(p.SpawnBoost ? "true" : "false")}",
            $"--traffic_lane_changes={(p.LaneChanges ? "true" : "false")}",
            $"--traffic_rage={(p.TrafficRage ? "true" : "false")}",
            $"--traffic_body_dynamics={(p.BodyDynamics ? "true" : "false")}",
            $"--traffic_center_on_camera={(p.CenterOnCamera ? "true" : "false")}",
            $"--traffic_test_speed_spread={p.SpeedSpread.ToString("0.##", inv)}",
            $"--traffic_follow_decel={p.FollowDecel.ToString("0.##", inv)}",
            $"--traffic_awareness_headway_s={p.AwarenessHeadway.ToString("0.##", inv)}",
            $"--traffic_lane_change_cooldown_s={p.LaneChangeCooldown.ToString("0.##", inv)}",
            $"--traffic_lane_change_min_advantage_kmh={p.LaneChangeMinAdvantage.ToString("0.##", inv)}",
            $"--traffic_debug_log={(p.DebugLog ? "true" : "false")}"
        };
        return string.Join(" ", args);
    }

    public static string? FindSteamExe()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            var exe = key?.GetValue("SteamExe") as string;
            if (!string.IsNullOrWhiteSpace(exe))
            {
                exe = exe.Replace('/', '\\');
                if (File.Exists(exe)) return exe;
            }
        }
        catch { }

        string[] fallbacks = [@"C:\Program Files (x86)\Steam\steam.exe", @"C:\Program Files\Steam\steam.exe"];
        return fallbacks.FirstOrDefault(File.Exists);
    }

    /// <summary>
    /// Launches ACE through Steam (-applaunch 3058630) so Steam does not strip command-line flags.
    /// </summary>
    public static string LaunchAceThroughSteam(TrafficProfile profile)
    {
        string args = BuildCommandLineArgs(profile);
        string? steamExe = FindSteamExe();

        if (!string.IsNullOrEmpty(steamExe))
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = steamExe,
                Arguments = $"-applaunch {AceSteamAppId} {args}",
                UseShellExecute = true
            });
            return $"Launched ACE via Steam (-applaunch {AceSteamAppId}) with custom traffic flags.";
        }

        // Fallback to steam:// URI
        string uri = $"steam://run/{AceSteamAppId}//{Uri.EscapeDataString(args)}";
        Process.Start(new ProcessStartInfo { FileName = uri, UseShellExecute = true });
        return $"Launched ACE via steam:// URI with custom traffic flags.";
    }

    /// <summary>
    /// Reads the latest `[traffic] t=... cars=X stopped=Y` entry from the newest ACE log file.
    /// </summary>
    public static (int Cars, int Stopped)? ReadLatestLiveCarCount()
    {
        try
        {
            var logsDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "Saved Games", "ACE", "Logs");
            if (!Directory.Exists(logsDir)) return null;

            var newest = Directory.GetFiles(logsDir, "log-*.txt")
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();
            if (newest == null) return null;

            using var fs = new FileStream(newest, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            long tailSize = Math.Min(fs.Length, 64 * 1024);
            fs.Seek(-tailSize, SeekOrigin.End);
            byte[] buf = new byte[tailSize];
            int read = fs.Read(buf, 0, buf.Length);
            string text = Encoding.UTF8.GetString(buf, 0, read);

            var matches = Regex.Matches(text, @"\[traffic\]\s+t=[\d.]+\s+cars=(\d+)\s+stopped=(\d+)");
            if (matches.Count > 0)
            {
                var last = matches[^1];
                return (int.Parse(last.Groups[1].Value), int.Parse(last.Groups[2].Value));
            }
        }
        catch { }

        return null;
    }

    private static string FormatSpeedKey(double mul) => mul switch
    {
        <= 1.12 => "1.0",
        <= 1.37 => "1.25",
        <= 1.62 => "1.5",
        <= 1.87 => "1.75",
        <= 2.25 => "2.0",
        <= 2.75 => "2.5",
        _ => "3.0"
    };

    private static byte[] BuildHighwayPatch(long patchRva, long floatRva)
    {
        // vmovss xmm7, dword ptr [rip + disp32] -> C5 FA 10 3D <disp32> (8 bytes) + 13 NOPs = 21 bytes
        int disp = (int)(floatRva - (patchRva + 8));
        byte[] patch = new byte[21];
        patch[0] = 0xC5; patch[1] = 0xFA; patch[2] = 0x10; patch[3] = 0x3D;
        BinaryPrimitives.WriteInt32LittleEndian(patch.AsSpan(4, 4), disp);
        for (int i = 8; i < 21; i++) patch[i] = 0x90;
        return patch;
    }

    private static void ApplyHighwayPatch(IntPtr handle, IntPtr baseAddr, long rva, byte[] desired)
    {
        var addr = IntPtr.Add(baseAddr, (int)rva);
        byte[] cur = new byte[21];
        if (!ReadProcessMemory(handle, addr, cur, 21, out _)) return;
        bool isOriginal = cur.SequenceEqual(HighwayRatioOriginal);
        bool isPatched = cur[0] == 0xC5 && cur[1] == 0xFA && cur[2] == 0x10 && cur[3] == 0x3D && cur[8] == 0x90;
        if (!isOriginal && !isPatched) return;
        if (!cur.SequenceEqual(desired))
        {
            if (VirtualProtectEx(handle, addr, (UIntPtr)21, PAGE_EXECUTE_READWRITE, out uint oldProt))
            {
                WriteProcessMemory(handle, addr, desired, 21, out _);
                VirtualProtectEx(handle, addr, (UIntPtr)21, oldProt, out _);
            }
        }
    }

    private static byte[] BuildSpeedMulPatch(long patchRva, long floatRva)
    {
        // vmulss xmm1, xmm3, dword ptr [rip + disp32] -> C5 E2 59 0D <disp32> (8 bytes)
        int disp = (int)(floatRva - (patchRva + 8));
        byte[] patch = [0xC5, 0xE2, 0x59, 0x0D, 0, 0, 0, 0];
        BinaryPrimitives.WriteInt32LittleEndian(patch.AsSpan(4, 4), disp);
        return patch;
    }

    private static void ApplySpeedPatch(IntPtr handle, IntPtr baseAddr, long rva, byte[] desired)
    {
        var addr = IntPtr.Add(baseAddr, (int)rva);
        byte[] cur = new byte[8];
        if (!ReadProcessMemory(handle, addr, cur, 8, out _)) return;
        // Validate prefix is either original (C5 E2 59 8D) or patched (C5 E2 59 0D)
        if (cur[0] != 0xC5 || cur[1] != 0xE2 || cur[2] != 0x59 || (cur[3] != 0x8D && cur[3] != 0x0D))
            return;
        if (!cur.SequenceEqual(desired))
        {
            if (VirtualProtectEx(handle, addr, (UIntPtr)8, PAGE_EXECUTE_READWRITE, out uint oldProt))
            {
                WriteProcessMemory(handle, addr, desired, 8, out _);
                VirtualProtectEx(handle, addr, (UIntPtr)8, oldProt, out _);
            }
        }
    }

    private static byte[] BuildTightSpacingPatch(ScanResult scan)
    {
        // vmovss xmm9, dword ptr [rip + disp32] -> C5 7A 10 0D <disp32> (8 bytes)
        int disp = (int)(scan.Float12Rva - (scan.TightSpacingPatchRva + 8));
        byte[] patch = [0xC5, 0x7A, 0x10, 0x0D, 0, 0, 0, 0];
        BinaryPrimitives.WriteInt32LittleEndian(patch.AsSpan(4, 4), disp);
        return patch;
    }

    private static bool ApplyCodePatch(IntPtr handle, IntPtr baseAddr, long rva, byte[] original, byte[] patched, bool enable)
    {
        if (rva <= 0) return false;
        var addr = IntPtr.Add(baseAddr, (int)rva);
        byte[] cur = new byte[original.Length];
        if (!ReadProcessMemory(handle, addr, cur, cur.Length, out _))
            return false;
        if (!cur.SequenceEqual(original) && !cur.SequenceEqual(patched))
            return false;

        byte[] desired = enable ? patched : original;
        if (!cur.SequenceEqual(desired))
        {
            if (VirtualProtectEx(handle, addr, (UIntPtr)desired.Length, PAGE_EXECUTE_READWRITE, out uint oldProt))
            {
                WriteProcessMemory(handle, addr, desired, desired.Length, out _);
                VirtualProtectEx(handle, addr, (UIntPtr)desired.Length, oldProt, out _);
            }
        }
        return ReadProcessMemory(handle, addr, cur, cur.Length, out _) && cur.SequenceEqual(patched);
    }

    private static bool ReadBool(IntPtr h, IntPtr baseAddr, ScanResult scan, string name, bool fallback)
    {
        if (!scan.Flags.TryGetValue(name, out var f)) return fallback;
        byte[] buf = new byte[1];
        return ReadProcessMemory(h, IntPtr.Add(baseAddr, (int)f.CurrentValueRva), buf, 1, out _) ? buf[0] != 0 : fallback;
    }

    private static int ReadInt(IntPtr h, IntPtr baseAddr, ScanResult scan, string name, int fallback)
    {
        if (!scan.Flags.TryGetValue(name, out var f)) return fallback;
        byte[] buf = new byte[4];
        return ReadProcessMemory(h, IntPtr.Add(baseAddr, (int)f.CurrentValueRva), buf, 4, out _)
            ? BinaryPrimitives.ReadInt32LittleEndian(buf)
            : fallback;
    }

    private static double ReadDouble(IntPtr h, IntPtr baseAddr, ScanResult scan, string name, double fallback)
    {
        if (!scan.Flags.TryGetValue(name, out var f)) return fallback;
        byte[] buf = new byte[8];
        return ReadProcessMemory(h, IntPtr.Add(baseAddr, (int)f.CurrentValueRva), buf, 8, out _)
            ? BinaryPrimitives.ReadDoubleLittleEndian(buf)
            : fallback;
    }

    private static bool WriteBool(IntPtr h, IntPtr baseAddr, ScanResult scan, string name, bool val)
    {
        if (!scan.Flags.TryGetValue(name, out var f)) return false;
        byte[] buf = [val ? (byte)1 : (byte)0];
        return WriteProcessMemory(h, IntPtr.Add(baseAddr, (int)f.CurrentValueRva), buf, 1, out _);
    }

    private static bool WriteInt(IntPtr h, IntPtr baseAddr, ScanResult scan, string name, int val)
    {
        if (!scan.Flags.TryGetValue(name, out var f)) return false;
        byte[] buf = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(buf, val);
        return WriteProcessMemory(h, IntPtr.Add(baseAddr, (int)f.CurrentValueRva), buf, 4, out _);
    }

    private static bool WriteDouble(IntPtr h, IntPtr baseAddr, ScanResult scan, string name, double val)
    {
        if (!scan.Flags.TryGetValue(name, out var f)) return false;
        byte[] buf = new byte[8];
        BinaryPrimitives.WriteDoubleLittleEndian(buf, val);
        return WriteProcessMemory(h, IntPtr.Add(baseAddr, (int)f.CurrentValueRva), buf, 8, out _);
    }
}
