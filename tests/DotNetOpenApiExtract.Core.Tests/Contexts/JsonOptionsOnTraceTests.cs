using System.Text.Json.Nodes;
using AwesomeAssertions;
using DotNetOpenApiExtract.Core.Diagnostics;
using DotNetOpenApiExtract.Core.Tests.Harness;
using DotNetOpenApiExtract.Core.Tests.SourceAnalysis;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.OpenApi;
using DotNetOpenApiExtract.Core.SourceAnalysis;
using Xunit;
using static DotNetOpenApiExtract.Core.Tests.SourceAnalysis.Configuration.WalkHarness;

namespace DotNetOpenApiExtract.Core.Tests.Contexts;

/// <summary>
/// The JSON options of the two serialization contexts read from the trace of the configuration (US-4, ПР-5,
/// ПР-6): the context by the bound type of the options, the name of the options, the phases, the last
/// applied value, the converters in execution order, and the rule of <c>--naming-policy</c>. The policy is
/// seen on the property names: <c>ItemDto</c> of a controller (MVC) and <c>MinimalItemDto</c> of a typed
/// <c>IResult</c> (HTTP).
/// </summary>
public class JsonOptionsOnTraceTests
{
    private const string Header = """
        using System.Text.Json;
        using System.Text.Json.Serialization;
        using Microsoft.Extensions.Options;

        var builder = WebApplication.CreateBuilder(args);
        var flag = builder.Environment.IsDevelopment();

        """;

    private const string Footer = """

        var app = builder.Build();
        app.MapControllers();
        app.Run();
        """;

    /// <summary>The schema only the controllers (MVC) describe, and its property.</summary>
    private const string Mvc = "OrderSummaryHttp";

    /// <summary>The schema only a typed <c>IResult</c> (HTTP) describes, and its property.</summary>
    private const string Http = "HttpOnlyLabel";

    /// <summary>ModernApi built with <paramref name="body"/> as its Program.cs, the only file under the source root.</summary>
    private static (JsonNode Document, IReadOnlyList<ExtractionDiagnostic> Diagnostics) Build(
        string body, string extra = "", JsonNamingPolicy? namingPolicy = null)
    {
        using var root = new TempDirectory();
        File.WriteAllText(Path.Combine(root.Path, "Program.cs"), Header + body + Footer + extra);
        var (document, diagnostics) = VersionedDocumentHarness.BuildCollecting(onDiagnostic => new OpenApiDocumentOptions
        {
            AssemblyPath   = TestPaths.ModernApiDll,
            XmlPath        = TestPaths.ModernApiXml,
            SourceRoot     = root.Path,
            OpenApiVersion = OpenApiSpecVersion.OpenApi3_1,
            NamingPolicy   = namingPolicy,
            OnDiagnostic   = onDiagnostic,
        });
        return (JsonNode.Parse(document.SerializeAsJsonAsync(OpenApiSpecVersion.OpenApi3_1, CancellationToken.None).GetAwaiter().GetResult())!, diagnostics);
    }

    private const string Camel = "camelCase";
    private const string Snake = "snake_case";
    private const string SnakeUpper = "SNAKE_CASE";
    private const string Kebab = "kebab-case";

    /// <summary>The naming policy the one property of the schema <paramref name="schema"/> is written in.</summary>
    private static string ItemIdName(JsonNode document, string schema)
    {
        var name = (TraceBuild.At(document, $"/components/schemas/{schema}/properties") as JsonObject ?? []).Select(p => p.Key).Single();
        return name.Contains('_') ? (name == name.ToUpperInvariant() ? SnakeUpper : Snake)
            : name.Contains('-') ? Kebab
            : char.IsLower(name[0]) ? Camel
            : name;
    }

    private static List<ExtractionDiagnostic> JsonNotApplied(IEnumerable<ExtractionDiagnostic> diagnostics) =>
        diagnostics.NotApplied().Where(d => d.Feature == "json").ToList();

    // =========================================================================
    // The name of the options (M044)
    // =========================================================================

    [Fact]
    public void NamedRegistration_DoesNotTakeThePlaceOfTheWinner()
    {
        var (document, diagnostics) = Build("""
            builder.Services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase);
            builder.Services.Configure<Microsoft.AspNetCore.Mvc.JsonOptions>("internal", o => o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower);
            """);

        ItemIdName(document, Mvc).Should().Be(Camel);
        JsonNotApplied(diagnostics).Should().ContainSingle().Which.Subjects[0].Should().Be("foreign-name");
    }

    [Fact]
    public void JwtBearer_IsKeyedByItsOwnName()
    {
        var (document, _) = Build("""
            builder.Services.AddAuthentication().AddJwtBearer("MyScheme", o => o.Authority = "https://login.example.com");
            builder.Services.AddSwaggerGen();
            """);

        TraceBuild.SchemeNames(document).Should().Contain("MyScheme");
    }

    // =========================================================================
    // Two JsonOptions (M045)
    // =========================================================================

    [Fact]
    public void OneHelperForBothContexts_GivesEachContextItsPolicy()
    {
        var (document, _) = Build("""
            builder.Services.AddControllers().AddJsonOptions(o => Json.Apply(o.JsonSerializerOptions, JsonNamingPolicy.SnakeCaseLower));
            builder.Services.ConfigureHttpJsonOptions(o => Json.Apply(o.SerializerOptions, JsonNamingPolicy.KebabCaseLower));
            """, """

            static class Json
            {
                public static void Apply(JsonSerializerOptions options, JsonNamingPolicy policy) => options.PropertyNamingPolicy = policy;
            }
            """);

        ItemIdName(document, Mvc).Should().Be(Snake);
        ItemIdName(document, Http).Should().Be(Kebab);
    }

    [Fact]
    public void OptionsOfAnUnboundType_SetNeitherContext()
    {
        // JsonOptions without a using of its namespace: which of the two it is, is not known.
        var (document, diagnostics) = Build("""
            builder.Services.AddControllers();
            builder.Services.Configure<JsonOptions>(o => o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower);
            """);

        ItemIdName(document, Mvc).Should().Be(Camel);
        ItemIdName(document, Http).Should().Be(Camel);
        diagnostics.OfCode(ExtractionDiagnosticCodes.JsonOptionsNonLiteralSetting).Should().ContainSingle();
    }

    // =========================================================================
    // OptionsBuilder (M046)
    // =========================================================================

    [Theory]
    [InlineData("Configure")]
    [InlineData("PostConfigure")]
    public void AddOptionsConfigure_IsReadAsConfigure(string method)
    {
        var (document, _) = Build($$"""
            builder.Services.AddControllers();
            builder.Services.AddOptions<Microsoft.AspNetCore.Mvc.JsonOptions>().{{method}}(o => o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower);
            """);

        ItemIdName(document, Mvc).Should().Be(Snake);
    }

    [Fact]
    public void AddOptionsBind_IsNotApplied()
    {
        var (document, diagnostics) = Build("""
            builder.Services.AddControllers();
            builder.Services.AddOptions<Microsoft.AspNetCore.Mvc.JsonOptions>().Bind(builder.Configuration.GetSection("Json"));
            """);

        ItemIdName(document, Mvc).Should().Be(Camel);
        JsonNotApplied(diagnostics).Should().ContainSingle().Which.Subjects[0].Should().Be("section-binding");
    }

    // =========================================================================
    // Phases (M047)
    // =========================================================================

    [Theory]
    [InlineData("PostConfigure<Microsoft.AspNetCore.Mvc.JsonOptions>", "Configure<Microsoft.AspNetCore.Mvc.JsonOptions>", "JsonSerializerOptions", Mvc)]
    [InlineData("PostConfigureAll<Microsoft.AspNetCore.Mvc.JsonOptions>", "Configure<Microsoft.AspNetCore.Mvc.JsonOptions>", "JsonSerializerOptions", Mvc)]
    [InlineData("PostConfigure<Microsoft.AspNetCore.Http.Json.JsonOptions>", "Configure<Microsoft.AspNetCore.Http.Json.JsonOptions>", "SerializerOptions", Http)]
    public void PostConfigureBeforeConfigure_RunsAfterIt(string post, string configure, string member, string schema)
    {
        var (document, _) = Build($$"""
            builder.Services.AddControllers();
            builder.Services.{{post}}(o => o.{{member}}.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower);
            builder.Services.{{configure}}(o => o.{{member}}.PropertyNamingPolicy = JsonNamingPolicy.CamelCase);
            """);

        ItemIdName(document, schema).Should().Be(Snake);
    }

    [Fact]
    public void ConfigureAllAndPostConfigureAll_SetTheJsonOfTheirContext()
    {
        // M106 (б): …All are read like Configure and PostConfigure; PostConfigureAll runs after ConfigureAll.
        var (document, _) = Build("""
            builder.Services.AddControllers();
            builder.Services.PostConfigureAll<Microsoft.AspNetCore.Http.Json.JsonOptions>(o => o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseUpper);
            builder.Services.ConfigureAll<Microsoft.AspNetCore.Http.Json.JsonOptions>(o => o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.KebabCaseLower);
            """);

        ItemIdName(document, Http).Should().Be(SnakeUpper);
    }

    [Fact]
    public void PostConfigureOptionsClass_RunsAfterEveryConfigure()
    {
        var (document, _) = Build("""
            builder.Services.AddTransient<IPostConfigureOptions<Microsoft.AspNetCore.Mvc.JsonOptions>, PostJson>();
            builder.Services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase);
            """, """

            sealed class PostJson : IPostConfigureOptions<Microsoft.AspNetCore.Mvc.JsonOptions>
            {
                public void PostConfigure(string? name, Microsoft.AspNetCore.Mvc.JsonOptions o) => o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
            }
            """);

        ItemIdName(document, Mvc).Should().Be(Snake);
    }

    [Fact]
    public void OptionsClassRegisteredTwice_IsReadAtEachRegistration()
    {
        var (document, _) = Build("""
            builder.Services.AddControllers();
            builder.Services.ConfigureOptions<SnakeJson>();
            builder.Services.Configure<Microsoft.AspNetCore.Mvc.JsonOptions>(o => o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.KebabCaseLower);
            builder.Services.ConfigureOptions<SnakeJson>();
            """, """

            sealed class SnakeJson : IConfigureOptions<Microsoft.AspNetCore.Mvc.JsonOptions>
            {
                public void Configure(Microsoft.AspNetCore.Mvc.JsonOptions o) => o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
            }
            """);

        ItemIdName(document, Mvc).Should().Be(Snake);
    }

    // =========================================================================
    // --naming-policy (M048)
    // =========================================================================

    [Fact]
    public void OnlyAnUnappliedWrite_LetsTheFlagStandIn()
    {
        // (а)
        var (document, _) = Build("""
            builder.Services.AddControllers().AddJsonOptions(o => { if (flag) o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower; });
            """, namingPolicy: JsonNamingPolicy.KebabCaseLower);

        ItemIdName(document, Mvc).Should().Be(Kebab);
    }

    [Fact]
    public void AnAppliedSettingOfAnotherFieldOrContext_KeepsTheFlagOut()
    {
        // (б)
        var (document, _) = Build("""
            builder.Services.AddControllers();
            builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.WriteIndented = true);
            """, namingPolicy: JsonNamingPolicy.KebabCaseLower);

        ItemIdName(document, Mvc).Should().Be(Camel);
    }

    [Fact]
    public void PolicyLostByAnUnappliedWrite_IsTheDefault_WithOneWarning()
    {
        // (в)
        var (document, diagnostics) = Build("""
            builder.Services.AddControllers().AddJsonOptions(o =>
            {
                o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
                if (flag) { o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.KebabCaseUpper; }
            });
            """, namingPolicy: JsonNamingPolicy.KebabCaseLower);

        ItemIdName(document, Mvc).Should().Be(Camel);
        JsonNotApplied(diagnostics).Should().ContainSingle().Which.Message.Should().Contain("--naming-policy");
        diagnostics.OfCode(ExtractionDiagnosticCodes.JsonOptionsNonLiteralSetting).Should().BeEmpty();
    }

    [Fact]
    public void AppliedSettingInAHelperOutsideTheEntryPoint_KeepsTheFlagOut()
    {
        // (г)
        var (document, _) = Build("""
            builder.Services.AddControllers().AddJsonOptions(o => Json.Indent(o.JsonSerializerOptions));
            """, """

            static class Json
            {
                public static void Indent(JsonSerializerOptions options) => options.WriteIndented = true;
            }
            """, namingPolicy: JsonNamingPolicy.KebabCaseLower);

        ItemIdName(document, Mvc).Should().Be(Camel);
    }

    [Fact]
    public void OnlyAnUnappliedWriteOutsideTheEntryPoint_LetsTheFlagStandIn()
    {
        // (д)
        var (document, _) = Build("""
            builder.Services.AddControllers().AddJsonOptions(o => Json.Maybe(o.JsonSerializerOptions, flag));
            """, """

            static class Json
            {
                public static void Maybe(JsonSerializerOptions options, bool on)
                {
                    if (on) { options.WriteIndented = true; }
                }
            }
            """, namingPolicy: JsonNamingPolicy.KebabCaseLower);

        ItemIdName(document, Mvc).Should().Be(Kebab);
    }

    // =========================================================================
    // The last value wins (M049)
    // =========================================================================

    [Fact]
    public void ConditionalWriteAfterTheUnconditional_MakesItUnknown_TheNextUnconditionalSetsItAgain()
    {
        var (unknown, diagnostics) = Build("""
            builder.Services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower);
            if (flag) { builder.Services.Configure<Microsoft.AspNetCore.Mvc.JsonOptions>(o => o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.KebabCaseLower); }
            """);
        var (again, _) = Build("""
            builder.Services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower);
            if (flag) { builder.Services.Configure<Microsoft.AspNetCore.Mvc.JsonOptions>(o => o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.KebabCaseLower); }
            builder.Services.Configure<Microsoft.AspNetCore.Mvc.JsonOptions>(o => o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseUpper);
            """);

        ItemIdName(unknown, Mvc).Should().Be(Camel);
        JsonNotApplied(diagnostics).Should().ContainSingle();
        ItemIdName(again, Mvc).Should().Be(SnakeUpper);
    }

    [Fact]
    public void ForeignNameAfterTheUnconditional_KeepsItsValue()
    {
        var (document, _) = Build("""
            builder.Services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower);
            builder.Services.Configure<Microsoft.AspNetCore.Mvc.JsonOptions>("other", o => o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.KebabCaseLower);
            """);

        ItemIdName(document, Mvc).Should().Be(Snake);
    }

    [Fact]
    public void UnappliedConverter_IsNotAdded_AppliedOnesChangeInExecutionOrder()
    {
        const string source = """
            var builder = WebApplication.CreateBuilder(args);
            var flag = args.Length > 0;
            builder.Services.AddControllers().AddJsonOptions(o =>
            {
                if (flag) { o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower)); }
                o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower));
                o.JsonSerializerOptions.Converters.Insert(0, new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
            });
            """;
        var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest));
        var compilation = CSharpCompilation.Create("InMemory", [tree], options: new CSharpCompilationOptions(OutputKind.ConsoleApplication));
        var context = new SourceAnalysisContext(new SourceCompilationResult(string.Empty, compilation, [tree]), tree.GetCompilationUnitRoot());

        var mvc = Core.Extraction.JsonOptionsExtractor.Extract(context, _ => { }).Mvc;

        mvc.GlobalConverterEnumNamingPolicies.Select(p => p?.Policy).Should().Equal(JsonNamingPolicy.CamelCase, JsonNamingPolicy.SnakeCaseLower);
    }

    [Theory]
    [InlineData("Json.Twice(o.JsonSerializerOptions); Json.Twice(o.JsonSerializerOptions);", 2)]
    [InlineData("Json.Twice(o.JsonSerializerOptions); Json.Twice(o.JsonSerializerOptions); Json.Drop(o.JsonSerializerOptions); Json.Drop(o.JsonSerializerOptions);", 0)]
    public void HelperCalledTwice_ChangesTheConvertersAtEachCall(string calls, int count)
    {
        // Р-2 (Ф1): converters are added in execution order — the second call of the helper adds again, and two
        // removals by index remove two.
        var source = """
            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddControllers().AddJsonOptions(o => { CALLS });

            static class Json
            {
                public static void Twice(JsonSerializerOptions options) => options.Converters.Add(new JsonStringEnumConverter());
                public static void Drop(JsonSerializerOptions options) => options.Converters.RemoveAt(0);
            }
            """.Replace("CALLS", calls);
        var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest));
        var compilation = CSharpCompilation.Create("InMemory", [tree], options: new CSharpCompilationOptions(OutputKind.ConsoleApplication));
        var context = new SourceAnalysisContext(new SourceCompilationResult(string.Empty, compilation, [tree]), tree.GetCompilationUnitRoot());

        var mvc = Core.Extraction.JsonOptionsExtractor.Extract(context, _ => { }).Mvc;

        mvc.GlobalConverterTypeNames.Should().HaveCount(count);
    }

    [Fact]
    public void UnreadRegistrationAfterTheUnconditional_MakesThePolicyUnknown()
    {
        // ПР-6 (Ф2): a registration of the MVC options whose writes are not seen may set the policy.
        var (document, _) = Build("""
            builder.Services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower);
            Action<Microsoft.AspNetCore.Mvc.JsonOptions> configure = o => o.JsonSerializerOptions.WriteIndented = true;
            configure = o => o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.KebabCaseLower;
            builder.Services.Configure<Microsoft.AspNetCore.Mvc.JsonOptions>(configure);
            """);

        ItemIdName(document, Mvc).Should().Be(Camel);
    }

    [Fact]
    public void ForeignRegistrationAfterAnEarlyProvider_DoesNotAffectTheOptionsOfTheHost()
    {
        // ПР-5, ПР-7 (Ф6): the MVC options of the host are configured before the provider is built; the
        // registration after it is on another collection and does not reach them, so they are seen complete.
        var (document, diagnostics) = Build("""
            builder.Services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower);
            _ = builder.Services.BuildServiceProvider();
            new ServiceCollection().AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.KebabCaseLower);
            """);

        ItemIdName(document, Mvc).Should().Be(Snake);
        diagnostics.NotApplied().Should().NotContain(d => d.Subjects[0] == "early-read");
    }

    [Fact]
    public void ClassOfTwoOptionsTypes_KeepsTheOneThatIsNotDeferred()
    {
        // US-8 «осознанно отложено» (Ф9): the options of AddOpenApi are deferred, the MVC JSON options the same
        // class configures are read.
        var (document, _) = Build("""
            builder.Services.AddControllers();
            builder.Services.ConfigureOptions<Both>();
            """, """

            sealed class Both : IConfigureOptions<Microsoft.AspNetCore.Mvc.JsonOptions>, IConfigureOptions<Microsoft.AspNetCore.OpenApi.OpenApiOptions>
            {
                public void Configure(Microsoft.AspNetCore.Mvc.JsonOptions o) => o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
                public void Configure(Microsoft.AspNetCore.OpenApi.OpenApiOptions o) { }
            }
            """);

        ItemIdName(document, Mvc).Should().Be(Snake);
    }

    [Fact]
    public void ClassOfTwoOptionsTypes_WithBinding_KeepsTheOneThatIsNotDeferred()
    {
        // The same with every input of binding: the interfaces of the class are read by its symbol.
        var (document, _) = TraceBuild.WithProgram(TestPaths.FixtureDll("ReferencesFormsApi"), """
            using System.Text.Json;
            using Microsoft.AspNetCore.OpenApi;
            using Microsoft.Extensions.Options;

            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddControllers();
            builder.Services.ConfigureOptions<Both>();
            var app = builder.Build();
            app.MapControllers();
            app.Run();

            sealed class Both : IConfigureOptions<Microsoft.AspNetCore.Mvc.JsonOptions>, IConfigureOptions<OpenApiOptions>
            {
                public void Configure(Microsoft.AspNetCore.Mvc.JsonOptions o) => o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
                public void Configure(OpenApiOptions o) { }
            }
            """);

        TraceBuild.At(document, "/components/schemas/ItemDto/properties/item_id").Should().NotBeNull();
    }

    [Theory]
    [InlineData("var c = new JsonStringEnumConverter(); o.JsonSerializerOptions.Converters.Add(c); o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()); o.JsonSerializerOptions.Converters.Remove(c);", 1, false)]
    [InlineData("o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()); o.JsonSerializerOptions.Converters.Remove(new JsonStringEnumConverter());", 0, true)]
    public void RemoveOfAConverter_IsByReference_ANewInstanceLeavesThemUnknown(string statements, int count, bool warned)
    {
        // Ф10: JsonConverter is compared by reference — Remove(c) removes the converter added through c; what
        // Remove(new X()) removes cannot be told, so the converters are left out with one warning.
        var source = """
            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddControllers().AddJsonOptions(o => { STATEMENTS });
            """.Replace("STATEMENTS", statements);
        var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest));
        var compilation = CSharpCompilation.Create("InMemory", [tree], options: new CSharpCompilationOptions(OutputKind.ConsoleApplication));
        var context = new SourceAnalysisContext(new SourceCompilationResult(string.Empty, compilation, [tree]), tree.GetCompilationUnitRoot());
        var diagnostics = new List<ExtractionDiagnostic>();

        var mvc = Core.Extraction.JsonOptionsExtractor.Extract(context, diagnostics.Add).Mvc;

        mvc.GlobalConverterTypeNames.Should().HaveCount(count);
        diagnostics.Any(d => d.Code == ExtractionDiagnosticCodes.JsonOptionsNonLiteralSetting).Should().Be(warned);
    }

    [Fact]
    public void AppliedSettingOfTheJsonOptionsThemselves_KeepsTheFlagOut()
    {
        // US-4 «ни одной применённой настройки JSON (любой)» (Ф14): a property of JsonOptions itself counts.
        var (document, _) = Build("""
            builder.Services.AddControllers().AddJsonOptions(o => o.AllowInputFormatterExceptionMessages = false);
            """, namingPolicy: JsonNamingPolicy.KebabCaseLower);

        ItemIdName(document, Mvc).Should().Be(Camel);
    }

    [Theory]
    [InlineData("Json.A(json); json.Converters.Clear(); Json.A(json);", new[] { "FirstConverter" })]
    [InlineData("Json.A(json); Json.B(json); json.Converters.RemoveAt(0); Json.A(json);", new[] { "SecondConverter", "FirstConverter" })]
    public void HelperRepeatedAroundOtherChanges_ChangesTheConvertersInTheOrderTheyRun(string calls, string[] converters)
    {
        // Table of consumers «конвертеры — в порядке исполнения», Р-2 (Р1): one alias of the serializer options,
        // a helper called twice with other changes between its calls.
        var source = """
            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddControllers().AddJsonOptions(o => { var json = o.JsonSerializerOptions; CALLS });

            static class Json
            {
                public static void A(JsonSerializerOptions options) => options.Converters.Add(new FirstConverter());
                public static void B(JsonSerializerOptions options) => options.Converters.Add(new SecondConverter());
            }
            """.Replace("CALLS", calls);
        var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest));
        var compilation = CSharpCompilation.Create("InMemory", [tree], options: new CSharpCompilationOptions(OutputKind.ConsoleApplication));
        var context = new SourceAnalysisContext(new SourceCompilationResult(string.Empty, compilation, [tree]), tree.GetCompilationUnitRoot());

        var mvc = Core.Extraction.JsonOptionsExtractor.Extract(context, _ => { }).Mvc;

        mvc.GlobalConverterTypeNames.Select(n => n.Split('.').Last()).Should().Equal(converters);
    }

    [Fact]
    public void HelperAddingAConverterOfAnUnknownPolicyTwice_ReportsEachRunToTheSubscriber()
    {
        // US-4 «предупреждение — подписчику» (Р7): each run of the helper reports its warning to the subscriber
        // it was given, as two calls in a row do; none goes past it.
        const string source = """
            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddControllers().AddJsonOptions(o => { var json = o.JsonSerializerOptions; Json.Add(json); Json.Add(json); });

            static class Json
            {
                public static void Add(JsonSerializerOptions options) => options.Converters.Add(new JsonStringEnumConverter(Policies.Pick()));
            }
            """;
        var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest));
        var compilation = CSharpCompilation.Create("InMemory", [tree], options: new CSharpCompilationOptions(OutputKind.ConsoleApplication));
        var context = new SourceAnalysisContext(new SourceCompilationResult(string.Empty, compilation, [tree]), tree.GetCompilationUnitRoot());
        var diagnostics = new List<ExtractionDiagnostic>();

        var mvc = Core.Extraction.JsonOptionsExtractor.Extract(context, diagnostics.Add).Mvc;

        mvc.GlobalConverterTypeNames.Should().HaveCount(2);
        diagnostics.Where(d => d.Code == ExtractionDiagnosticCodes.JsonOptionsUnknownConverterNamingPolicy).Should().HaveCount(2);
    }

    [Fact]
    public void UnreadRegistration_GivesOneWarningOfTheJsonNamingTheFlag()
    {
        // US-4, ПР-9 (Р9): a registration of the MVC JSON options whose writes are not seen gives one warning of
        // the area json, which names the flag that sets the policy it may leave unknown.
        var (_, diagnostics) = Build("""
            Action<Microsoft.AspNetCore.Mvc.JsonOptions> configure = o => o.JsonSerializerOptions.WriteIndented = true;
            configure = o => o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.KebabCaseLower;
            builder.Services.Configure<Microsoft.AspNetCore.Mvc.JsonOptions>(configure);
            """);

        var warning = diagnostics.NotApplied().Should().ContainSingle(TraceBuild.Seen(diagnostics)).Subject;
        warning.Feature.Should().Be("json");
        warning.Subjects.Should().Equal("unreadable-delegate", "Configure");
        warning.Message.Should().Contain("--naming-policy");
    }

    [Fact]
    public void NamedConfigureWithAPostConfigureOfTheSameOptions_ReadsThePostConfigure()
    {
        // US-4, US-8 (Р11): only the named Configure of the class is deferred; its PostConfigure of the same MVC
        // JSON options is a phase of its own and is read.
        var (document, _) = TraceBuild.WithProgram(TestPaths.FixtureDll("ReferencesFormsApi"), """
            using System.Text.Json;
            using Microsoft.Extensions.Options;

            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddControllers();
            builder.Services.ConfigureOptions<Phases>();
            var app = builder.Build();
            app.MapControllers();
            app.Run();

            sealed class Phases : IConfigureNamedOptions<Microsoft.AspNetCore.Mvc.JsonOptions>, IPostConfigureOptions<Microsoft.AspNetCore.Mvc.JsonOptions>
            {
                public void Configure(Microsoft.AspNetCore.Mvc.JsonOptions o) => Configure(Options.DefaultName, o);
                public void Configure(string? name, Microsoft.AspNetCore.Mvc.JsonOptions o) => o.JsonSerializerOptions.WriteIndented = true;
                public void PostConfigure(string? name, Microsoft.AspNetCore.Mvc.JsonOptions o) => o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
            }
            """);

        TraceBuild.At(document, "/components/schemas/ItemDto/properties/item_id").Should().NotBeNull();
    }

    [Theory]
    // Р12: a straight alias names the same object — the first converter is removed, the second stays
    [InlineData("var a = new FirstConverter(); var b = new SecondConverter(); json.Converters.Add(a); json.Converters.Add(b); var alias = a; json.Converters.Remove(alias);", new[] { "SecondConverter" }, false)]
    // Р12: the variable is written again before the removal — which object it holds is not proved
    [InlineData("var c = new FirstConverter(); json.Converters.Add(c); c = new FirstConverter(); json.Converters.Remove(c);", new string[0], true)]
    // Р12: the variable is written again before it is added
    [InlineData("var c = new FirstConverter(); c = new SecondConverter(); json.Converters.Add(c);", new string[0], true)]
    // Р13: after a removal the tool cannot follow, a later Add is not the first converter
    [InlineData("json.Converters.Add(new FirstConverter()); json.Converters.Remove(Holder.Instance); json.Converters.Add(new SecondConverter());", new string[0], true)]
    // Р13: Clear makes the list known again
    [InlineData("json.Converters.Add(new FirstConverter()); json.Converters.Remove(Holder.Instance); json.Converters.Clear(); json.Converters.Add(new SecondConverter());", new[] { "SecondConverter" }, true)]
    public void ConverterOfAVariable_IsTheObjectItHoldsAtTheCall_AndAnUnfollowedChangeLeavesTheListUnknown(string statements, string[] converters, bool warned)
    {
        // Table of consumers «конвертеры — в порядке исполнения»; JsonConverter is compared by reference.
        var source = """
            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddControllers().AddJsonOptions(o => { var json = o.JsonSerializerOptions; STATEMENTS });

            static class Holder
            {
                public static System.Text.Json.Serialization.JsonConverter Instance = new FirstConverter();
            }
            """.Replace("STATEMENTS", statements);
        var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest));
        var compilation = CSharpCompilation.Create("InMemory", [tree], options: new CSharpCompilationOptions(OutputKind.ConsoleApplication));
        var context = new SourceAnalysisContext(new SourceCompilationResult(string.Empty, compilation, [tree]), tree.GetCompilationUnitRoot());
        var diagnostics = new List<ExtractionDiagnostic>();

        var mvc = Core.Extraction.JsonOptionsExtractor.Extract(context, diagnostics.Add).Mvc;

        mvc.GlobalConverterTypeNames.Select(n => n.Split('.').Last()).Should().Equal(converters);
        var warnings = diagnostics.Where(d => d.Code == ExtractionDiagnosticCodes.JsonOptionsNonLiteralSetting).ToList();
        warnings.Should().HaveCount(warned ? 1 : 0);
        warnings.Should().AllSatisfy(w => w.SourceLocation.Should().NotBeNullOrEmpty());
    }

    [Theory]
    [InlineData("""
        builder.Services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new FirstConverter()));
        builder.Services.Configure<Microsoft.AspNetCore.Mvc.JsonOptions>(configure);
        """, new string[0])]
    [InlineData("""
        builder.Services.Configure<Microsoft.AspNetCore.Mvc.JsonOptions>(configure);
        builder.Services.AddControllers().AddJsonOptions(o => { o.JsonSerializerOptions.Converters.Clear(); o.JsonSerializerOptions.Converters.Add(new FirstConverter()); });
        """, new[] { "FirstConverter" })]
    public void UnreadRegistration_LeavesTheConvertersUnknownUntilAClear(string statements, string[] converters)
    {
        // ПР-6 (Р14): a registration of the MVC JSON options whose writes are not seen may change the converters —
        // after it the list is unknown, and only a Clear makes it known again.
        var source = """
            var builder = WebApplication.CreateBuilder(args);
            Action<Microsoft.AspNetCore.Mvc.JsonOptions> configure = o => o.JsonSerializerOptions.WriteIndented = true;
            configure = o => o.JsonSerializerOptions.Converters.Add(new SecondConverter());
            STATEMENTS
            """.Replace("STATEMENTS", statements);
        var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest));
        var compilation = CSharpCompilation.Create("InMemory", [tree], options: new CSharpCompilationOptions(OutputKind.ConsoleApplication));
        var context = new SourceAnalysisContext(new SourceCompilationResult(string.Empty, compilation, [tree]), tree.GetCompilationUnitRoot());

        var mvc = Core.Extraction.JsonOptionsExtractor.Extract(context, _ => { }).Mvc;

        mvc.GlobalConverterTypeNames.Select(n => n.Split('.').Last()).Should().Equal(converters);
    }
}
