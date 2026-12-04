using System.Reflection;
using LineTrace.Report;
using LineTrace.Trace;

namespace LineTrace;

public static class LineTraceRunner
{
    public static int Run(Assembly assembly, string[] args)
    {
        var cases = new List<MethodInfo>();
        foreach (var type in assembly.GetTypes())
        {
            foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                if (method.IsDefined(typeof(LineTraceAttribute)) && Matches($"{type.Name}.{method.Name}", args))
                {
                    cases.Add(method);
                }
            }
        }

        if (cases.Count == 0)
        {
            Console.Error.WriteLine($"No [LineTrace] method in {assembly.GetName().Name} matches '{string.Join(" ", args)}'.");
            return 1;
        }

        var sessions = new List<TraceSession>();
        var failed = false;
        foreach (var method in cases)
        {
            try
            {
                if (method.GetParameters().Length > 0)
                {
                    throw new NotSupportedException("methods with parameters are not supported.");
                }

                Tracer.LastSession = null;
                var instance = method.IsStatic ? null : Activator.CreateInstance(method.DeclaringType!);
                try
                {
                    var result = method.Invoke(instance, null);

                    // A patched async case runs every iteration to completion before it returns; waiting here only
                    // matters when the assembly was not patched.
                    switch (result)
                    {
                        case Task task:
                            task.GetAwaiter().GetResult();
                            break;
                        case ValueTask valueTask:
                            valueTask.GetAwaiter().GetResult();
                            break;
                    }
                }
                finally
                {
                    // Each case gets its own instance; release what it holds (connections, files, ...) before the next.
                    Dispose(instance);
                }

                sessions.Add(Tracer.LastSession
                    ?? throw new InvalidOperationException("nothing was recorded. Is the assembly patched (LineTrace package referenced, LineTraceEnabled not false)?"));
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"{method.DeclaringType!.Name}.{method.Name}: {(e as TargetInvocationException)?.InnerException ?? e}");
                failed = true;
            }
        }

        if (sessions.Count > 0)
        {
            var title = assembly.GetName().Name!;
            var path = Path.Combine(ArtifactsDirectory(assembly), $"{title}-report.html");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            HtmlReport.Write(path, title, sessions);
            Console.WriteLine($"Report: {new Uri(path).AbsoluteUri}");
        }

        return failed ? 1 : 0;
    }

    private static void Dispose(object? instance)
    {
        switch (instance)
        {
            case IAsyncDisposable asyncDisposable:
                asyncDisposable.DisposeAsync().AsTask().GetAwaiter().GetResult();
                break;
            case IDisposable disposable:
                disposable.Dispose();
                break;
        }
    }

    /// <summary>
    /// <c>LineTrace.Artifacts</c> next to the project, so the report lands in the same place whatever the working
    /// directory: IDEs such as Rider and Visual Studio run from the output folder (<c>bin/Debug/net10.0</c>), which they
    /// hide. The build records the project folder in the assembly; without it, the working directory is used.
    /// </summary>
    private static string ArtifactsDirectory(Assembly assembly)
    {
        foreach (var metadata in assembly.GetCustomAttributes<AssemblyMetadataAttribute>())
        {
            if (metadata.Key == "LineTrace.ProjectDirectory" && Directory.Exists(metadata.Value))
            {
                return Path.Combine(metadata.Value, "LineTrace.Artifacts");
            }
        }

        return Path.GetFullPath("LineTrace.Artifacts");
    }

    private static bool Matches(string name, string[] filters)
    {
        if (filters.Length == 0)
        {
            return true;
        }

        foreach (var filter in filters)
        {
            if (name.Contains(filter, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
