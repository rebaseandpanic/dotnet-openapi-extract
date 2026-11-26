using Microsoft.OpenApi;

namespace LinkedFileApi;

/// <summary>Swagger helper in a file under the project root.</summary>
public static class LocalSwaggerSetup
{
    /// <summary>Registers SwaggerGen with L_Local.</summary>
    public static void AddLocalSwagger(IServiceCollection services)
    {
        services.AddSwaggerGen(c =>
        {
            c.AddSecurityDefinition("L_Local", new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.ApiKey,
                In = ParameterLocation.Header,
                Name = "X-L-Local",
            });
        });
    }
}
