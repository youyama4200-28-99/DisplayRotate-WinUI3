using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace DisplayRotate.Modern;

#if DISPLAYROTATE_CORE
[Microsoft.UI.Xaml.Data.Bindable]
#endif
public sealed class MonitorOption
{
    internal MonitorIdentity Identity { get; }
    public string Name => string.IsNullOrEmpty(Identity.GdiDeviceName) ? Identity.FriendlyName : $"{Identity.GdiDeviceName.Replace(@"\\.\DISPLAY", "画面 ")} — {Identity.FriendlyName}";
    internal MonitorOption(MonitorIdentity identity) => Identity = identity;
    public override string ToString() => Name;
}

#if DISPLAYROTATE_CORE
[Microsoft.UI.Xaml.Data.Bindable]
#endif
public sealed class ShortcutViewModel : ObservableObject
{
    Hotkey key;
    public string Direction { get; }
    public string Display => key.ToString();
    internal Hotkey Key => key.Copy();
    public IAsyncRelayCommand EditCommand { get; }
    internal ShortcutViewModel(string direction, Hotkey initial, Func<ShortcutViewModel, Task> edit)
    { Direction = direction; key = initial.Copy(); EditCommand = new AsyncRelayCommand(() => edit(this)); }
    internal void Replace(Hotkey value) { key = value.Copy(); OnPropertyChanged(nameof(Display)); }
}

#if DISPLAYROTATE_CORE
[Microsoft.UI.Xaml.Data.Bindable]
#endif
public sealed class MainViewModel : ObservableObject
{
    internal DesktopService Service { get; }
    public LayoutViewModel Layout { get; }
    public ObservableCollection<MonitorOption> Monitors { get; } = [];
    public ObservableCollection<ShortcutViewModel> Shortcuts { get; } = [];
    public ShortcutViewModel OverlayShortcut { get; }
    public string OverlayToggleText => Service.OverlayVisible ? "センサー数値を非表示" : "センサー数値を最前面に表示";
    public IRelayCommand ToggleOverlayCommand { get; }
    public IRelayCommand CalibrateOverlayCommand { get; }
    public IRelayCommand ResetOverlayCalibrationCommand { get; }
    public string OverlayCalibrationText => $"表示用の基準角度: {Service.Config.OverlayReferenceAngle:F1}°（自動回転の校正とは独立）";
    readonly Func<DateTime> clock;
    SensorSnapshot? angleComparisonReference;
    const string UnrecordedAngleComparison = "角度比較: 未記録";
    string angleComparisonText = UnrecordedAngleComparison;
    public string AngleComparisonText { get => angleComparisonText; private set => SetProperty(ref angleComparisonText, value); }
    public IRelayCommand CaptureAngleComparisonCommand { get; }
    public IRelayCommand ClearAngleComparisonCommand { get; }
    public ObservableCollection<string> Ports { get; } = [];
    MonitorOption? selected;
    string? selectedPath;
    public MonitorOption? SelectedMonitor { get => selected; set { if (value is not null) selectedPath = value.Identity.DevicePath; if (SetProperty(ref selected, value)) RotateCommand.NotifyCanExecuteChanged(); } }
    string status = "", connection = "", target = "", notice = "", diagnostics = "";
    bool autoEnabled, paused, startup, isError;
    public string Status { get => status; private set => SetProperty(ref status, value); }
    public string Connection { get => connection; private set => SetProperty(ref connection, value); }
    public string Target { get => target; private set => SetProperty(ref target, value); }
    public string Notice { get => notice; private set { if (SetProperty(ref notice, value)) OnPropertyChanged(nameof(HasNotice)); } }
    public bool HasNotice => Notice.Length > 0;
    public bool IsError { get => isError; private set => SetProperty(ref isError, value); }
    public string Diagnostics { get => diagnostics; private set => SetProperty(ref diagnostics, value); }
    public bool AutoEnabled { get => autoEnabled; set { if (value == autoEnabled) return; Service.SetEnabled(value); Refresh(); OnPropertyChanged(); } }
    public bool Startup { get => startup; set { if (value == startup) return; if (Service.SetStartup(value)) SetProperty(ref startup, value); else OnPropertyChanged(); } }
    public string PauseText => paused ? "自動回転を再開" : "一時停止";
    bool autoDetect, restore;
    string port = "";
    double baud, stable, cooldown;
    public bool AutoDetect { get => autoDetect; set { if (SetProperty(ref autoDetect, value)) OnPropertyChanged(nameof(ManualConnection)); } }
    public bool ManualConnection => !AutoDetect;
    public string Port { get => port; set => SetProperty(ref port, value); }
    public double Baud { get => baud; set => SetProperty(ref baud, value); }
    public double Stable { get => stable; set => SetProperty(ref stable, value); }
    public double Cooldown { get => cooldown; set => SetProperty(ref cooldown, value); }
    public bool Restore { get => restore; set => SetProperty(ref restore, value); }
    public IRelayCommand PauseCommand { get; }
    public IRelayCommand ResumeCommand { get; }
    public IRelayCommand<string> RotateCommand { get; }
    public IRelayCommand ApplySensorCommand { get; }
    public IRelayCommand ReloadSensorCommand { get; }
    public IRelayCommand ApplyKeysCommand { get; }
    public IRelayCommand ReloadKeysCommand { get; }
    public IRelayCommand RefreshPortsCommand { get; }
    public IRelayCommand ClearNoticeCommand { get; }
    public IAsyncRelayCommand CalibrateCommand { get; }
    public IRelayCommand IdentifyCommand { get; }
    internal MainViewModel(DesktopService service, Func<Task> calibrate, Func<ShortcutViewModel, Task> edit, Action identify,
        Func<DateTime>? clock = null)
    {
        Service = service;
        this.clock = clock ?? (() => DateTime.UtcNow);
        Layout = new LayoutViewModel(service);
        OverlayShortcut = new("数値表示", service.Config.OverlayHotkey, edit);
        ToggleOverlayCommand = new RelayCommand(service.ToggleOverlay, () => !service.Busy);
        CalibrateOverlayCommand = new RelayCommand(service.CalibrateOverlay, () => service.CanCalibrateOverlay);
        ResetOverlayCalibrationCommand = new RelayCommand(service.ResetOverlayCalibration, () => !service.Busy);
        CaptureAngleComparisonCommand = new RelayCommand(CaptureAngleComparison,
            () => !service.Busy && IsComparisonSample(service.Sample, this.clock()));
        ClearAngleComparisonCommand = new RelayCommand(ClearAngleComparison,
            () => !service.Busy && angleComparisonReference is not null);
        PauseCommand = new RelayCommand(service.TogglePause, () => !service.Busy && AutoEnabled);
        ResumeCommand = new RelayCommand(service.Resume, () => !service.Busy && AutoEnabled);
        RotateCommand = new RelayCommand<string>(s => { if (int.TryParse(s, out int direction)) service.Rotate(SelectedMonitor?.Identity, direction); },
            _ => !service.Busy && SelectedMonitor is not null);
        ApplySensorCommand = new RelayCommand(ApplySensor);
        ReloadSensorCommand = new RelayCommand(ReloadSensor);
        ApplyKeysCommand = new RelayCommand(() => service.ApplyKeys(Shortcuts.Select(h => h.Key).ToArray(), OverlayShortcut.Key));
        ReloadKeysCommand = new RelayCommand(() => { var keys = service.Config.Hotkeys; for (int i = 0; i < 4; i++) Shortcuts[i].Replace(keys[i]); OverlayShortcut.Replace(service.Config.OverlayHotkey); });
        RefreshPortsCommand = new RelayCommand(RefreshPorts);
        ClearNoticeCommand = new RelayCommand(() => service.Notify("", false));
        CalibrateCommand = new AsyncRelayCommand(calibrate, () => !service.Busy);
        IdentifyCommand = new RelayCommand(identify);
        string[] directions = ["横 0°", "縦 90°", "横 180°", "縦 270°"];
        for (int i = 0; i < 4; i++) Shortcuts.Add(new(directions[i], service.Config.Hotkeys[i], edit));
        startup = service.ReadStartup();
        ReloadSensor(); RefreshPorts(); Refresh();
        service.Changed += Refresh;
    }
    public void Refresh()
    {
        var config = Service.Config; var sample = Service.Sample;
        OnPropertyChanged(nameof(OverlayToggleText));
        ToggleOverlayCommand.NotifyCanExecuteChanged();
        CalibrateOverlayCommand.NotifyCanExecuteChanged();
        ResetOverlayCalibrationCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(OverlayCalibrationText));
        SetProperty(ref autoEnabled, config.AutoRotateEnabled, nameof(AutoEnabled));
        if (paused != config.AutoRotatePaused) { paused = config.AutoRotatePaused; OnPropertyChanged(nameof(PauseText)); }
        Status = Service.Status;
        DateTime now = clock();
        bool fresh = sample.IsFresh(now);
        Connection = fresh ? $"{sample.Port} 接続済み" : sample.Connection;
        Target = string.IsNullOrEmpty(config.SensorMonitorDevicePath) ? "自動回転の対象: 未設定・再校正が必要" : $"自動回転の対象: {config.SensorMonitorFriendlyName} / {config.SensorDeviceName}";
        Diagnostics = fresh ? $"{sample.Angle:F1}° / {sample.PacketsPerSecond:F1} Hz" : "有効なセンサー値がありません";
        UpdateAngleComparison(sample, fresh && !string.IsNullOrWhiteSpace(sample.Port));
        Notice = Service.Notice; IsError = Service.IsError;
        var incoming = Service.Monitors;
        if (!Monitors.Select(m => m.Identity).SequenceEqual(incoming))
        {
            string path = selectedPath ?? config.SensorMonitorDevicePath;
            Monitors.Clear(); foreach (var monitor in incoming) Monitors.Add(new(monitor));
            // Never silently switch the rotation target after disconnection.
            SelectedMonitor = Monitors.FirstOrDefault(m => DisplayIdentityResolver.PathsMatch(m.Identity.DevicePath, path));
        }
        PauseCommand.NotifyCanExecuteChanged(); ResumeCommand.NotifyCanExecuteChanged();
        RotateCommand.NotifyCanExecuteChanged(); CalibrateCommand.NotifyCanExecuteChanged();
    }
    void ReloadSensor()
    {
        var c = Service.Config;
        AutoDetect = c.SensorAutoDetect; Port = c.SensorPort; Baud = c.SensorBaudRate;
        Stable = c.SensorStableMilliseconds; Cooldown = c.ManualOverrideSeconds; Restore = c.RestoreOrientationEnabled;
    }
    void RefreshPorts()
    {
        try { Ports.Clear(); foreach (string p in System.IO.Ports.SerialPort.GetPortNames().Order()) Ports.Add(p); if (Port.Length > 0 && !Ports.Contains(Port)) Ports.Add(Port); }
        catch (Exception ex) { Service.Notify($"ポート一覧を取得できません: {ex.Message}"); }
    }
    void ApplySensor()
    {
        if ((!AutoDetect && string.IsNullOrWhiteSpace(Port)) || !ValidNumber(Baud, 4800, 230400) || !ValidNumber(Stable, 250, 5000) || !ValidNumber(Cooldown, 0, 300))
        { Service.Notify("接続先と数値の範囲を確認してください。空欄・小数は使用できません。"); return; }
        if (!Service.Commit(c => { c.SensorAutoDetect = AutoDetect; c.SensorPort = Port; c.SensorBaudRate = (int)Baud;
            c.SensorStableMilliseconds = (int)Stable; c.ManualOverrideSeconds = (int)Cooldown; c.RestoreOrientationEnabled = Restore; })) return;
        Service.RestartSensor(); Service.Notify("接続・動作設定を保存しました。", false);
    }
    internal static bool ValidNumber(double value, int min, int max) => double.IsFinite(value) && value >= min && value <= max && value == Math.Truncate(value);

    static bool IsComparisonSample(SensorSnapshot sample, DateTime now) =>
        sample.IsFresh(now) && !string.IsNullOrWhiteSpace(sample.Port);

    void CaptureAngleComparison()
    {
        if (Service.Busy) return;
        var sample = Service.Sample;
        bool valid = IsComparisonSample(sample, clock());
        if (valid) angleComparisonReference = sample;
        UpdateAngleComparison(sample, valid);
    }

    void ClearAngleComparison()
    {
        if (Service.Busy || angleComparisonReference is null) return;
        angleComparisonReference = null;
        AngleComparisonText = UnrecordedAngleComparison;
        ClearAngleComparisonCommand.NotifyCanExecuteChanged();
    }

    void UpdateAngleComparison(SensorSnapshot sample, bool valid)
    {
        if (angleComparisonReference is { } reference && valid && reference.ConnectionId == sample.ConnectionId &&
            string.Equals(reference.Port, sample.Port, StringComparison.OrdinalIgnoreCase))
        {
            double recorded = reference.Angle!.Value;
            double difference = OrientationDetector.NormalizeSigned(sample.Angle!.Value % 360d - recorded % 360d);
            // Remove floating-point noise before choosing the half-turn endpoint and rounding the display.
            const int comparisonPrecision = 12;
            difference = Math.Round(difference, comparisonPrecision);
            if (difference == 180d) difference = -180d;
            double differenceDisplay = Math.Round(difference, 1, MidpointRounding.AwayFromZero);
            double recordedDisplay = Math.Round(OrientationDetector.Normalize(recorded), comparisonPrecision);
            recordedDisplay = Math.Round(recordedDisplay, 1, MidpointRounding.AwayFromZero) % 360d;
            AngleComparisonText = FormattableString.Invariant(
                $"記録角度: {recordedDisplay:F1}°\n記録との差: {differenceDisplay:+0.0;−0.0;0.0}°");
        }
        else
        {
            angleComparisonReference = null;
            AngleComparisonText = UnrecordedAngleComparison;
        }
        CaptureAngleComparisonCommand.NotifyCanExecuteChanged();
        ClearAngleComparisonCommand.NotifyCanExecuteChanged();
    }
}
