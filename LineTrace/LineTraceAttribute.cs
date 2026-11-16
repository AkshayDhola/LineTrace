namespace LineTrace;

[AttributeUsage(AttributeTargets.Method)]
public sealed class LineTraceAttribute : Attribute
{
    public int Iterations { get; set; } = 1;

    /// <summary>
    /// Also trace inside the solution's other projects (ProjectReference), line by line. Off by default: calls into
    /// them are timed as one external call each. NuGet packages are never traced inside.
    /// </summary>
    public bool Deep { get; set; }
}
