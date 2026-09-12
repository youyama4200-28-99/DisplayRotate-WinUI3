using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace DisplayRotate.Modern;

// No visible WinForms controls: NativeWindow/NotifyIcon only provide Win32 integration.
internal sealed class DesktopService : Forms.NativeWindow, IDisposable
{
    readonly SettingsSession settings;
    readonly SerialOrientationMonitor sensor = new();
    readonly AutoRotationController rotation = new();
    readonly Forms.NotifyIcon tray = new();
    readonly System.Drawing.Icon icon;
    readonly bool preview;
    readonly Func<IReadOnlyList<MonitorIdentity>> readMonitors;
    DateTime nextRefresh, lastApply, restoreDue = DateTime.MaxValue;
    int interactions;
    bool disposed;
    public event Action? OpenRequested;
    public event Action? Changed;
    public event Action? AppearanceChanged;
    public AppConfig Config => settings.Current.Copy();
    public SensorSnapshot Sample => sensor.Snapshot;
    public IReadOnlyList<MonitorIdentity> Monitors { get; private set; } = [];
    public string Notice { get; private set; } = "";
    public bool IsError { get; private set; }
    public string Status { get; private set; } = "";
    public bool Busy => interactions > 0;
    public DesktopService(bool preview, Func<IReadOnlyList<MonitorIdentity>>? readMonitors = null)
    {
        this.preview = preview;
        this.readMonitors = readMonitors ?? DisplayIdentityResolver.GetActiveIdentities;
        settings = new(preview ? new AppConfig() : AppConfig.Load(), c => { if (!preview) c.Save(); });
        icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? (System.Drawing.Icon)System.Drawing.SystemIcons.Application.Clone();
        if (!preview)
        {
            CreateHandle(new Forms.CreateParams { Caption = "DisplayRotate.MessageHost" });
            tray.Icon = icon; tray.Text = "DisplayRotate";
            tray.MouseClick += (_, _) => OpenRequested?.Invoke();
            tray.Visible = true;
            RegisterCurrent();
            RestartSensor();
        }
        Tick();
    }
    public void Notify(string text, bool error = true)
    {
        Notice = text; IsError = error;
        tray.Text = error && text.Length > 0 ? "DisplayRotate: 要確認" : "DisplayRotate";
        Changed?.Invoke();
    }
    public bool Commit(Action<AppConfig> edit)
    {
        if (!settings.TryUpdate(edit, out string error)) { Notify($"保存できません。以前の設定を保持しています。{error}"); return false; }
        Changed?.Invoke(); return true;
    }
    public void SetEnabled(bool enabled) { if (Busy) return; if (Commit(c => c.AutoRotateEnabled = enabled)) RestartSensor(); }
    public void TogglePause()
    {
        if (Busy) return;
        if (Commit(c => c.AutoRotatePaused = !c.AutoRotatePaused)) rotation.Reset();
    }
    public void Resume()
    {
        if (Busy) return;
        if (!Config.AutoRotateEnabled) { Notify("先に自動回転を有効にしてください。"); return; }
        if (Commit(c => c.AutoRotatePaused = false)) rotation.ResumeNow();
    }
    public void RestartSensor()
    {
        sensor.Stop(); rotation.Configure(Config.SensorStableMilliseconds); restoreDue = DateTime.MaxValue;
        if (!preview && Config.AutoRotateEnabled) sensor.Start(Config.SensorPort, Config.SensorBaudRate, Config.SensorAutoDetect);
    }
    public IDisposable BeginInteraction(bool needsSensor)
    {
        if (Busy) throw new InvalidOperationException("別の操作が進行中です。");
        interactions++; rotation.Reset(); Unregister();
        if (needsSensor && !preview && !Config.AutoRotateEnabled) sensor.Start(Config.SensorPort, Config.SensorBaudRate, Config.SensorAutoDetect);
        return new Scope(() =>
        {
            interactions--; rotation.Reset();
            if (!Config.AutoRotateEnabled) sensor.Stop();
            RegisterCurrent();
        });
    }
    sealed class Scope(Action release) : IDisposable
    {
        Action? action = release;
        public void Dispose() => Interlocked.Exchange(ref action, null)?.Invoke();
    }
    public bool SaveCalibration(MonitorIdentity selected, double reference, int direction)
    {
        string device = DisplayIdentityResolver.ResolveGdiName(selected.DevicePath, "");
        if (string.IsNullOrWhiteSpace(selected.DevicePath) || string.IsNullOrWhiteSpace(device) ||
            !DisplayIdentityResolver.TryGetIdentity(device, out var current) || !DisplayIdentityResolver.PathsMatch(current.DevicePath, selected.DevicePath))
        { Notify("校正中に対象画面が切断・変更されました。保存していません。"); return false; }
        if (!double.IsFinite(reference) || direction is not (1 or -1)) { Notify("校正値が無効です。"); return false; }
        bool ok = Commit(c => { c.SensorMonitorDevicePath = current.DevicePath; c.SensorDeviceName = current.GdiDeviceName;
            c.SensorMonitorFriendlyName = current.FriendlyName; c.SensorReferenceAngle = reference; c.SensorDirection = direction; });
        if (ok) Notify("校正を保存しました。", false);
        return ok;
    }
    public bool ApplyKeys(Hotkey[] keys)
    {
        if (!AppConfig.ValidateHotkeys(keys)) { Notify("キーが未設定、または他の方向と重複しています。"); return false; }
        Unregister();
        if (!Register(keys, out int conflict))
        {
            Unregister(); bool restored = RegisterCurrent();
            Notify(restored ? $"{conflict + 1}番目のキーを登録できません。以前の設定に戻しました。" : "新旧どちらのキーも登録できません。別のキーを設定してください。");
            return false;
        }
        if (!Commit(c => c.Hotkeys = keys.Select(h => h.Copy()).ToArray())) { Unregister(); RegisterCurrent(); return false; }
        Notify("ショートカットを保存しました。", false); return true;
    }
    bool Register(Hotkey[] keys, out int conflict)
    {
        conflict = -1;
        if (preview) return true;
        for (int i = 0; i < 4; i++)
            if (!Native.RegisterHotKey(Handle, i + 1, keys[i].NativeModifiers | Native.MOD_NOREPEAT, (uint)keys[i].Key)) { conflict = i; return false; }
        return true;
    }
    bool RegisterCurrent()
    {
        if (Register(Config.Hotkeys, out int conflict)) return true;
        Unregister(); Notify($"{conflict + 1}番目のショートカットが使用中、または登録できません。"); return false;
    }
    void Unregister() { if (!preview && Handle != IntPtr.Zero) for (int i = 1; i <= 4; i++) Native.UnregisterHotKey(Handle, i); }
    public void Rotate(MonitorIdentity? selected, int orientation)
    {
        if (Busy || preview) return;
        if (selected is null) { Notify("回転する画面を選択してください。"); return; }
        string device = DisplayIdentityResolver.ResolveGdiName(selected.Value.DevicePath, selected.Value.GdiDeviceName);
        if (string.IsNullOrWhiteSpace(device)) { Notify("選択した画面は接続されていません。"); return; }
        lastApply = DateTime.UtcNow;
        var result = DisplayRotation.RotateDevice(device, orientation);
        if (result.Success) rotation.ManualRotation(DateTime.UtcNow, Config.ManualOverrideSeconds);
        Notify(result.Message, !result.Success);
    }
    public void Tick()
    {
        var now = DateTime.UtcNow; var config = Config;
        if (now >= nextRefresh) { Monitors = readMonitors(); nextRefresh = now.AddSeconds(1); }
        rotation.Gate.Paused = config.AutoRotatePaused;
        if (now >= restoreDue) { restoreDue = DateTime.MaxValue; if (config.RestoreOrientationEnabled) rotation.Reset(); }
        bool missing = string.IsNullOrWhiteSpace(config.SensorMonitorDevicePath) ||
            string.IsNullOrWhiteSpace(DisplayIdentityResolver.ResolveFrom(Monitors, config.SensorMonitorDevicePath, ""));
        var sample = Sample;
        int? candidate = rotation.Evaluate(sample, now, config.AutoRotateEnabled, preview || Busy || missing, config.SensorReferenceAngle, config.SensorDirection);
        if (candidate is int orientation)
        {
            string device = DisplayIdentityResolver.ResolveGdiName(config.SensorMonitorDevicePath, "");
            lastApply = now;
            var result = device.Length == 0 ? new DisplayRotation.Result(false, "校正した画面が見つかりません。") : DisplayRotation.RotateDevice(device, orientation, preserveCursor: false);
            rotation.Acknowledge(orientation, result.Success, DateTime.UtcNow);
            if (!result.Success) Notify(result.Message);
        }
        int remaining = rotation.Gate.RemainingSeconds(now);
        Status = Busy ? "校正・キー編集中のため停止" : !config.AutoRotateEnabled ? "自動回転は無効" : config.AutoRotatePaused ? "一時停止中" :
            remaining > 0 ? $"手動操作を優先中（あと{remaining}秒）" : missing ? "対象画面の選択・校正が必要です" :
            !sample.IsFresh(now) ? "センサーの有効値を待っています" : rotation.AppliedOrientation is int applied ? $"自動回転中 / {applied * 90}°" : "姿勢の安定を確認中";
        Changed?.Invoke();
    }
    protected override void WndProc(ref Forms.Message m)
    {
        if (m.Msg is 0x001A or 0x031A or 0x0320) AppearanceChanged?.Invoke();
        if (m.Msg == 0x0219 && m.WParam.ToInt32() is 7 or 0x8000 or 0x8004)
        { sensor.NotifyDevicesChanged(); rotation.Reset(); }
        if (m.Msg == 0x0312 && !Busy && !preview)
        {
            int direction = m.WParam.ToInt32() - 1;
            if (direction is >= 0 and <= 3)
            {
                lastApply = DateTime.UtcNow;
                var result = DisplayRotation.RotateAtCursor(direction);
                if (result.Success) rotation.ManualRotation(DateTime.UtcNow, Config.ManualOverrideSeconds);
                else Notify(result.Message);
            }
        }
        else if (m.Msg is 0x007E or 0x0219 || (m.Msg == 0x0218 && m.WParam.ToInt32() == 0x12))
        {
            nextRefresh = DateTime.MinValue;
            if (DateTime.UtcNow - lastApply > TimeSpan.FromSeconds(2)) restoreDue = DateTime.UtcNow.AddMilliseconds(1200);
        }
        base.WndProc(ref m);
    }
    public bool ReadStartup()
    {
        if (preview) return false;
        try { using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"); return key?.GetValue("DisplayRotate") is string; }
        catch (Exception ex) { Notify($"自動起動の状態を読めません: {ex.Message}"); return false; }
    }
    public bool SetStartup(bool enabled)
    {
        if (preview) return true;
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
            if (enabled) key.SetValue("DisplayRotate", $"\"{Environment.ProcessPath}\""); else key.DeleteValue("DisplayRotate", false);
            return true;
        }
        catch (Exception ex) { Notify($"自動起動を変更できません: {ex.Message}"); return false; }
    }
    public void Dispose()
    {
        if (disposed) return; disposed = true;
        sensor.Dispose(); Unregister(); tray.Dispose(); icon.Dispose();
        if (Handle != IntPtr.Zero) DestroyHandle();
    }
    internal void RefreshDisplays() { nextRefresh = DateTime.MinValue; Tick(); }
}
