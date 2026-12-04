using LineTrace.Trace;

namespace LineTrace;

public static class Tracer
{
    [ThreadStatic] internal static TraceSession? Current;
    [ThreadStatic] internal static TraceSession? LastSession;

    private static (Residual Hook, Residual Line)? _residual;

    public static TraceSession Start() => Start(iterations: 1, measured: false);
    public static TraceNode? GetTrace() => Current?.Root;

    internal static TraceSession Start(int iterations, bool measured, bool includeProjectReferences = true, int warmup = 0)
    {
        if (Current is not null)
        {
            throw new InvalidOperationException("A trace session is already running on this thread.");
        }

        return Current = new TraceSession(iterations, measured, _residual ??= TraceSession.Calibrate(), includeProjectReferences: includeProjectReferences, warmup: warmup);
    }

    /// <summary>
    /// Starts a trace session that flows to the threads the root's continuations run on (through AsyncLocal).
    /// </summary>
    internal static TraceSession StartAsync(int iterations, bool measured, bool includeProjectReferences = true, int warmup = 0)
    {
        if (AsyncCurrent.Value is not null)
        {
            throw new InvalidOperationException("A trace session is already running in this async context.");
        }

        var session = new TraceSession(iterations, measured, _residual ??= TraceSession.Calibrate(), shared: true, includeProjectReferences: includeProjectReferences, warmup: warmup);
        AsyncCurrent.Value = session;
        Interlocked.Increment(ref AsyncSessions);
        return session;
    }

    internal static void StopAsync()
    {
        AsyncCurrent.Value = null;
        Interlocked.Decrement(ref AsyncSessions);
    }

    internal static readonly AsyncLocal<TraceSession?> AsyncCurrent = new();

    // Reading an AsyncLocal costs more than the rest of a hook's lookup, so hooks only read it while an async
    // session runs somewhere in the process.
    internal static int AsyncSessions;
}
