using System.Reflection;

namespace DotNetOpenApiExtract.Core.Loading;

/// <summary>
/// Resolves assembly references of a <see cref="MetadataLoadContext"/> against the files of one
/// <see cref="AssemblyResolution"/> by the assembly names their metadata declares, not by file name: the
/// file that won an identity in the resolution is the one reflection loads, whatever it is called.
/// </summary>
/// <remarks>
/// Among the files with the requested simple name, those with the requested public key token are
/// preferred, the highest version first; without such a file, the first file of the name in resolution
/// order is taken.
/// </remarks>
internal sealed class ResolvedAssemblyResolver : MetadataAssemblyResolver
{
    private readonly ILookup<string, ResolvedAssembly> _byName;

    public ResolvedAssemblyResolver(AssemblyResolution resolution) =>
        _byName = resolution.Assemblies
            .Where(a => a.Name.Name != null)
            .ToLookup(a => a.Name.Name!, StringComparer.OrdinalIgnoreCase);

    public override Assembly? Resolve(MetadataLoadContext context, AssemblyName assemblyName)
    {
        if (assemblyName.Name == null) return null;
        var candidates = _byName[assemblyName.Name].ToList();
        if (candidates.Count == 0) return null;

        var token = assemblyName.GetPublicKeyToken() ?? [];
        var winner = candidates
            .Where(c => (c.Name.GetPublicKeyToken() ?? []).AsSpan().SequenceEqual(token))
            .OrderByDescending(c => c.Name.Version)
            .FirstOrDefault()
            ?? candidates[0];
        return context.LoadFromAssemblyPath(winner.Path);
    }
}
