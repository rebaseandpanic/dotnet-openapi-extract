using Microsoft.CodeAnalysis.CSharp;

namespace DotNetOpenApiExtract.Core.SourceAnalysis;

/// <summary>How the documents of the PDB of an assembly match the source files under a source root.</summary>
internal enum CompiledFilesState
{
    /// <summary>
    /// One set of files matches, and every <c>.cs</c> document the PDB names under it has a file: the
    /// compiled files are known.
    /// </summary>
    Confirmed,

    /// <summary>The assembly has no readable portable PDB, or the PDB names no <c>.cs</c> document.</summary>
    NoPdb,

    /// <summary>No document of the PDB matches a file under the source root.</summary>
    NoMatch,

    /// <summary>
    /// One set of files matches, but a <c>.cs</c> document the PDB names under it has no file under the
    /// source root.
    /// </summary>
    Partial,

    /// <summary>The PDB matches several sets of files equally well and their content does not decide.</summary>
    Ambiguous,
}

/// <summary>
/// What the build of the target assembly recorded about its sources, read from its portable PDB: which
/// files under the source root form the compilation, which of them changed after the build, and the
/// preprocessor symbols and language version the build compiled with.
/// </summary>
/// <remarks>
/// This is the one definition of the file set of the source compilation for each
/// <see cref="CompiledFilesState"/>:
/// <list type="table">
/// <item><term><see cref="CompiledFilesState.Confirmed"/></term><description>the files under the root that
/// matched documents of the PDB, plus the documents of the PDB under the build's <c>obj/</c> (generated
/// files such as <c>*.GlobalUsings.g.cs</c>) present on disk.</description></item>
/// <item><term><see cref="CompiledFilesState.NoPdb"/>, <see cref="CompiledFilesState.NoMatch"/>,
/// <see cref="CompiledFilesState.Partial"/></term><description>every source file under the root, as
/// <see cref="SourceCompiler.EnumerateCsFiles"/> lists them, without generated files.</description></item>
/// <item><term><see cref="CompiledFilesState.Ambiguous"/></term><description>every source file under the
/// root, as before; the configuration is not read from them.</description></item>
/// </list>
/// Independently of the state (except <see cref="CompiledFilesState.Ambiguous"/>), every file of the set
/// that has a document of the PDB whose checksum differs from its content is in
/// <see cref="ChangedFiles"/>.
/// <para>
/// A generated file is taken only as a document of this PDB, so the <c>obj/</c> output of another
/// configuration or target framework is never compiled. A document with embedded source, a document
/// outside the matched prefix and a document under <c>obj/</c> do not make the match
/// <see cref="CompiledFilesState.Partial"/>: a generated file absent on disk is reported in
/// <see cref="MissingGeneratedFiles"/> instead.
/// </para>
/// </remarks>
internal sealed class BuildRecord
{
    /// <summary>Key of the preprocessor symbols in the Compilation Options record, comma-separated.</summary>
    private const string DefineKey = "define";

    /// <summary>Key of the language version in the Compilation Options record.</summary>
    private const string LanguageVersionKey = "language-version";

    /// <summary>The build-side directory name of intermediate output.</summary>
    private const string IntermediateDirectoryName = "obj";

    private BuildRecord(
        CompiledFilesState state,
        IReadOnlyList<string> files,
        IReadOnlyList<string> changedFiles,
        IReadOnlyList<string> ambiguousFiles,
        IReadOnlyList<string> missingGeneratedFiles,
        IReadOnlyList<string> pdbMatchedFiles,
        IReadOnlyList<string>? preprocessorSymbols,
        LanguageVersion? languageVersion)
    {
        State = state;
        Files = files;
        ChangedFiles = changedFiles;
        AmbiguousFiles = ambiguousFiles;
        MissingGeneratedFiles = missingGeneratedFiles;
        PdbMatchedFiles = pdbMatchedFiles;
        PreprocessorSymbols = preprocessorSymbols;
        LanguageVersion = languageVersion;
    }

    /// <summary>How the PDB matches the files under the source root.</summary>
    public CompiledFilesState State { get; }

    /// <summary>Full paths of the files of the source compilation, by the table of <see cref="BuildRecord"/>, in ordinal order.</summary>
    public IReadOnlyList<string> Files { get; }

    /// <summary>
    /// Full paths of the files of <see cref="Files"/> whose content no longer has the checksum the PDB
    /// records, in ordinal order. Empty for <see cref="CompiledFilesState.Ambiguous"/>.
    /// </summary>
    public IReadOnlyList<string> ChangedFiles { get; }

    /// <summary>Full paths of the files of the equally good matches; empty unless <see cref="CompiledFilesState.Ambiguous"/>.</summary>
    public IReadOnlyList<string> AmbiguousFiles { get; }

    /// <summary>
    /// Paths, under the source root, of the documents of the PDB under <c>obj/</c> that are not on
    /// disk, in ordinal order; empty unless <see cref="CompiledFilesState.Confirmed"/>.
    /// </summary>
    public IReadOnlyList<string> MissingGeneratedFiles { get; }

    /// <summary>
    /// Full paths of the files under the root that matched documents of the PDB, in ordinal order; empty
    /// for <see cref="CompiledFilesState.NoPdb"/>, <see cref="CompiledFilesState.NoMatch"/> and
    /// <see cref="CompiledFilesState.Ambiguous"/>. In <see cref="CompiledFilesState.Partial"/> the file set
    /// is wider, but the entry point is still the file the PDB names.
    /// </summary>
    public IReadOnlyList<string> PdbMatchedFiles { get; }

    /// <summary>
    /// The preprocessor symbols of the build: the <c>define</c> key of a readable Compilation Options
    /// record; an empty list when the record has no such key (the compiler omits it for an empty set);
    /// <see langword="null"/> when there is no record or it is damaged — the symbols are unknown.
    /// </summary>
    public IReadOnlyList<string>? PreprocessorSymbols { get; }

    /// <summary>
    /// The language version of the build, from the <c>language-version</c> key of the Compilation Options
    /// record; <see langword="null"/> when the record does not name a version the compiler knows.
    /// </summary>
    public LanguageVersion? LanguageVersion { get; }

    /// <summary>Reads the build record of the assembly at <paramref name="assemblyPath"/> for the files under <paramref name="sourceRoot"/>.</summary>
    public static BuildRecord Read(string assemblyPath, string sourceRoot)
    {
        var all = SourceCompiler.EnumerateCsFiles(sourceRoot).ToList();
        var pdb = CompiledSourceFiles.TryReadPdb(assemblyPath);
        var (symbols, languageVersion) = ReadCompilationOptions(pdb?.CompilationOptions);

        if (pdb == null || pdb.Documents.Count == 0)
            return Unconfirmed(CompiledFilesState.NoPdb, all, [], symbols, languageVersion);

        var match = CompiledSourceFiles.Match(pdb.Documents, sourceRoot, all);
        if (match.AmbiguousFiles is { } ambiguous)
            return new BuildRecord(CompiledFilesState.Ambiguous, all, [], Ordered(ambiguous), [], [], symbols, languageVersion);
        if (match.Files is not { } matched || match.Prefix is not { } prefix)
            return Unconfirmed(CompiledFilesState.NoMatch, all, [], symbols, languageVersion);

        var matchedDocuments = new HashSet<object>(matched.Select(m => (object)m.Document), ReferenceEqualityComparer.Instance);
        var generated = new List<(string Full, PdbDocument Document)>();
        var missingGenerated = new List<string>();
        var partial = false;
        foreach (var document in pdb.Documents)
        {
            if (matchedDocuments.Contains(document))
                continue;
            if (!document.Name.StartsWith(prefix, StringComparison.Ordinal))
                continue;

            var relative = document.Name[prefix.Length..];
            if (IsUnderIntermediateDirectory(relative))
            {
                // The document name comes from the PDB: '..' segments or a rooted tail must not lead the
                // read outside the source root. Such a document is neither compiled nor missing.
                if (UnderRoot(sourceRoot, relative) is not { } full)
                    continue;
                if (File.Exists(full))
                    generated.Add((full, document));
                else
                    missingGenerated.Add(full);
                continue;
            }

            // A document whose text the PDB embeds (a source generator output) needs no file under the
            // root. A generated file under obj/ is handled above whether or not the PDB also embeds it
            // (EmbedAllSources): it is an input of the build on disk.
            if (document.HasEmbeddedSource)
                continue;

            partial = true;
        }

        if (partial)
            return Unconfirmed(CompiledFilesState.Partial, all, matched, symbols, languageVersion);

        var confirmed = matched.Concat(generated).ToList();
        return new BuildRecord(
            CompiledFilesState.Confirmed,
            Ordered(confirmed.Select(f => f.Full)),
            Changed(confirmed),
            [],
            Ordered(missingGenerated),
            Ordered(matched.Select(f => f.Full)),
            symbols,
            languageVersion);
    }

    /// <summary>
    /// A record whose file set is every source file under the root; <paramref name="matched"/> are the
    /// files with a document of the PDB, for the changed-file overlay.
    /// </summary>
    private static BuildRecord Unconfirmed(
        CompiledFilesState state,
        IReadOnlyList<string> all,
        IReadOnlyList<(string Full, PdbDocument Document)> matched,
        IReadOnlyList<string>? symbols,
        LanguageVersion? languageVersion) =>
        new(state, Ordered(all), Changed(matched), [], [], Ordered(matched.Select(f => f.Full)), symbols, languageVersion);

    private static IReadOnlyList<string> Changed(IEnumerable<(string Full, PdbDocument Document)> files) =>
        Ordered(files.Where(f => CompiledSourceFiles.HasCompiledContent(f.Full, f.Document) == false).Select(f => f.Full));

    private static IReadOnlyList<string> Ordered(IEnumerable<string> files) =>
        files.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

    /// <summary>
    /// The full path of <paramref name="relative"/> (a document path relative to the matched prefix)
    /// under <paramref name="sourceRoot"/>; <see langword="null"/> when it resolves outside the root.
    /// </summary>
    private static string? UnderRoot(string sourceRoot, string relative)
    {
        var root = Path.GetFullPath(sourceRoot);
        if (!Path.EndsInDirectorySeparator(root))
            root += Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return full.StartsWith(root, comparison) ? full : null;
    }

    /// <summary>
    /// Whether a document path relative to the matched prefix lies under an <c>obj/</c> directory at any
    /// depth: the prefix can be the directory above the project, and source enumeration skips <c>obj/</c>
    /// at any depth, so no file under the root can stand for such a document.
    /// </summary>
    private static bool IsUnderIntermediateDirectory(string relative)
    {
        var segments = relative.Split('/');
        for (var i = 0; i < segments.Length - 1; i++)
        {
            if (segments[i].Equals(IntermediateDirectoryName, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>
    /// The preprocessor symbols and the language version the Compilation Options record names. Symbols
    /// are <see langword="null"/> (unknown) when there is no PDB, no record or a damaged one.
    /// </summary>
    private static (IReadOnlyList<string>? Symbols, LanguageVersion? LanguageVersion) ReadCompilationOptions(CompilationOptionsRecord? record)
    {
        if (record?.Options is not { } options)
            return (null, null);

        IReadOnlyList<string> symbols = options.TryGetValue(DefineKey, out var define)
            ? define.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            : [];

        LanguageVersion? languageVersion = null;
        if (options.TryGetValue(LanguageVersionKey, out var version) && LanguageVersionFacts.TryParse(version, out var parsed))
            languageVersion = parsed;

        return (symbols, languageVersion);
    }
}
