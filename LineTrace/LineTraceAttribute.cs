namespace LineTrace;

[AttributeUsage(AttributeTargets.Method)]
public sealed class LineTraceAttribute : Attribute
{
    public int Iterations { get; set; } = 1;

    /// <summary>
    /// Runs of the method before tracing starts, not recorded. They take one-time costs out of the report: JIT
    /// compilation, type loading, static constructors, first-use caches. Default 0: the first traced run is cold.
    /// </summary>
    public int Warmup { get; set; }

    /// <summary>
    /// Also trace inside the projects referenced with ProjectReference, method by method. Off by default: a call into
    /// them is timed as one external call. NuGet packages are never traced inside.
    /// </summary>
    public bool IncludeProjectReferences { get; set; }
}
