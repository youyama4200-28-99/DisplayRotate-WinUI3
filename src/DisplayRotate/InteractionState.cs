namespace DisplayRotate;

internal sealed record SensorSnapshot(double? Angle, DateTime? ReceivedUtc, long Sequence,
    string Port, double PacketsPerSecond, string Connection)
{
    public long ConnectionId { get; init; }
    public static SensorSnapshot Empty(string message) => new(null, null, 0, "", 0, message);
    public bool IsFresh(DateTime now) => Angle.HasValue && double.IsFinite(Angle.Value) &&
        ReceivedUtc.HasValue && now >= ReceivedUtc.Value &&
        now - ReceivedUtc.Value <= TimeSpan.FromMilliseconds(750);
}

// Used by the wizard; elapsed time alone must not make a frozen sample stable.
internal sealed class StableSampleWindow(int milliseconds)
{
    readonly TimeSpan duration = TimeSpan.FromMilliseconds(Math.Clamp(milliseconds, 250, 5000));
    DateTime notBefore, since, last;
    long sequence = -1;
    long connectionId = -1;
    double anchor;
    bool hasSample;
    public double Angle { get; private set; }
    public void Reset(DateTime now) { notBefore = now; hasSample = false; sequence = -1; }
    public void Observe(SensorSnapshot sample, DateTime now)
    {
        if (!sample.IsFresh(now)) { hasSample = false; return; }
        if (sample.ConnectionId != connectionId) { hasSample = false; sequence = -1; connectionId = sample.ConnectionId; }
        if (sample.Sequence == sequence || sample.ReceivedUtc!.Value < notBefore) return;
        sequence = sample.Sequence;
        var received = sample.ReceivedUtc.Value;
        double angle = sample.Angle!.Value;
        if (!hasSample || received <= last || received - last > TimeSpan.FromMilliseconds(500) ||
            Math.Abs(OrientationDetector.NormalizeSigned(angle - anchor)) > 5)
        { anchor = angle; since = received; }
        hasSample = true;
        last = received;
        Angle = angle;
    }
    public bool Ready(DateTime now) => hasSample && now >= last &&
        now - last <= TimeSpan.FromMilliseconds(750) && last - since >= duration;
    public int Progress(DateTime now) => !hasSample || now - last > TimeSpan.FromMilliseconds(750)
        ? 0 : Math.Clamp((int)((last - since).TotalMilliseconds / duration.TotalMilliseconds * 100), 0, 100);
}

internal sealed class AutoRotationController
{
    public AutoRotationGate Gate { get; } = new();
    OrientationDetector detector = new(1000);
    int stableMilliseconds = 1000;
    int? applied;
    long sequence = -1;
    DateTime lastSampleUtc, retryAfter;
    bool accepting;
    long connectionId = -1;
    public int? AppliedOrientation => applied;

    public void Configure(int stable)
    {
        stableMilliseconds = Math.Clamp(stable, 250, 5000);
        Reset();
    }
    public void Reset()
    {
        detector = new(stableMilliseconds);
        applied = null;
        retryAfter = DateTime.MinValue;
        accepting = false;
    }
    public void ManualRotation(DateTime now, int seconds)
    { Gate.RecordManualRotation(now, seconds); Reset(); }
    public void ResumeNow() { Gate.ClearCooldown(); Reset(); }

    public int? Evaluate(SensorSnapshot sample, DateTime now, bool enabled, bool suspended,
        double referenceAngle, int direction)
    {
        if (connectionId != sample.ConnectionId) { Reset(); sequence = -1; connectionId = sample.ConnectionId; }
        if (!enabled || suspended || !Gate.CanAutoRotate(now) || !sample.IsFresh(now))
        { Reset(); sequence = sample.Sequence; return null; }
        if (sample.Sequence == sequence) return null;
        sequence = sample.Sequence;
        var received = sample.ReceivedUtc!.Value;
        if (!accepting || received <= lastSampleUtc || received - lastSampleUtc > TimeSpan.FromMilliseconds(500))
            detector = new(stableMilliseconds);
        accepting = true;
        lastSampleUtc = received;
        detector.Observe(sample.Angle!.Value, referenceAngle, received, direction);
        int? candidate = detector.StableOrientation;
        return candidate.HasValue && candidate != applied && now >= retryAfter ? candidate : null;
    }
    public void Acknowledge(int orientation, bool success, DateTime now)
    {
        if (success) applied = orientation;
        else retryAfter = now.AddSeconds(5);
    }
}

// Runtime options always commit from Current, never from controls being edited.
internal sealed class SettingsSession(AppConfig initial, Action<AppConfig> persist)
{
    public AppConfig Current { get; private set; } = initial.Copy();
    public bool TryUpdate(Action<AppConfig> edit, out string error)
    {
        var candidate = Current.Copy();
        try
        {
            edit(candidate);
            if (!AppConfig.ValidateHotkeys(candidate.Hotkeys))
                throw new InvalidOperationException("ショートカット設定が無効です。");
            persist(candidate.Copy());
            Current = candidate;
            error = "";
            return true;
        }
        catch (Exception ex) { error = ex.Message; return false; }
    }
}

internal sealed class NoticeState
{
    public string Text { get; private set; } = "";
    public bool IsError { get; private set; }
    public void Show(string text, bool error = true) { Text = text; IsError = error; }
    public void Clear() { Text = ""; IsError = false; }
}

internal sealed class HotkeyEditSession(Hotkey original)
{
    public Hotkey Candidate { get; private set; } = original.Copy();
    public bool Recording { get; private set; }
    public void Start() => Recording = true;
    public void Cancel() { Candidate = original.Copy(); Recording = false; }
    public bool Capture(Keys keyData)
    {
        if (!Recording) return false;
        Keys key = keyData & Keys.KeyCode;
        if (key == Keys.Escape) { Cancel(); return true; }
        if (key is Keys.None or Keys.ControlKey or Keys.ShiftKey or Keys.Menu or Keys.LWin or Keys.RWin) return true;
        Candidate = new() { Key = key, Alt = keyData.HasFlag(Keys.Alt),
            Control = keyData.HasFlag(Keys.Control), Shift = keyData.HasFlag(Keys.Shift) };
        Recording = false;
        return true;
    }
}
