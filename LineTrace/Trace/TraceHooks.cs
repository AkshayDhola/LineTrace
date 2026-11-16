using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace LineTrace.Trace;

[EditorBrowsable(EditorBrowsableState.Never)]
public static class TraceHooks
{
    // The hooks are fully optimized from the first call. Tiered compilation would make them faster after the
    // calibration, so the calibrated hook cost would be too large and times would go below zero.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static int Enter(string name, string? sourceFile)
    {
        var session = GetActiveSession();
        return session is null || (session.Shared && !session.TryAcquire())
            ? -1
            : session.Push(name, external: false, session.HookResidual.Enter, sourceFile: sourceFile);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void Exit(int frame)
    {
        if (frame >= 0 && GetActiveSession() is { } session)
        {
            session.PopTo(frame, session.HookResidual.Exit);
            if (frame == 0 && session.Shared)
            {
                session.Release();
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void Unwind(int frame)
    {
        if (frame >= 0)
        {
            var session = GetActiveSession();
            session?.PopTo(frame + 1, session.HookResidual.Exit);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void Line(int frame, int line)
    {
        if (frame >= 0 && GetActiveSession() is { } session)
        {
            session.PopTo(frame + 1, session.LineResidual.Exit);
            session.Push("", external: false, session.LineResidual.Enter, line);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void EnterExternal(string name)
    {
        if (GetActiveSession() is { } session && (!session.Shared || session.IsOwner))
        {
            session.Push(name, external: true, session.HookResidual.Enter);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ExitExternal()
    {
        if (GetActiveSession() is { } session && (!session.Shared || session.IsOwner))
        {
            session.PopExternal();
        }
    }

    /// <summary>
    /// Gets the currently active trace session, checking AsyncLocal first (for async methods),
    /// then falling back to ThreadStatic (for synchronous methods).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static TraceSession? GetActiveSession() => Tracer.AsyncCurrent.Value ?? Tracer.Current;

    public static TraceSession StartRoot(int iterations) => Tracer.Start(iterations, measured: true);

    public static void StopRoot(TraceSession session)
    {
        session.Dispose();
        if (session.Measured)
        {
            Tracer.LastSession = session;
        }
    }

    public static TraceSession StartRootAsync(int iterations) => Tracer.StartAsync(iterations, measured: true);

    public static void StopRootAsync(TraceSession session)
    {
        session.Dispose();
        Tracer.AsyncCurrent.Value = null;
        if (session.Measured)
        {
            Tracer.LastSession = session;
        }
    }
}
