using DisplayRotate;
using DisplayRotate.Modern;
using System.Runtime.InteropServices;
using System.Text.Json;

internal static class OverlayTests
{
    public static void Run(Action<bool, string> check)
    {
        DateTime now = DateTime.UtcNow;
        var sample = new SensorSnapshot(123.45, now, 1, "COM7", 20, "connected");
        check(SensorOverlayText.Value(sample, now) == "123.5°", "overlay shows sensor angle to one decimal");
        check(SensorOverlayText.Detail(sample, now).Contains("COM7"), "overlay identifies active sensor port");
        check(SensorOverlayText.Value(sample, now.AddMilliseconds(751)) == "—", "overlay never retains a stale reading");
        check(SensorOverlayText.Value(sample with { Angle = double.NaN }, now) == "—", "overlay rejects NaN");
        check(SensorOverlayText.Value(sample with { Angle = double.PositiveInfinity }, now) == "—", "overlay rejects infinity");
        check(SensorOverlayText.Value(SensorSnapshot.Empty("disconnected"), now) == "—", "overlay shows placeholder after disconnect");
        check(SensorOverlayText.Value(sample with { ReceivedUtc = now.AddSeconds(1) }, now) == "—", "overlay rejects future timestamps");
        var migrated = JsonSerializer.Deserialize<AppConfig>("{}")!;
        check(migrated.OverlayHotkey.Control && migrated.OverlayHotkey.Alt && migrated.OverlayHotkey.Key == Keys.G,
            "existing settings acquire Ctrl Alt G without a migration write");
        using var service = new DesktopService(true, () => []);
        var vm = new MainViewModel(service, () => Task.CompletedTask, _ => Task.CompletedTask, () => { });
        check(!service.OverlayVisible && !service.SensorRequired, "overlay starts hidden with sensor off");
        vm.ToggleOverlayCommand.Execute(null);
        check(service.OverlayVisible && service.SensorRequired && !service.Config.AutoRotateEnabled, "numeric-only mode requests sensor without enabling rotation");
        using (service.BeginInteraction(true))
        {
            service.Tick(); service.ToggleOverlay();
            check(service.OverlayVisible && !vm.ToggleOverlayCommand.CanExecute(null), "calibration blocks conflicting overlay toggles");
        }
        check(service.SensorRequired, "calibration cleanup preserves overlay sensor lease");
        service.ToggleOverlay();
        check(!service.SensorRequired && !service.OverlayVisible, "hiding numeric-only overlay releases sensor");
        using (service.BeginInteraction(true)) check(service.SensorRequired, "calibration requests sensor independently");
        check(!service.SensorRequired, "calibration releases its own sensor lease");
        service.SetEnabled(true); service.ToggleOverlay(); service.ToggleOverlay();
        check(service.SensorRequired && service.Config.AutoRotateEnabled, "hiding overlay does not stop automatic rotation sensor");
        service.ToggleOverlay(); service.SetEnabled(false);
        check(service.SensorRequired && service.OverlayVisible, "disabling rotation retains visible overlay sensor");
        using (service.BeginInteraction(true)) { service.HideOverlay(); check(service.SensorRequired, "error cleanup preserves calibration sensor"); }
        check(!service.SensorRequired, "error cleanup can hide overlay while busy");
        var oldKey = service.Config.OverlayHotkey.Signature;
        vm.OverlayShortcut.Replace(service.Config.Hotkeys[0]); vm.ApplyKeysCommand.Execute(null);
        check(service.IsError && service.Config.OverlayHotkey.Signature == oldKey, "overlay cannot duplicate rotation shortcut");
        vm.OverlayShortcut.Replace(new Hotkey { Key = Keys.None }); vm.ApplyKeysCommand.Execute(null);
        check(service.IsError && service.Config.OverlayHotkey.Signature == oldKey, "empty overlay key preserves saved settings");
        vm.OverlayShortcut.Replace(new Hotkey { Control = true, Shift = true, Key = Keys.F8 }); vm.ApplyKeysCommand.Execute(null);
        check(!service.IsError && service.Config.OverlayHotkey.Key == Keys.F8, "custom overlay shortcut commits");
        vm.OverlayShortcut.Replace(new Hotkey { Key = Keys.F9 }); vm.ReloadKeysCommand.Execute(null);
        check(vm.OverlayShortcut.Key.Key == Keys.F8, "overlay shortcut cancellation restores committed setting");
        check(!DesktopService.ValidOverlayKey(new Hotkey { Key = Keys.ControlKey }) &&
            !DesktopService.ValidOverlayKey(new Hotkey { Key = Keys.Escape }), "modifier-only and Escape overlay keys rejected");
        var registered = new Dictionary<int, string>();
        using (var fake = new DesktopService(true, () => [], (id, key) =>
        {
            if (key.Key == Keys.F12 || registered.ContainsValue(key.Signature)) return false;
            registered[id] = key.Signature; return true;
        }, id => registered.Remove(id)))
        {
            check(fake.ApplyKeys(fake.Config.Hotkeys) && registered.Count == 5, "all five shortcuts register together");
            check(!fake.ApplyKeys(fake.Config.Hotkeys, new Hotkey { Key = Keys.F12 }) && registered.Count == 5 &&
                registered[5] == fake.Config.OverlayHotkey.Signature, "OS hotkey conflict restores all prior registrations");
            using (fake.BeginInteraction(false)) check(registered.Count == 0, "key editor releases all five global shortcuts");
            check(registered.Count == 5, "key editor restores all five registrations");
        }
        check(registered.Count == 0, "dispose releases overlay and rotation shortcuts");
        var reading = new SensorSnapshot(275, DateTime.UtcNow, 3, "COM7", 20, "connected");
        using var calibrationService = new DesktopService(true, () => [], readSample: () => reading);
        var calibrationVm = new MainViewModel(calibrationService, () => Task.CompletedTask, _ => Task.CompletedTask, () => { });
        calibrationService.Commit(c => { c.SensorReferenceAngle = 37; c.SensorDirection = -1; });
        check(calibrationVm.CalibrateOverlayCommand.CanExecute(null), "fresh sensor enables display calibration");
        calibrationVm.CalibrateOverlayCommand.Execute(null);
        check(calibrationService.Config.OverlayReferenceAngle == 275 && !calibrationService.IsError, "display calibration commits current angle");
        check(calibrationService.Config.Copy().OverlayReferenceAngle == 275, "display calibration survives settings serialization");
        check(calibrationService.Config.SensorReferenceAngle == 37 && calibrationService.Config.SensorDirection == -1 &&
            !calibrationService.Config.AutoRotateEnabled, "display calibration does not change automatic rotation settings");
        check(SensorOverlayText.Value(reading, DateTime.UtcNow, 275) == "0.0°", "calibrated pose displays zero");
        check(SensorOverlayText.Value(reading with { Angle = 5 }, DateTime.UtcNow, 275) == "90.0°", "display calibration wraps through 360 degrees");
        check(SensorOverlayText.Value(reading with { Angle = 274.99 }, DateTime.UtcNow, 275) == "0.0°", "rounded full turn displays zero instead of 360");
        check(SensorOverlayText.Value(reading, DateTime.UtcNow, double.NaN) == "—", "invalid calibration never displays a number");
        using (calibrationService.BeginInteraction(false))
        {
            calibrationService.ResetOverlayCalibration(); calibrationService.CalibrateOverlay();
            check(calibrationService.Config.OverlayReferenceAngle == 275, "busy interaction prevents display calibration changes");
        }
        reading = reading with { ReceivedUtc = DateTime.UtcNow.AddSeconds(-2) }; calibrationService.Tick();
        check(!calibrationVm.CalibrateOverlayCommand.CanExecute(null), "stale sensor disables display calibration");
        calibrationService.CalibrateOverlay();
        check(calibrationService.IsError && calibrationService.Config.OverlayReferenceAngle == 275, "stale calibration attempt retains prior reference");
        reading = SensorSnapshot.Empty("disconnected"); calibrationService.CalibrateOverlay();
        check(calibrationService.Config.OverlayReferenceAngle == 275, "disconnect cannot erase display calibration");
        calibrationVm.ResetOverlayCalibrationCommand.Execute(null);
        check(calibrationService.Config.OverlayReferenceAngle == 0 && !calibrationService.IsError, "display calibration resets even without sensor");
    }
    internal static void RunNative(Action<bool, string> check)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var overlay = new SensorOverlay();
                var now = DateTime.UtcNow;
                var sample = new SensorSnapshot(123.4, now, 1, "COM7", 20, "connected");
                IntPtr before = GetForegroundWindow();
                overlay.Update(true, sample, "Ctrl + Alt + G", now);
                Application.DoEvents();
                check(overlay.Visible && IsWindowVisible(overlay.Handle), "native overlay is visible");
                int styles = GetWindowLong(overlay.Handle, -20);
                check((styles & SensorOverlay.ExtendedStyles) == SensorOverlay.ExtendedStyles && (styles & 8) != 0,
                    $"native overlay is layered click-through no-activate topmost tool window (styles=0x{styles:X})");
                check(GetForegroundWindow() == before, "showing overlay leaves foreground application unchanged");
                check(GetLayeredWindowAttributes(overlay.Handle, out _, out byte alpha, out _) && alpha == 210, "native overlay uses translucent opacity");
                string output = Path.GetFullPath("artifacts/overlay-smoke"); Directory.CreateDirectory(output);
                overlay.SavePreview(Path.Combine(output, "dark-value.png"));
                overlay.SetTheme(false); overlay.SavePreview(Path.Combine(output, "light-value.png"));
                overlay.Update(true, sample, "Ctrl + Alt + G", now.AddSeconds(2));
                overlay.SavePreview(Path.Combine(output, "stale.png"));
                overlay.Update(false, sample, "Ctrl + Alt + G", now);
                check(!IsWindowVisible(overlay.Handle), "native overlay hides without destruction");
                overlay.Update(true, sample, "Ctrl + Alt + G", now);
                IntPtr handle = overlay.Handle; overlay.Dispose();
                check(!IsWindow(handle), "native overlay window destroyed on cleanup");
                using var menuService = new DesktopService(true, () => []);
                using var menu = menuService.CreateTrayMenu();
                int opened = 0, exited = 0;
                menuService.OpenRequested += () => opened++;
                menuService.ExitRequested += () => exited++;
                check(menu.Items[0].Text == "設定を開く" && menu.Items[2].Text == "終了", "tray menu exposes settings and exit");
                menu.Items[0].PerformClick();
                check(opened == 1 && exited == 0, "tray settings action only requests settings");
                menu.Items[2].PerformClick(); menu.Items[2].PerformClick();
                check(exited == 1 && opened == 1, "tray exit action requests termination exactly once");
                int lateRegistrations = 0;
                var ending = new DesktopService(true, () => [], (_, _) => { lateRegistrations++; return true; }, _ => { });
                var pending = ending.BeginInteraction(false); ending.Dispose(); pending.Dispose();
                check(lateRegistrations == 0, "closing during dialog does not reregister shortcuts after disposal");
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
        if (failure is not null) throw new Exception("Overlay smoke failed", failure);
    }
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool GetLayeredWindowAttributes(IntPtr hwnd, out uint key, out byte alpha, out uint flags);
}
