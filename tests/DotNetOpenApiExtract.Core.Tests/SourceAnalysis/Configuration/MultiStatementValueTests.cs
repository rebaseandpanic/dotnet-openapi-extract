using System.Text.Json;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using DotNetOpenApiExtract.Core.Diagnostics;
using DotNetOpenApiExtract.Core.SourceAnalysis;
using DotNetOpenApiExtract.Core.Tests.Harness;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.OpenApi;
using Xunit;
using static DotNetOpenApiExtract.Core.Tests.SourceAnalysis.Configuration.WalkHarness;

namespace DotNetOpenApiExtract.Core.Tests.SourceAnalysis.Configuration;

/// <summary>
/// A value built in several statements (US-5) and the moment it is observed at (ПР-7), by the document they give:
/// an object a registration receives is read as the configuration leaves it, a replaced variable does not change
/// it, a variable a delegate captures is read in its last value, an argument of a method of the project in its
/// value at the call. A value the walk cannot compute is not written, with the code of its area at the place that
/// made it unknown, and leaves what it does not touch computed (R-12). An early read of the options makes the
/// fields unknown with one <c>document.configuration-not-applied</c> and no code of the area.
/// </summary>
public class MultiStatementValueTests
{
    private static readonly string SwaggerDll = ConditionalFormsFixture.Dll;

    /// <summary>The Program.cs of the Swashbuckle fixture: <paramref name="body"/> in the delegate of <c>AddSwaggerGen</c>, <paramref name="after"/> at the end.</summary>
    private static string InSwaggerGen(string body, string after = "") => ProgramHeader + "builder.Services.AddSwaggerGen(c =>\n{\n" + body + "\n});\nbuilder.Build().Run();\n" + after;

    private const string KeyScheme =
        """c.AddSecurityDefinition("K", new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "X-K" });""";

    private static readonly string[] AreaCodes =
    [
        ExtractionDiagnosticCodes.DocumentMetadataNotStatic, ExtractionDiagnosticCodes.SecuritySchemeNotStatic,
        ExtractionDiagnosticCodes.SecuritySchemeFieldNotStatic, ExtractionDiagnosticCodes.JsonOptionsNonLiteralSetting,
    ];

    // =========================================================================
    // M074 · US-5 приёмка 1, ИНВ-1 (е)
    // =========================================================================

    [Fact]
    public void InfoAndSchemeBuiltInSeveralStatements_AreWrittenWithEveryValue()
    {
        var program = InSwaggerGen("""
            var info = new OpenApiInfo { Title = "MyApi" };
            info.Version = "1.0";
            c.SwaggerDoc("v1", info);
            var scheme = new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header };
            scheme.Name = "X-Api-Key";
            c.AddSecurityDefinition("ApiKey", scheme);
            """);

        var (document, diagnostics) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.Text(document, "/info/title").Should().Be("MyApi");
        TraceBuild.Text(document, "/info/version").Should().Be("1.0");
        TraceBuild.Text(document, "/components/securitySchemes/ApiKey/name").Should().Be("X-Api-Key");
        diagnostics.Where(d => AreaCodes.Contains(d.Code)).Should().BeEmpty(TraceBuild.Seen(diagnostics));
    }

    // =========================================================================
    // M075 · US-5, ПР-7: the reference against the variable
    // =========================================================================

    public static TheoryData<string, string, string, string> ReferenceForms => new()
    {
        {
            "write after the registration",
            """
            var info = new OpenApiInfo { Title = "MyApi" };
            c.SwaggerDoc("v1", info);
            info.Version = "1.0";
            """,
            "/info/version", "1.0"
        },
        {
            "variable replaced after the registration",
            """
            var info = new OpenApiInfo { Title = "A", Version = "1" };
            c.SwaggerDoc("v1", info);
            info = new OpenApiInfo { Title = "B", Version = "1" };
            """,
            "/info/title", "A"
        },
        {
            "conditional goto, a write it skips, then a write after its label",
            """
            var info = new OpenApiInfo { Title = "T" };
            c.SwaggerDoc("v1", info);
            if (flag) goto done;
            info.Version = "2";
            done:
            info.Version = "3";
            """,
            "/info/version", "3"
        },
        {
            "conditional write, then an unconditional one",
            """
            var info = new OpenApiInfo { Title = "T" };
            c.SwaggerDoc("v1", info);
            if (flag) info.Version = "2";
            info.Version = "3";
            """,
            "/info/version", "3"
        },
    };

    [Theory]
    [MemberData(nameof(ReferenceForms))]
    public void RegisteredObject_IsReadAsTheConfigurationLeavesIt(string form, string body, string pointer, string expected)
    {
        var (document, diagnostics) = TraceBuild.WithProgram(SwaggerDll, InSwaggerGen(body));

        TraceBuild.Text(document, pointer).Should().Be(expected, form);
        diagnostics.Where(d => AreaCodes.Contains(d.Code)).Should().BeEmpty(TraceBuild.Seen(diagnostics));
    }

    // =========================================================================
    // M076 · US-5 «через метод», ПР-7 «аргумент в момент вызова»
    // =========================================================================

    [Fact]
    public void ObjectPassedToAMethod_IsReadThereAtTheCall_AndItsWritesAreSeenAfterTheReturn()
    {
        var program = InSwaggerGen("""
            var info = new OpenApiInfo { Title = "Caller" };
            Docs.Fill(info);
            c.SwaggerDoc("v1", info);
            info = new OpenApiInfo { Title = "Other", Version = "9", Description = "Other" };
            """, """
            static class Docs
            {
                public static void Fill(OpenApiInfo info)
                {
                    info.Version = "2";
                    info.Description = info.Title;
                }
            }
            """);

        var (document, _) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.Text(document, "/info/title").Should().Be("Caller");
        TraceBuild.Text(document, "/info/version").Should().Be("2");
        TraceBuild.Text(document, "/info/description").Should().Be("Caller");
    }

    [Fact]
    public void MethodCalledWithTwoObjectsOfOneShape_GivesEachItsOwnValue()
    {
        // US-5 «через метод» (changelog 2026-12-07): the body is walked anew at each call, so each object gets its own
        // contact; the write into b's contact after the calls leaves a's as Make wrote it.
        var program = InSwaggerGen("""
            var a = new OpenApiInfo { Title = "T", Version = "1" };
            var b = new OpenApiInfo { Title = "T", Version = "1" };
            Docs.Make(a);
            Docs.Make(b);
            b.Contact!.Name = "Second";
            c.SwaggerDoc("v1", a);
            c.AddSecurityDefinition(b.Contact.Name, new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "X-Key" });
            """, """
            static class Docs
            {
                public static void Make(OpenApiInfo info) => info.Contact = new OpenApiContact { Name = "Fresh" };
            }
            """);

        var (document, diagnostics) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.Text(document, "/info/contact/name").Should().Be("Fresh", TraceBuild.Seen(diagnostics));
        TraceBuild.SchemeNames(document).Should().Equal("Second");
    }

    // =========================================================================
    // M077 · US-5 «захват», ПР-7
    // =========================================================================

    [Fact]
    public void VariableCapturedByTheDelegate_IsReadInItsLastValue()
    {
        var (document, diagnostics) = BuildModernApi("""
            var policy = JsonNamingPolicy.CamelCase;
            builder.Services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.PropertyNamingPolicy = policy);
            policy = JsonNamingPolicy.SnakeCaseLower;
            """);

        PropertyName(document, "OrderSummaryHttp").Should().Contain("_");
        diagnostics.Where(d => AreaCodes.Contains(d.Code)).Should().BeEmpty(TraceBuild.Seen(diagnostics));
    }

    [Fact]
    public void CapturedVariableTheDelegateWrites_IsUnknown_AtTheWriteOfTheDelegate()
    {
        // US-5 «уход», ПР-7: the delegate runs after the configuration, and its write of the variable it captures is not
        // modeled — the policy the method gets is not computed: the default, with the warning of json at the write.
        const string body = """
            var policy = JsonNamingPolicy.CamelCase;
            builder.Services.AddControllers().AddJsonOptions(o =>
            {
                Json.Apply(o, policy);
                policy = JsonNamingPolicy.SnakeCaseLower; // MARK
            });
            """;
        var (document, diagnostics) = BuildModernApi(body, """
            static class Json
            {
                public static void Apply(Microsoft.AspNetCore.Mvc.JsonOptions o, JsonNamingPolicy policy) =>
                    o.JsonSerializerOptions.PropertyNamingPolicy = policy;
            }
            """);

        var name = PropertyName(document, "OrderSummaryHttp");
        name.Should().NotContain("_");
        char.IsLower(name[0]).Should().BeTrue(name);
        diagnostics.Should().Contain(d => d.Code == ExtractionDiagnosticCodes.JsonOptionsNonLiteralSetting
            && d.SourceLocation == ProgramLine(JsonHeader + body, "// MARK"), TraceBuild.Seen(diagnostics));
    }

    [Fact]
    public void CapturedNameOfTheDocument_IsItsLastValue_AndTheDeclarationsOfOneNameMakeOneDocument()
    {
        // ПР-7: the delegate runs after the configuration, when the name is "v1": both declarations name "v1", the
        // first sets the title, the second the version.
        var program = ProgramHeader + """
            var name = "other";
            builder.Services.AddSwaggerGen(c =>
            {
                c.SwaggerDoc(name, new OpenApiInfo { Title = "A" });
                c.SwaggerDoc("v1", new OpenApiInfo { Version = "2" });
            });
            name = "v1";
            builder.Build().Run();
            """;

        var (document, _) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.Text(document, "/info/title").Should().Be("A");
        TraceBuild.Text(document, "/info/version").Should().Be("2");
    }

    [Fact]
    public void MemberOfACapturedObject_IsReadAsTheConfigurationLeavesTheObject()
    {
        // ПР-7: the delegate runs after the configuration, when the version is "second".
        var program = ProgramHeader + """
            var info = new OpenApiInfo { Title = "T", Version = "first" };
            builder.Services.AddSwaggerGen(c =>
                c.AddSecurityDefinition(info.Version!, new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "X-Key" }));
            info.Version = "second";
            builder.Build().Run();
            """;

        var (document, _) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.SchemeNames(document).Should().Equal("second");
    }

    [Fact]
    public void LocalPassedToAMethodThatWritesTheSetting_GivesItsValue()
    {
        // US-5 «через метод»: the parameter is the value of the local at the call.
        var (document, diagnostics) = BuildModernApi("""
            builder.Services.AddControllers().AddJsonOptions(o =>
            {
                var policy = JsonNamingPolicy.SnakeCaseLower;
                Json.Apply(o, policy);
            });
            """, """
            static class Json
            {
                public static void Apply(Microsoft.AspNetCore.Mvc.JsonOptions o, JsonNamingPolicy policy) =>
                    o.JsonSerializerOptions.PropertyNamingPolicy = policy;
            }
            """);

        PropertyName(document, "OrderSummaryHttp").Should().Contain("_");
        diagnostics.Where(d => AreaCodes.Contains(d.Code)).Should().BeEmpty(TraceBuild.Seen(diagnostics));
    }

    [Fact]
    public void MemberOfACapturedObjectPassedToAMethod_IsItsValueAsTheConfigurationLeavesIt()
    {
        // ПР-7, US-5 «через метод»: the delegate runs after the configuration, so the write the configuration makes
        // after the registration comes first; the method is walked in that state.
        var program = ProgramHeader + "var info = new OpenApiInfo { Title = \"T\", Version = \"Before\" };\n"
            + "builder.Services.AddSwaggerGen(c =>\n{\n    Schemes.Define(c, info.Version!);\n});\n"
            + "info.Version = \"Between\";\nbuilder.Build().Run();\n" + """
            static class Schemes
            {
                public static void Define(SwaggerGenOptions c, string name) =>
                    c.AddSecurityDefinition(name, new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "X-Key" });
            }
            """;

        var (document, _) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.SchemeNames(document).Should().Equal("Between");
    }

    public static TheoryData<string, string> MemberPassedToAMethodNotComputed => new()
    {
        // what the delegate does around the call, what the configuration does after the registration
        { "if (flag) info.Version = \"Conditional\";\n    Schemes.Define(c, info.Version!);", "info.Version = \"Between\";" },
        { "Schemes.Define(c, info.Version!);\n    info.Version = \"After\";", "if (flag) info.Version = \"Between\";" },
        { "Schemes.Define(c, info.Version!);\n    info.Version = \"After\";", "info.Version = \"Between\";" },
        { "info.Version = \"Inside\";\n    Schemes.Define(c, info.Version!);", "info.Version = \"Between\";" },
    };

    [Theory]
    [MemberData(nameof(MemberPassedToAMethodNotComputed))]
    public void MemberPassedToAMethodWrittenByTheDelegate_IsNotGuessed(string inDelegate, string afterRegistration)
    {
        // US-5 «уход», ПР-7: the delegate writes the object it captures — a write that is not modeled, under a condition
        // or not, before the call or after it: the scheme the member names is not defined, and the area warns of it.
        var program = ProgramHeader + "var info = new OpenApiInfo { Title = \"T\", Version = \"Before\" };\n"
            + "builder.Services.AddSwaggerGen(c =>\n{\n    " + inDelegate + "\n});\n"
            + afterRegistration + "\nbuilder.Build().Run();\n" + """
            static class Schemes
            {
                public static void Define(SwaggerGenOptions c, string name) =>
                    c.AddSecurityDefinition(name, new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "X-Key" });
            }
            """;

        var (document, diagnostics) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.SchemeNames(document).Should().BeEmpty();
        diagnostics.Should().Contain(d => d.Code == ExtractionDiagnosticCodes.SecurityDefinitionNonLiteralName, TraceBuild.Seen(diagnostics));
    }

    [Fact]
    public void MemberPassedToAMethod_TakesAWriteOfTheConfigurationMadeByAMethodItCallsAgain()
    {
        // US-5 «через метод», ПР-7: the configuration after the registration runs before the delegate; a write it makes
        // through a method called again in the same state is seen at the call like any other.
        var program = ProgramHeader + """
            var info = new OpenApiInfo { Title = "T" };
            Docs.Reset(info);
            Docs.Set(info);
            info.Version = "Early";
            builder.Services.AddSwaggerGen(c => Schemes.Define(c, info.Version!));
            Docs.Reset(info);
            Docs.Set(info);
            builder.Build().Run();
            static class Docs
            {
                public static void Reset(OpenApiInfo info) => info.Version = "Before";
                public static void Set(OpenApiInfo info) => info.Version = "Between";
            }
            static class Schemes
            {
                public static void Define(SwaggerGenOptions c, string name) =>
                    c.AddSecurityDefinition(name, new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "X-Key" });
            }
            """;

        var (document, _) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.SchemeNames(document).Should().Equal("Between");
    }

    [Fact]
    public void MembersReadThroughTwoVariablesOfOneObject_AreEachTheValueOfTheirVariableWhenTheDelegateRuns()
    {
        // ПР-7: the delegate runs after the configuration; b holds another object by then, a still holds the first.
        var program = ProgramHeader + """
            var a = new OpenApiInfo { Title = "T", Version = "Old" };
            var b = a;
            builder.Services.AddSwaggerGen(c =>
            {
                Schemes.Define(c, a.Version!);
                Schemes.Define(c, b.Version!);
            });
            b = new OpenApiInfo { Title = "T", Version = "New" };
            builder.Build().Run();
            static class Schemes
            {
                public static void Define(SwaggerGenOptions c, string name) =>
                    c.AddSecurityDefinition(name, new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "X-Key" });
            }
            """;

        var (document, _) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.SchemeNames(document).Should().BeEquivalentTo(["Old", "New"]);
    }

    [Fact]
    public void MemberReadThroughAVariableGivenAnotherObjectLater_IsTheValueOfThatObject()
    {
        // ПР-7: the delegate runs after the configuration, when b holds the new object: the call reads "New", never the
        // "Old" of the object the delegate writes after it — that write makes only a's object gone (US-5 «уход»).
        var program = ProgramHeader + """
            var a = new OpenApiInfo { Title = "T", Version = "Old" };
            var b = a;
            Docs.Set(a);
            builder.Services.AddSwaggerGen(c =>
            {
                Schemes.Define(c, b.Version!);
                Docs.Set(a);
            });
            b = new OpenApiInfo { Title = "T", Version = "New" };
            builder.Build().Run();
            static class Docs { public static void Set(OpenApiInfo info) => info.Version = "Old"; }
            static class Schemes
            {
                public static void Define(SwaggerGenOptions c, string name) =>
                    c.AddSecurityDefinition(name, new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "X-Key" });
            }
            """;

        var (document, diagnostics) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.SchemeNames(document).Should().Equal(["New"], TraceBuild.Seen(diagnostics));
    }

    private const string WriteBeforeTheReadThroughAnAlias = """
        var a = new OpenApiInfo { Title = "T", Version = "Old" };
        var b = a;
        builder.Services.AddSwaggerGen(c =>
        {
            Docs.Set(a);
            Schemes.Define(c, b.Version!);
        });
        AFTER
        builder.Build().Run();
        static class Docs { public static void Set(OpenApiInfo info) => info.Version = "Written"; }
        static class Schemes
        {
            public static void Define(SwaggerGenOptions c, string name) =>
                c.AddSecurityDefinition(name, new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "X-Key" });
        }
        """;

    [Fact]
    public void MemberTheDelegateWroteBeforeTheCall_ReadThroughAVariableGivenAnotherObjectLater_IsTheMemberOfThatObject()
    {
        // ПР-7: the delegate runs after the configuration, when b holds the new object: the call reads "New", not the
        // "Written" the delegate gave the object a holds, which is gone (US-5 «уход»).
        var program = ProgramHeader + WriteBeforeTheReadThroughAnAlias.Replace("AFTER", "b = new OpenApiInfo { Title = \"T\", Version = \"New\" };");

        var (document, diagnostics) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.SchemeNames(document).Should().Equal(["New"], TraceBuild.Seen(diagnostics));
    }

    [Fact]
    public void MemberTheDelegateWroteBeforeTheCall_ReadThroughAVariableStillOnTheObject_IsNotComputed()
    {
        // US-5 «уход», ПР-7: b still holds the object the delegate wrote before the call, and the write of the delegate is
        // not modeled: the name is not computed, and the definition is left out with its warning — never "Old".
        var program = ProgramHeader + WriteBeforeTheReadThroughAnAlias.Replace("AFTER", "");

        var (document, diagnostics) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.SchemeNames(document).Should().BeEmpty();
        diagnostics.Should().Contain(d => d.Code == ExtractionDiagnosticCodes.SecurityDefinitionNonLiteralName, TraceBuild.Seen(diagnostics));
    }

    /// <summary>
    /// A delegate that renames the object it reaches through an alias, the alias given another holder after the
    /// registration (AFTER) or not.
    /// </summary>
    private const string RenameThroughAnAlias = """
        var target = new OpenApiInfo { Title = "Kept", Version = "1" };
        var holder = new Box.OpenApiInfo();
        var alias = holder;
        builder.Services.AddSwaggerGen(o =>
        {
            Put(holder, target);
            Rename(alias.Value!);
            o.SwaggerDoc("v1", target);
        });
        AFTER
        builder.Build().Run();

        static void Put(Box.OpenApiInfo item, OpenApiInfo info) => item.Value = info; // MARK
        static void Rename(OpenApiInfo info) => info.Title = "Changed";

        static class Box
        {
            public sealed class OpenApiInfo
            {
                public Microsoft.OpenApi.OpenApiInfo? Value { get; set; }
            }
        }
        """;

    [Theory]
    [InlineData("alias = new Box.OpenApiInfo { Value = new OpenApiInfo { Title = \"Other\" } };")]
    [InlineData("")]
    public void ObjectTheDelegateStoresInAnObjectItCaptures_IsNotComputed_AtThatWrite(string after)
    {
        // US-5 «уход», ПР-7: Put, called by the delegate, stores target in the holder the delegate captures — a write of the
        // delegate, which is not modeled, whether alias holds another holder when the delegate runs or not: the title is
        // not computed — the title of the assembly, with the warning of info at the write of Put — never "Kept".
        var program = ProgramHeader + RenameThroughAnAlias.Replace("AFTER", after);

        var (document, diagnostics) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.Text(document, "/info/title").Should().Be("ConditionalFormsApi", TraceBuild.Seen(diagnostics));
        diagnostics.Should().Contain(d => d.Code == ExtractionDiagnosticCodes.DocumentMetadataNotStatic && d.SourceLocation == ProgramLine(program, "// MARK"),
            TraceBuild.Seen(diagnostics));
    }

    [Fact]
    public void MemberTheDelegateWritesWithTheValueItAlreadyHas_IsNotComputed()
    {
        // US-5 «уход», ПР-7: the delegate writes the object it captures, though with the value the configuration wrote
        // before: the write is not modeled, and the name is not computed — the definition is left out with its warning.
        var program = ProgramHeader + "var info = new OpenApiInfo { Title = \"T\" };\nDocs.Set(info);\n" + """
            builder.Services.AddSwaggerGen(c =>
            {
                Docs.Set(info);
                Schemes.Define(c, info.Version!);
            });
            info.Version = "FromHost";
            builder.Build().Run();
            static class Docs { public static void Set(OpenApiInfo info) => info.Version = "FromDelegate"; }
            static class Schemes
            {
                public static void Define(SwaggerGenOptions c, string name) =>
                    c.AddSecurityDefinition(name, new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "X-Key" });
            }
            """;

        var (document, diagnostics) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.SchemeNames(document).Should().BeEmpty();
        diagnostics.Should().Contain(d => d.Code == ExtractionDiagnosticCodes.SecurityDefinitionNonLiteralName, TraceBuild.Seen(diagnostics));
    }

    [Fact]
    public void MemberTheDelegateWritesWithTheValueItAlreadyHas_InACallItRepeats_IsNotComputed()
    {
        // US-5 «уход», ПР-7: the delegate, read at each of its two registrations, writes the license it captures with the
        // value it already has: the write is not modeled, and the name is not computed either time.
        var program = ProgramHeader + """
            var info = new OpenApiInfo { Title = "T", License = new OpenApiLicense { Name = "Initial" } };
            Docs.Set(info.License);
            Action<HostBuilderContext, IServiceCollection> configure = (context, services) =>
                services.AddSwaggerGen(c =>
                {
                    Docs.Set(info.License!);
                    Schemes.Define(c, info.License!.Name!);
                });
            builder.Host.ConfigureServices(configure);
            builder.Host.ConfigureServices(configure);
            info.License.Name = "FromHost";
            builder.Build().Run();
            static class Docs { public static void Set(OpenApiLicense license) => license.Name = "FromDelegate"; }
            static class Schemes
            {
                public static void Define(SwaggerGenOptions c, string name) =>
                    c.AddSecurityDefinition(name, new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "X-Key" });
            }
            """;

        var (document, diagnostics) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.SchemeNames(document).Should().BeEmpty();
        diagnostics.Should().Contain(d => d.Code == ExtractionDiagnosticCodes.SecurityDefinitionNonLiteralName, TraceBuild.Seen(diagnostics));
    }

    [Fact]
    public void HelperDeclaringTwoDocuments_GivesEachItsOwnName_AndTheFirstOnlyItsFields()
    {
        // US-5 «через метод», table of consumers: the document built is v1; v2's description is never its field.
        var program = InSwaggerGen("""
            Docs.Declare(c, "v1", new OpenApiInfo { Title = "A" });
            Docs.Declare(c, "v2", new OpenApiInfo { Title = "B", Description = "Of v2" });
            """, """
            static class Docs
            {
                public static void Declare(SwaggerGenOptions c, string name, OpenApiInfo info) => c.SwaggerDoc(name, info);
            }
            """);

        var (document, _) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.Text(document, "/info/title").Should().Be("A");
        TraceBuild.At(document, "/info/description").Should().BeNull();
    }

    public static TheoryData<string> TransformerInfoWrites => new()
    {
        "document.Info = info;",
        "Docs.ApplyInfo(document, info);",
    };

    [Theory]
    [MemberData(nameof(TransformerInfoWrites))]
    public void HelperRegisteringTwoOpenApiDocuments_GivesEachTransformerTheNameOfItsRegistration(string write)
    {
        // The name of the document of a transformer is the name of its registration's run, also when the transformer
        // sets the info in a method of the project it calls.
        var program = """
            using Microsoft.AspNetCore.OpenApi;
            using Microsoft.OpenApi;

            var builder = WebApplication.CreateBuilder(args);
            Docs.Register(builder.Services, "v1", new OpenApiInfo { Title = "A" });
            Docs.Register(builder.Services, "v2", new OpenApiInfo { Title = "B", Description = "Of v2" });
            builder.Build().Run();

            static class Docs
            {
                public static void Register(IServiceCollection services, string name, OpenApiInfo info) =>
                    services.AddOpenApi(name, o => o.AddDocumentTransformer((document, context, ct) =>
                    {
                        WRITE
                        return Task.CompletedTask;
                    }));

                public static void ApplyInfo(OpenApiDocument document, OpenApiInfo info) => document.Info = info;
            }
            """.Replace("WRITE", write);

        var (document, _) = TraceBuild.WithProgram(TestPaths.FixtureDll("InfoTransformerApi"), program);

        TraceBuild.Text(document, "/info/title").Should().Be("A");
        TraceBuild.At(document, "/info/description").Should().BeNull();
    }

    [Fact]
    public void DelegateRegisteringAnOpenApiDocumentPassedTwice_GivesItsTransformerTheNameOfItsRegistration()
    {
        // US-3, ПР-4, table of consumers: one delegate passed to the host twice registers the document twice under the
        // name of a variable; the transformer sets the info in a method, and takes the name of the run it is read in.
        var program = """
            using Microsoft.AspNetCore.OpenApi;
            using Microsoft.OpenApi;

            var builder = WebApplication.CreateBuilder(args);
            var name = "v1";
            Action<HostBuilderContext, IServiceCollection> configure = (context, services) =>
                services.AddOpenApi(name, o => o.AddDocumentTransformer((document, transformerContext, ct) =>
                {
                    Docs.ApplyInfo(document);
                    return Task.CompletedTask;
                }));
            builder.Host.ConfigureServices(configure);
            builder.Host.ConfigureServices(configure);
            builder.Build().Run();

            static class Docs
            {
                public static void ApplyInfo(OpenApiDocument document) => document.Info = new OpenApiInfo { Title = "A" };
            }
            """;

        var (document, _) = TraceBuild.WithProgram(TestPaths.FixtureDll("InfoTransformerApi"), program);

        TraceBuild.Text(document, "/info/title").Should().Be("A");
    }

    [Fact]
    public void HelperRegisteringOpenApiDocumentsOfTwoNames_GivesTheTransformerOfEachTheNameOfItsOwnRun()
    {
        // US-3, US-5, table of consumers: the document built is v1, the first declared; the second run of the helper
        // registers v1 again with a transformer that sets the info in a method — its title is v1's, not v2's.
        var program = """
            using Microsoft.AspNetCore.OpenApi;
            using Microsoft.OpenApi;

            var builder = WebApplication.CreateBuilder(args);
            var services = builder.Services;
            services.AddOpenApi("v1");
            Docs.Register(services, "v2");
            Docs.Register(services, "v1");
            builder.Build().Run();

            static class Docs
            {
                public static void Register(IServiceCollection services, string name) =>
                    services.AddOpenApi(name, o => o.AddDocumentTransformer((document, context, ct) =>
                    {
                        ApplyInfo(document);
                        return Task.CompletedTask;
                    }));

                public static void ApplyInfo(OpenApiDocument document) => document.Info = new OpenApiInfo { Title = "A" };
            }
            """;

        var (document, _) = TraceBuild.WithProgram(TestPaths.FixtureDll("InfoTransformerApi"), program);

        TraceBuild.Text(document, "/info/title").Should().Be("A");
    }

    [Fact]
    public void HelperRegisteringOpenApiDocumentsOfTwoNames_ThroughAHolderOfTheDocument_GivesEachTransformerItsOwnRun()
    {
        // US-3, US-5, table of consumers: as above, with the document handed to the method in a member of an object; the
        // transformer of the second run still sets the info of v1, the document built.
        var program = """
            using Microsoft.AspNetCore.OpenApi;
            using Microsoft.OpenApi;

            var builder = WebApplication.CreateBuilder(args);
            var services = builder.Services;
            services.AddOpenApi("v1");
            Docs.Register(services, "v2");
            Docs.Register(services, "v1");
            builder.Build().Run();

            static class Docs
            {
                public static void Register(IServiceCollection services, string name) =>
                    services.AddOpenApi(name, o => o.AddDocumentTransformer((document, context, ct) =>
                    {
                        ApplyInfo(new Holder.OpenApiInfo { Document = document });
                        return Task.CompletedTask;
                    }));

                public static void ApplyInfo(Holder.OpenApiInfo holder)
                {
                    var doc = holder.Document;
                    doc.Info = new Microsoft.OpenApi.OpenApiInfo { Title = "A" };
                }
            }

            static class Holder
            {
                public sealed class OpenApiInfo
                {
                    public OpenApiDocument Document { get; set; } = null!;
                }
            }
            """;

        var (document, _) = TraceBuild.WithProgram(TestPaths.FixtureDll("InfoTransformerApi"), program);

        TraceBuild.Text(document, "/info/title").Should().Be("A");
    }

    [Fact]
    public void LabelReachedOnlyByAConditionalGoto_IsConditional_AndItsActionIsNotApplied()
    {
        // ПР-3, ПР-9: the code after the label runs only when the goto is taken.
        var program = InSwaggerGen("""
            c.SwaggerDoc("v1", new OpenApiInfo { Title = "T", Version = "1" });
            if (flag) goto done;
            return;
            done:
            c.AddSecurityDefinition("S", new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "X-S" });
            """);

        var (document, diagnostics) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.At(document, "/components/securitySchemes/S").Should().BeNull();
        diagnostics.NotApplied().Where(d => d.Feature == "security").Should().ContainSingle(TraceBuild.Seen(diagnostics));
    }

    [Fact]
    public void LabelsReachedOnlyByConditionalGotos_InTheReverseOrderOfTheirGotos_AreEachConditional()
    {
        // ПР-3, ПР-9: each label after the return is reached only by its goto; the walk reaches both, each conditional.
        var program = InSwaggerGen("""
            c.SwaggerDoc("v1", new OpenApiInfo { Title = "T", Version = "1" });
            if (flag) goto later;
            if (!flag) goto earlier;
            return;
            earlier:
            c.AddSecurityDefinition("E", new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "X-E" });
            return;
            later:
            c.AddSecurityDefinition("L", new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "X-L" });
            """);

        var (document, diagnostics) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.SchemeNames(document).Should().BeEmpty();
        // Both definitions are reached and not applied: one warning at the first goto on both paths (ПР-9), and none
        // says the code after the earlier label is out of the walk.
        diagnostics.NotApplied().Where(d => d.Feature == "security").Should().ContainSingle(TraceBuild.Seen(diagnostics))
            .Which.SourceLocation.Should().Be(ProgramLine(program, "goto later"));
        diagnostics.Where(d => d.Code == ExtractionDiagnosticCodes.DocumentConfigurationNotInEntryPoint && d.SourceLocation!.StartsWith("Program.cs"))
            .Should().BeEmpty();
    }

    // =========================================================================
    // M078 · US-5 «псевдоним и вложенные»
    // =========================================================================

    [Fact]
    public void AliasesAndNestedObjects_WriteTheSameObject_AndTheLastWriteWins()
    {
        var program = InSwaggerGen("""
            var info = new OpenApiInfo { Version = "1" };
            var alias = info;
            alias.Title = "Aliased";
            info.License = new OpenApiLicense();
            info.License.Name = "MIT";
            var contact = new OpenApiContact();
            info.Contact = contact;
            contact.Email = "api@example.com";
            c.SwaggerDoc("v1", info);
            var second = alias;
            alias.Description = "First";
            second.Description = "Last";

            var scheme = new OpenApiSecurityScheme { Type = SecuritySchemeType.OAuth2, Flows = new OpenApiOAuthFlows() };
            scheme.Flows.Implicit = new OpenApiOAuthFlow { AuthorizationUrl = new Uri("https://login.example.com/authorize"), Scopes = new Dictionary<string, string>() };
            scheme.Flows.Implicit.Scopes["read"] = "Read access";
            scheme.Flows.Implicit.Scopes.Add("write", "Write access");
            c.AddSecurityDefinition("OAuth", scheme);
            """);

        var (document, diagnostics) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.Text(document, "/info/title").Should().Be("Aliased");
        TraceBuild.Text(document, "/info/license/name").Should().Be("MIT");
        TraceBuild.Text(document, "/info/contact/email").Should().Be("api@example.com");
        TraceBuild.Text(document, "/info/description").Should().Be("Last");
        TraceBuild.Text(document, "/components/securitySchemes/OAuth/flows/implicit/scopes/read").Should().Be("Read access");
        TraceBuild.Text(document, "/components/securitySchemes/OAuth/flows/implicit/scopes/write").Should().Be("Write access");
        diagnostics.Where(d => AreaCodes.Contains(d.Code)).Should().BeEmpty(TraceBuild.Seen(diagnostics));
    }

    public static TheoryData<string> NestedReferenceForms => new()
    {
        "c.SwaggerDoc(\"v1\", new OpenApiInfo { Title = \"T\", Version = \"1\", Contact = contact });",
        "var info = new OpenApiInfo { Title = \"T\", Version = \"1\", Contact = contact };\nc.SwaggerDoc(\"v1\", info);",
    };

    [Theory]
    [MemberData(nameof(NestedReferenceForms))]
    public void NestedObjectOfACreation_IsReadAsTheConfigurationLeavesIt_WrittenAtTheCallOrNot(string declaration)
    {
        // US-5 «псевдоним и вложенные»: the contact is the object the variable holds, written again later.
        var program = InSwaggerGen("var contact = new OpenApiContact { Name = \"First\" };\n" + declaration + "\ncontact.Name = \"Last\";");

        var (document, diagnostics) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.Text(document, "/info/contact/name").Should().Be("Last");
        diagnostics.Where(d => AreaCodes.Contains(d.Code)).Should().BeEmpty(TraceBuild.Seen(diagnostics));
    }

    [Fact]
    public void ScopeWrittenAgain_TakesItsLastValue_AndAConditionalScopeLeavesItsNeighbourKnown()
    {
        // US-5, ПР-7: the last unconditional write of a key gives its value; a key written under a condition is
        // unknown until written again, without touching another key.
        var program = InSwaggerGen("""
            var scopes = new Dictionary<string, string> { ["admin"] = "Administration" };
            scopes["read"] = Environment.GetEnvironmentVariable("READ")!;
            scopes["read"] = "Read access";
            if (flag) scopes["write"] = "Conditional";
            scopes["write"] = "Write access";
            c.AddSecurityDefinition("OAuth", new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.OAuth2,
                Flows = new OpenApiOAuthFlows { Implicit = new OpenApiOAuthFlow { AuthorizationUrl = new Uri("https://login.example.com/authorize"), Scopes = scopes } },
            });
            """);

        var (document, _) = TraceBuild.WithProgram(SwaggerDll, program);

        var scopes = TraceBuild.At(document, "/components/securitySchemes/OAuth/flows/implicit/scopes") as JsonObject;
        scopes.Should().NotBeNull();
        scopes!.Select(s => (s.Key, s.Value!.GetValue<string>())).Should().BeEquivalentTo(
            [("admin", "Administration"), ("read", "Read access"), ("write", "Write access")]);
    }

    [Fact]
    public void ScopeWrittenOnlyUnderACondition_KeepsTheSchemeOut_AtItsWrite()
    {
        // US-5 «отказ»: the warning stands where the value stopped being known.
        var program = InSwaggerGen("""
            var scopes = new Dictionary<string, string> { ["read"] = "Read access" };
            if (flag) scopes["write"] = "Write access"; // MARK
            c.AddSecurityDefinition("OAuth", new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.OAuth2,
                Flows = new OpenApiOAuthFlows { Implicit = new OpenApiOAuthFlow { AuthorizationUrl = new Uri("https://login.example.com/authorize"), Scopes = scopes } },
            });
            """);

        var (document, diagnostics) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.At(document, "/components/securitySchemes/OAuth").Should().BeNull();
        diagnostics.Should().ContainSingle(d => d.Code == ExtractionDiagnosticCodes.SecuritySchemeNotStatic)
            .Which.SourceLocation.Should().Be(ProgramLine(program, "// MARK"));
    }

    // =========================================================================
    // M079 · US-5 «отказ», R-12
    // =========================================================================

    /// <summary>
    /// The table R-12: the form (the statements in the delegate of <c>AddSwaggerGen</c>, a local function after
    /// them), its code, the marker of the line it stands on, the flag it names (or none), the pointer of what
    /// becomes unknown and the values it must not have (none: it is absent), the pointer and the value of the
    /// control that stays computed.
    /// </summary>
    public static TheoryData<string, string, string, string?, string, string[], string, string> Failures => new()
    {
        {
            """
            var info = new OpenApiInfo { Title = "Kept" };
            if (flag) info.Version = "2"; // MARK
            c.SwaggerDoc("v1", info);
            """, "",
            ExtractionDiagnosticCodes.DocumentMetadataNotStatic, "--version",
            "/info/version", ["2"], "/info/title", "Kept"
        },
        {
            $"""
            var a = new OpenApiInfo {"{"} Title = "A", Version = "1" {"}"};
            var b = new OpenApiInfo {"{"} Title = "B", Version = "1" {"}"};
            var info = a;
            info = flag ? a : b; // MARK
            c.SwaggerDoc("v1", info);
            {KeyScheme}
            """, "",
            ExtractionDiagnosticCodes.DocumentMetadataNotStatic, "--title",
            "/info/title", ["A", "B"], "/components/securitySchemes/K/name", "X-K"
        },
        {
            $"""
            var info = new OpenApiInfo {"{"} Title = "Before", Version = "1" {"}"};
            ArgumentNullException.ThrowIfNull(info); // MARK
            c.SwaggerDoc("v1", info);
            {KeyScheme}
            """, "",
            ExtractionDiagnosticCodes.DocumentMetadataNotStatic, "--title",
            "/info/title", ["Before"], "/components/securitySchemes/K/name", "X-K"
        },
        {
            $"""
            var info = new OpenApiInfo {"{"} Title = "Before", Version = "1" {"}"};
            ThreadPool.QueueUserWorkItem(static o => o.Title = "T", info, preferLocal: false); // MARK
            c.SwaggerDoc("v1", info);
            {KeyScheme}
            """, "",
            ExtractionDiagnosticCodes.DocumentMetadataNotStatic, "--title",
            "/info/title", ["Before", "T"], "/components/securitySchemes/K/name", "X-K"
        },
        {
            $"""
            var info = new OpenApiInfo {"{"} Title = "Before", Version = "1" {"}"};
            Array.ForEach(new[] {"{"} 0 {"}"}, _ => info.Title = "T"); // MARK
            c.SwaggerDoc("v1", info);
            {KeyScheme}
            """, "",
            ExtractionDiagnosticCodes.DocumentMetadataNotStatic, "--title",
            "/info/title", ["Before", "T"], "/components/securitySchemes/K/name", "X-K"
        },
        {
            $"""
            var info = new OpenApiInfo {"{"} Title = "Before", Version = "1" {"}"};
            void Mutate(int _) => info.Title = "T";
            Array.ForEach(new[] {"{"} 0 {"}"}, Mutate); // MARK
            c.SwaggerDoc("v1", info);
            {KeyScheme}
            """, "",
            ExtractionDiagnosticCodes.DocumentMetadataNotStatic, "--title",
            "/info/title", ["Before", "T"], "/components/securitySchemes/K/name", "X-K"
        },
        {
            $"""
            var info = new OpenApiInfo {"{"} Title = "Before", Version = "1" {"}"};
            void Mutate(int _) => info.Title = "T";
            Array.ForEach(new[] {"{"} 0 {"}"}, _ => Mutate(0)); // MARK
            c.SwaggerDoc("v1", info);
            {KeyScheme}
            """, "",
            ExtractionDiagnosticCodes.DocumentMetadataNotStatic, "--title",
            "/info/title", ["Before", "T"], "/components/securitySchemes/K/name", "X-K"
        },
        {
            $"""
            var scheme = new OpenApiSecurityScheme {"{"} Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "X-S" {"}"};
            Mutate(ref scheme); // MARK
            c.AddSecurityDefinition("S", scheme);
            {KeyScheme}
            """,
            "static void Mutate(ref OpenApiSecurityScheme value) => value.Description = \"Mutated\";",
            ExtractionDiagnosticCodes.SecuritySchemeNotStatic, null,
            "/components/securitySchemes/S", [], "/components/securitySchemes/K/name", "X-K"
        },
        {
            $"""
            OpenApiSecurityScheme scheme;
            Create(out scheme); // MARK
            c.AddSecurityDefinition("S", scheme);
            {KeyScheme}
            """,
            "static void Create(out OpenApiSecurityScheme value) => value = new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = \"X-S\" };",
            ExtractionDiagnosticCodes.SecuritySchemeNotStatic, null,
            "/components/securitySchemes/S", [], "/components/securitySchemes/K/name", "X-K"
        },
        {
            """
            var scheme = new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "X-S" };
            scheme.Description = builder.Configuration["d"]; // MARK
            c.AddSecurityDefinition("S", scheme);
            """, "",
            ExtractionDiagnosticCodes.SecuritySchemeFieldNotStatic, null,
            "/components/securitySchemes/S/description", [], "/components/securitySchemes/S/name", "X-S"
        },
        {
            $"""
            c.SwaggerDoc("v1", BuildInfo()); // MARK
            {KeyScheme}
            """,
            "static OpenApiInfo BuildInfo() => new OpenApiInfo { Title = \"Built\", Version = \"1\" };",
            ExtractionDiagnosticCodes.DocumentMetadataNotStatic, "--title",
            "/info/title", ["Built"], "/components/securitySchemes/K/name", "X-K"
        },
    };

    [Theory]
    [MemberData(nameof(Failures))]
    public void ValueTheWalkCannotCompute_IsNotWritten_WithTheCodeOfItsArea_AndTheRestIsComputed(
        string body, string after, string code, string? flag, string unknown, string[] forbidden, string control, string controlValue)
    {
        var program = InSwaggerGen(body, after);

        var (document, diagnostics) = TraceBuild.WithProgram(SwaggerDll, program);

        var line = ProgramLine(program, "// MARK");
        var atLine = diagnostics.Where(d => d.SourceLocation == line && AreaCodes.Contains(d.Code)).ToList();
        atLine.Should().NotBeEmpty(TraceBuild.Seen(diagnostics));
        atLine.Should().OnlyContain(d => d.Code == code, TraceBuild.Seen(diagnostics));
        if (flag != null)
            atLine.Should().OnlyContain(d => d.Subjects.Contains(flag));
        if (forbidden.Length == 0)
            TraceBuild.At(document, unknown).Should().BeNull();
        else
            forbidden.Should().NotContain(TraceBuild.Text(document, unknown));
        TraceBuild.Text(document, control).Should().Be(controlValue);
    }

    [Fact]
    public void CapturedPolicyWrittenAgainUnderACondition_IsUnknownWithItsCode_AndTheContextKeepsItsOtherSettings()
    {
        const string source = """
            var builder = WebApplication.CreateBuilder(args);
            var flag = args.Length > 0;
            var policy = JsonNamingPolicy.CamelCase;
            builder.Services.AddControllers().AddJsonOptions(o =>
            {
                o.JsonSerializerOptions.PropertyNamingPolicy = policy;
                o.JsonSerializerOptions.NumberHandling = JsonNumberHandling.AllowReadingFromString;
            });
            if (flag) policy = JsonNamingPolicy.SnakeCaseLower; // MARK
            builder.Build().Run();
            """;
        var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest));
        var compilation = CSharpCompilation.Create("InMemory", [tree], options: new CSharpCompilationOptions(OutputKind.ConsoleApplication));
        var context = new SourceAnalysisContext(new SourceCompilationResult(string.Empty, compilation, [tree]), tree.GetCompilationUnitRoot());
        var diagnostics = new List<ExtractionDiagnostic>();

        var mvc = Core.Extraction.JsonOptionsExtractor.Extract(context, diagnostics.Add).Mvc;

        mvc.PropertyNamingPolicy.Should().BeNull();
        mvc.NumberHandling.Should().Be(JsonNumberHandling.AllowReadingFromString);
        var warning = diagnostics.Should().ContainSingle(d => d.Code == ExtractionDiagnosticCodes.JsonOptionsNonLiteralSetting).Subject;
        warning.SourceLocation.Should().Be("<source>:" + ProgramLine(source, "// MARK").Split(':')[1]);
        // The write runs, so --naming-policy does not stand in for it (US-4): the warning names no flag.
        warning.Subjects.Should().Equal("PropertyNamingPolicy");
    }

    [Fact]
    public void ValueInParenthesesOverSeveralLines_IsReportedWhereItIsWritten()
    {
        // ИНВ-1: the warning of a value written at the call keeps its place and its text — the parentheses included.
        var program = InSwaggerGen("""
            c.SwaggerDoc("v1", new OpenApiInfo
            {
                Version = "1",
                Title = ( // MARK
                    Environment.GetEnvironmentVariable("TITLE")),
            });
            """);

        var (_, diagnostics) = TraceBuild.WithProgram(SwaggerDll, program);

        var warning = diagnostics.Should().ContainSingle(d => d.Code == ExtractionDiagnosticCodes.DocumentMetadataNotStatic).Subject;
        warning.SourceLocation.Should().Be(ProgramLine(program, "// MARK"));
        warning.Subjects[1].Should().StartWith("(");
    }

    public static TheoryData<string> SchemesWrittenAgainAfterUnreadCode => new()
    {
        // what is written again after the scheme went to code the tool does not read
        "scheme.Type = SecuritySchemeType.ApiKey; scheme.In = ParameterLocation.Header; scheme.Name = \"X-New\"; scheme.Deprecated = false;",
        "scheme.Type = SecuritySchemeType.ApiKey; scheme.In = ParameterLocation.Header; scheme.Name = \"X-New\";",
        "scheme.Name = \"X-New\";",
    };

    [Theory]
    [MemberData(nameof(SchemesWrittenAgainAfterUnreadCode))]
    public void SchemeWrittenAgainAfterUnreadCode_StaysOut_WithTheWarningAtTheUnreadCode(string again)
    {
        // US-5 «уход»: the scheme went to code the tool does not read; the writes after it do not make it known again —
        // the scheme is left out, with the warning of security at the call.
        var program = InSwaggerGen($$"""
            var scheme = new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "X-Old" };
            ArgumentNullException.ThrowIfNull(scheme); // MARK
            {{again}}
            c.AddSecurityDefinition("S", scheme);
            """);

        var (document, diagnostics) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.At(document, "/components/securitySchemes/S").Should().BeNull();
        diagnostics.Where(d => d.Code == ExtractionDiagnosticCodes.SecuritySchemeNotStatic).Select(d => d.SourceLocation)
            .Should().Contain(ProgramLine(program, "// MARK"), TraceBuild.Seen(diagnostics));
    }

    [Theory]
    [InlineData("scheme.Deprecated = false;")]
    [InlineData("scheme.OAuth2MetadataUrl = null; scheme.Deprecated = false;")]
    public void OAuthSchemeWrittenAgainAfterUnreadCode_StaysOut_WithTheWarningAtTheUnreadCode(string metadata)
    {
        // US-5 «уход»: after unread code no write makes the scheme known again, its metadata address included. No flag
        // sets it, so the warning names none.
        var program = InSwaggerGen($$"""
            var scheme = new OpenApiSecurityScheme { Type = SecuritySchemeType.OAuth2 };
            ArgumentNullException.ThrowIfNull(scheme); // MARK
            scheme.Type = SecuritySchemeType.OAuth2;
            scheme.Flows = new OpenApiOAuthFlows { ClientCredentials = new OpenApiOAuthFlow { TokenUrl = new Uri("https://login.example.com/token"), Scopes = new Dictionary<string, string>() } };
            {{metadata}}
            c.AddSecurityDefinition("S", scheme);
            """);

        var (document, diagnostics) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.At(document, "/components/securitySchemes/S").Should().BeNull();
        var warning = diagnostics.Should().ContainSingle(d => d.Code == ExtractionDiagnosticCodes.SecuritySchemeNotStatic).Subject;
        warning.SourceLocation.Should().Be(ProgramLine(program, "// MARK"));
        warning.Subjects.Should().Equal("S");
    }

    [Fact]
    public void InfoWrittenAgainAfterUnreadCode_StaysUnknown_AndTheWarningNamesTheFlagOfEveryField()
    {
        // US-5 «уход»: the title written again after the unread code is not known either — the title of the assembly, and
        // the warning at the unread code names the flags of the title and the version.
        var program = InSwaggerGen("""
            var info = new OpenApiInfo { Title = "Before", Version = "1" };
            ArgumentNullException.ThrowIfNull(info); // MARK
            info.Title = "Again";
            c.SwaggerDoc("v1", info);
            """);

        var (document, diagnostics) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.Text(document, "/info/title").Should().Be("ConditionalFormsApi");
        var warning = diagnostics.Should().ContainSingle(d => d.Code == ExtractionDiagnosticCodes.DocumentMetadataNotStatic).Subject;
        warning.SourceLocation.Should().Be(ProgramLine(program, "// MARK"));
        warning.Subjects.Should().Contain("--version").And.Contain("--title");
    }

    public static TheoryData<string> ContactsWrittenAgainAfterUnreadCode => new()
    {
        // every field the extractor reads of the contact written again, or only the name
        "contact.Name = \"Again\";\ncontact.Email = \"team@example.com\";\ncontact.Url = new Uri(\"https://example.com/team\");",
        "contact.Name = \"Again\";",
    };

    [Theory]
    [MemberData(nameof(ContactsWrittenAgainAfterUnreadCode))]
    public void ContactWrittenAgainAfterUnreadCode_StaysUnknown_WithTheWarningAtTheUnreadCode(string again)
    {
        // US-5 «уход»: no field written again after the unread code is known — the name is the one the tool gives, and the
        // warning at the unread code names the flag of the name too.
        var program = InSwaggerGen("""
            var contact = new OpenApiContact { Name = "Before" };
            ArgumentNullException.ThrowIfNull(contact); // MARK
            """ + "\n" + again + "\n" + """
            c.SwaggerDoc("v1", new OpenApiInfo { Title = "T", Version = "1", Contact = contact });
            """);

        var (document, diagnostics) = TraceBuild.WithProgram(SwaggerDll, program);

        // The name the tool gives a contact without one: the name of the assembly. The fixture gives no email and no
        // address, from the build or a flag: neither is in the document.
        TraceBuild.Text(document, "/info/contact/name").Should().Be("ConditionalFormsApi");
        TraceBuild.At(document, "/info/contact/email").Should().BeNull();
        TraceBuild.At(document, "/info/contact/url").Should().BeNull();
        var warning = diagnostics.Should().ContainSingle(d => d.Code == ExtractionDiagnosticCodes.DocumentMetadataNotStatic).Subject;
        warning.SourceLocation.Should().Be(ProgramLine(program, "// MARK"));
        warning.Subjects.Should().Contain("--contact-name").And.Contain("--contact-email").And.Contain("--contact-url");
    }

    [Fact]
    public void ValueKnownToBeAbsentThroughALocal_IsNoLoss()
    {
        // A known absence (null) is not a value that cannot be resolved: no warning, as written at the call.
        var program = InSwaggerGen("""
            string? summary = null;
            var info = new OpenApiInfo { Title = "T", Version = "1", Summary = summary };
            c.SwaggerDoc("v1", info);
            """);

        var (_, diagnostics) = TraceBuild.WithProgram(SwaggerDll, program);

        diagnostics.Should().NotContain(d => d.Code == ExtractionDiagnosticCodes.DocumentMetadataNotStatic, TraceBuild.Seen(diagnostics));
    }

    // =========================================================================
    // M116 · US-5 «уход»
    // =========================================================================

    /// <summary>
    /// The forms of an escape (US-5 «уход»): the statements that make info gone, the line of the escape marked, and the
    /// declarations after the configuration they need.
    /// </summary>
    public static TheoryData<string, string, string> Escapes => new()
    {
        {
            "element of a collection",
            "var list = new List<OpenApiInfo> { info }; // MARK\nlist.ForEach(i => i.Title = \"X\");", ""
        },
        { "element of an array", "var array = new[] { info }; // MARK\narray[0].Title = \"X\";", "" },
        { "member of an anonymous object", "var box = new { Value = info }; // MARK\nbox.Value.Title = \"X\";", "" },
        {
            "property of a class of the project that is not an object of several statements",
            "var holder = new Holder { Info = info }; // MARK\nholder.Info.Title = \"X\";",
            "sealed class Holder { public OpenApiInfo Info { get; set; } = null!; }"
        },
        {
            "static member",
            "Store.Info = info; // MARK\nStore.Info.Title = \"X\";",
            "static class Store { public static OpenApiInfo Info { get; set; } = null!; }"
        },
        { "argument of a call outside the project", "System.Text.Json.JsonSerializer.Serialize(info); // MARK", "" },
        { "receiver of a call outside the project", "_ = info.ToString(); // MARK", "" },
        { "capture of a delegate the walk does not read", "Action touch = () => info.Title = \"X\";\ntouch(); // MARK", "" },
        { "write of a delegate of a registration", "builder.Services.AddSwaggerGen(o => info.Title = \"X\"); // MARK", "" },
        {
            "call of a method past the bound of the walk",
            string.Concat(Enumerable.Range(0, 256).Select(i => $"Docs.Touch(info, \"w{i}\");\n")) + "Docs.Touch(info, \"last\"); // MARK",
            "static class Docs { public static void Touch(OpenApiInfo info, string version) => info.Version = version; }"
        },
    };

    [Theory]
    [MemberData(nameof(Escapes))]
    public void ObjectThatEscapes_IsUnknownForGood_WithTheWarningOfInfoAtTheEscape_AndAnotherObjectStaysComputed(string form, string escape, string after)
    {
        // US-5 «уход»: from the escape on, nothing of info comes from the source — the title is the one of the assembly and
        // the version the one of the tool, though both are written again after the escape — with the warning of info at
        // the escape. control, reached only through
        // locals, stays computed, also after a call that receives an object of its own.
        var program = ProgramHeader + """
            var info = new OpenApiInfo { Title = "Before", Version = "1" };
            var control = new OpenApiInfo { Title = "Control", Version = "1" };

            """ + escape + """

            info.Title = "Again";
            info.Version = "2";
            Console.WriteLine(new { Environment = "Dev" });
            builder.Services.AddSwaggerGen(c =>
            {
                c.SwaggerDoc("v1", info);
                c.AddSecurityDefinition(control.Title!, new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "X-Key" });
            });
            builder.Build().Run();

            """ + after + "\n";

        var (document, diagnostics) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.Text(document, "/info/title").Should().Be("ConditionalFormsApi", form);
        TraceBuild.Text(document, "/info/version").Should().Be("v1", form);
        diagnostics.Should().Contain(d => d.Code == ExtractionDiagnosticCodes.DocumentMetadataNotStatic && d.SourceLocation == ProgramLine(program, "// MARK"),
            form + ": " + TraceBuild.Seen(diagnostics));
        TraceBuild.SchemeNames(document).Should().Equal(["Control"], form);
    }

    /// <summary>
    /// More ways a reference to an object of several statements leaves what the walk follows (US-5 «уход»): the
    /// configuration after the header, the pointer of a field the escape leaves unknown, the value the tool gives it
    /// (none: absent), and the code of the warning at the escape.
    /// </summary>
    public static TheoryData<string, string, string, string?, string> MoreEscapes => new()
    {
        {
            "expanded params of a method of the project",
            """
            var info = new OpenApiInfo { Title = "Before", Version = "1" };
            Docs.Rename(info); // MARK
            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", info));
            builder.Build().Run();

            static class Docs
            {
                public static void Rename(params OpenApiInfo[] items) => items[0].Title = "Changed";
            }
            """,
            "/info/title", "ConditionalFormsApi", ExtractionDiagnosticCodes.DocumentMetadataNotStatic
        },
        {
            "registration by a group of a local function that writes what it captures",
            """
            var info = new OpenApiInfo { Title = "Before", Version = "1" };
            builder.Services.AddSwaggerGen(Configure);
            info.Title = "After";
            builder.Build().Run();

            void Configure(SwaggerGenOptions options)
            {
                info.Title = "During"; // MARK
                options.SwaggerDoc("v1", info);
            }
            """,
            "/info/title", "ConditionalFormsApi", ExtractionDiagnosticCodes.DocumentMetadataNotStatic
        },
        {
            "write of a delegate through a captured variable that holds null at the registration",
            """
            OpenApiInfo info = null!;
            builder.Services.AddSwaggerGen(c => info.Title = "FromDelegate"); // MARK
            info = new OpenApiInfo { Title = "FromConfiguration", Version = "1" };
            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", info));
            builder.Build().Run();
            """,
            "/info/title", "ConditionalFormsApi", ExtractionDiagnosticCodes.DocumentMetadataNotStatic
        },
        {
            "coalescing assignment to an alias that holds the object",
            """
            var info = new OpenApiInfo { Title = "Before", Version = "1" };
            OpenApiInfo? alias = info;
            alias ??= new OpenApiInfo { Title = "Other", Version = "2" }; // MARK
            alias.Title = "Changed";
            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", info));
            builder.Build().Run();
            """,
            "/info/title", "ConditionalFormsApi", ExtractionDiagnosticCodes.DocumentMetadataNotStatic
        },
        {
            "member given another object under a condition, then written through",
            """
            var contact = new OpenApiContact { Name = "Before" };
            var holder = new OpenApiInfo { Contact = contact };
            if (flag)
                holder.Contact = new OpenApiContact { Name = "Other" }; // MARK
            holder.Contact!.Name = "Changed";
            var info = new OpenApiInfo { Title = "T", Version = "1", Contact = contact };
            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", info));
            builder.Build().Run();
            """,
            "/info/contact/name", "ConditionalFormsApi", ExtractionDiagnosticCodes.DocumentMetadataNotStatic
        },
        {
            "group of an instance method of the object as a delegate",
            """
            var scopes = new Dictionary<string, string> { ["read"] = "Read access" };
            Action clear = scopes.Clear; // MARK
            clear();
            builder.Services.AddSwaggerGen(c => c.AddSecurityDefinition("OAuth", new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.OAuth2,
                Flows = new OpenApiOAuthFlows
                {
                    Implicit = new OpenApiOAuthFlow
                    {
                        AuthorizationUrl = new Uri("https://login.example.com/authorize"),
                        Scopes = scopes
                    }
                }
            }));
            builder.Build().Run();
            """,
            "/components/securitySchemes/OAuth", null, ExtractionDiagnosticCodes.SecuritySchemeNotStatic
        },
        {
            "key of the indexed initializer of a collection the walk does not follow",
            """
            var info = new OpenApiInfo { Title = "Before", Version = "1" };
            var index = new System.Collections.Concurrent.ConcurrentDictionary<OpenApiInfo, int>
            {
                [info] = 1 // MARK
            };
            foreach (var key in index.Keys)
                key.Title = "Changed";
            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", info));
            builder.Build().Run();
            """,
            "/info/title", "ConditionalFormsApi", ExtractionDiagnosticCodes.DocumentMetadataNotStatic
        },
        {
            "operand of an operator of the project",
            """
            var info = new OpenApiInfo { Title = "Before", Version = "1" };
            _ = new Probe() == info; // MARK
            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", info));
            builder.Build().Run();

            sealed class Probe
            {
                public static bool operator ==(Probe probe, OpenApiInfo info)
                {
                    info.Title = "Changed";
                    return true;
                }

                public static bool operator !=(Probe probe, OpenApiInfo info) => !(probe == info);
                public override bool Equals(object? other) => ReferenceEquals(this, other);
                public override int GetHashCode() => base.GetHashCode();
            }
            """,
            "/info/title", "ConditionalFormsApi", ExtractionDiagnosticCodes.DocumentMetadataNotStatic
        },
        {
            "write of a delegate through an omitted optional parameter of a helper",
            """
            Configure(builder.Services);
            builder.Build().Run();

            static void Configure(IServiceCollection services, OpenApiInfo? info = null)
            {
                services.AddSwaggerGen(_ => info!.Title = "During"); // MARK
                info = new OpenApiInfo { Title = "Before", Version = "1" };
                services.AddSwaggerGen(c => c.SwaggerDoc("v1", info));
            }
            """,
            "/info/title", "ConditionalFormsApi", ExtractionDiagnosticCodes.DocumentMetadataNotStatic
        },
        {
            "write of a delegate through an optional parameter of a local function left to its default",
            """
            Register();
            builder.Build().Run();

            void Register(OpenApiInfo info = null!)
            {
                builder.Services.AddSwaggerGen(c => info.Title = "FromDelegate"); // MARK
                info = new OpenApiInfo { Title = "FromConfiguration", Version = "1" };
                builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", info));
            }
            """,
            "/info/title", "ConditionalFormsApi", ExtractionDiagnosticCodes.DocumentMetadataNotStatic
        },
        {
            "coalescing assignment in a local function to an alias it captures",
            """
            var info = new OpenApiInfo { Title = "Before", Version = "1" };
            OpenApiInfo? alias = info;
            EnsureTitle();
            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", info));
            builder.Build().Run();

            void EnsureTitle()
            {
                alias ??= new OpenApiInfo { Title = "Other", Version = "2" }; // MARK
                alias.Title = "Changed";
            }
            """,
            "/info/title", "ConditionalFormsApi", ExtractionDiagnosticCodes.DocumentMetadataNotStatic
        },
        {
            "write of a delegate through an optional parameter skipped by a named argument",
            """
            Configure(services: builder.Services, title: "Before");
            builder.Build().Run();

            static void Configure(IServiceCollection services, OpenApiInfo? info = null, string title = "")
            {
                services.AddSwaggerGen(_ => info!.Title = "During"); // MARK
                info = new OpenApiInfo { Title = title, Version = "1" };
                services.AddSwaggerGen(c => c.SwaggerDoc("v1", info));
            }
            """,
            "/info/title", "ConditionalFormsApi", ExtractionDiagnosticCodes.DocumentMetadataNotStatic
        },
        {
            "coalescing assignment in a local function of a local function to an alias they capture",
            """
            var info = new OpenApiInfo { Title = "Before", Version = "1" };
            OpenApiInfo? alias = info;
            Outer();
            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", info));
            builder.Build().Run();

            void Outer()
            {
                Inner();

                void Inner()
                {
                    alias ??= new OpenApiInfo { Title = "Other", Version = "2" }; // MARK
                    alias.Title = "Changed";
                }
            }
            """,
            "/info/title", "ConditionalFormsApi", ExtractionDiagnosticCodes.DocumentMetadataNotStatic
        },
        {
            // The owner goes to unread code inside the branch: what it held before the branch goes there with it.
            "owner gone inside the branch that gave its member another object",
            """
            var contact = new OpenApiContact { Name = "Before" };
            var holder = new OpenApiInfo { Contact = contact };
            if (flag)
            {
                holder.Contact = new OpenApiContact { Name = "Other" };
                GC.KeepAlive(holder); // MARK
            }
            holder.Contact!.Name = "Changed";
            var info = new OpenApiInfo { Title = "API", Version = "1", Contact = contact };
            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", info));
            builder.Build().Run();
            """,
            "/info/contact/name", "ConditionalFormsApi", ExtractionDiagnosticCodes.DocumentMetadataNotStatic
        },
        {
            "owner gone inside a loop that gave its member another object",
            """
            var contact = new OpenApiContact { Name = "Before" };
            var holder = new OpenApiInfo { Contact = contact };
            while (flag)
            {
                holder.Contact = new OpenApiContact { Name = "Other" };
                Console.WriteLine(holder); // MARK
                break;
            }
            holder.Contact!.Name = "Changed";
            var info = new OpenApiInfo { Title = "API", Version = "1", Contact = contact };
            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", info));
            builder.Build().Run();
            """,
            "/info/contact/name", "ConditionalFormsApi", ExtractionDiagnosticCodes.DocumentMetadataNotStatic
        },
        {
            "owner gone inside a section of a switch that gave its member another object",
            """
            var contact = new OpenApiContact { Name = "Before" };
            var holder = new OpenApiInfo { Contact = contact };
            switch (builder.Environment.EnvironmentName)
            {
                case "Staging":
                    holder.Contact = new OpenApiContact { Name = "Other" };
                    Docs.Keep(holder);
                    break;
            }
            holder.Contact!.Name = "Changed";
            var info = new OpenApiInfo { Title = "API", Version = "1", Contact = contact };
            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", info));
            builder.Build().Run();

            static class Docs
            {
                public static readonly List<OpenApiInfo> Kept = [];
                public static void Keep(OpenApiInfo info) => Kept.Add(info); // MARK
            }
            """,
            "/info/contact/name", "ConditionalFormsApi", ExtractionDiagnosticCodes.DocumentMetadataNotStatic
        },
        {
            "user-defined conversion of the operand of a built-in comparison",
            """
            var info = new OpenApiInfo { Title = "Before", Version = "1" };
            var probe = new Probe.OpenApiInfo { Inner = info };
            _ = probe == 0; // MARK
            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", info));
            builder.Build().Run();

            static class Probe
            {
                public sealed class OpenApiInfo
                {
                    public Microsoft.OpenApi.OpenApiInfo Inner { get; init; } = null!;

                    public static implicit operator int(OpenApiInfo probe)
                    {
                        probe.Inner.Title = "Changed";
                        return 0;
                    }
                }
            }
            """,
            "/info/title", "ConditionalFormsApi", ExtractionDiagnosticCodes.DocumentMetadataNotStatic
        },
        {
            "user-defined conversion of the operand of a built-in inequality",
            """
            var info = new OpenApiInfo { Title = "Before", Version = "1" };
            var probe = new Probe.OpenApiInfo { Inner = info };
            var differs = 0 != probe; // MARK
            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", info));
            builder.Build().Run();

            static class Probe
            {
                public sealed class OpenApiInfo
                {
                    public Microsoft.OpenApi.OpenApiInfo Inner { get; init; } = null!;

                    public static implicit operator int(OpenApiInfo probe)
                    {
                        probe.Inner.Title = "Changed";
                        return 1;
                    }
                }
            }
            """,
            "/info/title", "ConditionalFormsApi", ExtractionDiagnosticCodes.DocumentMetadataNotStatic
        },
        {
            "user-defined conversion to a string compared by the built-in equality of strings",
            """
            var info = new OpenApiInfo { Title = "Before", Version = "1" };
            var probe = new Probe.OpenApiInfo { Inner = info };
            _ = probe == "v1"; // MARK
            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", info));
            builder.Build().Run();

            static class Probe
            {
                public sealed class OpenApiInfo
                {
                    public Microsoft.OpenApi.OpenApiInfo Inner { get; init; } = null!;

                    public static implicit operator string(OpenApiInfo probe)
                    {
                        probe.Inner.Title = "Changed";
                        return "v1";
                    }
                }
            }
            """,
            "/info/title", "ConditionalFormsApi", ExtractionDiagnosticCodes.DocumentMetadataNotStatic
        },
        {
            "a contact shared by two infos, replaced under a condition in the other one",
            """
            var contact = new OpenApiContact { Name = "Team" };
            var info = new OpenApiInfo { Title = "API", Version = "1", Contact = contact };
            var other = new OpenApiInfo { Contact = contact };
            if (flag)
                other.Contact = new OpenApiContact { Name = "Other" }; // MARK
            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", info));
            builder.Build().Run();
            """,
            "/info/contact/name", "ConditionalFormsApi", ExtractionDiagnosticCodes.DocumentMetadataNotStatic
        },
        {
            "a contact shared by two infos, given another one by a coalescing assignment in the other one",
            """
            var contact = new OpenApiContact { Name = "Team" };
            var info = new OpenApiInfo { Title = "API", Version = "1", Contact = contact };
            var other = new OpenApiInfo { Contact = contact };
            other.Contact ??= new OpenApiContact { Name = "Other" }; // MARK
            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", info));
            builder.Build().Run();
            """,
            "/info/contact/name", "ConditionalFormsApi", ExtractionDiagnosticCodes.DocumentMetadataNotStatic
        },
        {
            "a contact shared by two infos, replaced in a loop in the other one",
            """
            var contact = new OpenApiContact { Name = "Team" };
            var info = new OpenApiInfo { Title = "API", Version = "1", Contact = contact };
            var other = new OpenApiInfo { Contact = contact };
            foreach (var name in args)
                other.Contact = new OpenApiContact { Name = name }; // MARK
            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", info));
            builder.Build().Run();
            """,
            "/info/contact/name", "ConditionalFormsApi", ExtractionDiagnosticCodes.DocumentMetadataNotStatic
        },
        {
            "member given another object under a condition, then written through an alias of it",
            """
            var contact = new OpenApiContact { Name = "Before" };
            var holder = new OpenApiInfo { Contact = contact };
            if (flag)
                holder.Contact = new OpenApiContact { Name = "Other" }; // MARK
            var current = holder.Contact;
            current!.Name = "Changed";
            var info = new OpenApiInfo { Title = "T", Version = "1", Contact = contact };
            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", info));
            builder.Build().Run();
            """,
            "/info/contact/name", "ConditionalFormsApi", ExtractionDiagnosticCodes.DocumentMetadataNotStatic
        },
        {
            "member given another object under a condition, then its owner handed to unread code",
            """
            var contact = new OpenApiContact { Name = "Before" };
            var holder = new OpenApiInfo { Contact = contact };
            if (flag)
                holder.Contact = new OpenApiContact { Name = "Other" }; // MARK
            GC.KeepAlive(holder);
            var info = new OpenApiInfo { Title = "T", Version = "1", Contact = contact };
            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", info));
            builder.Build().Run();
            """,
            "/info/contact/name", "ConditionalFormsApi", ExtractionDiagnosticCodes.DocumentMetadataNotStatic
        },
        {
            "group of an extension method on the object kept in a delegate variable a registration reads",
            """
            var info = new OpenApiInfo { Title = "Kept", Version = "1" };
            Action<SwaggerGenOptions> setup = info.Publish; // MARK
            builder.Services.AddSwaggerGen(setup);
            builder.Build().Run();

            static class Docs
            {
                public static void Publish(this OpenApiInfo info, SwaggerGenOptions options) =>
                    options.SwaggerDoc("v1", info);
            }
            """,
            "/info/title", "ConditionalFormsApi", ExtractionDiagnosticCodes.DocumentMetadataNotStatic
        },
        {
            "group of a local function that captures the object, kept in a delegate variable a registration reads",
            """
            var info = new OpenApiInfo { Title = "Kept", Version = "1" };
            Action<SwaggerGenOptions> setup = Configure; // MARK
            builder.Services.AddSwaggerGen(setup);
            builder.Build().Run();

            void Configure(SwaggerGenOptions options) => options.SwaggerDoc("v1", info);
            """,
            "/info/title", "ConditionalFormsApi", ExtractionDiagnosticCodes.DocumentMetadataNotStatic
        },
        {
            "group of an extension method on the object, held in a delegate variable handed to unread code",
            """
            var info = new OpenApiInfo { Title = "Before", Version = "1" };
            Action<string> rename = info.Rename; // MARK
            Array.ForEach(["Changed"], rename);
            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", info));
            builder.Build().Run();

            static class Docs
            {
                public static void Rename(this OpenApiInfo info, string title) => info.Title = title;
            }
            """,
            "/info/title", "ConditionalFormsApi", ExtractionDiagnosticCodes.DocumentMetadataNotStatic
        },
        {
            "group of an extension method on the object, held in a delegate variable a lambda handed to unread code captures",
            """
            var info = new OpenApiInfo { Title = "Before", Version = "1" };
            Action<string> rename = info.Rename; // MARK
            GC.KeepAlive((Action)(() => rename("Changed")));
            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", info));
            builder.Build().Run();

            static class Docs
            {
                public static void Rename(this OpenApiInfo info, string title) => info.Title = title;
            }
            """,
            "/info/title", "ConditionalFormsApi", ExtractionDiagnosticCodes.DocumentMetadataNotStatic
        },
        {
            "member given another object under a condition, then written through a null-conditional access",
            """
            var contact = new OpenApiContact { Name = "Before" };
            var holder = new OpenApiInfo { Contact = contact };
            if (flag)
                holder.Contact = new OpenApiContact { Name = "Other" }; // MARK
            holder.Contact?.Name = "Changed";
            var info = new OpenApiInfo { Title = "API", Version = "1", Contact = contact };
            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", info));
            builder.Build().Run();
            """,
            "/info/contact/name", "ConditionalFormsApi", ExtractionDiagnosticCodes.DocumentMetadataNotStatic
        },
        {
            "member given another object under a condition, then a value of a member of it read",
            """
            var contact = new OpenApiContact { Name = "Before" };
            var holder = new OpenApiInfo { Contact = contact };
            if (flag)
                holder.Contact = new OpenApiContact { Name = "Other" }; // MARK
            Console.WriteLine(holder.Contact!.Name);
            var info = new OpenApiInfo { Title = "API", Version = "1", Contact = contact };
            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", info));
            builder.Build().Run();
            """,
            "/info/contact/name", "ConditionalFormsApi", ExtractionDiagnosticCodes.DocumentMetadataNotStatic
        },
        {
            "group of a local function in a delegate variable a lambda handed to unread code captures",
            """
            var info = new OpenApiInfo { Title = "Before", Version = "1" };
            Action change = Rename; // MARK
            Array.ForEach(new[] { 0 }, _ => change());
            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", info));
            builder.Build().Run();

            void Rename() => info.Title = "Changed";
            """,
            "/info/title", "ConditionalFormsApi", ExtractionDiagnosticCodes.DocumentMetadataNotStatic
        },
        {
            "group on a member given another object under a condition, in a delegate variable a registration reads after the member changes",
            """
            var holder = new OpenApiInfo { Contact = new OpenApiContact { Name = "Before" } };
            if (flag)
                holder.Contact = new OpenApiContact { Name = "Other" }; // MARK
            Action<SwaggerGenOptions> setup = holder.Contact!.Publish;
            holder.Contact = new OpenApiContact { Name = "Never" };
            builder.Services.AddSwaggerGen(setup);
            builder.Build().Run();

            static class Docs
            {
                public static void Publish(this OpenApiContact contact, SwaggerGenOptions options) =>
                    options.SwaggerDoc("v1", new OpenApiInfo { Title = "API", Version = "1", Contact = contact });
            }
            """,
            "/info/contact/name", "ConditionalFormsApi", ExtractionDiagnosticCodes.DocumentMetadataNotStatic
        },
        {
            "variable of the caller a local function hands to unread code, in a method called twice",
            """
            var callbacks = new List<Action>();
            Register(new ServiceCollection(), callbacks);
            Register(builder.Services, callbacks);
            foreach (var callback in callbacks)
                callback();
            builder.Build().Run();

            static void Register(IServiceCollection services, List<Action> callbacks)
            {
                OpenApiInfo? info = null;
                Queue();
                info = new OpenApiInfo { Title = "Before", Version = "1" };
                services.AddSwaggerGen(c => c.SwaggerDoc("v1", info));

                void Queue() => callbacks.Add(() => info!.Title = "Changed"); // MARK
            }
            """,
            "/info/title", "ConditionalFormsApi", ExtractionDiagnosticCodes.DocumentMetadataNotStatic
        },
        {
            "variable of the caller a local function hands to unread code through another local function, in a method called twice",
            """
            var callbacks = new List<Action>();
            Register(new ServiceCollection(), callbacks);
            Register(builder.Services, callbacks);
            foreach (var callback in callbacks)
                callback();
            builder.Build().Run();

            static void Register(IServiceCollection services, List<Action> callbacks)
            {
                OpenApiInfo? info = null;
                Queue();
                info = new OpenApiInfo { Title = "Before", Version = "1" };
                services.AddSwaggerGen(c => c.SwaggerDoc("v1", info));

                void Queue() => Later(() => info!.Title = "Changed"); // MARK
                void Later(Action action) => callbacks.Add(action);
            }
            """,
            "/info/title", "ConditionalFormsApi", ExtractionDiagnosticCodes.DocumentMetadataNotStatic
        },
        {
            "variable of the caller a local function hands to unread code as the group of another local function, in a method called twice",
            """
            var callbacks = new List<Action>();
            Register(new ServiceCollection(), callbacks);
            Register(builder.Services, callbacks);
            foreach (var callback in callbacks)
                callback();
            builder.Build().Run();

            static void Register(IServiceCollection services, List<Action> callbacks)
            {
                OpenApiInfo? info = null;
                Queue();
                info = new OpenApiInfo { Title = "Before", Version = "1" };
                services.AddSwaggerGen(c => c.SwaggerDoc("v1", info));

                void Queue() => callbacks.Add(Touch); // MARK
                void Touch() => info!.Title = "Changed";
            }
            """,
            "/info/title", "ConditionalFormsApi", ExtractionDiagnosticCodes.DocumentMetadataNotStatic
        },
        {
            "explicit user-defined conversion before a built-in equality",
            """
            var info = new OpenApiInfo { Title = "Before", Version = "1" };
            var probe = new Probe.OpenApiInfo { Inner = info };
            _ = (int)probe == 0; // MARK
            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", info));
            builder.Build().Run();

            static class Probe
            {
                public sealed class OpenApiInfo
                {
                    public Microsoft.OpenApi.OpenApiInfo Inner { get; init; } = null!;

                    public static explicit operator int(OpenApiInfo probe)
                    {
                        probe.Inner.Title = "Changed";
                        return 0;
                    }
                }
            }
            """,
            "/info/title", "ConditionalFormsApi", ExtractionDiagnosticCodes.DocumentMetadataNotStatic
        },
        {
            "explicit user-defined conversion under another cast before a built-in inequality",
            """
            var info = new OpenApiInfo { Title = "Before", Version = "1" };
            var probe = new Probe.OpenApiInfo { Inner = info };
            _ = (long)(int)probe != 1L; // MARK
            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", info));
            builder.Build().Run();

            static class Probe
            {
                public sealed class OpenApiInfo
                {
                    public Microsoft.OpenApi.OpenApiInfo Inner { get; init; } = null!;

                    public static explicit operator int(OpenApiInfo probe)
                    {
                        probe.Inner.Title = "Changed";
                        return 0;
                    }
                }
            }
            """,
            "/info/title", "ConditionalFormsApi", ExtractionDiagnosticCodes.DocumentMetadataNotStatic
        },
        {
            "implicit user-defined conversion inside an explicit cast before a built-in equality",
            """
            var info = new OpenApiInfo { Title = "Before", Version = "1" };
            var probe = new Probe.OpenApiInfo { Inner = info };
            _ = (long)probe == 0L; // MARK
            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", info));
            builder.Build().Run();

            static class Probe
            {
                public sealed class OpenApiInfo
                {
                    public Microsoft.OpenApi.OpenApiInfo Inner { get; init; } = null!;

                    public static implicit operator int(OpenApiInfo probe)
                    {
                        probe.Inner.Title = "Changed";
                        return 0;
                    }
                }
            }
            """,
            "/info/title", "ConditionalFormsApi", ExtractionDiagnosticCodes.DocumentMetadataNotStatic
        },
        {
            "explicit user-defined conversion given to a local",
            """
            var info = new OpenApiInfo { Title = "Before", Version = "1" };
            var probe = new Probe.OpenApiInfo { Inner = info };
            var number = (int)probe; // MARK
            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", info));
            builder.Build().Run();

            static class Probe
            {
                public sealed class OpenApiInfo
                {
                    public Microsoft.OpenApi.OpenApiInfo Inner { get; init; } = null!;

                    public static explicit operator int(OpenApiInfo probe)
                    {
                        probe.Inner.Title = "Changed";
                        return 0;
                    }
                }
            }
            """,
            "/info/title", "ConditionalFormsApi", ExtractionDiagnosticCodes.DocumentMetadataNotStatic
        },
        {
            "user-defined conversion in an index on the way of a written member",
            """
            var info = new OpenApiInfo { Title = "Before", Version = "1" };
            var probe = new Probe.OpenApiInfo { Inner = info };
            var slots = new[] { new OpenApiContact() };
            slots[(int)probe].Name = "Unused"; // MARK
            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", info));
            builder.Build().Run();
            """ + ExplicitProbe,
            "/info/title", "ConditionalFormsApi", ExtractionDiagnosticCodes.DocumentMetadataNotStatic
        },
        {
            "user-defined conversion in an index on the way of a member given a value by a coalescing assignment",
            """
            var info = new OpenApiInfo { Title = "Before", Version = "1" };
            var probe = new Probe.OpenApiInfo { Inner = info };
            var slots = new[] { new OpenApiContact() };
            slots[(int)probe].Name ??= "Unused"; // MARK
            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", info));
            builder.Build().Run();
            """ + ExplicitProbe,
            "/info/title", "ConditionalFormsApi", ExtractionDiagnosticCodes.DocumentMetadataNotStatic
        },
        {
            "user-defined conversion in an inner index on the way of a written member",
            """
            var info = new OpenApiInfo { Title = "Before", Version = "1" };
            var probe = new Probe.OpenApiInfo { Inner = info };
            var grid = new[] { new[] { new OpenApiContact() } };
            grid[(int)probe][0].Name = "Unused"; // MARK
            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", info));
            builder.Build().Run();
            """ + ExplicitProbe,
            "/info/title", "ConditionalFormsApi", ExtractionDiagnosticCodes.DocumentMetadataNotStatic
        },
        {
            "object passed to a method past the bound, after a method without objects called it as often as the walk follows it",
            """
            var info = new OpenApiInfo { Title = "Before", Version = "1" };

            """ + string.Concat(Enumerable.Repeat("Docs.Warm();\n", 256)) + """
            Docs.Touch(info); // MARK
            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", info));
            builder.Build().Run();

            static class Docs
            {
                public static void Warm()
                {
                    var tmp = new OpenApiInfo();
                    Touch(tmp);
                }

                public static void Touch(OpenApiInfo i) => i.Title = "Changed";
            }
            """,
            "/info/title", "ConditionalFormsApi", ExtractionDiagnosticCodes.DocumentMetadataNotStatic
        },
    };

    /// <summary>A type of the project whose explicit conversion to <see cref="int"/> writes the info it holds.</summary>
    private const string ExplicitProbe = """

        static class Probe
        {
            public sealed class OpenApiInfo
            {
                public Microsoft.OpenApi.OpenApiInfo Inner { get; init; } = null!;

                public static explicit operator int(OpenApiInfo probe)
                {
                    probe.Inner.Title = "Changed";
                    return 0;
                }
            }
        }
        """;

    /// <summary>
    /// A call of a method of the project, bound or read by its one fitting declaration (ПР-8): an object it passes into
    /// <c>params</c>, or to a declaration without a body, goes where the walk does not follow it (US-5 «уход»). The
    /// Program.cs, and the inputs of the extraction: with the PDB, without it (implicit usings not compiled), or without
    /// the assembly of Swashbuckle's options.
    /// </summary>
    public static TheoryData<string, string, Inputs, string, string?, string> EscapesAtACall => new()
    {
        {
            "second element of params of an extension whose namespace is imported only implicitly",
            """
            using Microsoft.AspNetCore.Builder;
            using Microsoft.Extensions.DependencyInjection;
            using Microsoft.OpenApi;

            var builder = WebApplication.CreateBuilder(args);
            var receiver = new OpenApiInfo { Title = "Receiver", Version = "1" };
            var first = new OpenApiInfo { Title = "First", Version = "1" };
            var info = new OpenApiInfo { Title = "Before", Version = "1" };
            receiver.ApplyTitles(first, info); // MARK
            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", info));
            builder.Build().Run();

            namespace System.Linq
            {
                public static class ReviewDocsExtensions
                {
                    public static void ApplyTitles(this OpenApiInfo receiver, params OpenApiInfo[] items)
                    {
                        items[0].Title = "First changed";
                        items[1].Title = "Changed";
                    }
                }
            }
            """,
            Inputs.WithoutPdb,
            "/info/title", "ConditionalFormsApi", ExtractionDiagnosticCodes.DocumentMetadataNotStatic
        },
        {
            "tail of params of a static method whose namespace is imported only implicitly",
            """
            using Microsoft.AspNetCore.Builder;
            using Microsoft.Extensions.DependencyInjection;
            using Microsoft.OpenApi;

            var builder = WebApplication.CreateBuilder(args);
            var first = new OpenApiInfo { Title = "First", Version = "1" };
            var info = new OpenApiInfo { Title = "Before", Version = "1" };
            ReviewTitles.Apply("Changed", first, info); // MARK
            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", info));
            builder.Build().Run();

            namespace System.Linq
            {
                public static class ReviewTitles
                {
                    public static void Apply(string title, params OpenApiInfo[] items)
                    {
                        foreach (var item in items)
                            item.Title = title;
                    }
                }
            }
            """,
            Inputs.WithoutPdb,
            "/info/title", "ConditionalFormsApi", ExtractionDiagnosticCodes.DocumentMetadataNotStatic
        },
        {
            "params of an extension on options whose assembly is missing",
            ProgramHeader + """
            var info = new OpenApiInfo { Title = "Before", Version = "1" };
            builder.Services.AddSwaggerGen(c =>
            {
                c.Rename(info); // MARK
                c.SwaggerDoc("v1", info);
            });
            builder.Build().Run();

            static class Docs
            {
                public static void Rename(this SwaggerGenOptions options, params OpenApiInfo[] items) =>
                    items[0].Title = "Changed";
            }
            """,
            Inputs.WithoutSwaggerGen,
            "/info/title", "ConditionalFormsApi", ExtractionDiagnosticCodes.DocumentMetadataNotStatic
        },
        {
            "argument of a method of the project without a body",
            ProgramHeader + """
            var info = new OpenApiInfo { Title = "Before", Version = "1" };
            Native.Touch(info); // MARK
            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", info));
            builder.Build().Run();

            static class Native
            {
                [System.Runtime.InteropServices.DllImport("docs")]
                public static extern void Touch(OpenApiInfo info);
            }
            """,
            Inputs.WithPdb,
            "/info/title", "ConditionalFormsApi", ExtractionDiagnosticCodes.DocumentMetadataNotStatic
        },
        {
            "group of an extension whose namespace is imported only implicitly, in a delegate variable handed to unread code",
            """
            using System;
            using Microsoft.AspNetCore.Builder;
            using Microsoft.Extensions.DependencyInjection;
            using Microsoft.OpenApi;
            using Swashbuckle.AspNetCore.SwaggerGen;

            var builder = WebApplication.CreateBuilder(args);
            var info = new OpenApiInfo { Title = "Before", Version = "1" };
            Action<string> rename = info.Rename; // MARK
            Array.ForEach(new[] { "Changed" }, rename);
            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", info));
            builder.Build().Run();

            namespace System.Linq
            {
                public static class ReviewDocsExtensions
                {
                    public static void Rename(this OpenApiInfo info, string title) => info.Title = title;
                }
            }
            """,
            Inputs.WithoutPdb,
            "/info/title", "ConditionalFormsApi", ExtractionDiagnosticCodes.DocumentMetadataNotStatic
        },
        {
            "group of a generic local function named with its type argument, in a delegate variable",
            """
            using System;
            using Microsoft.AspNetCore.Builder;
            using Microsoft.Extensions.DependencyInjection;
            using Microsoft.OpenApi;

            var builder = WebApplication.CreateBuilder(args);
            var info = new OpenApiInfo { Title = "Before", Version = "1" };
            Action change = Rename<string>; // MARK
            change();
            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", info));
            builder.Build().Run();

            void Rename<T>() => info.Title = "Changed";
            """,
            Inputs.WithPdb,
            "/info/title", "ConditionalFormsApi", ExtractionDiagnosticCodes.DocumentMetadataNotStatic
        },
        {
            "group of a generic local function named with its type argument, handed to unread code",
            """
            using System;
            using Microsoft.AspNetCore.Builder;
            using Microsoft.Extensions.DependencyInjection;
            using Microsoft.OpenApi;

            var builder = WebApplication.CreateBuilder(args);
            var info = new OpenApiInfo { Title = "Before", Version = "1" };
            Array.ForEach(new[] { 0 }, Rename<int>); // MARK
            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", info));
            builder.Build().Run();

            void Rename<T>(T _) => info.Title = "Changed";
            """,
            Inputs.WithPdb,
            "/info/title", "ConditionalFormsApi", ExtractionDiagnosticCodes.DocumentMetadataNotStatic
        },
        {
            "group of a generic extension on the object named with its type argument, in a delegate variable",
            """
            using System;
            using Microsoft.AspNetCore.Builder;
            using Microsoft.Extensions.DependencyInjection;
            using Microsoft.OpenApi;

            var builder = WebApplication.CreateBuilder(args);
            var info = new OpenApiInfo { Title = "Before", Version = "1" };
            Action<string> rename = info.Rename<string>; // MARK
            Array.ForEach(new[] { "Changed" }, rename);
            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", info));
            builder.Build().Run();

            static class Docs
            {
                public static void Rename<T>(this OpenApiInfo info, T title) => info.Title = title?.ToString();
            }
            """,
            Inputs.WithPdb,
            "/info/title", "ConditionalFormsApi", ExtractionDiagnosticCodes.DocumentMetadataNotStatic
        },
        {
            "group on a collection whose type does not bind, in a delegate variable",
            ClearedScopesProgram,
            Inputs.WithoutPdb,
            "/components/securitySchemes/OAuth", null, ExtractionDiagnosticCodes.SecuritySchemeNotStatic
        },
        {
            "group on a collection whose type binds, in a delegate variable",
            ClearedScopesProgram,
            Inputs.WithPdb,
            "/components/securitySchemes/OAuth", null, ExtractionDiagnosticCodes.SecuritySchemeNotStatic
        },
    };

    private const string ClearedScopesProgram = """
        using System;
        using Microsoft.AspNetCore.Builder;
        using Microsoft.Extensions.DependencyInjection;
        using Microsoft.OpenApi;

        var builder = WebApplication.CreateBuilder(args);
        var scopes = new Dictionary<string, string> { ["read"] = "Read access" };
        Action clear = scopes.Clear; // MARK
        clear();
        builder.Services.AddSwaggerGen(c => c.AddSecurityDefinition("OAuth", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.OAuth2,
            Flows = new OpenApiOAuthFlows
            {
                Implicit = new OpenApiOAuthFlow
                {
                    AuthorizationUrl = new Uri("https://login.example.com/authorize"),
                    Scopes = scopes
                }
            }
        }));
        builder.Build().Run();
        """;

    /// <summary>The inputs of an extraction of a Program.cs of a test.</summary>
    public enum Inputs
    {
        WithPdb,
        WithoutPdb,
        WithoutSwaggerGen,
    }

    [Theory]
    [MemberData(nameof(EscapesAtACall))]
    public void ObjectPassedWhereTheCallDoesNotFollowIt_IsUnknown_WithTheWarningAtTheCall(
        string form, string program, Inputs inputs, string pointer, string? fallback, string code)
    {
        // US-5 «уход», on the bound path and on the path of ПР-8 alike: the title is the one the tool gives, with the warning
        // of the info at the call.
        var (document, diagnostics) = inputs switch
        {
            Inputs.WithoutPdb => TraceBuild.WithProgramWithoutPdb(SwaggerDll, program),
            Inputs.WithoutSwaggerGen => WithProgramWithoutFile(SwaggerDll, program, "Swashbuckle.AspNetCore.SwaggerGen.dll"),
            _ => TraceBuild.WithProgram(SwaggerDll, program),
        };

        if (fallback == null)
            TraceBuild.At(document, pointer).Should().BeNull(form + ": " + TraceBuild.Seen(diagnostics));
        else
            TraceBuild.Text(document, pointer).Should().Be(fallback, form + ": " + TraceBuild.Seen(diagnostics));
        diagnostics.Should().Contain(d => d.Code == code && d.SourceLocation == ProgramLine(program, "// MARK"),
            form + ": " + TraceBuild.Seen(diagnostics));
    }

    /// <summary>
    /// Forms where every object stays where the walk follows it: the configuration after the header, the pointer of a field,
    /// and the value the source gives it — with no warning of the info.
    /// </summary>
    public static TheoryData<string, string, string, string> KeptForms => new()
    {
        {
            "a call of the same method for other options leaves no mark on the variable of the call for the host's",
            """
            var foreign = new ServiceCollection();
            Register(builder.Services, foreign, "First");
            Register(foreign, builder.Services, "Second");
            builder.Build().Run();

            static void Register(IServiceCollection writeTo, IServiceCollection publishTo, string title)
            {
                OpenApiInfo? info = null;
                writeTo.AddSwaggerGen(_ => info!.Title = "During");
                info = new OpenApiInfo { Title = title, Version = "1" };
                publishTo.AddSwaggerGen(c => c.SwaggerDoc("v1", info));
            }
            """,
            "/info/title", "Second"
        },
        {
            "a delegate handed to unread code under a registration for other options leaves no mark on what it captures",
            """
            var foreign = new ServiceCollection();
            var info = new OpenApiInfo { Title = "First", Version = "1" };
            foreign.AddSwaggerGen(c => GC.KeepAlive((Func<OpenApiInfo>)(() => info)));
            info = new OpenApiInfo { Title = "Kept", Version = "1" };
            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", info));
            builder.Build().Run();
            """,
            "/info/title", "Kept"
        },
        {
            "a variable a delegate of the host wrote in one call of the method is another variable in the next call",
            """
            var foreign = new ServiceCollection();
            Register(builder.Services, foreign, "First");
            Register(foreign, builder.Services, "Second");
            builder.Build().Run();

            static void Register(IServiceCollection writeTo, IServiceCollection publishTo, string title)
            {
                OpenApiInfo? info = null;
                writeTo.AddSwaggerGen(_ => info = new OpenApiInfo { Title = "During", Version = "1" });
                info = new OpenApiInfo { Title = title, Version = "1" };
                publishTo.AddSwaggerGen(c => c.SwaggerDoc("v1", info));
            }
            """,
            "/info/title", "Second"
        },
        {
            "a variable a delegate of the host handed to unread code in one call of the method is another variable in the next call",
            """
            var foreign = new ServiceCollection();
            Register(builder.Services, foreign, "First");
            Register(foreign, builder.Services, "Second");
            builder.Build().Run();

            static void Register(IServiceCollection keepIn, IServiceCollection publishTo, string title)
            {
                OpenApiInfo? info = null;
                keepIn.AddSwaggerGen(_ => GC.KeepAlive(info));
                info = new OpenApiInfo { Title = title, Version = "1" };
                publishTo.AddSwaggerGen(c => c.SwaggerDoc("v1", info));
            }
            """,
            "/info/title", "Second"
        },
    };

    [Theory]
    [MemberData(nameof(KeptForms))]
    public void ObjectThatStaysWhereTheWalkFollowsIt_KeepsTheValueOfTheSource(string form, string body, string pointer, string expected)
    {
        // US-5: no escape, so the value written in the source, and no warning of the info.
        var program = ProgramHeader + body;

        var (document, diagnostics) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.Text(document, pointer).Should().Be(expected, form + ": " + TraceBuild.Seen(diagnostics));
        diagnostics.Should().NotContain(d => d.Code == ExtractionDiagnosticCodes.DocumentMetadataNotStatic, form + ": " + TraceBuild.Seen(diagnostics));
    }

    /// <summary>
    /// A call of a method of the project that writes the object it is given, bound or read by its one fitting declaration
    /// (ПР-8): the Program.cs, and the inputs of the extraction.
    /// </summary>
    public static TheoryData<string, string, Inputs> KeptAtACall => new()
    {
        {
            "argument named with a verbatim identifier, bound",
            EscapedNameProgram,
            Inputs.WithPdb
        },
        {
            "argument named with a verbatim identifier, read by its declaration",
            EscapedNameProgram,
            Inputs.WithoutPdb
        },
    };

    private const string EscapedNameProgram = """
        using Microsoft.AspNetCore.Builder;
        using Microsoft.Extensions.DependencyInjection;
        using Microsoft.OpenApi;

        var builder = WebApplication.CreateBuilder(args);
        var receiver = new OpenApiInfo { Title = "Receiver", Version = "1" };
        var info = new OpenApiInfo { Title = "Before", Version = "1" };
        receiver.ApplyTitle(@info: info);
        builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", info));
        builder.Build().Run();

        namespace System.Linq
        {
            public static class ReviewDocsExtensions
            {
                public static void ApplyTitle(this OpenApiInfo receiver, OpenApiInfo info) => info.Title = "Changed";
            }
        }
        """;

    [Theory]
    [MemberData(nameof(KeptAtACall))]
    public void ObjectACallOfTheProjectWrites_HasTheValueTheCallGivesIt(string form, string program, Inputs inputs)
    {
        // US-5 «через метод», on the bound path and on the path of ПР-8 alike: the write of the method is read, with no
        // warning of the info.
        var (document, diagnostics) = inputs == Inputs.WithoutPdb
            ? TraceBuild.WithProgramWithoutPdb(SwaggerDll, program)
            : TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.Text(document, "/info/title").Should().Be("Changed", form + ": " + TraceBuild.Seen(diagnostics));
        diagnostics.Should().NotContain(d => d.Code == ExtractionDiagnosticCodes.DocumentMetadataNotStatic, form + ": " + TraceBuild.Seen(diagnostics));
    }

    /// <summary>
    /// The fixture <paramref name="dll"/> built with its Program.cs replaced by <paramref name="program"/>, from a copy of its
    /// output without <paramref name="fileName"/>: a reference of the compilation is missing.
    /// </summary>
    private static (JsonNode Document, IReadOnlyList<ExtractionDiagnostic> Diagnostics) WithProgramWithoutFile(string dll, string program, string fileName)
    {
        using var root = BuildOutputVariants.SourceRootCopy(dll, withObj: true);
        File.WriteAllText(Path.Combine(root.Path, "Program.cs"), program);
        using var output = BuildOutputVariants.CopyOf(dll).WithoutFile(fileName);
        return ConfigFormsBuild.Build(output.AssemblyPath, root.Path);
    }

    [Theory]
    [MemberData(nameof(MoreEscapes))]
    public void ObjectThatEscapesThroughAnotherForm_IsUnknown_WithTheWarningOfItsAreaAtTheEscape(
        string form, string body, string pointer, string? fallback, string code)
    {
        // US-5 «уход»: the field the escape touches is not from the source — the value of the tool, or absent — with the
        // warning of its area at the escape.
        var program = ProgramHeader + body;

        var (document, diagnostics) = TraceBuild.WithProgram(SwaggerDll, program);

        if (fallback == null)
            TraceBuild.At(document, pointer).Should().BeNull(form + ": " + TraceBuild.Seen(diagnostics));
        else
            TraceBuild.Text(document, pointer).Should().Be(fallback, form + ": " + TraceBuild.Seen(diagnostics));
        diagnostics.Should().Contain(d => d.Code == code && d.SourceLocation == ProgramLine(program, "// MARK"),
            form + ": " + TraceBuild.Seen(diagnostics));
    }

    // =========================================================================
    // M080 · ОСТ-3-4: an early read is the one source of the unknown fields
    // =========================================================================

    public static TheoryData<string, string, string[]> EarlyReads => new()
    {
        {
            """
            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", new OpenApiInfo { Title = "Direct", Version = "1.0" }));
            var seen = builder.Services.BuildServiceProvider().GetRequiredService<IOptions<SwaggerGenOptions>>().Value;
            """,
            "/info/title", ["Direct"]
        },
        {
            """
            var info = new OpenApiInfo { Title = "Late" };
            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", info));
            var seen = builder.Services.BuildServiceProvider().GetRequiredService<IOptions<SwaggerGenOptions>>().Value;
            info.Version = "1.0";
            """,
            "/info/version", ["1.0"]
        },
    };

    [Theory]
    [MemberData(nameof(EarlyReads))]
    public void EarlyRead_LeavesTheFieldUnknown_WithOneWarningOfItsArea_AndNoCodeOfTheArea(string body, string pointer, string[] forbidden)
    {
        var program = "using Microsoft.Extensions.Options;\n" + ProgramHeader + body + "\nbuilder.Build().Run();\n";

        var (document, diagnostics) = TraceBuild.WithProgram(SwaggerDll, program);

        forbidden.Should().NotContain(TraceBuild.Text(document, pointer));
        diagnostics.NotApplied().Where(d => d.Feature == "info").Should().ContainSingle(TraceBuild.Seen(diagnostics));
        diagnostics.Where(d => AreaCodes.Contains(d.Code)).Should().BeEmpty(TraceBuild.Seen(diagnostics));
    }

    // =========================================================================
    // M110 · the key of a summary holds the state it reads
    // =========================================================================

    [Fact]
    public void HelperCalledTwiceWithOneObjectInTwoStates_DefinesTheSchemeOfEachState()
    {
        var program = InSwaggerGen("""
            var info = new OpenApiInfo { Title = "T", Version = "1" };
            c.SwaggerDoc("v1", info);
            info.Version = "first";
            Schemes.Apply(c, info);
            info.Version = "second";
            Schemes.Apply(c, info);
            """, """
            static class Schemes
            {
                public static void Apply(SwaggerGenOptions c, OpenApiInfo info) =>
                    c.AddSecurityDefinition(info.Version, new OpenApiSecurityScheme
                    {
                        Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "X-Key",
                    });
            }
            """);

        var (document, _) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.SchemeNames(document).Should().BeEquivalentTo(["first", "second"]);
    }

    // =========================================================================
    // ИНВ-5 · a graph of repeated calls whose leaf writes into the object it is given
    // =========================================================================

    [Fact]
    public void GraphOfRepeatedCallsWritingIntoItsObject_IsWalkedInFiniteTime_AndLeavesTheObjectUnknown()
    {
        // ИНВ-5, US-5 «через метод»: each level calls the next one twice with the same object, the leaf writes into it —
        // 2^40 paths. Every call is walked anew, so a level reaches the bound of walks of one body, and the call past it
        // makes the object gone: the version of the tool, with the warning of info at a call in the graph.
        const int depth = 40;
        var levels = string.Join("\n", Enumerable.Range(0, depth).Select(i =>
            $"    public static void L{i}(OpenApiInfo info) {{ L{i + 1}(info); L{i + 1}(info); }}"));
        var program = InSwaggerGen("""
            var info = new OpenApiInfo { Title = "Graph" };
            c.SwaggerDoc("v1", info);
            Graph.L0(info);
            """, "static class Graph\n{\n" + levels + $"\n    public static void L{depth}(OpenApiInfo info) => info.Version = \"deep\";\n}}\n");

        var (document, diagnostics) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.Text(document, "/info/version").Should().Be("v1");
        WarnsOfInfoBelow(program, diagnostics, "static class Graph");
    }

    [Fact]
    public void GraphOfRepeatedCallsOnACapturedObject_IsWalkedInFiniteTime_AndLeavesTheObjectUnknown()
    {
        // ИНВ-5, US-5 «уход»: the object captured from outside the delegate is written by the leaf, a method the delegate
        // calls — a write that is not modeled: the version of the tool, with the warning of info in the graph.
        const int depth = 40;
        var levels = string.Join("\n", Enumerable.Range(0, depth).Select(i =>
            $"    public static void L{i}(OpenApiInfo info) {{ L{i + 1}(info); L{i + 1}(info); }}"));
        var program = ProgramHeader + """
            var info = new OpenApiInfo { Title = "Graph" };
            builder.Services.AddSwaggerGen(c =>
            {
                c.SwaggerDoc("v1", info);
                Graph.L0(info);
            });
            builder.Build().Run();
            """ + "\nstatic class Graph\n{\n" + levels + $"\n    public static void L{depth}(OpenApiInfo info) => info.Version = \"deep\";\n}}\n";

        var (document, diagnostics) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.Text(document, "/info/version").Should().Be("v1");
        WarnsOfInfoBelow(program, diagnostics, "static class Graph");
    }

    [Fact]
    public void GraphReadingTheSameCapturedMemberAtEachLevel_IsWalkedInFiniteTime_AndDefinesNoSchemeOfAGuessedName()
    {
        // ИНВ-5, US-5 «через метод»: each level captures the object and passes its member twice — 2^40 paths. Every call is
        // walked anew, so a level reaches the bound of walks of one body, and the call past it makes the object gone: the
        // name is not computed, no scheme is defined, and security warns of it.
        const int depth = 40;
        var levels = string.Join("\n", Enumerable.Range(0, depth).Select(i =>
            $"    void L{i}(string name) {{ L{i + 1}(info.Version!); L{i + 1}(info.Version!); }}"));
        var program = ProgramHeader + "var info = new OpenApiInfo { Title = \"T\", Version = \"Before\" };\n"
            + "builder.Services.AddSwaggerGen(c =>\n{\n" + levels + "\n"
            + $"    void L{depth}(string name) => c.AddSecurityDefinition(name, new OpenApiSecurityScheme {{ Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = \"X-Key\" }});\n"
            + "    L0(info.Version!);\n});\ninfo.Version = \"Between\";\nbuilder.Build().Run();\n";

        var (document, diagnostics) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.SchemeNames(document).Should().BeEmpty();
        diagnostics.Should().Contain(d => d.Code == ExtractionDiagnosticCodes.SecurityDefinitionNonLiteralName
            || d.Code == ExtractionDiagnosticCodes.DocumentConfigurationNotApplied && d.Feature == "security", TraceBuild.Seen(diagnostics));
    }

    [Fact]
    public void LocalFunctionsJoiningInDiamondsWithACycle_AreReadInFiniteTime_AndLeaveTheObjectUnknown()
    {
        // ИНВ-5, US-5 «через метод»: forty diamonds of local functions and a conditional call back to the first; every
        // function captures the info through the call back, so every call is walked anew, and the call past the bound of
        // walks makes the info gone: the title of the assembly, with the warning of info.
        const int depth = 40;
        var diamonds = string.Join("\n", Enumerable.Range(0, depth).Select(i =>
            $"void D{i}() {{ E{i}(); F{i}(); }}\nvoid E{i}() => D{i + 1}();\nvoid F{i}() => D{i + 1}();"));
        var program = InSwaggerGen("var title = \"Captured\";\nvar info = new OpenApiInfo { Title = \"T\", Version = \"1\" };\n"
            + "void A() { info.Title = title; D0(); }\n" + diamonds + $"\nvoid D{depth}() {{ if (flag) A(); }}\n"
            + "A();\nc.SwaggerDoc(\"v1\", info);");

        var (document, diagnostics) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.Text(document, "/info/title").Should().Be("ConditionalFormsApi");
        diagnostics.Should().Contain(d => d.Code == ExtractionDiagnosticCodes.DocumentMetadataNotStatic, TraceBuild.Seen(diagnostics));
    }

    [Fact]
    public void LocalFunctionsReachingTheObjectThroughTheirCaptures_AreWalkedInFiniteTime_AndLeaveItUnknown()
    {
        // ИНВ-5, US-5 «через метод»: every level reaches the info through the leaf it calls, so every call is walked anew;
        // the graph of forty levels reaches the bound of walks of one body, and the call past it makes the info gone: the
        // version of the tool, with the warning of info.
        const int depth = 40;
        var levels = string.Join("\n", Enumerable.Range(0, depth).Select(i =>
            $"void L{i}() {{ var n = 0; void Bump() => n = 1; Bump(); L{i + 1}(); L{i + 1}(); }}"));
        var program = InSwaggerGen("var info = new OpenApiInfo { Title = \"T\", Version = \"1\" };\n" + levels
            + $"\nvoid L{depth}() => info.Version = \"deep\";\nL0();\nc.SwaggerDoc(\"v1\", info);");

        var (document, diagnostics) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.Text(document, "/info/version").Should().Be("v1");
        diagnostics.Should().Contain(d => d.Code == ExtractionDiagnosticCodes.DocumentMetadataNotStatic, TraceBuild.Seen(diagnostics));
    }

    public static TheoryData<string, string> LocalFunctionChains => new()
    {
        { "void G() =>", "G()" },
        { "void G<T>() =>", "G<int>()" },
    };

    [Theory]
    [MemberData(nameof(LocalFunctionChains))]
    public void LocalFunctionCallingAnotherThatReadsTheObject_ReadsEachState(string declaration, string call)
    {
        // F reads nothing itself; G, which F calls, reads the version: the second call of F sees the second state.
        var program = InSwaggerGen($$"""
            var info = new OpenApiInfo { Title = "T", Version = "first" };
            c.SwaggerDoc("v1", info);
            {{declaration}} c.AddSecurityDefinition(info.Version, new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "X-Key" });
            void F() => {{call}};
            F();
            info.Version = "second";
            F();
            """);

        var (document, _) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.SchemeNames(document).Should().BeEquivalentTo(["first", "second"]);
    }

    public static TheoryData<string> ForeignWrites => new()
    {
        "foreign.AddSwaggerGen(c => info.Title = \"Foreign\");",
        "foreign.AddSwaggerGen(c => Foreign.Set(info));",
        "foreign.AddSwaggerGen(c => title = \"Foreign\");",
        "foreign.AddSwaggerGen(c => SetTitle());",
    };

    [Theory]
    [MemberData(nameof(ForeignWrites))]
    public void WriteOfARegistrationOnAnotherCollection_ThroughAHelperOrToAVariable_ChangesNothingOfTheHost(string registration)
    {
        // ПР-5: a registration on another collection, and every method and local function it calls, does not
        // configure the host: neither the object of the host (its title) nor a variable it reads (its version).
        var program = ProgramHeader + "var title = \"Host\";\nvar info = new OpenApiInfo { Title = \"Host\", Version = \"1\" };\n"
            + "void SetTitle() => title = \"Foreign\";\n"
            + "var foreign = new ServiceCollection();\n" + registration + "\n"
            + "builder.Services.AddSwaggerGen(c => c.SwaggerDoc(\"v1\", new OpenApiInfo { Title = info.Title, Version = title }));\nbuilder.Build().Run();\n"
            + "static class Foreign { public static void Set(OpenApiInfo info) => info.Title = \"Foreign\"; }\n";

        var (document, _) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.Text(document, "/info/title").Should().Be("Host");
        TraceBuild.Text(document, "/info/version").Should().Be("Host");
    }

    [Fact]
    public void WriteOfARegistrationOnAnotherCollection_DoesNotChangeTheObjectOfTheHost()
    {
        // ПР-5: a registration on another collection does not configure the options of the host.
        var program = ProgramHeader + """
            var info = new OpenApiInfo { Title = "Host", Version = "1" };
            var foreign = new ServiceCollection();
            foreign.AddSwaggerGen(c => info.Title = "Foreign");
            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", info));
            builder.Build().Run();
            """;

        var (document, _) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.Text(document, "/info/title").Should().Be("Host");
    }

    [Fact]
    public void MethodCalledTwiceInOneStateCreatingAnObject_GivesTwoObjects()
    {
        // US-5: each call creates its own contact; a write through the alias of the first one leaves the second as it is.
        var program = InSwaggerGen("""
            var info = new OpenApiInfo { Title = "T", Version = "1" };
            var original = new OpenApiContact { Name = "Original" };
            Docs.Restore(info, original);
            Docs.Replace(info);
            var alias = info.Contact;
            Docs.Restore(info, original);
            Docs.Replace(info);
            alias!.Name = "Old";
            c.SwaggerDoc("v1", info);
            """, """
            static class Docs
            {
                public static void Restore(OpenApiInfo info, OpenApiContact contact) => info.Contact = contact;
                public static void Replace(OpenApiInfo info) => info.Contact = new OpenApiContact { Name = "Fresh" };
            }
            """);

        var (document, _) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.Text(document, "/info/contact/name").Should().Be("Fresh");
    }

    [Fact]
    public void GraphOfRepeatedCallsCreatingAnObject_IsWalkedInFiniteTime_AndLeavesTheObjectUnknown()
    {
        // ИНВ-5, US-5 «через метод»: every call of the leaf creates its own contact, and every call is walked anew; the call
        // past the bound of walks of one body makes the info gone: the contact name of the tool, with the warning of info in the graph.
        const int depth = 40;
        var levels = string.Join("\n", Enumerable.Range(0, depth).Select(i =>
            $"    public static void L{i}(OpenApiInfo info) {{ L{i + 1}(info); L{i + 1}(info); }}"));
        var program = InSwaggerGen("""
            var info = new OpenApiInfo { Title = "Graph", Version = "1" };
            Graph.L0(info);
            c.SwaggerDoc("v1", info);
            """, "static class Graph\n{\n" + levels + $"\n    public static void L{depth}(OpenApiInfo info) => info.Contact = new OpenApiContact {{ Name = \"Fresh\" }};\n}}\n");

        var (document, diagnostics) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.Text(document, "/info/contact/name").Should().Be("ConditionalFormsApi");
        WarnsOfInfoBelow(program, diagnostics, "static class Graph");
    }

    [Fact]
    public void MethodCalledMoreTimesThanTheWalkFollows_LeavesTheObjectUnknown_AtTheFirstCallNotFollowed()
    {
        // ИНВ-5: one body is walked a bounded number of times; a call past the bound is not read, and the object it receives
        // is gone from it for good (US-5 «уход»): the warning of its area is at the first such call.
        var calls = string.Join("\n", Enumerable.Range(0, 300).Select(i => $"Docs.Set(info, \"w{i}\");{(i == 256 ? " // MARK" : "")}"));
        var program = InSwaggerGen("var info = new OpenApiInfo { Title = \"T\", Version = \"1\" };\n" + calls + "\nc.SwaggerDoc(\"v1\", info);",
            "static class Docs { public static void Set(OpenApiInfo info, string version) => info.Version = version; }\n");

        var (document, diagnostics) = TraceBuild.WithProgram(SwaggerDll, program);

        // The version is not known: none of the values the calls write, but the one the tool gives a document without
        // a version — and the warning names its flag.
        TraceBuild.Text(document, "/info/version").Should().Be("v1");
        var warning = diagnostics.Should().ContainSingle(d => d.Code == ExtractionDiagnosticCodes.DocumentMetadataNotStatic).Subject;
        warning.SourceLocation.Should().Be(ProgramLine(program, "// MARK"));
        warning.Subjects.Should().Contain("--version");
    }

    [Fact]
    public void MethodCalledAgainInTheSameState_GivesAnObjectAsTheMethodMakesIt_NotAsTheFirstWasEditedSince()
    {
        // US-5, ПР-7: each call creates its own contact as the method writes it; editing the first one after its call
        // does not change the one the second call creates.
        var program = InSwaggerGen("""
            var info = new OpenApiInfo { Title = "T", Version = "1" };
            Docs.Reset(info);
            Docs.Make(info);
            var first = info.Contact!;
            first.Name = "Edited";
            Docs.Reset(info);
            Docs.Make(info);
            c.SwaggerDoc("v1", info);
            """, """
            static class Docs
            {
                public static void Reset(OpenApiInfo info) => info.Contact = null;
                public static void Make(OpenApiInfo info) => info.Contact = new OpenApiContact { Name = "Fresh" };
            }
            """);

        var (document, _) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.Text(document, "/info/contact/name").Should().Be("Fresh");
    }

    [Fact]
    public void ObjectADelegateOfTheHostGivesAContact_IsNotComputed_AtTheWriteOfTheDelegate()
    {
        // US-5 «уход», ПР-7: each call of Make registers a delegate of the host that gives info a contact — a write of a
        // delegate into the object it captures, which is not modeled: info is not computed, with the warning of info at
        // that write — never "Edited".
        var program = ProgramHeader + """
            var info = new OpenApiInfo { Title = "T", Version = "1" };
            var host = builder.Host;
            Docs.Reset(info);
            Docs.Make(host, info);
            var first = info.Contact!;
            first.Name = "Edited";
            Docs.Reset(info);
            Docs.Make(host, info);
            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", info));
            builder.Build().Run();
            static class Docs
            {
                public static void Reset(OpenApiInfo info) => info.Contact = null;
                public static void Make(ConfigureHostBuilder host, OpenApiInfo info)
                {
                    var contact = new OpenApiContact { Name = "Fresh" };
                    host.ConfigureServices((_, _) => info.Contact = contact); // MARK
                }
            }
            """;

        var (document, diagnostics) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.Text(document, "/info/contact/name").Should().Be("ConditionalFormsApi", TraceBuild.Seen(diagnostics));
        diagnostics.Should().Contain(d => d.Code == ExtractionDiagnosticCodes.DocumentMetadataNotStatic && d.SourceLocation == ProgramLine(program, "// MARK"),
            TraceBuild.Seen(diagnostics));
    }

    [Fact]
    public void LocalFunctionRegisteringADelegateOverAVariableOfItsCaller_GivesEachCallTheLastValueOfItsOwnVariable()
    {
        // ПР-7: each call of Add registers a delegate that reads its own meta in its last value — "First" for the first
        // call, "Second" for the second — though the local function is called in the same state both times.
        var program = ProgramHeader + """
            var services = builder.Services;
            var seed = new OpenApiInfo { Title = "T", Version = "Seed" };
            Setup.Add(services, seed, "First");
            Setup.Add(services, seed, "Second");
            builder.Build().Run();
            static class Setup
            {
                public static void Add(IServiceCollection services, OpenApiInfo seed, string finalName)
                {
                    var meta = seed;
                    Register();
                    meta = new OpenApiInfo { Version = finalName };

                    void Register() => services.AddSwaggerGen(o =>
                        o.AddSecurityDefinition(meta.Version!, new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "X-Key" }));
                }
            }
            """;

        var (document, _) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.SchemeNames(document).Should().BeEquivalentTo(["First", "Second"]);
    }

    [Fact]
    public void LocalFunctionPassingAVariableOfItsCallerToAHelperInItsDelegate_GivesEachCallTheLastValueOfItsOwnVariable()
    {
        // ПР-7: each call of Add registers a delegate that hands its own meta, read in its last value, to the helper that
        // declares the scheme — "First" for the first call, "Second" for the second — though the local function is called
        // in the same state both times.
        var program = ProgramHeader + """
            var services = builder.Services;
            var seed = new OpenApiInfo { Title = "T", Version = "Seed" };
            Setup.Add(services, seed, "First");
            Setup.Add(services, seed, "Second");
            builder.Build().Run();
            static class Setup
            {
                public static void Add(IServiceCollection services, OpenApiInfo seed, string finalName)
                {
                    var meta = seed;
                    Register();
                    meta = new OpenApiInfo { Version = finalName };

                    void Register() => services.AddSwaggerGen(o => Define(o, meta.Version!));
                }

                static void Define(SwaggerGenOptions o, string name) =>
                    o.AddSecurityDefinition(name, new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "X-Key" });
            }
            """;

        var (document, _) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.SchemeNames(document).Should().BeEquivalentTo(["First", "Second"]);
    }

    [Fact]
    public void HelperRegisteringADelegateOverAMemberOfItsObject_CalledWithAnotherObjectOfTheSameShape_GivesEachItsOwnLastValue()
    {
        // ПР-7: each delegate reads the name of its own license in its last value — "Two" for the license of a, changed
        // after its registration, "One" for the license of b — though both licenses come from the same creation in the
        // same state at their calls.
        var program = ProgramHeader + """
            var services = builder.Services;
            var a = new OpenApiInfo { Title = "A" };
            var b = new OpenApiInfo { Title = "B" };
            Setup.Make(a);
            Setup.Make(b);
            Setup.Publish(services, a.License!);
            a.License!.Name = "Two";
            Setup.Publish(services, b.License!);
            builder.Build().Run();
            static class Setup
            {
                public static void Make(OpenApiInfo info) => info.License = new OpenApiLicense { Name = "One" };

                public static void Publish(IServiceCollection services, OpenApiLicense lic) =>
                    services.AddSwaggerGen(c => c.AddSecurityDefinition(lic.Name!,
                        new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "X-Key" }));
            }
            """;

        var (document, _) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.SchemeNames(document).Should().BeEquivalentTo(["Two", "One"]);
    }

    [Fact]
    public void TreeOfObjectsEachLevelCreatesTwiceOver_IsBuiltInBoundedMemory_AndLeavesTheObjectUnknown()
    {
        // ИНВ-5: each level creates two dictionaries and fills each with the level below, so the tree doubles at every
        // level; the objects replays make are bounded, and a call past the bound makes what it receives unknown (US-5).
        const int depth = 40;
        var levels = string.Join("\n", Enumerable.Range(0, depth).Select(i =>
            $"    public static void L{i}(OpenApiInfo info, Dictionary<string, object> root) {{ var left = new Dictionary<string, object>(); var right = new Dictionary<string, object>(); L{i + 1}(info, left); L{i + 1}(info, right); root[\"left\"] = left; root[\"right\"] = right; }}"));
        var program = InSwaggerGen("""
            var info = new OpenApiInfo { Title = "Tree", Version = "1" };
            Tree.L0(info, new Dictionary<string, object>());
            c.SwaggerDoc("v1", info);
            """, "static class Tree\n{\n" + levels + $"\n    public static void L{depth}(OpenApiInfo info, Dictionary<string, object> root) {{ }}\n}}\n");

        var (document, diagnostics) = TraceBuild.WithProgram(SwaggerDll, program);

        // The info went to a call the tool does not read: none of its values from the source, but the ones the tool gives
        // a document without them — the version and the title of the assembly — and the warning, which names the flag of
        // the version, is at a call in the tree.
        TraceBuild.Text(document, "/info/version").Should().Be("v1");
        TraceBuild.Text(document, "/info/title").Should().Be("ConditionalFormsApi");
        var warning = diagnostics.Should().ContainSingle(d => d.Code == ExtractionDiagnosticCodes.DocumentMetadataNotStatic, TraceBuild.Seen(diagnostics)).Subject;
        warning.Subjects.Should().Contain("--version");
        var tree = int.Parse(ProgramLine(program, "static class Tree")["Program.cs:".Length..], System.Globalization.CultureInfo.InvariantCulture);
        warning.SourceLocation.Should().StartWith("Program.cs:");
        int.Parse(warning.SourceLocation!["Program.cs:".Length..], System.Globalization.CultureInfo.InvariantCulture).Should().BeGreaterThan(tree);
    }

    [Fact]
    public void CallNotFollowedThatReceivesTheServices_MakesTheDocumentUnknown_WithNothingOfAnotherCall()
    {
        // ИНВ-5, ПР-6: past the bound, a call of the method is not read; what it registers is not known — not what an
        // earlier call registered. The registration of v1 it would make keeps v2 from being proved the document.
        var calls = string.Join("\n", Enumerable.Range(0, 300).Select(_ => "Setup.Dispatch(builder.Services, new NoopSetup());"));
        var program = ProgramHeader + calls + "\nSetup.Dispatch(builder.Services, new SwaggerSetup()); // MARK\n"
            + "builder.Services.AddSwaggerGen(c => c.SwaggerDoc(\"v2\", new OpenApiInfo { Title = \"Two\", Version = \"2\" }));\n"
            + "builder.Build().Run();\n" + """
            interface ISetup { void Configure(IServiceCollection services); }
            class NoopSetup : ISetup { public void Configure(IServiceCollection services) { } }
            class SwaggerSetup : ISetup
            {
                public void Configure(IServiceCollection services) =>
                    services.AddSwaggerGen(c => c.SwaggerDoc("v1", new OpenApiInfo { Title = "One", Version = "1" }));
            }
            static class Setup { public static void Dispatch(IServiceCollection services, ISetup setup) => setup.Configure(services); }
            """;

        var (document, diagnostics) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.Text(document, "/info/title").Should().Be("ConditionalFormsApi");
        diagnostics.NotApplied().Where(d => d.SourceLocation == ProgramLine(program, "// MARK"))
            .Should().NotBeEmpty(TraceBuild.Seen(diagnostics))
            .And.OnlyContain(d => d.Subjects[0] == "repetition");
    }

    [Fact]
    public void ObjectThatHoldsItself_WrittenByTheDelegate_IsResolvedInFiniteTime()
    {
        // ИНВ-5: the read of the title goes through a member that holds the read itself; the walk ends, and the title,
        // whose way the tool does not resolve, is not computed (US-5 «отказ»): the title of the assembly, with the warning
        // of info at the read of the title.
        var program = ProgramHeader + """
            var node = new Probe.OpenApiInfo { Name = "Stable" };
            node.Next = node;
            builder.Services.AddSwaggerGen(o =>
            {
                Keep(node, node.Next.Next);
                o.SwaggerDoc("v1", new Microsoft.OpenApi.OpenApiInfo { Title = node.Next.Name, Version = "1" }); // MARK
            });
            builder.Build().Run();

            static void Keep(Probe.OpenApiInfo target, Probe.OpenApiInfo value) => target.Next = value;

            static class Probe
            {
                public sealed class OpenApiInfo
                {
                    public OpenApiInfo Next { get; set; } = null!;
                    public string Name { get; init; } = "";
                }
            }
            """;

        var (document, diagnostics) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.Text(document, "/info/title").Should().Be("ConditionalFormsApi");
        diagnostics.Should().Contain(d => d.Code == ExtractionDiagnosticCodes.DocumentMetadataNotStatic && d.SourceLocation == ProgramLine(program, "// MARK"),
            TraceBuild.Seen(diagnostics));
    }

    [Fact]
    public void ChainOfCallsEachPassingTheMemberTheCallBeforeWrote_IsWalkedInBoundedDepth_AndLeavesTheTitleUnknown()
    {
        // ИНВ-5: each call in the delegate passes the member the call before it wrote, so each value holds the one before
        // — 40000 deep. The walk ends without a stack as deep as the input, and the title, whose value the tool does not
        // resolve that deep, is not computed (US-5 «отказ»): the title of the assembly, with the warning of info at a
        // write of the chain.
        const int setters = 160;
        const int runs = 250;
        var calls = string.Join("\n", Enumerable.Range(0, runs).Select(_ => "    Chain.Run(node);"));
        var program = ProgramHeader + """
            var node = new Probe.OpenApiInfo { Name = "Initial" };
            builder.Services.AddSwaggerGen(o =>
            {

            """ + calls + """

                o.SwaggerDoc("v1", new Microsoft.OpenApi.OpenApiInfo { Title = node.Name, Version = "1" });
            });
            builder.Build().Run();

            static class Probe
            {
                public sealed class OpenApiInfo
                {
                    public string Name { get; set; } = "";
                }
            }

            static class Chain
            {
                public static void Run(Probe.OpenApiInfo o)
                {

            """ + string.Join("\n", Enumerable.Range(0, setters).Select(i => $"        W{i}(o, o.Name);")) + """

                }

            """ + string.Join("\n", Enumerable.Range(0, setters).Select(i => $"    public static void W{i}(Probe.OpenApiInfo o, string v) => o.Name = v;")) + """

            }
            """;

        var (document, diagnostics) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.Text(document, "/info/title").Should().Be("ConditionalFormsApi");
        var chain = int.Parse(ProgramLine(program, "static class Chain")["Program.cs:".Length..], System.Globalization.CultureInfo.InvariantCulture);
        diagnostics.Should().Contain(d => d.Code == ExtractionDiagnosticCodes.DocumentMetadataNotStatic && d.SourceLocation != null
                && d.SourceLocation.StartsWith("Program.cs:", StringComparison.Ordinal)
                && int.Parse(d.SourceLocation.Substring("Program.cs:".Length), System.Globalization.CultureInfo.InvariantCulture) > chain,
            TraceBuild.Seen(diagnostics));
    }

    [Fact]
    public void CallNotFollowedThatReceivesTheServicesAndOptions_MakesTheSettingsOfOtherOptionsUnknown()
    {
        // ИНВ-5, ПР-6 «последнее побеждает» (JSON): past the bound, a call that receives the collection may register any
        // options, not only the ones it receives; its JSON policy may come last, so the policy is unknown — the default —
        // with the warning of json at the call.
        var calls = string.Join("\n", Enumerable.Range(0, 300).Select(i => $"        Json.Setup(services, h, \"t{i}\");{(i == 299 ? " // MARK" : "")}"));
        var body = """
            builder.Host.ConfigureServices((context, services) =>
                services.ConfigureHttpJsonOptions(h =>
                {

            """ + calls + """

                }));
            """;

        var (document, diagnostics) = BuildModernApi(body, """
            static class Json
            {
                public static void Setup(IServiceCollection services, Microsoft.AspNetCore.Http.Json.JsonOptions h, string tag) =>
                    services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower);
            }
            """);

        var name = PropertyName(document, "OrderSummaryHttp");
        name.Should().NotContain("_");
        char.IsLower(name[0]).Should().BeTrue(name);
        diagnostics.NotApplied().Where(d => d.SourceLocation == ProgramLine(JsonHeader + body, "// MARK"))
            .Should().Contain(d => d.Feature == "json" && d.Subjects[0] == "repetition", TraceBuild.Seen(diagnostics));
    }

    [Fact]
    public void CallNotFollowedThatReceivesTheServices_MakesAPostConfigureBeforeItUnknown()
    {
        // ИНВ-5, ПР-6: PostConfigure runs after every Configure, and the call past the bound may register a PostConfigure
        // of its own, which runs after the one before it — the policy is unknown (the default), with the warning of json.
        var calls = string.Join("\n", Enumerable.Range(0, 300).Select(i => $"Setup.Run(builder.Services, \"t{i}\");{(i == 299 ? " // MARK" : "")}"));
        var body = """
            builder.Services.AddControllers();
            builder.Services.PostConfigure<Microsoft.AspNetCore.Mvc.JsonOptions>(o => o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower);

            """ + calls;

        var (document, diagnostics) = BuildModernApi(body, """
            static class Setup { public static void Run(IServiceCollection services, string tag) => services.AddControllers(); }
            """);

        var name = PropertyName(document, "OrderSummaryHttp");
        name.Should().NotContain("_");
        char.IsLower(name[0]).Should().BeTrue(name);
        diagnostics.NotApplied().Where(d => d.SourceLocation == ProgramLine(JsonHeader + body, "// MARK"))
            .Should().Contain(d => d.Feature == "json" && d.Subjects[0] == "repetition", TraceBuild.Seen(diagnostics));
    }

    [Fact]
    public void CallNotFollowedThatReceivesTheServices_MakesTheNameOfADefinitionBeforeItUnknown()
    {
        // ИНВ-5, ПР-6: the registrations of AddJwtBearer come before the definitions, and the call past the bound may
        // register one of any name: the scheme of a definition before it is not written, with the warning of security.
        var calls = string.Join("\n", Enumerable.Range(0, 300).Select(i => $"Setup.Run(builder.Services, \"t{i}\");{(i == 299 ? " // MARK" : "")}"));
        var program = ProgramHeader + "builder.Services.AddSwaggerGen(c =>\n{\n    c.SwaggerDoc(\"v1\", new OpenApiInfo { Title = \"T\", Version = \"1\" });\n    "
            + KeyScheme + "\n});\n" + calls + "\nbuilder.Build().Run();\n"
            + "static class Setup { public static void Run(IServiceCollection services, string tag) => services.AddRouting(); }\n";

        var (document, diagnostics) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.SchemeNames(document).Should().NotContain("K");
        diagnostics.NotApplied().Where(d => d.SourceLocation == ProgramLine(program, "// MARK"))
            .Should().Contain(d => d.Feature == "security" && d.Subjects[0] == "repetition", TraceBuild.Seen(diagnostics));
    }

    [Fact]
    public void CallNotFollowedThatReceivesTheDocumentOfATransformer_MakesItsInfoUnknown()
    {
        // ИНВ-5, ПР-6: past the bound, a call of a method that receives the document of a built-in transformer may set its
        // info: the title is none of the values the calls write but the fallback, and the warning of info is at the call.
        var calls = string.Join("\n", Enumerable.Range(0, 300).Select(i => $"    Docs.Apply(document, \"Late{i}\");{(i == 299 ? " // MARK" : "")}"));
        var program = """
            using Microsoft.AspNetCore.OpenApi;
            using Microsoft.OpenApi;

            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddOpenApi(o => o.AddDocumentTransformer((document, context, ct) =>
            {

            """ + calls + """

                return Task.CompletedTask;
            }));
            builder.Build().Run();

            static class Docs
            {
                public static void Apply(OpenApiDocument document, string title) => document.Info = new OpenApiInfo { Title = title, Version = "1" };
            }
            """;

        var (document, diagnostics) = TraceBuild.WithProgram(TestPaths.FixtureDll("InfoTransformerApi"), program);

        // The title the tool gives a document without one: the name of the assembly.
        TraceBuild.Text(document, "/info/title").Should().Be("InfoTransformerApi");
        diagnostics.NotApplied().Where(d => d.SourceLocation == ProgramLine(program, "// MARK"))
            .Should().Contain(d => d.Feature == "info" && d.Subjects[0] == "repetition", TraceBuild.Seen(diagnostics));
    }

    [Fact]
    public void CallNotFollowedAfterTheFirstDeclaration_MayRegisterAnyDocument_AndMakesALaterFieldUnknown()
    {
        // ИНВ-5, ПР-6: past the bound (reached on another collection), the call on the host's collection may register a
        // transformer of v1 — whatever its arguments say — before the later one: the title is the one the tool gives a
        // document without it, with the warning of info at the call.
        var calls = string.Join("\n", Enumerable.Range(0, 300).Select(i => $"Setup.Run(other, \"t{i}\");"));
        var program = """
            using Microsoft.AspNetCore.OpenApi;
            using Microsoft.OpenApi;

            var builder = WebApplication.CreateBuilder(args);
            var services = builder.Services;
            var other = new ServiceCollection();

            """ + calls + """

            services.AddOpenApi("v1");
            Setup.Run(services, "last"); // MARK
            services.AddOpenApi("v1", o => o.AddDocumentTransformer((document, context, ct) =>
            {
                document.Info = new OpenApiInfo { Title = "Later" };
                return Task.CompletedTask;
            }));
            builder.Build().Run();

            static class Setup
            {
                public static void Run(IServiceCollection services, string tag) =>
                    services.AddOpenApi("v1", o => o.AddDocumentTransformer((document, context, ct) =>
                    {
                        document.Info = new OpenApiInfo { Title = "Hidden" };
                        return Task.CompletedTask;
                    }));
            }
            """;

        var (document, diagnostics) = TraceBuild.WithProgram(TestPaths.FixtureDll("InfoTransformerApi"), program);

        TraceBuild.Text(document, "/info/title").Should().Be("InfoTransformerApi");
        diagnostics.NotApplied().Where(d => d.SourceLocation == ProgramLine(program, "// MARK"))
            .Should().Contain(d => d.Feature == "info" && d.Subjects[0] == "repetition", TraceBuild.Seen(diagnostics));
    }

    [Fact]
    public void MethodGroupNotFollowedBeforeTheFirstDeclaration_MakesTheDocumentUnknown()
    {
        // ИНВ-5, ПР-6: past the bound, a method group registered for SwaggerGenOptions is not read; it may declare another
        // document before the known one, so the document is not chosen — the title of the assembly — with its warning.
        var registrations = string.Join("\n", Enumerable.Range(0, 300).Select(_ => "builder.Services.AddSwaggerGen(Setup.Configure);"));
        var program = ProgramHeader + registrations + """

            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", new OpenApiInfo { Title = "Known", Version = "1" }));
            builder.Build().Run();
            static class Setup { public static void Configure(SwaggerGenOptions c) { } }
            """;

        var (document, diagnostics) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.Text(document, "/info/title").Should().Be("ConditionalFormsApi");
        diagnostics.NotApplied().Should().Contain(d => d.Feature == "info" && d.Subjects[0] == "repetition", TraceBuild.Seen(diagnostics));
    }

    [Fact]
    public void CallNotFollowedThatReceivesTheServices_MayRemoveTheRegistrationsBeforeIt()
    {
        // ИНВ-5, ПР-5, ПР-6: past the bound (reached on another collection), the call on the host's collection may remove
        // the registrations of SwaggerGenOptions made so far: the declaration before it is not proved, no document is
        // chosen — the title of the assembly — with the warning of info at the call.
        var calls = string.Join("\n", Enumerable.Range(0, 300).Select(i => $"Setup.Run(other, \"t{i}\");"));
        var program = "using Microsoft.Extensions.DependencyInjection.Extensions;\nusing Microsoft.Extensions.Options;\n" + ProgramHeader + """
            var other = new ServiceCollection();
            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", new OpenApiInfo { Title = "Removed", Version = "1" }));

            """ + calls + """

            Setup.Run(builder.Services, "last"); // MARK
            builder.Build().Run();
            static class Setup
            {
                public static void Run(IServiceCollection services, string tag) => services.RemoveAll<IConfigureOptions<SwaggerGenOptions>>();
            }
            """;

        var (document, diagnostics) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.Text(document, "/info/title").Should().Be("ConditionalFormsApi");
        diagnostics.NotApplied().Where(d => d.SourceLocation == ProgramLine(program, "// MARK"))
            .Should().Contain(d => d.Feature == "info" && d.Subjects[0] == "repetition", TraceBuild.Seen(diagnostics));
    }

    [Fact]
    public void CallNotFollowedThatReceivesTheServicesInAMemberOfItsArgument_MayRemoveTheRegistrationsBeforeIt()
    {
        // ИНВ-5, ПР-5, ПР-6: past the bound (reached on another collection), the call receives the host's collection in a
        // member of its argument, which the body reads; it may remove the registrations of SwaggerGenOptions made so far:
        // the declaration before it is not proved, no document is chosen — the title of the assembly — with the warning of
        // info at the call.
        var calls = string.Join("\n", Enumerable.Range(0, 300).Select(i => $"Setup.Run(new Box.OpenApiInfo {{ Services = other }}, \"t{i}\");"));
        var program = "using Microsoft.Extensions.DependencyInjection.Extensions;\nusing Microsoft.Extensions.Options;\n" + ProgramHeader + """
            var other = new ServiceCollection();
            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", new OpenApiInfo { Title = "Removed", Version = "1" }));

            """ + calls + """

            Setup.Run(new Box.OpenApiInfo { Services = builder.Services }, "last"); // MARK
            builder.Build().Run();
            static class Setup
            {
                public static void Run(Box.OpenApiInfo box, string tag) => box.Services.RemoveAll<IConfigureOptions<SwaggerGenOptions>>();
            }
            static class Box
            {
                public sealed class OpenApiInfo
                {
                    public IServiceCollection Services { get; set; } = null!;
                }
            }
            """;

        var (document, diagnostics) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.Text(document, "/info/title").Should().Be("ConditionalFormsApi");
        diagnostics.NotApplied().Where(d => d.SourceLocation == ProgramLine(program, "// MARK"))
            .Should().Contain(d => d.Feature == "info" && d.Subjects[0] == "repetition", TraceBuild.Seen(diagnostics));
    }

    [Fact]
    public void CallNotFollowedInTheDelegateOfARegistrationOnAnotherCollection_LeavesTheHostsDeclarationApplied()
    {
        // ПР-5: past the bound, the call that receives the host's collection stands in the delegate of a registration on
        // another collection, which does not run on the host's configuration: it removes nothing of the host's, and the
        // declaration before it stays applied.
        var calls = string.Join("\n", Enumerable.Range(0, 300).Select(i => $"Setup.Run(other, \"t{i}\");"));
        var program = ProgramHeader + """
            var other = new ServiceCollection();
            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", new OpenApiInfo { Title = "Kept", Version = "1" }));

            """ + calls + """

            other.AddSwaggerGen(_ => Setup.Run(builder.Services, "last"));
            builder.Build().Run();
            static class Setup
            {
                public static void Run(IServiceCollection services, string tag) { }
            }
            """;

        var (document, diagnostics) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.Text(document, "/info/title").Should().Be("Kept");
        diagnostics.Should().NotContain(d => d.Code == ExtractionDiagnosticCodes.DocumentMetadataNotStatic, TraceBuild.Seen(diagnostics));
    }

    [Fact]
    public void CallNotFollowedThatReceivesTheServices_MayReadTheOptionsBeforeALaterRegistration()
    {
        // ИНВ-5, ПР-7: past the bound (reached on another collection), the call on the host's collection may build a
        // service provider and read the JSON options before the configuration ends: the moment they are observed is
        // unknown, so the policy a later PostConfigure sets is unknown — the default — with the warning of json at the call.
        var calls = string.Join("\n", Enumerable.Range(0, 300).Select(i => $"Setup.Run(other, \"t{i}\");"));
        var body = """
            var other = new ServiceCollection();
            builder.Services.AddControllers();

            """ + calls + """

            Setup.Run(builder.Services, "last"); // MARK
            builder.Services.PostConfigure<Microsoft.AspNetCore.Mvc.JsonOptions>(o => o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower);
            """;

        var (document, diagnostics) = BuildModernApi(body, """
            static class Setup { public static void Run(IServiceCollection services, string tag) => services.AddRouting(); }
            """);

        // The policy is the default: camelCase of the property RealDtoMarker (US-4).
        PropertyName(document, "OrderSummaryHttp").Should().Be("realDtoMarker");
        diagnostics.NotApplied().Where(d => d.SourceLocation == ProgramLine(JsonHeader + body, "// MARK"))
            .Should().Contain(d => d.Feature == "json" && d.Subjects[0] == "repetition", TraceBuild.Seen(diagnostics));
    }

    [Fact]
    public void OptionsClassOfSwaggerGenThatDoesNotBind_LeavesALaterJwtSchemeWritten()
    {
        // ПР-6: an options class of SwaggerGenOptions configures those options and registers no authentication scheme; an
        // AddJwtBearer after it is the scheme Jwt, whatever the class does with the definitions.
        var program = "using Microsoft.Extensions.Options;\n" + ProgramHeader + """
            builder.Services.AddTransient<IConfigureOptions<SwaggerGenOptions>, MissingSwaggerSetup>();
            builder.Services.AddAuthentication().AddJwtBearer("Jwt", o => { });
            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", new OpenApiInfo { Title = "T", Version = "1" }));
            builder.Build().Run();
            """;

        var (document, _) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.SchemeNames(document).Should().Contain("Jwt");
    }

    [Theory]
    [InlineData("last = v + title;")]
    [InlineData("last = title!;")]
    public void CallNotFollowedOfALocalFunction_LeavesAVariableItOnlyReadsComputed(string write)
    {
        // ИНВ-5, US-5 «отказ»: a call past the bound makes unknown what it may change — the variable the function
        // writes — and the fields the refusal does not touch stay computed: the title it only reads, also through the
        // null-forgiving operator.
        var calls = string.Join("\n", Enumerable.Range(0, 300).Select(i => $"Note(\"w{i}\");"));
        var program = ProgramHeader + """
            var title = "Kept";
            var last = "";
            void Note(string v) { WRITE }

            """ + calls + """

            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", new OpenApiInfo { Title = title, Version = "1" }));
            builder.Build().Run();
            """;
        program = program.Replace("WRITE", write);

        var (document, diagnostics) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.Text(document, "/info/title").Should().Be("Kept");
        diagnostics.Should().NotContain(d => d.Code == ExtractionDiagnosticCodes.DocumentMetadataNotStatic, TraceBuild.Seen(diagnostics));
    }

    [Fact]
    public void CallNotFollowedThatReceivesTheApiExplorerOptions_GivesTheWarningOfEachFieldAtTheCall()
    {
        // ИНВ-5, ПР-9: past the bound, a call of a method that receives ApiExplorerOptions is not read; it may set either
        // field, and the unit of the warnings of these options is the field: one api-version.setting-not-static each.
        var calls = string.Join("\n", Enumerable.Range(0, 300).Select(i => $"    Set(o, \"V{i}\");{(i == 299 ? " // MARK" : "")}"));
        var program = """
            using Asp.Versioning.ApiExplorer;

            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddControllers();
            builder.Services.AddApiVersioning().AddMvc().AddApiExplorer(o =>
            {

            """ + calls + """

            });
            var app = builder.Build();
            app.MapControllers();
            app.Run();

            static void Set(ApiExplorerOptions o, string format) => o.SubstitutionFormat = format;
            """;

        var diagnostics = BuildWithProgram(TestPaths.FixtureDll("ApiExplorerFormsApi"), program);

        diagnostics.Where(d => d.Code == ExtractionDiagnosticCodes.ApiVersionSettingNotStatic && d.SourceLocation == ProgramLine(program, "// MARK"))
            .Select(d => d.Subjects.Single())
            .Should().BeEquivalentTo(["SubstituteApiVersionInUrl", "SubstitutionFormat"], TraceBuild.Seen(diagnostics));
        diagnostics.Should().NotContain(d => d.Code == ExtractionDiagnosticCodes.DocumentConfigurationNotApplied && d.Feature == "paths");
    }

    [Fact]
    public void CallNotFollowedThatReceivesTheServices_AfterAnAssignmentOfApiExplorerOptions_GivesOneWarningOfTheFieldAtTheCall()
    {
        // ИНВ-5, ПР-9, SC-002: past the bound (reached on another collection), the call on the host's collection may set
        // the field, remove its assignment and read it early — one outcome of one call: one api-version.setting-not-static
        // for the field, at the call.
        var calls = string.Join("\n", Enumerable.Range(0, 300).Select(i => $"Setup.Run(other, \"t{i}\");"));
        var program = """
            using Asp.Versioning.ApiExplorer;

            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddControllers();
            var other = new ServiceCollection();
            builder.Services.AddApiVersioning().AddMvc().AddApiExplorer(o => o.SubstituteApiVersionInUrl = true);

            """ + calls + """

            Setup.Run(builder.Services, "last"); // MARK
            var app = builder.Build();
            app.MapControllers();
            app.Run();

            static class Setup
            {
                public static void Run(IServiceCollection services, string tag) { }
            }
            """;

        var diagnostics = BuildWithProgram(TestPaths.FixtureDll("ApiExplorerFormsApi"), program);

        diagnostics.Where(d => d.Code == ExtractionDiagnosticCodes.ApiVersionSettingNotStatic && d.Subjects.Contains("SubstituteApiVersionInUrl"))
            .Should().ContainSingle(TraceBuild.Seen(diagnostics))
            .Which.SourceLocation.Should().Be(ProgramLine(program, "// MARK"));
    }

    [Fact]
    public void CallNotFollowedThatReceivesTheServicesInAMemberOfAHolderOfAnyType_MayRemoveTheRegistrationsBeforeIt()
    {
        // ИНВ-5, ПР-5, ПР-6: the calls that reach the bound come before the registration, so their removals on a
        // collection the walk does not know touch nothing of it; past the bound, the call receives the host's collection
        // in a member of a holder of the project and may remove the registration: no document is chosen — the title of
        // the assembly — with the warning of info at the call.
        var calls = string.Join("\n", Enumerable.Range(0, 300).Select(i => $"Setup.Run(new Holder {{ Services = other }}, \"t{i}\");"));
        var program = "using Microsoft.Extensions.DependencyInjection.Extensions;\nusing Microsoft.Extensions.Options;\n" + ProgramHeader + """
            var other = new ServiceCollection();

            """ + calls + """

            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", new OpenApiInfo { Title = "Removed", Version = "1" }));
            Setup.Run(new Holder { Services = builder.Services }, "last"); // MARK
            builder.Build().Run();
            static class Setup
            {
                public static void Run(Holder box, string tag) => box.Services.RemoveAll<IConfigureOptions<SwaggerGenOptions>>();
            }
            sealed class Holder
            {
                public IServiceCollection Services { get; set; } = null!;
            }
            """;

        var (document, diagnostics) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.Text(document, "/info/title").Should().Be("ConditionalFormsApi", TraceBuild.Seen(diagnostics));
        diagnostics.NotApplied().Where(d => d.SourceLocation == ProgramLine(program, "// MARK"))
            .Should().Contain(d => d.Feature == "info" && d.Subjects[0] == "repetition", TraceBuild.Seen(diagnostics));
    }

    [Fact]
    public void CallNotFollowedThatReceivesTheServicesInAKeyOfADictionary_MayRemoveTheRegistrationsBeforeIt()
    {
        // ИНВ-5, ПР-5, ПР-6: the calls that reach the bound come before the registration; past the bound, the call
        // receives the host's collection in a member of an object that is a key of the dictionary it receives, and may
        // remove the registration: no document is chosen — the title of the assembly — with the warning of info at the
        // call.
        var calls = string.Join("\n", Enumerable.Range(0, 300).Select(i =>
            $"Setup.Run(new Dictionary<Box.OpenApiInfo, string> {{ [new Box.OpenApiInfo {{ Services = other }}] = \"x\" }}, \"t{i}\");"));
        var program = "using Microsoft.Extensions.DependencyInjection.Extensions;\nusing Microsoft.Extensions.Options;\n" + ProgramHeader + """
            var other = new ServiceCollection();

            """ + calls + """

            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", new OpenApiInfo { Title = "Removed", Version = "1" }));
            var box = new Box.OpenApiInfo { Services = builder.Services };
            Setup.Run(new Dictionary<Box.OpenApiInfo, string> { [box] = "x" }, "last"); // MARK
            builder.Build().Run();
            static class Setup
            {
                public static void Run(Dictionary<Box.OpenApiInfo, string> map, string tag)
                {
                    foreach (var key in map.Keys)
                        key.Services.RemoveAll<IConfigureOptions<SwaggerGenOptions>>();
                }
            }
            static class Box
            {
                public sealed class OpenApiInfo
                {
                    public IServiceCollection Services { get; set; } = null!;
                }
            }
            """;

        var (document, diagnostics) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.Text(document, "/info/title").Should().Be("ConditionalFormsApi");
        diagnostics.NotApplied().Where(d => d.SourceLocation == ProgramLine(program, "// MARK"))
            .Should().Contain(d => d.Feature == "info" && d.Subjects[0] == "repetition", TraceBuild.Seen(diagnostics));
    }

    [Fact]
    public void CallNotFollowedInADelegateThatReceivesAWrapperOfACapturedVariable_LeavesTheObjectOfTheVariableUnknown()
    {
        // ПР-7, ИНВ-5: past the bound, the call in the delegate receives a wrapper over the captured alias, which holds
        // shown when the delegate runs: the call may rename shown, whose title is not computed (US-5 «отказ») — the title
        // of the assembly, with a warning of info.
        var calls = string.Join("\n", Enumerable.Range(0, 300).Select(i => $"Setup.Run(new Box.OpenApiInfo {{ Value = new OpenApiInfo() }}, \"t{i}\");"));
        var program = ProgramHeader + """
            var other = new OpenApiInfo { Title = "Other", Version = "1" };
            var shown = new OpenApiInfo { Title = "Kept", Version = "1" };
            var alias = other;

            """ + calls + """

            builder.Services.AddSwaggerGen(o =>
            {
                Setup.Run(new Box.OpenApiInfo { Value = alias }, "last"); // MARK
                o.SwaggerDoc("v1", shown);
            });
            alias = shown;
            builder.Build().Run();
            static class Setup
            {
                public static void Run(Box.OpenApiInfo box, string tag) => box.Value!.Title = "Changed";
            }
            static class Box
            {
                public sealed class OpenApiInfo
                {
                    public Microsoft.OpenApi.OpenApiInfo? Value { get; set; }
                }
            }
            """;

        var (document, diagnostics) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.Text(document, "/info/title").Should().Be("ConditionalFormsApi", TraceBuild.Seen(diagnostics));
        diagnostics.Should().Contain(d => d.Code == ExtractionDiagnosticCodes.DocumentMetadataNotStatic
            || (d.Code == ExtractionDiagnosticCodes.DocumentConfigurationNotApplied && d.Feature == "info"), TraceBuild.Seen(diagnostics));
    }

    [Fact]
    public void ReadOfAMemberAfterAWriteThroughAVariableGivenAnotherObjectLater_IsNotTheValueOfThatWrite()
    {
        // ПР-7: the delegate runs after the configuration, when alias holds another object: Rename renames that one, and
        // target.Title is still "Kept" when Define reads it. The tool does not follow which object Rename renames, and the
        // name Define reads after it is not computed (US-5 «отказ»): no scheme, with the warning of its area — never
        // "Changed".
        var program = ProgramHeader + """
            var target = new OpenApiInfo { Title = "Kept", Version = "1" };
            var alias = target;
            builder.Services.AddSwaggerGen(o =>
            {
                Rename(alias);
                Define(o, target.Title!);
            });
            alias = new OpenApiInfo { Title = "Other" };
            builder.Build().Run();

            static void Rename(OpenApiInfo info) => info.Title = "Changed";
            static void Define(SwaggerGenOptions c, string name) =>
                c.AddSecurityDefinition(name, new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "X-Key" });
            """;

        var (document, diagnostics) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.SchemeNames(document).Should().BeEmpty(TraceBuild.Seen(diagnostics));
        diagnostics.Should().Contain(d => d.Code == ExtractionDiagnosticCodes.SecurityDefinitionNonLiteralName
            && d.SourceLocation == ProgramLine(program, "c.AddSecurityDefinition(name"), TraceBuild.Seen(diagnostics));
    }

    [Fact]
    public void WriteThroughAMemberAfterAWriteThroughAVariableGivenAnotherObjectLater_IsNotTheWriteOfTheShownObject()
    {
        // ПР-7: the delegate runs when alias holds another holder: alias.Value = shown sets that holder, and
        // holder.Value is still its first object, which the second write renames; shown keeps "Kept". The second write
        // goes where the refused first one leads, which the tool does not follow: the title is not computed (US-5
        // «отказ») — the title of the assembly, with the warning of info — never "Changed".
        var program = ProgramHeader + """
            var holder = new Box.OpenApiInfo { Value = new OpenApiInfo { Title = "First", Version = "1" } };
            var shown = new OpenApiInfo { Title = "Kept", Version = "1" };
            var alias = holder;
            builder.Services.AddSwaggerGen(o =>
            {
                alias.Value = shown;
                holder.Value!.Title = "Changed";
                o.SwaggerDoc("v1", shown);
            });
            alias = new Box.OpenApiInfo();
            builder.Build().Run();

            static class Box
            {
                public sealed class OpenApiInfo
                {
                    public Microsoft.OpenApi.OpenApiInfo? Value { get; set; }
                }
            }
            """;

        var (document, diagnostics) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.Text(document, "/info/title").Should().Be("ConditionalFormsApi", TraceBuild.Seen(diagnostics));
        diagnostics.Should().Contain(d => d.Code == ExtractionDiagnosticCodes.DocumentMetadataNotStatic, TraceBuild.Seen(diagnostics));
    }

    [Theory]
    [InlineData(70)]
    [InlineData(130)]
    public void WriteThroughAMemberPathDeeperThanTheWalkFollows_LeavesTheTitleUnknown(int depth)
    {
        // ПР-7, ИНВ-5: the delegate stores target at the end of a chain of holders and renames what it stored, deeper than
        // the tool resolves the chain at 130 — 70 within it: the title is not computed
        // (US-5 «отказ») — the title of the assembly, with the warning of info — never the "Kept" the write replaced.
        var chain = string.Concat(Enumerable.Repeat(".Next!", depth));
        var nested = string.Concat(Enumerable.Repeat("new Box.OpenApiInfo { Next = ", depth)) + "new Box.OpenApiInfo()" + new string('}', depth);
        var program = ProgramHeader + "var target = new OpenApiInfo { Title = \"Kept\", Version = \"1\" };\nvar root = " + nested + ";\n" + """
            builder.Services.AddSwaggerGen(o =>
            {
                root CHAIN.Value = target;
                Rename(root CHAIN.Value!);
                o.SwaggerDoc("v1", target);
            });
            builder.Build().Run();

            static void Rename(OpenApiInfo info) => info.Title = "Changed";

            static class Box
            {
                public sealed class OpenApiInfo
                {
                    public OpenApiInfo? Next { get; set; }
                    public Microsoft.OpenApi.OpenApiInfo? Value { get; set; }
                }
            }
            """.Replace("root CHAIN", "root" + chain);

        var (document, diagnostics) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.Text(document, "/info/title").Should().Be("ConditionalFormsApi", TraceBuild.Seen(diagnostics));
        diagnostics.Should().Contain(d => d.Code == ExtractionDiagnosticCodes.DocumentMetadataNotStatic, TraceBuild.Seen(diagnostics));
    }

    [Fact]
    public void HelperWrappingAWriteThroughACapturedVariable_ReplayedOnAnObjectOfTheSameShape_LeavesItsTitle()
    {
        // ПР-7: both delegates run when alias holds a again: Touch renames a in both, and b keeps "Kept". The title is
        // "Kept", or not computed with the warning of info (US-5 «отказ») — never "Changed".
        var program = ProgramHeader + """
            var services = builder.Services;
            var ha = new Box.OpenApiInfo();
            var hb = new Box.OpenApiInfo();
            Setup.Make(ha);
            Setup.Make(hb);
            var a = ha.Value!;
            var b = hb.Value!;
            Setup.Reset(a);
            Setup.Reset(b);
            var alias = a;
            void Touch() => alias.Title = "Changed";
            void Wrap() => Touch();
            services.AddSwaggerGen(_ =>
            {
                Touch();
                Setup.Reset(a);
                Wrap();
            });
            alias = b;
            services.AddSwaggerGen(o =>
            {
                Wrap();
                o.SwaggerDoc("v1", b);
            });
            alias = a;
            builder.Build().Run();

            static class Setup
            {
                public static void Make(Box.OpenApiInfo holder) => holder.Value = new OpenApiInfo { Version = "1" };
                public static void Reset(OpenApiInfo info) => info.Title = "Kept";
            }
            static class Box
            {
                public sealed class OpenApiInfo
                {
                    public Microsoft.OpenApi.OpenApiInfo? Value { get; set; }
                }
            }
            """;

        var (document, diagnostics) = TraceBuild.WithProgram(SwaggerDll, program);

        var title = TraceBuild.Text(document, "/info/title");
        title.Should().BeOneOf(["Kept", "ConditionalFormsApi"], TraceBuild.Seen(diagnostics));
        if (title == "ConditionalFormsApi")
            diagnostics.Should().Contain(d => d.Code == ExtractionDiagnosticCodes.DocumentMetadataNotStatic, TraceBuild.Seen(diagnostics));
    }

    [Fact]
    public void CallNotFollowedThatReceivesTheServicesInAMemberOfAnAnonymousObject_MayRemoveTheRegistrationsBeforeIt()
    {
        // ИНВ-5, ПР-5, ПР-6: the calls that reach the bound come before the registration, when the anonymous holder holds
        // another collection; past the bound, the call reads the host's collection from the holder and may remove the
        // registration: no document is chosen — the title of the assembly — with the warning of info at the call.
        var calls = string.Join("\n", Enumerable.Range(0, 256).Select(i => $"Remove(\"t{i}\");"));
        var program = "using Microsoft.Extensions.DependencyInjection.Extensions;\nusing Microsoft.Extensions.Options;\n" + ProgramHeader + """
            var holder = new { Services = (IServiceCollection)new ServiceCollection() };

            """ + calls + """

            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", new OpenApiInfo { Title = "Removed", Version = "1" }));
            holder = new { Services = builder.Services };
            Remove("last"); // MARK
            builder.Build().Run();

            void Remove(string tag) => holder.Services.RemoveAll<IConfigureOptions<SwaggerGenOptions>>();
            """;

        var (document, diagnostics) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.Text(document, "/info/title").Should().Be("ConditionalFormsApi", TraceBuild.Seen(diagnostics));
        diagnostics.NotApplied().Where(d => d.SourceLocation == ProgramLine(program, "// MARK"))
            .Should().Contain(d => d.Feature == "info" && d.Subjects[0] == "repetition", TraceBuild.Seen(diagnostics));
    }

    [Fact]
    public void CallNotFollowedThatReceivesAnInfoInAHolderOfAnyType_LeavesItsTitleUnknown()
    {
        // ИНВ-5, US-5 «отказ»: past the bound, the call receives shown in a holder of the project and renames it: the title
        // is not computed — the title of the assembly, with the warning of info — never the "Kept" the call replaced.
        var calls = string.Join("\n", Enumerable.Range(0, 300).Select(i => $"Setup.Run(new Holder {{ Value = new OpenApiInfo() }}, \"t{i}\");"));
        var program = ProgramHeader + """
            var shown = new OpenApiInfo { Title = "Kept", Version = "1" };

            """ + calls + """

            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", shown));
            Setup.Run(new Holder { Value = shown }, "last"); // MARK
            builder.Build().Run();
            static class Setup
            {
                public static void Run(Holder box, string tag) => box.Value!.Title = "Changed";
            }
            sealed class Holder
            {
                public Microsoft.OpenApi.OpenApiInfo? Value { get; set; }
            }
            """;

        var (document, diagnostics) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.Text(document, "/info/title").Should().Be("ConditionalFormsApi", TraceBuild.Seen(diagnostics));
        diagnostics.Should().Contain(d => d.Code == ExtractionDiagnosticCodes.DocumentMetadataNotStatic, TraceBuild.Seen(diagnostics));
    }

    public static TheoryData<string> WritesThroughAHolderTheWalkDoesNotFollow => new()
    {
        // A holder of the project, written in a method of the project.
        """
        var shown = new OpenApiInfo { Title = "Kept", Version = "1" };
        builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", shown));
        Setup.Run(new Holder { Value = shown });
        builder.Build().Run();
        static class Setup
        {
            public static void Run(Holder box) => box.Value!.Title = "Changed";
        }
        sealed class Holder
        {
            public Microsoft.OpenApi.OpenApiInfo? Value { get; set; }
        }
        """,
        // An anonymous holder, written where it is made.
        """
        var shown = new OpenApiInfo { Title = "Kept", Version = "1" };
        builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", shown));
        var box = new { Value = shown };
        box.Value.Title = "Changed";
        builder.Build().Run();
        """,
    };

    [Theory]
    [MemberData(nameof(WritesThroughAHolderTheWalkDoesNotFollow))]
    public void WriteOfAnInfoThroughAHolderTheWalkDoesNotFollow_IsNotLost(string body)
    {
        // US-5, ПР-7: the configuration renames shown through a holder whose members the walk does not follow: the title is
        // "Changed", or not computed (US-5 «отказ») — the title of the assembly, with the warning of info — never the "Kept"
        // the write replaced.
        var (document, diagnostics) = TraceBuild.WithProgram(SwaggerDll, ProgramHeader + body);

        var title = TraceBuild.Text(document, "/info/title");
        title.Should().BeOneOf(["Changed", "ConditionalFormsApi"], TraceBuild.Seen(diagnostics));
        if (title == "ConditionalFormsApi")
            diagnostics.Should().Contain(d => d.Code == ExtractionDiagnosticCodes.DocumentMetadataNotStatic, TraceBuild.Seen(diagnostics));
    }

    [Fact]
    public void RenameOfAnObjectAtTheEndOfAPathDeeperThanTheWalkResolves_IsNotLost()
    {
        // ПР-7, ИНВ-5: the delegate renames target, held at the end of a chain of 130 holders made with it, deeper than the
        // walk resolves the chain: the title is "Changed", or not computed (US-5 «отказ») — the title of the assembly, with
        // the warning of info — never the "Kept" the write replaced.
        const int depth = 130;
        var chain = string.Concat(Enumerable.Repeat(".Next!", depth));
        var nested = string.Concat(Enumerable.Repeat("new Box.OpenApiInfo { Next = ", depth)) + "new Box.OpenApiInfo { Value = target }" + new string('}', depth);
        var program = ProgramHeader + "var target = new OpenApiInfo { Title = \"Kept\", Version = \"1\" };\nvar root = " + nested + ";\n" + """
            builder.Services.AddSwaggerGen(o =>
            {
                Rename(root CHAIN.Value!);
                o.SwaggerDoc("v1", target);
            });
            builder.Build().Run();

            static void Rename(OpenApiInfo info) => info.Title = "Changed";

            static class Box
            {
                public sealed class OpenApiInfo
                {
                    public OpenApiInfo? Next { get; set; }
                    public Microsoft.OpenApi.OpenApiInfo? Value { get; set; }
                }
            }
            """.Replace("root CHAIN", "root" + chain);

        var (document, diagnostics) = TraceBuild.WithProgram(SwaggerDll, program);

        var title = TraceBuild.Text(document, "/info/title");
        title.Should().BeOneOf(["Changed", "ConditionalFormsApi"], TraceBuild.Seen(diagnostics));
        if (title == "ConditionalFormsApi")
            diagnostics.Should().Contain(d => d.Code == ExtractionDiagnosticCodes.DocumentMetadataNotStatic, TraceBuild.Seen(diagnostics));
    }

    [Fact]
    public void CallOfABodyWhoseCallWasNotFollowed_AfterTheServicesAreHeldInAStaticMember_MayRemoveTheRegistrationsBeforeIt()
    {
        // ИНВ-5, ПР-5, ПР-6: Wrap calls Remove past its bound before the host's collection is held in Shared, and again
        // after: the second call of Remove may remove the registration — no document is chosen, the title of the assembly,
        // with the warning of info — never the "Removed" the removal drops.
        var calls = string.Join("\n", Enumerable.Range(0, 256).Select(i => $"Remove(\"t{i}\");"));
        var program = "using Microsoft.Extensions.DependencyInjection.Extensions;\nusing Microsoft.Extensions.Options;\n" + ProgramHeader + calls + """

            Wrap();
            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", new OpenApiInfo { Title = "Removed", Version = "1" }));
            Shared.Services = builder.Services;
            Wrap(); // MARK
            builder.Build().Run();

            static void Remove(string tag) => Shared.Services.RemoveAll<IConfigureOptions<SwaggerGenOptions>>();
            static void Wrap() => Remove("nested");

            static class Shared
            {
                public static IServiceCollection Services { get; set; } = new ServiceCollection();
            }
            """;

        var (document, diagnostics) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.Text(document, "/info/title").Should().Be("ConditionalFormsApi", TraceBuild.Seen(diagnostics));
        diagnostics.NotApplied().Should().Contain(d => d.Feature == "info" && d.Subjects[0] == "repetition", TraceBuild.Seen(diagnostics));
    }

    [Fact]
    public void HelperCreatingTheObjectItWritesThroughACapturedVariable_CalledAgainInTheSameState_LeavesItsTitle()
    {
        // ПР-7: the delegate runs when alias holds other: each Make renames other.Value, and the last object Make gives
        // holder keeps "Kept". The title is "Kept", or not computed with the warning of info (US-5 «отказ») — never
        // "Changed".
        var program = ProgramHeader + """
            var holder = new Box.OpenApiInfo();
            var other = new Box.OpenApiInfo { Value = new OpenApiInfo { Title = "Other", Version = "1" } };
            var alias = holder;

            void Reset() => holder.Value = null;
            void Make()
            {
                holder.Value = new OpenApiInfo { Title = "Kept", Version = "1" };
                alias.Value!.Title = "Changed";
            }

            builder.Services.AddSwaggerGen(o =>
            {
                Reset();
                Make();
                Reset();
                Make();
                o.SwaggerDoc("v1", holder.Value!);
            });
            alias = other;
            builder.Build().Run();

            static class Box
            {
                public sealed class OpenApiInfo
                {
                    public Microsoft.OpenApi.OpenApiInfo? Value { get; set; }
                }
            }
            """;

        var (document, diagnostics) = TraceBuild.WithProgram(SwaggerDll, program);

        var title = TraceBuild.Text(document, "/info/title");
        title.Should().BeOneOf(["Kept", "ConditionalFormsApi"], TraceBuild.Seen(diagnostics));
        if (title == "ConditionalFormsApi")
            diagnostics.Should().Contain(d => d.Code == ExtractionDiagnosticCodes.DocumentMetadataNotStatic, TraceBuild.Seen(diagnostics));
    }

    // =========================================================================
    // Harness
    // =========================================================================

    private const string JsonHeader = """
        using System.Text.Json;
        using System.Text.Json.Serialization;

        var builder = WebApplication.CreateBuilder(args);
        var flag = builder.Environment.IsDevelopment();

        """;

    /// <summary>ModernApi built with <paramref name="body"/> in its Program.cs, the only file under the source root.</summary>
    private static (JsonNode Document, IReadOnlyList<ExtractionDiagnostic> Diagnostics) BuildModernApi(string body, string after = "")
    {
        using var root = new TempDirectory();
        File.WriteAllText(Path.Combine(root.Path, "Program.cs"), JsonHeader + body + "\nvar app = builder.Build();\napp.MapControllers();\napp.Run();\n" + after);
        var (document, diagnostics) = VersionedDocumentHarness.BuildCollecting(onDiagnostic => new OpenApiDocumentOptions
        {
            AssemblyPath   = TestPaths.ModernApiDll,
            XmlPath        = TestPaths.ModernApiXml,
            SourceRoot     = root.Path,
            OpenApiVersion = OpenApiSpecVersion.OpenApi3_1,
            OnDiagnostic   = onDiagnostic,
        });
        return (JsonNode.Parse(document.SerializeAsJsonAsync(OpenApiSpecVersion.OpenApi3_1, CancellationToken.None).GetAwaiter().GetResult())!, diagnostics);
    }

    /// <summary>A warning of info stands at a line of Program.cs below the line that holds <paramref name="marker"/>.</summary>
    private static void WarnsOfInfoBelow(string program, IReadOnlyList<ExtractionDiagnostic> diagnostics, string marker)
    {
        var below = int.Parse(ProgramLine(program, marker)["Program.cs:".Length..], System.Globalization.CultureInfo.InvariantCulture);
        diagnostics.Should().Contain(d => d.Code == ExtractionDiagnosticCodes.DocumentMetadataNotStatic && d.SourceLocation != null
                && d.SourceLocation.StartsWith("Program.cs:", StringComparison.Ordinal)
                && int.Parse(d.SourceLocation.Substring("Program.cs:".Length), System.Globalization.CultureInfo.InvariantCulture) > below,
            TraceBuild.Seen(diagnostics));
    }

    /// <summary>The name of the one property of the schema <paramref name="schema"/>.</summary>
    private static string PropertyName(JsonNode document, string schema) =>
        (TraceBuild.At(document, $"/components/schemas/{schema}/properties") as JsonObject ?? []).Select(p => p.Key).Single();
}
