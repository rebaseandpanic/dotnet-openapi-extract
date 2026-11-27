using System.Text.Json.Nodes;
using AwesomeAssertions;
using DotNetOpenApiExtract.Core.Diagnostics;
using DotNetOpenApiExtract.Core.Tests.Harness;
using DotNetOpenApiExtract.Core.Tests.SourceAnalysis;
using Microsoft.OpenApi;
using Xunit;

namespace DotNetOpenApiExtract.Core.Tests.Security;

/// <summary>
/// The address flags of OAuth 2 and OpenID Connect schemes through the SDK (US-6, SC-004, ИНВ-8): the matrix
/// «address in the code × flag», the flows each flag fills, the flags that are not applied and why, the errors
/// no document can hold, the fate of the requirements of a scheme a flag restores, and the candidates of one
/// scheme name the flags are tried on before the scheme is decided.
/// </summary>
public class OAuthUrlFlagsTests
{
    private const string CodeUrl = "https://code.example.com/address";
    private const string FlagUrl = "https://flag.example.com/address";
    private const string NotComputed = "new Uri(Environment.GetEnvironmentVariable(\"AUTH\")!)";

    /// <summary>The four address flags of the options.</summary>
    public sealed record Flags(
        IReadOnlyDictionary<string, string>? Authorization = null, IReadOnlyDictionary<string, string>? Token = null,
        IReadOnlyDictionary<string, string>? Refresh = null, IReadOnlyDictionary<string, string>? OpenIdConnect = null);

    private static IReadOnlyDictionary<string, string> For(string scheme, string url = FlagUrl) => new Dictionary<string, string> { [scheme] = url };

    private static OpenApiDocumentOptions Options(
        string sourceRoot, Flags? flags, OpenApiSpecVersion version, Action<ExtractionDiagnostic>? onDiagnostic,
        string? defaultScheme = null, IReadOnlyDictionary<string, string>? map = null) => new()
    {
        AssemblyPath           = TestPaths.ModernApiDll,
        XmlPath                = TestPaths.ModernApiXml,
        SourceRoot             = sourceRoot,
        OpenApiVersion         = version,
        OnDiagnostic           = onDiagnostic,
        OAuthAuthorizationUrls = flags?.Authorization,
        OAuthTokenUrls         = flags?.Token,
        OAuthRefreshUrls       = flags?.Refresh,
        OpenIdConnectUrls      = flags?.OpenIdConnect,
        DefaultSecurityScheme  = defaultScheme,
        SecuritySchemeMap      = map,
    };

    /// <summary>ModernApi built with <paramref name="program"/> as its Program.cs and <paramref name="flags"/>.</summary>
    private static (JsonNode Document, IReadOnlyList<ExtractionDiagnostic> Diagnostics) Build(
        string program, Flags? flags = null, OpenApiSpecVersion version = OpenApiSpecVersion.OpenApi3_1,
        string? defaultScheme = null, IReadOnlyDictionary<string, string>? map = null)
    {
        using var directory = new TempDirectory();
        File.WriteAllText(Path.Combine(directory.Path, "Program.cs"), program);
        var (document, diagnostics) = VersionedDocumentHarness.BuildCollecting(onDiagnostic => Options(directory.Path, flags, version, onDiagnostic, defaultScheme, map));
        return (JsonNode.Parse(document.SerializeAsJsonAsync(version, CancellationToken.None).GetAwaiter().GetResult())!, diagnostics);
    }

    /// <summary>What building <paramref name="program"/> with <paramref name="flags"/> throws, and what it reported before.</summary>
    private static (Exception? Error, List<ExtractionDiagnostic> Diagnostics) Throwing(string program, Flags? flags, string? defaultScheme = null, IReadOnlyDictionary<string, string>? map = null)
    {
        using var directory = new TempDirectory();
        File.WriteAllText(Path.Combine(directory.Path, "Program.cs"), program);
        var diagnostics = new List<ExtractionDiagnostic>();
        var error = Record.Exception(() => OpenApiDocumentBuilder.Build(Options(directory.Path, flags, OpenApiSpecVersion.OpenApi3_1, diagnostics.Add, defaultScheme, map)));
        return (error, diagnostics);
    }

    private static string Definitions(params string[] definitions) =>
        "builder.Services.AddSwaggerGen(c =>\n{\n" + string.Join("\n", definitions) + "\n});\n";

    private static string ImplicitScheme(string name, string authorizationUrl) => $$"""
        c.AddSecurityDefinition("{{name}}", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.OAuth2,
            Flows = new OpenApiOAuthFlows { Implicit = new OpenApiOAuthFlow { {{authorizationUrl}} Scopes = new Dictionary<string, string>() } },
        });
        """;

    private static string OpenIdScheme(string name, string url) =>
        $$"""c.AddSecurityDefinition("{{name}}", new OpenApiSecurityScheme { Type = SecuritySchemeType.OpenIdConnect, {{url}} });""";

    private const string KeyScheme =
        """c.AddSecurityDefinition("Key", new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "X-Key" });""";

    private static List<ExtractionDiagnostic> Unused(IEnumerable<ExtractionDiagnostic> diagnostics) =>
        diagnostics.Where(d => d.Code == ExtractionDiagnosticCodes.SecurityUrlFlagUnused).ToList();

    // =========================================================================
    // M081 · the matrix «address in the code × flag»
    // =========================================================================

    public static TheoryData<string, string, bool> Matrix()
    {
        var data = new TheoryData<string, string, bool>();
        foreach (var type in new[] { "oauth2", "openIdConnect" })
        foreach (var state in new[] { "computed", "not computed", "absent", "invalid" })
        foreach (var flag in new[] { false, true })
            data.Add(type, state, flag);
        return data;
    }

    [Theory]
    [MemberData(nameof(Matrix))]
    public void AddressInTheCode_AndTheFlag_GiveTheOutcomeOfTheMatrix(string type, string state, bool flagGiven)
    {
        var written = state switch
        {
            "computed"     => $"new Uri(\"{CodeUrl}\")",
            "not computed" => NotComputed,
            "invalid"      => "new Uri(\"not a uri\")",
            _              => null,
        };
        var oauth = type == "oauth2";
        var scheme = oauth
            ? ImplicitScheme("S", written == null ? "" : $"AuthorizationUrl = {written},")
            : OpenIdScheme("S", written == null ? "Description = \"d\"" : $"OpenIdConnectUrl = {written}");
        var flags = !flagGiven ? null : oauth ? new Flags(Authorization: For("S")) : new Flags(OpenIdConnect: For("S"));
        var flagName = oauth ? "--oauth-authorization-url" : "--openid-connect-url";
        var pointer = oauth ? "/components/securitySchemes/S/flows/implicit/authorizationUrl" : "/components/securitySchemes/S/openIdConnectUrl";
        var program = Definitions(scheme);

        if (state == "absent" && !flagGiven)
        {
            Throwing(program, flags).Error.Should().BeOfType<OpenApiExtractionException>();
            return;
        }

        var (document, diagnostics) = Build(program, flags);

        if (flagGiven)
        {
            TraceBuild.Text(document, pointer).Should().Be(FlagUrl);
            diagnostics.Should().NotContain(d => d.Code == ExtractionDiagnosticCodes.SecuritySchemeInvalidUri
                                                 || d.Code == ExtractionDiagnosticCodes.SecuritySchemeNotStatic
                                                 || d.Code == ExtractionDiagnosticCodes.SecurityUrlFlagUnused, TraceBuild.Seen(diagnostics));
            return;
        }

        switch (state)
        {
            case "computed":
                TraceBuild.Text(document, pointer).Should().Be(CodeUrl);
                break;
            case "not computed":
                TraceBuild.At(document, "/components/securitySchemes/S").Should().BeNull();
                diagnostics.Should().ContainSingle(d => d.Code == ExtractionDiagnosticCodes.SecuritySchemeNotStatic)
                    .Which.Subjects.Should().Equal("S", flagName);
                break;
            case "invalid":
                TraceBuild.At(document, "/components/securitySchemes/S").Should().BeNull();
                diagnostics.Should().ContainSingle(d => d.Code == ExtractionDiagnosticCodes.SecuritySchemeInvalidUri);
                break;
        }
    }

    // =========================================================================
    // M082 · a flag that is not applied
    // =========================================================================

    public static TheoryData<string, string, string, string, bool> Refusals => new()
    {
        // form, Program.cs definitions, flag, reason, whether the scheme is in the document
        { "no scheme", KeyScheme, "--oauth-token-url", "no-scheme", false },
        { "OAuth flag on another type", KeyScheme, "--oauth-authorization-url", "other-type", true },
        { "OpenID Connect flag on oauth2", ImplicitScheme("Key", $"AuthorizationUrl = new Uri(\"{CodeUrl}\"),"), "--openid-connect-url", "other-type", true },
        {
            "no flow with the field",
            """
            c.AddSecurityDefinition("Key", new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.OAuth2,
                Flows = new OpenApiOAuthFlows { Password = new OpenApiOAuthFlow { TokenUrl = new Uri("https://code.example.com/token"), Scopes = new Dictionary<string, string>() } },
            });
            """,
            "--oauth-authorization-url", "no-flow", true
        },
        { "not a URI reference", ImplicitScheme("Key", $"AuthorizationUrl = new Uri(\"{CodeUrl}\"),"), "--oauth-authorization-url", "not-uri", true },
        {
            "scheme omitted for another reason",
            """
            c.AddSecurityDefinition("Key", new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.OAuth2,
                Flows = new OpenApiOAuthFlows { Implicit = new OpenApiOAuthFlow { Scopes = LoadScopes() } },
            });
            """,
            "--oauth-authorization-url", "scheme-omitted", false
        },
    };

    [Theory]
    [MemberData(nameof(Refusals))]
    public void FlagTheSchemeDoesNotTake_GivesOneWarningWithItsReason_AndIsNotApplied(string form, string definitions, string flag, string reason, bool inDocument)
    {
        var url = reason == "not-uri" ? "not a uri" : FlagUrl;
        var name = reason == "no-scheme" ? "Missing" : "Key";
        var flags = flag switch
        {
            "--oauth-authorization-url" => new Flags(Authorization: For(name, url)),
            "--oauth-token-url"         => new Flags(Token: For(name, url)),
            _                           => new Flags(OpenIdConnect: For(name, url)),
        };
        var program = Definitions(definitions) + "static Dictionary<string, string> LoadScopes() => new();\n";

        var (document, diagnostics) = Build(program, flags);

        var warning = Unused(diagnostics).Should().ContainSingle(form).Subject;
        warning.Feature.Should().Be("security");
        // A scheme omitted for another reason names its cause after the reason: here, a value it needs is not computed.
        if (reason == "scheme-omitted")
            warning.Subjects.Should().Equal(flag, name, reason, "value-not-computed");
        else
            warning.Subjects.Should().Equal(flag, name, reason);
        warning.Location.Should().Be(inDocument ? $"#/components/securitySchemes/{name}" : null);
        warning.Subjects.Should().NotContain(s => s.Contains(url));
        warning.Message.Should().NotContain(url);
        document.ToJsonString().Should().NotContain(url);
    }

    [Fact]
    public void TwoFlagsNotApplied_GiveTwoWarnings()
    {
        var (_, diagnostics) = Build(Definitions(KeyScheme), new Flags(Authorization: For("Key"), OpenIdConnect: For("Missing")));

        Unused(diagnostics).Select(d => d.Subjects[0]).Should().BeEquivalentTo(["--oauth-authorization-url", "--openid-connect-url"]);
    }

    // =========================================================================
    // M083 · every flow that has the field
    // =========================================================================

    public static TheoryData<OpenApiSpecVersion> Versions => [OpenApiSpecVersion.OpenApi3_0, OpenApiSpecVersion.OpenApi3_1, OpenApiSpecVersion.OpenApi3_2];

    [Theory]
    [MemberData(nameof(Versions))]
    public void Flag_SetsItsFieldInEveryFlowThatHasIt(OpenApiSpecVersion version)
    {
        const string code = "https://code.example.com/";
        var program = Definitions($$"""
            c.AddSecurityDefinition("All", new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.OAuth2,
                Flows = new OpenApiOAuthFlows
                {
                    Implicit = new OpenApiOAuthFlow { AuthorizationUrl = new Uri("{{code}}a"), Scopes = new Dictionary<string, string>() },
                    Password = new OpenApiOAuthFlow { TokenUrl = new Uri("{{code}}t"), Scopes = new Dictionary<string, string>() },
                    ClientCredentials = new OpenApiOAuthFlow { TokenUrl = new Uri("{{code}}t"), Scopes = new Dictionary<string, string>() },
                    AuthorizationCode = new OpenApiOAuthFlow { AuthorizationUrl = new Uri("{{code}}a"), TokenUrl = new Uri("{{code}}t"), Scopes = new Dictionary<string, string>() },
                    DeviceAuthorization = new OpenApiOAuthFlow { DeviceAuthorizationUrl = new Uri("{{code}}d"), TokenUrl = new Uri("{{code}}t"), Scopes = new Dictionary<string, string>() },
                },
            });
            """);
        var flags = new Flags(Authorization: For("All", "https://flag.example.com/a"), Token: For("All", "https://flag.example.com/t"),
            Refresh: For("All", "https://flag.example.com/r"));

        var (document, diagnostics) = Build(program, flags, version);

        var device = version == OpenApiSpecVersion.OpenApi3_2 ? "deviceAuthorization" : "x-oai-deviceAuthorization";
        string? At(string flow, string field) => TraceBuild.Text(document, $"/components/securitySchemes/All/flows/{flow}/{field}");
        foreach (var flow in new[] { "implicit", "authorizationCode" })
            At(flow, "authorizationUrl").Should().Be("https://flag.example.com/a", flow);
        foreach (var flow in new[] { "password", "clientCredentials", "authorizationCode", device })
            At(flow, "tokenUrl").Should().Be("https://flag.example.com/t", flow);
        foreach (var flow in new[] { "implicit", "password", "clientCredentials", "authorizationCode", device })
            At(flow, "refreshUrl").Should().Be("https://flag.example.com/r", flow);
        At("password", "authorizationUrl").Should().BeNull();
        Unused(diagnostics).Should().BeEmpty();
    }

    // =========================================================================
    // M084 · two addresses, the limits of the flags
    // =========================================================================

    private static readonly string TwoAddresses = Definitions($$"""
        c.AddSecurityDefinition("Code", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.OAuth2,
            Flows = new OpenApiOAuthFlows { AuthorizationCode = new OpenApiOAuthFlow { AuthorizationUrl = {{NotComputed}}, TokenUrl = {{NotComputed}}, Scopes = new Dictionary<string, string>() } },
        });
        """);

    [Fact]
    public void TwoAddressesNotComputed_OnlyOneFlag_OmitTheScheme_NamingTheOther()
    {
        var (document, diagnostics) = Build(TwoAddresses, new Flags(Token: For("Code")));

        TraceBuild.At(document, "/components/securitySchemes/Code").Should().BeNull();
        diagnostics.Should().ContainSingle(d => d.Code == ExtractionDiagnosticCodes.SecuritySchemeNotStatic)
            .Which.Subjects.Should().Equal("Code", "--oauth-authorization-url");
        // The warning of the flag names the address still not computed.
        Unused(diagnostics).Should().ContainSingle().Which.Subjects.Should().Equal("--oauth-token-url", "Code", "scheme-omitted", "--oauth-authorization-url");
    }

    [Fact]
    public void TwoAddressesNotComputed_WithoutFlags_NameBothFlags()
    {
        var (_, diagnostics) = Build(TwoAddresses);

        diagnostics.Should().ContainSingle(d => d.Code == ExtractionDiagnosticCodes.SecuritySchemeNotStatic)
            .Which.Subjects.Should().Equal("Code", "--oauth-authorization-url", "--oauth-token-url");
    }

    [Theory]
    [InlineData($"DeviceAuthorization = new OpenApiOAuthFlow {{ DeviceAuthorizationUrl = {NotComputed}, TokenUrl = new Uri(\"https://code.example.com/t\"), Scopes = new Dictionary<string, string>() }}", "")]
    [InlineData("Password = new OpenApiOAuthFlow { TokenUrl = new Uri(\"https://code.example.com/t\"), Scopes = new Dictionary<string, string>() }", $"OAuth2MetadataUrl = {NotComputed},")]
    public void AddressWithoutAFlag_NotComputed_OmitsTheScheme_NamingNoFlag(string flow, string metadata)
    {
        var (document, diagnostics) = Build(Definitions($$"""
            c.AddSecurityDefinition("Other", new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.OAuth2,
                {{metadata}}
                Flows = new OpenApiOAuthFlows { {{flow}} },
            });
            """));

        TraceBuild.At(document, "/components/securitySchemes/Other").Should().BeNull();
        diagnostics.Should().ContainSingle(d => d.Code == ExtractionDiagnosticCodes.SecuritySchemeNotStatic)
            .Which.Subjects.Should().Equal("Other");
    }

    // =========================================================================
    // M085 · the errors no document can hold
    // =========================================================================

    public static TheoryData<string, Flags, Flags> Fatal => new()
    {
        { ImplicitScheme("S", ""), new Flags(Authorization: For("S")), new Flags(Authorization: For("S", "not a uri")) },
        { OpenIdScheme("S", "Description = \"no url\""), new Flags(OpenIdConnect: For("S")), new Flags(Authorization: For("S")) },
    };

    [Theory]
    [MemberData(nameof(Fatal))]
    public void MissingRequiredAddress_TheFlagGivesIt_ARejectedFlagWarnsBeforeTheError(string scheme, Flags applied, Flags rejected)
    {
        var program = Definitions(scheme);

        var (fixedError, fixedDiagnostics) = Throwing(program, applied);
        fixedError.Should().BeNull();
        Unused(fixedDiagnostics).Should().BeEmpty();

        var (error, diagnostics) = Throwing(program, rejected);
        error.Should().BeOfType<OpenApiExtractionException>();
        Unused(diagnostics).Should().ContainSingle();
    }

    [Fact]
    public void FlagTakenBySchemeThatHitsAnError_WarnsBeforeTheError_WithTheMissingMember()
    {
        // US-6: the refresh address fills the flow, but the flow lacks the token address OpenAPI requires.
        var program = Definitions("""
            c.AddSecurityDefinition("S", new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.OAuth2,
                Flows = new OpenApiOAuthFlows { AuthorizationCode = new OpenApiOAuthFlow { AuthorizationUrl = new Uri("https://code.example.com/a"), Scopes = new Dictionary<string, string>() } },
            });
            """);

        var (error, diagnostics) = Throwing(program, new Flags(Refresh: For("S")));

        error.Should().BeOfType<OpenApiExtractionException>();
        Unused(diagnostics).Should().ContainSingle().Which.Subjects.Should().Equal("--oauth-refresh-url", "S", "scheme-omitted", "missing-TokenUrl");
    }

    [Fact]
    public void FlagOnlyALosingCandidateTook_WarnsBeforeTheErrorOfALaterScheme()
    {
        // US-6: S is written as an apiKey scheme; its OAuth 2 duplicate took the flag; T then stops the extraction.
        var program = Definitions(KeyScheme.Replace("\"Key\"", "\"S\""),
            """
            c.AddSecurityDefinition("S", new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.OAuth2,
                Flows = new OpenApiOAuthFlows { Password = new OpenApiOAuthFlow { TokenUrl = new Uri("https://code.example.com/t"), Scopes = new Dictionary<string, string>() } },
            });
            c.AddSecurityDefinition("T", new OpenApiSecurityScheme { Type = SecuritySchemeType.OAuth2 });
            """);

        var (error, diagnostics) = Throwing(program, new Flags(Token: For("S")));

        error.Should().BeOfType<OpenApiExtractionException>();
        Unused(diagnostics).Should().ContainSingle().Which.Subjects.Should().Equal("--oauth-token-url", "S", "other-type");
    }

    [Fact]
    public void FlagOfASchemeAfterTheOneThatStopsTheExtraction_SaysItWasNotReached()
    {
        // US-6: T stops the extraction before S, whose candidate took the flag, is decided.
        var program = Definitions(
            """c.AddSecurityDefinition("T", new OpenApiSecurityScheme { Type = SecuritySchemeType.OAuth2 });""",
            ImplicitScheme("S", $"AuthorizationUrl = {NotComputed},"));

        var (error, diagnostics) = Throwing(program, new Flags(Authorization: For("S")));

        error.Should().BeOfType<OpenApiExtractionException>();
        Unused(diagnostics).Should().ContainSingle().Which.Subjects.Should().Equal("--oauth-authorization-url", "S", "scheme-omitted", "not-reached");
    }

    // =========================================================================
    // M086 · the requirements of a scheme a flag restores
    // =========================================================================

    private static readonly string WithRequirements = Definitions(
        ImplicitScheme("oauth", $"AuthorizationUrl = {NotComputed},"),
        """c.AddSecurityDefinition("key", new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "X-Key" });""",
        """c.AddSecurityDefinition("other", new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "X-Other" });""",
        """c.AddSecurityRequirement(document => new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference("oauth", document)] = [], [new OpenApiSecuritySchemeReference("key", document)] = [] });""",
        """c.AddSecurityRequirement(document => new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference("other", document)] = [] });""");

    private static IReadOnlyList<IReadOnlyList<string>> OperationRequirements(JsonNode document, string path) =>
        TraceBuild.At(document, $"/paths/{path.Replace("/", "~1")}/get/security") is JsonArray security
            ? security.Select(r => (IReadOnlyList<string>)(r as JsonObject ?? []).Select(e => e.Key).ToList()).ToList()
            : [];

    [Fact]
    public void RestoredScheme_KeepsItsRequirements_AndTheSchemeFlagsWorkWithIt()
    {
        var (document, _) = Build(WithRequirements, new Flags(Authorization: For("oauth")),
            defaultScheme: "oauth", map: new Dictionary<string, string> { ["Undeclared"] = "oauth" });

        // SC-004: both groups of the document whole (AND inside, OR between), both alternatives of the operation.
        TraceBuild.Requirements(document).Should().BeEquivalentTo(new[] { new[] { "oauth", "key" }, new[] { "other" } }, o => o.WithStrictOrdering());
        OperationRequirements(document, "/roles/oauth").Should().BeEquivalentTo(new[] { new[] { "oauth" }, new[] { "key" } }, o => o.WithStrictOrdering());
        OperationRequirements(document, "/roles/inherited").SelectMany(r => r).Should().Contain("oauth");
        OperationRequirements(document, "/consumers/search").Should().ContainSingle().Which.Should().Equal("oauth");
    }

    [Fact]
    public void OmittedScheme_ShortensItsRequirements_AndTheSchemeFlagsNamingItAreErrors()
    {
        var (document, _) = Build(WithRequirements);

        // SC-004: only the group and the alternative that name the omitted scheme shrink.
        TraceBuild.Requirements(document).Should().BeEquivalentTo(new[] { new[] { "key" }, new[] { "other" } }, o => o.WithStrictOrdering());
        OperationRequirements(document, "/roles/oauth").Should().BeEquivalentTo(new[] { new[] { "key" } }, o => o.WithStrictOrdering());

        Throwing(WithRequirements, null, defaultScheme: "oauth").Error.Should().BeOfType<OpenApiConfigurationException>();
        Throwing(WithRequirements, null, map: new Dictionary<string, string> { ["Undeclared"] = "oauth" }).Error.Should().BeOfType<OpenApiConfigurationException>();
    }

    // =========================================================================
    // M087 · the candidates of one name
    // =========================================================================

    [Fact]
    public void FirstDefinitionNotComputed_SecondLiteral_TheFlagMakesTheFirstWin()
    {
        var program = Definitions(ImplicitScheme("S", $"AuthorizationUrl = {NotComputed},"), ImplicitScheme("S", $"AuthorizationUrl = new Uri(\"{CodeUrl}\"),"));

        var (withFlag, flagged) = Build(program, new Flags(Authorization: For("S")));
        TraceBuild.Text(withFlag, "/components/securitySchemes/S/flows/implicit/authorizationUrl").Should().Be(FlagUrl);
        flagged.Should().ContainSingle(d => d.Code == ExtractionDiagnosticCodes.SecurityDuplicateScheme);
        Unused(flagged).Should().BeEmpty();

        var (withoutFlag, _) = Build(program);
        TraceBuild.Text(withoutFlag, "/components/securitySchemes/S/flows/implicit/authorizationUrl").Should().Be(CodeUrl);
    }

    [Theory]
    [InlineData("""c.AddSecurityDefinition("S", new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = Environment.GetEnvironmentVariable("H") });""")]
    [InlineData("""c.AddSecurityDefinition("S", new OpenApiSecurityScheme { Type = SecuritySchemeType.OAuth2, Flows = new OpenApiOAuthFlows { Implicit = new OpenApiOAuthFlow { Scopes = LoadScopes() } } });""")]
    public void FirstCandidateOmittedForAnotherValue_TheFlagGoesToTheSecond(string first)
    {
        var program = Definitions(first, ImplicitScheme("S", $"AuthorizationUrl = {NotComputed},")) + "static Dictionary<string, string> LoadScopes() => new();\n";

        var (document, diagnostics) = Build(program, new Flags(Authorization: For("S")));

        TraceBuild.Text(document, "/components/securitySchemes/S/flows/implicit/authorizationUrl").Should().Be(FlagUrl);
        Unused(diagnostics).Should().BeEmpty();
    }

    [Fact]
    public void FlagOnlyTheLoserTakes_IsNotApplied()
    {
        var program = Definitions(ImplicitScheme("S", $"AuthorizationUrl = new Uri(\"{CodeUrl}\"),"), OpenIdScheme("S", $"OpenIdConnectUrl = new Uri(\"{CodeUrl}\")"));

        var (document, diagnostics) = Build(program, new Flags(OpenIdConnect: For("S")));

        TraceBuild.Text(document, "/components/securitySchemes/S/type").Should().Be("oauth2");
        Unused(diagnostics).Should().ContainSingle().Which.Subjects.Should().Equal("--openid-connect-url", "S", "other-type");
    }

    [Fact]
    public void FatalLateDuplicate_IsAnErrorWithoutTheFlag_AndTheWinnerStaysWithIt()
    {
        var program = Definitions(
            """
            c.AddSecurityDefinition("S", new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.OAuth2,
                Flows = new OpenApiOAuthFlows { ClientCredentials = new OpenApiOAuthFlow { TokenUrl = new Uri("https://code.example.com/token"), Scopes = new Dictionary<string, string>() } },
            });
            c.AddSecurityDefinition("S", new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.OAuth2,
                Flows = new OpenApiOAuthFlows { AuthorizationCode = new OpenApiOAuthFlow { TokenUrl = new Uri("https://code.example.com/token"), Scopes = new Dictionary<string, string>() } },
            });
            """);

        Throwing(program, null).Error.Should().BeOfType<OpenApiExtractionException>();

        var (document, diagnostics) = Build(program, new Flags(Authorization: For("S")));
        TraceBuild.Text(document, "/components/securitySchemes/S/flows/clientCredentials/tokenUrl").Should().Be("https://code.example.com/token");
        TraceBuild.At(document, "/components/securitySchemes/S/flows/authorizationCode").Should().BeNull();
        diagnostics.Should().ContainSingle(d => d.Code == ExtractionDiagnosticCodes.SecurityDuplicateScheme);
        Unused(diagnostics).Should().ContainSingle().Which.Subjects.Should().Equal("--oauth-authorization-url", "S", "no-flow");
    }
}
