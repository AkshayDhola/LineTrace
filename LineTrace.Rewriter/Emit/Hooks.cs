using dnlib.DotNet;

namespace LineTrace.Rewriter.Emit;

internal sealed class Hooks
{
    public IMethod Enter { get; }
    public IMethod EnterProjectReference { get; }
    public IMethod Exit { get; }
    public IMethod Unwind { get; }
    public IMethod Line { get; }
    public IMethod EnterExternal { get; }
    public IMethod ExitExternal { get; }
    public IMethod StartRoot { get; }
    public IMethod StopRoot { get; }
    public IMethod StartRootAsync { get; }
    public IMethod StopRootAsync { get; }
    
    public Hooks(ModuleDef module, TypeDef hooks)
    {
        IMethod Import(string name) => module.Import(hooks.FindMethod(name) ?? throw new RewriteException($"TraceHooks.{name} not found."));
        Enter = Import("Enter");
        EnterProjectReference = Import("EnterProjectReference");
        Exit = Import("Exit");
        Unwind = Import("Unwind");
        Line = Import("Line");
        EnterExternal = Import("EnterExternal");
        ExitExternal = Import("ExitExternal");
        StartRoot = Import("StartRoot");
        StopRoot = Import("StopRoot");
        StartRootAsync = Import("StartRootAsync");
        StopRootAsync = Import("StopRootAsync");
    }
}