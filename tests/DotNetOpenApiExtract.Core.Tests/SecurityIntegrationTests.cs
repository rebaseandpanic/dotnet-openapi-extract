using AwesomeAssertions;
using DotNetOpenApiExtract.Core;
using DotNetOpenApiExtract.Core.Diagnostics;
using DotNetOpenApiExtract.Core.Tests.SourceAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.OpenApi;

using Xunit;

namespace DotNetOpenApiExtract.Core.Tests;

/// <summary>
/// Integration tests verifying that security schemes and per-endpoint security
/// are correctly applied to the generated OpenAPI document.
/// </summary>
public class SecurityIntegrationTests
{
    // ──────────────────────────────────────────────────────────────────────────
    // 13. Inline Program.cs with AddSecurityDefinition → scheme in components
    // ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Build_WithInlineProgram_AddSecurityDefinition_AppearsInComponents()
    {
        using var tempDir = new TempDirectory();

        // Write a minimal Program.cs that declares a security definition via
        // AddSecurityDefinition so the Roslyn extractor can find it.
        File.WriteAllText(
            Path.Combine(tempDir.Path, "Program.cs"),
            """
            builder.Services.AddSwaggerGen(options =>
            {
                options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
                {
                    Type = SecuritySchemeType.Http,
                    Scheme = "bearer",
                    BearerFormat = "JWT"
                });
            });
            """);

        // Also write a minimal .csproj so SourceRootResolver does not need to walk up.
        File.WriteAllText(
            Path.Combine(tempDir.Path, "Dummy.csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");

        var options = new OpenApiDocumentOptions
        {
            AssemblyPath = TestPaths.SampleApiDll,
            XmlPath      = TestPaths.SampleApiXml,
            SourceRoot   = tempDir.Path,
        };

        var document = OpenApiDocumentBuilder.Build(options);

        document.Components.Should().NotBeNull();
        document.Components!.SecuritySchemes.Should().NotBeNull();
        document.Components.SecuritySchemes!.Should().ContainKey("Bearer");

        var scheme = (OpenApiSecurityScheme)document.Components.SecuritySchemes["Bearer"];
        scheme.Type.Should().Be(SecuritySchemeType.Http);
    }

    // ──────────────────────────────────────────────────────────────────────────
    // 14. [AllowAnonymous] on action → operation has empty Security list
    // ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Build_AllowAnonymous_OperationHasEmptySecurity()
    {
        var options = new OpenApiDocumentOptions
        {
            AssemblyPath = TestPaths.SampleApiDll,
            XmlPath      = TestPaths.SampleApiXml,
        };

        var document = OpenApiDocumentBuilder.Build(options);

        // GET /api/secure/public has [AllowAnonymous] → security: []
        document.Paths.Should().ContainKey("/api/secure/public");
        var pathItem = document.Paths!["/api/secure/public"] as Microsoft.OpenApi.OpenApiPathItem;
        pathItem.Should().NotBeNull();

        var operation = pathItem!.Operations?[HttpMethod.Get];
        operation.Should().NotBeNull();

        // Empty list (not null!) signals "override global security with no requirement"
        operation!.Security.Should().NotBeNull();
        operation.Security!.Should().BeEmpty(
            because: "[AllowAnonymous] emits security: [] to override any global requirement");
    }

    // ──────────────────────────────────────────────────────────────────────────
    // 15. [Authorize] on controller, no explicit scheme → Security not set on operation
    // ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Build_AuthorizeOnController_NoExplicitScheme_OperationSecurityNotOverridden()
    {
        var options = new OpenApiDocumentOptions
        {
            AssemblyPath = TestPaths.SampleApiDll,
            XmlPath      = TestPaths.SampleApiXml,
        };

        var document = OpenApiDocumentBuilder.Build(options);

        // GET /api/secure has [Authorize] inherited from controller (no explicit schemes)
        // → Security should be null on the operation (inherits global)
        document.Paths.Should().ContainKey("/api/secure");
        var pathItem = document.Paths!["/api/secure"] as Microsoft.OpenApi.OpenApiPathItem;
        pathItem.Should().NotBeNull();

        var operation = pathItem!.Operations?[HttpMethod.Get];
        operation.Should().NotBeNull();

        // No per-operation security override when [Authorize] has no explicit schemes.
        // The global security requirement (if present) is inherited.
        operation!.Security.Should().BeNullOrEmpty(
            because: "[Authorize] without explicit schemes does not set per-operation security");
    }

    // ──────────────────────────────────────────────────────────────────────────
    // 16. Requirement on a scheme that is not declared in components/securitySchemes
    // ──────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// GET /api/secure/admin carries <c>[Authorize(AuthenticationSchemes = "Bearer")]</c>
    /// but no "Bearer" scheme is declared. OpenAPI requires every requirement name to be a
    /// declared scheme, and <c>security: [{}]</c> / <c>security: []</c> would both assert
    /// anonymous access — so the operation must carry no <c>security</c> key at all and
    /// fall back to the document-level requirement (here: none).
    /// </summary>
    [Theory]
    [InlineData(OpenApiSpecVersion.OpenApi3_0)]
    [InlineData(OpenApiSpecVersion.OpenApi3_1)]
    [InlineData(OpenApiSpecVersion.OpenApi3_2)]
    public async Task Serialize_OperationRequirementOnUndeclaredScheme_NoGlobal_SecurityKeyAbsent(
        OpenApiSpecVersion version)
    {
        var root = await BuildAndSerializeAsync(
            """
            var builder = WebApplication.CreateBuilder(args);
            builder.Build().Run();
            """,
            version);

        var operation = root["paths"]?["/api/secure/admin"]?["get"]?.AsObject();
        operation.Should().NotBeNull();
        operation!.ContainsKey("security").Should().BeFalse();
        root.AsObject().ContainsKey("security").Should().BeFalse();
    }

    /// <summary>
    /// Same undeclared "Bearer" operation requirement, with a declared document-level
    /// requirement: the operation must not override it, so it inherits <c>ApiKey</c>.
    /// </summary>
    [Theory]
    [InlineData(OpenApiSpecVersion.OpenApi3_0)]
    [InlineData(OpenApiSpecVersion.OpenApi3_1)]
    [InlineData(OpenApiSpecVersion.OpenApi3_2)]
    public async Task Serialize_OperationRequirementOnUndeclaredScheme_InheritsGlobalRequirement(
        OpenApiSpecVersion version)
    {
        var root = await BuildAndSerializeAsync(
            """
            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddSwaggerGen(c =>
            {
                c.AddSecurityDefinition("ApiKey", new OpenApiSecurityScheme
                {
                    Type = SecuritySchemeType.ApiKey,
                    In = ParameterLocation.Header,
                    Name = "X-Api-Key"
                });
                c.AddSecurityRequirement(new OpenApiSecurityRequirement
                {
                    { new OpenApiSecuritySchemeReference("ApiKey"), [] }
                });
            });
            builder.Build().Run();
            """,
            version);

        var operation = root["paths"]?["/api/secure/admin"]?["get"]?.AsObject();
        operation.Should().NotBeNull();
        operation!.ContainsKey("security").Should().BeFalse();
        root["security"].Should().NotBeNull();
        root["security"]!.ToJsonString().Should().Be("""[{"ApiKey":[]}]""");
    }

    /// <summary>
    /// A requirement that names one declared and one undeclared scheme keeps the declared
    /// one only (an undeclared name cannot be written into a valid spec).
    /// </summary>
    [Theory]
    [InlineData(OpenApiSpecVersion.OpenApi3_0)]
    [InlineData(OpenApiSpecVersion.OpenApi3_1)]
    [InlineData(OpenApiSpecVersion.OpenApi3_2)]
    public async Task Serialize_MixedRequirement_OnlyDeclaredSchemeWritten(OpenApiSpecVersion version)
    {
        var root = await BuildAndSerializeAsync(
            """
            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddSwaggerGen(c =>
            {
                c.AddSecurityDefinition("ApiKey", new OpenApiSecurityScheme
                {
                    Type = SecuritySchemeType.ApiKey,
                    In = ParameterLocation.Header,
                    Name = "X-Api-Key"
                });
                c.AddSecurityRequirement(new OpenApiSecurityRequirement
                {
                    { new OpenApiSecuritySchemeReference("ApiKey"), [] },
                    { new OpenApiSecuritySchemeReference("Undeclared"), [] }
                });
            });
            builder.Build().Run();
            """,
            version);

        root["security"].Should().NotBeNull();
        root["security"]!.ToJsonString().Should().Be("""[{"ApiKey":[]}]""");
    }

    /// <summary>
    /// GET /api/secure/public carries <c>[AllowAnonymous]</c>. With a document-level
    /// requirement in place it must be written with an explicit <c>security: []</c> — the
    /// OpenAPI way to remove the top-level requirement for one operation. A missing key
    /// would make it inherit the requirement, so the two are told apart.
    /// </summary>
    [Theory]
    [InlineData(OpenApiSpecVersion.OpenApi3_0)]
    [InlineData(OpenApiSpecVersion.OpenApi3_1)]
    [InlineData(OpenApiSpecVersion.OpenApi3_2)]
    public async Task Serialize_AllowAnonymousWithGlobalRequirement_EmptySecurityArrayWritten(
        OpenApiSpecVersion version)
    {
        var root = await BuildAndSerializeAsync(ApiKeyDefinitionAnd(
            """
            c.AddSecurityRequirement(new OpenApiSecurityRequirement
            {
                { new OpenApiSecuritySchemeReference("ApiKey"), [] }
            });
            """), version);

        root["security"].Should().NotBeNull();
        var operation = root["paths"]?["/api/secure/public"]?["get"]?.AsObject();
        operation.Should().NotBeNull();
        operation!.ContainsKey("security").Should().BeTrue();
        operation["security"]!.ToJsonString().Should().Be("[]");
    }

    /// <summary>
    /// Keys inside one Security Requirement Object are AND; separate array entries are OR.
    /// Each <c>AddSecurityRequirement</c> call is its own alternative (OR); several names in
    /// one call must all be satisfied together (AND).
    /// </summary>
    [Theory]
    [InlineData(OpenApiSpecVersion.OpenApi3_0, true)]
    [InlineData(OpenApiSpecVersion.OpenApi3_1, true)]
    [InlineData(OpenApiSpecVersion.OpenApi3_2, true)]
    [InlineData(OpenApiSpecVersion.OpenApi3_0, false)]
    [InlineData(OpenApiSpecVersion.OpenApi3_1, false)]
    [InlineData(OpenApiSpecVersion.OpenApi3_2, false)]
    public async Task Serialize_GlobalRequirements_EachCallIsAlternativeNamesInCallAreCombined(
        OpenApiSpecVersion version, bool separateCalls)
    {
        var requirements = separateCalls
            ? """
              c.AddSecurityRequirement(new OpenApiSecurityRequirement
              {
                  { new OpenApiSecuritySchemeReference("ApiKey"), [] }
              });
              c.AddSecurityRequirement(new OpenApiSecurityRequirement
              {
                  { new OpenApiSecuritySchemeReference("Bearer"), [] }
              });
              """
            : """
              c.AddSecurityRequirement(new OpenApiSecurityRequirement
              {
                  { new OpenApiSecuritySchemeReference("ApiKey"), [] },
                  { new OpenApiSecuritySchemeReference("Bearer"), [] }
              });
              """;
        var expected = separateCalls
            ? """[{"ApiKey":[]},{"Bearer":[]}]"""
            : """[{"ApiKey":[],"Bearer":[]}]""";

        var root = await BuildAndSerializeAsync(ApiKeyDefinitionAnd(requirements), version);

        root["security"].Should().NotBeNull();
        System.Text.Json.Nodes.JsonNode.DeepEquals(
                root["security"], System.Text.Json.Nodes.JsonNode.Parse(expected))
            .Should().BeTrue($"security must be {expected}, was {root["security"]!.ToJsonString()}");
    }

    /// <summary>
    /// Program.cs declaring <c>ApiKey</c> (AddSecurityDefinition) and <c>Bearer</c>
    /// (AddJwtBearer), followed by <paramref name="swaggerGenStatements"/> inside
    /// <c>AddSwaggerGen(c =&gt; { ... })</c>.
    /// </summary>
    private static string ApiKeyDefinitionAnd(string swaggerGenStatements) =>
        "var builder = WebApplication.CreateBuilder(args);\n" +
        "builder.Services.AddAuthentication().AddJwtBearer(o => { });\n" +
        "builder.Services.AddSwaggerGen(c =>\n{\n" +
        "    c.AddSecurityDefinition(\"ApiKey\", new OpenApiSecurityScheme\n" +
        "    {\n        Type = SecuritySchemeType.ApiKey,\n        In = ParameterLocation.Header,\n        Name = \"X-Api-Key\"\n    });\n" +
        swaggerGenStatements + "\n});\nbuilder.Build().Run();\n";

    // ──────────────────────────────────────────────────────────────────────────
    // 17. Lambda-factory AddSecurityRequirement → document.Security populated
    //     with scheme names in components AND in document.security
    // ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Build_AddSecurityRequirement_LambdaFactory_GlobalSecurityPopulated()
    {
        using var tempDir = new TempDirectory();

        // Real-world production pattern: FQN types, lambda-factory, two schemes.
        File.WriteAllText(
            Path.Combine(tempDir.Path, "Program.cs"),
            """
            builder.Services.AddSwaggerGen(c =>
            {
                c.AddSecurityDefinition("ApiKey", new Microsoft.OpenApi.OpenApiSecurityScheme
                {
                    Type = Microsoft.OpenApi.SecuritySchemeType.ApiKey,
                    In = Microsoft.OpenApi.ParameterLocation.Header,
                    Name = "X-Api-Key"
                });
                c.AddSecurityRequirement(doc => new Microsoft.OpenApi.OpenApiSecurityRequirement
                {
                    {
                        new Microsoft.OpenApi.OpenApiSecuritySchemeReference("ApiKey", doc, null),
                        new List<string>()
                    }
                });
            });
            """);

        File.WriteAllText(
            Path.Combine(tempDir.Path, "Dummy.csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");

        var options = new OpenApiDocumentOptions
        {
            AssemblyPath = TestPaths.SampleApiDll,
            XmlPath      = TestPaths.SampleApiXml,
            SourceRoot   = tempDir.Path,
        };

        var document = OpenApiDocumentBuilder.Build(options);

        // The scheme must appear in components.
        document.Components.Should().NotBeNull();
        document.Components!.SecuritySchemes.Should().ContainKey("ApiKey");

        // The document.Security must contain a requirement with "ApiKey".
        document.Security.Should().NotBeNullOrEmpty(
            because: "AddSecurityRequirement lambda-factory must populate document.security");

        var globalReq = document.Security![0];
        globalReq.Should().NotBeEmpty(
            because: "the global requirement must contain scheme references");

        var schemeKey = globalReq.Keys.FirstOrDefault();
        schemeKey.Should().NotBeNull();
        schemeKey!.Reference?.Id.Should().Be("ApiKey",
            because: "the scheme name 'ApiKey' must appear as the key in the security requirement");
    }

    // ──────────────────────────────────────────────────────────────────────────
    // 18. Security requirements survive serialization (document- and operation-level)
    // ──────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The written spec — not just the in-memory model — must carry each requirement as
    /// <c>{"&lt;scheme name&gt;": []}</c> when the scheme is declared in
    /// <c>components/securitySchemes</c> (OpenAPI: "Each name MUST correspond to a security
    /// scheme which is declared in the Security Schemes under the Components Object").
    /// An empty <c>{}</c> instead would mean "no authentication required".
    /// </summary>
    /// <param name="version">Spec version passed to the serializer, as the CLI does.</param>
    /// <param name="operationPath">
    /// Path of the GET operation whose <c>security</c> is checked, or <see langword="null"/>
    /// for the document-level <c>security</c>.
    /// </param>
    /// <param name="expectedScheme">The single scheme name the requirement must contain.</param>
    [Theory]
    [InlineData(OpenApiSpecVersion.OpenApi3_0, null, "ApiKey")]
    [InlineData(OpenApiSpecVersion.OpenApi3_1, null, "ApiKey")]
    [InlineData(OpenApiSpecVersion.OpenApi3_2, null, "ApiKey")]
    [InlineData(OpenApiSpecVersion.OpenApi3_0, "/api/secure/admin", "Bearer")]
    [InlineData(OpenApiSpecVersion.OpenApi3_1, "/api/secure/admin", "Bearer")]
    [InlineData(OpenApiSpecVersion.OpenApi3_2, "/api/secure/admin", "Bearer")]
    public async Task Serialize_DeclaredSchemeRequirement_WrittenWithSchemeName(
        OpenApiSpecVersion version, string? operationPath, string expectedScheme)
    {
        using var tempDir = new TempDirectory();

        // "Bearer" is declared by AddJwtBearer and required by
        // [Authorize(AuthenticationSchemes = "Bearer")] on GET /api/secure/admin;
        // "ApiKey" is declared by AddSecurityDefinition and required globally.
        File.WriteAllText(
            Path.Combine(tempDir.Path, "Program.cs"),
            """
            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddAuthentication().AddJwtBearer(o => { });
            builder.Services.AddSwaggerGen(c =>
            {
                c.AddSecurityDefinition("ApiKey", new OpenApiSecurityScheme
                {
                    Type = SecuritySchemeType.ApiKey,
                    In = ParameterLocation.Header,
                    Name = "X-Api-Key"
                });
                c.AddSecurityRequirement(new OpenApiSecurityRequirement
                {
                    { new OpenApiSecuritySchemeReference("ApiKey"), [] }
                });
            });
            builder.Build().Run();
            """);
        File.WriteAllText(
            Path.Combine(tempDir.Path, "Dummy.csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk.Web\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");

        var document = OpenApiDocumentBuilder.Build(new OpenApiDocumentOptions
        {
            AssemblyPath   = TestPaths.SampleApiDll,
            XmlPath        = TestPaths.SampleApiXml,
            SourceRoot     = tempDir.Path,
            OpenApiVersion = version,
        });

        var json = await document.SerializeAsJsonAsync(version, TestContext.Current.CancellationToken);
        var root = System.Text.Json.Nodes.JsonNode.Parse(json)!;

        var owner = operationPath == null ? root : root["paths"]?[operationPath]?["get"];
        owner.Should().NotBeNull();

        var security = owner!["security"];
        security.Should().NotBeNull();
        security!.ToJsonString().Should().Be($$"""[{"{{expectedScheme}}":[]}]""");
    }

    /// <summary>
    /// Builds SampleApi with <paramref name="programSource"/> as the analysed Program.cs and
    /// returns the document serialized the way the CLI writes it.
    /// </summary>
    private static async Task<System.Text.Json.Nodes.JsonNode> BuildAndSerializeAsync(
        string programSource, OpenApiSpecVersion version)
    {
        using var tempDir = new TempDirectory();
        File.WriteAllText(Path.Combine(tempDir.Path, "Program.cs"), programSource);
        File.WriteAllText(
            Path.Combine(tempDir.Path, "Dummy.csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk.Web\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");

        var document = OpenApiDocumentBuilder.Build(new OpenApiDocumentOptions
        {
            AssemblyPath   = TestPaths.SampleApiDll,
            XmlPath        = TestPaths.SampleApiXml,
            SourceRoot     = tempDir.Path,
            OpenApiVersion = version,
        });

        var json = await document.SerializeAsJsonAsync(version, TestContext.Current.CancellationToken);
        return System.Text.Json.Nodes.JsonNode.Parse(json)!;
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Default security scheme for [Authorize] without AuthenticationSchemes
    // ──────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// A Program.cs with two schemes, "Bearer" (AddJwtBearer) and "WebSession" (AddSecurityDefinition),
    /// and no global requirement — the default authentication scheme is configured elsewhere.
    /// </summary>
    private static TempDirectory TwoSchemeSource()
    {
        var tempDir = new TempDirectory();
        File.WriteAllText(
            Path.Combine(tempDir.Path, "Program.cs"),
            """
            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddAuthentication().AddJwtBearer(o => { });
            builder.Services.AddSwaggerGen(c =>
            {
                c.AddSecurityDefinition("WebSession", new OpenApiSecurityScheme
                {
                    Type = SecuritySchemeType.ApiKey,
                    In = ParameterLocation.Cookie,
                    Name = "session"
                });
            });
            builder.Build().Run();
            """);
        File.WriteAllText(
            Path.Combine(tempDir.Path, "Dummy.csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk.Web\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");
        return tempDir;
    }

    /// <summary>
    /// With <c>DefaultSecurityScheme = "WebSession"</c>, <c>[Authorize]</c> without schemes on the
    /// controller requires WebSession; <c>[AllowAnonymous]</c> keeps an empty list and
    /// <c>[Authorize(AuthenticationSchemes = "Bearer")]</c> keeps Bearer.
    /// </summary>
    [Theory]
    [InlineData(OpenApiSpecVersion.OpenApi3_0)]
    [InlineData(OpenApiSpecVersion.OpenApi3_1)]
    [InlineData(OpenApiSpecVersion.OpenApi3_2)]
    public async Task DefaultSecurityScheme_AuthorizeWithoutScheme_RequiresTheDefault(OpenApiSpecVersion version)
    {
        using var tempDir = TwoSchemeSource();
        var document = OpenApiDocumentBuilder.Build(new OpenApiDocumentOptions
        {
            AssemblyPath          = TestPaths.SampleApiDll,
            XmlPath               = TestPaths.SampleApiXml,
            SourceRoot            = tempDir.Path,
            OpenApiVersion        = version,
            DefaultSecurityScheme = "WebSession",
        });

        var json = await document.SerializeAsJsonAsync(version, TestContext.Current.CancellationToken);
        var paths = System.Text.Json.Nodes.JsonNode.Parse(json)!["paths"]!;

        string[] Schemes(string path) => paths[path]!["get"]!["security"]!.AsArray()
            .SelectMany(r => r!.AsObject().Select(kv => kv.Key)).ToArray();

        Schemes("/api/secure").Should().Equal(["WebSession"]);
        paths["/api/secure/public"]!["get"]!["security"]!.AsArray().Should().BeEmpty();
        Schemes("/api/secure/admin").Should().Equal(["Bearer"]);
    }

    /// <summary>
    /// <c>operation.security</c> reports <c>[Authorize]</c> without schemes when nothing names the scheme,
    /// and is satisfied once the default scheme does.
    /// </summary>
    [Fact]
    public void DefaultSecurityScheme_SatisfiesOperationSecurity()
    {
        using var tempDir = TwoSchemeSource();
        OpenApiDocumentOptions Options(string? scheme) => new()
        {
            AssemblyPath          = TestPaths.SampleApiDll,
            XmlPath               = TestPaths.SampleApiXml,
            SourceRoot            = tempDir.Path,
            DefaultSecurityScheme = scheme,
        };
        bool Reported(string? scheme)
        {
            OpenApiDocumentBuilder.BuildWithValidation(Options(scheme), new Core.Validation.ValidationContext(), out var result);
            return result.Violations.Any(v => v.RuleId == "operation.security" && v.JsonPointer == "#/paths/~1api~1secure/get");
        }

        Reported(null).Should().BeTrue(because: "no global requirement and no scheme on [Authorize]");
        Reported("WebSession").Should().BeFalse(because: "the default scheme gives the operation its requirement");
    }

    [Fact]
    public void DefaultSecurityScheme_NotDefined_IsAConfigurationError()
    {
        using var tempDir = TwoSchemeSource();
        var build = () => OpenApiDocumentBuilder.Build(new OpenApiDocumentOptions
        {
            AssemblyPath          = TestPaths.SampleApiDll,
            XmlPath               = TestPaths.SampleApiXml,
            SourceRoot            = tempDir.Path,
            DefaultSecurityScheme = "Cookie",
        });

        build.Should().Throw<OpenApiConfigurationException>()
            .Which.Message.Should().Contain("'Cookie'").And.Contain("'WebSession'");
    }

    /// <summary>
    /// A scheme declared in Program.cs whose definition is not static is omitted from the document;
    /// naming it as the default scheme says so instead of calling it undefined.
    /// </summary>
    [Fact]
    public void DefaultSecurityScheme_OmittedDefinition_SaysItWasOmitted()
    {
        using var tempDir = new TempDirectory();
        File.WriteAllText(
            Path.Combine(tempDir.Path, "Program.cs"),
            """
            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddSwaggerGen(c => c.AddSecurityDefinition("WebSession", scheme));
            builder.Build().Run();
            """);
        File.WriteAllText(
            Path.Combine(tempDir.Path, "Dummy.csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk.Web\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");

        var build = () => OpenApiDocumentBuilder.Build(new OpenApiDocumentOptions
        {
            AssemblyPath          = TestPaths.SampleApiDll,
            XmlPath               = TestPaths.SampleApiXml,
            SourceRoot            = tempDir.Path,
            DefaultSecurityScheme = "WebSession",
        });

        build.Should().Throw<OpenApiConfigurationException>()
            .Which.Message.Should().Contain("'WebSession'").And.Contain("omitted");
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Authentication scheme mapped to a security definition of another name
    // ──────────────────────────────────────────────────────────────────────────

    /// <summary>A Program.cs whose only security definition, "WebSession", is not named like the authentication scheme "Bearer".</summary>
    private static TempDirectory WebSessionOnlySource()
    {
        var tempDir = new TempDirectory();
        File.WriteAllText(
            Path.Combine(tempDir.Path, "Program.cs"),
            """
            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddSwaggerGen(c =>
            {
                c.AddSecurityDefinition("WebSession", new OpenApiSecurityScheme
                {
                    Type = SecuritySchemeType.ApiKey,
                    In = ParameterLocation.Cookie,
                    Name = "session"
                });
            });
            builder.Build().Run();
            """);
        File.WriteAllText(
            Path.Combine(tempDir.Path, "Dummy.csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk.Web\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");
        return tempDir;
    }

    /// <summary>
    /// <c>[Authorize(AuthenticationSchemes = "Bearer")]</c> with no definition named "Bearer": unmapped,
    /// the requirement is omitted with a warning that names <c>--security-scheme-map</c>; mapped
    /// <c>Bearer=WebSession</c>, the operation requires WebSession and nothing is omitted.
    /// </summary>
    [Theory]
    [InlineData(OpenApiSpecVersion.OpenApi3_0)]
    [InlineData(OpenApiSpecVersion.OpenApi3_1)]
    [InlineData(OpenApiSpecVersion.OpenApi3_2)]
    public async Task SecuritySchemeMap_NamesTheDefinitionOfTheAuthenticationScheme(OpenApiSpecVersion version)
    {
        using var tempDir = WebSessionOnlySource();
        async Task<(System.Text.Json.Nodes.JsonNode? Security, List<ExtractionDiagnostic> Diagnostics)> Admin(IReadOnlyDictionary<string, string>? map)
        {
            var diagnostics = new List<ExtractionDiagnostic>();
            var document = OpenApiDocumentBuilder.Build(new OpenApiDocumentOptions
            {
                AssemblyPath      = TestPaths.SampleApiDll,
                XmlPath           = TestPaths.SampleApiXml,
                SourceRoot        = tempDir.Path,
                OpenApiVersion    = version,
                SecuritySchemeMap = map,
                OnDiagnostic      = diagnostics.Add,
            });
            var json = await document.SerializeAsJsonAsync(version, TestContext.Current.CancellationToken);
            return (System.Text.Json.Nodes.JsonNode.Parse(json)!["paths"]!["/api/secure/admin"]!["get"]!["security"], diagnostics);
        }

        var (unmapped, unmappedDiagnostics) = await Admin(null);
        unmapped.Should().BeNull(because: "no definition is named Bearer");
        unmappedDiagnostics.Should().ContainSingle(d => d.Code == ExtractionDiagnosticCodes.SecurityRequirementUndeclaredScheme)
            .Which.Message.Should().Contain("--security-scheme-map");

        var (mapped, mappedDiagnostics) = await Admin(new Dictionary<string, string> { ["Bearer"] = "WebSession" });
        mapped!.AsArray().SelectMany(r => r!.AsObject().Select(kv => kv.Key)).Should().Equal(["WebSession"]);
        mappedDiagnostics.Should().NotContain(d => d.Code == ExtractionDiagnosticCodes.SecurityRequirementUndeclaredScheme);
    }

    [Fact]
    public void SecuritySchemeMap_ToAnUndefinedDefinition_IsAConfigurationError()
    {
        using var tempDir = WebSessionOnlySource();
        var build = () => OpenApiDocumentBuilder.Build(new OpenApiDocumentOptions
        {
            AssemblyPath      = TestPaths.SampleApiDll,
            XmlPath           = TestPaths.SampleApiXml,
            SourceRoot        = tempDir.Path,
            SecuritySchemeMap = new Dictionary<string, string> { ["Bearer"] = "Session" },
        });

        build.Should().Throw<OpenApiConfigurationException>()
            .Which.Message.Should().Contain("'Session'").And.Contain("'Bearer'").And.Contain("'WebSession'");
    }

    /// <summary>
    /// A map key that no <c>[Authorize]</c> names is reported (a misspelt scheme would otherwise leave its
    /// operations unmapped without a word); a key that is used is not.
    /// </summary>
    [Fact]
    public void SecuritySchemeMap_UnusedKey_IsReported()
    {
        using var tempDir = WebSessionOnlySource();
        var diagnostics = new List<ExtractionDiagnostic>();
        OpenApiDocumentBuilder.Build(new OpenApiDocumentOptions
        {
            AssemblyPath      = TestPaths.SampleApiDll,
            XmlPath           = TestPaths.SampleApiXml,
            SourceRoot        = tempDir.Path,
            SecuritySchemeMap = new Dictionary<string, string> { ["Bearer"] = "WebSession", ["Barer"] = "WebSession" },
            OnDiagnostic      = diagnostics.Add,
        });

        diagnostics.Where(d => d.Code == ExtractionDiagnosticCodes.SecuritySchemeMapUnused).Select(d => d.Subjects.Single())
            .Should().Equal(["Barer"]);
    }

    /// <summary>
    /// The default scheme may be given as an authentication scheme of the map: <c>[Authorize]</c> without
    /// schemes then requires the definition the map names for it.
    /// </summary>
    [Fact]
    public async Task DefaultSecurityScheme_ThroughTheMap_RequiresTheMappedDefinition()
    {
        using var tempDir = WebSessionOnlySource();
        var diagnostics = new List<ExtractionDiagnostic>();
        var document = OpenApiDocumentBuilder.Build(new OpenApiDocumentOptions
        {
            AssemblyPath          = TestPaths.SampleApiDll,
            XmlPath               = TestPaths.SampleApiXml,
            SourceRoot            = tempDir.Path,
            DefaultSecurityScheme = "app.cookie",
            SecuritySchemeMap     = new Dictionary<string, string> { ["app.cookie"] = "WebSession" },
            OnDiagnostic          = diagnostics.Add,
        });

        var json = await document.SerializeAsJsonAsync(OpenApiSpecVersion.OpenApi3_1, TestContext.Current.CancellationToken);
        var security = System.Text.Json.Nodes.JsonNode.Parse(json)!["paths"]!["/api/secure"]!["get"]!["security"]!;
        security.AsArray().SelectMany(r => r!.AsObject().Select(kv => kv.Key)).Should().Equal(["WebSession"]);
        diagnostics.Should().NotContain(d => d.Code == ExtractionDiagnosticCodes.SecuritySchemeMapUnused);
    }
}
