using System.ComponentModel;
using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;
using Forms = System.Windows.Forms;

namespace DisplayRotate.Modern;

internal static class SensorOverlayText
{
    internal static string Value(SensorSnapshot sample, DateTime now, double reference = 0) => sample.IsFresh(now) && double.IsFinite(reference)
        ? (Math.Round(((sample.Angle!.Value - reference) % 360 + 360) % 360, 1, MidpointRounding.AwayFromZero) % 360)
            .ToString("F1", CultureInfo.InvariantCulture) + "°" : "—";
    internal static string Detail(SensorSnapshot sample, DateTime now) => sample.IsFresh(now)
        ? $"{sample.Port}  ·  {sample.PacketsPerSecond:F1} Hz  ·  加速度由来の角度"
        : "有効な値を待っています / 未接続・値が古い";
}

// A passive Win32 layered surface, not an interactive Forms UI. WinUI owns settings.
// WS_EX_TRANSPARENT on a layered window passes clicks to other processes as well.
internal sealed class SensorOverlay : Forms.NativeWindow, IDisposable
{
    internal const int ExtendedStyles = 0x00080000 | 0x00000020 | 0x08000000 | 0x00000080 | 0x00000008;
    string value = "—", detail = "", shortcut = "", monitor = "";
    bool visible, dark = true;
    Rectangle bounds;
    internal bool Visible => visible;
    internal void SetTheme(bool isDark) { dark = isDark; if (Handle != IntPtr.Zero) InvalidateRect(Handle, IntPtr.Zero, false); }
    internal void Update(bool show, SensorSnapshot sample, string key, DateTime now, double reference = 0)
    {
        if (!show) { if (visible) ShowWindow(Handle, 0); visible = false; return; }
        if (Handle == IntPtr.Zero)
        {
            CreateHandle(new Forms.CreateParams { Caption = "DisplayRotate センサー数値", Style = unchecked((int)0x80000000), ExStyle = ExtendedStyles });
            if (!SetLayeredWindowAttributes(Handle, 0, 210, 2)) throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        var screen = visible ? Forms.Screen.AllScreens.FirstOrDefault(s => s.DeviceName == monitor) : null;
        screen ??= Forms.Screen.FromPoint(Forms.Cursor.Position);
        monitor = screen.DeviceName;
        // Physical bounds come from Screen; text is scaled with the destination HWND DPI.
        float scale = Math.Max(1, GetDpiForWindow(Handle) / 96f);
        int width = Math.Min((int)(390 * scale), screen.WorkingArea.Width);
        int height = Math.Min((int)(154 * scale), screen.WorkingArea.Height);
        int margin = (int)(20 * scale);
        var next = new Rectangle(Math.Max(screen.WorkingArea.Left, screen.WorkingArea.Right - width - margin),
            Math.Min(screen.WorkingArea.Top + margin, screen.WorkingArea.Bottom - height), width, height);
        if (!visible || next != bounds)
        {
            if (!SetWindowPos(Handle, new IntPtr(-1), next.X, next.Y, next.Width, next.Height, 0x0010 | 0x0040))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            bounds = next;
        }
        string nextValue = SensorOverlayText.Value(sample, now, reference), nextDetail = SensorOverlayText.Detail(sample, now);
        if (!visible || value != nextValue || detail != nextDetail || shortcut != key)
        {
            value = nextValue; detail = nextDetail; shortcut = key;
            InvalidateRect(Handle, IntPtr.Zero, false);
        }
        visible = true;
    }
    protected override void WndProc(ref Forms.Message m)
    {
        if (m.Msg == 0x0021) { m.Result = new IntPtr(3); return; } // MA_NOACTIVATE
        if (m.Msg == 0x0014) { m.Result = new IntPtr(1); return; } // buffered paint
        if (m.Msg == 0x000F)
        {
            IntPtr dc = BeginPaint(Handle, out var paint);
            try
            {
                GetClientRect(Handle, out var client);
                if (client.Right > 0 && client.Bottom > 0)
                {
                    using var bitmap = new Bitmap(client.Right, client.Bottom);
                    using (var graphics = Graphics.FromImage(bitmap)) Draw(graphics, bitmap.Width / 390f);
                    using var target = Graphics.FromHdc(dc);
                    target.DrawImageUnscaled(bitmap, 0, 0);
                }
            }
            finally { EndPaint(Handle, ref paint); }
            m.Result = IntPtr.Zero; return;
        }
        base.WndProc(ref m);
    }
    void Draw(Graphics graphics, float scale)
    {
        bool contrast = Forms.SystemInformation.HighContrast;
        graphics.Clear(contrast ? SystemColors.Window : dark ? Color.FromArgb(24, 24, 28) : Color.FromArgb(248, 248, 250));
        using var foreground = new SolidBrush(contrast ? SystemColors.WindowText : dark ? Color.White : Color.FromArgb(25, 25, 28));
        graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        using var large = new Font("Segoe UI", 54 * scale, FontStyle.Regular, GraphicsUnit.Pixel);
        using var small = new Font("Yu Gothic UI", 13 * scale, FontStyle.Regular, GraphicsUnit.Pixel);
        graphics.DrawString(value, large, foreground, 18 * scale, 9 * scale);
        graphics.DrawString(detail, small, foreground, 20 * scale, 87 * scale);
        graphics.DrawString(shortcut + " で非表示", small, foreground, 20 * scale, 117 * scale);
    }
    internal void SavePreview(string path)
    {
        using var bitmap = new Bitmap(390, 154);
        using (var graphics = Graphics.FromImage(bitmap)) Draw(graphics, 1);
        bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
    }
    public void Dispose() { visible = false; if (Handle != IntPtr.Zero) DestroyHandle(); }
    [StructLayout(LayoutKind.Sequential)] struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct PaintStruct
    {
        public IntPtr Hdc; public int Erase; public Rect Paint; public int Restore, IncUpdate;
        public int Reserved1, Reserved2, Reserved3, Reserved4, Reserved5, Reserved6, Reserved7, Reserved8;
    }
    [DllImport("user32.dll", SetLastError = true)] static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint key, byte alpha, uint flags);
    [DllImport("user32.dll", SetLastError = true)] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hwnd, int command);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool InvalidateRect(IntPtr hwnd, IntPtr rect, bool erase);
    [DllImport("user32.dll")] static extern IntPtr BeginPaint(IntPtr hwnd, out PaintStruct paint);
    [DllImport("user32.dll")] static extern bool EndPaint(IntPtr hwnd, ref PaintStruct paint);
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr hwnd, out Rect rect);
}
