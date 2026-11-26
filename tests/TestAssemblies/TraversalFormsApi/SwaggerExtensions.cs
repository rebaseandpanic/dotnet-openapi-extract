using Microsoft.OpenApi;

namespace TraversalFormsApi;

/// <summary>Swagger registration extensions of the application.</summary>
public static class SwaggerExtensions
{
    /// <summary>Registers SwaggerGen with the scheme of the extension form.</summary>
    public static IServiceCollection AddExtensionSwagger(this IServiceCollection services)
    {
        return services.AddSwaggerGen(c =>
        {
            c.AddSecurityDefinition("F_Extension", new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.ApiKey,
                In = ParameterLocation.Header,
                Name = "X-F-Extension",
            });
            c.AddSecurityRequirement(document => new OpenApiSecurityRequirement
            {
                [new OpenApiSecuritySchemeReference("F_Extension", document)] = [],
            });
        });
    }

    /// <summary>Registers SwaggerGen on the builder's services.</summary>
    public static WebApplicationBuilder AddBuilderSwagger(this WebApplicationBuilder builder)
    {
        builder.Services.AddSwaggerGen(c =>
        {
            c.AddSecurityDefinition("F_BuilderExtension", new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.ApiKey,
                In = ParameterLocation.Header,
                Name = "X-F-BuilderExtension",
            });
            c.AddSecurityRequirement(document => new OpenApiSecurityRequirement
            {
                [new OpenApiSecuritySchemeReference("F_BuilderExtension", document)] = [],
            });
        });
        return builder;
    }
}
