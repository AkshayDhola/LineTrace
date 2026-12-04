using dnlib.DotNet;
using dnlib.DotNet.Emit;
using LineTrace.Rewriter.Emit;
using LineTrace.Rewriter.Helpers;

namespace LineTrace.Rewriter;

internal static class RootWrapper
{
    private enum Result { Void, Task, ValueTask }

    public static void Wrap(MethodDef method, CustomAttribute attribute, ModuleRewriter rewriter, Hooks hooks)
    {
        var name = NodeNameHelper.Of(method);
        if (method.HasGenericParameters || method.DeclaringType.HasGenericParameters)
        {
            throw new RewriteException($"{name}: [LineTrace] does not support generic methods or types.");
        }

        var count = attribute.GetProperty("Iterations")?.Argument.Value is int value ? value : 1;
        var warmup = attribute.GetProperty("Warmup")?.Argument.Value is int warmupValue ? warmupValue : 0;
        var includeProjectReferences = attribute.GetProperty("IncludeProjectReferences")?.Argument.Value is true;
        if (count < 1)
        {
            throw new RewriteException($"{name}: [LineTrace] Iterations must be at least 1.");
        }

        if (warmup < 0)
        {
            throw new RewriteException($"{name}: [LineTrace] Warmup cannot be negative.");
        }

        // An init-style modreq would hide the real return type, so remove modifiers first.
        var returnType = method.MethodSig.RetType.RemoveModifiers();
        var result = Classify(returnType)
            ?? throw new RewriteException($"{name}: [LineTrace] supports only void, Task, Task<T>, and ValueTask return types.");
        var isAsync = method.CustomAttributes.Find("System.Runtime.CompilerServices.AsyncStateMachineAttribute") is not null;
        if (isAsync && result == Result.Void)
        {
            throw new RewriteException($"{name}: async void [LineTrace] methods are not supported; return Task instead.");
        }

        var traced = new MethodDefUser(
            method.Name + "$traced",
            method.MethodSig.Clone(),
            method.ImplAttributes,
            MethodAttributes.Private | MethodAttributes.HideBySig | (method.IsStatic ? MethodAttributes.Static : 0));
        method.DeclaringType.Methods.Add(traced);
        traced.Body = method.Body;

        // An async method's body only starts its state machine. Its MoveNext is instrumented on its own, under the
        // same name, so instrumenting the stub too would show the method twice.
        if (!isAsync)
        {
            rewriter.Instrument(traced, name);
        }

        var module = method.Module;
        var body = method.Body = new CilBody();
        var startRoot = result == Result.Void ? hooks.StartRoot : hooks.StartRootAsync;
        var stopRoot = result == Result.Void ? hooks.StopRoot : hooks.StopRootAsync;
        var session = new Local(startRoot.MethodSig.RetType, "$session");
        var i = new Local(module.CorLibTypes.Int32, "$i");
        body.Variables.Add(session);
        body.Variables.Add(i);

        Local? task = null, awaiter = null, valueTask = null;
        TypeRef? taskType = null, awaiterType = null;
        if (result != Result.Void)
        {
            var scope = ScopeOf(returnType, module);
            taskType = new TypeRefUser(module, "System.Threading.Tasks", "Task", scope);
            awaiterType = new TypeRefUser(module, "System.Runtime.CompilerServices", "TaskAwaiter", scope);
            awaiter = new Local(new ValueTypeSig(awaiterType), "$awaiter");
            task = new Local(result == Result.Task ? returnType : new ClassSig(taskType), "$task");
            body.Variables.Add(awaiter);
            body.Variables.Add(task);
            if (result == Result.ValueTask)
            {
                valueTask = new Local(returnType, "$valueTask");
                body.Variables.Add(valueTask);
            }
        }

        var il = body.Instructions;

        // Warm-up runs go before the session starts: every hook is a no-op without one, so they are not recorded.
        if (warmup > 0)
        {
            Loop(warmup);
        }

        var finallyStart = Instruction.Create(OpCodes.Ldloc, session);
        var after = Instruction.Create(OpCodes.Nop);

        il.Add(Instruction.Create(OpCodes.Ldc_I4, count));
        il.Add(Instruction.Create(OpCodes.Ldc_I4, warmup));
        il.Add(Instruction.Create(includeProjectReferences ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0));
        il.Add(Instruction.Create(OpCodes.Call, startRoot));
        il.Add(Instruction.Create(OpCodes.Stloc, session));
        var tryStart = Loop(count);
        il.Add(Instruction.Create(OpCodes.Leave, after));
        il.Add(finallyStart);
        il.Add(Instruction.Create(OpCodes.Call, stopRoot));
        il.Add(Instruction.Create(OpCodes.Endfinally));
        il.Add(after);
        body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Finally)
        {
            TryStart = tryStart,
            TryEnd = finallyStart,
            HandlerStart = finallyStart,
            HandlerEnd = after,
        });

        // Return the last iteration's task, which has already completed.
        if (result == Result.Task)
        {
            il.Add(Instruction.Create(OpCodes.Ldloc, task));
        }
        else if (result == Result.ValueTask)
        {
            il.Add(Instruction.Create(OpCodes.Ldloc, task));
            il.Add(Instruction.Create(OpCodes.Newobj, new MemberRefUser(module, ".ctor",
                MethodSig.CreateInstance(module.CorLibTypes.Void, new ClassSig(taskType)), returnType.ToTypeDefOrRef())));
        }

        il.Add(Instruction.Create(OpCodes.Ret));

        body.OptimizeBranches();
        body.OptimizeMacros();

        // for ($i = 0; $i < iterations; $i++) run the original body once. Returns the loop's first instruction.
        Instruction Loop(int iterations)
        {
            var start = Instruction.Create(OpCodes.Ldc_I4_0);
            var loop = Instruction.Create(OpCodes.Nop);
            var condition = Instruction.Create(OpCodes.Ldloc, i);
            il.Add(start);
            il.Add(Instruction.Create(OpCodes.Stloc, i));
            il.Add(Instruction.Create(OpCodes.Br, condition));
            il.Add(loop);
            Run();
            il.Add(Instruction.Create(OpCodes.Ldloc, i));
            il.Add(Instruction.Create(OpCodes.Ldc_I4_1));
            il.Add(Instruction.Create(OpCodes.Add));
            il.Add(Instruction.Create(OpCodes.Stloc, i));
            il.Add(condition);
            il.Add(Instruction.Create(OpCodes.Ldc_I4, iterations));
            il.Add(Instruction.Create(OpCodes.Blt, loop));
            return start;
        }

        // Calls the original body. Each run finishes before the next starts and before the session stops: block on
        // the task with task.GetAwaiter().GetResult(), which rethrows the original exception rather than an
        // AggregateException.
        void Run()
        {
            foreach (var parameter in method.Parameters)
            {
                il.Add(Instruction.Create(OpCodes.Ldarg, parameter));
            }

            il.Add(Instruction.Create(OpCodes.Call, traced));
            if (result == Result.Void)
            {
                return;
            }

            if (result == Result.ValueTask)
            {
                il.Add(Instruction.Create(OpCodes.Stloc, valueTask!));
                il.Add(Instruction.Create(OpCodes.Ldloca, valueTask!));
                il.Add(Instruction.Create(OpCodes.Call, new MemberRefUser(module, "AsTask",
                    MethodSig.CreateInstance(new ClassSig(taskType)), returnType.ToTypeDefOrRef())));
            }

            il.Add(Instruction.Create(OpCodes.Stloc, task!));
            il.Add(Instruction.Create(OpCodes.Ldloc, task!));
            il.Add(Instruction.Create(OpCodes.Callvirt, new MemberRefUser(module, "GetAwaiter",
                MethodSig.CreateInstance(new ValueTypeSig(awaiterType)), taskType)));
            il.Add(Instruction.Create(OpCodes.Stloc, awaiter!));
            il.Add(Instruction.Create(OpCodes.Ldloca, awaiter!));
            il.Add(Instruction.Create(OpCodes.Call, new MemberRefUser(module, "GetResult",
                MethodSig.CreateInstance(module.CorLibTypes.Void), awaiterType)));
        }
    }

    private static Result? Classify(TypeSig type)
    {
        if (type.ElementType == ElementType.Void)
        {
            return Result.Void;
        }

        var generic = type as GenericInstSig;
        var definition = generic is null ? type.ToTypeDefOrRef() : generic.GenericType.TypeDefOrRef;
        if (definition?.Namespace != "System.Threading.Tasks")
        {
            return null;
        }

        return (definition.Name.String, generic is null) switch
        {
            ("Task", true) or ("Task`1", false) => Result.Task,
            ("ValueTask", true) => Result.ValueTask,
            _ => null,
        };
    }

    /// <summary>The assembly the method's own reference to Task/ValueTask points at; TaskAwaiter lives there too.</summary>
    private static IResolutionScope ScopeOf(TypeSig type, ModuleDef module)
    {
        var definition = type is GenericInstSig generic ? generic.GenericType.TypeDefOrRef : type.ToTypeDefOrRef();
        return (definition as TypeRef)?.ResolutionScope ?? module.CorLibTypes.AssemblyRef;
    }
}
