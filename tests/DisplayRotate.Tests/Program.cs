using DisplayRotate;

int passed = 0;
void Check(bool condition, string name)
{
    if (!condition) throw new Exception($"FAILED: {name}");
    Console.WriteLine($"PASS: {name}");
    passed++;
}

Hotkey[] Defaults() =>
[
    new() { Alt = true, Key = Keys.Up }, new() { Alt = true, Key = Keys.Left },
    new() { Alt = true, Key = Keys.Down }, new() { Alt = true, Key = Keys.Right }
];

Check(AppConfig.ValidateHotkeys(Defaults()), "valid hotkeys accepted");
Check(!AppConfig.ValidateHotkeys(null), "null hotkeys rejected");
Check(!AppConfig.ValidateHotkeys([]), "wrong count rejected");
var missing = Defaults(); missing[0].Key = Keys.None;
Check(!AppConfig.ValidateHotkeys(missing), "empty key rejected");
var duplicate = Defaults(); duplicate[3] = new() { Alt = true, Key = Keys.Up };
Check(!AppConfig.ValidateHotkeys(duplicate), "duplicate rejected");
Check(new Hotkey { Control = true, Alt = true, Shift = true, Key = Keys.A }.ToString() == "Ctrl + Alt + Shift + A", "hotkey formatting");

uint validateFlags = DisplayConfigRotation.BuildSetFlags(apply: false);
uint applyFlags = DisplayConfigRotation.BuildSetFlags(apply: true);
Check((validateFlags & Native.SDC_VALIDATE) != 0 && (validateFlags & Native.SDC_FORCE_MODE_ENUMERATION) == 0,
    "display validation does not use force mode enumeration");
Check((applyFlags & Native.SDC_APPLY) != 0 && (applyFlags & Native.SDC_FORCE_MODE_ENUMERATION) != 0,
    "display apply forces NVIDIA mode enumeration");
Check(DisplayConfigRotation.IsExpectedRotation(1, 0) && DisplayConfigRotation.IsExpectedRotation(4, 3),
    "native display rotation maps to application orientation");
Check(!DisplayConfigRotation.IsExpectedRotation(1, 3) && !DisplayConfigRotation.IsExpectedRotation(0, 0),
    "display rotation verification rejects mismatches");
Check(DisplayIdentityResolver.PathsMatch(@"\\?\DISPLAY#ABC ", @"\\?\display#abc"),
    "stable monitor paths compare case-insensitively and ignore edge whitespace");
Check(!DisplayIdentityResolver.PathsMatch("", @"\\?\DISPLAY#ABC"),
    "empty monitor identity never matches");

var gate = new AutoRotationGate();
var gateNow = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
Check(gate.CanAutoRotate(gateNow), "auto rotation gate starts open");
gate.RecordManualRotation(gateNow, 30);
Check(!gate.CanAutoRotate(gateNow.AddSeconds(29)), "manual rotation suppresses sensor rotation");
Check(gate.CanAutoRotate(gateNow.AddSeconds(30)), "manual override cooldown expires");
gate.Paused = true;
Check(!gate.CanAutoRotate(gateNow.AddMinutes(1)), "paused auto rotation stays locked");

var mode = new Native.DEVMODE { dmPelsWidth = 1920, dmPelsHeight = 1080, dmDisplayOrientation = 0 };
DisplayRotation.PrepareMode(ref mode, 1);
Check(mode.dmPelsWidth == 1080 && mode.dmPelsHeight == 1920, "landscape to portrait swaps dimensions");
Check(mode.dmDisplayOrientation == 1, "orientation applied");
Check((mode.dmFields & Native.DM_DISPLAYORIENTATION) != 0, "orientation field marked");
DisplayRotation.PrepareMode(ref mode, 3);
Check(mode.dmPelsWidth == 1080 && mode.dmPelsHeight == 1920, "portrait to portrait preserves dimensions");
DisplayRotation.PrepareMode(ref mode, 2);
Check(mode.dmPelsWidth == 1920 && mode.dmPelsHeight == 1080, "portrait to landscape swaps dimensions");

var oldBounds = new Native.RECT { Left = 1920, Top = -200, Right = 3840, Bottom = 880 };
var newBounds = new Native.RECT { Left = 1920, Top = -200, Right = 3000, Bottom = 1720 };
var mappedCenter = CursorPositionRestorer.Map(
    new Native.POINT { X = 2880, Y = 340 }, oldBounds, newBounds);
Check(Math.Abs(mappedCenter.X - 2460) <= 1 && Math.Abs(mappedCenter.Y - 760) <= 1,
    "cursor relative position preserved after rotation");
var mappedOutside = CursorPositionRestorer.Map(
    new Native.POINT { X = 9999, Y = -9999 }, oldBounds, newBounds);
Check(mappedOutside.X == 2999 && mappedOutside.Y == -200,
    "cursor restoration clamps to rotated monitor bounds");
var mappedBottomRight = CursorPositionRestorer.Map(
    new Native.POINT { X = 3839, Y = 879 }, oldBounds, newBounds);
Check(mappedBottomRight.X == 2999 && mappedBottomRight.Y == 1719,
    "cursor bottom-right edge maps exactly to rotated monitor edge");
var mappedDegenerate = CursorPositionRestorer.Map(
    new Native.POINT { X = 0, Y = 0 }, new Native.RECT(), new Native.RECT { Left = -1, Top = -1, Right = 0, Bottom = 0 });
Check(mappedDegenerate.X == -1 && mappedDegenerate.Y == -1,
    "cursor mapping handles degenerate bounds safely");

static byte[] AccelerationPacket(short x, short y, short z)
{
    byte[] packet = [0x55, 0x51, (byte)x, (byte)(x >> 8), (byte)y, (byte)(y >> 8), (byte)z, (byte)(z >> 8), 0, 0, 0];
    for (int i = 0; i < 10; i++) packet[10] += packet[i];
    return packet;
}

var parser = new WitMotionPacketParser();
var angles = new List<double>();
parser.PlanarAngleReceived += angles.Add;
// WIT acceleration packets use +/-16 g; a stationary 1 g reading is about 2048.
var landscapePacket = AccelerationPacket(0, -2048, 0);
parser.Feed(landscapePacket.AsSpan(0, 4));
parser.Feed(landscapePacket.AsSpan(4));
Check(angles.Count == 1 && Math.Abs(angles[0]) < 0.1, "WitMotion fragmented landscape packet parsed");
parser.Feed(AccelerationPacket(2048, 0, 0));
Check(angles.Count == 2 && Math.Abs(angles[1] - 90) < 0.1, "WitMotion portrait packet parsed");
var corruptPacket = AccelerationPacket(0, 2048, 0); corruptPacket[10]++;
parser.Feed(corruptPacket);
Check(angles.Count == 2, "WitMotion packet with invalid checksum rejected");
parser.Feed(AccelerationPacket(0, -200, 0));
Check(angles.Count == 2, "near free-fall acceleration rejected");
parser.Feed(AccelerationPacket(0, -6000, 0));
Check(angles.Count == 2, "strong transient acceleration rejected");
parser.Feed(AccelerationPacket(100, -100, 2048));
Check(angles.Count == 2, "face-up sensor reading rejected");
var identity = new byte[] { 0x55, 0x5A, (byte)'D', (byte)'R', (byte)'P', (byte)'I', (byte)'C', (byte)'O', 1, 0, 0 };
for (int i = 0; i < 10; i++) identity[10] += identity[i];
bool identified = false;
parser.DeviceIdentified += () => identified = true;
parser.Feed(identity);
Check(identified, "DisplayRotate Pico identity packet detected");

Check(SensorPortDiscovery.OrderCandidates("COM4", ["COM7", "COM4", "COM9"], true)
    .SequenceEqual(["COM4", "COM7", "COM9"]), "preferred sensor port is probed first without duplicates");
Check(SensorPortDiscovery.OrderCandidates("COM4", ["COM7"], false).SequenceEqual(["COM4"]),
    "manual sensor mode probes only selected port");
Check(SensorCalibration.TryDetermineDirection(5, 96, out int positiveDirection) && positiveDirection == 1,
    "calibration detects positive right-turn sensor mounting");
Check(SensorCalibration.TryDetermineDirection(350, 262, out int negativeDirection) && negativeDirection == -1,
    "calibration detects reversed sensor mounting");
Check(!SensorCalibration.TryDetermineDirection(0, 20, out _),
    "calibration rejects insufficient physical rotation");

var detector = new OrientationDetector(1000);
var started = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
Check(detector.Observe(90, 0, started) is null, "orientation waits before rotation");
Check(detector.Observe(90, 0, started.AddMilliseconds(999)) is null, "orientation remains pending before stable interval");
Check(detector.Observe(90, 0, started.AddMilliseconds(1000)) == 1, "stable orientation emits clockwise portrait");
Check(detector.Observe(90, 0, started.AddSeconds(2)) is null, "same orientation is not emitted repeatedly");
Check(detector.Observe(132, 0, started.AddSeconds(3)) is null, "ambiguous angle is rejected");
var reversedDetector = new OrientationDetector(250);
Check(reversedDetector.Observe(270, 0, started, -1) is null &&
      reversedDetector.Observe(270, 0, started.AddMilliseconds(250), -1) == 1,
    "orientation detector applies calibrated sensor direction");

var invalid = DisplayRotation.RotateAtCursor(-1);
Check(!invalid.Success && invalid.Message.Length > 0, "invalid orientation safely rejected");

Native.GetCursorPos(out var point);
var monitor = Native.MonitorFromPoint(point, Native.MONITOR_DEFAULTTOPRIMARY);
var info = new Native.MONITORINFOEX { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.MONITORINFOEX>() };
bool isCi = string.Equals(Environment.GetEnvironmentVariable("CI"), "true", StringComparison.OrdinalIgnoreCase);
if (isCi)
{
    Console.WriteLine("SKIP: hardware display diagnostics (CI virtual display)");
}
else if (monitor != IntPtr.Zero && Native.GetMonitorInfo(monitor, ref info))
{
    Check(true, "current monitor detected");
    if (DisplayIdentityResolver.TryGetIdentity(info.szDevice!, out var monitorIdentity))
        Check(monitorIdentity.GdiDeviceName.Equals(info.szDevice, StringComparison.OrdinalIgnoreCase) &&
              !string.IsNullOrWhiteSpace(monitorIdentity.DevicePath), "stable identity resolved for current monitor");
    else
        Console.WriteLine("SKIP: stable monitor identity unavailable from this display driver");
    for (int orientation = 0; orientation < 4; orientation++)
    {
        var result = DisplayConfigRotation.Set(info.szDevice!, orientation, apply: false);
        if (result.ErrorCode == 5)
            Console.WriteLine($"SKIP: DisplayConfig validation {orientation} (access denied; not a passed hardware check)");
        else Check(result.Success, $"DisplayConfig validates orientation {orientation} ({result.Message})");
    }
}
else
{
    Console.WriteLine("SKIP: hardware display diagnostics (no interactive monitor, expected on CI)");
}

InteractionTests.Run(Check);
ModernViewModelTests.Run(Check);
HotplugTests.Run(Check);
OverlayTests.Run(Check);
LayoutTests.Run(Check);
if (args.Contains("--ui-smoke")) OverlayTests.RunNative(Check);
if (args.Contains("--ui-smoke")) UiSmokeTests.Run(Check);
Console.WriteLine($"ALL PASSED: {passed}");
