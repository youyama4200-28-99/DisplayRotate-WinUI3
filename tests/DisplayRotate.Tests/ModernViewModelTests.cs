using DisplayRotate.Modern;
using DisplayRotate;

internal static class ModernViewModelTests
{
    static void TestAngleComparison(Action<bool, string> check)
    {
        const string empty = "角度比較: 未記録";
        DateTime now = new(2026, 9, 10, 0, 0, 0, DateTimeKind.Utc);
        SensorSnapshot sample = SensorSnapshot.Empty("disconnected");
        using var service = new DesktopService(preview: true, () => [], readSample: () => sample);
        service.Commit(c =>
        {
            c.OverlayReferenceAngle = 90;
            c.SensorReferenceAngle = 27;
            c.SensorDirection = -1;
            c.SensorPort = "COM9";
        });
        var vm = new MainViewModel(service, () => Task.CompletedTask, _ => Task.CompletedTask, () => { }, () => now);
        vm.Port = "COM8";
        vm.Stable = 1750;
        vm.Shortcuts[0].Replace(vm.Shortcuts[1].Key);
        string saved = System.Text.Json.JsonSerializer.Serialize(service.Config);
        var capture = vm.CaptureAngleComparisonCommand;
        var clear = vm.ClearAngleComparisonCommand;
        int textChanges = 0, commandChanges = 0;
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainViewModel.AngleComparisonText)) textChanges++; };
        capture.CanExecuteChanged += (_, _) => commandChanges++;

        long sequence = 0;
        void Feed(double angle, string port = "COM1", long session = 1)
        {
            now = now.AddMilliseconds(100);
            sample = new(angle, now, ++sequence, port, 20, "connected") { ConnectionId = session };
        }

        capture.Execute(null);
        check(!capture.CanExecute(null) && !clear.CanExecute(null) && vm.AngleComparisonText == empty && !service.SensorRequired,
            "MVVM comparison starts unrecorded and rejects forced capture without a sample");
        vm.ToggleOverlayCommand.Execute(null);
        check(service.OverlayVisible && service.SensorRequired && !vm.AutoEnabled,
            "MVVM comparison can use the existing overlay lease with auto rotation off");
        int changesBeforeFeed = commandChanges;
        Feed(359); service.Tick();
        check(capture.CanExecute(null) && commandChanges > changesBeforeFeed, "MVVM live tick announces comparison command availability");
        check(vm.AngleComparisonText == empty, "MVVM live data alone does not take a reference");
        capture.Execute(null);
        check(clear.CanExecute(null) && vm.AngleComparisonText == "記録角度: 359.0°\n記録との差: 0.0°" && textChanges == 1,
            "MVVM capture shows the uncorrected reference and raises a property change");
        Feed(1); service.Tick();
        check(vm.AngleComparisonText.EndsWith("+2.0°") && textChanges == 2,
            "MVVM live comparison crosses zero forward and raises a property change");
        capture.Execute(null);
        Feed(359); service.Tick();
        check(vm.AngleComparisonText == "記録角度: 1.0°\n記録との差: −2.0°", "MVVM recapture crosses zero backward");
        Feed(181); service.Tick();
        check(vm.AngleComparisonText.EndsWith("−180.0°"), "MVVM exact half-turn uses the negative endpoint");
        Feed(0.96); service.Tick();
        check(vm.AngleComparisonText.EndsWith("差: 0.0°"), "MVVM rounded zero has no minus sign");

        var parser = new WitMotionPacketParser();
        parser.PlanarAngleReceived += angle => Feed(angle);
        parser.Feed([0x55, 0x51, 0x08, 0xF8, 0xD6, 0xFD, 0, 0, 0, 0, 0x79]); // x = -2040, y = -554
        capture.Execute(null);
        parser.Feed([0x55, 0x51, 0xF8, 0x07, 0x2A, 0x02, 0, 0, 0, 0, 0xD1]); // x = 2040, y = 554
        service.Tick();
        check(vm.AngleComparisonText == "記録角度: 285.2°\n記録との差: −180.0°",
            "MVVM opposite accelerometer packets report a negative half-turn despite floating-point noise");

        Feed(0); capture.Execute(null);
        foreach (var (angle, expected) in new[]
        {
            (179.999, "+180.0"), (180.001, "−180.0"), (0.05, "+0.1"), (359.95, "−0.1"),
            (0.04999, "0.0"), (359.95001, "0.0")
        })
        {
            Feed(angle); service.Tick();
            check(vm.AngleComparisonText.EndsWith($"差: {expected}°"), $"MVVM rounds a difference from 0 to {angle} degrees");
        }
        Feed(3.45); capture.Execute(null);
        Feed(0); service.Tick();
        check(vm.AngleComparisonText == "記録角度: 3.5°\n記録との差: −3.5°", "MVVM rounds both the reference and the difference away from zero at a decimal midpoint");

        Feed(40); service.Tick();
        foreach (bool needsSensor in new[] { false, true })
        {
            string before = vm.AngleComparisonText;
            using (service.BeginInteraction(needsSensor))
            {
                check(!capture.CanExecute(null) && !clear.CanExecute(null), "MVVM comparison buttons are disabled during an interaction");
                capture.Execute(null); clear.Execute(null);
                check(vm.AngleComparisonText == before, "MVVM comparison rejects directly executed commands during an interaction");
            }
        }

        Feed(4); service.Tick();
        Feed(359.96); capture.Execute(null);
        check(vm.AngleComparisonText == "記録角度: 0.0°\n記録との差: 0.0°", "MVVM comparison captures the newest sample and wraps the recorded display at 360 degrees");
        Feed(0.02); service.Tick();
        check(vm.AngleComparisonText.EndsWith("+0.1°"), "MVVM comparison uses the unrounded reference for the difference");
        now = now.AddMilliseconds(750); service.Tick();
        check(capture.CanExecute(null) && clear.CanExecute(null), "MVVM comparison accepts the inclusive 750ms boundary");
        now = now.AddTicks(1); capture.Execute(null);
        check(!capture.CanExecute(null) && !clear.CanExecute(null) && vm.AngleComparisonText == empty,
            "MVVM capture rechecks freshness after availability and clears an expired reference");

        Feed(20); capture.Execute(null);
        now = now.AddMilliseconds(751); service.Tick();
        check(vm.AngleComparisonText == empty, "MVVM live tick drops a stale comparison");
        Feed(20); capture.Execute(null);
        Feed(25, session: 2); service.Tick();
        check(capture.CanExecute(null) && vm.AngleComparisonText == empty, "MVVM same-port reconnect between ticks discards the reference");
        capture.Execute(null);
        Feed(30, port: "COM2", session: 2); service.Tick();
        check(vm.AngleComparisonText == empty, "MVVM port switch discards the reference");

        Func<SensorSnapshot, SensorSnapshot>[] invalidate =
        [
            _ => SensorSnapshot.Empty("disconnected"),
            valid => valid with { ReceivedUtc = now.AddHours(1), Connection = "future" },
            valid => valid with { ReceivedUtc = null, Connection = "missing receipt" },
            valid => valid with { Angle = null, Connection = "missing angle" },
            valid => valid with { Angle = double.NaN, Connection = "NaN" },
            valid => valid with { Angle = double.PositiveInfinity, Connection = "positive infinity" },
            valid => valid with { Angle = double.NegativeInfinity, Connection = "negative infinity" },
            valid => valid with { Port = "", Connection = "missing port" }
        ];
        foreach (var invalidateSample in invalidate)
        {
            Feed(35); capture.Execute(null);
            check(clear.CanExecute(null), "MVVM comparison has a recorded angle before the sample becomes invalid");
            sample = invalidateSample(sample);
            service.Tick();
            check(!capture.CanExecute(null) && !clear.CanExecute(null) && vm.AngleComparisonText == empty,
                $"MVVM live tick drops the reference for invalid data: {sample.Connection}");
            capture.Execute(null);
            check(!capture.CanExecute(null) && !clear.CanExecute(null) && vm.AngleComparisonText == empty,
                $"MVVM comparison refuses forced capture of invalid data: {sample.Connection}");
            Feed(40); service.Tick();
            check(capture.CanExecute(null) && vm.AngleComparisonText == empty, "MVVM fresh data never restores an invalidated reference");
        }

        int serviceChanges = 0;
        service.Changed += () => serviceChanges++;
        capture.Execute(null); clear.Execute(null);
        check(serviceChanges == 0 && vm.AngleComparisonText == empty && capture.CanExecute(null) && !clear.CanExecute(null),
            "MVVM manual clear only changes comparison state and allows recapture");
        check(saved == System.Text.Json.JsonSerializer.Serialize(service.Config) && vm.Port == "COM8" && vm.Stable == 1750 &&
            vm.Shortcuts[0].Key.Signature == vm.Shortcuts[1].Key.Signature && service.OverlayVisible,
            "MVVM comparison retains persisted options, unsaved drafts and overlay visibility");
        capture.Execute(null);
        using var reopenedService = new DesktopService(preview: true, () => [], readSample: () => sample);
        var reopened = new MainViewModel(reopenedService, () => Task.CompletedTask, _ => Task.CompletedTask, () => { }, () => now);
        check(reopened.CaptureAngleComparisonCommand.CanExecute(null) && reopened.AngleComparisonText == empty,
            "MVVM comparison reference does not survive reopening with a live feed");
    }

    public static void Run(Action<bool, string> check)
    {
        TestAngleComparison(check);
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
    }
}
