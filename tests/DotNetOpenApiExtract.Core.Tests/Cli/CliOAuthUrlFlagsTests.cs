using System.Text.Json.Nodes;
using AwesomeAssertions;
using DotNetOpenApiExtract.Core.Tests.Harness;
using DotNetOpenApiExtract.Core.Tests.SourceAnalysis;
using Xunit;

namespace DotNetOpenApiExtract.Core.Tests.Cli;

/// <summary>
/// The address flags of OAuth 2 and OpenID Connect schemes through the CLI process (US-6, SC-004): a malformed
/// entry is an error of the arguments before anything is extracted; a well-formed one reaches its field, the
/// name being the text before the first '=', compared case included; a flag not applied is one warning line,
/// before an extraction error when there is one; on a continuing extraction a restored scheme keeps its
/// requirements and an omitted one loses its own.
/// </summary>
public class CliOAuthUrlFlagsTests
{
    private const string UnusedLine = "Warning: [security.url-flag-unused]";

    private static async Task<(CliResult Result, JsonNode? Document, string Output)> Run(TempDirectory directory, string program, params string[] flags)
    {
        File.WriteAllText(Path.Combine(directory.Path, "Program.cs"), program);
        var output = Path.Combine(directory.Path, "openapi.json");
        var result = await CliRunner.RunAsync(
            ["--assembly", TestPaths.ModernApiDll, "--output", output, "--source-root", directory.Path, .. flags],
            directory.Path,
            TestContext.Current.CancellationToken);
        var document = File.Exists(output) ? JsonNode.Parse(await File.ReadAllTextAsync(output, TestContext.Current.CancellationToken)) : null;
        return (result, document, output);
    }

    private static IEnumerable<string> Lines(string text) => text.Replace("\r\n", "\n").Split('\n');

    /// <summary>Schemes whose addresses the flags set: an OAuth 2 scheme with every flow that has a field, an OpenID Connect scheme.</summary>
    private const string Schemes = """
        builder.Services.AddSwaggerGen(c =>
        {
            c.AddSecurityDefinition("OAuth", new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.OAuth2,
                Flows = new OpenApiOAuthFlows
                {
                    AuthorizationCode = new OpenApiOAuthFlow
                    {
                        AuthorizationUrl = new Uri("https://code.example.com/authorize"),
                        TokenUrl = new Uri("https://code.example.com/token"),
                        Scopes = new Dictionary<string, string>(),
                    },
                },
            });
            c.AddSecurityDefinition("Other", new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.OAuth2,
                Flows = new OpenApiOAuthFlows { Password = new OpenApiOAuthFlow { TokenUrl = new Uri(Environment.GetEnvironmentVariable("TOKEN")!), Scopes = new Dictionary<string, string>() } },
            });
            c.AddSecurityDefinition("Oidc", new OpenApiSecurityScheme { Type = SecuritySchemeType.OpenIdConnect, OpenIdConnectUrl = new Uri("https://code.example.com/oidc") });
        });
        """;

    // =========================================================================
    // M089 · a malformed entry is an error of the arguments
    // =========================================================================

    public static TheoryData<string[]> Malformed => new()
    {
        new[] { "--oauth-token-url", "OAuth" },
        new[] { "--oauth-token-url", "=https://flag.example.com/token" },
        new[] { "--oauth-token-url", "OAuth=" },
        new[] { "--oauth-token-url", "OAuth=https://flag.example.com/a", "--oauth-token-url", "OAuth=https://flag.example.com/b" },
        new[] { "--openid-connect-url", "Oidc" },
        new[] { "--oauth-token-url", "OAuth=https://flag.example.com/token", "--oauth-token-url" },
        new[] { "--oauth-token-url", "--oauth-token-url", "OAuth=https://flag.example.com/token" },
    };

    [Theory]
    [MemberData(nameof(Malformed))]
    public async Task MalformedEntry_ExitsWithTwo_BeforeTheExtraction(string[] flags)
    {
        // The same input with correct arguments gives warnings of the extraction (the scheme Other is not static).
        using (var control = new TempDirectory())
        {
            var (correct, _, _) = await Run(control, Schemes);
            correct.StdErr.Should().Contain("Warning: [");
        }

        using var directory = new TempDirectory();

        var (result, document, output) = await Run(directory, Schemes, flags);

        result.ExitCode.Should().Be(2, result.StdErr);
        result.StdErr.Should().NotContain("Warning: [");
        document.Should().BeNull();
        File.Exists(output).Should().BeFalse();
    }

    // =========================================================================
    // M090 · each flag reaches its field
    // =========================================================================

    public static TheoryData<string, string, string> Fields => new()
    {
        { "--oauth-authorization-url", "OAuth", "/components/securitySchemes/OAuth/flows/authorizationCode/authorizationUrl" },
        { "--oauth-token-url", "OAuth", "/components/securitySchemes/OAuth/flows/authorizationCode/tokenUrl" },
        { "--oauth-refresh-url", "OAuth", "/components/securitySchemes/OAuth/flows/authorizationCode/refreshUrl" },
        { "--openid-connect-url", "Oidc", "/components/securitySchemes/Oidc/openIdConnectUrl" },
    };

    [Theory]
    [MemberData(nameof(Fields))]
    public async Task Flag_ReachesItsField_TheAddressBeingEverythingAfterTheFirstEquals(string flag, string scheme, string pointer)
    {
        using var directory = new TempDirectory();
        const string url = "https://flag.example.com/address?a=b";

        var (result, document, _) = await Run(directory, Schemes, flag, $"{scheme}={url}");

        result.ExitCode.Should().Be(0, result.StdErr);
        TraceBuild.Text(document!, pointer).Should().Be(url);
        result.StdErr.Should().NotContain(UnusedLine);
    }

    [Fact]
    public async Task NameComparedCaseIncluded_AndOneFlagRepeatedForTwoSchemes()
    {
        using var directory = new TempDirectory();

        var (result, document, _) = await Run(directory, Schemes,
            "--oauth-token-url", "OAuth=https://flag.example.com/oauth",
            "--oauth-token-url", "Other=https://flag.example.com/other",
            "--oauth-refresh-url", "oauth=https://flag.example.com/refresh");

        result.ExitCode.Should().Be(0, result.StdErr);
        TraceBuild.Text(document!, "/components/securitySchemes/OAuth/flows/authorizationCode/tokenUrl").Should().Be("https://flag.example.com/oauth");
        TraceBuild.Text(document!, "/components/securitySchemes/Other/flows/password/tokenUrl").Should().Be("https://flag.example.com/other");
        TraceBuild.At(document!, "/components/securitySchemes/OAuth/flows/authorizationCode/refreshUrl").Should().BeNull();
        Lines(result.StdErr).Where(l => l.StartsWith(UnusedLine, StringComparison.Ordinal)).Should().ContainSingle()
            .Which.Should().Contain("'oauth'").And.NotContain("https://flag.example.com/refresh");
    }

    [Fact]
    public async Task ExtractionError_ExitsWithTwo_WithoutAFile_AndTheWarningOfTheFlagComesFirst()
    {
        using var directory = new TempDirectory();
        const string program = """
            builder.Services.AddSwaggerGen(c =>
                c.AddSecurityDefinition("Oidc", new OpenApiSecurityScheme { Type = SecuritySchemeType.OpenIdConnect, Description = "no url" }));
            """;

        var (result, document, output) = await Run(directory, program, "--openid-connect-url", "Oidc=not a uri");

        result.ExitCode.Should().Be(2);
        document.Should().BeNull();
        File.Exists(output).Should().BeFalse();
        var lines = Lines(result.StdErr).ToList();
        var warning = lines.FindIndex(l => l.StartsWith(UnusedLine, StringComparison.Ordinal));
        var error = lines.FindIndex(l => l.Contains("OpenIdConnectUrl", StringComparison.Ordinal));
        warning.Should().BeGreaterThanOrEqualTo(0, result.StdErr);
        error.Should().BeGreaterThan(warning, result.StdErr);
    }

    // =========================================================================
    // M115 · SC-004 on a continuing extraction
    // =========================================================================

    [Fact]
    public async Task RestoredScheme_KeepsItsRequirements_OmittedOneLosesItsOwn_OneWarningOfTheRejectedFlag()
    {
        using var directory = new TempDirectory();
        const string program = """
            builder.Services.AddSwaggerGen(c =>
            {
                c.AddSecurityDefinition("oauth", new OpenApiSecurityScheme
                {
                    Type = SecuritySchemeType.OAuth2,
                    Flows = new OpenApiOAuthFlows { Password = new OpenApiOAuthFlow { TokenUrl = new Uri(Environment.GetEnvironmentVariable("TOKEN")!), Scopes = new Dictionary<string, string>() } },
                });
                c.AddSecurityDefinition("key", new OpenApiSecurityScheme
                {
                    Type = SecuritySchemeType.OAuth2,
                    Flows = new OpenApiOAuthFlows { Implicit = new OpenApiOAuthFlow { AuthorizationUrl = new Uri(Environment.GetEnvironmentVariable("AUTH")!), Scopes = new Dictionary<string, string>() } },
                });
                c.AddSecurityRequirement(document => new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference("oauth", document)] = [], [new OpenApiSecuritySchemeReference("key", document)] = [] });
            });
            """;

        var (result, document, _) = await Run(directory, program,
            "--oauth-token-url", "oauth=https://flag.example.com/token",
            "--openid-connect-url", "oauth=https://flag.example.com/oidc");

        result.ExitCode.Should().Be(0, result.StdErr);
        Lines(result.StdErr).Count(l => l.StartsWith(UnusedLine, StringComparison.Ordinal)).Should().Be(1, result.StdErr);
        TraceBuild.Text(document!, "/components/securitySchemes/oauth/flows/password/tokenUrl").Should().Be("https://flag.example.com/token");
        TraceBuild.At(document!, "/components/securitySchemes/key").Should().BeNull();
        TraceBuild.Requirements(document!).Should().ContainSingle().Which.Should().Equal("oauth");
        var operation = TraceBuild.At(document!, "/paths/~1roles~1oauth/get/security")!.AsArray()
            .SelectMany(r => (r as JsonObject ?? []).Select(e => e.Key)).ToList();
        operation.Should().Contain("oauth").And.NotContain("key");
    }
}
