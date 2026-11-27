using AwesomeAssertions;
using DotNetOpenApiExtract.Core.Diagnostics;
using DotNetOpenApiExtract.Core.Tests.Harness;
using DotNetOpenApiExtract.Core.Tests.SourceAnalysis;
using Xunit;

namespace DotNetOpenApiExtract.Core.Tests.Security;

/// <summary>
/// The warnings of repeated scheme names through the build after the drafts of the security (US-6): each
/// repeated name is reported once, with its name as the subject.
/// </summary>
public class DuplicateSchemeDeliveryTests
{
    [Fact]
    public void ThreeAndTwoDefinitionsOfTwoNames_GiveOneWarningPerName()
    {
        using var directory = new TempDirectory();
        File.WriteAllText(Path.Combine(directory.Path, "Program.cs"), """
            builder.Services.AddSwaggerGen(c =>
            {
                c.AddSecurityDefinition("ApiKey", new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "X-1" });
                c.AddSecurityDefinition("ApiKey", new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "X-2" });
                c.AddSecurityDefinition("ApiKey", new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "X-3" });
                c.AddSecurityDefinition("Other", new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "X-4" });
                c.AddSecurityDefinition("Other", new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "X-5" });
            });
            """);

        var (_, diagnostics) = VersionedDocumentHarness.BuildCollecting(onDiagnostic => new OpenApiDocumentOptions
        {
            AssemblyPath = TestPaths.ModernApiDll,
            XmlPath      = TestPaths.ModernApiXml,
            SourceRoot   = directory.Path,
            OnDiagnostic = onDiagnostic,
        });

        diagnostics.Where(d => d.Code == ExtractionDiagnosticCodes.SecurityDuplicateScheme).Select(d => d.Subjects.Single())
            .Should().BeEquivalentTo(["ApiKey", "Other"]);
    }
}
