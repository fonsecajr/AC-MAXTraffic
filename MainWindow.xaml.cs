using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using AceTraffic.Models;
using AceTraffic.Services;

namespace AceTraffic;

public partial class MainWindow : Window
{
    private static readonly double[] CountrySpeedSteps = [1.0, 1.25, 1.5, 1.75, 2.0];
    private static readonly double[] HighwayBoostSteps = [1.0, 1.5, 2.0, 2.5, 3.0];
    private readonly DispatcherTimer _pollTimer;
    private ScanResult? _scan;
    private AceMemoryBridge.AttachedProcessInfo? _attached;
    private TrafficProfile _current;
    private bool _isUpdatingUi;
    private int _lastAutoAppliedPid = -1;
    private double _lastAppliedSpeedMul = 1.0;

    public MainWindow()
    {
        InitializeComponent();
        _current = PresetStore.LoadLastOrDefault();

        BuildPresetButtons();
        SyncUiFromProfile(_current);

        _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };
        _pollTimer.Tick += (_, _) => PollAceProcess();

        Loaded += async (_, _) =>
        {
            await InitializeScannerAsync(ExeFlagScanner.AutoDetectAceExePath());
            PollAceProcess();
            _pollTimer.Start();
        };
    }

    private void BuildPresetButtons()
    {
        PresetsGrid.Children.Clear();
        for (int i = 0; i < PresetStore.BuiltInPresets.Count; i++)
        {
            var preset = PresetStore.BuiltInPresets[i];
            var stack = new StackPanel();
            stack.Children.Add(new TextBlock
            {
                Text = preset.Name,
                FontWeight = FontWeights.Bold,
                FontSize = 12,
                Foreground = (Brush)FindResource("TextPrimary")
            });
            stack.Children.Add(new TextBlock
            {
                Text = preset.StressCars == 0 ? "Default (~20)" : $"{preset.StressCars} cars",
                FontSize = 11,
                Foreground = (Brush)FindResource("TextSecondary"),
                Margin = new Thickness(0, 2, 0, 0)
            });

            var btn = new Button
            {
                Style = (Style)FindResource("PresetButton"),
                Content = stack,
                Margin = new Thickness(i == 0 ? 0 : 4, 0, i == PresetStore.BuiltInPresets.Count - 1 ? 0 : 4, 0),
                Tag = preset
            };
            btn.Click += async (_, _) =>
            {
                int prevTarget = _current.StressCars;
                double prevSpeed = _current.SpeedMultiplier;
                _current = PresetStore.Clone(preset);
                SyncUiFromProfile(_current);
                PresetStore.SaveLast(_current);
                SetStatus($"Loaded preset '{preset.Name}'.");

                if (_attached != null && _scan != null)
                {
                    ApplyToRunningGame();
                    if (_current.StressCars < prevTarget || _current.StressCars == 0 || Math.Abs(_current.SpeedMultiplier - prevSpeed) > 0.01)
                    {
                        await TriggerClearRespawnAsync();
                    }
                }
            };

            PresetsGrid.Children.Add(btn);
        }
    }

    private async Task InitializeScannerAsync(string? exePath, bool forceRescan = false)
    {
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
        {
            ExePathText.Text = "AssettoCorsaEVO.exe not found — click 'EXE' to select it.";
            ApplyLiveBtn.IsEnabled = false;
            return;
        }

        ExePathText.Text = $"Scanning {exePath}...";

        try
        {
            var result = await Task.Run(() => ExeFlagScanner.Scan(exePath, forceRescan));
            _scan = result;
            ExePathText.Text = $"{result.ExePath} ({result.Flags.Count} flags synced)";
            SetStatus($"Ready — {result.Flags.Count} TrafficManager flags synced.");
        }
        catch (Exception ex)
        {
            ExePathText.Text = exePath;
            SetStatus($"Scan error: {ex.Message}");
        }
    }

    private void PollAceProcess()
    {
        var found = AceMemoryBridge.FindRunningAce();
        _attached = found;

        if (found != null)
        {
            StatusDot.Fill = (Brush)FindResource("AccentGreen");
            StatusPill.Background = new SolidColorBrush(Color.FromRgb(0x10, 0x26, 0x1D));
            StatusPill.BorderBrush = new SolidColorBrush(Color.FromRgb(0x1D, 0x5A, 0x42));
            StatusPillText.Foreground = (Brush)FindResource("AccentGreen");
            StatusPillText.Text = $"ACE RUNNING (PID {found.Pid})";

            bool ready = _scan != null && _scan.Flags.Count > 0;
            ApplyLiveBtn.IsEnabled = ready;
            ClearTrafficBtn.IsEnabled = ready && _scan!.DespawnTriggerRva > 0;

            if (_scan == null && File.Exists(found.ExePath))
            {
                _ = InitializeScannerAsync(found.ExePath);
            }
            else if (ready && AutoApplyChk.IsChecked == true && _lastAutoAppliedPid != found.Pid)
            {
                _lastAutoAppliedPid = found.Pid;
                ApplyToRunningGame(isAuto: true);
            }

            var liveCars = AceMemoryBridge.ReadLatestLiveCarCount();
            LiveCarsText.Text = liveCars.HasValue
                ? $"LIVE CARS: {liveCars.Value.Cars} (stopped: {liveCars.Value.Stopped})"
                : "LIVE CARS: --";
        }
        else
        {
            _lastAutoAppliedPid = -1;
            StatusDot.Fill = (Brush)FindResource("AccentAmber");
            StatusPill.Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x1B, 0x14));
            StatusPill.BorderBrush = new SolidColorBrush(Color.FromRgb(0x4B, 0x3B, 0x18));
            StatusPillText.Foreground = (Brush)FindResource("AccentAmber");
            StatusPillText.Text = "WAITING FOR ACE";
            LiveCarsText.Text = "LIVE CARS: --";
            ApplyLiveBtn.IsEnabled = false;
            ClearTrafficBtn.IsEnabled = false;
        }
    }

    private void SyncUiFromProfile(TrafficProfile p)
    {
        _isUpdatingUi = true;
        try
        {
            StressCarsSlider.Value = Math.Clamp(p.StressCars, 0, 125);
            SpeedMulSlider.Value = NearestIndex(CountrySpeedSteps, p.SpeedMultiplier);
            HighwayBoostSlider.Value = NearestIndex(HighwayBoostSteps, p.HighwayBoost);
            SpeedSpreadSlider.Value = Math.Round(p.SpeedSpread * 100.0);

            TrafficJamModeChk.IsChecked = p.FastSpawnFill || p.TightSpawnSpacing;
            LaneChangesChk.IsChecked = p.LaneChanges;
            TrafficRageChk.IsChecked = p.TrafficRage;
            DebugLogChk.IsChecked = p.DebugLog;

            UpdateValueLabels();
        }
        finally
        {
            _isUpdatingUi = false;
        }
    }

    private void ReadUiIntoProfile()
    {
        int target = (int)Math.Round(StressCarsSlider.Value);
        bool jamMode = TrafficJamModeChk.IsChecked == true;

        _current.StressCars = target;
        _current.MaxTotalCars = target == 0 ? 80 : Math.Max(80, target);
        _current.MetersPerCar = target == 0 ? 50.0 : Math.Clamp(1200.0 / Math.Max(20, target), 8.0, 50.0);
        _current.MinLocalCars = target == 0 ? 0 : Math.Min(target, 120);

        _current.FastSpawnFill = jamMode && target > 0;
        _current.TightSpawnSpacing = jamMode && target > 0;
        _current.SpeedMultiplier = CountrySpeedSteps[Math.Clamp((int)Math.Round(SpeedMulSlider.Value), 0, CountrySpeedSteps.Length - 1)];
        _current.HighwayBoost = HighwayBoostSteps[Math.Clamp((int)Math.Round(HighwayBoostSlider.Value), 0, HighwayBoostSteps.Length - 1)];
        _current.SpeedSpread = Math.Round(SpeedSpreadSlider.Value / 100.0, 2);

        _current.SpawnBoost = true;
        _current.BodyDynamics = true;
        _current.CenterOnCamera = true;
        _current.LaneChanges = LaneChangesChk.IsChecked == true;
        _current.TrafficRage = TrafficRageChk.IsChecked == true;
        _current.DebugLog = DebugLogChk.IsChecked == true;
    }

    private static int NearestIndex(double[] steps, double val)
    {
        int best = 0;
        double bestDiff = double.MaxValue;
        for (int i = 0; i < steps.Length; i++)
        {
            double d = Math.Abs(steps[i] - val);
            if (d < bestDiff) { bestDiff = d; best = i; }
        }
        return best;
    }

    private void UpdateValueLabels()
    {
        int stress = (int)Math.Round(StressCarsSlider.Value);
        StressCarsVal.Text = stress == 0 ? "STOCK (~20)" : $"{stress} cars";

        double mul = CountrySpeedSteps[Math.Clamp((int)Math.Round(SpeedMulSlider.Value), 0, CountrySpeedSteps.Length - 1)];
        SpeedMulVal.Text = mul switch
        {
            <= 1.01 => "1.0x (Stock)",
            <= 1.30 => "1.25x (Lively)",
            <= 1.55 => "1.5x (Brisk)",
            <= 1.80 => "1.75x (Fast)",
            _ => "2.0x (Max)"
        };

        double hw = HighwayBoostSteps[Math.Clamp((int)Math.Round(HighwayBoostSlider.Value), 0, HighwayBoostSteps.Length - 1)];
        HighwayBoostVal.Text = hw switch
        {
            <= 1.01 => "1.0x (Stock)",
            <= 1.60 => "1.5x (Fast)",
            <= 2.10 => "2.0x (Autobahn)",
            <= 2.60 => "2.5x (Fast Autobahn)",
            _ => "3.0x (Max Autobahn)"
        };

        int spread = (int)Math.Round(SpeedSpreadSlider.Value);
        SpeedSpreadVal.Text = spread == 0 ? "OFF (Uniform)" : $"±{spread}%";
    }

    private void Slider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isUpdatingUi || !IsLoaded) return;
        UpdateValueLabels();
        ReadUiIntoProfile();
        PresetStore.SaveLast(_current);
    }

    private void Toggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingUi || !IsLoaded) return;
        ReadUiIntoProfile();
        PresetStore.SaveLast(_current);
    }

    private async void ApplyLive_Click(object sender, RoutedEventArgs e)
    {
        ReadUiIntoProfile();
        PresetStore.SaveLast(_current);
        bool speedChanged = Math.Abs(_current.SpeedMultiplier - _lastAppliedSpeedMul) > 0.01;
        ApplyToRunningGame();
        if (speedChanged && _attached != null && _scan != null)
        {
            await TriggerClearRespawnAsync();
        }
    }

    private void ApplyToRunningGame(bool isAuto = false)
    {
        if (_attached == null || _scan == null)
        {
            SetStatus("ACE is not running yet.");
            return;
        }

        var res = AceMemoryBridge.ApplyLiveProfile(_attached, _scan, _current);
        if (res.Success)
        {
            _lastAppliedSpeedMul = _current.SpeedMultiplier;
            string prefix = isAuto ? "Auto-applied" : "Applied live";
            string jamTag = _current.TightSpawnSpacing ? " | Traffic Jam ON" : "";
            string spdTag = $" | Country {_current.SpeedMultiplier:0.##}x / Hwy {_current.HighwayBoost:0.##}x";
            string targetTag = res.VerifiedStressCars == 0 ? "Stock" : $"{res.VerifiedStressCars} cars";
            SetStatus($"{prefix} to PID {_attached.Pid}: {targetTag}{spdTag}{jamTag}.");
        }
        else
        {
            SetStatus(res.Error);
        }
    }

    private void LaunchAce_Click(object sender, RoutedEventArgs e)
    {
        ReadUiIntoProfile();
        PresetStore.SaveLast(_current);
        try
        {
            string msg = AceMemoryBridge.LaunchAceThroughSteam(_current);
            SetStatus(msg);
        }
        catch (Exception ex)
        {
            SetStatus($"Launch failed: {ex.Message}");
        }
    }

    private async void ClearTraffic_Click(object sender, RoutedEventArgs e)
    {
        await TriggerClearRespawnAsync();
    }

    private async Task TriggerClearRespawnAsync()
    {
        if (_attached == null || _scan == null) return;
        ClearTrafficBtn.IsEnabled = false;
        try
        {
            SetStatus("Clearing existing traffic and respawning at new target...");
            bool ok = await AceMemoryBridge.PulseClearTrafficAsync(_attached, _scan);
            SetStatus(ok
                ? $"Traffic cleared! Respawning toward {(_current.StressCars == 0 ? "Stock" : $"{_current.StressCars} cars")}."
                : "Could not clear traffic (make sure ACE is running).");
        }
        finally
        {
            ClearTrafficBtn.IsEnabled = _attached != null && _scan != null && _scan.DespawnTriggerRva > 0;
        }
    }

    private async void ResetStock_Click(object sender, RoutedEventArgs e)
    {
        _current = PresetStore.Clone(PresetStore.BuiltInPresets[0]);
        SyncUiFromProfile(_current);
        PresetStore.SaveLast(_current);
        if (_attached != null && _scan != null)
        {
            ApplyToRunningGame();
            await TriggerClearRespawnAsync();
        }
        else
        {
            SetStatus("Reset to Kunos Stock defaults.");
        }
    }

    private async void BrowseExe_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Select AssettoCorsaEVO.exe",
            Filter = "AssettoCorsaEVO.exe|AssettoCorsaEVO.exe|Executables (*.exe)|*.exe"
        };
        if (dlg.ShowDialog() == true)
        {
            await InitializeScannerAsync(dlg.FileName, forceRescan: true);
            PollAceProcess();
        }
    }

    private void SetStatus(string msg) => FooterStatus.Text = msg;
}
