using Microsoft.OpenApi;

namespace LinkedFileApi;

// Compiled into LinkedFileApi with Compile Include; this folder is outside that project's root.

/// <summary>Swagger helper in a file outside the project root.</summary>
public static class LinkedSwaggerSetup
{
    /// <summary>Registers SwaggerGen with L_Linked.</summary>
    public static void AddLinkedSwagger(IServiceCollection services)
    {
        services.AddSwaggerGen(c =>
        {
            c.AddSecurityDefinition("L_Linked", new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.ApiKey,
                In = ParameterLocation.Header,
                Name = "X-L-Linked",
            });
        });
    }
}
