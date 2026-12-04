using dnlib.DotNet;
using dnlib.DotNet.Emit;
using LineTrace.Rewriter.Emit;
using LineTrace.Rewriter.Helpers;

namespace LineTrace.Rewriter;

// A method of a referenced project enters through EnterProjectReference, and its calls into other libraries are not
// wrapped: they count in its Self, which keeps runs that trace project references fast.
internal sealed class MethodRewriter(MethodDef method, string displayName, Hooks hooks, bool projectReference, bool lines, HashSet<string> userAssemblies)
{
    private const int HiddenLine = 0xFEEFEE;

    private readonly CilBody body = method.Body;
    private readonly IList<Instruction> il = method.Body.Instructions;
    private readonly Local frame = new(method.Module.CorLibTypes.Int32, "$frame");

    private string? sourceFile;

    public void Run()
    {
        body.SimplifyMacros(method.Parameters);
        body.SimplifyBranches();
        body.Variables.Add(frame);

        foreach (var instruction in il)
        {
            if (instruction.OpCode.Code == Code.Tailcall)
            {
                instruction.OpCode = OpCodes.Nop;
            }
        }

        if (lines)
        {
            AddLineHooks();
        }

        if (!projectReference)
        {
            WrapExternalCalls();
        }

        UnwindInCatch();
        WrapMethodBody();

        body.OptimizeBranches();
        body.OptimizeMacros();
    }

    // Both passes rebuild the list in one go: inserting in place costs O(n) per hook, which adds up on methods
    // with thousands of instructions. Hooks go in with Il.Hook (anchor trick), so jumps to an anchor run its hook.
    private void AddLineHooks()
    {
        var result = new List<Instruction>(il.Count * 4);
        var afterPrefix = false;
        foreach (var anchor in il)
        {
            var isPrefix = anchor.OpCode.OpCodeType == OpCodeType.Prefix;
            if (anchor.SequencePoint is { } sp && sp.StartLine != HiddenLine && !afterPrefix)
            {
                sourceFile ??= sp.Document.Url;
                Il.Hook(result, anchor,
                    Instruction.Create(OpCodes.Ldloc, frame),
                    Instruction.Create(OpCodes.Ldc_I4, sp.StartLine),
                    Instruction.Create(OpCodes.Call, hooks.Line));
            }
            else
            {
                result.Add(anchor);
            }

            afterPrefix = isPrefix;
        }

        Il.Replace(il, result);
    }

    private void WrapExternalCalls()
    {
        var result = new List<Instruction>(il.Count + il.Count / 2);
        for (var i = 0; i < il.Count; i++)
        {
            var instruction = il[i];
            var prefixed = instruction.OpCode.OpCodeType == OpCodeType.Prefix && i + 1 < il.Count;
            var call = prefixed ? il[i + 1] : instruction;
            if (call.OpCode.Code is not (Code.Call or Code.Callvirt or Code.Newobj)
                || call.Operand is not IMethod target
                || !IsExternal(target, call.OpCode.Code))
            {
                result.Add(instruction);
                continue;
            }

            // A prefix must stay right before its call, so the hook goes before the prefix.
            Il.Hook(result, instruction,
                Instruction.Create(OpCodes.Ldstr, NodeNameHelper.External(target, call.OpCode.Code)),
                Instruction.Create(OpCodes.Call, hooks.EnterExternal));
            if (prefixed)
            {
                result.Add(call);
                i++;
            }

            result.Add(Instruction.Create(OpCodes.Call, hooks.ExitExternal));
        }

        Il.Replace(il, result);
    }

    private bool IsExternal(IMethod target, Code code)
    {
        var name = target.Name.String;
        if ((code == Code.Call && name == ".ctor")
            || name.StartsWith("get_") || name.StartsWith("set_") || name.StartsWith("op_")
            || name.StartsWith("add_") || name.StartsWith("remove_"))
        {
            return false;
        }

        var type = target.DeclaringType;
        var assembly = type?.DefinitionAssembly?.Name.String;
        // Calls into LineTrace itself are our own hooks (inserted before this pass), not user code to measure.
        if (assembly is null or "LineTrace" || userAssemblies.Contains(assembly))
        {
            return false;
        }

        // JIT intrinsics: wrapping them breaks folding (typeof(T) == typeof(int), Unsafe.As) and records calls
        // that don't exist in the real code.
        var scope = type!.ScopeType?.FullName;
        return scope is not ("System.Runtime.CompilerServices.Unsafe"
                or "System.Runtime.CompilerServices.RuntimeHelpers"
                or "System.Runtime.InteropServices.MemoryMarshal")
            && !(scope == "System.Type" && name == "GetTypeFromHandle");
    }

    private void UnwindInCatch()
    {
        foreach (var handler in body.ExceptionHandlers)
        {
            if (handler.HandlerType is not (ExceptionHandlerType.Catch or ExceptionHandlerType.Filter))
            {
                continue;
            }

            Il.InsertBefore(il, handler.HandlerStart,
                Instruction.Create(OpCodes.Ldloc, frame),
                Instruction.Create(OpCodes.Call, hooks.Unwind));
        }
    }

    private void WrapMethodBody()
    {
        // An init accessor returns "void modreq(IsExternalInit)". Remove the modifiers, else it is not seen as void.
        var isVoid = method.MethodSig.RetType.RemoveModifiers().ElementType == ElementType.Void;
        var result = isVoid ? null : new Local(method.MethodSig.RetType, "$result");
        if (result is not null)
        {
            body.Variables.Add(result);
        }

        var end = isVoid ? Instruction.Create(OpCodes.Ret) : Instruction.Create(OpCodes.Ldloc, result);
        if (isVoid)
        {
            foreach (var ret in il)
            {
                if (ret.OpCode.Code == Code.Ret)
                {
                    ret.OpCode = OpCodes.Leave;
                    ret.Operand = end;
                }
            }
        }
        else
        {
            var rewritten = new List<Instruction>(il.Count + 8);
            foreach (var ret in il)
            {
                rewritten.Add(ret);
                if (ret.OpCode.Code == Code.Ret)
                {
                    ret.OpCode = OpCodes.Stloc;
                    ret.Operand = result;
                    rewritten.Add(Instruction.Create(OpCodes.Leave, end));
                }
            }

            Il.Replace(il, rewritten);
        }

        var tryStart = il[0];
        var finallyStart = Instruction.Create(OpCodes.Ldloc, frame);
        il.Add(finallyStart);
        il.Add(Instruction.Create(OpCodes.Call, hooks.Exit));
        il.Add(Instruction.Create(OpCodes.Endfinally));
        il.Add(end);
        if (!isVoid)
        {
            il.Add(Instruction.Create(OpCodes.Ret));
        }

        // Handlers that ran to the end of the method now end where our finally starts.
        foreach (var handler in body.ExceptionHandlers)
        {
            handler.TryEnd ??= finallyStart;
            handler.HandlerEnd ??= finallyStart;
        }

        body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Finally)
        {
            TryStart = tryStart,
            TryEnd = finallyStart,
            HandlerStart = finallyStart,
            HandlerEnd = end,
        });

        // Plain inserts, not the anchor trick: a loop back to the first instruction must not re-run Enter.
        il.Insert(0, Instruction.Create(OpCodes.Ldstr, displayName));
        il.Insert(1, sourceFile is null ? Instruction.Create(OpCodes.Ldnull) : Instruction.Create(OpCodes.Ldstr, sourceFile));
        il.Insert(2, Instruction.Create(OpCodes.Call, projectReference ? hooks.EnterProjectReference : hooks.Enter));
        il.Insert(3, Instruction.Create(OpCodes.Stloc, frame));
    }
}
