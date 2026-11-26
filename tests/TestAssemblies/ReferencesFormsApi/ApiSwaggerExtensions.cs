using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.OpenApi;

namespace ReferencesFormsApi;

/// <summary>Two overloads of the Swagger registration.</summary>
public static class ApiSwaggerExtensions
{
    /// <summary>Registers SwaggerGen on the services: the JWT scheme and A_ServiceCollection.</summary>
    public static IServiceCollection AddApiSwagger(this IServiceCollection services)
    {
        return services.AddSwaggerGen(c =>
        {
            c.AddSecurityDefinition(JwtBearerDefaults.AuthenticationScheme, new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.Http,
                Scheme = "bearer",
                BearerFormat = "JWT",
            });
            c.AddSecurityDefinition("A_ServiceCollection", new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.ApiKey,
                In = ParameterLocation.Header,
                Name = "X-A-ServiceCollection",
            });
        });
    }

    /// <summary>Registers SwaggerGen on the MVC builder's services with A_MvcBuilder; not called.</summary>
    public static IMvcBuilder AddApiSwagger(this IMvcBuilder builder)
    {
        builder.Services.AddSwaggerGen(c =>
        {
            c.AddSecurityDefinition("A_MvcBuilder", new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.ApiKey,
                In = ParameterLocation.Header,
                Name = "X-A-MvcBuilder",
            });
        });
        return builder;
    }
}
