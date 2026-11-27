using System.Text.Json.Nodes;
using AwesomeAssertions;
using DotNetOpenApiExtract.Core.Diagnostics;
using DotNetOpenApiExtract.Core.Tests.Harness;
using DotNetOpenApiExtract.Core.Tests.SourceAnalysis.Configuration;
using Xunit;
using static DotNetOpenApiExtract.Core.Tests.SourceAnalysis.Configuration.WalkHarness;

namespace DotNetOpenApiExtract.Core.Tests.SourceAnalysis;

/// <summary>
/// SC-001: each form of the place of the configuration in the corpus gives in the document the values it
/// sets, equal to the same configuration written in the entry point — the security, the info and the JSON
/// of the form — and the walk reads only what the trace reaches (Р-2, Р-3, ПР-4, ПР-8).
/// </summary>
public class ConfigurationFormsCorpusTests
{
    private static readonly string Dll = ConditionalFormsFixture.Dll;

    // =========================================================================
    // Security of every form (M032)
    // =========================================================================

    public static TheoryData<string> SecurityForms => new()
    {
        "F_Extension", "F_StaticGroup", "F_HelperLambda", "F_InstanceMethod",
        "F_DelegateLambda", "F_DelegateAnonymous", "F_DelegateGroup", "F_DelegateHelper",
        "F_LocalFunction", "F_ConfigureOptions", "F_AddTransient", "F_AddSingleton", "F_AddScoped",
        "F_Configure", "F_ConfigureAll", "F_PostConfigure", "F_PostConfigureAll",
        "F_AddOptionsConfigure", "F_AddOptionsPostConfigure",
        "F_HostConfigureServices", "F_ServicesAlias", "F_BuilderExtension", "F_CollectionParameter",
    };

    [Theory]
    [MemberData(nameof(SecurityForms))]
    public void EveryFormOfThePlace_GivesItsSchemeAndRequirement(string scheme)
    {
        var (document, _) = TraceBuild.Fixture("TraversalFormsApi");

        TraceBuild.Text(document, $"/components/securitySchemes/{scheme}/type").Should().Be("apiKey");
        TraceBuild.Text(document, $"/components/securitySchemes/{scheme}/in").Should().Be("header");
        TraceBuild.Text(document, $"/components/securitySchemes/{scheme}/name").Should().Be($"X-{scheme.Replace('_', '-')}");
        TraceBuild.Requirements(document).Should().ContainSingle(r => r.Count == 1 && r[0] == scheme);
    }

    // =========================================================================
    // Info of every form (M033)
    // =========================================================================

    public static TheoryData<string, string, string> InfoForms => new()
    {
        { "StartupMainApi", "Startup Main", "Startup Main License" },
        { "StartupTypeofApi", "Startup Typeof", "Startup Typeof License" },
        { "InfoExtensionApi", "Extension Info", "Extension Info License" },
        { "InfoMethodGroupApi", "Method Group Info", "Method Group Info License" },
        { "InfoHelperLambdaApi", "Helper Lambda Info", "Helper Lambda Info License" },
        { "InfoInstanceMethodApi", "Instance Method Info", "Instance Method Info License" },
        { "InfoDelegateVariableApi", "Delegate Variable Info", "Delegate Variable Info License" },
        { "InfoConfigureOptionsApi", "Configure Options Info", "Configure Options Info License" },
        { "InfoConfigureApi", "Configure Info", "Configure Info License" },
        { "InfoTransformerApi", "Transformer Info", "Transformer Info License" },
        { "InfoServicesAliasApi", "Services Alias Info", "Services Alias Info License" },
        { "InfoBuilderExtensionApi", "Builder Extension Info", "Builder Extension Info License" },
    };

    [Theory]
    [MemberData(nameof(InfoForms))]
    public void EveryFormOfThePlace_GivesItsInfo(string fixture, string title, string license)
    {
        var (document, diagnostics) = TraceBuild.Fixture(fixture);

        TraceBuild.Text(document, "/info/title").Should().Be(title);
        TraceBuild.Text(document, "/info/version").Should().Be("1.0");
        TraceBuild.Text(document, "/info/license/name").Should().Be(license);
        diagnostics.Should().NotContain(d => d.Code == ExtractionDiagnosticCodes.DocumentConfigurationNotInEntryPoint);
    }

    // =========================================================================
    // JSON through a nested object (M034)
    // =========================================================================

    [Fact]
    public void HelperOfTheNestedSerializerOptions_SetsTheContextItCameFrom()
    {
        var (document, _) = TraceBuild.Fixture("TraversalFormsApi");

        // The serializer options of the controllers get the policy the helper is given for them, not the
        // one it is given for the minimal APIs nor for the stray new JsonSerializerOptions(). (The minimal API
        // of the fixture is not described by the tool; the other context through a typed IResult is
        // JsonOptionsOnTraceTests.OneHelperForBothContexts_GivesEachContextItsPolicy.)
        TraceBuild.At(document, "/components/schemas/ItemDto/properties/item_id").Should().NotBeNull();
        TraceBuild.At(document, "/components/schemas/ItemDto/properties/item-id").Should().BeNull();
        TraceBuild.At(document, "/components/schemas/ItemDto/properties/ITEM_ID").Should().BeNull();
    }

    // =========================================================================
    // Known registrations of the host (M037)
    // =========================================================================

    [Theory]
    [InlineData("StartupMainApi", "Startup Main", "F_StartupMain")]
    [InlineData("StartupDefaultsApi", "Startup Defaults", "F_StartupDefaults")]
    [InlineData("StartupWebHostApi", "Startup WebHost", "F_StartupWebHost")]
    [InlineData("StartupTypeofApi", "Startup Typeof", "F_StartupTypeof")]
    public void StartupOfTheHost_GivesTheConfigurationOfItsConfigureServices(string fixture, string title, string scheme)
    {
        var (document, diagnostics) = TraceBuild.Fixture(fixture);

        TraceBuild.Text(document, "/info/title").Should().Be(title);
        TraceBuild.SchemeNames(document).Should().Contain(scheme);
        TraceBuild.Requirements(document).Should().Contain(r => r.Contains(scheme));
        TraceBuild.At(document, "/components/schemas/ItemDto/properties/item_id").Should().NotBeNull();
        diagnostics.Should().NotContain(d => d.Code == ExtractionDiagnosticCodes.DocumentConfigurationNotInEntryPoint);
    }

    // =========================================================================
    // Values from the configuration of the host (M039)
    // =========================================================================

    [Fact]
    public void ValueFromIConfigurationInStartup_IsNotStaticAtItsPlace()
    {
        var (document, diagnostics) = TraceBuild.Fixture("StartupMainApi");

        TraceBuild.SchemeNames(document).Should().NotContain("FromConfiguration");
        diagnostics.Should().Contain(d => d.Code == ExtractionDiagnosticCodes.SecuritySchemeNotStatic
                                          && d.SourceLocation != null && d.SourceLocation.StartsWith("Startup.cs:", StringComparison.Ordinal));
    }

    // =========================================================================
    // Partial method (M041)
    // =========================================================================

    [Fact]
    public void PartialMethod_ReadsTheBodyOfItsImplementation()
    {
        var (document, _) = TraceBuild.Fixture("TraversalFormsApi");

        TraceBuild.Text(document, "/components/securitySchemes/F_Partial/name").Should().Be("X-F-Partial");
    }

    // =========================================================================
    // A call of the same name on another object (M061)
    // =========================================================================

    [Fact]
    public void SameNameOnAnUntracedObject_GivesNoValueAndNoWarning()
    {
        var program = ProgramHeader + """
            new Helper().SwaggerDoc("v1", new OpenApiInfo { Title = "Helper", Version = "1" });
            SwaggerGenOptions other = Factory.Make();
            other.AddSecurityDefinition("Other", Scheme("X-Other"));
            builder.Build().Run();

            sealed class Helper
            {
                public void SwaggerDoc(string name, OpenApiInfo info) { }
            }

            static class Factory
            {
                public static SwaggerGenOptions Make() => new();
            }
            """;

        var (document, diagnostics) = TraceBuild.WithProgram(Dll, program);

        TraceBuild.Text(document, "/info/title").Should().NotBe("Helper");
        TraceBuild.SchemeNames(document).Should().NotContain("Other");
        diagnostics.NotApplied().Should().BeEmpty();
    }

    // =========================================================================
    // A helper called from several places (M062)
    // =========================================================================

    private const string Helper = """

        static class Setup
        {
            public static void Add(IServiceCollection services, string scheme, string header, JsonNamingPolicy policy)
            {
                services.AddSwaggerGen(c => c.AddSecurityDefinition(scheme, new OpenApiSecurityScheme
                {
                    Type = SecuritySchemeType.ApiKey,
                    In = ParameterLocation.Header,
                    Name = header,
                }));
                services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.PropertyNamingPolicy = policy);
            }
        }
        """;

    private const string JsonHeader = "using System.Text.Json;\n";

    /// <summary>A fixture with a controller: the JSON policy of the controllers is seen on <c>ItemDto</c>.</summary>
    private static readonly string ControllersDll = TestPaths.FixtureDll("RegistrationScopeApi");

    private const string ControllersHeader = """
        using System.Text.Json;
        using Microsoft.OpenApi;
        using Swashbuckle.AspNetCore.SwaggerGen;

        var builder = WebApplication.CreateBuilder(args);
        var flag = builder.Environment.IsDevelopment();

        """;

    private const string ControllersFooter = """

        var app = builder.Build();
        app.MapControllers();
        app.Run();
        """;

    [Fact]
    public void HelperCalledTwiceWithOtherArguments_GivesTwoSetsOfActions()
    {
        // (а) two schemes of two names; the JSON policy of the second call (the last write wins).
        var program = ControllersHeader + """
            Setup.Add(builder.Services, "First", "X-First", JsonNamingPolicy.SnakeCaseLower);
            Setup.Add(builder.Services, "Second", "X-Second", JsonNamingPolicy.KebabCaseLower);
            """ + ControllersFooter + Helper;

        var (document, diagnostics) = TraceBuild.WithProgram(ControllersDll, program);

        TraceBuild.Text(document, "/components/securitySchemes/First/name").Should().Be("X-First");
        TraceBuild.Text(document, "/components/securitySchemes/Second/name").Should().Be("X-Second");
        TraceBuild.At(document, "/components/schemas/ItemDto/properties/item-id").Should().NotBeNull();
        diagnostics.OfCode(ExtractionDiagnosticCodes.JsonOptionsNonLiteralSetting).Should().BeEmpty();
    }

    [Fact]
    public void HelperCalledTwiceWithOneName_KeepsTheFirstAndWarnsOfTheSecond()
    {
        // (б) the fields of the first call, duplicate-scheme for the second; the JSON policy of the second call.
        var program = ControllersHeader + """
            Setup.Add(builder.Services, "S", "X-First", JsonNamingPolicy.SnakeCaseLower);
            Setup.Add(builder.Services, "S", "X-Second", JsonNamingPolicy.KebabCaseLower);
            """ + ControllersFooter + Helper;

        var (document, diagnostics) = TraceBuild.WithProgram(ControllersDll, program);

        TraceBuild.Text(document, "/components/securitySchemes/S/name").Should().Be("X-First");
        diagnostics.OfCode(ExtractionDiagnosticCodes.SecurityDuplicateScheme).Should().ContainSingle()
            .Which.Subjects.Should().Equal("S");
        TraceBuild.At(document, "/components/schemas/ItemDto/properties/item-id").Should().NotBeNull();
    }

    [Fact]
    public void HelperCalledFirstUnderAConditionThenAlways_WarnsAtTheConditionalCallOnly()
    {
        // (в) the key of the summary knows the condition of the call: one warning, at the conditional call; the
        // conditional definition of S comes first and S stays unknown (ПР-6).
        var program = JsonHeader + ProgramHeader + """
            if (flag) { Setup.Add(builder.Services, "S", "X-S", JsonNamingPolicy.SnakeCaseLower); } // conditional call
            Setup.Add(builder.Services, "S", "X-S", JsonNamingPolicy.SnakeCaseLower);
            builder.Build().Run();
            """ + Helper;

        var (document, diagnostics) = TraceBuild.WithProgram(Dll, program);

        diagnostics.NotApplied().Select(d => d.SourceLocation).Distinct().Should().Equal(ProgramLine(program, "// conditional call"));
        TraceBuild.SchemeNames(document).Should().NotContain("S");
    }

    // =========================================================================
    // Calls of the project without a symbol (M105)
    // =========================================================================

    /// <summary>
    /// The usings the implicit ones of the project would give for the host: without them the receiver chain
    /// of every call would hold an error of the binding class, and the reason of a link would be binding.
    /// </summary>
    // No factory of schemes is appended: these programs declare types, and a local function after a type
    // declaration is not C#; TraceBuild writes each Scheme("X-…") as its creation.
    private const string HostUsings = "using Microsoft.AspNetCore.Builder;\nusing Microsoft.Extensions.DependencyInjection;\nusing Microsoft.Extensions.Hosting;\n";

    public static TheoryData<string> ResolvedWithoutSymbol => new()
    {
        // an extension with this, called as x.M(…)
        """
        builder.Services.AddSwaggerGen(c => c.AddTestScheme("Ext"));
        builder.Build().Run();
        static class SchemeExtensions { public static void AddTestScheme(this SwaggerGenOptions c, string name) => c.AddSecurityDefinition(name, Scheme("X-Ext")); }
        """,
        // a static method of the type named by the receiver
        """
        builder.Services.AddSwaggerGen(c => Statics.AddTestScheme(c));
        builder.Build().Run();
        static class Statics { public static void AddTestScheme(SwaggerGenOptions c) => c.AddSecurityDefinition("Static", Scheme("X-Static")); }
        """,
        // a local function for M(…)
        """
        builder.Services.AddSwaggerGen(c => AddTestScheme(c));
        builder.Build().Run();
        static void AddTestScheme(SwaggerGenOptions c) => c.AddSecurityDefinition("Local", Scheme("X-Local"));
        """,
        // an omitted optional argument
        """
        builder.Services.AddSwaggerGen(c => Optional.AddTestScheme(c));
        builder.Build().Run();
        static class Optional { public static void AddTestScheme(SwaggerGenOptions c, string header = "X-Optional") => c.AddSecurityDefinition("Optional", Scheme("X-Optional")); }
        """,
        // params
        """
        builder.Services.AddSwaggerGen(c => Params.AddTestScheme(c, "a", "b"));
        builder.Build().Run();
        static class Params { public static void AddTestScheme(SwaggerGenOptions c, params string[] extra) => c.AddSecurityDefinition("Params", Scheme("X-Params")); }
        """,
    };

    [Theory]
    [MemberData(nameof(ResolvedWithoutSymbol))]
    public void CallOfTheProjectWithoutASymbol_IsResolvedByItsOneFittingDeclaration(string statements)
    {
        var (document, diagnostics) = TraceBuild.WithProgramWithoutPdb(Dll, HostUsings + ProgramHeader + statements);

        TraceBuild.SchemeNames(document).Should().ContainSingle(n => n != "C_Unconditional", TraceBuild.Seen(diagnostics));
        diagnostics.NotApplied().Should().BeEmpty();
    }

    public static TheoryData<string> NotResolvedWithoutSymbol => new()
    {
        // an extra argument: no declaration fits
        """
        builder.Services.AddSwaggerGen(c => Extra.AddTestScheme(c, "too many")); // call
        builder.Build().Run();
        static class Extra { public static void AddTestScheme(SwaggerGenOptions c) => c.AddSecurityDefinition("Extra", Scheme("X-Extra")); }
        """,
        // an extension on the options with an extra argument: no declaration fits (Ф13)
        """
        builder.Services.AddSwaggerGen(c => c.AddTestScheme("too", "many")); // call
        builder.Build().Run();
        static class Receiver { public static void AddTestScheme(this SwaggerGenOptions c) => c.AddSecurityDefinition("Receiver", Scheme("X-Receiver")); }
        """,
        // two declarations fit
        """
        builder.Services.AddSwaggerGen(c => c.AddTestScheme()); // call
        builder.Build().Run();
        static class First { public static void AddTestScheme(this SwaggerGenOptions c) => c.AddSecurityDefinition("First", Scheme("X-First")); }
        static class Second { public static void AddTestScheme(this SwaggerGenOptions c) => c.AddSecurityDefinition("Second", Scheme("X-Second")); }
        """,
    };

    [Theory]
    [MemberData(nameof(NotResolvedWithoutSymbol))]
    public void CallOfTheProjectWithoutAFittingDeclaration_GivesNoValueAndOneWarning(string statements)
    {
        var program = HostUsings + ProgramHeader + statements;

        var (document, diagnostics) = TraceBuild.WithProgramWithoutPdb(Dll, program);

        TraceBuild.SchemeNames(document).Should().NotContain(["Extra", "First", "Second", "Receiver"]);
        diagnostics.NotApplied().Should().ContainSingle(TraceBuild.Seen(diagnostics)).Which.SourceLocation.Should().Be(ProgramLine(program, "// call"));
        diagnostics.ReferencesIncomplete().SelectMany(d => d.Subjects).Should().NotContain("AddSecurityDefinition");
    }

    // =========================================================================
    // What stays on the entry point (M107)
    // =========================================================================

    private const string TagProgram = """
        using Microsoft.OpenApi;
        using Swashbuckle.AspNetCore.SwaggerGen;

        var builder = WebApplication.CreateBuilder(args);
        builder.Services.AddControllers();
        builder.Services.AddSwaggerGen(c => {{tags}});
        var app = builder.Build();
        app.MapControllers();
        app.Run();
        """;

    private const string TagHelper = """
        using Microsoft.OpenApi;
        using Swashbuckle.AspNetCore.SwaggerGen;

        static class Tags
        {
            public static void Add(SwaggerGenOptions c) =>
                c.AddTag(new OpenApiTag { Name = "Items", ExternalDocs = new OpenApiExternalDocs { Url = new Uri("https://docs.example.com/helper") } });
        }
        """;

    [Theory]
    [InlineData("c.AddTag(new OpenApiTag { Name = \"Items\", ExternalDocs = new OpenApiExternalDocs { Url = new Uri(\"https://docs.example.com/entry\") } })", "https://docs.example.com/entry")]
    [InlineData("Tags.Add(c)", null)]
    public void AddTag_IsReadInTheEntryPointOnly(string tags, string? url)
    {
        // M107: AddTag stays on the index of the entry point — the trace does not read it in a helper.
        var (document, _) = TraceBuild.WithProgram(TestPaths.FixtureDll("RegistrationScopeApi"), TagProgram.Replace("{{tags}}", tags), ("Tags.cs", TagHelper));

        var items = (TraceBuild.At(document, "/tags") as JsonArray ?? []).Single(t => t?["name"]?.GetValue<string>() == "Items");
        items!["externalDocs"]?["url"]?.GetValue<string>().Should().Be(url);
    }
}
