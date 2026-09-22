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
    Forms.ContextMenuStrip? trayMenu;
    readonly Func<SensorSnapshot>? readSample;
    bool exitRequested;
    readonly Func<IReadOnlyList<LayoutScreen>> readLayout;
    RotationLayout? pendingLayout;
    LayoutStabilityWindow? layoutStability;
    bool layoutFaulted;
    internal IReadOnlyList<LayoutScreen> ReadLayout() => readLayout();
    readonly System.Drawing.Icon icon;
    readonly bool preview;
    readonly Func<IReadOnlyList<MonitorIdentity>> readMonitors;
    readonly Func<int, Hotkey, bool>? registerKey;
    readonly Action<int>? unregisterKey;
    DateTime nextRefresh, lastApply, restoreDue = DateTime.MaxValue;
    int interactions;
    bool disposed;
    bool interactionNeedsSensor;
    public bool OverlayVisible { get; private set; }
    internal bool SensorRequired => Config.AutoRotateEnabled || OverlayVisible || interactionNeedsSensor;
    public event Action? OpenRequested;
    public event Action? ExitRequested;
    public event Action? Changed;
    public event Action? AppearanceChanged;
    public AppConfig Config => settings.Current.Copy();
    public SensorSnapshot Sample => readSample?.Invoke() ?? sensor.Snapshot;
    public IReadOnlyList<MonitorIdentity> Monitors { get; private set; } = [];
    public string Notice { get; private set; } = "";
    public bool IsError { get; private set; }
    public string Status { get; private set; } = "";
    public bool Busy => interactions > 0;
    public DesktopService(bool preview, Func<IReadOnlyList<MonitorIdentity>>? readMonitors = null,
        Func<int, Hotkey, bool>? registerKey = null, Action<int>? unregisterKey = null, Func<SensorSnapshot>? readSample = null,
        Func<IReadOnlyList<LayoutScreen>>? readLayout = null)
    {
        this.preview = preview;
        this.readMonitors = readMonitors ?? DisplayIdentityResolver.GetActiveIdentities;
        this.registerKey = registerKey; this.unregisterKey = unregisterKey;
        this.readSample = readSample;
        this.readLayout = readLayout ?? LayoutTopology.Capture;
        settings = new(preview ? new AppConfig() : AppConfig.Load(), c => { if (!preview) c.Save(); });
        icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? (System.Drawing.Icon)System.Drawing.SystemIcons.Application.Clone();
        if (!preview)
        {
            CreateHandle(new Forms.CreateParams { Caption = "DisplayRotate.MessageHost" });
            tray.Icon = icon; tray.Text = "DisplayRotate";
            tray.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) OpenRequested?.Invoke(); };
            trayMenu = CreateTrayMenu(); tray.ContextMenuStrip = trayMenu;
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
    internal Forms.ContextMenuStrip CreateTrayMenu()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("設定を開く", null, (_, _) => OpenRequested?.Invoke());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("終了", null, (_, _) => RequestExit());
        return menu;
    }
    public void RequestExit()
    {
        if (disposed || exitRequested) return;
        exitRequested = true; ExitRequested?.Invoke();
    }
    public bool CanCalibrateOverlay => !Busy && !disposed && Sample.IsFresh(DateTime.UtcNow);
    public void CalibrateOverlay()
    {
        if (Busy || disposed) return;
        var sample = Sample;
        if (!sample.IsFresh(DateTime.UtcNow)) { Notify("有効なセンサー値がありません。数値表示を開き、接続後に姿勢を静止させてください。"); return; }
        if (Commit(c => c.OverlayReferenceAngle = ((sample.Angle!.Value % 360) + 360) % 360))
            Notify("現在の姿勢を表示角度の0°として保存しました。自動回転の校正は変更していません。", false);
    }
    public void ResetOverlayCalibration()
    {
        if (Busy || disposed) return;
        if (Commit(c => c.OverlayReferenceAngle = 0)) Notify("表示角度の補正を解除しました。", false);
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
        if (!preview && SensorRequired) sensor.Start(Config.SensorPort, Config.SensorBaudRate, Config.SensorAutoDetect);
    }
    public void ToggleOverlay()
    {
        if (Busy || disposed) return;
        bool needed = SensorRequired;
        OverlayVisible = !OverlayVisible;
        if (needed != SensorRequired) RestartSensor();
        Changed?.Invoke();
    }
    public void HideOverlay()
    {
        if (!OverlayVisible) return;
        OverlayVisible = false;
        if (!SensorRequired) sensor.Stop();
        Changed?.Invoke();
    }
    public IDisposable BeginInteraction(bool needsSensor)
    {
        if (Busy) throw new InvalidOperationException("別の操作が進行中です。");
        bool needed = SensorRequired;
        interactions++; interactionNeedsSensor = needsSensor; rotation.Reset(); Unregister();
        if (!needed && SensorRequired) RestartSensor();
        return new Scope(() =>
        {
            interactions--; interactionNeedsSensor = false; rotation.Reset();
            if (!SensorRequired) sensor.Stop();
            if (!disposed) RegisterCurrent();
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
    internal static bool ValidOverlayKey(Hotkey? key) => key is not null && (int)key.Key is > 0 and <= 255 &&
        key.Key is not (Keys.Escape or Keys.ShiftKey or Keys.ControlKey or Keys.Menu or Keys.LWin or Keys.RWin or
            Keys.LShiftKey or Keys.RShiftKey or Keys.LControlKey or Keys.RControlKey or Keys.LMenu or Keys.RMenu);
    public bool ApplyKeys(Hotkey[] keys, Hotkey? overlayKey = null)
    {
        overlayKey ??= Config.OverlayHotkey;
        if (!AppConfig.ValidateHotkeys(keys) || !ValidOverlayKey(overlayKey) || keys.Any(k => k.Signature == overlayKey.Signature))
        { Notify("キーが未設定、無効、または数値表示を含む他の操作と重複しています。"); return false; }
        Unregister();
        if (!Register(keys, overlayKey, out int conflict))
        {
            Unregister(); bool restored = RegisterCurrent();
            Notify(restored ? $"{conflict + 1}番目のキーを登録できません。以前の設定に戻しました。" : "新旧どちらのキーも登録できません。別のキーを設定してください。");
            return false;
        }
        if (!Commit(c => { c.Hotkeys = keys.Select(h => h.Copy()).ToArray(); c.OverlayHotkey = overlayKey.Copy(); })) { Unregister(); RegisterCurrent(); return false; }
        Notify("ショートカットを保存しました。", false); return true;
    }
    bool Register(Hotkey[] keys, Hotkey? overlayKey, out int conflict)
    {
        conflict = -1;
        for (int i = 0; i < 4; i++)
            if (!RegisterKey(i + 1, keys[i])) { conflict = i; return false; }
        if (overlayKey is not null && (!ValidOverlayKey(overlayKey) || keys.Any(k => k.Signature == overlayKey.Signature) ||
            !RegisterKey(5, overlayKey))) { conflict = 4; return false; }
        return true;
    }
    bool RegisterKey(int id, Hotkey key) => registerKey?.Invoke(id, key) ??
        (preview || Native.RegisterHotKey(Handle, id, key.NativeModifiers | Native.MOD_NOREPEAT, (uint)key.Key));
    bool RegisterCurrent()
    {
        if (Register(Config.Hotkeys, Config.OverlayHotkey, out int conflict)) return true;
        if (conflict == 4) { Notify("数値表示のショートカットを登録できません。設定画面で変更してください。回転キーは引き続き利用できます。"); return false; }
        Unregister(); Notify($"{conflict + 1}番目のショートカットが使用中、または登録できません。"); return false;
    }
    void Unregister()
    {
        for (int i = 1; i <= 5; i++)
            if (unregisterKey is not null) unregisterKey(i);
            else if (!preview && Handle != IntPtr.Zero) Native.UnregisterHotKey(Handle, i);
    }
    public void Rotate(MonitorIdentity? selected, int orientation)
    {
        if (Busy || preview) return;
        if (selected is null) { Notify("回転する画面を選択してください。"); return; }
        string device = DisplayIdentityResolver.ResolveGdiName(selected.Value.DevicePath, selected.Value.GdiDeviceName);
        if (string.IsNullOrWhiteSpace(device)) { Notify("選択した画面は接続されていません。"); return; }
        pendingLayout = null; lastApply = DateTime.UtcNow;
        var result = DisplayRotation.RotateDevice(device, orientation);
        if (result.Success) rotation.ManualRotation(DateTime.UtcNow, Config.ManualOverrideSeconds);
        Notify(result.Message, !result.Success);
        if (result.Success) QueueLayout(selected.Value.DevicePath, orientation);
    }
    void QueueLayout(string targetPath, int orientation)
    {
        var config = Config;
        if (!config.RotationLayoutsEnabled || layoutFaulted) return;
        pendingLayout = (config.RotationLayouts ?? []).FirstOrDefault(p => p is not null &&
            LayoutRules.Matches(p, targetPath, orientation, readMonitors().Select(m => m.DevicePath)));
        layoutStability = new(DateTime.UtcNow);
    }
    internal void SetLayoutsEnabled(bool enabled)
    {
        if (Busy) return;
        if (Commit(c => c.RotationLayoutsEnabled = enabled)) { pendingLayout = null; layoutFaulted = false; }
    }
    internal void StopLayout(string error)
    {
        pendingLayout = null; layoutFaulted = true;
        Commit(c => c.RotationLayoutsEnabled = false);
        Notify("配置適用を安全のため停止しました。" + error + " 設定を確認するまで再度有効にしないでください。");
    }
    public void Tick()
    {
        var now = DateTime.UtcNow; var config = Config;
        if (pendingLayout is not null && layoutStability is not null)
        {
            if (preview || !config.RotationLayoutsEnabled || layoutFaulted) pendingLayout = null;
            else if (layoutStability.Expired(now)) StopLayout("8秒以内に表示構成の安定を確認できませんでした。");
            else if (Busy) layoutStability.Reset();
            else
            {
                try
                {
                    var state = LayoutTopology.Read();
                    var target = state.Screens.FirstOrDefault(s => DisplayIdentityResolver.PathsMatch(s.DevicePath, pendingLayout.TargetPath));
                    if (!LayoutRules.Matches(pendingLayout, pendingLayout.TargetPath, pendingLayout.Orientation, state.Screens.Select(s => s.DevicePath)) || target?.Orientation != pendingLayout.Orientation)
                        StopLayout("接続画面または回転方向が変わりました。");
                    else if (layoutStability.Observe(state, now))
                    {
                        var layout = pendingLayout; pendingLayout = null; lastApply = now;
                        string error = LayoutTopology.Apply(layout, expected: state);
                        if (error.Length != 0) StopLayout(error);
                    }
                }
                catch (Exception ex) when (ex is InvalidOperationException or OverflowException) { StopLayout(ex.Message); }
            }
        }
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
            pendingLayout = null; lastApply = now;
            var result = device.Length == 0 ? new DisplayRotation.Result(false, "校正した画面が見つかりません。") : DisplayRotation.RotateDevice(device, orientation, preserveCursor: false);
            rotation.Acknowledge(orientation, result.Success, DateTime.UtcNow);
            if (!result.Success) Notify(result.Message);
            else QueueLayout(config.SensorMonitorDevicePath, orientation);
        }
        int remaining = rotation.Gate.RemainingSeconds(now);
        Status = Busy ? "校正・キー編集中のため停止" : !config.AutoRotateEnabled ? "自動回転は無効" : config.AutoRotatePaused ? "一時停止中" :
            remaining > 0 ? $"手動操作を優先中（あと{remaining}秒）" : missing ? "対象画面の選択・校正が必要です" :
            !sample.IsFresh(now) ? "センサーの有効値を待っています" : rotation.AppliedOrientation is int applied ? $"自動回転中 / {applied * 90}°" : "姿勢の安定を確認中";
        Changed?.Invoke();
    }
    protected override void WndProc(ref Forms.Message m)
    {
        if (m.Msg is 0x007E or 0x0219 or 0x0218) layoutStability?.Reset();
        if (m.Msg is 0x001A or 0x031A or 0x0320) AppearanceChanged?.Invoke();
        if (m.Msg == 0x0219 && m.WParam.ToInt32() is 7 or 0x8000 or 0x8004)
        { sensor.NotifyDevicesChanged(); rotation.Reset(); }
        if (m.Msg == 0x0312 && !Busy && !preview)
        {
            if (m.WParam.ToInt32() == 5) { ToggleOverlay(); return; }
            int direction = m.WParam.ToInt32() - 1;
            if (direction is >= 0 and <= 3)
            {
                pendingLayout = null; lastApply = DateTime.UtcNow;
                Native.GetCursorPos(out var cursor);
                var monitor = Native.MonitorFromPoint(cursor, Native.MONITOR_DEFAULTTOPRIMARY);
                var info = new Native.MONITORINFOEX { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.MONITORINFOEX>() };
                if (!Native.GetMonitorInfo(monitor, ref info)) { Notify("操作対象の画面を取得できません。"); return; }
                DisplayIdentityResolver.TryGetIdentity(info.szDevice, out var identity);
                var result = DisplayRotation.RotateDevice(info.szDevice, direction);
                if (result.Success) rotation.ManualRotation(DateTime.UtcNow, Config.ManualOverrideSeconds);
                else Notify(result.Message);
                if (result.Success && !string.IsNullOrWhiteSpace(identity.DevicePath)) QueueLayout(identity.DevicePath, direction);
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
        sensor.Dispose(); Unregister(); tray.Dispose(); trayMenu?.Dispose(); icon.Dispose();
        if (Handle != IntPtr.Zero) DestroyHandle();
    }
    internal void RefreshDisplays() { nextRefresh = DateTime.MinValue; Tick(); }
}
