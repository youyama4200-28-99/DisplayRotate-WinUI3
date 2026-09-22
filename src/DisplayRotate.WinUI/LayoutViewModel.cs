using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace DisplayRotate.Modern;

#if DISPLAYROTATE_CORE
[Microsoft.UI.Xaml.Data.Bindable]
#endif
public sealed class LayoutRow : ObservableObject
{
    internal LayoutScreen Screen { get; }
    public string Name => Screen.Name + (Screen.Primary ? "（メイン）" : "");
    public string Size { get; }
    public bool Editable => !Screen.Primary;
    double x, y;
    public double X { get => x; set => SetProperty(ref x, value); }
    public double Y { get => y; set => SetProperty(ref y, value); }
    internal LayoutRow(LayoutScreen screen, int orientation, bool target, LayoutPosition? position)
    {
        Screen = screen; x = position?.X ?? screen.X; y = position?.Y ?? screen.Y;
        bool swap = target && screen.Orientation % 2 != orientation % 2;
        Size = $"回転後: {(swap ? screen.Height : screen.Width)} × {(swap ? screen.Width : screen.Height)} px";
    }
}
#if DISPLAYROTATE_CORE
[Microsoft.UI.Xaml.Data.Bindable]
#endif
public sealed class LayoutViewModel : ObservableObject
{
    readonly DesktopService service;
    IReadOnlyList<LayoutScreen> screens = [];
    public ObservableCollection<LayoutRow> Rows { get; } = [];
    public ObservableCollection<MonitorOption> Targets { get; } = [];
    public string[] Directions { get; } = ["横 0°", "縦 90°", "横 180°", "縦 270°"];
    MonitorOption? target;
    int orientation;
    string status = "「現在の構成を読み込む」を押してください。";
    public string Status { get => status; private set => SetProperty(ref status, value); }
    public MonitorOption? Target { get => target; set { if (SetProperty(ref target, value)) LoadRows(true); } }
    public int Orientation { get => orientation; set { if (SetProperty(ref orientation, value)) LoadRows(true); } }
    public bool Enabled { get => service.Config.RotationLayoutsEnabled; set { service.SetLayoutsEnabled(value); OnPropertyChanged(); } }
    public IRelayCommand LoadCommand { get; }
    public IRelayCommand CaptureCommand { get; }
    public IRelayCommand SaveCommand { get; }
    public IRelayCommand DeleteCommand { get; }
    internal LayoutViewModel(DesktopService service)
    {
        this.service = service;
        LoadCommand = new RelayCommand(() => Read(true), () => !service.Busy);
        CaptureCommand = new RelayCommand(() => Read(false), () => !service.Busy);
        SaveCommand = new RelayCommand(Save, () => !service.Busy && Target is not null && Rows.Count > 0);
        DeleteCommand = new RelayCommand(Delete, () => !service.Busy && Target is not null);
        service.Changed += () => { OnPropertyChanged(nameof(Enabled)); RefreshCommands(); };
    }
    void RefreshCommands()
    {
        LoadCommand.NotifyCanExecuteChanged(); CaptureCommand.NotifyCanExecuteChanged();
        SaveCommand.NotifyCanExecuteChanged(); DeleteCommand.NotifyCanExecuteChanged();
    }
    void Read(bool saved)
    {
        try
        {
            screens = service.ReadLayout();
            string? selected = Target?.Identity.DevicePath;
            Targets.Clear();
            foreach (var s in screens) Targets.Add(new(new MonitorIdentity("", s.DevicePath, s.Name)));
            Target = Targets.FirstOrDefault(t => DisplayIdentityResolver.PathsMatch(t.Identity.DevicePath, selected)) ?? Targets.FirstOrDefault();
            LoadRows(saved);
        }
        catch (InvalidOperationException ex) { screens = []; Rows.Clear(); Status = ex.Message; RefreshCommands(); }
    }
    bool Matches(RotationLayout p) => p is not null && Target is not null && LayoutRules.Matches(p, Target.Identity.DevicePath, Orientation, screens.Select(s => s.DevicePath));
    void LoadRows(bool saved)
    {
        Rows.Clear();
        if (Target is null || Orientation is < 0 or > 3) { RefreshCommands(); return; }
        var profile = saved ? (service.Config.RotationLayouts ?? []).FirstOrDefault(Matches) : null;
        foreach (var s in screens) Rows.Add(new(s, Orientation, DisplayIdentityResolver.PathsMatch(s.DevicePath, Target.Identity.DevicePath),
            profile?.Positions.FirstOrDefault(p => DisplayIdentityResolver.PathsMatch(p.DevicePath, s.DevicePath))));
        Status = profile is null ? "未保存。現在の座標を元に、回転後の位置を編集してください。" : "この方向の保存済み座標を読み込みました。";
        RefreshCommands();
    }
    void Save()
    {
        if (service.Busy || Target is null) return;
        if (Rows.Any(r => !MainViewModel.ValidNumber(r.X, -32767, 32767) || !MainViewModel.ValidNumber(r.Y, -32767, 32767)))
        { Status = "座標は-32767～32767の整数で指定してください。"; return; }
        var profile = new RotationLayout { TargetPath = Target.Identity.DevicePath, Orientation = Orientation,
            Positions = Rows.Select(r => new LayoutPosition { DevicePath = r.Screen.DevicePath, X = (int)r.X, Y = (int)r.Y }).ToList() };
        try
        {
            var current = service.ReadLayout();
            if (!screens.SequenceEqual(current)) { Status = "表示構成・向き・座標が変わりました。読み込み直して編集してください。"; return; }
            string error = LayoutRules.Validate(profile, current);
            if (error.Length > 0) { Status = error; return; }
            if (service.Commit(c => { c.RotationLayouts ??= []; c.RotationLayouts.RemoveAll(Matches); c.RotationLayouts.Add(profile); }))
                Status = "保存しました。「回転後に保存した配置を適用」を有効にすると、次の回転から適用します。";
            else Status = "保存できませんでした。以前の設定を保持しています。";
        }
        catch (InvalidOperationException ex) { Status = ex.Message; }
    }
    void Delete()
    {
        if (service.Busy) return;
        if (service.Commit(c => c.RotationLayouts?.RemoveAll(Matches))) LoadRows(true);
    }
}
