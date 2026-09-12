using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace DisplayRotate.Modern;

// All calibration transitions are independent of WinUI and can be tested with a clock and samples.
#if DISPLAYROTATE_CORE
[Microsoft.UI.Xaml.Data.Bindable]
#endif
public sealed class CalibrationViewModel : ObservableObject
{
    readonly StableSampleWindow stability;
    readonly Func<SensorSnapshot> read;
    readonly Func<DateTime> clock;
    readonly Func<MonitorIdentity, double, int, bool> save;
    MonitorOption? selected;
    int stage, direction = 1;
    double reference;
    string instruction = "", live = "";
    int progress;
    public IReadOnlyList<MonitorOption> Monitors { get; }
    public MonitorOption? Selected { get => selected; set { if (stage == 0 && SetProperty(ref selected, value)) NextCommand.NotifyCanExecuteChanged(); } }
    public string Instruction { get => instruction; private set => SetProperty(ref instruction, value); }
    public string Live { get => live; private set => SetProperty(ref live, value); }
    public int Progress { get => progress; private set => SetProperty(ref progress, value); }
    public bool Selecting => stage == 0;
    public bool Completed { get; private set; }
    public string NextText => stage == 3 ? "保存" : "次へ";
    public IRelayCommand NextCommand { get; }
    public IRelayCommand RestartCommand { get; }
    internal CalibrationViewModel(IReadOnlyList<MonitorIdentity> monitors, int stable, Func<SensorSnapshot> read,
        Func<MonitorIdentity, double, int, bool> save, Func<DateTime>? clock = null)
    {
        Monitors = monitors.Select(m => new MonitorOption(m)).ToArray();
        this.read = read; this.save = save; this.clock = clock ?? (() => DateTime.UtcNow);
        stability = new(stable);
        NextCommand = new RelayCommand(Advance, CanAdvance);
        RestartCommand = new RelayCommand(() => SetStage(0));
        SetStage(0);
    }
    void SetStage(int value)
    {
        stage = value; Completed = false; stability.Reset(clock());
        Instruction = stage switch
        {
            0 => "1/4 対象画面を選びます。校正中は画面回転を停止します。",
            1 => "2/4 モニターを通常の横向きにして静止させてください。",
            2 => "3/4 モニターを物理的に右へ90°回し、静止させてください。",
            _ => $"4/4 {Selected?.Name}\n基準 {reference:F1}° / 方向補正 {direction}\n保存するまで以前の設定は変更されません。"
        };
        OnPropertyChanged(nameof(Selecting)); OnPropertyChanged(nameof(NextText)); Tick();
    }
    public void Tick()
    {
        var now = clock(); var sample = read();
        if (stage is 1 or 2) stability.Observe(sample, now);
        Progress = stability.Progress(now);
        Live = stage == 3 ? "確認して保存してください。" : sample.IsFresh(now) ? $"{sample.Angle:F1}° / {sample.PacketsPerSecond:F1} Hz" : "有効な値を待っています。配線・接続を確認してください。";
        NextCommand.NotifyCanExecuteChanged();
    }
    bool CanAdvance() => !Completed && (stage == 0 ? Selected is not null && !string.IsNullOrWhiteSpace(Selected.Identity.DevicePath) : stage == 3 || stability.Ready(clock()));
    void Advance()
    {
        Tick(); if (!CanAdvance()) return;
        if (stage == 0) SetStage(1);
        else if (stage == 1) { reference = stability.Angle; SetStage(2); }
        else if (stage == 2)
        {
            if (SensorCalibration.TryDetermineDirection(reference, stability.Angle, out direction)) SetStage(3);
            else Instruction = "右へ約90°の変化が必要です。角度を確認してもう一度進んでください。";
        }
        else
        {
            Completed = save(Selected!.Identity, reference, direction);
            if (!Completed) Instruction = "保存できませんでした。対象画面の接続と設定ファイルのアクセスを確認してください。";
            NextCommand.NotifyCanExecuteChanged();
        }
    }
}
