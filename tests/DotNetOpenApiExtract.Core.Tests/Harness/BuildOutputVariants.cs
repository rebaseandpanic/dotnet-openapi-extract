using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using DotNetOpenApiExtract.Core.Tests.SourceAnalysis;

namespace DotNetOpenApiExtract.Core.Tests.Harness;

/// <summary>
/// Variants of a fixture's build artifacts for tests of the extraction inputs: a copy of its build output
/// with the PDB removed, truncated or rewritten, a DLL removed or made unreadable, and a copy of its
/// project directory without <c>obj/</c>. These prepare the inputs of an extraction; they do not change
/// the tool.
/// </summary>
internal static class BuildOutputVariants
{
    /// <summary>The kind of the Compilation Options record of a portable PDB.</summary>
    private static readonly Guid CompilationOptionsKind = new("b5feec05-8cd0-4a83-96da-466284bb4bd8");

    /// <summary>A copy of the build output directory of <paramref name="assemblyPath"/>; changed through its methods.</summary>
    public static BuildOutput CopyOf(string assemblyPath) => new(assemblyPath);

    /// <summary>
    /// The project directory of a fixture whose build output holds <paramref name="assemblyPath"/>
    /// (<c>&lt;project&gt;/bin/&lt;configuration&gt;/&lt;tfm&gt;/</c>).
    /// </summary>
    public static string ProjectDirectory(string assemblyPath) =>
        Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(assemblyPath)!)!)!)!;

    /// <summary>
    /// A copy of the project directory of <paramref name="assemblyPath"/> without <c>bin/</c> and, unless
    /// <paramref name="withObj"/>, without <c>obj/</c>: a source root the PDB's generated documents are not
    /// present under.
    /// </summary>
    public static TempDirectory SourceRootCopy(string assemblyPath, bool withObj = false)
    {
        var root = new TempDirectory();
        CopyDirectory(ProjectDirectory(assemblyPath), root.Path, withObj);
        return root;
    }

    private static void CopyDirectory(string source, string target, bool withObj)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.GetFiles(source))
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
        foreach (var directory in Directory.GetDirectories(source))
        {
            var name = Path.GetFileName(directory);
            if (name.Equals("bin", StringComparison.OrdinalIgnoreCase)
                || (!withObj && name.Equals("obj", StringComparison.OrdinalIgnoreCase)))
                continue;
            CopyDirectory(directory, Path.Combine(target, name), withObj);
        }
    }

    /// <summary>A copy of a fixture's build output directory, deleted on dispose.</summary>
    internal sealed class BuildOutput : IDisposable
    {
        private readonly TempDirectory _directory = new();

        public BuildOutput(string assemblyPath)
        {
            foreach (var file in Directory.GetFiles(Path.GetDirectoryName(assemblyPath)!))
                File.Copy(file, Path.Combine(_directory.Path, Path.GetFileName(file)));
            AssemblyPath = Path.Combine(_directory.Path, Path.GetFileName(assemblyPath));
        }

        /// <summary>The copied target assembly.</summary>
        public string AssemblyPath { get; }

        /// <summary>The copied PDB of the target assembly.</summary>
        public string PdbPath => Path.ChangeExtension(AssemblyPath, ".pdb");

        /// <summary>Removes the PDB: the compiled files and the preprocessor symbols are unknown.</summary>
        public BuildOutput WithoutPdb()
        {
            File.Delete(PdbPath);
            return this;
        }

        /// <summary>Removes <paramref name="fileName"/> from the output directory.</summary>
        public BuildOutput WithoutFile(string fileName)
        {
            File.Delete(Path.Combine(_directory.Path, fileName));
            return this;
        }

        /// <summary>Renames <paramref name="fileName"/> in the output directory to <paramref name="newName"/>.</summary>
        public BuildOutput WithRenamedFile(string fileName, string newName)
        {
            File.Move(Path.Combine(_directory.Path, fileName), Path.Combine(_directory.Path, newName));
            return this;
        }

        /// <summary>Leaves <paramref name="fileName"/> in place but takes every permission off it.</summary>
        public BuildOutput WithUnreadableFile(string fileName)
        {
            File.SetUnixFileMode(Path.Combine(_directory.Path, fileName), UnixFileMode.None);
            return this;
        }

        /// <summary>Cuts the PDB to its first half: a damaged file no reader opens.</summary>
        public BuildOutput WithTruncatedPdb()
        {
            var bytes = File.ReadAllBytes(PdbPath);
            File.WriteAllBytes(PdbPath, bytes[..(bytes.Length / 2)]);
            return this;
        }

        /// <summary>Rewrites the PDB with the same documents and identity and no Compilation Options record.</summary>
        public BuildOutput WithPdbWithoutCompilationOptions()
        {
            RewritePdb(compilationOptions: CompilationOptions.None, extraDocuments: []);
            return this;
        }

        /// <summary>
        /// Rewrites the PDB with one more document, named <paramref name="relativeToProject"/> under the
        /// build-side project directory (the directory of the PDB's <c>Program.cs</c> document), keeping
        /// the other documents, the identity and the Compilation Options record.
        /// </summary>
        public BuildOutput WithAddedPdbDocument(string relativeToProject)
        {
            RewritePdb(compilationOptions: CompilationOptions.Keep, extraDocuments: [relativeToProject]);
            return this;
        }

        /// <summary>
        /// Rewrites the PDB with the same documents and identity and a Compilation Options record whose blob
        /// does not read as null-terminated key/value pairs.
        /// </summary>
        public BuildOutput WithDamagedCompilationOptions()
        {
            RewritePdb(CompilationOptions.Damaged, extraDocuments: []);
            return this;
        }

        private enum CompilationOptions { None, Keep, Damaged }

        /// <summary>
        /// Writes a new portable PDB carrying the documents of the current one (names, checksums,
        /// languages) plus <paramref name="extraDocuments"/> under the same PDB id, so the assembly still
        /// finds it, with the Compilation Options record left out, kept, or replaced by a blob that does
        /// not read as null-terminated key/value pairs.
        /// </summary>
        private void RewritePdb(CompilationOptions compilationOptions, IReadOnlyList<string> extraDocuments)
        {
            ImmutableArray<int> rowCounts;
            using (var peStream = File.OpenRead(AssemblyPath))
            using (var peReader = new PEReader(peStream))
            {
                var metadata = peReader.GetMetadataReader();
                rowCounts = Enumerable.Range(0, MetadataTokens.TableCount)
                    .Select(table => metadata.GetTableRowCount((TableIndex)table))
                    .ToImmutableArray();
            }

            var builder = new MetadataBuilder();
            BlobContentId id;
            MethodDefinitionHandle entryPoint;
            byte[]? keptOptions = null;
            using (var pdbStream = File.OpenRead(PdbPath))
            using (var provider = MetadataReaderProvider.FromPortablePdbStream(pdbStream))
            {
                var pdb = provider.GetMetadataReader();
                id = new BlobContentId(pdb.DebugMetadataHeader!.Id);
                entryPoint = pdb.DebugMetadataHeader.EntryPoint;
                string? projectPrefix = null;
                GuidHandle language = default;
                foreach (var handle in pdb.Documents)
                {
                    var document = pdb.GetDocument(handle);
                    var name = pdb.GetString(document.Name);
                    language = document.Language.IsNil ? default : builder.GetOrAddGuid(pdb.GetGuid(document.Language));
                    builder.AddDocument(
                        builder.GetOrAddDocumentName(name),
                        document.HashAlgorithm.IsNil ? default : builder.GetOrAddGuid(pdb.GetGuid(document.HashAlgorithm)),
                        document.Hash.IsNil ? default : builder.GetOrAddBlob(pdb.GetBlobBytes(document.Hash)),
                        language);
                    if (name.EndsWith("/Program.cs", StringComparison.Ordinal))
                        projectPrefix = name[..^"Program.cs".Length];
                }

                foreach (var extra in extraDocuments)
                {
                    var prefix = projectPrefix ?? throw new InvalidOperationException("The PDB has no Program.cs document.");
                    builder.AddDocument(builder.GetOrAddDocumentName(prefix + extra), default, default, language);
                }

                foreach (var handle in pdb.GetCustomDebugInformation(EntityHandle.ModuleDefinition))
                {
                    var information = pdb.GetCustomDebugInformation(handle);
                    if (pdb.GetGuid(information.Kind) == CompilationOptionsKind)
                        keptOptions = pdb.GetBlobBytes(information.Value);
                }
            }

            var blobValue = compilationOptions switch
            {
                CompilationOptions.Keep    => keptOptions,
                CompilationOptions.Damaged => [(byte)'d', (byte)'e', (byte)'f', (byte)'i', (byte)'n', (byte)'e'],
                _                          => null,
            };
            if (blobValue != null)
            {
                builder.AddCustomDebugInformation(
                    EntityHandle.ModuleDefinition,
                    builder.GetOrAddGuid(CompilationOptionsKind),
                    builder.GetOrAddBlob(blobValue));
            }

            var pdbBuilder = new PortablePdbBuilder(builder, rowCounts, entryPoint, _ => id);
            var blob = new BlobBuilder();
            pdbBuilder.Serialize(blob);
            File.WriteAllBytes(PdbPath, blob.ToArray());
        }

        public void Dispose() => _directory.Dispose();
    }
}
