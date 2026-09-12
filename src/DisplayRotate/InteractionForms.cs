namespace DisplayRotate;

internal static class Ui
{
    public static readonly string[] Directions = ["横 0°", "縦 90°", "横 180°", "縦 270°"];
    public static Label Label(string text = "") => new()
    { Text = text, AutoSize = true, MaximumSize = new Size(480, 0), Margin = new Padding(4, 8, 4, 8) };
    public static Button Button(string text, Action action, int width = 140)
    {
        var button = new Button { Text = text, AutoSize = true, MinimumSize = new Size(width, 38), Margin = new Padding(4) };
        button.Click += (_, _) => action();
        return button;
    }
    public static TableLayoutPanel Column(params Control[] controls)
    {
        var panel = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, Padding = new Padding(8) };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (var control in controls) { control.Anchor = AnchorStyles.Left | AnchorStyles.Right; panel.Controls.Add(control); }
        return panel;
    }
    public static FlowLayoutPanel Row(params Control[] controls)
    {
        var panel = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top, WrapContents = true, Margin = new Padding(0) };
        panel.Controls.AddRange(controls);
        return panel;
    }
    public static string MonitorName(MonitorIdentity identity)
    {
        string number = identity.GdiDeviceName?.Replace(@"\\.\DISPLAY", "") ?? "?";
        return $"画面 {number}: {(string.IsNullOrWhiteSpace(identity.FriendlyName) ? "ディスプレイ" : identity.FriendlyName)}";
    }
}

internal sealed record MonitorChoice(MonitorIdentity Identity, bool Connected = true)
{
    public override string ToString() => Ui.MonitorName(Identity) + (Connected ? "" : "（未接続）");
}

internal sealed class CalibrationWizard : Form
{
    readonly Func<SensorSnapshot> read;
    readonly Func<DateTime> clock;
    readonly StableSampleWindow stability;
    readonly ComboBox targets = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 420, AccessibleName = "校正する画面" };
    readonly Label instruction = Ui.Label();
    readonly Label live = Ui.Label();
    readonly ProgressBar progress = new() { Height = 20, Maximum = 100 };
    readonly Button next;
    readonly System.Windows.Forms.Timer timer = new() { Interval = 100 };
    MonitorIdentity selected;
    int stage;
    double reference;
    int direction;
    public CalibrationResult? Result { get; private set; }
    internal int Stage => stage;

    public CalibrationWizard(IReadOnlyList<MonitorIdentity> monitors, string savedPath, int stableMilliseconds,
        Func<SensorSnapshot> readSnapshot, Action identify, Func<DateTime>? clock = null)
    {
        read = readSnapshot;
        this.clock = clock ?? (() => DateTime.UtcNow);
        stability = new(stableMilliseconds);
        Text = "画面の選択とセンサー校正";
        ClientSize = new Size(570, 360);
        MinimumSize = new Size(570, 390);
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        foreach (var monitor in monitors) targets.Items.Add(new MonitorChoice(monitor));
        if (targets.Items.Count > 0)
        {
            targets.SelectedIndex = 0;
            foreach (MonitorChoice choice in targets.Items)
                if (DisplayIdentityResolver.PathsMatch(choice.Identity.DevicePath, savedPath)) targets.SelectedItem = choice;
        }
        next = Ui.Button("次へ", Advance);
        var cancel = Ui.Button("キャンセル", () => { DialogResult = DialogResult.Cancel; Close(); });
        CancelButton = cancel;
        AcceptButton = next;
        var back = Ui.Button("最初から", () => { Result = null; SetStage(0); });
        Controls.Add(Ui.Column(instruction, Ui.Row(targets, Ui.Button("画面を識別", identify)), live, progress,
            Ui.Row(back, next, cancel)));
        timer.Tick += (_, _) => UpdateReading();
        Shown += (_, _) => timer.Start();
        SetStage(0);
    }

    void SetStage(int value)
    {
        stage = value;
        stability.Reset(clock());
        targets.Enabled = stage == 0;
        progress.Visible = stage is 1 or 2;
        instruction.Text = stage switch
        {
            0 => "1/4 回転させる画面を選んでください。\n校正中は画面回転を停止します。キャンセルで元の設定を保持します。",
            1 => $"2/4 {Ui.MonitorName(selected)}\nモニターを通常の横向きにし、センサー値が安定するまで待ってください。",
            2 => "3/4 モニターを物理的に右へ90°回してください。\n画面表示はまだ回転しません。安定してから次へ進みます。",
            _ => $"4/4 校正結果\n対象: {Ui.MonitorName(selected)}\n基準角: {reference:F1}° / 取付方向: {(direction > 0 ? "通常" : "反転補正")}\n［完了］で保存します。"
        };
        next.Text = stage == 3 ? "完了" : "次へ";
        UpdateReading();
    }

    internal void UpdateReading()
    {
        var now = clock();
        var sample = read();
        if (stage is 1 or 2) stability.Observe(sample, now);
        progress.Value = stability.Progress(now);
        live.Text = sample.IsFresh(now)
            ? $"{sample.Angle:F1}° / {sample.PacketsPerSecond:F1} Hz  — {(stability.Ready(now) ? "安定しています" : "姿勢を保持してください")}"
            : "有効な値を受信していません。接続・配線とセンサーの姿勢を確認してください。";
        if (stage == 3) live.Text = "保存するまで以前の校正設定は変更されません。";
        next.Enabled = stage == 0 ? targets.SelectedItem is MonitorChoice : stage == 3 || stability.Ready(now);
    }

    internal void Advance()
    {
        if (stage == 0)
        {
            if (targets.SelectedItem is not MonitorChoice choice) return;
            if (string.IsNullOrWhiteSpace(choice.Identity.DevicePath))
            { live.Text = "この画面の識別情報を取得できません。再接続してやり直してください。"; return; }
            selected = choice.Identity;
            SetStage(1);
        }
        else if (stage is 1 or 2)
        {
            UpdateReading();
            if (!stability.Ready(clock())) return;
            if (stage == 1) { reference = stability.Angle; SetStage(2); }
            else if (SensorCalibration.TryDetermineDirection(reference, stability.Angle, out direction)) SetStage(3);
            else { instruction.Text = "3/4 右へ約90°の変化が必要です。\nモニターの角度を確認し、安定してから次へ進んでください。"; }
        }
        else
        {
            Result = new(selected, reference, direction);
            DialogResult = DialogResult.OK;
            Close();
        }
    }
    protected override void Dispose(bool disposing) { if (disposing) timer.Dispose(); base.Dispose(disposing); }
}

internal sealed record CalibrationResult(MonitorIdentity Monitor, double ReferenceAngle, int Direction)
{
    public void ApplyTo(AppConfig config)
    {
        // Commit identity, name and calibration together, replacing all old values.
        config.SensorDeviceName = Monitor.GdiDeviceName;
        config.SensorMonitorDevicePath = Monitor.DevicePath;
        config.SensorMonitorFriendlyName = Monitor.FriendlyName;
        config.SensorReferenceAngle = ReferenceAngle;
        config.SensorDirection = Direction;
    }
}

internal sealed class HotkeyEditorDialog : Form
{
    readonly HotkeyEditSession edit;
    readonly Label display = Ui.Label();
    readonly Button record;
    readonly CheckBox alt = new() { Text = "Alt", AutoSize = true };
    readonly CheckBox ctrl = new() { Text = "Ctrl", AutoSize = true };
    readonly CheckBox shift = new() { Text = "Shift", AutoSize = true };
    readonly ComboBox keyChoice = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 170, AccessibleName = "通常キー" };
    public Hotkey SelectedHotkey => edit.Candidate.Copy();
    public HotkeyEditorDialog(string name, Hotkey initial)
    {
        edit = new(initial);
        Text = $"{name} のショートカット";
        KeyPreview = true;
        ClientSize = new Size(480, 270);
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        record = Ui.Button("キーを記録", () => { edit.Start(); UpdateDisplay(); });
        var cancel = Ui.Button("キャンセル", () => { edit.Cancel(); DialogResult = DialogResult.Cancel; Close(); });
        var apply = Ui.Button("このキーを選択", () => { DialogResult = DialogResult.OK; Close(); });
        CancelButton = cancel;
        AcceptButton = apply;
        var keys = Enumerable.Range((int)Keys.A, 26).Concat(Enumerable.Range((int)Keys.D0, 10))
            .Concat(Enumerable.Range((int)Keys.F1, 24)).Select(x => (Keys)x)
            .Concat([Keys.Up, Keys.Left, Keys.Down, Keys.Right, Keys.Home, Keys.End, Keys.PageUp, Keys.PageDown,
                Keys.Space, Keys.Insert, Keys.Delete, Keys.Enter, Keys.Tab, Keys.Back]).Append(initial.Key).Distinct().ToArray();
        keyChoice.Items.AddRange(keys.Cast<object>().ToArray());
        keyChoice.SelectedItem = initial.Key;
        alt.Checked = initial.Alt; ctrl.Checked = initial.Control; shift.Checked = initial.Shift;
        var choose = Ui.Button("一覧から選択", () =>
        {
            edit.Start();
            edit.Capture((Keys)(keyChoice.SelectedItem ?? Keys.None) | (alt.Checked ? Keys.Alt : 0) |
                (ctrl.Checked ? Keys.Control : 0) | (shift.Checked ? Keys.Shift : 0));
            UpdateDisplay();
        });
        Controls.Add(Ui.Column(Ui.Label("記録中はDisplayRotateの回転キーを停止します。\nEscで取り消します。設定画面の［適用］までは保存しません。"),
            Ui.Row(display, record), Ui.Row(ctrl, alt, shift, keyChoice), Ui.Row(choose, apply, cancel)));
        UpdateDisplay();
    }
    void UpdateDisplay()
    {
        display.Text = edit.Recording ? "キーを押してください…" : edit.Candidate.ToString();
        record.Text = edit.Recording ? "記録中" : "キーを記録";
    }
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if ((keyData & Keys.KeyCode) == Keys.Escape)
        { edit.Cancel(); DialogResult = DialogResult.Cancel; Close(); return true; }
        if (edit.Recording) { edit.Capture(keyData); UpdateDisplay(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (edit.Recording)
        { edit.Capture(e.KeyData); UpdateDisplay(); e.SuppressKeyPress = true; e.Handled = true; return; }
        base.OnKeyDown(e);
    }
}

internal sealed class QuickRotationForm : Form
{
    readonly ComboBox targets = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 380, AccessibleName = "回転する画面" };
    readonly Label state = Ui.Label();
    readonly Label notice = Ui.Label();
    readonly Label current = Ui.Label();
    readonly Button pause;
    readonly Action<MonitorIdentity, int> rotate;
    internal ComboBox TargetPicker => targets;
    public QuickRotationForm(Action<MonitorIdentity, int> rotate, Action togglePause, Action resume,
        Action settings, Action identify)
    {
        this.rotate = rotate;
        Text = "DisplayRotate クイック操作";
        ClientSize = new Size(520, 385);
        MinimumSize = new Size(530, 400);
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = true };
        for (int i = 0; i < 4; i++)
        {
            int orientation = i;
            var button = Ui.Button(Ui.Directions[i], () => RotateSelected(orientation), 112);
            button.MinimumSize = new Size(112, 44);
            buttons.Controls.Add(button);
        }
        pause = Ui.Button("一時停止", togglePause);
        Controls.Add(Ui.Column(Ui.Row(Ui.Label("対象画面"), Ui.Button("設定を開く", settings)),
            Ui.Row(targets, Ui.Button("識別", identify, 70)), current, buttons, state,
            Ui.Row(pause, Ui.Button("今すぐ自動回転に戻す", resume, 210)), notice));
        FormClosing += (_, e) => { if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); } };
    }
    internal void RotateSelected(int orientation)
    {
        if (targets.SelectedItem is MonitorChoice { Connected: true } choice) rotate(choice.Identity, orientation);
        else notice.Text = "対象画面が接続されていません。画面を選び直してください。";
    }
    public void SetTargets(IReadOnlyList<MonitorIdentity> monitors, string preferredPath)
    {
        var previous = targets.SelectedItem as MonitorChoice;
        var currentConnected = targets.Items.Cast<MonitorChoice>().Where(x => x.Connected).Select(x => x.Identity).ToArray();
        if (previous is not null && currentConnected.SequenceEqual(monitors)) return;
        string wanted = previous?.Identity.DevicePath ?? preferredPath;
        targets.Items.Clear();
        foreach (var monitor in monitors) targets.Items.Add(new MonitorChoice(monitor));
        foreach (MonitorChoice choice in targets.Items)
            if (DisplayIdentityResolver.PathsMatch(choice.Identity.DevicePath, wanted)) targets.SelectedItem = choice;
        if (targets.SelectedItem is null && previous is not null)
        { var missing = previous with { Connected = false }; targets.Items.Add(missing); targets.SelectedItem = missing; }
        else if (targets.SelectedItem is null && targets.Items.Count > 0) targets.SelectedIndex = 0;
    }
    public void UpdateStatus(string text, bool paused, string message, bool inspectDisplay)
    {
        state.Text = text; pause.Text = paused ? "再開" : "一時停止"; notice.Text = message;
        if (inspectDisplay && targets.SelectedItem is MonitorChoice choice)
        {
            string device = DisplayIdentityResolver.ResolveGdiName(choice.Identity.DevicePath, choice.Identity.GdiDeviceName);
            current.Text = DisplayConfigRotation.TryGetRotation(device, out uint rotation, out _) && rotation is >= 1 and <= 4
                ? $"現在: {Ui.Directions[(int)rotation - 1]}" : "現在: 対象画面を確認できません";
        }
    }
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    { if (keyData == Keys.Escape) { Hide(); return true; } return base.ProcessCmdKey(ref msg, keyData); }
}

internal sealed class MonitorIdentificationForm : Form
{
    readonly System.Windows.Forms.Timer timer = new() { Interval = 2500 };
    public MonitorIdentificationForm(Screen screen, MonitorIdentity monitor)
    {
        FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true;
        StartPosition = FormStartPosition.Manual; Size = new Size(400, 100);
        Location = new Point(screen.WorkingArea.Left + (screen.WorkingArea.Width - Width) / 2,
            screen.WorkingArea.Top + 40);
        Controls.Add(new Label { Text = Ui.MonitorName(monitor), Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleCenter, Font = new Font(SystemFonts.MessageBoxFont!.FontFamily, 20),
            BackColor = SystemColors.Highlight, ForeColor = SystemColors.HighlightText });
        timer.Tick += (_, _) => Close(); Shown += (_, _) => timer.Start();
    }
    protected override bool ShowWithoutActivation => true;
    protected override void Dispose(bool disposing) { if (disposing) timer.Dispose(); base.Dispose(disposing); }
}
