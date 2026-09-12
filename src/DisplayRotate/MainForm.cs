using System.IO.Ports;
using Microsoft.Win32;

namespace DisplayRotate;

internal sealed class MainForm : Form
{
    const int WM_HOTKEY = 0x0312, WM_DISPLAYCHANGE = 0x007E, WM_DEVICECHANGE = 0x0219, WM_POWERBROADCAST = 0x0218;
    readonly bool preview;
    readonly SettingsSession settings;
    readonly NotifyIcon tray = new();
    readonly Icon appIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? (Icon)SystemIcons.Application.Clone();
    readonly SerialOrientationMonitor sensor = new();
    readonly AutoRotationController rotation = new();
    readonly NoticeState notice = new();
    readonly System.Windows.Forms.Timer timer = new() { Interval = 100 };
    readonly ToolStripMenuItem pauseMenu = new("一時停止");
    readonly Label targetStatus = Ui.Label(), connectionStatus = Ui.Label(), rotationStatus = Ui.Label();
    readonly Label noticeLabel = Ui.Label(), diagnostics = Ui.Label();
    readonly CheckBox autoEnabled = new() { Text = "自動回転を有効にする（即時保存）", AutoSize = true };
    readonly CheckBox autoDetect = new() { Text = "Picoを自動検出", AutoSize = true };
    readonly CheckBox restore = new() { Text = "スリープ・表示構成変更後にセンサーの向きへ戻す", AutoSize = true };
    readonly ComboBox ports = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150, AccessibleName = "手動接続先COMポート" };
    readonly NumericUpDown baud = new() { Minimum = 4800, Maximum = 230400, Increment = 9600, Width = 150, AccessibleName = "通信速度" };
    readonly NumericUpDown stable = new() { Minimum = 250, Maximum = 5000, Increment = 250, Width = 150, AccessibleName = "安定待ち時間 ミリ秒" };
    readonly NumericUpDown cooldown = new() { Minimum = 0, Maximum = 300, Increment = 5, Width = 150, AccessibleName = "手動操作を優先する時間 秒" };
    readonly Hotkey[] editedKeys;
    readonly TextBox[] keyDisplays = new TextBox[4];
    readonly ErrorProvider keyErrors = new();
    readonly TabControl tabs = new() { Dock = DockStyle.Fill };
    readonly Button pauseButton, resumeButton;
    readonly FlowLayoutPanel noticePanel;
    QuickRotationForm? quick;
    IReadOnlyList<MonitorIdentity> monitors = [];
    int interactionDepth;
    bool syncing, hotkeysRegistered;
    DateTime lastApply, nextMonitorRefresh, nextQuickInspect, restoreDue = DateTime.MaxValue;
    AppConfig Config => settings.Current;

    // Preview mode constructs the real controls without registering keys, touching
    // user settings, opening serial ports or changing displays (used by UI smoke tests).
    internal MainForm(AppConfig? initial = null, bool preview = false)
    {
        this.preview = preview;
        settings = new(initial ?? AppConfig.Load(), candidate => { if (!preview) candidate.Save(); });
        editedKeys = Config.Hotkeys.Select(h => h.Copy()).ToArray();
        rotation.Gate.Paused = Config.AutoRotatePaused;
        rotation.Configure(Config.SensorStableMilliseconds);
        Text = "DisplayRotate 設定";
        Icon = appIcon;
        ClientSize = new Size(660, 760);
        MinimumSize = new Size(640, 640);
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Font;
        keyErrors.ContainerControl = this;
        keyErrors.BlinkStyle = ErrorBlinkStyle.NeverBlink;
        pauseButton = Ui.Button("一時停止", TogglePause);
        resumeButton = Ui.Button("今すぐ自動回転に戻す", ResumeNow, 210);
        noticePanel = Ui.Row(noticeLabel, Ui.Button("閉じる", () => { notice.Clear(); RenderNotice(); }, 70));
        noticePanel.Visible = false;

        var title = Ui.Label("DisplayRotate"); title.Font = new Font(Font.FontFamily, 18, FontStyle.Bold);
        var header = Ui.Column(title, targetStatus, connectionStatus, rotationStatus);
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 4 };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.Controls.Add(header, 0, 0); root.Controls.Add(noticePanel, 0, 1); root.Controls.Add(tabs, 0, 2);
        root.Controls.Add(Ui.Row(Ui.Button("画面を回転", ShowQuick), Ui.Button("通知領域へ閉じる", Hide)), 0, 3);
        Controls.Add(root);
        BuildSensorPage(); BuildKeysPage(); BuildGeneralPage();

        var menu = new ContextMenuStrip();
        menu.Items.Add("画面を回転", null, (_, _) => ShowQuick());
        menu.Items.Add(pauseMenu); pauseMenu.Click += (_, _) => TogglePause();
        menu.Items.Add("今すぐ自動回転に戻す", null, (_, _) => ResumeNow());
        menu.Items.Add("設定を開く", null, (_, _) => ShowSettings());
        menu.Items.Add("終了", null, (_, _) => Application.Exit());
        tray.Icon = appIcon; tray.Text = "DisplayRotate"; tray.ContextMenuStrip = menu;
        tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowQuick(); };
        Shown += (_, _) =>
        {
            if (preview) return;
            tray.Visible = true;
            RegisterCurrentKeys();
            RestartSensor();
            RefreshMonitors();
            timer.Start();
            if (Config.FirstRun) Commit(c => c.FirstRun = false);
            else Hide();
        };
        timer.Tick += (_, _) => TickState();
        FormClosing += (_, e) =>
        {
            if (!preview && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); }
        };
        UpdateStatus(SensorSnapshot.Empty("センサー監視は停止中です。"), DateTime.UtcNow);
    }

    void AddPage(string title, params Control[] controls)
    {
        var page = new TabPage(title) { AutoScroll = true, Padding = new Padding(8) };
        page.Controls.Add(Ui.Column(controls)); tabs.TabPages.Add(page);
    }
    void BuildSensorPage()
    {
        autoEnabled.Checked = Config.AutoRotateEnabled;
        autoEnabled.CheckedChanged += (_, _) =>
        {
            if (syncing) return;
            if (Commit(c => c.AutoRotateEnabled = autoEnabled.Checked)) RestartSensor();
            SyncRuntimeControls();
        };
        autoDetect.Checked = Config.SensorAutoDetect;
        restore.Checked = Config.RestoreOrientationEnabled;
        baud.Value = Math.Clamp(Config.SensorBaudRate, 4800, 230400);
        stable.Value = Math.Clamp(Config.SensorStableMilliseconds, 250, 5000);
        cooldown.Value = Math.Clamp(Config.ManualOverrideSeconds, 0, 300);
        RefreshPorts();
        autoDetect.CheckedChanged += (_, _) => { ports.Enabled = !autoDetect.Checked; baud.Enabled = !autoDetect.Checked; };
        ports.Enabled = baud.Enabled = !autoDetect.Checked;
        var details = new GroupBox { Text = "接続・動作の詳細（［適用］で保存）", AutoSize = true, Visible = false };
        details.Controls.Add(Ui.Column(autoDetect, Ui.Label("自動検出は識別パケット対応Pico用です。旧ファームウェア・WitMotionは手動接続を選んでください。"),
            Ui.Row(Ui.Label("COMポート"), ports, Ui.Button("ポート更新", RefreshPorts)),
            Ui.Row(Ui.Label("通信速度 (bps)"), baud), Ui.Row(Ui.Label("安定待ち (ms)"), stable),
            Ui.Row(Ui.Label("手動操作を優先 (秒)"), cooldown), restore,
            Ui.Button("接続・動作設定を適用", ApplySensorDraft, 230), diagnostics));
        // Keep the GroupBox caption clear of the first control.
        details.Padding = new Padding(4, 22, 4, 4);
        var toggleDetails = Ui.Button("接続・動作の詳細を表示", () => details.Visible = !details.Visible, 230);
        AddPage("自動回転", autoEnabled, Ui.Row(pauseButton, resumeButton),
            Ui.Label("一時停止は再起動後も保持します。手動回転の後は指定秒数だけ自動回転を待機します。"),
            Ui.Button("対象画面の選択・校正", Calibrate, 240),
            Ui.Label("初回は、対象画面を選択 → 横向きで静止 → 右へ90°回転 → 完了の順に設定します。"),
            toggleDetails, details);
    }
    void BuildKeysPage()
    {
        var rows = new List<Control> { Ui.Label("ショートカットはマウスポインターがある画面を回転します。\n［変更］で編集し、最後に［ショートカットを適用］で保存してください。") };
        for (int i = 0; i < 4; i++)
        {
            int index = i;
            var label = Ui.Label(Ui.Directions[i]); label.MinimumSize = new Size(100, 28);
            keyDisplays[i] = new TextBox { ReadOnly = true, Width = 235, Text = editedKeys[i].ToString(),
                AccessibleName = $"{Ui.Directions[i]}のショートカット", Margin = new Padding(4, 9, 24, 4) };
            rows.Add(Ui.Row(label, keyDisplays[i], Ui.Button("変更", () => EditKey(index), 80)));
        }
        rows.Add(Ui.Row(Ui.Button("ショートカットを適用", ApplyKeys, 220), Ui.Button("編集を取り消す", () =>
        { for (int i = 0; i < 4; i++) { editedKeys[i] = Config.Hotkeys[i].Copy(); keyDisplays[i].Text = editedKeys[i].ToString(); } ValidateEditedKeys(); })));
        AddPage("ショートカット", rows.ToArray());
    }
    void BuildGeneralPage()
    {
        var startup = new CheckBox { Text = "Windowsログオン時に起動する（即時反映）", AutoSize = true };
        if (!preview)
        {
            try { startup.Checked = IsStartupEnabled(); }
            catch (Exception ex) { ShowNotice($"自動起動の状態を読めません: {ex.Message}"); }
        }
        bool startupSync = false;
        startup.CheckedChanged += (_, _) =>
        {
            if (preview || startupSync) return;
            try { SetStartup(startup.Checked); }
            catch (Exception ex)
            {
                startupSync = true; startup.Checked = !startup.Checked; startupSync = false;
                ShowNotice($"自動起動を変更できません: {ex.Message}");
            }
        };
        AddPage("一般", startup, Ui.Label("閉じるボタンは通知領域への格納です。終了するには通知領域の右クリックメニューを使います。"),
            Ui.Label("トレイの左クリックでクイック操作が開きます。画面ボタンは選択したモニターを回転します。"),
            Ui.Label("DisplayRotate / Windows 11\n設定はユーザーのAppDataに保存します。外部通信・テレメトリはありません。"));
    }

    bool Commit(Action<AppConfig> edit)
    {
        if (settings.TryUpdate(edit, out string error)) return true;
        ShowNotice($"保存できませんでした。以前の設定を保持しています。{error}");
        return false;
    }
    void SyncRuntimeControls()
    {
        syncing = true; autoEnabled.Checked = Config.AutoRotateEnabled; syncing = false;
        rotation.Gate.Paused = Config.AutoRotatePaused;
        pauseButton.Text = pauseMenu.Text = Config.AutoRotatePaused ? "自動回転を再開" : "一時停止";
        pauseMenu.Checked = Config.AutoRotatePaused;
    }
    void TogglePause()
    {
        if (interactionDepth > 0) return;
        if (Commit(c => c.AutoRotatePaused = !c.AutoRotatePaused)) rotation.Reset();
        SyncRuntimeControls();
        UpdateStatus(sensor.Snapshot, DateTime.UtcNow);
    }
    void ResumeNow()
    {
        if (interactionDepth > 0) return;
        if (!Config.AutoRotateEnabled) { ShowNotice("自動回転が無効です。設定で有効にしてください。"); return; }
        if (Commit(c => c.AutoRotatePaused = false)) rotation.ResumeNow();
        SyncRuntimeControls();
        UpdateStatus(sensor.Snapshot, DateTime.UtcNow);
    }
    void RefreshPorts()
    {
        string chosen = ports.SelectedItem?.ToString() ?? Config.SensorPort;
        ports.Items.Clear();
        if (!preview) ports.Items.AddRange(SerialPort.GetPortNames().OrderBy(p => p).Cast<object>().ToArray());
        if (!string.IsNullOrWhiteSpace(chosen) && !ports.Items.Contains(chosen)) ports.Items.Add(chosen);
        if (!string.IsNullOrWhiteSpace(chosen)) ports.SelectedItem = chosen;
    }
    void ApplySensorDraft()
    {
        string port = ports.SelectedItem?.ToString() ?? "";
        if (!autoDetect.Checked && port.Length == 0) { ShowNotice("手動接続のCOMポートを選択してください。"); return; }
        if (!Commit(c =>
        {
            c.SensorAutoDetect = autoDetect.Checked; c.SensorPort = port;
            c.SensorBaudRate = (int)baud.Value; c.SensorStableMilliseconds = (int)stable.Value;
            c.ManualOverrideSeconds = (int)cooldown.Value; c.RestoreOrientationEnabled = restore.Checked;
        })) return;
        RestartSensor(); ShowNotice("接続・動作設定を保存しました。", false);
    }
    void RestartSensor()
    {
        restoreDue = DateTime.MaxValue;
        rotation.Configure(Config.SensorStableMilliseconds);
        sensor.Stop();
        if (!preview && Config.AutoRotateEnabled) sensor.Start(Config.SensorPort, Config.SensorBaudRate, Config.SensorAutoDetect);
    }

    void Calibrate()
    {
        if (interactionDepth > 0 || preview) return;
        RefreshMonitors();
        if (monitors.Count == 0) { ShowNotice("接続中のモニターが見つかりません。"); return; }
        interactionDepth++; rotation.Reset(); quick?.Hide();
        bool temporary = !Config.AutoRotateEnabled;
        if (temporary) sensor.Start(Config.SensorPort, Config.SensorBaudRate, Config.SensorAutoDetect);
        try
        {
            using var wizard = new CalibrationWizard(monitors, Config.SensorMonitorDevicePath,
                Config.SensorStableMilliseconds, () => sensor.Snapshot, IdentifyMonitors);
            if (wizard.ShowDialog(this) != DialogResult.OK || wizard.Result is not { } result) return;
            string device = DisplayIdentityResolver.ResolveGdiName(result.Monitor.DevicePath, "");
            if (string.IsNullOrWhiteSpace(device) || !DisplayIdentityResolver.TryGetIdentity(device, out var current) ||
                !DisplayIdentityResolver.PathsMatch(current.DevicePath, result.Monitor.DevicePath))
            { ShowNotice("校正中に対象画面が切断・変更されました。設定は保存していません。"); return; }
            if (Commit(c => (result with { Monitor = current }).ApplyTo(c)))
                ShowNotice($"校正を保存しました: {Ui.MonitorName(current)}", false);
        }
        finally
        {
            interactionDepth--; rotation.Reset();
            if (temporary) sensor.Stop();
            UpdateStatus(sensor.Snapshot, DateTime.UtcNow);
        }
    }
    void EditKey(int index)
    {
        interactionDepth++; rotation.Reset();
        if (!preview) UnregisterKeys();
        try
        {
            using var editor = new HotkeyEditorDialog(Ui.Directions[index], editedKeys[index]);
            if (editor.ShowDialog(this) == DialogResult.OK)
            { editedKeys[index] = editor.SelectedHotkey; keyDisplays[index].Text = editedKeys[index].ToString(); ValidateEditedKeys(); }
        }
        finally
        {
            interactionDepth--; rotation.Reset();
            if (!preview) RegisterCurrentKeys();
        }
    }
    bool ValidateEditedKeys()
    {
        bool valid = true;
        for (int i = 0; i < 4; i++)
        {
            bool duplicate = editedKeys.Where((_, j) => j != i).Any(h => h.Signature == editedKeys[i].Signature);
            string error = editedKeys[i].Key == Keys.None ? "キーを選択してください。" : duplicate ? "他の方向と同じキーです。変更してください。" : "";
            keyErrors.SetError(keyDisplays[i], error); valid &= error.Length == 0;
        }
        return valid;
    }
    void ApplyKeys()
    {
        if (!ValidateEditedKeys()) { ShowNotice("ショートカットの重複・未設定を修正してください。各行の印を確認できます。"); return; }
        if (!preview)
        {
            UnregisterKeys();
            if (!RegisterKeys(editedKeys, out int conflict))
            {
                UnregisterKeys(); bool restored = RegisterCurrentKeys();
                keyErrors.SetError(keyDisplays[conflict], "他のアプリが使用中、または登録できないキーです。");
                ShowNotice(restored ? $"{Ui.Directions[conflict]} のキーを登録できません。以前の設定を維持しました。"
                    : "新旧どちらのキーも登録できません。ショートカットを変更してください。");
                return;
            }
        }
        if (!Commit(c => c.Hotkeys = editedKeys.Select(h => h.Copy()).ToArray()))
        { if (!preview) { UnregisterKeys(); RegisterCurrentKeys(); } return; }
        ShowNotice("ショートカットを保存しました。", false);
    }
    bool RegisterKeys(Hotkey[] keys, out int conflict)
    {
        conflict = -1;
        for (int i = 0; i < 4; i++)
        {
            if (!Native.RegisterHotKey(Handle, i + 1, keys[i].NativeModifiers | Native.MOD_NOREPEAT, (uint)keys[i].Key))
            { conflict = i; return false; }
        }
        hotkeysRegistered = true;
        return true;
    }
    bool RegisterCurrentKeys()
    {
        if (!RegisterKeys(Config.Hotkeys, out int conflict))
        {
            UnregisterKeys();
            ShowNotice($"{Ui.Directions[conflict]} のショートカットが登録できません。設定を変更してください。");
            return false;
        }
        return true;
    }
    void UnregisterKeys()
    { if (IsHandleCreated) for (int i = 1; i <= 4; i++) Native.UnregisterHotKey(Handle, i); hotkeysRegistered = false; }

    void ShowSettings()
    { quick?.Hide(); Show(); WindowState = FormWindowState.Normal; Activate(); }
    void ShowQuick()
    {
        if (interactionDepth > 0 || preview) return;
        quick ??= new QuickRotationForm(RotateSelected, TogglePause, ResumeNow, ShowSettings, IdentifyMonitors) { Icon = appIcon };
        RefreshMonitors();
        quick.SetTargets(monitors, Config.SensorMonitorDevicePath);
        var area = Screen.FromPoint(Cursor.Position).WorkingArea;
        quick.Location = new Point(Math.Max(area.Left, area.Right - quick.Width - 12), Math.Max(area.Top, area.Bottom - quick.Height - 12));
        quick.Show(this); quick.Activate(); UpdateStatus(sensor.Snapshot, DateTime.UtcNow);
    }
    void IdentifyMonitors()
    {
        if (preview) return;
        foreach (var monitor in DisplayIdentityResolver.GetActiveIdentities())
        {
            var screen = Screen.AllScreens.FirstOrDefault(s => string.Equals(s.DeviceName, monitor.GdiDeviceName, StringComparison.OrdinalIgnoreCase));
            if (screen is not null) new MonitorIdentificationForm(screen, monitor).Show(this);
        }
    }
    void RefreshMonitors()
    {
        if (preview) return;
        monitors = DisplayIdentityResolver.GetActiveIdentities();
        nextMonitorRefresh = DateTime.UtcNow.AddSeconds(1);
        if (quick is { Visible: true }) quick.SetTargets(monitors, Config.SensorMonitorDevicePath);
    }
    string AutoTarget() => string.IsNullOrWhiteSpace(Config.SensorMonitorDevicePath) ? "" :
        DisplayIdentityResolver.ResolveFrom(monitors, Config.SensorMonitorDevicePath, "");
    void RotateSelected(MonitorIdentity selected, int orientation)
    {
        if (interactionDepth > 0 || preview) return;
        string device = DisplayIdentityResolver.ResolveGdiName(selected.DevicePath, selected.GdiDeviceName);
        if (string.IsNullOrWhiteSpace(device)) { ShowNotice("選択したモニターがありません。対象画面を選び直してください。"); return; }
        lastApply = DateTime.UtcNow;
        var result = DisplayRotation.RotateDevice(device, orientation);
        if (result.Success) rotation.ManualRotation(DateTime.UtcNow, Config.ManualOverrideSeconds);
        else ShowNotice(result.Message);
        UpdateStatus(sensor.Snapshot, DateTime.UtcNow);
    }
    void TickState()
    {
        var now = DateTime.UtcNow;
        if (now >= nextMonitorRefresh) RefreshMonitors();
        if (now >= restoreDue)
        {
            restoreDue = DateTime.MaxValue;
            if (Config.AutoRotateEnabled && Config.RestoreOrientationEnabled) rotation.Reset();
        }
        var sample = sensor.Snapshot;
        int? orientation = rotation.Evaluate(sample, now, Config.AutoRotateEnabled,
            interactionDepth > 0 || string.IsNullOrWhiteSpace(AutoTarget()), Config.SensorReferenceAngle, Config.SensorDirection);
        if (orientation.HasValue)
        {
            string device = DisplayIdentityResolver.ResolveGdiName(Config.SensorMonitorDevicePath, "");
            lastApply = now;
            var result = string.IsNullOrWhiteSpace(device) ? new DisplayRotation.Result(false, "校正したモニターが見つかりません。再選択してください。")
                : DisplayRotation.RotateDevice(device, orientation.Value, preserveCursor: false);
            rotation.Acknowledge(orientation.Value, result.Success, DateTime.UtcNow);
            if (!result.Success) ShowNotice(result.Message);
        }
        UpdateStatus(sample, now);
    }
    void UpdateStatus(SensorSnapshot sample, DateTime now)
    {
        SyncRuntimeControls();
        bool targetMissing = string.IsNullOrWhiteSpace(AutoTarget());
        targetStatus.Text = string.IsNullOrWhiteSpace(Config.SensorMonitorDevicePath)
            ? (string.IsNullOrWhiteSpace(Config.SensorDeviceName) ? "対象画面: 未設定（対象画面の選択・校正が必要です）" : "対象画面: 旧設定のため画面の再選択・校正が必要です")
            : $"対象画面: {Config.SensorMonitorFriendlyName} / {Config.SensorDeviceName}{(targetMissing ? "（未接続・再選択が必要）" : "")}";
        connectionStatus.Text = !Config.AutoRotateEnabled && interactionDepth == 0 ? "接続: 監視停止中" :
            sample.IsFresh(now) ? $"接続: {sample.Port} 接続済み" : $"接続: 有効な値を待っています。{sample.Connection}";
        int remaining = rotation.Gate.RemainingSeconds(now);
        rotationStatus.Text = interactionDepth > 0 ? "回転: 校正・キー編集中のため停止" : !Config.AutoRotateEnabled ? "回転: 無効" :
            Config.AutoRotatePaused ? "回転: 一時停止中" : remaining > 0 ? $"回転: 手動操作を優先中（あと{remaining}秒）" :
            targetMissing ? "回転: 対象画面の選択・校正が必要です" : !sample.IsFresh(now) ? "回転: センサー受信待ち" :
            rotation.AppliedOrientation is int applied ? $"回転: 自動回転中（{Ui.Directions[applied]} を適用済み）" : "回転: 姿勢の安定を確認中";
        diagnostics.Text = sample.IsFresh(now) ? $"診断: {sample.Angle:F1}° / {sample.PacketsPerSecond:F1} Hz / {sample.Port}" : "診断: 新しい有効値がありません";
        pauseButton.Enabled = Config.AutoRotateEnabled && interactionDepth == 0;
        resumeButton.Enabled = Config.AutoRotateEnabled && interactionDepth == 0;
        if (quick is { Visible: true })
        {
            quick.UpdateStatus(rotationStatus.Text + "\n" + connectionStatus.Text,
                Config.AutoRotatePaused, notice.Text, inspectDisplay: now >= nextQuickInspect);
            if (now >= nextQuickInspect) nextQuickInspect = now.AddSeconds(1);
        }
    }
    void ShowNotice(string text, bool error = true)
    {
        bool changed = notice.Text != text;
        notice.Show(text, error); RenderNotice();
        if (!preview && error && changed && tray.Visible && !Visible && quick is not { Visible: true })
            tray.ShowBalloonTip(4000, "DisplayRotate", text, ToolTipIcon.Warning);
    }
    void RenderNotice()
    {
        noticeLabel.Text = notice.Text; noticeLabel.ForeColor = notice.IsError ? Color.Firebrick : SystemColors.ControlText;
        noticePanel.Visible = notice.Text.Length > 0;
        tray.Text = notice.IsError && notice.Text.Length > 0 ? "DisplayRotate: 要確認（クリックで詳細）" : "DisplayRotate";
    }
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_DEVICECHANGE && m.WParam.ToInt32() is 7 or 0x8000 or 0x8004)
        { sensor.NotifyDevicesChanged(); rotation.Reset(); }
        if (m.Msg == WM_HOTKEY && interactionDepth == 0 && !preview)
        {
            int orientation = m.WParam.ToInt32() - 1;
            if (orientation is >= 0 and < 4)
            {
                lastApply = DateTime.UtcNow;
                var result = DisplayRotation.RotateAtCursor(orientation);
                if (result.Success) rotation.ManualRotation(DateTime.UtcNow, Config.ManualOverrideSeconds);
                else ShowNotice(result.Message);
            }
        }
        else if (m.Msg == WM_DISPLAYCHANGE || m.Msg == WM_DEVICECHANGE ||
            (m.Msg == WM_POWERBROADCAST && m.WParam.ToInt32() == 0x12))
        {
            nextMonitorRefresh = DateTime.MinValue;
            if (DateTime.UtcNow - lastApply > TimeSpan.FromSeconds(2)) restoreDue = DateTime.UtcNow.AddMilliseconds(1200);
        }
        base.WndProc(ref m);
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            timer.Stop(); timer.Dispose(); sensor.Dispose();
            if (!preview && hotkeysRegistered) UnregisterKeys();
            quick?.Dispose(); tray.Dispose(); keyErrors.Dispose(); appIcon.Dispose();
        }
        base.Dispose(disposing);
    }
    static bool IsStartupEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
        return key?.GetValue("DisplayRotate") is string;
    }
    static void SetStartup(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
        if (enabled) key.SetValue("DisplayRotate", $"\"{Environment.ProcessPath}\""); else key.DeleteValue("DisplayRotate", false);
    }
}
