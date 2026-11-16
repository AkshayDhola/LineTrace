using LineTrace.Trace;

namespace LineTrace;

public static class Tracer
{
    [ThreadStatic] internal static TraceSession? Current;
    [ThreadStatic] internal static TraceSession? LastSession;

    private static (Residual Hook, Residual Line)? _residual;

    public static TraceSession Start() => Start(iterations: 1, measured: false);
    public static TraceNode? GetTrace() => Current?.Root;

    internal static TraceSession Start(int iterations, bool measured)
    {
        if (Current is not null)
        {
            throw new InvalidOperationException("A trace session is already running on this thread.");
        }

        return Current = new TraceSession(iterations, measured, _residual ??= TraceSession.Calibrate());
    }

    /// <summary>
    /// Starts a trace session that flows to the threads the root's continuations run on (through AsyncLocal).
    /// </summary>
    internal static TraceSession StartAsync(int iterations, bool measured)
    {
        if (AsyncCurrent.Value is not null)
        {
            throw new InvalidOperationException("A trace session is already running in this async context.");
        }

        var session = new TraceSession(iterations, measured, _residual ??= TraceSession.Calibrate(), shared: true);
        AsyncCurrent.Value = session;
        return session;
    }

    internal static AsyncLocal<TraceSession?> AsyncCurrent = new();
}
