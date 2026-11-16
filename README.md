# LineTrace

Line-level profiler for .NET, like Callgrind. Mark a method, run it, and get an HTML report with the
time and allocations of every call and every source line.

## Quick start

```sh
dotnet new console -n LineDebugging
cd LineDebugging
dotnet add package LineTrace
```

Replace `Program.cs`:

```csharp
using LineTrace;

return LineTraceRunner.Run(typeof(Cases).Assembly, args);

public class Cases
{
    [LineTrace(Iterations = 1)]
    public void Sum()
    {
        long total = 0;
        for (int i = 0; i < 1_000_000; i++)
            total += i % 7;
    }
}
```

Run:

```sh
dotnet run -c Release
```

Open `LineTrace.Artifacts/LineDebugging-report.html`.

## Async methods

`[LineTrace]` also works on methods that return `Task`, `Task<T>`, or `ValueTask`:

```csharp
[LineTrace(Iterations = 3)]
public async Task Load()
{
    var text = await File.ReadAllTextAsync("input.txt");
    var words = text.Split(' ').Length;
}
```

- Each iteration finishes before the next one starts, because the patched method blocks until the task completes. Run it from a console app, as `LineTraceRunner` does. On a thread with a `SynchronizationContext`, such as a UI thread, it would deadlock.
- Time spent waiting at an `await` is not counted. The report shows only time spent running code.
- Code after an `await` is traced on whichever thread it resumes on. Each resume counts as another call of the method. A continuation that runs inline shows up under the call that completed it (for example `AsyncTaskMethodBuilder.SetResult`).
- Only one thread is traced at a time. Work that runs in parallel, such as `Task.WhenAll` over `Task.Run`, is traced on just one of its threads. Work still running after the method's task completes is not traced.

## Notes

- `[LineTrace]` methods must be non-generic, take no parameters, and return `void`, `Task`, `Task<T>`, or `ValueTask`. `async void` is not supported.
- There is no warm-up: all `Iterations` are averaged, so the first (cold) run with JIT and empty caches is included. Raise `Iterations` to see the warm cost dominate.
- `dotnet run -c Release -- Sum` runs only the cases whose name contains `Sum`.
- Calls into other libraries are timed as a whole and shown as `[external]`.
- A `void` method is traced only on the calling thread. Other threads it starts are not traced.
- Times are less reliable while other threads keep the CPU busy. In that case, compare calls and allocations rather than times.

## License

[MIT](LICENSE)
