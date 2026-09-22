using System.Runtime.InteropServices;
using System.Text.Json;

namespace DisplayRotate;

#if !DISPLAYROTATE_CORE
internal static class Program
{
    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();
        using var mutex = new Mutex(true, "DisplayRotate.SingleInstance", out bool first);
        if (!first) { MessageBox.Show("DisplayRotate は既に起動しています。", "DisplayRotate"); return; }
        Application.Run(new MainForm());
    }
}
#endif


internal sealed class Hotkey
{
    public Hotkey Copy() => new() { Key = Key, Alt = Alt, Control = Control, Shift = Shift };
    public Keys Key { get; set; }
    public bool Alt { get; set; }
    public bool Control { get; set; }
    public bool Shift { get; set; }
    public uint NativeModifiers => (Alt ? Native.MOD_ALT : 0) | (Control ? Native.MOD_CONTROL : 0) | (Shift ? Native.MOD_SHIFT : 0);
    public string Signature => $"{NativeModifiers}:{(int)Key}";
    public override string ToString()
    {
        if (Key == Keys.None) return "クリックして入力";
        var parts = new List<string>();
        if (Control) parts.Add("Ctrl"); if (Alt) parts.Add("Alt"); if (Shift) parts.Add("Shift");
        parts.Add(Key switch { Keys.Up => "↑", Keys.Down => "↓", Keys.Left => "←", Keys.Right => "→", _ => Key.ToString() });
        return string.Join(" + ", parts);
    }
}

internal sealed class AppConfig
{
    public AppConfig Copy() => JsonSerializer.Deserialize<AppConfig>(JsonSerializer.Serialize(this))!;
    public bool FirstRun { get; set; } = true;
    public bool AutoRotateEnabled { get; set; }
    public string SensorPort { get; set; } = "";
    public int SensorBaudRate { get; set; } = 115200;
    public int SensorStableMilliseconds { get; set; } = 1000;
    public bool AutoRotatePaused { get; set; }
    public int ManualOverrideSeconds { get; set; } = 30;
    public bool SensorAutoDetect { get; set; } = true;
    public int SensorDirection { get; set; } = 1;
    public string SensorMonitorDevicePath { get; set; } = "";
    public string SensorMonitorFriendlyName { get; set; } = "";
    public bool RestoreOrientationEnabled { get; set; }
    public double SensorReferenceAngle { get; set; }
    public string SensorDeviceName { get; set; } = "";
    public Hotkey[] Hotkeys { get; set; } = Defaults();
    public Hotkey OverlayHotkey { get; set; } = new() { Control = true, Alt = true, Key = Keys.G };
    public double OverlayReferenceAngle { get; set; }
    public bool RotationLayoutsEnabled { get; set; }
    public List<RotationLayout> RotationLayouts { get; set; } = [];
    static string DirectoryPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DisplayRotate");
    static string FilePath => Path.Combine(DirectoryPath, "settings.json");
    static Hotkey[] Defaults() =>
    [
        new() { Alt = true, Key = Keys.Up }, new() { Alt = true, Key = Keys.Left },
        new() { Alt = true, Key = Keys.Down }, new() { Alt = true, Key = Keys.Right }
    ];
    public static AppConfig Load()
    {
        try
        {
            var loaded = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(FilePath));
            if (loaded?.Hotkeys?.Length == 4 && ValidateHotkeys(loaded.Hotkeys))
            {
                loaded.OverlayHotkey ??= new() { Control = true, Alt = true, Key = Keys.G };
                return loaded;
            }
        }
        catch { }
        return new AppConfig();
    }
    internal static bool ValidateHotkeys(Hotkey[]? hotkeys) =>
        hotkeys is { Length: 4 } &&
        hotkeys.All(h => h is not null && h.Key != Keys.None) &&
        hotkeys.Select(h => h.Signature).Distinct().Count() == 4;
    public void Save()
    {
        Directory.CreateDirectory(DirectoryPath);
        string temporary = Path.Combine(DirectoryPath, $"settings-{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, FilePath, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}

internal static class DisplayRotation
{
    public readonly record struct Result(bool Success, string Message, int ErrorCode = 0);

    public static Result RotateAtCursor(int orientation)
    {
        if (orientation is < 0 or > 3) return new(false, "無効な回転方向です。");
        Native.GetCursorPos(out var point);
        var monitor = Native.MonitorFromPoint(point, Native.MONITOR_DEFAULTTOPRIMARY);
        var info = new Native.MONITORINFOEX { cbSize = Marshal.SizeOf<Native.MONITORINFOEX>() };
        if (monitor == IntPtr.Zero || !Native.GetMonitorInfo(monitor, ref info)) return new(false, "対象ディスプレイを取得できませんでした。");
        return Rotate(info, orientation, point);
    }

    public static Result RotateDevice(string deviceName, int orientation, bool preserveCursor = true)
    {
        if (orientation is < 0 or > 3) return new(false, "無効な回転方向です。");
        if (!CursorPositionRestorer.TryGetMonitorInfo(deviceName, out var info)) return new(false, "自動回転の対象ディスプレイが見つかりませんでした。");
        Native.GetCursorPos(out var point);
        var cursorMonitor = Native.MonitorFromPoint(point, Native.MONITOR_DEFAULTTOPRIMARY);
        var cursorInfo = new Native.MONITORINFOEX { cbSize = Marshal.SizeOf<Native.MONITORINFOEX>() };
        Native.POINT? cursorToRestore = preserveCursor && cursorMonitor != IntPtr.Zero && Native.GetMonitorInfo(cursorMonitor, ref cursorInfo) &&
            string.Equals(cursorInfo.szDevice, deviceName, StringComparison.OrdinalIgnoreCase) ? point : null;
        return Rotate(info, orientation, cursorToRestore);
    }

    public static bool TryGetDeviceAtCursor(out string deviceName)
    {
        Native.GetCursorPos(out var point);
        var monitor = Native.MonitorFromPoint(point, Native.MONITOR_DEFAULTTOPRIMARY);
        var info = new Native.MONITORINFOEX { cbSize = Marshal.SizeOf<Native.MONITORINFOEX>() };
        if (monitor != IntPtr.Zero && Native.GetMonitorInfo(monitor, ref info)) { deviceName = info.szDevice; return true; }
        deviceName = "";
        return false;
    }

    static Result Rotate(Native.MONITORINFOEX info, int orientation, Native.POINT? cursorToRestore)
    {
        // Reconnect/resume may request an already-applied orientation. Do not
        // reconfigure the display or move the cursor in that case.
        if (DisplayConfigRotation.TryGetRotation(info.szDevice, out uint current, out _) &&
            DisplayConfigRotation.IsExpectedRotation(current, orientation)) return new(true, "指定の向きになっています。");
        // Windows 10/11 WDDM path (preferred, including current NVIDIA drivers).
        var modern = DisplayConfigRotation.Set(info.szDevice, orientation, apply: true);
        if (modern.Success)
        {
            if (cursorToRestore.HasValue) CursorPositionRestorer.Restore(info.szDevice, cursorToRestore.Value, info.rcMonitor);
            return modern;
        }

        // Legacy fallback for drivers which do not expose DisplayConfig paths.
        var mode = new Native.DEVMODE { dmSize = (short)Marshal.SizeOf<Native.DEVMODE>() };
        if (!Native.EnumDisplaySettings(info.szDevice, Native.ENUM_CURRENT_SETTINGS, ref mode)) return modern;
        PrepareMode(ref mode, orientation);
        int test = Native.ChangeDisplaySettingsEx(info.szDevice, ref mode, IntPtr.Zero, Native.CDS_TEST, IntPtr.Zero);
        if (test != Native.DISP_CHANGE_SUCCESSFUL) return modern.ErrorCode != 0 ? modern : new(false, ErrorMessage(test, "ドライバーがこの回転を許可していません。"));
        int applied = Native.ChangeDisplaySettingsEx(info.szDevice, ref mode, IntPtr.Zero, Native.CDS_UPDATEREGISTRY, IntPtr.Zero);
        if (applied == Native.DISP_CHANGE_SUCCESSFUL)
        {
            if (cursorToRestore.HasValue) CursorPositionRestorer.Restore(info.szDevice, cursorToRestore.Value, info.rcMonitor);
            return new(true, "回転しました。");
        }
        return new(false, ErrorMessage(applied, "画面を回転できませんでした。"));
    }

    internal static void PrepareMode(ref Native.DEVMODE mode, int orientation)
    {
        if ((mode.dmDisplayOrientation % 2) != (orientation % 2))
            (mode.dmPelsWidth, mode.dmPelsHeight) = (mode.dmPelsHeight, mode.dmPelsWidth);
        mode.dmDisplayOrientation = orientation;
        mode.dmFields = Native.DM_DISPLAYORIENTATION | Native.DM_PELSWIDTH | Native.DM_PELSHEIGHT;
    }

    static string ErrorMessage(int code, string fallback) => code switch
    {
        Native.DISP_CHANGE_BADMODE => "ディスプレイが指定された回転モードに対応していません。",
        Native.DISP_CHANGE_BADFLAGS => "回転設定のフラグがドライバーに拒否されました。",
        Native.DISP_CHANGE_BADPARAM => "ドライバーに渡した回転設定が無効です。",
        Native.DISP_CHANGE_FAILED => "ディスプレイドライバーが回転処理に失敗しました。",
        Native.DISP_CHANGE_RESTART => "回転を反映するにはWindowsの再起動が必要です。",
        _ => $"{fallback} (エラー {code})"
    };
}

internal static class CursorPositionRestorer
{
    const int LayoutRetryCount = 10;
    const int LayoutRetryDelayMilliseconds = 40;

    internal static Native.POINT Map(Native.POINT point, Native.RECT oldBounds, Native.RECT newBounds)
    {
        int oldWidth = Math.Max(1, oldBounds.Right - oldBounds.Left);
        int oldHeight = Math.Max(1, oldBounds.Bottom - oldBounds.Top);
        int newWidth = Math.Max(1, newBounds.Right - newBounds.Left);
        int newHeight = Math.Max(1, newBounds.Bottom - newBounds.Top);

        double relativeX = Math.Clamp((point.X - oldBounds.Left) / (double)Math.Max(1, oldWidth - 1), 0d, 1d);
        double relativeY = Math.Clamp((point.Y - oldBounds.Top) / (double)Math.Max(1, oldHeight - 1), 0d, 1d);
        int x = newBounds.Left + Math.Min(newWidth - 1, (int)Math.Round(relativeX * (newWidth - 1)));
        int y = newBounds.Top + Math.Min(newHeight - 1, (int)Math.Round(relativeY * (newHeight - 1)));
        return new Native.POINT { X = x, Y = y };
    }

    public static void Restore(string deviceName, Native.POINT oldPoint, Native.RECT oldBounds)
    {
        for (int attempt = 0; attempt < LayoutRetryCount; attempt++)
        {
            if (TryGetMonitorInfo(deviceName, out var info))
            {
                var restored = Map(oldPoint, oldBounds, info.rcMonitor);
                Native.SetCursorPos(restored.X, restored.Y);
                return;
            }
            Thread.Sleep(LayoutRetryDelayMilliseconds);
        }
    }

    internal static bool TryGetMonitorInfo(string deviceName, out Native.MONITORINFOEX monitorInfo)
    {
        Native.MONITORINFOEX found = default;
        bool matched = false;
        Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (monitor, _, _, _) =>
        {
            var info = new Native.MONITORINFOEX { cbSize = Marshal.SizeOf<Native.MONITORINFOEX>() };
            if (Native.GetMonitorInfo(monitor, ref info) &&
                string.Equals(info.szDevice, deviceName, StringComparison.OrdinalIgnoreCase))
            {
                found = info;
                matched = true;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        monitorInfo = found;
        return matched;
    }
}

internal static class DisplayConfigRotation
{
    internal static uint BuildSetFlags(bool apply) => Native.SDC_USE_SUPPLIED_DISPLAY_CONFIG |
        Native.SDC_ALLOW_CHANGES |
        (apply
            ? Native.SDC_APPLY | Native.SDC_SAVE_TO_DATABASE | Native.SDC_FORCE_MODE_ENUMERATION
            : Native.SDC_VALIDATE);

    internal static bool IsExpectedRotation(uint nativeRotation, int orientation) =>
        orientation is >= 0 and <= 3 && nativeRotation == (uint)(orientation + 1);

    public static DisplayRotation.Result Set(string deviceName, int orientation, bool apply)
    {
        int error = Native.GetDisplayConfigBufferSizes(Native.QDC_ONLY_ACTIVE_PATHS, out uint pathCount, out uint modeCount);
        if (error != 0) return Failure(error, "ディスプレイ構成を取得できませんでした。");

        var paths = new Native.DISPLAYCONFIG_PATH_INFO[pathCount];
        var modes = new Native.DISPLAYCONFIG_MODE_INFO[modeCount];
        error = Native.QueryDisplayConfig(Native.QDC_ONLY_ACTIVE_PATHS, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero);
        if (error != 0) return Failure(error, "ディスプレイ構成を読み取れませんでした。");
        Array.Resize(ref paths, (int)pathCount);
        Array.Resize(ref modes, (int)modeCount);

        int selected = -1;
        for (int i = 0; i < paths.Length; i++)
        {
            var name = new Native.DISPLAYCONFIG_SOURCE_DEVICE_NAME();
            name.header.type = Native.DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME;
            name.header.size = (uint)Marshal.SizeOf<Native.DISPLAYCONFIG_SOURCE_DEVICE_NAME>();
            name.header.adapterId = paths[i].sourceInfo.adapterId;
            name.header.id = paths[i].sourceInfo.id;
            if (Native.DisplayConfigGetDeviceInfo(ref name) == 0 && string.Equals(name.viewGdiDeviceName, deviceName, StringComparison.OrdinalIgnoreCase))
            { selected = i; break; }
        }
        if (selected < 0) return Failure(Native.ERROR_NOT_FOUND, "対象ディスプレイの構成パスが見つかりませんでした。");

        paths[selected].targetInfo.rotation = (uint)(orientation + 1);
        error = Native.SetDisplayConfig((uint)paths.Length, paths, (uint)modes.Length, modes, BuildSetFlags(apply: false));
        if (error != 0 || !apply)
            return error == 0
                ? new(true, "回転可能です。")
                : Failure(error, "ドライバーがこの回転を許可していません。");

        // Some NVIDIA drivers acknowledge an apply request before the requested
        // orientation is actually active. Force mode enumeration, verify the
        // resulting path and retry at most once when the driver did not commit it.
        for (int attempt = 0; attempt < 2; attempt++)
        {
            error = Native.SetDisplayConfig((uint)paths.Length, paths, (uint)modes.Length, modes, BuildSetFlags(apply: true));
            if (error != 0) return Failure(error, "画面を回転できませんでした。");

            if (TryGetRotation(deviceName, out uint actualRotation, out int queryError) &&
                IsExpectedRotation(actualRotation, orientation))
                return new(true, attempt == 0 ? "回転しました。" : "回転しました（再試行で適用）。");

            if (queryError != 0 && attempt == 1)
                return Failure(queryError, "回転後の状態を確認できませんでした。");
            if (attempt == 0) Thread.Sleep(120);
        }

        return Failure(Native.ERROR_GEN_FAILURE, "ドライバーが回転要求を受理しましたが、表示方向が変わりませんでした。");
    }

    internal static bool TryGetRotation(string deviceName, out uint rotation, out int error)
    {
        rotation = 0;
        error = Native.GetDisplayConfigBufferSizes(Native.QDC_ONLY_ACTIVE_PATHS, out uint pathCount, out uint modeCount);
        if (error != 0) return false;
        var paths = new Native.DISPLAYCONFIG_PATH_INFO[pathCount];
        var modes = new Native.DISPLAYCONFIG_MODE_INFO[modeCount];
        error = Native.QueryDisplayConfig(Native.QDC_ONLY_ACTIVE_PATHS, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero);
        if (error != 0) return false;
        for (int i = 0; i < pathCount; i++)
        {
            var name = new Native.DISPLAYCONFIG_SOURCE_DEVICE_NAME
            {
                header = new Native.DISPLAYCONFIG_DEVICE_INFO_HEADER
                {
                    type = Native.DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME,
                    size = (uint)Marshal.SizeOf<Native.DISPLAYCONFIG_SOURCE_DEVICE_NAME>(),
                    adapterId = paths[i].sourceInfo.adapterId,
                    id = paths[i].sourceInfo.id
                }
            };
            if (Native.DisplayConfigGetDeviceInfo(ref name) == 0 &&
                string.Equals(name.viewGdiDeviceName, deviceName, StringComparison.OrdinalIgnoreCase))
            {
                rotation = paths[i].targetInfo.rotation;
                return true;
            }
        }
        error = Native.ERROR_NOT_FOUND;
        return false;
    }

    static DisplayRotation.Result Failure(int code, string message) => new(false, $"{message} (Windowsエラー {code})", code);
}

internal readonly record struct MonitorIdentity(string GdiDeviceName, string DevicePath, string FriendlyName);

internal static class DisplayIdentityResolver
{
    internal static bool PathsMatch(string? left, string? right) =>
        !string.IsNullOrWhiteSpace(left) && !string.IsNullOrWhiteSpace(right) &&
        string.Equals(left.Trim(), right.Trim(), StringComparison.OrdinalIgnoreCase);

    public static bool TryGetIdentity(string gdiDeviceName, out MonitorIdentity identity)
    {
        foreach (var item in GetActiveIdentities())
        {
            if (string.Equals(item.GdiDeviceName, gdiDeviceName, StringComparison.OrdinalIgnoreCase))
            {
                identity = item;
                return true;
            }
        }
        identity = default;
        return false;
    }

    public static string ResolveGdiName(string? devicePath, string? fallbackGdiName)
        => ResolveFrom(GetActiveIdentities(), devicePath, fallbackGdiName);

    internal static string ResolveFrom(IEnumerable<MonitorIdentity> identities, string? devicePath, string? fallbackGdiName)
    {
        if (!string.IsNullOrWhiteSpace(devicePath))
        {
            var stable = identities.FirstOrDefault(x => PathsMatch(x.DevicePath, devicePath));
            // Never reuse a volatile DISPLAY number when a saved identity is absent.
            return stable.GdiDeviceName ?? "";
        }
        if (!string.IsNullOrWhiteSpace(fallbackGdiName) && identities.Any(x =>
            string.Equals(x.GdiDeviceName, fallbackGdiName, StringComparison.OrdinalIgnoreCase))) return fallbackGdiName;
        return "";
    }

    public static List<MonitorIdentity> GetActiveIdentities()
    {
        var result = new List<MonitorIdentity>();
        int error = Native.GetDisplayConfigBufferSizes(Native.QDC_ONLY_ACTIVE_PATHS, out uint pathCount, out uint modeCount);
        if (error != 0) return result;
        var paths = new Native.DISPLAYCONFIG_PATH_INFO[pathCount];
        var modes = new Native.DISPLAYCONFIG_MODE_INFO[modeCount];
        error = Native.QueryDisplayConfig(Native.QDC_ONLY_ACTIVE_PATHS, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero);
        if (error != 0) return result;

        for (int i = 0; i < pathCount; i++)
        {
            var source = new Native.DISPLAYCONFIG_SOURCE_DEVICE_NAME
            {
                header = new Native.DISPLAYCONFIG_DEVICE_INFO_HEADER
                {
                    type = Native.DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME,
                    size = (uint)Marshal.SizeOf<Native.DISPLAYCONFIG_SOURCE_DEVICE_NAME>(),
                    adapterId = paths[i].sourceInfo.adapterId,
                    id = paths[i].sourceInfo.id
                }
            };
            var target = new Native.DISPLAYCONFIG_TARGET_DEVICE_NAME
            {
                header = new Native.DISPLAYCONFIG_DEVICE_INFO_HEADER
                {
                    type = Native.DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME,
                    size = (uint)Marshal.SizeOf<Native.DISPLAYCONFIG_TARGET_DEVICE_NAME>(),
                    adapterId = paths[i].targetInfo.adapterId,
                    id = paths[i].targetInfo.id
                }
            };
            if (Native.DisplayConfigGetDeviceInfo(ref source) == 0 &&
                Native.DisplayConfigGetDeviceInfoTarget(ref target) == 0 &&
                !string.IsNullOrWhiteSpace(source.viewGdiDeviceName))
            {
                result.Add(new(source.viewGdiDeviceName, target.monitorDevicePath ?? "", target.monitorFriendlyDeviceName ?? ""));
            }
        }
        return result;
    }
}

internal static class Native
{
    public const int ERROR_GEN_FAILURE = 31, ERROR_NOT_FOUND = 1168;
    public const uint MOD_ALT = 0x0001, MOD_CONTROL = 0x0002, MOD_SHIFT = 0x0004, MOD_NOREPEAT = 0x4000;
    public const uint MONITOR_DEFAULTTOPRIMARY = 1, ENUM_CURRENT_SETTINGS = 0xFFFFFFFF, CDS_UPDATEREGISTRY = 1, CDS_TEST = 2;
    public const int DISP_CHANGE_SUCCESSFUL = 0, DISP_CHANGE_RESTART = 1, DISP_CHANGE_FAILED = -1, DISP_CHANGE_BADMODE = -2, DISP_CHANGE_BADFLAGS = -4, DISP_CHANGE_BADPARAM = -5;
    public const int DM_DISPLAYORIENTATION = 0x80, DM_PELSWIDTH = 0x80000, DM_PELSHEIGHT = 0x100000;
    public const uint QDC_ONLY_ACTIVE_PATHS = 0x2;
    public const uint SDC_USE_SUPPLIED_DISPLAY_CONFIG = 0x20, SDC_VALIDATE = 0x40, SDC_APPLY = 0x80, SDC_SAVE_TO_DATABASE = 0x200, SDC_ALLOW_CHANGES = 0x400, SDC_FORCE_MODE_ENUMERATION = 0x1000;
    public const uint DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME = 1, DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME = 2;
    [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
    [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT point);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern IntPtr MonitorFromPoint(POINT pt, uint flags);
    [DllImport("user32.dll")] public static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clipRect, MonitorEnumProc callback, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFOEX info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool EnumDisplaySettings(string deviceName, uint modeNum, ref DEVMODE devMode);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int ChangeDisplaySettingsEx(string deviceName, ref DEVMODE devMode, IntPtr hwnd, uint flags, IntPtr param);
    [DllImport("user32.dll")] public static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPathArrayElements, out uint numModeInfoArrayElements);
    [DllImport("user32.dll")] public static extern int QueryDisplayConfig(uint flags, ref uint numPathArrayElements, [Out] DISPLAYCONFIG_PATH_INFO[] pathInfoArray, ref uint numModeInfoArrayElements, [Out] DISPLAYCONFIG_MODE_INFO[] modeInfoArray, IntPtr currentTopologyId);
    [DllImport("user32.dll")] public static extern int SetDisplayConfig(uint numPathArrayElements, [In] DISPLAYCONFIG_PATH_INFO[] pathArray, uint numModeInfoArrayElements, [In] DISPLAYCONFIG_MODE_INFO[] modeInfoArray, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_SOURCE_DEVICE_NAME requestPacket);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "DisplayConfigGetDeviceInfo")]
    public static extern int DisplayConfigGetDeviceInfoTarget(ref DISPLAYCONFIG_TARGET_DEVICE_NAME requestPacket);
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
    public delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, IntPtr monitorRect, IntPtr data);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] public struct MONITORINFOEX
    {
        public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
    }
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] public struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra; public int dmFields;
        public int dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public short dmLogPixels; public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
        public int dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }
    [StructLayout(LayoutKind.Sequential)] public struct LUID { public uint LowPart; public int HighPart; }
    [StructLayout(LayoutKind.Sequential)] public struct DISPLAYCONFIG_RATIONAL { public uint Numerator, Denominator; }
    [StructLayout(LayoutKind.Sequential)] public struct DISPLAYCONFIG_2DREGION { public uint cx, cy; }
    [StructLayout(LayoutKind.Sequential)] public struct POINTL { public int x, y; }
    [StructLayout(LayoutKind.Sequential)] public struct DISPLAYCONFIG_PATH_SOURCE_INFO { public LUID adapterId; public uint id, modeInfoIdx, statusFlags; }
    [StructLayout(LayoutKind.Sequential)] public struct DISPLAYCONFIG_PATH_TARGET_INFO
    {
        public LUID adapterId; public uint id, modeInfoIdx, outputTechnology, rotation, scaling;
        public DISPLAYCONFIG_RATIONAL refreshRate; public uint scanLineOrdering;
        [MarshalAs(UnmanagedType.Bool)] public bool targetAvailable;
        public uint statusFlags;
    }
    [StructLayout(LayoutKind.Sequential)] public struct DISPLAYCONFIG_PATH_INFO
    { public DISPLAYCONFIG_PATH_SOURCE_INFO sourceInfo; public DISPLAYCONFIG_PATH_TARGET_INFO targetInfo; public uint flags; }
    [StructLayout(LayoutKind.Sequential)] public struct DISPLAYCONFIG_VIDEO_SIGNAL_INFO
    {
        public ulong pixelRate; public DISPLAYCONFIG_RATIONAL hSyncFreq, vSyncFreq;
        public DISPLAYCONFIG_2DREGION activeSize, totalSize; public uint videoStandard, scanLineOrdering;
    }
    [StructLayout(LayoutKind.Sequential)] public struct DISPLAYCONFIG_TARGET_MODE { public DISPLAYCONFIG_VIDEO_SIGNAL_INFO targetVideoSignalInfo; }
    [StructLayout(LayoutKind.Sequential)] public struct DISPLAYCONFIG_SOURCE_MODE { public uint width, height, pixelFormat; public POINTL position; }
    [StructLayout(LayoutKind.Explicit, Size = 48)] public struct DISPLAYCONFIG_MODE_UNION
    {
        [FieldOffset(0)] public DISPLAYCONFIG_TARGET_MODE targetMode;
        [FieldOffset(0)] public DISPLAYCONFIG_SOURCE_MODE sourceMode;
    }
    [StructLayout(LayoutKind.Sequential)] public struct DISPLAYCONFIG_MODE_INFO
    { public uint infoType, id; public LUID adapterId; public DISPLAYCONFIG_MODE_UNION modeInfo; }
    [StructLayout(LayoutKind.Sequential)] public struct DISPLAYCONFIG_DEVICE_INFO_HEADER
    { public uint type, size; public LUID adapterId; public uint id; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] public struct DISPLAYCONFIG_SOURCE_DEVICE_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string viewGdiDeviceName;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] public struct DISPLAYCONFIG_TARGET_DEVICE_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint flags, outputTechnology;
        public ushort edidManufactureId, edidProductCodeId;
        public uint connectorInstance;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string monitorFriendlyDeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string monitorDevicePath;
    }
}
