using dnlib.DotNet;

namespace LineTrace.Rewriter.Helpers;

/// <summary>
/// dnlib resolves the declaring type of every generic member reference while it reads method bodies, and each
/// lookup scans the target assembly's exported types (netstandard forwards almost all of them). Caching the
/// result per type reference name makes patching a large netstandard library several times faster.
/// </summary>
internal sealed class CachingResolver(IAssemblyResolver assemblyResolver) : IResolver
{
    private readonly Resolver inner = new(assemblyResolver);
    private readonly Dictionary<(string Name, string? Assembly, ModuleDef Source), TypeDef?> types = [];

    public TypeDef? Resolve(TypeRef typeRef, ModuleDef sourceModule)
    {
        if (typeRef is null)
        {
            return null;
        }

        var key = (typeRef.FullName, typeRef.DefinitionAssembly?.FullName, sourceModule);
        if (!types.TryGetValue(key, out var type))
        {
            types[key] = type = inner.Resolve(typeRef, sourceModule);
        }

        return type;
    }

    public IMemberForwarded? Resolve(MemberRef memberRef) => inner.Resolve(memberRef);
}
