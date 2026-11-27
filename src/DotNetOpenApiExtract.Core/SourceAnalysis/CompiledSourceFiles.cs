using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace DotNetOpenApiExtract.Core.SourceAnalysis;

/// <summary>
/// The source files under a source root that were compiled into an assembly, read from the
/// <c>Document</c> table of its portable PDB (next to the assembly or embedded in it).
/// </summary>
/// <remarks>
/// A file under the source root that is not a document of the PDB is not in the assembly: a copy such
/// as <c>Program.Old.cs</c>, a file excluded with <c>&lt;Compile Remove&gt;</c>, a file added after the
/// build. Reading it would describe code the assembly does not contain.
/// <para>
/// The PDB names documents by the paths of the build: absolute paths of another machine, or paths
/// rewritten by <c>PathMap</c> (<c>/_/…</c> in deterministic CI builds). They are matched to the source
/// root by their tail: a document <c>D</c> matches the file at relative path <c>R</c> when <c>D</c> is
/// <c>P + R</c> for some prefix <c>P</c>, the build-side location of the source root. The prefix shared
/// by the most files is taken, so a file that matches only under another prefix (a project of the same
/// name elsewhere in the tree) is not counted in; a tie is decided by the checksums of the content, or
/// left undecided.
/// </para>
/// </remarks>
internal static class CompiledSourceFiles
{
    private static readonly Guid Sha1 = new("ff1816ec-aa5e-4d10-87f7-6f4963833460");
    private static readonly Guid Sha256 = new("8829d00f-11b8-4213-878b-770e8597ac16");

    private static readonly Guid EmbeddedSource = new("0e8a571b-6926-466e-b4ad-8ab04611f5fe");
    private static readonly Guid CompilationOptions = new("b5feec05-8cd0-4a83-96da-466284bb4bd8");

    /// <summary>
    /// The files compiled into <paramref name="assemblyPath"/> among <paramref name="candidates"/> (files
    /// under <paramref name="sourceRoot"/>), as its PDB names them.
    /// </summary>
    /// <remarks>
    /// Several prefixes can explain the same number of files: a document <c>…/Api/Program.cs</c> matches
    /// both <c>Api/Program.cs</c> and a <c>Program.cs</c> at the root. The checksums the PDB records
    /// decide between them — the prefix whose files have the content that was compiled. When they do not
    /// decide, the result is <see cref="CompiledSourceLookup.Ambiguous"/>: any choice could be a copy the
    /// assembly does not contain.
    /// </remarks>
    public static CompiledSourceLookup Find(string assemblyPath, string sourceRoot, IEnumerable<string> candidates)
    {
        var pdb = TryReadPdb(assemblyPath);
        if (pdb == null || pdb.Documents.Count == 0)
            return CompiledSourceLookup.Unavailable;

        var match = Match(pdb.Documents, sourceRoot, candidates);
        if (match.AmbiguousFiles is { } ambiguous)
            return CompiledSourceLookup.Ambiguous(ambiguous);
        if (match.Files is not { } found)
            return CompiledSourceLookup.Unavailable;

        var changed = found
            .Where(f => HasCompiledContent(f.Full, f.Document) == false)
            .Select(f => f.Full)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        return CompiledSourceLookup.Found(found.Select(f => f.Full).Distinct(StringComparer.Ordinal).ToList(), changed);
    }

    /// <summary>
    /// Matches the <paramref name="documents"/> of a PDB to <paramref name="candidates"/>, files under
    /// <paramref name="sourceRoot"/>: the prefix shared by the most files wins, a tie is decided by the
    /// checksums of the content or left ambiguous. See <see cref="Find"/>.
    /// </summary>
    internal static PdbMatch Match(IReadOnlyList<PdbDocument> documents, string sourceRoot, IEnumerable<string> candidates)
    {
        // Relative path (with '/') → full path of each candidate, grouped by file name for the matching.
        var byFileName = candidates
            .Select(full => (Full: full, Relative: Path.GetRelativePath(sourceRoot, full).Replace('\\', '/')))
            .ToLookup(f => FileName(f.Relative), StringComparer.Ordinal);

        // Each match of a document to a candidate votes for the prefix it implies.
        var matchesByPrefix = new Dictionary<string, List<(string Full, PdbDocument Document)>>(StringComparer.Ordinal);
        foreach (var document in documents)
        {
            foreach (var (full, relative) in byFileName[FileName(document.Name)])
            {
                if (!document.Name.EndsWith(relative, StringComparison.Ordinal))
                    continue;
                var prefix = document.Name[..^relative.Length];
                if (prefix.Length > 0 && !prefix.EndsWith('/'))
                    continue;
                if (!matchesByPrefix.TryGetValue(prefix, out var files))
                    matchesByPrefix[prefix] = files = [];
                files.Add((full, document));
            }
        }

        if (matchesByPrefix.Count == 0)
            return PdbMatch.None;

        var most = matchesByPrefix.Values.Max(f => f.Count);
        var tied = matchesByPrefix.Where(p => p.Value.Count == most).ToList();
        if (tied.Count > 1)
        {
            var scored = tied.Select(p => (Pair: p, Same: p.Value.Count(f => HasCompiledContent(f.Full, f.Document) == true))).ToList();
            var best = scored.Max(s => s.Same);
            tied = scored.Where(s => s.Same == best).Select(s => s.Pair).ToList();
        }

        if (tied.Count > 1)
            return new PdbMatch(null, null, tied.SelectMany(p => p.Value).Select(f => f.Full).Distinct(StringComparer.Ordinal).ToList());

        return new PdbMatch(tied[0].Key, tied[0].Value, null);
    }

    /// <summary>
    /// Whether the content of <paramref name="path"/> has the checksum the PDB records for
    /// <paramref name="document"/>; <see langword="null"/> when that cannot be told (no checksum or an
    /// algorithm other than SHA-1 / SHA-256), <see langword="false"/> also when the file cannot be read.
    /// </summary>
    internal static bool? HasCompiledContent(string path, PdbDocument document)
    {
        if (document.Hash.Length == 0 || (document.HashAlgorithm != Sha256 && document.HashAlgorithm != Sha1))
            return null;
        try
        {
            var content = File.ReadAllBytes(path);
            var hash = document.HashAlgorithm == Sha256
                ? System.Security.Cryptography.SHA256.HashData(content)
                : System.Security.Cryptography.SHA1.HashData(content);
            return hash.AsSpan().SequenceEqual(document.Hash);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// The <c>.cs</c> documents of the portable PDB of <paramref name="assemblyPath"/>, with <c>/</c>
    /// separators, and its Compilation Options record; <see langword="null"/> when there is no readable
    /// portable PDB.
    /// </summary>
    internal static PdbContents? TryReadPdb(string assemblyPath)
    {
        try
        {
            using var peStream = File.OpenRead(assemblyPath);
            using var peReader = new PEReader(peStream);
            if (!peReader.TryOpenAssociatedPortablePdb(
                    assemblyPath,
                    path => File.Exists(path) ? File.OpenRead(path) : null,
                    out var provider,
                    out _)
                || provider == null)
                return null;

            using (provider)
            {
                var reader = provider.GetMetadataReader();
                var documents = new List<PdbDocument>();
                foreach (var handle in reader.Documents)
                {
                    var document = reader.GetDocument(handle);
                    var name = reader.GetString(document.Name).Replace('\\', '/');
                    if (!name.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                        continue;
                    documents.Add(new PdbDocument(
                        name,
                        document.HashAlgorithm.IsNil ? Guid.Empty : reader.GetGuid(document.HashAlgorithm),
                        document.Hash.IsNil ? [] : reader.GetBlobBytes(document.Hash),
                        HasCustomDebugInformation(reader, handle, EmbeddedSource)));
                }

                return new PdbContents(documents, ReadCompilationOptions(reader));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or BadImageFormatException or InvalidOperationException)
        {
            // A Windows (non-portable) PDB, a damaged file: no list of compiled files.
            return null;
        }
    }

    private static bool HasCustomDebugInformation(MetadataReader reader, EntityHandle parent, Guid kind)
    {
        foreach (var handle in reader.GetCustomDebugInformation(parent))
        {
            var information = reader.GetCustomDebugInformation(handle);
            if (!information.Kind.IsNil && reader.GetGuid(information.Kind) == kind)
                return true;
        }
        return false;
    }

    /// <summary>
    /// The key/value pairs of the Compilation Options record of the module: a blob of null-terminated
    /// UTF-8 strings, key and value in turn. <see cref="CompilationOptionsRecord.Absent"/> when the PDB has
    /// no such record, <see cref="CompilationOptionsRecord.Damaged"/> when the blob does not split into pairs.
    /// </summary>
    private static CompilationOptionsRecord ReadCompilationOptions(MetadataReader reader)
    {
        foreach (var handle in reader.GetCustomDebugInformation(EntityHandle.ModuleDefinition))
        {
            var information = reader.GetCustomDebugInformation(handle);
            if (information.Kind.IsNil || reader.GetGuid(information.Kind) != CompilationOptions)
                continue;
            if (information.Value.IsNil)
                return CompilationOptionsRecord.Damaged;

            var bytes = reader.GetBlobBytes(information.Value);
            if (bytes.Length == 0)
                return new CompilationOptionsRecord(new Dictionary<string, string>(StringComparer.Ordinal));
            if (bytes[^1] != 0)
                return CompilationOptionsRecord.Damaged;

            string[] parts;
            try
            {
                parts = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true)
                    .GetString(bytes, 0, bytes.Length - 1)
                    .Split('\0');
            }
            catch (ArgumentException)
            {
                return CompilationOptionsRecord.Damaged;
            }

            if (parts.Length % 2 != 0)
                return CompilationOptionsRecord.Damaged;
            var options = new Dictionary<string, string>(StringComparer.Ordinal);
            for (var i = 0; i < parts.Length; i += 2)
            {
                if (!options.TryAdd(parts[i], parts[i + 1]))
                    return CompilationOptionsRecord.Damaged;
            }
            return new CompilationOptionsRecord(options);
        }

        return CompilationOptionsRecord.Absent;
    }

    internal static string FileName(string path) => path[(path.LastIndexOf('/') + 1)..];
}

/// <summary>A <c>.cs</c> document of a portable PDB.</summary>
/// <param name="Name">The document path with <c>/</c> separators, as the build named it.</param>
/// <param name="HashAlgorithm">The checksum algorithm, <see cref="Guid.Empty"/> when there is none.</param>
/// <param name="Hash">The checksum of the compiled content; empty when there is none.</param>
/// <param name="HasEmbeddedSource">Whether the PDB embeds the compiled text of the document.</param>
internal sealed record PdbDocument(string Name, Guid HashAlgorithm, byte[] Hash, bool HasEmbeddedSource);

/// <summary>What a portable PDB records about the compilation of its assembly.</summary>
/// <param name="Documents">The <c>.cs</c> documents.</param>
/// <param name="CompilationOptions">The Compilation Options record of the module.</param>
internal sealed record PdbContents(IReadOnlyList<PdbDocument> Documents, CompilationOptionsRecord CompilationOptions);

/// <summary>
/// The Compilation Options record of a portable PDB (custom debug information
/// <c>{B5FEEC05-8CD0-4A83-96DA-466284BB4BD8}</c> on the module).
/// </summary>
/// <param name="Options">The key/value pairs; <see langword="null"/> when the record is absent or damaged.</param>
/// <param name="IsDamaged">Whether a record is present but cannot be read.</param>
internal sealed record CompilationOptionsRecord(IReadOnlyDictionary<string, string>? Options, bool IsDamaged = false)
{
    /// <summary>The PDB has no Compilation Options record.</summary>
    public static CompilationOptionsRecord Absent { get; } = new(null);

    /// <summary>The PDB has a Compilation Options record that does not read as key/value pairs.</summary>
    public static CompilationOptionsRecord Damaged { get; } = new(null, IsDamaged: true);
}

/// <summary>
/// How the documents of a PDB match the files under a source root: the winning prefix and its matches,
/// the files of equally good matches, or no match.
/// </summary>
/// <param name="Prefix">The build-side location of the source root, when one prefix wins.</param>
/// <param name="Files">The files matched under <paramref name="Prefix"/> with their documents.</param>
/// <param name="AmbiguousFiles">The files of all equally good matches when the PDB does not decide.</param>
internal sealed record PdbMatch(
    string? Prefix,
    IReadOnlyList<(string Full, PdbDocument Document)>? Files,
    IReadOnlyList<string>? AmbiguousFiles)
{
    /// <summary>No document of the PDB matches a file under the source root.</summary>
    public static PdbMatch None { get; } = new(null, null, null);
}

/// <summary>What the PDB of an assembly says about the source files under a source root.</summary>
internal sealed class CompiledSourceLookup
{
    private CompiledSourceLookup(IReadOnlyList<string>? files, IReadOnlyList<string>? ambiguousFiles, IReadOnlyList<string> changedFiles) =>
        (Files, AmbiguousFiles, ChangedFiles) = (files, ambiguousFiles, changedFiles);

    /// <summary>No portable PDB, or none of its documents is under the source root.</summary>
    public static CompiledSourceLookup Unavailable { get; } = new(null, null, []);

    /// <summary>
    /// The files compiled into the assembly; <paramref name="changedFiles"/> are those of them whose content
    /// no longer has the checksum the PDB records.
    /// </summary>
    public static CompiledSourceLookup Found(IReadOnlyList<string> files, IReadOnlyList<string> changedFiles) =>
        new(files, null, changedFiles);

    /// <summary>The PDB matches several sets of files equally well; <paramref name="files"/> are all of them.</summary>
    public static CompiledSourceLookup Ambiguous(IReadOnlyList<string> files) => new(null, files, []);

    /// <summary>Full paths of the compiled files when they are known.</summary>
    public IReadOnlyList<string>? Files { get; }

    /// <summary>
    /// Full paths of the compiled files changed since the build: their content differs from the checksum
    /// the PDB records. Empty when no difference is known.
    /// </summary>
    public IReadOnlyList<string> ChangedFiles { get; }

    /// <summary>Full paths of the files of the equally good matches when the PDB does not decide.</summary>
    public IReadOnlyList<string>? AmbiguousFiles { get; }
}
