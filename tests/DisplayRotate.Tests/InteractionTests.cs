using DisplayRotate;

internal static class InteractionTests
{
    public static void Run(Action<bool, string> check)
    {
        var origin = new DateTime(2026, 9, 10, 0, 0, 0, DateTimeKind.Utc);
        long sequence = 0;
        SensorSnapshot Sample(double angle, DateTime time) => new(angle, time, ++sequence, "COM4", 20, "connected");
        int? Feed(AutoRotationController controller, double angle, int fromMs, int toMs, bool suspended = false)
        {
            int? emitted = null;
            for (int ms = fromMs; ms <= toMs; ms += 100)
            {
                var time = origin.AddMilliseconds(ms);
                emitted = controller.Evaluate(Sample(angle, time), time, true, suspended, 0, 1) ?? emitted;
            }
            return emitted;
        }

        var controller = new AutoRotationController(); controller.Configure(300);
        controller.Gate.Paused = true;
        check(Feed(controller, 90, 0, 1000) is null, "integration: pause prevents stable orientation from applying");
        controller.Gate.Paused = false;
        check(Feed(controller, 90, 1100, 1300) is null, "integration: resume waits for new stable samples");
        check(Feed(controller, 90, 1400, 1400) == 1, "integration: same posture applies after resume without physical movement");
        controller.Acknowledge(1, true, origin.AddMilliseconds(1400));
        check(Feed(controller, 90, 1500, 2500) is null, "integration: successful orientation is not reapplied repeatedly");

        controller.ManualRotation(origin.AddSeconds(3), 2);
        check(Feed(controller, 90, 3000, 4900) is null && controller.Gate.RemainingSeconds(origin.AddSeconds(4)) == 1,
            "integration: manual priority blocks sensor and reports remaining time");
        check(Feed(controller, 90, 5000, 5300) == 1,
            "integration: cooldown expiry reevaluates unchanged posture");
        controller.Acknowledge(1, false, origin.AddMilliseconds(5300));
        check(Feed(controller, 90, 5400, 10200) is null && Feed(controller, 90, 10300, 10300) == 1,
            "integration: failed apply retries with fresh stable posture after bounded delay");
        controller.Acknowledge(1, true, origin.AddMilliseconds(10300));

        var stale = Sample(180, origin.AddSeconds(11));
        check(controller.Evaluate(stale, origin.AddSeconds(12), true, false, 0, 1) is null,
            "integration: stale sensor reading never applies");
        check(Feed(controller, 180, 12100, 12300) is null && Feed(controller, 180, 12400, 12400) == 2,
            "integration: new readings must stabilize after a data gap");
        check(Feed(controller, 0, 13000, 14000, true) is null, "integration: calibration and key editing suppress auto rotation");
        controller.ResumeNow();
        check(!controller.Gate.Paused && controller.Gate.RemainingSeconds(origin.AddSeconds(14)) == 0,
            "resume-now clears cooldown");

        var window = new StableSampleWindow(300); window.Reset(origin);
        var frozen = Sample(359, origin);
        window.Observe(frozen, origin);
        window.Observe(frozen, origin.AddMilliseconds(400));
        check(!window.Ready(origin.AddMilliseconds(400)), "calibration cannot stabilize by repeatedly polling one sample");
        for (int ms = 100; ms <= 400; ms += 100) window.Observe(Sample(ms == 200 ? 1 : 359, origin.AddMilliseconds(ms)), origin.AddMilliseconds(ms));
        check(window.Ready(origin.AddMilliseconds(400)), "calibration accepts stable angles across 0/360 boundary");
        check(!window.Ready(origin.AddSeconds(2)), "calibration rejects readings after unplugging");
        window.Reset(origin.AddSeconds(3));
        window.Observe(frozen, origin.AddSeconds(3));
        check(!window.Ready(origin.AddSeconds(3)), "new calibration step rejects previous-step sample");
        for (int ms = 3000; ms <= 3200; ms += 100) window.Observe(Sample(0, origin.AddMilliseconds(ms)), origin.AddMilliseconds(ms));
        window.Observe(Sample(20, origin.AddMilliseconds(3300)), origin.AddMilliseconds(3300));
        check(!window.Ready(origin.AddMilliseconds(3300)), "calibration resets dwell after movement");

        var originalMonitor = new MonitorIdentity(@"\\.\DISPLAY2", "path-original", "Original");
        var otherMonitor = new MonitorIdentity(@"\\.\DISPLAY2", "path-other", "Other");
        check(DisplayIdentityResolver.ResolveFrom([otherMonitor], originalMonitor.DevicePath, originalMonitor.GdiDeviceName) == "",
            "missing stable monitor cannot fall back to recycled DISPLAY number");
        var moved = originalMonitor with { GdiDeviceName = @"\\.\DISPLAY4" };
        check(DisplayIdentityResolver.ResolveFrom([otherMonitor, moved], originalMonitor.DevicePath, originalMonitor.GdiDeviceName) == moved.GdiDeviceName,
            "stable monitor follows changed DISPLAY number");
        check(DisplayIdentityResolver.ResolveFrom([], "", @"\\.\DISPLAY2") == "", "unknown legacy monitor is not returned blindly");

        var initial = new AppConfig();
        AppConfig? saved = null;
        var session = new SettingsSession(initial, c => saved = c);
        var draft = session.Current.Copy(); draft.SensorPort = "COM99"; draft.Hotkeys[0].Key = Keys.F8;
        check(session.TryUpdate(c => c.AutoRotatePaused = true, out _) && saved!.AutoRotatePaused && saved.SensorPort == "" &&
            saved.Hotkeys[0].Key == Keys.Up, "runtime pause saves without leaking connection or hotkey draft");
        check(initial.AutoRotatePaused == false, "settings session does not mutate its caller's original config");
        bool failWrite = true;
        var failure = new SettingsSession(initial, _ => { if (failWrite) throw new IOException("read-only"); });
        check(!failure.TryUpdate(c => c.AutoRotateEnabled = true, out string error) && !failure.Current.AutoRotateEnabled && error == "read-only",
            "failed persistence preserves committed runtime settings");
        failWrite = false;
        check(failure.TryUpdate(c => c.AutoRotateEnabled = true, out _) && failure.Current.AutoRotateEnabled,
            "settings can be committed after storage recovers");
        var result = new CalibrationResult(moved, 12, -1);
        session.TryUpdate(c => { c.SensorMonitorDevicePath = "old"; c.SensorMonitorFriendlyName = "Old"; }, out _);
        check(session.TryUpdate(result.ApplyTo, out _) && session.Current.SensorMonitorDevicePath == moved.DevicePath &&
            session.Current.SensorMonitorFriendlyName == moved.FriendlyName && session.Current.SensorDirection == -1,
            "calibration commits identity and direction together");

        var keyEdit = new HotkeyEditSession(initial.Hotkeys[0]); keyEdit.Start();
        keyEdit.Capture(Keys.Control | Keys.K);
        check(keyEdit.Candidate.Key == Keys.K && keyEdit.Candidate.Control && !keyEdit.Recording,
            "key recorder captures modifiers and exits recording state");
        keyEdit.Start(); keyEdit.Capture(Keys.Escape);
        check(keyEdit.Candidate.Signature == initial.Hotkeys[0].Signature && !keyEdit.Recording,
            "Escape cancels key edit without replacing original");
        var notice = new NoticeState(); notice.Show("Calibration failed");
        var healthy = Sample(90, origin);
        check(healthy.IsFresh(origin) && notice.Text == "Calibration failed", "live sensor data does not replace persistent error notice");
    }
}
