using dnlib.DotNet;
using dnlib.DotNet.Emit;
using LineTrace.Rewriter.Emit;
using LineTrace.Rewriter.Helpers;

namespace LineTrace.Rewriter;

// A referenced project is entered through EnterProjectReference, so a session without IncludeProjectReferences sees
// it as one external call.
internal sealed class ModuleRewriter(ModuleDef module, Hooks hooks, bool lines, bool projectReference, HashSet<string> userAssemblies)
{
    public const string Marker = "<LineTracePatched>";

    public void Run()
    {
        foreach (var type in new List<TypeDef>(module.GetTypes()))
        {
            var isStateMachine = IsAsyncStateMachine(type);
            foreach (var method in new List<MethodDef>(type.Methods))
            {
                if (!method.HasBody || Has(method, Code.Jmp) || IsTrivialAccessor(method) || (projectReference && IsSmall(method)))
                {
                    continue;
                }

                // Skip the compiler-generated async state machine mover methods themselves;
                // the original async method will be wrapped instead.
                if (isStateMachine && method.Name.String.StartsWith("<"))
                {
                    continue;
                }

                if (method.CustomAttributes.Find("LineTrace.LineTraceAttribute") is { } attribute)
                {
                    RootWrapper.Wrap(method, attribute, this, hooks);
                }
                else if (!IsAsyncStateMachineMethod(method))
                {
                    Instrument(method, NodeNameHelper.Of(method));
                }
            }
        }

        module.Types.Add(new TypeDefUser("", Marker, module.CorLibTypes.Object.TypeDefOrRef)
        {
            Attributes = TypeAttributes.NotPublic | TypeAttributes.Abstract | TypeAttributes.Sealed,
        });
    }

    public void Instrument(MethodDef method, string displayName)
    {
        new MethodRewriter(method, displayName, hooks, projectReference, lines, userAssemblies).Run();
    }

    /// <summary>
    /// A small method without a loop: a forwarder, constructor or helper that may run millions of times. In a
    /// referenced project it is left as is, so the JIT can still inline it; its time counts in its caller.
    /// </summary>
    private static bool IsSmall(MethodDef method)
    {
        const int MaxSize = 32; // IL bytes
        var instructions = method.Body.Instructions;
        var size = 0;
        for (var i = 0; i < instructions.Count; i++)
        {
            var instruction = instructions[i];
            size += instruction.GetSize();
            var loops = instruction.Operand switch
            {
                Instruction target => instructions.IndexOf(target) <= i,
                Instruction[] targets => Array.Exists(targets, t => instructions.IndexOf(t) <= i),
                _ => false,
            };
            if (size > MaxSize || loops)
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsAsyncStateMachine(TypeDef type)
    {
        foreach (var implemented in type.Interfaces)
        {
            if (implemented.Interface.FullName == "System.Runtime.CompilerServices.IAsyncStateMachine")
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsAsyncStateMachineMethod(MethodDef method)
    {
        return method.CustomAttributes.Find("System.Runtime.CompilerServices.AsyncStateMachineAttribute") is not null;
    }

    private static bool Has(MethodDef method, Code code)
    {
        foreach (var instruction in method.Body.Instructions)
        {
            if (instruction.OpCode.Code == code)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsTrivialAccessor(MethodDef method)
    {
        if (!method.IsGetter && !method.IsSetter)
        {
            return false;
        }

        foreach (var instruction in method.Body.Instructions)
        {
            if (instruction.OpCode.Code is Code.Call or Code.Callvirt or Code.Newobj or Code.Newarr or Code.Box)
            {
                return false;
            }
        }

        return true;
    }
}
