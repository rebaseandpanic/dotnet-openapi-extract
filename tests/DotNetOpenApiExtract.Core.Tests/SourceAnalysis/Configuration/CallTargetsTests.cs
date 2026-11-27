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
        warning.Subjects.Should().Contain("UseStartup");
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

        var warning = BuildWithProgram(ConditionalFormsFixture.Dll, program).NotApplied().Should().ContainSingle().Subject;

        warning.SourceLocation.Should().Be(ProgramLine(program, "// registration"));
        warning.Subjects.Should().Equal("unreadable-delegate", "AddSwaggerGen");
    }

    [Fact]
    public void CallIntoAFileOutsideTheCompilation_GivesOneWarningOnTheCall()
    {
        var warning = Build(TestPaths.FixtureDll("LinkedFileApi")).NotApplied().Should().ContainSingle().Subject;

        warning.SourceLocation.Should().Be("Program.cs:4");
        warning.Subjects.Should().Equal("not-compiled", "AddLinkedSwagger");
    }
}
