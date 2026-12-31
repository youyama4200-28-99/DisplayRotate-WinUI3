using DisplayRotate.Modern;
using DisplayRotate;

internal static class ModernViewModelTests
{
    public static void Run(Action<bool, string> check)
    {
        MonitorIdentity first = new(@"\\.\DISPLAY1", "monitor-a", "A");
        MonitorIdentity second = new(@"\\.\DISPLAY2", "monitor-b", "B");
        IReadOnlyList<MonitorIdentity> connected = [first, second];
        using var service = new DesktopService(preview: true, () => connected);
        var vm = new MainViewModel(service, () => Task.CompletedTask, _ => Task.CompletedTask, () => { });
        int notifications = 0; vm.PropertyChanged += (_, _) => notifications++;
        check(vm.Shortcuts.Count == 4 && vm.Shortcuts[0].Display.Contains("Alt"), "MVVM has four default Alt shortcuts");
        check(!vm.RotateCommand.CanExecute("0"), "MVVM rotation disabled without explicit monitor");
        check(!vm.PauseCommand.CanExecute(null), "MVVM pause disabled when auto rotation is off");
        vm.AutoEnabled = true;
        check(service.Config.AutoRotateEnabled && vm.PauseCommand.CanExecute(null), "MVVM toggle commits immediately and refreshes commands");
        vm.PauseCommand.Execute(null); service.Tick();
        check(service.Config.AutoRotatePaused && vm.PauseText == "自動回転を再開", "MVVM pause synchronizes persisted state and label");
        vm.ResumeCommand.Execute(null);
        check(!service.Config.AutoRotatePaused, "MVVM resume clears pause");
        int saved = service.Config.SensorStableMilliseconds;
        vm.Stable = 1750;
        check(service.Config.SensorStableMilliseconds == saved, "MVVM sensor draft is isolated");
        vm.AutoEnabled = false;
        check(service.Config.SensorStableMilliseconds == saved, "MVVM immediate toggle cannot leak sensor draft");
        vm.ApplySensorCommand.Execute(null);
        check(service.Config.SensorStableMilliseconds == 1750 && !service.IsError, "MVVM sensor apply saves valid draft");
        vm.Stable = double.NaN; vm.ApplySensorCommand.Execute(null);
        check(service.Config.SensorStableMilliseconds == 1750 && vm.HasNotice && vm.IsError, "MVVM rejects NaN without losing settings");
        vm.Stable = 350.5; vm.ApplySensorCommand.Execute(null);
        check(service.Config.SensorStableMilliseconds == 1750, "MVVM rejects fractional timing");
        vm.ReloadSensorCommand.Execute(null);
        check(vm.Stable == 1750, "MVVM cancel reloads committed sensor settings");
        vm.AutoDetect = false; vm.Port = ""; vm.ApplySensorCommand.Execute(null);
        check(service.Config.SensorAutoDetect && service.IsError, "MVVM rejects empty manual port");
        vm.Shortcuts[1].Replace(vm.Shortcuts[0].Key); vm.ApplyKeysCommand.Execute(null);
        check(AppConfig.ValidateHotkeys(service.Config.Hotkeys) && service.IsError, "MVVM rejects duplicate shortcuts without replacing configuration");
        vm.ReloadKeysCommand.Execute(null);
        check(vm.Shortcuts[1].Key.Signature == service.Config.Hotkeys[1].Signature, "MVVM shortcut cancellation restores saved keys");
        using (service.BeginInteraction(false))
        {
            service.Tick();
            check(!vm.CalibrateCommand.CanExecute(null) && !vm.PauseCommand.CanExecute(null), "MVVM conflicting actions disabled during interaction");
        }
        service.Tick();
        check(vm.CalibrateCommand.CanExecute(null), "MVVM actions restored after interaction disposal");
        vm.ClearNoticeCommand.Execute(null);
        check(!vm.HasNotice && !vm.IsError, "MVVM persistent notice explicitly dismisses");
        check(notifications > 0, "MVVM Toolkit raises property change notifications");
        check(!MainViewModel.ValidNumber(double.PositiveInfinity, 0, 300) && MainViewModel.ValidNumber(300, 0, 300) && !MainViewModel.ValidNumber(301, 0, 300), "MVVM numeric boundaries validated");
        vm.SelectedMonitor = vm.Monitors[1];
        connected = [first]; service.RefreshDisplays();
        check(vm.SelectedMonitor is null && !vm.RotateCommand.CanExecute("0"), "MVVM monitor removal disables rotation without selecting a replacement");
        connected = [first, second]; service.RefreshDisplays();
        check(vm.SelectedMonitor?.Identity.DevicePath == "monitor-b", "MVVM reconnect retains explicitly chosen stable target");
        DateTime now = new(2026, 9, 10, 0, 0, 0, DateTimeKind.Utc);
        SensorSnapshot sample = SensorSnapshot.Empty("disconnected");
        bool savedCalibration = false;
        var calibration = new CalibrationViewModel([first], 250, () => sample,
            (monitor, angle, direction) => { savedCalibration = monitor.DevicePath == first.DevicePath && angle == 0 && direction == 1; return savedCalibration; }, () => now);
        check(!calibration.NextCommand.CanExecute(null), "MVVM calibration requires an explicit monitor");
        calibration.Selected = calibration.Monitors[0]; calibration.NextCommand.Execute(null);
        check(!calibration.Selecting && !calibration.NextCommand.CanExecute(null), "MVVM calibration cannot capture disconnected data");
        long seq = 0;
        void Feed(double angle)
        { now = now.AddMilliseconds(125); sample = new(angle, now, ++seq, "COM1", 20, "connected"); calibration.Tick(); }
        Feed(0); Feed(0); Feed(0); calibration.NextCommand.Execute(null);
        check(!calibration.NextCommand.CanExecute(null) && !savedCalibration, "MVVM calibration resets stability between stages and does not save early");
        Feed(90); Feed(90); Feed(90); calibration.NextCommand.Execute(null);
        check(calibration.NextText == "保存" && !savedCalibration, "MVVM calibration requests confirmation after right-turn capture");
        calibration.NextCommand.Execute(null);
        check(calibration.Completed && savedCalibration && !calibration.NextCommand.CanExecute(null), "MVVM calibration commits once after explicit confirmation");

        TestShortcutDefaults(check);
    }

    static void TestShortcutDefaults(Action<bool, string> check)
    {
        var defaults = new[]
        {
            (Keys.Up, true, false, false), (Keys.Left, true, false, false), (Keys.Down, true, false, false),
            (Keys.Right, true, false, false), (Keys.G, true, true, false)
        };
        var custom = new[]
        {
            (Keys.Up, false, true, false), (Keys.Left, false, false, true), (Keys.Down, true, false, true),
            (Keys.Right, true, true, false), (Keys.G, true, false, false)
        };
        string[] defaultText = ["Alt + ↑", "Alt + ←", "Alt + ↓", "Alt + →", "Ctrl + Alt + G"];
        string[] customText = ["Ctrl + ↑", "Shift + ←", "Alt + Shift + ↓", "Ctrl + Alt + →", "Alt + G"];
        var registered = new Dictionary<int, (Keys Key, bool Alt, bool Control, bool Shift)>();
        int registerCalls = 0, unregisterCalls = 0;
        bool rejectDefaultOverlay = false;
        using var service = new DesktopService(preview: true, readMonitors: () => [],
            registerKey: (id, key) =>
            {
                registerCalls++;
                if (id == 5 && rejectDefaultOverlay && Chord(key) == defaults[4]) return false;
                registered[id] = Chord(key);
                return true;
            },
            unregisterKey: id => { unregisterCalls++; registered.Remove(id); });
        Hotkey nextKey = new();
        var vm = new MainViewModel(service, () => Task.CompletedTask, row =>
        {
            row.Replace(nextKey);
            return Task.CompletedTask;
        }, () => { });
        ShortcutViewModel[] rows = [.. vm.Shortcuts, vm.OverlayShortcut];

        static (Keys Key, bool Alt, bool Control, bool Shift) Chord(Hotkey key) => (key.Key, key.Alt, key.Control, key.Shift);
        (Keys, bool, bool, bool)[] Draft() => rows.Select(row => Chord(row.Key)).ToArray();
        (Keys, bool, bool, bool)[] Saved()
        {
            var config = service.Config;
            return [.. config.Hotkeys.Select(Chord), Chord(config.OverlayHotkey)];
        }
        string[] Displayed() => rows.Select(row => row.Display).ToArray();
        void Edit(int row, (Keys Key, bool Alt, bool Control, bool Shift) chord)
        {
            nextKey = new() { Key = chord.Key, Alt = chord.Alt, Control = chord.Control, Shift = chord.Shift };
            rows[row].EditCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        }

        check(rows.Select(row => row.Direction).SequenceEqual(["横 0°", "縦 90°", "横 180°", "縦 270°", "数値表示"]) &&
              Draft().SequenceEqual(defaults) && Displayed().SequenceEqual(defaultText), "MVVM shortcut rows start clean in rotation and overlay order");
        int displayChanges = 0;
        rows[0].PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ShortcutViewModel.Display)) displayChanges++; };
        Edit(0, custom[0]);
        check(displayChanges == 1 && rows[0].Display == "Ctrl + ↑\n未適用（保存済み：Alt + ↑）" &&
              Displayed().Skip(1).SequenceEqual(defaultText.Skip(1)), "MVVM only marks the modifier-only edit and notifies the row binding");
        Edit(0, defaults[0]);
        check(displayChanges == 2 && Displayed().SequenceEqual(defaultText), "MVVM re-edit to the saved key clears the marker and notifies the row binding");

        for (int i = 0; i < rows.Length; i++) Edit(i, custom[i]);
        vm.Stable = 1900;
        int savedStable = service.Config.SensorStableMilliseconds;
        vm.ApplyKeysCommand.Execute(null);
        check(Saved().SequenceEqual(custom) && Displayed().SequenceEqual(customText) &&
              service.Config.SensorStableMilliseconds == savedStable && vm.Stable == 1900, "MVVM applies customized keys without committing or resetting an unrelated draft");
        int appliedRegisterCalls = registerCalls, appliedUnregisterCalls = unregisterCalls;
        Edit(0, (Keys.F8, true, false, false));
        Edit(4, (Keys.F9, false, true, false));
        vm.RestoreDefaultKeysCommand.Execute(null);
        string[] defaultsPreview = defaultText.Zip(customText, (draft, saved) => $"{draft}\n未適用（保存済み：{saved}）").ToArray();
        check(Draft().SequenceEqual(defaults) && Displayed().SequenceEqual(defaultsPreview), "MVVM defaults replace earlier edits and show the prior key in all five rows");
        check(Saved().SequenceEqual(custom) && registerCalls == appliedRegisterCalls && unregisterCalls == appliedUnregisterCalls &&
              !service.SensorRequired && !service.OverlayVisible, "MVVM defaults leave saved settings, registrations, and sensor state alone");
        vm.ReloadKeysCommand.Execute(null);
        check(Draft().SequenceEqual(custom) && Displayed().SequenceEqual(customText) && Saved().SequenceEqual(custom) &&
              registerCalls == appliedRegisterCalls && unregisterCalls == appliedUnregisterCalls,
              "MVVM cancel restores all saved shortcuts and clears the five markers without re-registering");

        vm.RestoreDefaultKeysCommand.Execute(null);
        vm.Stable = 1850;
        vm.ApplySensorCommand.Execute(null);
        service.Tick();
        check(Saved().SequenceEqual(custom) && Displayed().SequenceEqual(defaultsPreview) &&
              service.Config.SensorStableMilliseconds == 1850, "MVVM sensor save and periodic refresh leave shortcut drafts and their saved baseline intact");
        Edit(4, defaults[0]);
        vm.ApplyKeysCommand.Execute(null);
        check(vm.HasNotice && vm.IsError && Saved().SequenceEqual(custom) && registerCalls == appliedRegisterCalls &&
              unregisterCalls == appliedUnregisterCalls && rows[4].Display == "Alt + ↑\n未適用（保存済み：Alt + G）",
              "MVVM duplicate overlay fails before registration and keeps its draft and saved marker");
        Edit(4, defaults[4]);
        rejectDefaultOverlay = true;
        vm.ApplyKeysCommand.Execute(null);
        check(vm.HasNotice && vm.IsError && Saved().SequenceEqual(custom) && Displayed().SequenceEqual(defaultsPreview) &&
              registered.OrderBy(entry => entry.Key).Select(entry => entry.Value).SequenceEqual(custom),
              "MVVM registration conflict restores the previous five registrations and keeps the draft visible");
        rejectDefaultOverlay = false;
        vm.ApplyKeysCommand.Execute(null);
        check(!vm.IsError && Saved().SequenceEqual(defaults) && Displayed().SequenceEqual(defaultText) &&
              service.Config.SensorStableMilliseconds == 1850, "MVVM retry clears all markers after saving and retains the other settings");
        Edit(4, custom[4]);
        check(rows[4].Display == "Alt + G\n未適用（保存済み：Ctrl + Alt + G）", "MVVM next edit compares against the newly saved shortcut");
        vm.ReloadKeysCommand.Execute(null);
        appliedRegisterCalls = registerCalls;
        appliedUnregisterCalls = unregisterCalls;
        vm.ApplyKeysCommand.Execute(null);
        check(registerCalls == appliedRegisterCalls + 5 && unregisterCalls == appliedUnregisterCalls + 5 &&
              Displayed().SequenceEqual(defaultText), "MVVM can explicitly re-register the saved shortcut set without edits");
    }
}
