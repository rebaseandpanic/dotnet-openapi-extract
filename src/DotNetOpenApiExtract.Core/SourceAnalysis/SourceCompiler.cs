using DotNetOpenApiExtract.Core.Loading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace DotNetOpenApiExtract.Core.SourceAnalysis;

/// <summary>
/// Creates a Roslyn <see cref="CSharpCompilation"/> of the <c>.cs</c> source files of a project.
/// </summary>
/// <remarks>
/// Two modes:
/// <list type="bullet">
/// <item><description>The public <see cref="Compile(string)"/> and <see cref="Compile(string, IEnumerable{string})"/>
/// compile every eligible file under a source root, or the given files, without full framework references —
/// only the core library (<c>System.Private.CoreLib</c>) and the <c>System.Runtime</c> facade, so that
/// primitive types resolve and in-project <c>const string</c> members fold. They serve syntax-level
/// analysis and literal / constant extraction, not a complete semantic build.</description></item>
/// <item><description>The internal form used by extraction compiles the files of the assembly's build
/// record with the build's preprocessor symbols and language version, against the assemblies the
/// reflection reader resolved for the target (without the target itself), as a console application when
/// the target has an entry point; its result carries the binding status of the configuration
/// inputs.</description></item>
/// </list>
/// </remarks>
public static class SourceCompiler
{
    /// <summary>
    /// Directories (relative, case-insensitive) that are excluded from source scanning
    /// to avoid picking up generated code from <c>bin/</c> and <c>obj/</c> outputs.
    /// </summary>
    private static readonly HashSet<string> ExcludedDirectoryNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin",
        "obj",
        "node_modules",
        ".git",
    };

    /// <summary>
    /// Compiles all eligible <c>.cs</c> files under <paramref name="sourceRoot"/> into
    /// a <see cref="SourceCompilationResult"/>.
    /// </summary>
    /// <param name="sourceRoot">
    /// The root directory of the project (the folder that contains the <c>.csproj</c>).
    /// </param>
    /// <returns>
    /// A <see cref="SourceCompilationResult"/> containing the compilation and its syntax trees.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="sourceRoot"/> is null, empty, or does not exist on disk.
    /// </exception>
    public static SourceCompilationResult Compile(string sourceRoot)
    {
        if (string.IsNullOrWhiteSpace(sourceRoot))
            throw new ArgumentException("sourceRoot must not be null or empty.", nameof(sourceRoot));
        if (!Directory.Exists(sourceRoot))
            throw new ArgumentException($"Source root directory does not exist: {sourceRoot}", nameof(sourceRoot));

        return Compile(sourceRoot, EnumerateCsFiles(sourceRoot));
    }

    /// <summary>
    /// Compiles <paramref name="files"/>, files under <paramref name="sourceRoot"/>, into a
    /// <see cref="SourceCompilationResult"/>: the files of the project that were compiled into the
    /// assembly, when they are known.
    /// </summary>
    /// <param name="sourceRoot">The root directory of the project.</param>
    /// <param name="files">Full paths of the <c>.cs</c> files to compile.</param>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="sourceRoot"/> is null, empty, or does not exist on disk.
    /// </exception>
    public static SourceCompilationResult Compile(string sourceRoot, IEnumerable<string> files)
    {
        if (string.IsNullOrWhiteSpace(sourceRoot))
            throw new ArgumentException("sourceRoot must not be null or empty.", nameof(sourceRoot));
        if (!Directory.Exists(sourceRoot))
            throw new ArgumentException($"Source root directory does not exist: {sourceRoot}", nameof(sourceRoot));
        ArgumentNullException.ThrowIfNull(files);

        var csFiles = files;

        var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
        var syntaxTrees = csFiles
            .Select(file =>
            {
                var source = File.ReadAllText(file);
                return CSharpSyntaxTree.ParseText(source, parseOptions, path: file);
            })
            .ToList();

        // Minimal MetadataReferences: core library + System.Runtime for basic type resolution.
        // We deliberately don't reference ASP.NET Core assemblies — this compilation
        // is for syntax analysis only.
        var references = BuildMinimalReferences();

        var compilation = CSharpCompilation.Create(
            assemblyName: Path.GetFileName(sourceRoot),
            syntaxTrees: syntaxTrees,
            references: references,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable));

        return new SourceCompilationResult(sourceRoot, compilation, syntaxTrees);
    }

    /// <summary>
    /// Compiles the files of <paramref name="record"/> as the build of the target assembly compiled them:
    /// parsed with the build's preprocessor symbols and language version, referencing the assemblies of
    /// <paramref name="resolution"/> without the target assembly itself (with the target in the
    /// references, calls of project methods would be ambiguous, CS0121). An assembly with an entry point
    /// is compiled as a console application, so top-level statements give no CS8805.
    /// </summary>
    /// <remarks>
    /// Unknown symbols compile with an empty set, unknown language version with the latest one, as the
    /// public forms do. A resolved reference that cannot be read is left out and named in the binding
    /// status. Only when no compilation can be created with the resolved references are the files compiled
    /// against the core library alone, as by the public forms, and the binding status says so.
    /// </remarks>
    /// <param name="sourceRoot">The root directory of the project.</param>
    /// <param name="record">The build record giving the files and the parse options.</param>
    /// <param name="resolution">The assemblies the reflection reader resolved for the target.</param>
    /// <param name="hasEntryPoint">Whether the target assembly has an entry point.</param>
    internal static SourceCompilationResult Compile(
        string sourceRoot,
        BuildRecord record,
        AssemblyResolution resolution,
        bool hasEntryPoint)
    {
        if (string.IsNullOrWhiteSpace(sourceRoot))
            throw new ArgumentException("sourceRoot must not be null or empty.", nameof(sourceRoot));
        if (!Directory.Exists(sourceRoot))
            throw new ArgumentException($"Source root directory does not exist: {sourceRoot}", nameof(sourceRoot));
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(resolution);

        var parseOptions = new CSharpParseOptions(
            record.LanguageVersion ?? LanguageVersion.Latest,
            preprocessorSymbols: record.PreprocessorSymbols ?? []);
        // A source file that cannot be read is left out on its own: the other files and the state the
        // build record established stay.
        var syntaxTrees = new List<SyntaxTree>();
        foreach (var file in record.Files)
        {
            string text;
            try
            {
                text = File.ReadAllText(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            syntaxTrees.Add(CSharpSyntaxTree.ParseText(text, parseOptions, path: file));
        }
        var options = new CSharpCompilationOptions(
            hasEntryPoint ? OutputKind.ConsoleApplication : OutputKind.DynamicallyLinkedLibrary,
            nullableContextOptions: NullableContextOptions.Enable);

        // A resolved reference that can no longer be read (removed or locked since the resolution) is left
        // out on its own and recorded as a binding input; the other references stay.
        var references = new List<MetadataReference>();
        var unreadReferences = new List<string>();
        foreach (var assembly in resolution.Assemblies)
        {
            if (string.Equals(assembly.Path, resolution.TargetPath, StringComparison.OrdinalIgnoreCase))
                continue;
            try
            {
                references.Add(MetadataReference.CreateFromFile(assembly.Path));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException)
            {
                unreadReferences.Add(assembly.Name.Name ?? Path.GetFileNameWithoutExtension(assembly.Path));
            }
        }

        // The core-library-only references are the fallback only when no compilation can be created
        // with the resolved ones.
        CSharpCompilation compilation;
        var fullCompilationBuilt = true;
        try
        {
            compilation = CSharpCompilation.Create(Path.GetFileName(sourceRoot), syntaxTrees, references, options);
        }
        catch (ArgumentException)
        {
            fullCompilationBuilt = false;
            compilation = CSharpCompilation.Create(Path.GetFileName(sourceRoot), syntaxTrees, BuildMinimalReferences(), options);
        }

        var binding = BindingStatus.Of(resolution, record, unreadReferences, fullCompilationBuilt, compilation);
        return new SourceCompilationResult(sourceRoot, compilation, syntaxTrees, binding);
    }

    /// <summary>
    /// Enumerates all <c>.cs</c> files under <paramref name="sourceRoot"/>,
    /// excluding directories listed in <see cref="ExcludedDirectoryNames"/>. The candidates of the source
    /// compilation: files and directories are visited in ordinal order of their names, so the same tree
    /// gives the same sequence whatever order the file system lists it in.
    /// </summary>
    internal static IEnumerable<string> EnumerateCsFiles(string sourceRoot)
    {
        return EnumerateFilesExcluding(sourceRoot);
    }

    private static IEnumerable<string> EnumerateFilesExcluding(string directory)
    {
        // Yield .cs files directly in this directory
        foreach (var file in Directory.EnumerateFiles(directory, "*.cs").Order(StringComparer.Ordinal))
            yield return file;

        // Recurse into subdirectories, skipping excluded ones
        foreach (var subDir in Directory.EnumerateDirectories(directory).Order(StringComparer.Ordinal))
        {
            var dirName = Path.GetFileName(subDir);
            if (ExcludedDirectoryNames.Contains(dirName))
                continue;

            foreach (var file in EnumerateFilesExcluding(subDir))
                yield return file;
        }
    }

    /// <summary>
    /// Builds a minimal set of <see cref="MetadataReference"/>s needed to resolve
    /// primitive types: the core library of the current runtime plus the
    /// <c>System.Runtime</c> / <c>mscorlib</c> / <c>netstandard</c> facades.
    /// </summary>
    private static IReadOnlyList<MetadataReference> BuildMinimalReferences()
    {
        var coreLibPath = typeof(object).Assembly.Location;
        var runtimeDir = Path.GetDirectoryName(coreLibPath)!;

        var references = new List<MetadataReference>
        {
            // System.Private.CoreLib — the assembly that actually defines System.Object,
            // System.String, etc. In the runtime directory System.Runtime.dll is only a
            // facade that type-forwards these types here; without this reference the
            // compilation has no core library, `string` does not bind, and
            // SemanticModel.GetConstantValue cannot fold in-project `const string` members.
            MetadataReference.CreateFromFile(coreLibPath),
        };

        // System.Runtime — the facade that source-level type names resolve through.
        TryAddReference(references, runtimeDir, "System.Runtime.dll");
        // mscorlib / netstandard for older project styles
        TryAddReference(references, runtimeDir, "mscorlib.dll");
        TryAddReference(references, runtimeDir, "netstandard.dll");

        return references;
    }

    private static void TryAddReference(List<MetadataReference> references, string dir, string fileName)
    {
        var path = Path.Combine(dir, fileName);
        if (File.Exists(path))
            references.Add(MetadataReference.CreateFromFile(path));
    }
}
