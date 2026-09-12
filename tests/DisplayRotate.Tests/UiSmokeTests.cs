using System.Drawing.Imaging;
using System.Reflection;
using DisplayRotate;

internal static class UiSmokeTests
{
    public static void Run(Action<bool, string> check)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { RunOnSta(check); }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start(); thread.Join();
        if (failure is not null) throw new Exception("UI smoke test failed", failure);
    }

    static IEnumerable<Control> Descendants(Control root)
    {
        foreach (Control child in root.Controls)
        {
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }
    static void RunOnSta(Action<bool, string> check)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetDefaultFont(new Font("Segoe UI", 9));
        string output = Path.GetFullPath("artifacts/ui-smoke"); Directory.CreateDirectory(output);
        void Prepare(Form form)
        {
            form.StartPosition = FormStartPosition.Manual;
            form.Location = new Point(-20000, -20000);
            form.ShowInTaskbar = false;
            form.Show(); Application.DoEvents();
        }
        void Render(Form form, string name)
        {
            form.PerformLayout(); Application.DoEvents();
            using var bitmap = new Bitmap(form.Width, form.Height);
            form.DrawToBitmap(bitmap, form.ClientRectangle with { Width = form.Width, Height = form.Height });
            bitmap.Save(Path.Combine(output, name + ".png"), ImageFormat.Png);
        }

        using var main = new MainForm(new AppConfig { FirstRun = false }, preview: true);
        Prepare(main); Render(main, "settings-auto");
        var tabControl = Descendants(main).OfType<TabControl>().Single();
        check(tabControl.TabPages.Count == 3, "UI: settings separates automatic rotation, shortcuts and general options");
        var details = Descendants(main).OfType<Button>().Single(b => b.Text == "接続・動作の詳細を表示");
        details.PerformClick(); Application.DoEvents(); Render(main, "settings-details");
        check(Descendants(main).OfType<GroupBox>().Single().Visible, "UI: connection details can be expanded");
        var applyConnection = Descendants(main).OfType<Button>().Single(b => b.Text == "接続・動作設定を適用");
        tabControl.SelectedTab!.ScrollControlIntoView(applyConnection); Application.DoEvents();
        var applyCenter = tabControl.SelectedTab.PointToClient(applyConnection.PointToScreen(new Point(applyConnection.Width / 2, applyConnection.Height / 2)));
        check(tabControl.SelectedTab.ClientRectangle.Contains(applyCenter), "UI: connection apply button is reachable by scrolling");
        Render(main, "settings-details-bottom");
        tabControl.SelectedIndex = 1; Application.DoEvents(); Render(main, "settings-keys");
        check(Descendants(tabControl.SelectedTab!).OfType<Button>().Count(b => b.Text == "変更") == 4,
            "UI: every orientation has explicit shortcut editing");

        var first = new MonitorIdentity(@"\\.\DISPLAY1", "path-one", "Main monitor");
        var second = new MonitorIdentity(@"\\.\DISPLAY2", "path-two", "Portrait monitor");
        MonitorIdentity? rotated = null; int calls = 0;
        using var quick = new QuickRotationForm((monitor, _) => { rotated = monitor; calls++; }, () => { }, () => { }, () => { }, () => { });
        quick.SetTargets([first, second], second.DevicePath);
        Prepare(quick);
        quick.UpdateStatus("回転: 手動操作を優先中（あと24秒）\n接続: COM4 接続済み", false, "", false);
        Render(quick, "quick-controls");
        quick.RotateSelected(1);
        check(rotated == second, "UI: quick rotation uses explicit target rather than cursor location");
        quick.SetTargets([first], second.DevicePath); quick.RotateSelected(2);
        check(calls == 1 && quick.TargetPicker.SelectedItem is MonitorChoice { Connected: false },
            "UI: removing selected display does not silently select another monitor");
        quick.SetTargets([first, second], second.DevicePath); quick.RotateSelected(3);
        check(calls == 2 && rotated == second, "UI: reconnect restores explicitly selected stable monitor");

        using var wizard = new CalibrationWizard([first, second], second.DevicePath, 300,
            () => SensorSnapshot.Empty("unplugged"), () => { });
        Prepare(wizard); Render(wizard, "calibration-select");
        wizard.Advance(); wizard.Advance();
        check(wizard.Stage == 1 && wizard.Result is null, "UI: calibration cannot capture disconnected sensor");
        Render(wizard, "calibration-wait");
        wizard.Close();
        check(wizard.Result is null, "UI: cancelled calibration returns no changes");

        var calibrationClock = new DateTime(2026, 9, 10, 12, 0, 0, DateTimeKind.Utc);
        SensorSnapshot input = SensorSnapshot.Empty("waiting");
        long sequence = 0;
        using var completed = new CalibrationWizard([first, second], second.DevicePath, 300,
            () => input, () => { }, () => calibrationClock);
        Prepare(completed); completed.Advance();
        void StablePose(double angle)
        {
            for (int i = 0; i < 5; i++)
            {
                calibrationClock = calibrationClock.AddMilliseconds(100);
                input = new(angle, calibrationClock, ++sequence, "COM4", 20, "connected");
                completed.UpdateReading();
            }
        }
        StablePose(350); completed.Advance();
        check(completed.Stage == 2 && completed.Result is null, "UI: landscape capture advances without committing config");
        completed.Advance();
        check(completed.Stage == 2, "UI: previous capture cannot immediately satisfy the right-turn step");
        StablePose(260); completed.Advance(); Render(completed, "calibration-confirm");
        check(completed.Stage == 3 && completed.Result is null, "UI: calibration shows confirmation before committing");
        completed.Advance();
        check(completed.Result is { Direction: -1, ReferenceAngle: 350 } result && result.Monitor == second,
            "UI: full calibration returns selected target and mounting correction");

        using var editor = new HotkeyEditorDialog("横 0°", new Hotkey { Alt = true, Key = Keys.Up });
        Prepare(editor);
        var record = Descendants(editor).OfType<Button>().Single(b => b.Text == "キーを記録");
        record.PerformClick(); Render(editor, "hotkey-recording");
        typeof(HotkeyEditorDialog).GetMethod("OnKeyDown", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(editor, [new KeyEventArgs(Keys.Control | Keys.K)]);
        check(editor.SelectedHotkey.Key == Keys.K && editor.SelectedHotkey.Control,
            "UI: ordinary letter key reaches shortcut recorder");
        record.PerformClick();
        object[] keyArgs = [Message.Create(IntPtr.Zero, 0, IntPtr.Zero, IntPtr.Zero), Keys.Alt | Keys.Left];
        typeof(HotkeyEditorDialog).GetMethod("ProcessCmdKey", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(editor, keyArgs);
        check(editor.SelectedHotkey.Key == Keys.Left && editor.SelectedHotkey.Alt,
            "UI: Alt-arrow reaches shortcut recorder");
        object[] escapeArgs = [Message.Create(IntPtr.Zero, 0, IntPtr.Zero, IntPtr.Zero), Keys.Escape];
        typeof(HotkeyEditorDialog).GetMethod("ProcessCmdKey", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(editor, escapeArgs);
        check(editor.DialogResult == DialogResult.Cancel && editor.SelectedHotkey.Key == Keys.Up,
            "UI: Escape closes recorder and preserves original shortcut");
        main.Hide(); quick.Hide(); editor.Hide();
        Console.WriteLine($"UI previews: {output}");
    }
}
