using System.Text.Json.Nodes;
using AwesomeAssertions;
using DotNetOpenApiExtract.Core.Diagnostics;
using DotNetOpenApiExtract.Core.Tests.Harness;
using Microsoft.OpenApi;
using Xunit;

namespace DotNetOpenApiExtract.Core.Tests.SourceAnalysis;

/// <summary>
/// The source compilation references the assemblies the application was built with: a constant of a
/// package in the entry point resolves to its value. JwtConstantEntryApi declares its scheme as
/// <c>AddSecurityDefinition(JwtBearerDefaults.AuthenticationScheme, …)</c>; the constant is <c>"Bearer"</c>.
/// </summary>
public sealed class CompilationReferencesTests
{
    [Fact]
    public void FrameworkConstantInTheEntryPoint_GivesTheSchemeName()
    {
        var (document, diagnostics) = VersionedDocumentHarness.BuildCollecting(onDiagnostic => new OpenApiDocumentOptions
        {
            AssemblyPath   = TestPaths.JwtConstantEntryApiDll,
            OpenApiVersion = OpenApiSpecVersion.OpenApi3_1,
            OnDiagnostic   = onDiagnostic,
        });
        var json = JsonNode.Parse(document.SerializeAsJsonAsync(OpenApiSpecVersion.OpenApi3_1, CancellationToken.None).GetAwaiter().GetResult())!;

        json["components"]?["securitySchemes"]?.AsObject().Select(p => p.Key).Should().Contain("Bearer");
        diagnostics.Should().NotContain(d => d.Code == ExtractionDiagnosticCodes.SecurityDefinitionNonLiteralName);
    }
}
