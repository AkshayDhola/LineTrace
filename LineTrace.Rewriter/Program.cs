using dnlib.DotNet;
using dnlib.DotNet.Writer;
using System.Runtime.InteropServices;
using LineTrace.Rewriter;
using LineTrace.Rewriter.Emit;
using LineTrace.Rewriter.Helpers;

// Usage: LineTrace.Rewriter <LineTrace.dll> <assembly.dll>[=lines][,deep] ...
// Patches each assembly in place. Calls between the listed assemblies are traced as methods, not as external calls.
//   lines  add per-line hooks
//   deep   a referenced project: traced inside only by [LineTrace(Deep = true)] cases, else one external call
const string Usage = "Usage: LineTrace.Rewriter <LineTrace.dll> <assembly.dll>[=lines][,deep] ...";
if (args.Length < 2)
{
    await Console.Error.WriteLineAsync(Usage);
    return 2;
}

var targets = new List<(string Path, bool Lines, bool Deep)>();
foreach (var arg in args.Skip(1))
{
    // Split at the last '=' only when what follows is a list of known options, so paths may contain '='.
    var split = arg.LastIndexOf('=');
    var options = split < 0 ? Array.Empty<string>() : arg[(split + 1)..].Split(',');
    if (split < 0 || !options.All(o => o is "lines" or "deep"))
    {
        targets.Add((Path.GetFullPath(arg), false, false));
        continue;
    }

    targets.Add((Path.GetFullPath(arg[..split]), options.Contains("lines"), options.Contains("deep")));
}

var userAssemblies = new HashSet<string>(targets.Select(t => Path.GetFileNameWithoutExtension(t.Path)));
using var lineTrace = ModuleDefMD.Load(args[0]);
var hooksType = lineTrace.Find("LineTrace.Trace.TraceHooks", isReflectionName: false)
    ?? throw new RewriteException($"{args[0]} has no LineTrace.Trace.TraceHooks.");

try
{
    foreach (var (path, lines, deep) in targets)
    {
        // Load from memory so the file can be overwritten; the PDB is read from beside it for line numbers.
        // The resolver finds referenced types in the assembly's folder. The PDB writer needs it for enum local constants.
        // The runtime folder covers framework enums of netstandard libraries (netstandard.dll is not in the app folder).
        var resolver = new AssemblyResolver();
        resolver.PreSearchPaths.Add(Path.GetDirectoryName(path)!);
        resolver.PostSearchPaths.Add(RuntimeEnvironment.GetRuntimeDirectory());
        var context = new ModuleContext(resolver, new CachingResolver(resolver));
        var module = ModuleDefMD.Load(await File.ReadAllBytesAsync(path), new ModuleCreationOptions(context) { TryToLoadPdbFromDisk = false });
        var pdb = Path.ChangeExtension(path, ".pdb");
        if (File.Exists(pdb))
        {
            module.LoadPdb(await File.ReadAllBytesAsync(pdb));
        }

        if (module.Find(ModuleRewriter.Marker, isReflectionName: false) is not null)
        {
            Console.WriteLine($"LineTrace: {Path.GetFileName(path)} already patched.");
            continue;
        }

        new ModuleRewriter(module, new Hooks(module, hooksType), lines, deep, userAssemblies).Run();

        // Both files were read into memory, so they can be overwritten in place.
        module.Write(path, new ModuleWriterOptions(module) { WritePdb = module.PdbState is not null, PdbFileName = pdb });

        var mode = (lines, deep) switch { (true, true) => " (lines, deep)", (true, false) => " (lines)", (false, true) => " (deep)", _ => "" };
        Console.WriteLine($"LineTrace: patched {Path.GetFileName(path)}{mode}.");
    }
}
catch (RewriteException e)
{
    await Console.Error.WriteLineAsync($"error LT0001: {e.Message}");
    return 1;
}

return 0;
