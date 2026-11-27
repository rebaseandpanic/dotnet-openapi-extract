namespace DotNetOpenApiExtract.Core.Tests;

/// <summary>
/// Resolves paths to test assemblies relative to the solution root.
/// </summary>
internal static class TestPaths
{
    private static readonly Lazy<string> _solutionRoot = new(FindSolutionRoot);

    public static string SolutionRoot => _solutionRoot.Value;

    public static string PackageJsonApiDll => FindFixtureDll("PackageJsonApi");

    public static string SampleApiDll        => FindFixtureDll("SampleApi");

    public static string SampleApiXml        => Path.ChangeExtension(SampleApiDll, ".xml");

    /// <summary>
    /// Path to the MinimalProductApi test fixture DLL. Declares <c>[AssemblyProduct]</c>
    /// and <c>[AssemblyCompany]</c> but NOT <c>[AssemblyTitle]</c> — used to exercise the
    /// title resolution fall-back to <c>[AssemblyProduct]</c>.
    /// </summary>
    public static string MinimalProductApiDll => FindFixtureDll("MinimalProductApi");

    /// <summary>
    /// Path to the BareMinimalApi test fixture DLL. Declares no identity assembly
    /// attributes — used to exercise the title fall-back to <c>assembly.GetName().Name</c>
    /// and the contact gate when <c>[AssemblyCompany]</c> is absent.
    /// </summary>
    public static string BareMinimalApiDll   => FindFixtureDll("BareMinimalApi");

    /// <summary>
    /// Path to the ModernApi test fixture DLL: the constructs OpenAPI 3.1/3.2 output depends on.
    /// SampleApi stays the 3.0 regression baseline.
    /// </summary>
    public static string ModernApiDll        => FindFixtureDll("ModernApi");

    public static string ModernApiXml        => Path.ChangeExtension(ModernApiDll, ".xml");

    /// <summary>
    /// Path to the LegacyNoNrtApi test fixture DLL: compiled with <c>&lt;Nullable&gt;disable&lt;/Nullable&gt;</c>,
    /// so no member, type or the assembly itself carries nullable reference type metadata.
    /// </summary>
    public static string LegacyNoNrtApiDll   => FindFixtureDll("LegacyNoNrtApi");

    public static string LegacyNoNrtApiXml   => Path.ChangeExtension(LegacyNoNrtApiDll, ".xml");

    /// <summary>
    /// Path to the ConfigFormsApi test fixture DLL: a Swashbuckle 10 Program.cs that writes its document
    /// metadata and security in the forms services use (target-typed and fully qualified creations, both
    /// requirement syntaxes, strings from raw literals, concatenation, constants and nameof).
    /// </summary>
    public static string ConfigFormsApiDll   => FindFixtureDll("ConfigFormsApi");

    /// <summary>
    /// Path to the StrayEntryApi test fixture DLL: built from Program.cs, next to a Program.Legacy.cs copy
    /// excluded with <c>&lt;Compile Remove&gt;</c>, each declaring its own security scheme.
    /// </summary>
    public static string StrayEntryApiDll    => FindFixtureDll("StrayEntryApi");

    /// <summary>
    /// Path to the SwaggerSetupApi test fixture DLL: Program.cs calls an extension method of another file
    /// that registers SwaggerGen with its document and security definition.
    /// </summary>
    public static string SwaggerSetupApiDll  => FindFixtureDll("SwaggerSetupApi");

    /// <summary>
    /// Path to the VersionedApi test fixture DLL: Asp.Versioning (the real package) with
    /// <c>SubstituteApiVersionInUrl</c> and <c>SubstitutionFormat</c> set outside the entry point — in a
    /// static method of another class that an extension method called from Program.cs calls.
    /// </summary>
    public static string VersionedApiDll     => FindFixtureDll("VersionedApi");

    /// <summary>
    /// Path to the PackageTypesApi test fixture DLL: a component of its own, one of a library it references
    /// as a project (PackageTypesContracts) and one of a NuGet package without its XML documentation in bin.
    /// </summary>
    public static string PackageTypesApiDll  => FindFixtureDll("PackageTypesApi");

    /// <summary>
    /// Path to the JwtConstantEntryApi test fixture DLL: Program.cs declares a security scheme named by
    /// <c>JwtBearerDefaults.AuthenticationScheme</c> of the JWT bearer package.
    /// </summary>
    public static string JwtConstantEntryApiDll => FindFixtureDll("JwtConstantEntryApi");

    /// <summary>
    /// Path to the PreprocessorSymbolApi test fixture DLL: <c>#if SYMBOL</c> / <c>#elif OTHER</c> /
    /// <c>#else</c> schemes, built with the symbol <c>SYMBOL</c> only.
    /// </summary>
    public static string PreprocessorSymbolApiDll => FindFixtureDll("PreprocessorSymbolApi");

    /// <summary>The same sources as <see cref="PreprocessorSymbolApiDll"/>, built with the symbol <c>OTHER</c> only.</summary>
    public static string PreprocessorOtherApiDll => FindFixtureDll("PreprocessorOtherApi");

    /// <summary>The same sources as <see cref="PreprocessorSymbolApiDll"/>, built without any preprocessor symbol.</summary>
    public static string PreprocessorNoneApiDll => FindFixtureDll("PreprocessorNoneApi");

    /// <summary>
    /// Path to the built CLI (<c>src/DotNetOpenApiExtract.Cli/bin/**/DotNetOpenApiExtract.Cli.dll</c>),
    /// resolved by the same convention as the fixtures.
    /// </summary>
    public static string CliDll =>
        FindBuiltDll(Path.Combine(SolutionRoot, "src", "DotNetOpenApiExtract.Cli"), "DotNetOpenApiExtract.Cli");

    /// <summary>The DLL of the fixture <c>tests/TestAssemblies/{name}</c>, by the same convention as the named ones.</summary>
    public static string FixtureDll(string name) => FindFixtureDll(name);

    /// <summary>
    /// Resolves a fixture DLL by convention: <c>tests/TestAssemblies/{name}/bin/**/{name}.dll</c>.
    /// Prefers Debug over Release, newest TFM.
    /// </summary>
    private static string FindFixtureDll(string name) =>
        FindBuiltDll(Path.Combine(SolutionRoot, "tests", "TestAssemblies", name), name);

    /// <summary>
    /// Resolves <c>{projectDir}/bin/**/{name}.dll</c>. Prefers Debug over Release, newest TFM.
    /// </summary>
    private static string FindBuiltDll(string projectDir, string name)
    {
        var baseDir = Path.Combine(projectDir, "bin");
        if (!Directory.Exists(baseDir))
            throw new DirectoryNotFoundException(
                $"{name} bin directory not found: {baseDir}. Build {name} first.");

        var candidates = Directory.GetFiles(baseDir, $"{name}.dll", SearchOption.AllDirectories);
        if (candidates.Length == 0)
            throw new FileNotFoundException(
                $"{name}.dll not found under {baseDir}. Build {name} first.");

        return candidates
            .OrderByDescending(p => p.Contains("Debug", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
            .ThenByDescending(p => p)
            .First();
    }

    private static string FindSolutionRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (dir.GetFiles("*.sln").Length > 0 || dir.GetFiles("*.slnx").Length > 0)
                return dir.FullName;
            dir = dir.Parent;
        }

        throw new InvalidOperationException(
            $"Could not find solution root from {AppContext.BaseDirectory}. " +
            "Make sure the solution file exists.");
    }
}
