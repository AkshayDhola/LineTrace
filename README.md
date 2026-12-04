# LineTrace

A line-level profiler for .NET. Mark a method, run it, and get an HTML report of the time and allocations of every
call and every source line.

## Example

```sh
dotnet add package LineTrace
```

```csharp
using LineTrace;

return LineTraceRunner.Run(typeof(WordCount).Assembly, args);

public class WordCount
{
    private readonly string _text = string.Join(' ', Enumerable.Repeat("the quick brown fox jumps over the lazy dog", 10_000));

    [LineTrace(Iterations = 10, Warmup = 1)]
    public void CountWords()
    {
        var counts = new Dictionary<string, int>();
        foreach (var word in _text.Split(' '))
        {
            counts[word] = counts.GetValueOrDefault(word) + 1;
        }
    }
}
```

```sh
dotnet run -c Release
```

The run prints a link to the report, which is written to the `LineTrace.Artifacts` folder next to the project.

## Features

- **Per line**: time and allocations for every method and every source line.
- **Async**: methods returning `Task`, `Task<T>`, or `ValueTask` are traced across `await`s.
- **Project references**: `IncludeProjectReferences = true` traces inside the projects you reference with `<ProjectReference>`.
- **Warm-up**: `Warmup = N` runs the method N times before tracing, so JIT and first-use costs stay out of the report.
- **Filter**: `dotnet run -c Release -- CountWords` runs only the methods whose name contains `CountWords`.

## License

[MIT](LICENSE)
