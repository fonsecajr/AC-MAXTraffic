using System;
using System.IO;
using System.Linq;
using System.Windows;
using AceTraffic.Services;

namespace AceTraffic;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        if (e.Args.Contains("--verify-scan", StringComparer.OrdinalIgnoreCase))
        {
            var exePath = ExeFlagScanner.AutoDetectAceExePath();
            var logPath = Path.Combine(AppContext.BaseDirectory, "verify_scan.log");
            if (exePath == null)
            {
                File.WriteAllText(logPath, "ERROR: AutoDetectAceExePath returned null");
                Shutdown(1);
                return;
            }

            var result = ExeFlagScanner.Scan(exePath, forceRescan: true);
            var lines = result.Flags.Values
                .OrderBy(f => f.Name)
                .Select(f => $"{f.Name,-38} | {f.Type,-6} | default={f.DefaultDisplay,-6} | rva=0x{f.CurrentValueRva:X7}");
            File.WriteAllText(logPath, $"EXE: {result.ExePath}\nFLAGS: {result.Flags.Count}\nFASTSPAWN_RVA: 0x{result.FastSpawnPatchRva:X}\nCLOSESPAWN_RVA: 0x{result.CloseSpawnPatchRva:X}\nTIGHTSPACING_RVA: 0x{result.TightSpacingPatchRva:X} (12.0f @ 0x{result.Float12Rva:X})\nDEBUGLOG_RVA: 0x{result.DebugLogLevelPatchRva:X}\nSPAWNLOG_RVA: 0x{result.SpawnLogLevelPatchRva:X}\n" + string.Join("\n", lines));
            Shutdown(result.Flags.Count >= 28 ? 0 : 2);
            return;
        }

        base.OnStartup(e);
    }
}
