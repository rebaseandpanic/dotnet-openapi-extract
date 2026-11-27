using AwesomeAssertions;
using DotNetOpenApiExtract.Core.Diagnostics;
using DotNetOpenApiExtract.Core.Tests.Harness;
using Xunit;
using static DotNetOpenApiExtract.Core.Tests.SourceAnalysis.Configuration.WalkHarness;

namespace DotNetOpenApiExtract.Core.Tests.SourceAnalysis.Configuration;

/// <summary>
/// Whether a registration reaches the options of the document (ПР-5) and when options are read during the
/// configuration (ПР-7): each registration that does not, or may not, gives one warning at its place.
/// </summary>
public class OptionsBindingTests
{
    private static readonly string RegistrationScopeDll = TestPaths.FixtureDll("RegistrationScopeApi");

    [Fact]
    public void RegistrationsThatDoNotReachTheDocument_GiveOneWarningEach()
    {
        var notApplied = Build(RegistrationScopeDll).NotApplied();

        notApplied.Select(d => (d.SourceLocation, d.Feature, d.Subjects[0])).Should().BeEquivalentTo(
        [
            ("Program.cs:13", "json", "foreign-name"),               // Configure<Mvc.JsonOptions>("internal", …)
            ("Program.cs:15", "json", "unknown-applicability"),      // a name that is not a constant
            ("Program.cs:31", "security", "removed"),                // RemoveAll removes the scheme registered before it
            ("Program.cs:52", "security", "try-add"),                // TryAddEnumerable applies only when nothing is registered
            ("Program.cs:55", "security", "foreign-collection"),     // new ServiceCollection()
            ("Program.cs:65", "security", "unknown-applicability"),  // a collection of untracked origin
            ("Program.cs:77", "json", "foreign-collection"),         // AddControllers().AddJsonOptions on a separate collection
            ("Program.cs:78", "security", "foreign-collection"),     // AddAuthentication().AddJwtBearer on a separate collection
        ]);
    }

    [Fact]
    public void Replace_RemovesTheRegistrationsBeforeItOnly()
    {
        var notApplied = Build(TestPaths.FixtureDll("ReplaceScopeApi")).NotApplied();

        notApplied.Select(d => (d.SourceLocation, d.Feature, d.Subjects[0])).Should().Equal([("Program.cs:23", "security", "removed")]);
    }

    [Fact]
    public void BuilderChainsOnTheHostCollection_WithoutPdb_GiveNoWarning()
    {
        var notApplied = Build(OutputWithoutPdb.Of(RegistrationScopeDll), BuildOutputVariants.ProjectDirectory(RegistrationScopeDll)).NotApplied();

        // The same build reads the registrations syntactically: the foreign name next to them is still seen.
        notApplied.Should().Contain(d => d.SourceLocation == "Program.cs:13" && d.Subjects[0] == "foreign-name");
        notApplied.Should().NotContain(d => d.SourceLocation == "Program.cs:12" || d.SourceLocation == "Program.cs:81");
    }

    [Fact]
    public void ServiceProviderBuiltDuringTheConfiguration_GivesOneWarningPerAreaAtTheRead()
    {
        var diagnostics = Build(TestPaths.FixtureDll("EarlyReadApi"));

        // The JSON of the controllers is configured before the read only: the early provider sees it complete.
        diagnostics.NotApplied().At("Program.cs:21").Select(d => d.Feature).Should().BeEquivalentTo(["info", "security"]);
        diagnostics.Where(d => d.Code == ExtractionDiagnosticCodes.ApiVersionSettingNotStatic && d.SourceLocation == "Program.cs:21")
            .Select(d => d.Subjects.Single()).Should().BeEquivalentTo(["SubstituteApiVersionInUrl", "SubstitutionFormat"]);
    }

    [Fact]
    public void ServiceProviderBuiltBetweenJsonRegistrations_GivesOneJsonWarningAtTheRead()
    {
        Build(TestPaths.FixtureDll("EarlyJsonReadApi")).NotApplied().At("Program.cs:17")
            .Where(d => d.Feature == "json").Should().ContainSingle();
    }

    [Fact]
    public void SwaggerOptionsValueRead_AffectsSwaggerAreasOnly()
    {
        var diagnostics = Build(TestPaths.FixtureDll("EarlyOptionsValueApi"));

        diagnostics.NotApplied().At("Startup.cs:24").Select(d => d.Feature).Should().BeEquivalentTo(["info", "security"]);
        diagnostics.NotApplied().Should().NotContain(d => d.Feature == "json");
        diagnostics.Where(d => d.Code == ExtractionDiagnosticCodes.ApiVersionSettingNotStatic && d.SourceLocation == "Startup.cs:25")
            .Select(d => d.Subjects.Single()).Should().BeEquivalentTo(["SubstituteApiVersionInUrl", "SubstitutionFormat"]);
    }

    [Fact]
    public void JsonOptionsValueRead_AffectsJsonOnly()
    {
        var notApplied = Build(TestPaths.FixtureDll("EarlyJsonValueApi")).NotApplied();

        notApplied.Select(d => (d.SourceLocation, d.Feature)).Should().Equal([("Startup.cs:20", "json")]);
    }

    [Fact]
    public void OptionsClass_TheRegisteredInterfaceChoosesItsBody()
    {
        // US-4: the body of an options class is the implementation of the registered interface: an
        // unqualified JsonOptions of MVC, one of the two implementations of a class, one inherited from a
        // base class.
        var program = """
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.Extensions.Options;
            using Microsoft.OpenApi;
            using Swashbuckle.AspNetCore.SwaggerGen;

            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddTransient<IConfigureOptions<JsonOptions>, MvcSetup>();
            builder.Services.AddTransient<IConfigureOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>, TwoSetup>();
            builder.Services.AddTransient<IConfigureOptions<SwaggerGenOptions>, DerivedSetup>();
            builder.Build().Run();

            sealed class MvcSetup : IConfigureOptions<JsonOptions>
            {
                public void Configure(JsonOptions o)
                {
                    if (DateTime.UtcNow.Ticks > 0) { // mvc branch
                        o.JsonSerializerOptions.WriteIndented = true;
                    }
                }
            }

            sealed class TwoSetup : IConfigureOptions<JsonOptions>, IConfigureOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>
            {
                public void Configure(JsonOptions o)
                {
                    if (DateTime.UtcNow.Ticks > 0) { // two mvc branch
                        o.JsonSerializerOptions.WriteIndented = true;
                    }
                }

                public void Configure(Microsoft.AspNetCore.Http.Json.JsonOptions o)
                {
                    if (DateTime.UtcNow.Ticks > 0) { // two http branch
                        o.SerializerOptions.WriteIndented = true;
                    }
                }
            }

            class BaseSetup : IConfigureOptions<SwaggerGenOptions>
            {
                public void Configure(SwaggerGenOptions c)
                {
                    if (DateTime.UtcNow.Ticks > 0) { // base branch
                        c.AddSecurityDefinition("B", new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "X-B" });
                    }
                }
            }

            sealed class DerivedSetup : BaseSetup
            {
            }
            """;

        var notApplied = BuildWithProgram(ConditionalFormsFixture.Dll, program).NotApplied();

        notApplied.Select(d => (d.SourceLocation, d.Feature)).Should().BeEquivalentTo(
        [
            (ProgramLine(program, "// mvc branch"), "json"),
            (ProgramLine(program, "// two http branch"), "json"),
            (ProgramLine(program, "// base branch"), "security"),
        ]);
    }

    [Fact]
    public void OptionsBuilderName_GoesWithItsConfigure()
    {
        // ПР-5: the JSON options of the document are those of the default name; an OptionsBuilder created
        // for another constant name registers elsewhere, for a name that is not a constant its
        // applicability is unknown.
        var program = ProgramHeader + """
            builder.Services.AddOptions<Microsoft.AspNetCore.Mvc.JsonOptions>("internal").Configure(o => o.JsonSerializerOptions.WriteIndented = true); // named
            var optionsName = builder.Configuration["OptionsName"];
            builder.Services.AddOptions<Microsoft.AspNetCore.Mvc.JsonOptions>(optionsName!).PostConfigure(o => o.JsonSerializerOptions.WriteIndented = true); // unknown
            builder.Services.AddOptions<Microsoft.AspNetCore.Mvc.JsonOptions>().Configure(o => o.JsonSerializerOptions.WriteIndented = false); // default
            builder.Build().Run();
            """;

        var notApplied = BuildWithProgram(ConditionalFormsFixture.Dll, program).NotApplied();

        notApplied.Select(d => (d.SourceLocation, d.Feature, d.Subjects[0])).Should().BeEquivalentTo(
        [
            (ProgramLine(program, "// named"), "json", "foreign-name"),
            (ProgramLine(program, "// unknown"), "json", "unknown-applicability"),
        ]);
    }

    [Fact]
    public void CollectionReplacedByALocalFunctionOrByRef_HasAnUnknownOrigin()
    {
        // ПР-5: a collection of untracked origin leaves the applicability unknown — a local function that
        // assigns the captured variable, or a ref argument, may have replaced the host collection.
        var program = ProgramHeader + """
            var services = builder.Services;
            Replace();
            services.AddSwaggerGen(c => c.AddSecurityDefinition("K_AfterLocal", Scheme("X-K1"))); // after local
            IServiceCollection other = builder.Services;
            Swap(ref other);
            other.AddSwaggerGen(c => c.AddSecurityDefinition("K_AfterRef", Scheme("X-K2"))); // after ref
            builder.Build().Run();

            void Replace() => services = new ServiceCollection();

            static void Swap(ref IServiceCollection collection) => collection = new ServiceCollection();
            """ + SchemeFactory;

        var notApplied = BuildWithProgram(ConditionalFormsFixture.Dll, program).NotApplied();

        notApplied.Select(d => (d.SourceLocation, d.Subjects[0])).Should().BeEquivalentTo(
        [
            (ProgramLine(program, "// after local"), "unknown-applicability"),
            (ProgramLine(program, "// after ref"), "unknown-applicability"),
        ]);
    }

    [Fact]
    public void BuildThatMayNotRun_DoesNotEndTheConfiguration()
    {
        // ПР-7: a service provider built before the end of the configuration is an early read; a Build()
        // that runs only under a condition — directly or in a helper called under one — does not end it.
        var program = ProgramHeader + """
            if (flag) { _ = builder.Build(); }
            if (flag) { Helpers.End(builder); }
            _ = builder.Services.BuildServiceProvider(); // read
            builder.Services.AddSwaggerGen(c => c.AddSecurityDefinition("L_After", Scheme("X-L")));
            builder.Build().Run();
            """ + SchemeFactory + """

            static class Helpers
            {
                public static void End(WebApplicationBuilder host) => host.Build();
            }
            """;

        var notApplied = BuildWithProgram(ConditionalFormsFixture.Dll, program).NotApplied();

        notApplied.Should().ContainSingle().Which.SourceLocation.Should().Be(ProgramLine(program, "// read"));
        notApplied[0].Subjects[0].Should().Be("early-read");
    }

    [Fact]
    public void ValueOfAnOptionsObjectOfItsOwn_IsNotAnEarlyRead()
    {
        // ПР-7 counts a read of the options of the host during the configuration; Options.Create and an
        // OptionsWrapper read the object they were given. The conditional registration is the one warning.
        var program = ProgramHeader + """
            builder.Services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.WriteIndented = true);
            _ = Microsoft.Extensions.Options.Options.Create(new Microsoft.AspNetCore.Mvc.JsonOptions()).Value;
            var wrapped = new Microsoft.Extensions.Options.OptionsWrapper<Microsoft.AspNetCore.Mvc.JsonOptions>(new Microsoft.AspNetCore.Mvc.JsonOptions());
            _ = wrapped.Value;
            if (flag) { // branch
                builder.Services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.WriteIndented = false);
            }
            builder.Build().Run();
            """;

        var notApplied = BuildWithProgram(ConditionalFormsFixture.Dll, program).NotApplied();

        notApplied.Select(d => (d.SourceLocation, d.Subjects[0])).Should().Equal([(ProgramLine(program, "// branch"), "conditional")]);
    }

    [Fact]
    public void RemovalAndEarlyReadUnderACondition_AreDecidedByTheCondition()
    {
        // ПР-9: the decisive link is the one of the highest priority; a RemoveAll or an early read that
        // runs only under a condition puts its warning on that condition, not on the removal or the read.
        var program = """
            using Microsoft.Extensions.DependencyInjection.Extensions;
            using Microsoft.Extensions.Options;
            using Microsoft.OpenApi;
            using Swashbuckle.AspNetCore.SwaggerGen;

            var builder = WebApplication.CreateBuilder(args);
            var flag = builder.Environment.IsDevelopment();
            builder.Services.AddSwaggerGen(c => c.AddSecurityDefinition("P_Before", new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "X-P" }));
            if (flag) { builder.Services.RemoveAll<IConfigureOptions<SwaggerGenOptions>>(); } // removal branch
            if (flag) { _ = builder.Services.BuildServiceProvider(); } // read branch
            builder.Services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.WriteIndented = true);
            builder.Build().Run();
            """;

        var notApplied = BuildWithProgram(ConditionalFormsFixture.Dll, program).NotApplied();

        notApplied.Select(d => (d.SourceLocation, d.Feature, d.Subjects[0])).Should().BeEquivalentTo(
        [
            (ProgramLine(program, "// removal branch"), "security", "conditional"),
            (ProgramLine(program, "// read branch"), "json", "conditional"),
        ]);
    }

    [Fact]
    public void ConstantNamedDefaultName_IsNotTheDefaultName()
    {
        // ПР-5: a registration for another constant name is foreign; Options.DefaultName is the default.
        var program = ProgramHeader + """
            builder.Services.Configure<Microsoft.AspNetCore.Mvc.JsonOptions>(Names.DefaultName, o => o.JsonSerializerOptions.WriteIndented = true); // constant
            builder.Services.Configure<Microsoft.AspNetCore.Mvc.JsonOptions>(Microsoft.Extensions.Options.Options.DefaultName, o => o.JsonSerializerOptions.WriteIndented = false); // default
            builder.Build().Run();

            static class Names
            {
                public const string DefaultName = "internal";
            }
            """;

        var notApplied = BuildWithProgram(ConditionalFormsFixture.Dll, program).NotApplied();

        notApplied.Select(d => (d.SourceLocation, d.Subjects[0])).Should().Equal([(ProgramLine(program, "// constant"), "foreign-name")]);
    }

    [Fact]
    public void ChainThroughAnUnknownFrameworkMethod_HasAnUnknownOrigin()
    {
        // ПР-5: the host collection reaches a registration through straight forms; a collection another
        // assembly's method returns is of untracked origin, unless the method is known to return its receiver.
        var program = ProgramHeader + """
            builder.Services.AddEndpointsApiExplorer().AddSwaggerGen(c => c.AddSecurityDefinition("T_Known", Scheme("X-T1")));
            builder.Services.AddWebEncoders().AddSwaggerGen(c => c.AddSecurityDefinition("T_Unknown", Scheme("X-T2"))); // unknown
            builder.Build().Run();
            """ + SchemeFactory;

        var notApplied = BuildWithProgram(ConditionalFormsFixture.Dll, program).NotApplied();

        notApplied.Select(d => (d.SourceLocation, d.Subjects[0])).Should().Equal([(ProgramLine(program, "// unknown"), "unknown-applicability")]);
    }
}
