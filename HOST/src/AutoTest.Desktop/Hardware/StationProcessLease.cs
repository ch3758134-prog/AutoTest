using System.Threading;

namespace AutoTest.Desktop.Hardware;

/// <summary>
/// Two independent applications must never own the same TestCtr station at
/// the same time. Acquire before constructing scanner/USB clients.
/// </summary>
public sealed class StationProcessLease : IDisposable
{
    private const string MutexName = @"Local\AutoTest_R1_TestCtr_OneStation";
    private readonly Mutex _mutex;
    private bool _held;

    private StationProcessLease(Mutex mutex)
    {
        _mutex = mutex;
        _held = true;
    }

    public static StationProcessLease? TryAcquire()
    {
        var mutex = new Mutex(false, MutexName);
        try
        {
            try
            {
                if (!mutex.WaitOne(0))
                {
                    mutex.Dispose();
                    return null;
                }
            }
            catch (AbandonedMutexException)
            {
                // The mutex is acquired, but the actual fixture state is
                // never inferred from this recovery of process ownership.
            }
            return new StationProcessLease(mutex);
        }
        catch
        {
            mutex.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        if (!_held) return;
        _held = false;
        _mutex.ReleaseMutex();
        _mutex.Dispose();
    }
}
