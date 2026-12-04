using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace LineTrace.Trace;

public sealed class TraceSession : IDisposable
{
    internal readonly Residual HookResidual;
    internal readonly Residual LineResidual;

    // An async session flows to every thread its continuations run on. Only one thread records into it at a time:
    // the owner, from its first Enter until it is back at depth 0. Other threads are not traced meanwhile.
    internal readonly bool Shared;
    private const int Closed = -1;
    private int _owner;

    // Hook overhead is kept in fixed point (1/1024 tick), like the residuals: a hook's uncounted cost is a fraction
    // of a tick (1 ns on Linux, 100 ns on Windows), and rounding it per hook adds up to milliseconds in hot loops.
    internal const int Shift = 10;
    private TraceNode _current;
    private int _depth;
    private long _overheadScaled;
    private long _overheadBytes;

    // Without IncludeProjectReferences, code from the solution's other projects is one external node: the frame of that node while
    // code inside it runs, else -1. Every hook is a no-op meanwhile, so that code runs at close to full speed.
    internal readonly bool IncludeProjectReferences;
    internal int SuppressFrame = -1;

    internal TraceSession(int iterations, bool measured, (Residual Hook, Residual Line) residual, bool shared = false, bool includeProjectReferences = true, int warmup = 0)
    {
        (HookResidual, LineResidual) = residual;
        Shared = shared;
        IncludeProjectReferences = includeProjectReferences;
        Iterations = iterations;
        Warmup = warmup;
        Measured = measured;
        Root = _current = new TraceNode("<root>", isExternal: false, parent: null);
    }

    public TraceNode Root { get; }
    public int Iterations { get; }

    /// <summary>Untraced runs of the method before this session started.</summary>
    public int Warmup { get; }
    internal bool Measured { get; }
    internal bool Suppressed => SuppressFrame >= 0;

    public void Dispose()
    {
        if (Tracer.Current == this)
        {
            Tracer.Current = null;
        }

        if (Shared)
        {
            Close();
        }

        Root.Ticks = 0;
        Root.Bytes = 0;
        foreach (var node in Root.Nodes)
        {
            Root.Ticks += node.Ticks;
            Root.Bytes += node.Bytes;
        }
    }

    internal bool IsOwner => Volatile.Read(ref _owner) == Environment.CurrentManagedThreadId;

    /// <summary>Makes the calling thread the owner of a shared session, so it may push at depth 0.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal bool TryAcquire()
    {
        var me = Environment.CurrentManagedThreadId;
        return Volatile.Read(ref _owner) == me || WaitForOwner(me);
    }

    /// <summary>Called by the owner when it is back at depth 0. A closed session stays closed.</summary>
    internal void Release() => Interlocked.CompareExchange(ref _owner, 0, Environment.CurrentManagedThreadId);

    private bool WaitForOwner(int me)
    {
        // Wait briefly: after an await, a continuation can start on another thread while the owner is still
        // returning up its stack. Longer than that, the work really runs in parallel and is not traced.
        // SpinWait backs off to yielding, so waiting threads do not slow the owner's measurements by much.
        var deadline = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 1000;
        var spin = new SpinWait();
        while (true)
        {
            var owner = Interlocked.CompareExchange(ref _owner, me, 0);
            if (owner == 0)
            {
                return true;
            }

            if (owner == Closed || Stopwatch.GetTimestamp() > deadline)
            {
                return false;
            }

            spin.SpinOnce();
        }
    }

    private void Close()
    {
        // Work left running after the root finished (fire-and-forget) must not change the tree while it is reported.
        var deadline = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 10;
        var spin = new SpinWait();
        while (Interlocked.CompareExchange(ref _owner, Closed, 0) is not (0 or Closed) && Stopwatch.GetTimestamp() < deadline)
        {
            spin.SpinOnce();
        }

        Volatile.Write(ref _owner, Closed);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal int Push(string name, bool external, long residual, int line = 0, string? sourceFile = null)
    {
        var t0 = Stopwatch.GetTimestamp();
        var b0 = GC.GetAllocatedBytesForCurrentThread();
        var frame = _depth;
        Open(_current.GetOrAddChild(name, external, line, sourceFile), t0, b0, residual);
        return frame;
    }

    /// <summary>
    /// Moves from the line running in the method at <paramref name="depth"/> - 1 to <paramref name="line"/>.
    /// The same as PopTo then Push, with one clock reading instead of two.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal void SwitchLine(int depth, int line)
    {
        var t0 = Stopwatch.GetTimestamp();
        var b0 = GC.GetAllocatedBytesForCurrentThread();
        var method = Close(depth, t0, b0, LineResidual.Exit);
        Open(method.GetOrAddChild("", external: false, line, sourceFile: null), t0, b0, LineResidual.Enter);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Open(TraceNode node, long t0, long b0, long residual)
    {
        // A node seen for the first time was just allocated by the tracer; anything else allocates nothing.
        var b1 = node.Calls == 0 ? GC.GetAllocatedBytesForCurrentThread() : b0;
        node.Calls++;
        _current = node;
        _depth++;

        var t1 = Stopwatch.GetTimestamp();
        var overheadBytes = _overheadBytes += b1 - b0;
        var overhead = _overheadScaled += ((t1 - t0) << Shift) + residual;

        node.StartBytes = b1 - overheadBytes;
        node.StartTicks = t1 - (overhead >> Shift);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal void PopTo(int depth, long residual)
    {
        var t = Stopwatch.GetTimestamp();
        _current = Close(depth, t, GC.GetAllocatedBytesForCurrentThread(), residual);
        _overheadScaled += (Stopwatch.GetTimestamp() - t) << Shift;
    }

    /// <summary>
    /// Closes the nodes above <paramref name="depth"/> and returns the node left on top. The caller stores it in
    /// _current (or opens a child of it), so the field is written once rather than once per closed node.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private TraceNode Close(int depth, long t, long b, long residual)
    {
        // Charged once: every node popped here (and every ancestor) contains the same hook call.
        var ticks = t - ((_overheadScaled += residual) >> Shift);
        var bytes = b - _overheadBytes;
        var node = _current;
        var current = _depth;
        while (current > depth)
        {
            node.Ticks += ticks - node.StartTicks;
            node.Bytes += bytes - node.StartBytes;
            node = node.Parent!;
            current--;
        }

        _depth = current;

        // Popping the external node that stands in for an untraced project reference ends the suppression, also on unwinding.
        if (SuppressFrame >= current)
        {
            SuppressFrame = -1;
        }

        return node;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal void PopExternal()
    {
        if (_current.IsExternal)
        {
            PopTo(_depth - 1, HookResidual.Exit);
        }
    }

    internal static (Residual Hook, Residual Line) Calibrate()
    {
        var previous = Tracer.Current;
        try
        {
            return (Measure(lines: false), Measure(lines: true));
        }
        finally
        {
            Tracer.Current = previous;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static Residual Measure(bool lines)
    {
        const int Count = 1000;
        var session = Tracer.Current = new TraceSession(1, measured: false, residual: default);
        var frame = lines ? TraceHooks.Enter("calibrate", null) : 0;
        var parentNode = session._current;
        long bestParent = long.MaxValue, bestSelf = long.MaxValue;
        for (var batch = 0; batch < 20; batch++)
        {
            var self0 = ChildTicks(parentNode);
            var overhead0 = session._overheadScaled;
            var t0 = Stopwatch.GetTimestamp();
            for (var i = 0; i < Count; i++)
            {
                if (lines)
                {
                    // Two lines in turn, as code moves from line to line: that is the lookup path real code takes.
                    TraceHooks.Line(frame, 1 + (i & 1));
                }
                else
                {
                    TraceHooks.Exit(TraceHooks.Enter("calibrate", null));
                }
            }

            // Without residuals, the overhead is whole ticks.
            var parent = Stopwatch.GetTimestamp() - t0 - ((session._overheadScaled - overhead0) >> Shift);
            session.PopTo(frame + 1, 0);
            bestParent = Math.Min(bestParent, parent);
            bestSelf = Math.Min(bestSelf, ChildTicks(parentNode) - self0);
        }

        // Fixed point, like _overheadScaled: per-hook costs are fractions of a tick.
        var exit = Math.Max(0, (bestSelf << Shift) / Count);
        return new Residual(Math.Max(0, (bestParent << Shift) / Count - exit), exit);
    }

    private static long ChildTicks(TraceNode node)
    {
        long ticks = 0;
        foreach (var child in node.Nodes)
        {
            ticks += child.Ticks;
        }

        return ticks;
    }
}
