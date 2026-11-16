namespace LineTrace.Trace;

/// <summary>Calibrated hook cost not seen by the hook's own clock readings, in 1/1024 tick (TraceSession.Shift).</summary>
internal readonly record struct Residual(long Enter, long Exit);
