using Microsoft.OpenApi;

namespace InfoExtensionApi;

/// <summary>Swagger registration of the application.</summary>
public static class SwaggerExtensions
{
    /// <summary>Registers SwaggerGen with the document info.</summary>
    public static IServiceCollection AddInfoSwagger(this IServiceCollection services)
    {
        return services.AddSwaggerGen(c => c.SwaggerDoc("v1", new OpenApiInfo
        {
            Title = "Extension Info",
            Version = "1.0",
            License = new OpenApiLicense { Name = "Extension Info License", Url = new Uri("https://license.example.com/extension-info") },
        }));
    }
}
