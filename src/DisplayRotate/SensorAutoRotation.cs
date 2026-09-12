using System.IO.Ports;

namespace DisplayRotate;

internal sealed class AutoRotationGate
{
    DateTime suppressedUntilUtc;
    public bool Paused { get; set; }

    public void RecordManualRotation(DateTime nowUtc, int cooldownSeconds) =>
        suppressedUntilUtc = nowUtc.AddSeconds(Math.Clamp(cooldownSeconds, 0, 300));

    public bool CanAutoRotate(DateTime nowUtc) => !Paused && nowUtc >= suppressedUntilUtc;
    public int RemainingSeconds(DateTime nowUtc) => Math.Max(0, (int)Math.Ceiling((suppressedUntilUtc - nowUtc).TotalSeconds));
    public void ClearCooldown() => suppressedUntilUtc = DateTime.MinValue;
}

internal sealed class WitMotionPacketParser
{
    readonly List<byte> buffer = [];

    public event Action<double>? PlanarAngleReceived;
    public event Action? DeviceIdentified;

    public void Feed(ReadOnlySpan<byte> bytes)
    {
        foreach (byte value in bytes) buffer.Add(value);
        while (buffer.Count >= 11)
        {
            int header = buffer.IndexOf(0x55);
            if (header < 0) { buffer.Clear(); return; }
            if (header > 0) buffer.RemoveRange(0, header);
            if (buffer.Count < 11) return;

            byte checksum = 0;
            for (int i = 0; i < 10; i++) checksum += buffer[i];
            if (checksum != buffer[10]) { buffer.RemoveAt(0); continue; }

            if (buffer[1] == 0x5A && buffer[2] == (byte)'D' && buffer[3] == (byte)'R' &&
                buffer[4] == (byte)'P' && buffer[5] == (byte)'I' && buffer[6] == (byte)'C' && buffer[7] == (byte)'O')
            {
                DeviceIdentified?.Invoke();
            }
            else if (buffer[1] == 0x51)
            {
                short x = (short)(buffer[2] | (buffer[3] << 8));
                short y = (short)(buffer[4] | (buffer[5] << 8));
                short z = (short)(buffer[6] | (buffer[7] << 8));
                double magnitude = Math.Sqrt((double)x * x + (double)y * y + (double)z * z);
                double planarMagnitude = Math.Sqrt((double)x * x + (double)y * y);
                // WIT 0x51 uses +/-16 g, so stationary 1 g is about 2048 raw units.
                // Ignore free-fall/strong shocks and readings where gravity points mostly
                // through the monitor face instead of along its plane.
                if (magnitude is >= 1024 and <= 4096 && planarMagnitude / magnitude >= 0.55)
                {
                    double angle = Math.Atan2(x, -y) * 180d / Math.PI;
                    PlanarAngleReceived?.Invoke(OrientationDetector.Normalize(angle));
                }
            }
            buffer.RemoveRange(0, 11);
        }
    }
}

internal static class SensorPortDiscovery
{
    internal static string[] OrderCandidates(string? preferredPort, IEnumerable<string> availablePorts, bool autoDetect)
    {
        var result = new List<string>();
        if (!string.IsNullOrWhiteSpace(preferredPort)) result.Add(preferredPort);
        if (autoDetect)
            result.AddRange(availablePorts.Where(p => !string.IsNullOrWhiteSpace(p)));
        return result.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }
}

internal static class SensorCalibration
{
    internal static bool TryDetermineDirection(double landscapeAngle, double rightTurnAngle, out int direction)
    {
        double delta = OrientationDetector.NormalizeSigned(rightTurnAngle - landscapeAngle);
        direction = delta >= 0 ? 1 : -1;
        return Math.Abs(Math.Abs(delta) - 90d) <= 35d;
    }
}

internal sealed class OrientationDetector
{
    readonly TimeSpan stableFor;
    int? candidate;
    DateTime candidateSince;
    int? lastEmitted;
    public int? StableOrientation { get; private set; }

    public OrientationDetector(int stableMilliseconds) =>
        stableFor = TimeSpan.FromMilliseconds(Math.Clamp(stableMilliseconds, 250, 5000));

    public int? Observe(double rawAngle, double referenceAngle, DateTime now, int direction = 1)
    {
        StableOrientation = null;
        if (!double.IsFinite(rawAngle) || !double.IsFinite(referenceAngle)) { candidate = null; return null; }
        double relative = Normalize((rawAngle - referenceAngle) * (direction < 0 ? -1 : 1));
        int orientation = ((int)Math.Round(relative / 90d, MidpointRounding.AwayFromZero) % 4 + 4) % 4;
        double targetAngle = orientation * 90d;
        double error = Math.Abs(NormalizeSigned(relative - targetAngle));
        if (error > 25d) { candidate = null; return null; }

        if (candidate != orientation)
        {
            candidate = orientation;
            candidateSince = now;
            return null;
        }
        if (now - candidateSince < stableFor) return null;
        StableOrientation = orientation;
        if (lastEmitted == orientation) return null;
        lastEmitted = orientation;
        return orientation;
    }

    public static double Normalize(double angle) => (angle % 360d + 360d) % 360d;
    internal static double NormalizeSigned(double angle) => Normalize(angle + 180d) - 180d;
}

internal interface ISensorSerialPort : IDisposable
{
    void Open();
    int Read(byte[] buffer, int offset, int count);
}

internal sealed class SensorSerialPort(string name, int baud) : ISensorSerialPort
{
    readonly SerialPort port = new(name, baud, Parity.None, 8, StopBits.One)
    { ReadTimeout = 200, DtrEnable = true, RtsEnable = false };
    public void Open() { port.Open(); port.DiscardInBuffer(); }
    public int Read(byte[] buffer, int offset, int count) => port.Read(buffer, offset, count);
    public void Dispose() => port.Dispose();
}

internal sealed class SerialOrientationMonitor : IDisposable
{
    readonly object sync = new();
    readonly Func<string[]> listPorts;
    readonly Func<string, int, ISensorSerialPort> createPort;
    readonly int reconnectDelay;
    int topologyVersion;
    long connectionId;
    SensorSnapshot snapshot = SensorSnapshot.Empty("センサー監視は停止中です。");
    CancellationTokenSource? cancellation;
    Task worker = Task.CompletedTask;
    int generation;
    long sequence;
    public SensorSnapshot Snapshot { get { lock (sync) return snapshot; } }
    internal Task Completion => worker;
    internal SerialOrientationMonitor(Func<string[]>? listPorts = null,
        Func<string, int, ISensorSerialPort>? createPort = null, int reconnectDelay = 1500)
    {
        this.listPorts = listPorts ?? SerialPort.GetPortNames;
        this.createPort = createPort ?? ((name, baud) => new SensorSerialPort(name, baud));
        this.reconnectDelay = Math.Clamp(reconnectDelay, 50, 1500);
    }
    public void NotifyDevicesChanged()
    {
        lock (sync)
        {
            topologyVersion++;
            if (cancellation is not null) snapshot = SensorSnapshot.Empty("USB構成が変わりました。センサーを再確認しています。");
        }
    }

    public void Start(string portName, int baudRate, bool autoDetect)
    {
        Stop();
        var tokenSource = new CancellationTokenSource();
        cancellation = tokenSource;
        int epoch;
        lock (sync) { epoch = generation; snapshot = SensorSnapshot.Empty("センサーを探しています。"); }
        var previous = worker;
        worker = Task.Run(async () =>
        {
            try
            {
                await previous.ConfigureAwait(false);
                if (!tokenSource.IsCancellationRequested)
                    Run(portName, baudRate, autoDetect, epoch, tokenSource.Token);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            { Publish(epoch, SensorSnapshot.Empty($"接続できません: {ex.Message}")); }
            finally { tokenSource.Dispose(); }
        });
    }

    public void Stop()
    {
        var previous = cancellation;
        cancellation = null;
        lock (sync) { generation++; snapshot = SensorSnapshot.Empty("センサー監視は停止中です。"); }
        try { previous?.Cancel(); } catch (ObjectDisposedException) { }
    }

    void Publish(int epoch, SensorSnapshot value, int? version = null)
    { lock (sync) { if (generation == epoch && (!version.HasValue || topologyVersion == version)) snapshot = value; } }

    void WaitForRetry(CancellationToken token, int version)
    {
        int waited = 0;
        while (!token.IsCancellationRequested && Volatile.Read(ref topologyVersion) == version && waited < reconnectDelay)
        {
            int delay = Math.Min(100, reconnectDelay - waited);
            if (token.WaitHandle.WaitOne(delay)) return;
            waited += delay;
        }
    }

    void Run(string preferredPort, int baudRate, bool autoDetect, int epoch, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            int version = Volatile.Read(ref topologyVersion);
            bool connected = false;
            string[] candidates;
            try { candidates = SensorPortDiscovery.OrderCandidates(preferredPort, listPorts(), autoDetect); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                Publish(epoch, SensorSnapshot.Empty($"ポート一覧を取得できません。再試行します: {ex.Message}"), version);
                WaitForRetry(token, version); continue;
            }
            string failure = candidates.Length == 0 ? "COMポートがありません。USB接続を確認してください。" : "対応センサーを探しています。";
            foreach (string portName in candidates)
            {
                if (token.IsCancellationRequested) return;
                if (Volatile.Read(ref topologyVersion) != version) break;
                try
                {
                    Publish(epoch, SensorSnapshot.Empty($"{portName} を確認中…"), version);
                    using var port = createPort(portName, baudRate);
                    port.Open();
                    long session = Interlocked.Increment(ref connectionId);
                    var parser = new WitMotionPacketParser();
                    bool identified = !autoDetect;
                    long started = Environment.TickCount64, lastValid = started, rateStarted = started;
                    int packets = 0;
                    double rate = 0;
                    parser.DeviceIdentified += () => identified = true;
                    parser.PlanarAngleReceived += angle =>
                    {
                        if (!identified || token.IsCancellationRequested) return;
                        connected = true;
                        lastValid = Environment.TickCount64;
                        packets++;
                        long elapsed = Environment.TickCount64 - rateStarted;
                        if (elapsed >= 1000)
                        { rate = packets * 1000d / elapsed; packets = 0; rateStarted = Environment.TickCount64; }
                        Publish(epoch, new(angle, DateTime.UtcNow, Interlocked.Increment(ref sequence),
                            portName, rate, $"{portName} 接続済み") { ConnectionId = session }, version);
                    };
                    var bytes = new byte[256];
                    while (!token.IsCancellationRequested && Volatile.Read(ref topologyVersion) == version)
                    {
                        try
                        {
                            int count = port.Read(bytes, 0, bytes.Length);
                            if (count > 0) parser.Feed(bytes.AsSpan(0, count));
                        }
                        catch (TimeoutException) { }
                        // Identity is emitted every second; include phase and scheduling margin.
                        if (!connected && Environment.TickCount64 - started > 1600) break;
                        if (Environment.TickCount64 - lastValid > 2500) break;
                    }
                    failure = connected ? "受信が途絶えました。再接続しています。" : $"{portName}: 対応データを受信できません。";
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
                { failure = $"{portName}: 接続できません（使用中または切断）。{ex.Message}"; }
                if (connected) break;
            }
            Publish(epoch, SensorSnapshot.Empty(failure), version);
            WaitForRetry(token, version);
        }
    }

    public void Dispose() => Stop();
}
