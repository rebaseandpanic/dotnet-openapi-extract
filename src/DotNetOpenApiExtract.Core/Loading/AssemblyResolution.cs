using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;

namespace DotNetOpenApiExtract.Core.Loading;

/// <summary>
/// The one set of assemblies an extraction reads: the reflection reader loads types from it, and the
/// source compilation takes the same set without the target assembly as its references. Resolving the
/// set once keeps both readers on the same file when two files share an assembly identity.
/// </summary>
/// <remarks>
/// Files are taken in a fixed order — the target assembly, the rest of its directory by ordinal file
/// name, the runtime directory, then the ASP.NET Core shared framework — and the first file of each
/// identity wins, so an application's copy of an assembly beats the shared framework's one regardless
/// of the order the file system lists files in. Two versions of one assembly have different identities
/// and both stay. A file that is not a metadata assembly (a native library) or cannot be read is
/// skipped.
/// </remarks>
internal sealed class AssemblyResolution
{
    /// <summary>
    /// Simple names of the assemblies the configuration types live in. When the target assembly
    /// references one of them and no readable file of it is resolved, configuration calls cannot bind.
    /// Other assemblies are not inputs: a missing one fails only where its types are actually used.
    /// </summary>
    internal static readonly IReadOnlyList<string> ConfigurationAssemblyNames =
    [
        "Swashbuckle.AspNetCore.SwaggerGen",
        "Microsoft.AspNetCore.OpenApi",
        "Microsoft.OpenApi",
    ];

    /// <summary>The name a missing ASP.NET Core shared framework is reported under.</summary>
    internal const string AspNetCoreSharedFrameworkName = "Microsoft.AspNetCore.App";

    private AssemblyResolution(
        string targetPath,
        string runtimeDirectory,
        string? aspNetCoreDirectory,
        IReadOnlyList<ResolvedAssembly> assemblies,
        IReadOnlyList<ResolutionInput> missingInputs)
    {
        Assemblies = assemblies;
        var paths = assemblies.Select(a => a.Path).ToList();
        TargetPath = targetPath;
        RuntimeDirectory = runtimeDirectory;
        AspNetCoreDirectory = aspNetCoreDirectory;
        Paths = paths;
        ReferencePaths = paths.Where(p => !string.Equals(p, targetPath, StringComparison.OrdinalIgnoreCase)).ToList();
        MissingInputs = missingInputs;
    }

    /// <summary>Full path of the target assembly.</summary>
    public string TargetPath { get; }

    /// <summary>The runtime directory of the tool the files of the shared runtime come from.</summary>
    public string RuntimeDirectory { get; }

    /// <summary>The ASP.NET Core shared framework directory, or <see langword="null"/> when there is none.</summary>
    public string? AspNetCoreDirectory { get; }

    /// <summary>
    /// The resolved files, one per assembly identity, in resolution order; the target assembly is
    /// the first one.
    /// </summary>
    public IReadOnlyList<string> Paths { get; }

    /// <summary>
    /// The resolved files with their assembly names, in resolution order: what the reflection reader
    /// resolves a reference by name against, so a file whose name differs from its assembly is found.
    /// </summary>
    public IReadOnlyList<ResolvedAssembly> Assemblies { get; }

    /// <summary>The resolved files without the target assembly: the references of the source compilation.</summary>
    public IReadOnlyList<string> ReferencePaths { get; }

    /// <summary>
    /// Inputs the configuration types need that are not resolved, in a fixed order: the shared
    /// framework first, then the configuration assemblies in the order of
    /// <see cref="ConfigurationAssemblyNames"/>. Empty when every input is present.
    /// </summary>
    public IReadOnlyList<ResolutionInput> MissingInputs { get; }

    /// <summary>Resolves the assemblies for the target assembly at <paramref name="assemblyPath"/>.</summary>
    /// <param name="assemblyPath">Path of the target assembly; made absolute.</param>
    public static AssemblyResolution Resolve(string assemblyPath)
    {
        var targetPath = Path.GetFullPath(assemblyPath);
        var assemblyDir = Path.GetDirectoryName(targetPath)!;
        var runtimeDir = RuntimeEnvironment.GetRuntimeDirectory();
        var aspNetCoreDir = FindAspNetCoreDirectory(runtimeDir);

        var candidates = new List<string> { targetPath };
        candidates.AddRange(SortedDlls(assemblyDir));
        candidates.AddRange(SortedDlls(runtimeDir));
        if (aspNetCoreDir != null)
            candidates.AddRange(SortedDlls(aspNetCoreDir));

        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var identities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var resolvedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unreadableNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var assemblies = new List<ResolvedAssembly>();
        foreach (var path in candidates)
        {
            if (!seenPaths.Add(path)) continue;
            try
            {
                var name = AssemblyName.GetAssemblyName(path);
                if (identities.Add(name.FullName))
                {
                    assemblies.Add(new ResolvedAssembly(path, name));
                    if (name.Name is { } simpleName)
                        resolvedNames.Add(simpleName);
                }
            }
            catch (BadImageFormatException)
            {
                // A native dependency is not a metadata assembly. A damaged file of a managed one reads
                // the same way, so the file name still counts as an unreadable input below.
                unreadableNames.Add(Path.GetFileNameWithoutExtension(path));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A file that cannot be read (removed, locked, no permission) is skipped like a native
                // one: a dependency the application actually uses still fails where it is resolved.
                unreadableNames.Add(Path.GetFileNameWithoutExtension(path));
            }
        }

        var missing = new List<ResolutionInput>();
        if (aspNetCoreDir == null)
            missing.Add(new ResolutionInput(AspNetCoreSharedFrameworkName, ResolutionInputProblem.Missing));

        var referenced = ReadReferencedNames(targetPath);
        foreach (var name in ConfigurationAssemblyNames)
        {
            if (!referenced.Contains(name) || resolvedNames.Contains(name)) continue;
            missing.Add(new ResolutionInput(
                name,
                unreadableNames.Contains(name) ? ResolutionInputProblem.Unreadable : ResolutionInputProblem.Missing));
        }

        return new AssemblyResolution(targetPath, runtimeDir, aspNetCoreDir, assemblies, missing);
    }

    /// <summary>The DLL files of <paramref name="directory"/>, ordered by ordinal file name.</summary>
    private static string[] SortedDlls(string directory)
    {
        var files = Directory.GetFiles(directory, "*.dll");
        Array.Sort(files, StringComparer.Ordinal);
        return files;
    }

    /// <summary>
    /// Simple names in the assembly reference table of the target assembly. Empty when the file
    /// cannot be read as an assembly: loading it then fails on its own.
    /// </summary>
    private static HashSet<string> ReadReferencedNames(string targetPath)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var stream = File.OpenRead(targetPath);
            using var pe = new PEReader(stream);
            if (!pe.HasMetadata) return names;
            var reader = pe.GetMetadataReader();
            foreach (var handle in reader.AssemblyReferences)
                names.Add(reader.GetString(reader.GetAssemblyReference(handle).Name));
        }
        catch (Exception ex) when (ex is BadImageFormatException or InvalidOperationException
                                       or IOException or UnauthorizedAccessException)
        {
            names.Clear();
        }
        return names;
    }

    /// <summary>
    /// The ASP.NET Core shared framework directory beside <paramref name="runtimeDir"/>: the same version
    /// when it is installed, otherwise the highest one; <see langword="null"/> when there is none.
    /// </summary>
    private static string? FindAspNetCoreDirectory(string runtimeDir)
    {
        // runtimeDir is like: /usr/share/dotnet/shared/Microsoft.NETCore.App/10.0.0/
        // We want:            /usr/share/dotnet/shared/Microsoft.AspNetCore.App/10.0.0/
        var dirInfo = new DirectoryInfo(runtimeDir);
        if (dirInfo.Parent?.Parent == null) return null;

        var sharedDir = dirInfo.Parent.Parent.FullName; // /usr/share/dotnet/shared/
        var version = dirInfo.Name; // 10.0.0

        var aspNetDir = Path.Combine(sharedDir, AspNetCoreSharedFrameworkName, version);
        if (Directory.Exists(aspNetDir)) return aspNetDir;

        // Try to find closest version
        var aspNetBase = Path.Combine(sharedDir, AspNetCoreSharedFrameworkName);
        if (!Directory.Exists(aspNetBase)) return null;

        return Directory.GetDirectories(aspNetBase)
            .OrderByDescending(d => Version.TryParse(Path.GetFileName(d), out var v) ? v : new Version(0, 0))
            .FirstOrDefault();
    }
}

/// <summary>A resolved assembly file and the assembly name its metadata declares.</summary>
/// <param name="Path">Full path of the file.</param>
/// <param name="Name">The assembly name read from the file.</param>
internal sealed record ResolvedAssembly(string Path, AssemblyName Name);

/// <summary>An input of configuration binding that is not resolved.</summary>
/// <param name="Name">Simple assembly name, or the shared framework name.</param>
/// <param name="Problem">Whether the input is absent or present but unreadable.</param>
internal sealed record ResolutionInput(string Name, ResolutionInputProblem Problem);

/// <summary>Why an input of configuration binding is not resolved.</summary>
internal enum ResolutionInputProblem
{
    /// <summary>No file of the input is present.</summary>
    Missing,

    /// <summary>A file of the input is present but cannot be read as an assembly.</summary>
    Unreadable,
}
