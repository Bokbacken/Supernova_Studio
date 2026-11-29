using System.Runtime.InteropServices;

namespace SupernovaStudio.App;

/// <summary>Keeps Windows from sleeping while alive (the screen may still turn off). Dispose to release.</summary>
public sealed class SleepGuard : IDisposable
{
    private const uint Continuous = 0x80000000, SystemRequired = 0x00000001;

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);

    private readonly Thread _thread;
    private readonly ManualResetEventSlim _stop = new();

    // The execution state belongs to the calling thread, so a dedicated thread holds it until Dispose.
    public SleepGuard()
    {
        _thread = new Thread(() =>
        {
            SetThreadExecutionState(Continuous | SystemRequired);
            _stop.Wait();
            SetThreadExecutionState(Continuous);
        }) { IsBackground = true, Name = "SleepGuard" };
        _thread.Start();
    }

    public void Dispose() => _stop.Set();
}
