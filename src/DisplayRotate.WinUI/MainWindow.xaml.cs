using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Windowing;
using Windows.UI.ViewManagement;
using Windows.System;
using Windows.UI.Core;
using System.Runtime.InteropServices;

namespace DisplayRotate.Modern;

public sealed partial class MainWindow : Window
{
    readonly DesktopService service;
    readonly MainViewModel viewModel;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    readonly UISettings colors = new();
    readonly SensorOverlay overlay = new();
    readonly List<Window> identificationWindows = [];
    ContentDialog? dialog;
    bool exiting;
    readonly bool preview;
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    public MainWindow(bool preview)
    {
        this.preview = preview;
        InitializeComponent();
        AppWindow.Resize(new Windows.Graphics.SizeInt32(800, 850));
        if (AppWindow.Presenter is OverlappedPresenter presenter) { presenter.PreferredMinimumWidth = 560; presenter.PreferredMinimumHeight = 500; }
        string iconPath = System.IO.Path.Combine(AppContext.BaseDirectory, "DisplayRotate.ico");
        if (System.IO.File.Exists(iconPath)) AppWindow.SetIcon(iconPath);
        service = new DesktopService(preview);
        viewModel = new(service, CalibrateAsync, EditKeyAsync, Identify);
        Root.DataContext = viewModel;
        service.Changed += UpdateOverlay;
        service.ExitRequested += ExitApplication;
        service.OpenRequested += () => { Navigation.SelectedItem = Navigation.MenuItems[0]; AppWindow.Show(); Activate(); };
        viewModel.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainViewModel.IsError)) NoticeBar.Severity = viewModel.IsError ? InfoBarSeverity.Error : InfoBarSeverity.Success; };
        NoticeBar.Severity = viewModel.IsError ? InfoBarSeverity.Error : InfoBarSeverity.Success;
        timer.Tick += (_, _) => service.Tick(); timer.Start();
        colors.ColorValuesChanged += ColorsChanged;
        service.AppearanceChanged += () => DispatcherQueue.TryEnqueue(ApplyTheme);
        ApplyTheme();
        AppWindow.Closing += (_, e) => { if (!exiting && !preview) { e.Cancel = true; AppWindow.Hide(); } };
        Closed += (_, _) =>
        {
            timer.Stop(); colors.ColorValuesChanged -= ColorsChanged;
            foreach (var window in identificationWindows.ToArray()) window.Close();
            service.Changed -= UpdateOverlay; overlay.Dispose(); service.Dispose();
        };
        Root.Loaded += async (_, _) =>
        {
            if (preview && Environment.GetCommandLineArgs().Contains("--smoke")) await SmokeAsync();
            else if (!preview && !service.Config.FirstRun) AppWindow.Hide();
            else if (!preview) service.Commit(c => c.FirstRun = false);
        };
    }
    void ColorsChanged(UISettings sender, object args) => DispatcherQueue.TryEnqueue(ApplyTheme);
    void UpdateOverlay()
    {
        try { overlay.Update(service.OverlayVisible, service.Sample, service.Config.OverlayHotkey.ToString(), DateTime.UtcNow, service.Config.OverlayReferenceAngle); }
        catch (System.ComponentModel.Win32Exception ex)
        {
            overlay.Dispose();
            service.HideOverlay();
            service.Notify($"数値表示を開けません: {ex.Message}");
        }
    }
    void ApplyTheme()
    {
        var background = colors.GetColorValue(UIColorType.Background);
        bool dark = (background.R * 299 + background.G * 587 + background.B * 114) < 128000;
        Root.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
        overlay.SetTheme(dark);
        // WinUI ThemeResources use the system accent and HighContrast resource dictionary.
        if (dialog is not null) dialog.RequestedTheme = Root.RequestedTheme;
        foreach (var window in identificationWindows)
            if (window.Content is FrameworkElement content) content.RequestedTheme = Root.RequestedTheme;
        int value = dark ? 1 : 0;
        DwmSetWindowAttribute(WinRT.Interop.WindowNative.GetWindowHandle(this), 20, ref value, sizeof(int));
    }
    void Navigate(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (QuickPage is null) return;
        string tag = (args.SelectedItem as NavigationViewItem)?.Tag?.ToString() ?? "quick";
        QuickPage.Visibility = tag == "quick" ? Visibility.Visible : Visibility.Collapsed;
        SensorPage.Visibility = tag == "sensor" ? Visibility.Visible : Visibility.Collapsed;
        KeysPage.Visibility = tag == "keys" ? Visibility.Visible : Visibility.Collapsed;
        GeneralPage.Visibility = tag == "general" ? Visibility.Visible : Visibility.Collapsed;
        LayoutPage.Visibility = tag == "layout" ? Visibility.Visible : Visibility.Collapsed;
        PageScroll?.ChangeView(null, 0, null);
    }
    void HideToTray(object sender, RoutedEventArgs e) { if (!preview) AppWindow.Hide(); }
    void ExitApp(object sender, RoutedEventArgs e) => ExitApplication();
    void ExitApplication() { if (exiting) return; exiting = true; dialog?.Hide(); Close(); }
    ContentDialog CreateDialog(string title, object content, string primary) => new()
    {
        Title = title, Content = content, PrimaryButtonText = primary, CloseButtonText = "キャンセル",
        DefaultButton = ContentDialogButton.Primary, XamlRoot = Root.XamlRoot, RequestedTheme = Root.RequestedTheme
    };
    async Task CalibrateAsync()
    {
        if (service.Busy) return;
        if (service.Monitors.Count == 0) { service.Notify("接続中の画面が見つかりません。"); return; }
        using var scope = service.BeginInteraction(true);
        var model = new CalibrationViewModel(service.Monitors, service.Config.SensorStableMilliseconds, () => service.Sample, service.SaveCalibration);
        var targets = new ComboBox { Header = "対象画面", ItemsSource = model.Monitors, HorizontalAlignment = HorizontalAlignment.Stretch };
        targets.SelectionChanged += (_, _) => model.Selected = targets.SelectedItem as MonitorOption;
        var instruction = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var live = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var progress = new ProgressBar { Minimum = 0, Maximum = 100 };
        var identify = new Button { Content = "画面番号を表示" }; identify.Click += (_, _) => Identify();
        var stack = new StackPanel { Spacing = 16, MinWidth = 300 };
        foreach (var element in new UIElement[] { instruction, targets, identify, live, progress }) stack.Children.Add(element);
        dialog = CreateDialog("対象画面の選択・校正", stack, "次へ");
        var activeDialog = dialog;
        void Update()
        {
            model.Tick();
            instruction.Text = model.Instruction; live.Text = model.Live; progress.Value = model.Progress;
            targets.IsEnabled = model.Selecting; activeDialog.PrimaryButtonText = model.NextText;
            activeDialog.IsPrimaryButtonEnabled = model.NextCommand.CanExecute(null);
        }
        activeDialog.PrimaryButtonClick += (_, e) =>
        {
            model.NextCommand.Execute(null); e.Cancel = !model.Completed; Update();
        };
        var poll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) }; poll.Tick += (_, _) => Update();
        Update(); poll.Start();
        try { await activeDialog.ShowAsync(); }
        finally { poll.Stop(); dialog = null; }
    }
    async Task EditKeyAsync(ShortcutViewModel row)
    {
        if (service.Busy) return;
        using var scope = service.BeginInteraction(false);
        var original = row.Key;
        var edit = new HotkeyEditSession(original);
        var alt = new CheckBox { Content = "Alt", IsChecked = original.Alt };
        var ctrl = new CheckBox { Content = "Ctrl", IsChecked = original.Control };
        var shift = new CheckBox { Content = "Shift", IsChecked = original.Shift };
        var options = Enum.GetValues<Keys>().Where(k => (int)k > 0 && (int)k < 256 && k is not (Keys.Escape or Keys.Menu or Keys.ControlKey or Keys.ShiftKey or Keys.LWin or Keys.RWin)).Distinct().ToArray();
        var key = new ComboBox { Header = "通常キー", ItemsSource = options, SelectedItem = original.Key, HorizontalAlignment = HorizontalAlignment.Stretch };
        var recording = new TextBlock { Text = "キーを選択するか、記録を開始してください。", TextWrapping = TextWrapping.Wrap };
        var record = new Button { Content = "キー入力を記録", MinHeight = 44 };
        var stack = new StackPanel { Spacing = 12, MinWidth = 300 };
        foreach (var element in new UIElement[] { recording, record, alt, ctrl, shift, key }) stack.Children.Add(element);
        dialog = CreateDialog($"{row.Direction} のショートカット", stack, "編集に反映");
        var activeDialog = dialog;
        record.Click += (_, _) => { edit.Start(); recording.Text = "キーを押してください。Escで記録を取り消します。"; activeDialog.IsPrimaryButtonEnabled = false; record.Focus(FocusState.Programmatic); };
        void Capture(object sender, KeyRoutedEventArgs e)
        {
            if (!edit.Recording) return;
            Keys data = (Keys)(int)e.Key;
            bool Down(VirtualKey vk) => Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(vk).HasFlag(CoreVirtualKeyStates.Down);
            if (Down(VirtualKey.Menu)) data |= Keys.Alt;
            if (Down(VirtualKey.Control)) data |= Keys.Control;
            if (Down(VirtualKey.Shift)) data |= Keys.Shift;
            edit.Capture(data); e.Handled = true;
            if (!edit.Recording)
            {
                var captured = edit.Candidate;
                alt.IsChecked = captured.Alt; ctrl.IsChecked = captured.Control; shift.IsChecked = captured.Shift; key.SelectedItem = captured.Key;
                recording.Text = captured.ToString(); activeDialog.IsPrimaryButtonEnabled = true;
            }
        }
        activeDialog.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(Capture), true);
        activeDialog.PrimaryButtonClick += (_, e) => { if (edit.Recording || key.SelectedItem is not Keys) e.Cancel = true; };
        try
        {
            if (await activeDialog.ShowAsync() == ContentDialogResult.Primary && key.SelectedItem is Keys chosen)
                row.Replace(new() { Key = chosen, Alt = alt.IsChecked == true, Control = ctrl.IsChecked == true, Shift = shift.IsChecked == true });
        }
        finally { dialog = null; }
    }
    void Identify()
    {
        if (preview) return;
        foreach (var old in identificationWindows.ToArray()) old.Close();
        foreach (var monitor in service.Monitors)
        {
            if (!CursorPositionRestorer.TryGetMonitorInfo(monitor.GdiDeviceName, out var info)) continue;
            var window = new Window { Title = "画面の識別" };
            window.Content = new IdentificationView { DataContext = new MonitorOption(monitor).Name, RequestedTheme = Root.RequestedTheme };
            window.AppWindow.Resize(new(440, 140)); window.AppWindow.Move(new(info.rcWork.Left + 40, info.rcWork.Top + 40));
            if (window.AppWindow.Presenter is OverlappedPresenter p) { p.IsAlwaysOnTop = true; p.SetBorderAndTitleBar(false, false); }
            identificationWindows.Add(window); window.Closed += (_, _) => identificationWindows.Remove(window); window.Activate();
            var timeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            timeout.Tick += (_, _) => { timeout.Stop(); if (identificationWindows.Contains(window)) window.Close(); }; timeout.Start();
        }
    }
    async Task SmokeAsync()
    {
        string output = System.IO.Path.GetFullPath(System.IO.Path.Combine(Environment.CurrentDirectory, "artifacts", "winui-smoke"));
        System.IO.Directory.CreateDirectory(output);
        System.IO.File.WriteAllText(System.IO.Path.Combine(output, "result.txt"), "RUNNING");
        try
        {
            foreach (var theme in new[] { ElementTheme.Light, ElementTheme.Dark })
            {
                Root.RequestedTheme = theme;
                for (int page = 0; page < 5; page++)
                {
                    Navigation.SelectedItem = Navigation.MenuItems[page];
                    await Task.Delay(250);
                    await ScreenshotAsync(Root, System.IO.Path.Combine(output, $"{theme}-{page}.png"));
                }
            }
            Navigation.SelectedItem = Navigation.MenuItems[1]; SensorDetails.IsExpanded = true;
            await Task.Delay(300); await ScreenshotAsync(Root, System.IO.Path.Combine(output, "Dark-details.png"));
            PageScroll.ChangeView(null, PageScroll.ScrollableHeight, null); await Task.Delay(300);
            await ScreenshotAsync(Root, System.IO.Path.Combine(output, "Dark-details-bottom.png"));
            var keysBefore = service.Config.Hotkeys.Select(h => h.Signature).ToArray();
            var keyEdit = EditKeyAsync(viewModel.Shortcuts[0]); await Task.Delay(300);
            if (dialog is null || !service.Busy) throw new InvalidOperationException("Key editor did not enter safe interaction state.");
            await ScreenshotAsync(dialog, System.IO.Path.Combine(output, "Dark-key-editor.png"));
            dialog.Hide(); await keyEdit;
            if (service.Busy || !keysBefore.SequenceEqual(service.Config.Hotkeys.Select(h => h.Signature))) throw new InvalidOperationException("Key cancellation changed saved state.");
            string overlayKeyBefore = service.Config.OverlayHotkey.Signature;
            var overlayEdit = EditKeyAsync(viewModel.OverlayShortcut); await Task.Delay(300);
            if (dialog is null || !service.Busy) throw new InvalidOperationException("Overlay key editor did not open.");
            dialog.Hide(); await overlayEdit;
            if (service.Config.OverlayHotkey.Signature != overlayKeyBefore || service.Busy) throw new InvalidOperationException("Overlay key cancellation changed state.");
            viewModel.ToggleOverlayCommand.Execute(null); await Task.Delay(300);
            if (!overlay.Visible || service.Config.AutoRotateEnabled) throw new InvalidOperationException("Numeric-only overlay did not open safely.");
            overlay.SavePreview(System.IO.Path.Combine(output, "overlay-disconnected.png"));
            viewModel.ToggleOverlayCommand.Execute(null);
            if (overlay.Visible || service.SensorRequired) throw new InvalidOperationException("Overlay toggle did not release its sensor lease.");
            if (service.Monitors.Count > 0)
            {
                var calibration = CalibrateAsync(); await Task.Delay(300);
                if (dialog is null || !service.Busy) throw new InvalidOperationException("Calibration did not enter safe interaction state.");
                await ScreenshotAsync(dialog, System.IO.Path.Combine(output, "Dark-calibration.png"));
                dialog.Hide(); await calibration;
                if (service.Busy || service.Config.SensorMonitorDevicePath.Length != 0) throw new InvalidOperationException("Calibration cancellation changed saved state.");
            }
            AppWindow.Resize(new(580, 650)); Navigation.SelectedItem = Navigation.MenuItems[2];
            await Task.Delay(300); await ScreenshotAsync(Root, System.IO.Path.Combine(output, "Dark-narrow.png"));
            Navigation.SelectedItem = Navigation.MenuItems[4]; viewModel.Layout.LoadCommand.Execute(null);
            await Task.Delay(300); await ScreenshotAsync(Root, System.IO.Path.Combine(output, "Dark-layout-editor.png"));
            PageScroll.ChangeView(null, PageScroll.ScrollableHeight, null);
            await Task.Delay(300); await ScreenshotAsync(Root, System.IO.Path.Combine(output, "Dark-layout-bottom.png"));
            ApplyTheme();
            System.IO.File.WriteAllText(System.IO.Path.Combine(output, "result.txt"), "PASS: 5 pages in Light/Dark; expanded settings; narrow layout and coordinate editor; rotation/overlay key dialog cancellation and interaction cleanup; numeric-only overlay show/hide and sensor lease cleanup; calibration dialog cancellation when a monitor is present; system theme reapplied. No hotkey registration, sensor connection, settings writes, layout changes or display rotation.");
        }
        catch (Exception ex) { Environment.ExitCode = 1; System.IO.File.WriteAllText(System.IO.Path.Combine(output, "result.txt"), ex.ToString()); }
        finally
        {
            using var exitMenu = service.CreateTrayMenu();
            exitMenu.Items[2].PerformClick();
        }
    }
    static async Task ScreenshotAsync(UIElement element, string path)
    {
        var bitmap = new Microsoft.UI.Xaml.Media.Imaging.RenderTargetBitmap(); await bitmap.RenderAsync(element);
        var pixels = await bitmap.GetPixelsAsync();
        var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(CreateEmpty(path));
        using var stream = await file.OpenAsync(Windows.Storage.FileAccessMode.ReadWrite);
        var encoder = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, stream);
        using var reader = Windows.Storage.Streams.DataReader.FromBuffer(pixels);
        var data = new byte[pixels.Length]; reader.ReadBytes(data);
        encoder.SetPixelData(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied,
            (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, data); await encoder.FlushAsync();
    }
    static string CreateEmpty(string path) { using var stream = System.IO.File.Create(path); return path; }
}
