using Microsoft.Extensions.Options;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace InfoConfigureOptionsApi;

/// <summary>Options class that declares the document.</summary>
public sealed class ConfigureSwagger : IConfigureOptions<SwaggerGenOptions>
{
    /// <inheritdoc />
    public void Configure(SwaggerGenOptions options)
    {
        options.SwaggerDoc("v1", new OpenApiInfo
        {
            Title = "Configure Options Info",
            Version = "1.0",
            License = new OpenApiLicense { Name = "Configure Options Info License", Url = new Uri("https://license.example.com/configure-options-info") },
        });
    }
}
