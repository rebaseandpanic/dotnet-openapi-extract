using AwesomeAssertions;
using DotNetOpenApiExtract.Core.Diagnostics;
using DotNetOpenApiExtract.Core.Tests.Harness;
using Microsoft.OpenApi;
using Xunit;
using DotNetOpenApiExtract.Core.Tests.SourceAnalysis.Configuration;
using static DotNetOpenApiExtract.Core.Tests.SourceAnalysis.Configuration.WalkHarness;

namespace DotNetOpenApiExtract.Core.Tests.SourceAnalysis;

/// <summary>
/// Swagger configured outside the entry point (an extension method, Startup, an options class) is not
/// read; the build says so with a warning instead of producing an incomplete document silently. A
/// project whose entry point configures nothing, or configures everything itself, gets no warning.
/// </summary>
public class ConfigurationOutsideEntryPointTests
{
    private static IReadOnlyList<ExtractionDiagnostic> Diagnostics(string assemblyPath, string? sourceRoot)
    {
        var (_, diagnostics) = VersionedDocumentHarness.BuildCollecting(onDiagnostic => new OpenApiDocumentOptions
        {
            AssemblyPath   = assemblyPath,
            SourceRoot     = sourceRoot,
            OpenApiVersion = OpenApiSpecVersion.OpenApi3_1,
            OnDiagnostic   = onDiagnostic,
        });
        return diagnostics;
    }

    /// <summary>
    /// The diagnostics of StrayEntryApi (it references Swashbuckle.AspNetCore.SwaggerGen) read without its
    /// PDB, with <paramref name="statements"/> as the body of its Program.cs.
    /// </summary>
    private static IReadOnlyList<ExtractionDiagnostic> DiagnosticsOfSwaggerGenProject(string statements)
    {
        using var sourceRoot = new TempDirectory();
        File.WriteAllText(Path.Combine(sourceRoot.Path, "Program.cs"), $$"""
            var builder = WebApplication.CreateBuilder(args);
            {{statements}}
            builder.Build().Run();
            """);
        return Diagnostics(OutputWithoutPdb.Of(TestPaths.StrayEntryApiDll), sourceRoot.Path);
    }

    [Fact]
    public void SwaggerGenRegisteredInAnExtensionMethodOfAnotherFile_IsRead()
    {
        // M054, ИНВ-1 (д): the walk reaches the extension method of the other file — the configuration is read,
        // and nothing is reported as left outside the entry point.
        var (document, diagnostics) = ConfigFormsBuild.Build(TestPaths.SwaggerSetupApiDll, sourceRoot: null);

        diagnostics.Should().NotContain(d => d.Code == ExtractionDiagnosticCodes.DocumentConfigurationNotInEntryPoint);
        ConfigFormsBuild.At(document, "/info/title")!.GetValue<string>().Should().Be("Setup API");
        ConfigFormsBuild.At(document, "/components/securitySchemes/Key").Should().NotBeNull();
    }

    /// <summary>R-3 (i): the delegate leads into code that is not compiled — an error of the binding class stands on its link.</summary>
    public static TheoryData<string, string> DelegatedIntoUnboundCode => new()
    {
        { "builder.Services.AddSwaggerGen(SwaggerSetup.Configure);", "AddSwaggerGen" },
        { "builder.Services.AddSwaggerGen(c => SwaggerSetup.Configure(c));", "Configure" },
        { "builder.Services.AddSwaggerGen(c => { c.IncludeXmlComments(\"api.xml\"); SwaggerSetup.Configure(c); });", "Configure" },
        // a local function of the entry point that passes the options on to another file
        { "builder.Services.AddSwaggerGen(Configure); static void Configure(SwaggerGenOptions c) => SwaggerSetup.Configure(c);", "Configure" },
        { "builder.Services.AddSwaggerGen(c => Configure(c)); static void Configure(SwaggerGenOptions c) { SwaggerSetup.Configure(c); }", "Configure" },
        // an options class the sources do not declare, registered for the options of the document
        { "builder.Services.AddSwaggerGen(); builder.Services.AddTransient<IConfigureOptions<SwaggerGenOptions>, ConfigureSwaggerOptions>();", "AddTransient" },
    };

    [Theory]
    [MemberData(nameof(DelegatedIntoUnboundCode))]
    public void DelegationIntoUnboundCode_IsNamedInTheAggregate(string statements, string link)
    {
        var diagnostics = DiagnosticsOfSwaggerGenProject(statements);

        var aggregate = diagnostics.Should().ContainSingle(d => d.Code == ExtractionDiagnosticCodes.SourceReferencesIncomplete, TraceBuild.Seen(diagnostics)).Subject;
        aggregate.SourceLocation.Should().BeNull();
        aggregate.Subjects.Should().Contain(link, "the link not applied for binding is named");
        diagnostics.Should().NotContain(d => d.Code == ExtractionDiagnosticCodes.DocumentConfigurationNotApplied);
        diagnostics.Should().NotContain(d => d.Code == ExtractionDiagnosticCodes.DocumentConfigurationNotInEntryPoint);
    }

    /// <summary>R-3 (ii): the link of a delegate variable is not proved for its own reason.</summary>
    public static TheoryData<string> DelegateVariableNotProved => new()
    {
        """Action<SwaggerGenOptions> configure = c => c.IncludeXmlComments("api.xml"); configure = SwaggerSetup.Configure; builder.Services.AddSwaggerGen(configure);""",
        """Action<SwaggerGenOptions> configure = c => c.IncludeXmlComments("api.xml"); configure += SwaggerSetup.Configure; builder.Services.AddSwaggerGen(configure);""",
        """Action<SwaggerGenOptions> configure = c => c.IncludeXmlComments("api.xml"); Replace(out configure); builder.Services.AddSwaggerGen(configure); static void Replace(out Action<SwaggerGenOptions> a) => a = SwaggerSetup.Configure;""",
        "Action<SwaggerGenOptions> configure = SwaggerSetup.Create(); builder.Services.AddSwaggerGen(configure);",
    };

    [Theory]
    [MemberData(nameof(DelegateVariableNotProved))]
    public void DelegateVariableWithoutOneValue_IsNotApplied(string statements)
    {
        var diagnostics = DiagnosticsOfSwaggerGenProject(statements);

        // ПР-9 (Р9): one warning per area the options of the registration set, at the registration.
        diagnostics.Where(d => d.Code == ExtractionDiagnosticCodes.DocumentConfigurationNotApplied).Select(d => (d.SourceLocation, d.Feature))
            .Should().BeEquivalentTo([("Program.cs:2", "info"), ("Program.cs:2", "security")]);
        diagnostics.Should().NotContain(d => d.Code == ExtractionDiagnosticCodes.DocumentConfigurationNotInEntryPoint);
    }

    [Fact]
    public void ExtensionMethodWithoutADeclaration_GivesThePackageCheck()
    {
        // R-3 (iii): AddApiSwagger() has no declaration in the sources — the check of the package, as before.
        var warning = DiagnosticsOfSwaggerGenProject("builder.Services.AddApiSwagger();")
            .Should().ContainSingle(d => d.Code == ExtractionDiagnosticCodes.DocumentConfigurationNotInEntryPoint).Subject;
        warning.SourceLocation.Should().Be("Program.cs:2", "the AddApiSwagger() call");
        warning.Subjects.Should().Equal("Swashbuckle.AspNetCore.SwaggerGen");
    }

    public static TheoryData<string> NothingElsewhere => new()
    {
        // configured in the entry point
        """builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", new() { Title = "T" }));""",
        """builder.Services.Configure<SwaggerGenOptions>(o => o.SwaggerDoc("v1", new() { Title = "T" }));""",
        // registered without configuration
        "builder.Services.AddSwaggerGen();",
        """builder.Services.AddSwaggerGen(c => c.IncludeXmlComments("api.xml"));""",
        "builder.Services.AddSwaggerGen(); builder.Services.ConfigureOptions<ConfigureJwtBearerOptions>();",
        // a limit of R-3 (i): a class neither in the sources nor in the assembly — the options it configures
        // are not seen, whatever its name
        "builder.Services.AddSwaggerGen(); builder.Services.ConfigureOptions<ConfigureSwaggerOptions>();",
        // handed to code of the entry point itself, which the tool reads
        """builder.Services.AddSwaggerGen(Configure); static void Configure(SwaggerGenOptions c) => c.IncludeXmlComments("api.xml");""",
        """builder.Services.AddSwaggerGen(c => Configure(c)); static void Configure(SwaggerGenOptions c) { c.IncludeXmlComments("api.xml"); }""",
        """Action<SwaggerGenOptions> configure = c => c.IncludeXmlComments("api.xml"); builder.Services.AddSwaggerGen(configure);""",
    };

    [Theory]
    [MemberData(nameof(NothingElsewhere))]
    public void EntryPointThatConfiguresItselfOrNothing_IsNotReported(string statements)
    {
        var diagnostics = DiagnosticsOfSwaggerGenProject(statements);

        diagnostics.Should().NotContain(d => d.Code == ExtractionDiagnosticCodes.DocumentConfigurationNotInEntryPoint);
        diagnostics.Should().NotContain(d => d.Code == ExtractionDiagnosticCodes.DocumentConfigurationNotApplied);
        diagnostics.Where(d => d.Code == ExtractionDiagnosticCodes.SourceReferencesIncomplete)
            .SelectMany(d => d.Subjects)
            .Should().NotContain(["AddSwaggerGen", "SwaggerDoc", "Configure", "ConfigureOptions"], "no call is left unproved for binding");
    }

    [Fact]
    public void CompiledProjectConfiguringSwaggerInProgramCs_IsNotReported()
    {
        Diagnostics(TestPaths.ConfigFormsApiDll, sourceRoot: null)
            .Should().NotContain(d => d.Code == ExtractionDiagnosticCodes.DocumentConfigurationNotInEntryPoint);
    }

    /// <summary>An assembly that references neither package (ModernApi uses only the annotations) is not warned.</summary>
    [Fact]
    public void AssemblyWithoutSwaggerGenOrOpenApi_IsNotReported()
    {
        var (_, diagnostics) = ConfigFormsBuild.BuildWithSources(("Program.cs", "builder.Services.AddApiSwagger();"));

        diagnostics.Should().NotContain(d => d.Code == ExtractionDiagnosticCodes.DocumentConfigurationNotInEntryPoint);
    }

    // =========================================================================
    // Configuration nodes the walk did not reach (M055–M059)
    // =========================================================================

    private static List<ExtractionDiagnostic> NotReached(IEnumerable<ExtractionDiagnostic> diagnostics) =>
        diagnostics.Where(d => d.Code == ExtractionDiagnosticCodes.DocumentConfigurationNotInEntryPoint).ToList();

    public static TheoryData<string, string> UnreachedNodes => new()
    {
        // (а) assembly scanning: the class and its call
        { "UnreachedSetup.cs", "class ScannedSwaggerOptions" },
        { "UnreachedSetup.cs", "\"U_Scanned\"" },
        // (а) a delegate handed to a method of another assembly
        { "Program.cs", "new Lazy<IServiceCollection>(() => builder.Services.AddSwaggerGen(" },
        { "Program.cs", "\"U_LazyDelegate\"" },
        // (а) a registration form outside the supported ones
        { "UnreachedSetup.cs", "class DescriptorSwaggerOptions" },
        // (а) a local function nothing calls
        { "Program.cs", "\"U_UncalledLocal\"" },
        // (в) a delegate with IncludeXmlComments only, in a method nothing calls
        { "UnreachedSetup.cs", "services.AddSwaggerGen(c => c.IncludeXmlComments(" },
        // (е) an options class declared and registered only in a method nothing calls
        { "UnreachedSetup.cs", "class HiddenSwaggerOptions" },
    };

    [Theory]
    [MemberData(nameof(UnreachedNodes))]
    public void NodeTheWalkDidNotReach_GivesExactlyOneWarningAtIt(string file, string marker)
    {
        var (_, diagnostics) = TraceBuild.Fixture("UnreachedFormsApi");

        NotReached(diagnostics).Should().ContainSingle(d => d.SourceLocation == TraceBuild.Line("UnreachedFormsApi", file, marker));
    }

    [Fact]
    public void ReachedRegistrationWithoutConfiguration_GivesNoWarning()
    {
        // M057 (б): the AddSwaggerGen() the entry point reaches configures nothing — no warning, no check of the package.
        var (_, diagnostics) = TraceBuild.Fixture("UnreachedFormsApi");

        NotReached(diagnostics).Should().NotContain(d => d.SourceLocation == TraceBuild.Line("UnreachedFormsApi", "Program.cs", "builder.Services.AddSwaggerGen();"));
        NotReached(diagnostics).Should().NotContain(d => d.Subjects.Contains("Swashbuckle.AspNetCore.SwaggerGen"));
    }

    [Fact]
    public void ProjectThatOnlyConfiguresJson_IsChecked()
    {
        // (б) ModernApi references no package of Swagger: the check of the nodes does not depend on it.
        var (_, diagnostics) = ConfigFormsBuild.BuildWithSources(("Program.cs", """
            builder.Services.AddControllers();
            static void Uncalled(IServiceCollection services) =>
                services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.WriteIndented = true);
            """));

        NotReached(diagnostics).Should().ContainSingle().Which.SourceLocation.Should().Be("Program.cs:3");
    }

    [Theory]
    [InlineData("if (flag) { Setup.Add(builder.Services); } // conditional\nSetup.Add(builder.Services);")]
    [InlineData("if (flag) { Setup.Add(builder.Services); } // conditional")]
    public void HelperReachedUnderACondition_IsReached_ItsBranchIsNotApplied(string calls)
    {
        // (г) called unconditionally and conditionally, (д) only conditionally: no US-8, one ПР-9 at the branch.
        var program = ProgramHeader + calls.Replace("\\n", "\n") + """

            builder.Build().Run();

            static class Setup
            {
                public static void Add(IServiceCollection services) =>
                    services.AddSwaggerGen(c => c.SwaggerDoc("v1", new OpenApiInfo { Title = "Helper", Version = "1" }));
            }
            """;

        var (_, diagnostics) = TraceBuild.WithProgram(ConditionalFormsFixture.Dll, program);

        // (the helpers of ConditionalSetup.cs nothing calls now are not this case)
        NotReached(diagnostics).Should().NotContain(d => d.SourceLocation != null && d.SourceLocation.StartsWith("Program.cs:", StringComparison.Ordinal));
        diagnostics.NotApplied().Select(d => d.SourceLocation).Distinct().Should().Equal(ProgramLine(program, "// conditional"));
    }

    [Fact]
    public void OptionsClassRegisteredByReachedCode_IsReached()
    {
        // (е) the same kind of class, registered by code the walk reaches, gives no warning.
        var (_, diagnostics) = TraceBuild.Fixture("TraversalFormsApi");

        NotReached(diagnostics).Should().BeEmpty();
    }

    public static TheoryData<string, string, string> DeferredNodes => new()
    {
        { "TransformerFormsApi", "Program.cs", "builder.Services.Configure<OpenApiOptions>(" },
        { "TransformerFormsApi", "Program.cs", "builder.Services.PostConfigure<OpenApiOptions>(" },
        { "TransformerFormsApi", "Program.cs", "builder.Services.ConfigureAll<OpenApiOptions>(" },
        { "TransformerFormsApi", "Program.cs", "builder.Services.PostConfigureAll<OpenApiOptions>(" },
        { "TransformerFormsApi", "Transformers.cs", "class ConfigureOpenApiOptions" },
        { "TransformerFormsApi", "Transformers.cs", "class PostConfigureOpenApiOptions" },
        { "UnreachedFormsApi", "UnreachedSetup.cs", "class NamedSwaggerOptions" },
        { "UnreachedFormsApi", "UnreachedSetup.cs", "class NamedMvcJsonOptions" },
        { "UnreachedFormsApi", "UnreachedSetup.cs", "class NamedHttpJsonOptions" },
        { "UnreachedFormsApi", "UnreachedSetup.cs", "class NamedApiExplorerOptions" },
    };

    [Theory]
    [MemberData(nameof(DeferredNodes))]
    public void DeferredNode_IsNeverReached_WithAndWithoutThePdb(string fixture, string file, string marker)
    {
        // M056: one US-8 on each deferred form, and its fields are not applied.
        foreach (var (document, diagnostics) in new[] { TraceBuild.Fixture(fixture), TraceBuild.FixtureWithoutPdb(fixture) })
        {
            NotReached(diagnostics).Should().ContainSingle(d => d.SourceLocation == TraceBuild.Line(fixture, file, marker));
            new[] { "Configured", "Post Configured", "Configured All", "Post Configured All", "Options Class", "Post Options Class" }
                .Should().NotContain(TraceBuild.Text(document, "/info/title"));
            TraceBuild.SchemeNames(document).Should().NotContain("U_NamedOptions");
        }
    }

    [Fact]
    public void RegistrationWithItsOwnWarning_SuppressesTheCheckOfThePackage()
    {
        // M057 (в): the only registration runs under a condition — it is reached, its ПР-9 says it all.
        var diagnostics = DiagnosticsOfSwaggerGenProject("if (args.Length > 0) { builder.Services.AddSwaggerGen(c => c.SwaggerDoc(\"v1\", new() { Title = \"T\" })); }");

        NotReached(diagnostics).Should().BeEmpty();
        diagnostics.Should().Contain(d => d.Code == ExtractionDiagnosticCodes.DocumentConfigurationNotApplied);
    }

    [Fact]
    public void UnreachedJsonAndAnUnseenSwaggerDelegation_GiveBothWarnings()
    {
        // M057 (г): the check of the package is suppressed only by a warning on its own registration.
        var diagnostics = DiagnosticsOfSwaggerGenProject(
            "builder.Services.AddApiSwagger(); static void Uncalled(IServiceCollection s) => s.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.WriteIndented = true);");

        NotReached(diagnostics).Select(d => d.Subjects[0]).Should().BeEquivalentTo(["AddJsonOptions", "Swashbuckle.AspNetCore.SwaggerGen"]);
    }

    [Fact]
    public void AmbiguousMatch_ScansNoCopy_TheSameFilesOnAnUnambiguousRoot_DoGiveTheWarning()
    {
        // M058: a tie of the PDB between two copies, each with a node nothing reaches.
        const string program = """
            var builder = WebApplication.CreateBuilder(args);
            builder.Build().Run();
            static void Uncalled(IServiceCollection services) =>
                services.AddSwaggerGen(c => c.SwaggerDoc("v1", new() { Title = "Copy", Version = "1" }));
            """;
        using var tie = new TempDirectory();
        Directory.CreateDirectory(Path.Combine(tie.Path, "StrayEntryApi"));
        File.WriteAllText(Path.Combine(tie.Path, "StrayEntryApi", "Program.cs"), program);
        File.WriteAllText(Path.Combine(tie.Path, "Program.cs"), program);
        using var single = new TempDirectory();
        File.WriteAllText(Path.Combine(single.Path, "Program.cs"), program);

        var ambiguous = Diagnostics(TestPaths.StrayEntryApiDll, tie.Path);
        var unambiguous = Diagnostics(TestPaths.StrayEntryApiDll, single.Path);

        ambiguous.Should().ContainSingle(d => d.Code == ExtractionDiagnosticCodes.SourceCompiledFilesAmbiguous);
        NotReached(ambiguous).Should().BeEmpty();
        NotReached(unambiguous).Where(d => d.SourceLocation == "Program.cs:4").Select(d => d.Subjects[0])
            .Should().BeEquivalentTo(["AddSwaggerGen", "SwaggerDoc"]);
    }

    [Fact]
    public void UnprovedForBindingAndNotReached_GiveOneWarningEach()
    {
        // M059: without Microsoft.AspNetCore.OpenApi.dll the SwaggerDoc of the body left unproved for binding is
        // named in the aggregate; the SwaggerDoc of the local function nothing calls gives US-8.
        var dll = TestPaths.FixtureDll("ReferencesFormsApi");
        using var output = BuildOutputVariants.CopyOf(dll).WithoutFile("Microsoft.AspNetCore.OpenApi.dll");

        var diagnostics = Diagnostics(output.AssemblyPath, BuildOutputVariants.ProjectDirectory(dll));

        diagnostics.Where(d => d.Code == ExtractionDiagnosticCodes.SourceReferencesIncomplete).SelectMany(d => d.Subjects)
            .Count(n => n == "SwaggerDoc").Should().Be(1);
        NotReached(diagnostics).Should().ContainSingle(d => d.Subjects[0] == "SwaggerDoc")
            .Which.SourceLocation.Should().Be(TraceBuild.Line("ReferencesFormsApi", "Program.cs", "c.SwaggerDoc(\"uncalled\""));
    }

    [Fact]
    public void UnreachedIndependentRegistration_DoesNotSuppressTheCheckOfThePackage()
    {
        // Ф11: the delegation to AddApiSwagger() and the uncalled helper are two places; each gives its warning.
        var diagnostics = DiagnosticsOfSwaggerGenProject(
            "builder.Services.AddApiSwagger(); static void Uncalled(IServiceCollection s) => s.AddSwaggerGen(c => c.IncludeXmlComments(\"api.xml\"));");

        NotReached(diagnostics).Select(d => d.Subjects[0]).Should().BeEquivalentTo(["AddSwaggerGen", "Swashbuckle.AspNetCore.SwaggerGen"]);
    }

    [Fact]
    public void TwoPackages_TheCheckNamesTheOneWithoutAReachedConfiguration()
    {
        // Ф11: AddOpenApi is reached, Swashbuckle is configured by an extension the sources do not declare.
        var (_, diagnostics) = TraceBuild.WithProgram(TestPaths.FixtureDll("ReferencesFormsApi"), """
            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddControllers();
            builder.Services.AddOpenApi();
            builder.Services.AddExternalSwagger();
            var app = builder.Build();
            app.MapControllers();
            app.Run();
            """);

        NotReached(diagnostics).Should().ContainSingle(d => d.Subjects.Contains("Swashbuckle.AspNetCore.SwaggerGen"))
            .Which.Subjects.Should().Equal("Swashbuckle.AspNetCore.SwaggerGen");
    }

    [Fact]
    public void OptionsClassWithItsBodyInABaseOrAnotherPart_IsReached()
    {
        // US-8, ИНВ-2 (Ф12): a node is reached when the walk applies its body — the registered class whose Configure
        // is in its base class, and a partial class whose base list and method are in two parts.
        var (document, diagnostics) = TraceBuild.WithProgram(ConditionalFormsFixture.Dll, ProgramHeader + """
            builder.Services.ConfigureOptions<Derived>();
            builder.Services.ConfigureOptions<Split>();
            builder.Build().Run();

            class Base : Microsoft.Extensions.Options.IConfigureOptions<SwaggerGenOptions>
            {
                public void Configure(SwaggerGenOptions c) => c.AddSecurityDefinition("FromBase", Scheme("X-FromBase"));
            }

            sealed class Derived : Base { }

            partial class Split : Microsoft.Extensions.Options.IConfigureOptions<SwaggerGenOptions> { }

            partial class Split
            {
                public void Configure(SwaggerGenOptions c) => c.AddSecurityDefinition("FromSplit", Scheme("X-FromSplit"));
            }
            """);

        TraceBuild.SchemeNames(document).Should().Contain(["FromBase", "FromSplit"]);
        NotReached(diagnostics).Should().NotContain(d => d.SourceLocation != null && d.SourceLocation.StartsWith("Program.cs:", StringComparison.Ordinal));
    }

    [Fact]
    public void UnreachedRegistrationOfOnePackage_DoesNotHideTheCheckOfTheOther()
    {
        // US-8, пакетная проверка (Р15): AddOpenApi in an uncalled local function has its own warning; the
        // delegation of Swashbuckle to another assembly gets the check of its package at its own call.
        var program = """
            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddControllers();
            builder.Services.AddExternalSwagger(); // delegation
            var app = builder.Build();
            app.MapControllers();
            app.Run();

            static void Uncalled(IServiceCollection services) => services.AddOpenApi("v1", o => o.ShouldInclude = _ => true); // uncalled
            """;
        var (_, diagnostics) = TraceBuild.WithProgram(TestPaths.FixtureDll("ReferencesFormsApi"), program);

        // The fixture holds uncalled helpers of its own in other files; the warnings of Program.cs are these two.
        var warnings = NotReached(diagnostics).Where(d => d.SourceLocation?.StartsWith("Program.cs:", StringComparison.Ordinal) == true);
        warnings.Select(d => (d.SourceLocation, d.Subjects[0])).Should().BeEquivalentTo(
        [
            (ProgramLine(program, "// uncalled"), "AddOpenApi"),
            (ProgramLine(program, "// delegation"), "Swashbuckle.AspNetCore.SwaggerGen"),
        ]);
        warnings.Single(d => d.SourceLocation == ProgramLine(program, "// delegation")).Subjects.Should().Equal("Swashbuckle.AspNetCore.SwaggerGen");
    }

    [Fact]
    public void TwoPackagesWithoutAReachedConfiguration_GiveOneCheckEach()
    {
        // US-8, пакетная проверка (Р15): neither package is configured — a check per package, each at its call.
        var program = """
            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddControllers();
            builder.Services.AddExternalSwagger(); // swagger
            builder.Services.AddExternalOpenApi(); // openapi
            var app = builder.Build();
            app.MapControllers();
            app.Run();
            """;
        var (_, diagnostics) = TraceBuild.WithProgram(TestPaths.FixtureDll("ReferencesFormsApi"), program);

        // The fixture holds uncalled helpers of its own in other files; the checks of the packages stand in Program.cs.
        NotReached(diagnostics).Where(d => d.SourceLocation?.StartsWith("Program.cs:", StringComparison.Ordinal) == true)
            .Select(d => (d.SourceLocation, string.Join(",", d.Subjects))).Should().BeEquivalentTo(
        [
            (ProgramLine(program, "// swagger"), "Swashbuckle.AspNetCore.SwaggerGen"),
            (ProgramLine(program, "// openapi"), "Microsoft.AspNetCore.OpenApi"),
        ]);
    }
}
