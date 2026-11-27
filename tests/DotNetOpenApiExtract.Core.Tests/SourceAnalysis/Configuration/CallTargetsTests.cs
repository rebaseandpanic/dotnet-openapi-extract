using AwesomeAssertions;
using Xunit;
using static DotNetOpenApiExtract.Core.Tests.SourceAnalysis.Configuration.WalkHarness;

namespace DotNetOpenApiExtract.Core.Tests.SourceAnalysis.Configuration;

/// <summary>
/// The call-links that lead to no body the host is known to run (ПР-4, ПР-2): each gives one warning at
/// the call, and none of the bodies it could lead to is chosen.
/// </summary>
public class CallTargetsTests
{
    [Fact]
    public void StartupWithMethodsOfTheEnvironment_GivesOneWarningOnUseStartup()
    {
        var warning = Build(TestPaths.FixtureDll("StartupEnvironmentApi")).NotApplied().Should().ContainSingle().Subject;

        warning.SourceLocation.Should().Be("Program.cs:10");
        warning.Feature.Should().BeNullOrEmpty();
        warning.Subjects[0].Should().Be("environment-methods");
        warning.Subjects.Should().Contain(["ConfigureServices", "ConfigureDevelopmentServices"]);
    }

    [Fact]
    public void StartupByName_GivesOneWarningWithoutAnArea()
    {
        var warning = Build(TestPaths.FixtureDll("StartupByNameApi")).NotApplied().Should().ContainSingle().Subject;

        warning.SourceLocation.Should().Be("Program.cs:10");
        warning.Feature.Should().BeNullOrEmpty();
        warning.Subjects.Should().Equal("startup-by-name", "UseStartup");
    }

    [Fact]
    public void UnknownReceiver_DirectAndAsAGroup_GivesOneWarningOnEachCall()
    {
        var notApplied = Build(TestPaths.FixtureDll("ReceiverFormsApi")).NotApplied();

        // The receivers created straight, the sealed ones and the static group are read.
        notApplied.Select(d => (d.SourceLocation, d.Feature, d.Subjects[0])).Should().BeEquivalentTo(
        [
            ("Program.cs:7", "security", "unknown-receiver"),
            ("Program.cs:10", "security", "unknown-receiver"),
        ]);
    }

    [Fact]
    public void DelegateVariableWrittenAfterItsDeclarationInAHelper_GivesOneWarningOnTheRegistration()
    {
        var program = ProgramHeader + """
            Helpers.AddWritten(builder.Services);
            builder.Build().Run();

            static class Helpers
            {
                public static void AddWritten(IServiceCollection services)
                {
                    Action<SwaggerGenOptions> configure = c =>
                        c.AddSecurityDefinition("W_First", new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "X-W1" });
                    configure = c =>
                        c.AddSecurityDefinition("W_Second", new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "X-W2" });
                    services.AddSwaggerGen(configure); // registration
                }
            }
            """;

        // ПР-9 (Р9): the delegate of SwaggerGenOptions may set the info and the security — one warning per area.
        var warnings = BuildWithProgram(ConditionalFormsFixture.Dll, program).NotApplied();

        warnings.Select(d => d.Feature).Should().BeEquivalentTo(["info", "security"]);
        warnings.Should().AllSatisfy(w =>
        {
            w.SourceLocation.Should().Be(ProgramLine(program, "// registration"));
            w.Subjects.Should().Equal("unreadable-delegate", "AddSwaggerGen");
        });
    }

    [Fact]
    public void CallIntoAFileOutsideTheCompilation_GivesOneWarningOnTheCall()
    {
        var warning = Build(TestPaths.FixtureDll("LinkedFileApi")).NotApplied().Should().ContainSingle().Subject;

        warning.SourceLocation.Should().Be("Program.cs:4");
        warning.Subjects.Should().Equal("not-compiled", "AddLinkedSwagger");
    }

    [Fact]
    public void HostConfigureServices_ReadsAMethodGroupAndADelegateVariable_AndReportsAnUnreadForm()
    {
        // ПР-4: the delegate of ConfigureServices of the host builder is read, as a method group or a
        // delegate variable with one value; a form it cannot read is not applied (ИНВ-2).
        var program = ProgramHeader + """
            builder.Host.ConfigureServices(Register);
            Action<HostBuilderContext, IServiceCollection> registerVariable = RegisterVariable;
            builder.Host.ConfigureServices(registerVariable);
            builder.Host.ConfigureServices(
                Factory.Create()); // unread
            builder.Build().Run();

            static void Register(HostBuilderContext context, IServiceCollection services)
            {
                if (DateTime.UtcNow.Ticks > 0) { // group branch
                    services.AddSwaggerGen(c => c.AddSecurityDefinition("H_Group", Scheme("X-H-Group")));
                }
            }

            static void RegisterVariable(HostBuilderContext context, IServiceCollection services)
            {
                if (DateTime.UtcNow.Ticks > 0) { // variable branch
                    services.AddSwaggerGen(c => c.AddSecurityDefinition("H_Variable", Scheme("X-H-Variable")));
                }
            }
            """ + SchemeFactory + """

            static class Factory
            {
                public static Action<HostBuilderContext, IServiceCollection> Create() => (_, _) => { };
            }
            """;

        var notApplied = BuildWithProgram(ConditionalFormsFixture.Dll, program).NotApplied();

        notApplied.At(ProgramLine(program, "// group branch")).Should().ContainSingle().Which.Subjects[0].Should().Be("conditional");
        notApplied.At(ProgramLine(program, "// variable branch")).Should().ContainSingle().Which.Subjects[0].Should().Be("conditional");
        notApplied.Where(d => d.Subjects[0] == "unreadable-delegate").Should().ContainSingle()
            .Which.Subjects.Should().Equal("unreadable-delegate", "ConfigureServices");
    }

    [Fact]
    public void ConditionalAccess_ToStartupOptionsClassAndDelegate_IsConditional()
    {
        // ПР-3: the part after ?. runs only under a condition; UseStartup, an options class and a delegate
        // reached through it give their warning at the conditional access.
        var program = ProgramHeader + """
            IWebHostBuilder? webHost = builder.WebHost;
            webHost?.UseStartup(typeof(MyStartup)); // startup access
            IServiceCollection? services = builder.Services;
            services?.ConfigureOptions<MySetup>(); // options class access
            var holder = new Holder();
            builder.Services.Configure<SwaggerGenOptions>(holder?.Setup!); // delegate access
            builder.Build().Run();

            sealed class MyStartup
            {
                public void ConfigureServices(IServiceCollection s) =>
                    s.AddSwaggerGen(c => c.AddSecurityDefinition("Q1", new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "X-Q1" }));
            }

            sealed class MySetup : Microsoft.Extensions.Options.IConfigureOptions<SwaggerGenOptions>
            {
                public void Configure(SwaggerGenOptions c) =>
                    c.AddSecurityDefinition("Q2", new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "X-Q2" });
            }

            sealed class Holder
            {
                public Action<SwaggerGenOptions>? Setup { get; set; }
            }
            """;

        var notApplied = BuildWithProgram(ConditionalFormsFixture.Dll, program).NotApplied();

        notApplied.Select(d => (d.SourceLocation, d.Feature, string.Join(",", d.Subjects))).Should().BeEquivalentTo(
        [
            (ProgramLine(program, "// startup access"), "security", "conditional,AddSecurityDefinition"),
            (ProgramLine(program, "// options class access"), "security", "conditional,AddSecurityDefinition"),
            // ПР-9 (Р9): the delegate of SwaggerGenOptions that is not read — one warning per area of the options.
            (ProgramLine(program, "// delegate access"), "info", "conditional,Configure"),
            (ProgramLine(program, "// delegate access"), "security", "conditional,Configure"),
        ]);
    }

    [Fact]
    public void WithoutBinding_ConditionalExtensionCallAndExtensionGroup_ReachTheirBodies()
    {
        // ПР-8: a call that does not bind is resolved by the one fitting declaration — x?.M() by an
        // extension with this, a group x.M of a delegate of one parameter by an extension of two.
        var program = ProgramHeader + """
            IServiceCollection? services = builder.Services;
            services?.AddDocs(); // conditional extension
            builder.Services.AddSwaggerGen(services.Apply);
            builder.Build().Run();

            static class Extensions
            {
                public static void AddDocs(this IServiceCollection s) =>
                    s.AddSwaggerGen(c => c.AddSecurityDefinition("Q3", new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "X-Q3" }));

                public static void Apply(this IServiceCollection s, SwaggerGenOptions c)
                {
                    if (s.Count > 0) { // group branch
                        c.AddSecurityDefinition("Q4", new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "X-Q4" });
                    }
                }
            }
            """;

        var notApplied = BuildWithProgram(ConditionalFormsFixture.Dll, program, withObj: false).NotApplied();

        notApplied.Select(d => (d.SourceLocation, d.Subjects[0])).Should().BeEquivalentTo(
        [
            (ProgramLine(program, "// conditional extension"), "conditional"),
            (ProgramLine(program, "// group branch"), "conditional"),
        ]);
    }

    [Fact]
    public void SealedReceiverOfAnInheritedMethodAndBaseCall_ReadTheirBodies()
    {
        // ПР-4: with a known exact type of the receiver — a sealed type — the call runs that type's body,
        // also an inherited one; base.M() runs the base body. Neither is a call on an unknown receiver.
        var program = ProgramHeader + """
            SealedSetup exact = Setups.Exact();
            builder.Services.AddSwaggerGen(c => exact.Configure(c));
            LeafSetup leaf = Setups.Leaf();
            builder.Services.AddSwaggerGen(c => leaf.Configure(c));
            if (flag) { // branch
                builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", new OpenApiInfo { Title = "T", Version = "1" }));
            }
            builder.Build().Run();

            class BaseSetup
            {
                public virtual void Configure(SwaggerGenOptions c) =>
                    c.AddSecurityDefinition("U_Base", new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "X-U" });
            }

            sealed class SealedSetup : BaseSetup
            {
            }

            class MiddleSetup : BaseSetup
            {
            }

            sealed class LeafSetup : MiddleSetup
            {
                public override void Configure(SwaggerGenOptions c) => base.Configure(c);
            }

            static class Setups
            {
                public static SealedSetup Exact() => new();

                public static LeafSetup Leaf() => new();
            }
            """;

        var notApplied = BuildWithProgram(ConditionalFormsFixture.Dll, program).NotApplied();

        notApplied.Select(d => (d.SourceLocation, d.Subjects[0])).Should().Equal([(ProgramLine(program, "// branch"), "conditional")]);
    }

    [Fact]
    public void BodyOutsideTheCompilation_IsMatchedByItsSignature_AndNestedOptionsCarryConfiguration()
    {
        // ПР-2: a call into a body that is not in the compilation is not applied. The target assembly
        // declares LinkedSwaggerSetup.AddLinkedSwagger with one parameter and not as an extension: a call
        // with another number of arguments, or as an extension, is not that method. A call that hands it
        // the serializer options of JSON options carries configuration.
        var program = """
            using LinkedFileApi;

            var builder = WebApplication.CreateBuilder(args);
            LinkedSwaggerSetup.AddLinkedSwagger(builder.Services, 5);
            builder.Services.AddLinkedSwagger();
            builder.Services.AddControllers().AddJsonOptions(o => LinkedSwaggerSetup.AddLinkedSwagger(o.JsonSerializerOptions)); // nested
            builder.Build().Run();
            """;

        var notApplied = BuildWithProgram(TestPaths.FixtureDll("LinkedFileApi"), program).NotApplied();

        notApplied.Select(d => (d.SourceLocation, string.Join(",", d.Subjects))).Should().Equal(
            [(ProgramLine(program, "// nested"), "not-compiled,AddLinkedSwagger")]);
    }

    [Fact]
    public void UnreadDelegateOnAnotherLine_IsReportedAtTheRegistration()
    {
        // ПР-9 and the edge cases of the spec: a reached registration with a delegate the tool does not
        // read gives document.configuration-not-applied on the registration.
        var program = ProgramHeader + """
            builder.Services.AddSwaggerGen( // registration
                Factory.Create());
            builder.Build().Run();

            static class Factory
            {
                public static Action<SwaggerGenOptions> Create() => _ => { };
            }
            """;

        // ПР-9 (Р9): the delegate of SwaggerGenOptions may set the info and the security — one warning per area.
        var warnings = BuildWithProgram(ConditionalFormsFixture.Dll, program).NotApplied();

        warnings.Select(d => d.Feature).Should().BeEquivalentTo(["info", "security"]);
        warnings.Should().AllSatisfy(w =>
        {
            w.SourceLocation.Should().Be(ProgramLine(program, "// registration"));
            w.Subjects.Should().Equal("unreadable-delegate", "AddSwaggerGen");
        });
    }
}
