using System.Runtime.InteropServices;

namespace DisplayRotate;

internal sealed class LayoutPosition
{
    public string DevicePath { get; set; } = "";
    public int X { get; set; }
    public int Y { get; set; }
}
internal sealed class RotationLayout
{
    public string TargetPath { get; set; } = "";
    public int Orientation { get; set; }
    public List<LayoutPosition> Positions { get; set; } = [];
}
internal sealed record LayoutScreen(string DevicePath, string Name, int X, int Y, int Width, int Height, int Orientation)
{
    public bool Primary => X == 0 && Y == 0;
}
internal static class LayoutRules
{
    internal static bool Matches(RotationLayout profile, string target, int orientation, IEnumerable<string> paths) =>
        DisplayIdentityResolver.PathsMatch(profile.TargetPath, target) && profile.Orientation == orientation &&
        profile.Positions is not null && profile.Positions.All(p => p is not null) &&
        profile.Positions.Select(p => p.DevicePath).Order(StringComparer.OrdinalIgnoreCase)
            .SequenceEqual(paths.Order(StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);

    internal static string Validate(RotationLayout profile, IReadOnlyList<LayoutScreen> screens)
    {
        if (profile.Orientation is < 0 or > 3 || screens.Count == 0 ||
            !screens.Any(s => DisplayIdentityResolver.PathsMatch(s.DevicePath, profile.TargetPath)) ||
            screens.Select(s => s.DevicePath).Distinct(StringComparer.OrdinalIgnoreCase).Count() != screens.Count ||
            !Matches(profile, profile.TargetPath, profile.Orientation, screens.Select(s => s.DevicePath)))
            return "接続画面の構成が保存対象と一致しません。現在の構成を読み込み直してください。";
        if (screens.Count(s => s.Primary) != 1) return "複製表示やメイン画面を特定できない構成には対応していません。";
        var rectangles = new List<(long X, long Y, long Right, long Bottom)>();
        foreach (var screen in screens)
        {
            var p = profile.Positions.Single(s => DisplayIdentityResolver.PathsMatch(s.DevicePath, screen.DevicePath));
            if (Math.Abs((long)p.X) > 32767 || Math.Abs((long)p.Y) > 32767) return "座標は-32767～32767の整数で指定してください。";
            if (screen.Primary && (p.X != 0 || p.Y != 0)) return "現在のメイン画面はX=0、Y=0にしてください。";
            int width = screen.Width, height = screen.Height;
            if (DisplayIdentityResolver.PathsMatch(screen.DevicePath, profile.TargetPath) && screen.Orientation % 2 != profile.Orientation % 2)
                (width, height) = (height, width);
            if (width <= 0 || height <= 0) return "画面サイズを取得できません。";
            rectangles.Add((p.X, p.Y, (long)p.X + width, (long)p.Y + height));
        }
        var reached = new HashSet<int> { 0 };
        bool Touch(int i, int j)
        {
            var a = rectangles[i]; var b = rectangles[j];
            return ((a.Right == b.X || b.Right == a.X) && Math.Max(a.Y, b.Y) < Math.Min(a.Bottom, b.Bottom)) ||
                ((a.Bottom == b.Y || b.Bottom == a.Y) && Math.Max(a.X, b.X) < Math.Min(a.Right, b.Right));
        }
        for (int i = 0; i < rectangles.Count; i++)
            for (int j = i + 1; j < rectangles.Count; j++)
            {
                var a = rectangles[i]; var b = rectangles[j];
                if (Math.Max(a.X, b.X) < Math.Min(a.Right, b.Right) && Math.Max(a.Y, b.Y) < Math.Min(a.Bottom, b.Bottom))
                    return "画面が重なっています。回転後の幅・高さを確認してください。";
            }
        for (int pass = 0; pass < rectangles.Count; pass++)
            for (int i = 0; i < rectangles.Count; i++)
                if (!reached.Contains(i) && reached.Any(j => Touch(i, j))) reached.Add(i);
        return reached.Count == rectangles.Count ? "" : "すべての画面を辺でつなげてください（隙間・角だけの接触は不可）。";
    }
}

internal static class LayoutTopology
{
    internal sealed record State(Native.DISPLAYCONFIG_PATH_INFO[] Paths, Native.DISPLAYCONFIG_MODE_INFO[] Modes,
        List<LayoutScreen> Screens, List<int> SourceIndices);
    internal static IReadOnlyList<LayoutScreen> Capture() => Read().Screens;
    internal static State Read()
    {
        for (int retry = 0; retry < 3; retry++)
        {
            int error = Native.GetDisplayConfigBufferSizes(Native.QDC_ONLY_ACTIVE_PATHS, out uint pc, out uint mc);
            if (error != 0) throw new InvalidOperationException($"画面構成を取得できません ({error})。");
            var paths = new Native.DISPLAYCONFIG_PATH_INFO[pc]; var modes = new Native.DISPLAYCONFIG_MODE_INFO[mc];
            error = Native.QueryDisplayConfig(Native.QDC_ONLY_ACTIVE_PATHS, ref pc, paths, ref mc, modes, IntPtr.Zero);
            if (error == 122) continue;
            if (error != 0) throw new InvalidOperationException($"画面構成を読み取れません ({error})。");
            Array.Resize(ref paths, (int)pc); Array.Resize(ref modes, (int)mc);
            var screens = new List<LayoutScreen>(); var indices = new List<int>();
            foreach (var path in paths)
            {
                uint idx = path.sourceInfo.modeInfoIdx;
                if (idx >= modes.Length || modes[idx].infoType != 1 || indices.Contains((int)idx))
                    throw new InvalidOperationException("複製表示または未対応の表示モードです。拡張表示を使用してください。");
                var target = new Native.DISPLAYCONFIG_TARGET_DEVICE_NAME { header = new() { type = Native.DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME,
                    size = (uint)Marshal.SizeOf<Native.DISPLAYCONFIG_TARGET_DEVICE_NAME>(), adapterId = path.targetInfo.adapterId, id = path.targetInfo.id } };
                if (Native.DisplayConfigGetDeviceInfoTarget(ref target) != 0 || string.IsNullOrWhiteSpace(target.monitorDevicePath))
                    throw new InvalidOperationException("画面の識別情報を取得できません。");
                var source = modes[idx].modeInfo.sourceMode;
                var sourceName = new Native.DISPLAYCONFIG_SOURCE_DEVICE_NAME { header = new() { type = Native.DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME,
                    size = (uint)Marshal.SizeOf<Native.DISPLAYCONFIG_SOURCE_DEVICE_NAME>(), adapterId = path.sourceInfo.adapterId, id = path.sourceInfo.id } };
                string label = Native.DisplayConfigGetDeviceInfo(ref sourceName) == 0
                    ? sourceName.viewGdiDeviceName.Replace(@"\\.\DISPLAY", "画面 ") : $"画面 ({screens.Count + 1})";
                screens.Add(new(target.monitorDevicePath, label + " — " + target.monitorFriendlyDeviceName, source.position.x, source.position.y,
                    checked((int)source.width), checked((int)source.height), (int)path.targetInfo.rotation - 1));
                indices.Add((int)idx);
            }
            return new(paths, modes, screens, indices);
        }
        throw new InvalidOperationException("画面構成が変化しています。少し待って再試行してください。");
    }
    internal static uint BuildSetFlags(bool apply) => Native.SDC_USE_SUPPLIED_DISPLAY_CONFIG |
        (apply ? Native.SDC_APPLY | Native.SDC_SAVE_TO_DATABASE : Native.SDC_VALIDATE);
    internal static bool Same(State a, State b, bool ignorePositions = false)
    {
        var am = (Native.DISPLAYCONFIG_MODE_INFO[])a.Modes.Clone();
        var bm = (Native.DISPLAYCONFIG_MODE_INFO[])b.Modes.Clone();
        if (ignorePositions)
        {
            for (int i = 0; i < am.Length; i++) if (am[i].infoType == 1) am[i].modeInfo.sourceMode.position = default;
            for (int i = 0; i < bm.Length; i++) if (bm[i].infoType == 1) bm[i].modeInfo.sourceMode.position = default;
        }
        return a.Paths.SequenceEqual(b.Paths) && am.SequenceEqual(bm) && a.SourceIndices.SequenceEqual(b.SourceIndices) &&
            (ignorePositions ? a.Screens.Select(s => s with { X = 0, Y = 0 }).SequenceEqual(b.Screens.Select(s => s with { X = 0, Y = 0 })) : a.Screens.SequenceEqual(b.Screens));
    }
    internal static string Apply(RotationLayout profile, Func<State>? readState = null, Func<State, bool, int>? setState = null, State? expected = null)
    {
        try
        {
            readState ??= Read;
            setState ??= (s, apply) => Native.SetDisplayConfig((uint)s.Paths.Length, s.Paths, (uint)s.Modes.Length, s.Modes, BuildSetFlags(apply));
            var state = readState();
            if (expected is not null && !Same(expected, state)) return "安定確認後に構成が変わったため配置を中止しました。";
            string error = LayoutRules.Validate(profile, state.Screens);
            if (error.Length != 0) return error;
            if (state.Screens.Single(s => DisplayIdentityResolver.PathsMatch(s.DevicePath, profile.TargetPath)).Orientation != profile.Orientation)
                return "回転方向が変更されたため配置の適用を中止しました。";
            bool changed = false;
            var original = state;
            state = state with { Paths = (Native.DISPLAYCONFIG_PATH_INFO[])state.Paths.Clone(), Modes = (Native.DISPLAYCONFIG_MODE_INFO[])state.Modes.Clone() };
            for (int i = 0; i < state.Screens.Count; i++)
            {
                var p = profile.Positions.Single(p => DisplayIdentityResolver.PathsMatch(p.DevicePath, state.Screens[i].DevicePath));
                int index = state.SourceIndices[i];
                var old = state.Modes[index].modeInfo.sourceMode.position;
                changed |= old.x != p.X || old.y != p.Y;
                state.Modes[index].modeInfo.sourceMode.position = new() { x = p.X, y = p.Y };
            }
            if (!changed) return "";
            // Keep the freshly queried modes intact. Do not allow Windows to choose different modes.
            int code = setState(state, false);
            if (code != 0) return $"配置がWindowsに拒否されました ({code})。";
            if (!Same(original, readState())) return "検証中に表示構成が変わったため適用を中止しました。";
            code = setState(state, true);
            if (code != 0) return $"配置を適用できません ({code})。";
            var after = readState();
            if (!Same(original, after, ignorePositions: true)) return "配置後に解像度・方向・表示モード等の変化を検出しました。自動の再適用は行いません。";
            var actual = after.Screens;
            if (!LayoutRules.Matches(profile, profile.TargetPath, profile.Orientation, actual.Select(s => s.DevicePath)) ||
                actual.Any(s => !profile.Positions.Any(p => DisplayIdentityResolver.PathsMatch(p.DevicePath, s.DevicePath) && p.X == s.X && p.Y == s.Y)))
                return "配置を適用しましたが指定座標との一致を確認できませんでした。Windowsの表示設定を確認してください。";
            return "";
        }
        catch (Exception ex) when (ex is InvalidOperationException or OverflowException) { return ex.Message; }
    }
}

internal sealed class LayoutStabilityWindow(DateTime started)
{
    LayoutTopology.State? previous;
    DateTime since, last;
    internal bool Expired(DateTime now) => now - started >= TimeSpan.FromSeconds(8) || now < started;
    internal void Reset() => previous = null;
    internal bool Observe(LayoutTopology.State state, DateTime now)
    {
        if (Expired(now)) return false;
        if (previous is null || now < last || now - last > TimeSpan.FromMilliseconds(500) || !LayoutTopology.Same(previous, state)) since = now;
        previous = state with { Paths = (Native.DISPLAYCONFIG_PATH_INFO[])state.Paths.Clone(), Modes = (Native.DISPLAYCONFIG_MODE_INFO[])state.Modes.Clone(), Screens = state.Screens.ToList(), SourceIndices = state.SourceIndices.ToList() };
        last = now;
        return now - since >= TimeSpan.FromSeconds(1);
    }
}
