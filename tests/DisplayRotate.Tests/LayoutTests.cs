using DisplayRotate;
using DisplayRotate.Modern;

internal static class LayoutTests
{
    internal static void Run(Action<bool, string> check)
    {
        LayoutScreen main = new("main", "Main", 0, 0, 1920, 1080, 0);
        LayoutScreen side = new("side", "Side", 1920, 0, 1920, 1080, 0);
        IReadOnlyList<LayoutScreen> screens = [main, side];
        RotationLayout Profile(int y = -420) => new() { TargetPath = "side", Orientation = 1,
            Positions = [new() { DevicePath = "main", X = 0, Y = 0 }, new() { DevicePath = "side", X = 1920, Y = y }] };
        check(LayoutRules.Validate(Profile(), screens) == "", "layout supports centered landscape and portrait pair");
        check(LayoutRules.Validate(Profile(0), screens) == "", "layout also supports user-selected top alignment");
        check(LayoutRules.Validate(Profile(), [main]) != "", "layout rejects disconnected monitor set");
        check(LayoutRules.Validate(Profile(), [main, side with { DevicePath = "other" }]) != "", "layout rejects replacement monitor");
        var bad = Profile(); bad.Positions[1].X = 1900;
        check(LayoutRules.Validate(bad, screens) != "", "layout rejects overlapping displays");
        bad.Positions[1].X = 1921;
        check(LayoutRules.Validate(bad, screens) != "", "layout rejects disconnected rectangles");
        bad = Profile(1080);
        check(LayoutRules.Validate(bad, screens) != "", "layout rejects corner-only contact");
        bad = Profile(); bad.Positions[0].Y = -1;
        check(LayoutRules.Validate(bad, screens) != "", "layout preserves primary origin");
        bad = Profile(); bad.Positions[1].X = int.MinValue;
        check(LayoutRules.Validate(bad, screens) != "", "layout bounds check cannot overflow");
        bad = Profile(); bad.Positions[1].DevicePath = "main";
        check(LayoutRules.Validate(bad, screens) != "", "layout rejects duplicate IDs");
        bad = Profile(); bad.Orientation = 4;
        check(LayoutRules.Validate(bad, screens) != "", "layout rejects invalid direction");
        check(LayoutRules.Validate(Profile(), [main, side with { X = 0 }]) != "", "layout rejects ambiguous primary clone");
        var left = Profile(); left.Positions[1].X = -1080;
        check(LayoutRules.Validate(left, screens) == "", "layout accepts negative left coordinates");
        check(LayoutRules.Matches(Profile(), "SIDE", 1, ["SIDE", "MAIN"]), "layout key is order-independent stable identity");
        check(!LayoutRules.Matches(Profile(), "side", 3, ["side", "main"]), "each rotation direction has its own layout");
        using var service = new DesktopService(true, () => [], readLayout: () => screens);
        var vm = new LayoutViewModel(service);
        check(!vm.Enabled && !vm.SaveCommand.CanExecute(null), "layout feature defaults off without loaded draft");
        vm.LoadCommand.Execute(null); vm.Target = vm.Targets[1]; vm.Orientation = 1;
        vm.Rows[1].Y = -420;
        check((service.Config.RotationLayouts.Count == 0), "layout draft does not persist automatically");
        vm.SaveCommand.Execute(null);
        check(service.Config.RotationLayouts.Count == 1 && service.Config.RotationLayouts[0].Positions[1].Y == -420, "layout draft saves centered coordinates");
        check(!service.Config.RotationLayoutsEnabled, "saving profile does not silently enable application");
        vm.Enabled = true; check(service.Config.RotationLayoutsEnabled, "layout opt-in persists");
        vm.Rows[1].Y = double.NaN; vm.SaveCommand.Execute(null);
        check(service.Config.RotationLayouts[0].Positions[1].Y == -420, "NaN draft preserves previous layout");
        vm.Rows[1].Y = -420.5; vm.SaveCommand.Execute(null);
        check(service.Config.RotationLayouts.Count == 1 && vm.Status.Contains("整数"), "fractional coordinates rejected");
        vm.Orientation = 3; vm.Rows[1].Y = -400; vm.SaveCommand.Execute(null);
        check(service.Config.RotationLayouts.Count == 2, "another orientation does not overwrite existing profile");
        vm.Orientation = 1;
        check(vm.Rows[1].Y == -420, "selecting direction reloads its saved profile");
        vm.Rows[1].Y = -200; vm.LoadCommand.Execute(null);
        check(vm.Rows[1].Y == -420, "reload cancels unsaved edits");
        screens = [main]; vm.SaveCommand.Execute(null);
        check(service.Config.RotationLayouts.Count == 2 && vm.Status.Contains("変わりました"), "changed topology blocks stale save");
        screens = [main, side]; vm.DeleteCommand.Execute(null);
        check(service.Config.RotationLayouts.Count == 1 && service.Config.RotationLayouts[0].Orientation == 3, "delete removes only selected direction");
        vm.CaptureCommand.Execute(null);
        check(vm.Rows[1].Y == 0, "capture copies actual coordinates without moving displays");
        check((LayoutTopology.BuildSetFlags(true) & (Native.SDC_ALLOW_CHANGES | Native.SDC_FORCE_MODE_ENUMERATION)) == 0,
            "layout application does not allow mode substitution or forced enumeration");

        var postRotation = new List<LayoutScreen> { main, side with { Width = 1080, Height = 1920, Orientation = 1 } };
        var modes = new Native.DISPLAYCONFIG_MODE_INFO[2];
        for (int i = 0; i < 2; i++) { modes[i].infoType = 1; modes[i].modeInfo.sourceMode = new() { width = (uint)postRotation[i].Width,
            height = (uint)postRotation[i].Height, pixelFormat = 4, position = new() { x = postRotation[i].X, y = postRotation[i].Y } }; }
        var state = new LayoutTopology.State([], modes, postRotation, [0, 1]);
        int validations = 0, applications = 0;
        string error = LayoutTopology.Apply(Profile(), () => state, (s, apply) =>
        {
            if (!apply) validations++;
            else { applications++; state = s with { Screens = [main, postRotation[1] with { Y = -420 }] }; }
            return 0;
        });
        check(error == "" && validations == 1 && applications == 1, "layout validates applies and verifies after rotation");
        check(state.Modes[1].modeInfo.sourceMode.position.y == -420 && modes[1].modeInfo.sourceMode.position.y == 0 && modes[1].modeInfo.sourceMode.width == 1080 &&
            modes[1].modeInfo.sourceMode.height == 1920 && modes[1].modeInfo.sourceMode.pixelFormat == 4, "layout changes position without changing source size or format");
        error = LayoutTopology.Apply(Profile(), () => state, (_, _) => throw new Exception("unchanged layout must not call native setter"));
        check(error == "", "already matching layout does not reapply display configuration");
        state = state with { Screens = postRotation, Modes = modes };
        modes[1].modeInfo.sourceMode.position.y = 0;
        applications = 0;
        error = LayoutTopology.Apply(Profile(), () => state, (_, apply) => { if (apply) applications++; return 87; });
        check(error.Contains("87") && applications == 0, "failed validation never applies a layout");
        state = state with { Screens = [main, side] };
        error = LayoutTopology.Apply(Profile(), () => state, (_, _) => throw new Exception("wrong orientation must not be applied"));
        check(error.Contains("回転方向"), "rapid rotation change prevents outdated layout application");
        state = state with { Screens = postRotation };
        var baseline = state;
        var changedModes = (Native.DISPLAYCONFIG_MODE_INFO[])state.Modes.Clone();
        changedModes[1].modeInfo.sourceMode.pixelFormat = 3;
        var changed = state with { Modes = changedModes };
        int reads = 0; applications = 0;
        error = LayoutTopology.Apply(Profile(), () => ++reads == 1 ? baseline : changed, (_, apply) => { if (apply) applications++; return 0; });
        check(error.Contains("検証中") && applications == 0, "mode change between validation and apply aborts without write");
        error = LayoutTopology.Apply(Profile(), () => changed, (_, _) => throw new Exception("stale expected state must not be validated"), expected: baseline);
        check(error.Contains("安定確認後"), "state change after stability check prevents application");
        reads = 0;
        error = LayoutTopology.Apply(Profile(), () => ++reads < 3 ? baseline : changed, (_, _) => 0);
        check(error.Contains("表示モード"), "post-apply mode drift reported even when API reports success");
        var started = DateTime.UtcNow;
        var stability = new LayoutStabilityWindow(started);
        check(!stability.Observe(baseline, started), "one snapshot cannot prove stability");
        check(!stability.Observe(baseline, started.AddMilliseconds(300)), "old 300ms delay is not sufficient");
        stability.Observe(baseline, started.AddMilliseconds(600));
        check(stability.Observe(baseline, started.AddMilliseconds(1000)), "continuous unchanged snapshots become stable after one second");
        check(!stability.Observe(changed, started.AddMilliseconds(1100)), "mode change resets stability duration");
        stability.Observe(changed, started.AddMilliseconds(1500));
        check(!stability.Observe(changed, started.AddMilliseconds(2200)), "observation gaps invalidate stability");
        stability.Reset();
        check(!stability.Observe(changed, started.AddMilliseconds(2300)), "display change notification resets observation");
        check(stability.Expired(started.AddSeconds(8)) && !stability.Observe(changed, started.AddSeconds(8)), "unstable configuration times out without apply");
        check(stability.Expired(started.AddSeconds(-1)), "clock moving backwards aborts stability wait");
        check(LayoutTopology.Same(baseline, baseline), "snapshot mode comparison is reflexive");
        check(!LayoutTopology.Same(baseline, changed, true), "ignoring position does not ignore pixel format changes");
        service.Commit(c => { c.AutoRotateEnabled = true; c.RotationLayoutsEnabled = true; });
        service.StopLayout("test failure");
        check(!service.Config.RotationLayoutsEnabled && service.Config.AutoRotateEnabled && service.IsError,
            "layout fault disables placement but preserves automatic rotation setting");
        service.SetLayoutsEnabled(true);
        check(service.Config.RotationLayoutsEnabled, "explicit opt-in can reenable placement after safety stop");
    }
}
