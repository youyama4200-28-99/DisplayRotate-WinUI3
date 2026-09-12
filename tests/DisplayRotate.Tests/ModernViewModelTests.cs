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
    }
}
