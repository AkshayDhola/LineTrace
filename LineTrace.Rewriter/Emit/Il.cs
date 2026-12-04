using dnlib.DotNet.Emit;

namespace LineTrace.Rewriter.Emit;

internal static class Il
{
    public static Instruction InsertBefore(IList<Instruction> il, Instruction anchor, params Instruction[] hook)
    {
        var moved = Move(anchor, hook[0]);
        var index = il.IndexOf(anchor);
        for (var i = 1; i < hook.Length; i++)
        {
            il.Insert(index + i, hook[i]);
        }

        il.Insert(index + hook.Length, moved);

        return moved;
    }

    /// <summary>
    /// Appends <paramref name="hook"/> and then <paramref name="anchor"/>'s own instruction to <paramref name="result"/>.
    /// The anchor object becomes the hook's first instruction, so branches, handlers and the sequence point that
    /// pointed at it now start with the hook. Returns the moved original instruction.
    /// </summary>
    public static Instruction Hook(List<Instruction> result, Instruction anchor, params Instruction[] hook)
    {
        var moved = Move(anchor, hook[0]);
        result.Add(anchor);
        for (var i = 1; i < hook.Length; i++)
        {
            result.Add(hook[i]);
        }

        result.Add(moved);
        return moved;
    }

    public static void Replace(IList<Instruction> il, List<Instruction> instructions)
    {
        il.Clear();
        foreach (var instruction in instructions)
        {
            il.Add(instruction);
        }
    }

    private static Instruction Move(Instruction anchor, Instruction first)
    {
        var moved = new Instruction(anchor.OpCode, anchor.Operand);
        anchor.OpCode = first.OpCode;
        anchor.Operand = first.Operand;
        return moved;
    }
}
