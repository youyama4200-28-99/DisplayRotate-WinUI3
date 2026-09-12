using DisplayRotate;

internal static class HotplugTests
{
    public static void Run(Action<bool, string> check)
    {
        int attached = 0, enumerationFailures = 0, opened = 0, disposed = 0;
        string[] Ports()
        {
            if (Interlocked.CompareExchange(ref enumerationFailures, 0, 0) > 0)
            { Interlocked.Decrement(ref enumerationFailures); throw new IOException("Transient enumeration failure"); }
            return Volatile.Read(ref attached) switch { 1 => ["COM4"], 2 => ["COM8"], _ => [] };
        }
        using var monitor = new SerialOrientationMonitor(Ports,
            (name, _) => new FakePort(() => name == "COM4" ? Volatile.Read(ref attached) == 1 : Volatile.Read(ref attached) == 2,
                () => Interlocked.Increment(ref opened), () => Interlocked.Increment(ref disposed)), 50);
        void Wait(Func<bool> predicate, string label) => check(SpinWait.SpinUntil(predicate, 5000), label);
        try
        {
            monitor.Start("", 115200, true);
            Wait(() => monitor.Snapshot.Connection.Contains("COMポートがありません"), "hotplug: startup without Pico keeps scanning");
            Volatile.Write(ref attached, 1); monitor.NotifyDevicesChanged();
            Wait(() => monitor.Snapshot.IsFresh(DateTime.UtcNow) && monitor.Snapshot.Port == "COM4", "hotplug: plugging Pico starts receiving without app restart");
            long session = monitor.Snapshot.ConnectionId;
            Volatile.Write(ref attached, 0); monitor.NotifyDevicesChanged();
            check(!monitor.Snapshot.IsFresh(DateTime.UtcNow), "hotplug: device notification immediately invalidates old readings");
            Wait(() => Volatile.Read(ref disposed) >= 1, "hotplug: unplug releases old serial handle");
            Volatile.Write(ref attached, 2); monitor.NotifyDevicesChanged();
            Wait(() => monitor.Snapshot.IsFresh(DateTime.UtcNow) && monitor.Snapshot.Port == "COM8", "hotplug: changed COM number rediscovered automatically");
            check(monitor.Snapshot.ConnectionId != session, "hotplug: reconnect creates distinct sampling session");
            monitor.Stop();
            check(!monitor.Snapshot.IsFresh(DateTime.UtcNow), "hotplug: stop clears sample synchronously");
            Wait(() => monitor.Completion.IsCompleted, "hotplug: cancelled worker exits");
            Volatile.Write(ref enumerationFailures, 2); monitor.Start("", 115200, true);
            Wait(() => monitor.Snapshot.IsFresh(DateTime.UtcNow), "hotplug: transient enumeration failure retries rather than terminating worker");
            monitor.Start("", 115200, true); monitor.Start("", 115200, true);
            Wait(() => monitor.Snapshot.IsFresh(DateTime.UtcNow), "hotplug: rapid restart resumes with newest worker");
        }
        finally { monitor.Stop(); monitor.Completion.Wait(TimeSpan.FromSeconds(3)); }
        check(opened == disposed, "hotplug: all simulated port handles disposed");

        var now = DateTime.UtcNow;
        var controller = new AutoRotationController(); controller.Configure(250);
        SensorSnapshot Sample(long seq, long connection, int ms) => new(0, now.AddMilliseconds(ms), seq, "COM4", 20, "connected") { ConnectionId = connection };
        controller.Evaluate(Sample(1, 1, 0), now, true, false, 0, 1);
        check(controller.Evaluate(Sample(2, 1, 250), now.AddMilliseconds(250), true, false, 0, 1) == 0, "hotplug: first connection stabilizes normally");
        controller.Acknowledge(0, true, now.AddMilliseconds(250));
        check(controller.Evaluate(Sample(3, 2, 300), now.AddMilliseconds(300), true, false, 0, 1) is null,
            "hotplug: fast reconnect cannot reuse prior stable state even without visible sample gap");
        check(controller.Evaluate(Sample(4, 2, 550), now.AddMilliseconds(550), true, false, 0, 1) == 0,
            "hotplug: unchanged orientation is evaluated after fresh reconnect stability");
        var window = new StableSampleWindow(250); window.Reset(now);
        window.Observe(Sample(1, 1, 0), now); window.Observe(Sample(2, 1, 250), now.AddMilliseconds(250));
        window.Observe(Sample(3, 2, 300), now.AddMilliseconds(300));
        check(!window.Ready(now.AddMilliseconds(300)), "hotplug: calibration cannot join samples across reconnect");
    }
    sealed class FakePort(Func<bool> connected, Action opened, Action disposed) : ISensorSerialPort
    {
        public void Open() => opened();
        public int Read(byte[] buffer, int offset, int count)
        {
            Thread.Sleep(10);
            if (!connected()) throw new IOException("Unplugged");
            byte[] bytes = [0x55, 0x5A, 68, 82, 80, 73, 67, 79, 1, 0, 0, 0x55, 0x51, 0, 0, 0, 0xF8, 0, 0, 0, 0, 0];
            for (int i = 0; i < 10; i++) { unchecked { bytes[10] += bytes[i]; bytes[21] += bytes[11 + i]; } }
            Array.Copy(bytes, 0, buffer, offset, bytes.Length); return bytes.Length;
        }
        public void Dispose() => disposed();
    }
}
