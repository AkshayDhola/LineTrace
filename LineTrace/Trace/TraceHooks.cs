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
        return session is null || session.Suppressed || (session.Shared && !session.TryAcquire())
            ? -1
            : session.Push(name, external: false, session.HookResidual.Enter, sourceFile: sourceFile);
    }

    /// <summary>
    /// Enter for methods of referenced projects. A session with IncludeProjectReferences traces them like the app's
    /// own code; otherwise the whole call is one external node and nothing inside it is recorded.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static int EnterProjectReference(string name, string? sourceFile)
    {
        var session = GetActiveSession();
        if (session is null || session.Suppressed || (session.Shared && !session.TryAcquire()))
        {
            return -1;
        }

        if (session.IncludeProjectReferences)
        {
            return session.Push(name, external: false, session.HookResidual.Enter, sourceFile: sourceFile);
        }

        return session.SuppressFrame = session.Push(name, external: true, session.HookResidual.Enter);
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
        if (frame >= 0 && GetActiveSession() is { Suppressed: false } session)
        {
            session.SwitchLine(frame + 1, line);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void EnterExternal(string name)
    {
        if (GetActiveSession() is { Suppressed: false } session && (!session.Shared || session.IsOwner))
        {
            session.Push(name, external: true, session.HookResidual.Enter);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ExitExternal()
    {
        // While suppressed the current node is the stand-in external node, which only its Exit may pop.
        if (GetActiveSession() is { Suppressed: false } session && (!session.Shared || session.IsOwner))
        {
            session.PopExternal();
        }
    }

    /// <summary>
    /// Gets the currently active trace session: the async one (AsyncLocal) while any async session runs,
    /// else the synchronous one (ThreadStatic).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static TraceSession? GetActiveSession()
    {
        return Tracer.AsyncSessions > 0 ? Tracer.AsyncCurrent.Value ?? Tracer.Current : Tracer.Current;
    }

    public static TraceSession StartRoot(int iterations, int warmup, bool includeProjectReferences)
    {
        return Tracer.Start(iterations, measured: true, includeProjectReferences, warmup);
    }

    public static void StopRoot(TraceSession session)
    {
        session.Dispose();
        if (session.Measured)
        {
            Tracer.LastSession = session;
        }
    }

    public static TraceSession StartRootAsync(int iterations, int warmup, bool includeProjectReferences)
    {
        return Tracer.StartAsync(iterations, measured: true, includeProjectReferences, warmup);
    }

    public static void StopRootAsync(TraceSession session)
    {
        session.Dispose();
        Tracer.StopAsync();
        if (session.Measured)
        {
            Tracer.LastSession = session;
        }
    }
}
