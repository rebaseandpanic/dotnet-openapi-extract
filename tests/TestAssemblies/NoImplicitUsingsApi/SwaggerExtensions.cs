using System;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.OpenApi;

namespace NoImplicitUsingsApi;

/// <summary>Swagger registration of the application.</summary>
public static class SwaggerExtensions
{
    /// <summary>Registers SwaggerGen with the document info and N_Explicit.</summary>
    public static IServiceCollection AddExplicitSwagger(this IServiceCollection services)
    {
        return services.AddSwaggerGen(c =>
        {
            c.SwaggerDoc("v1", new OpenApiInfo
            {
                Title = "No Implicit Usings",
                Version = "1.0",
                License = new OpenApiLicense { Name = "No Implicit Usings License", Url = new Uri("https://license.example.com/no-implicit-usings") },
            });
            c.AddSecurityDefinition("N_Explicit", new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.ApiKey,
                In = ParameterLocation.Header,
                Name = "X-N-Explicit",
            });
        });
    }
}
