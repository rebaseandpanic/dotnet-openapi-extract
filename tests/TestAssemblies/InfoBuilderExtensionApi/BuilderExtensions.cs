using Microsoft.OpenApi;

namespace InfoBuilderExtensionApi;

/// <summary>Host builder extensions of the application.</summary>
public static class BuilderExtensions
{
    /// <summary>Registers SwaggerGen with the document info on the builder's services.</summary>
    public static WebApplicationBuilder AddInfoSwagger(this WebApplicationBuilder builder)
    {
        builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", new OpenApiInfo
        {
            Title = "Builder Extension Info",
            Version = "1.0",
            License = new OpenApiLicense { Name = "Builder Extension Info License", Url = new Uri("https://license.example.com/builder-extension-info") },
        }));
        return builder;
    }
}
