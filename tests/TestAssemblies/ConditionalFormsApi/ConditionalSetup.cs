using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace ConditionalFormsApi;

/// <summary>Swagger helpers whose registrations follow a condition.</summary>
public static class ConditionalSetup
{
    /// <summary>Registers SwaggerGen after a conditional return.</summary>
    public static void AddAfterReturn(IServiceCollection services, bool skip)
    {
        if (skip)
        {
            return;
        }

        services.AddSwaggerGen(c =>
        {
            c.AddSecurityDefinition("C_AfterReturn", new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.ApiKey,
                In = ParameterLocation.Header,
                Name = "X-C-AfterReturn",
            });
        });
    }

    /// <summary>Registers SwaggerGen after a conditional throw.</summary>
    public static void AddAfterThrow(IServiceCollection services, bool fail)
    {
        if (fail)
        {
            throw new InvalidOperationException("Swagger is not available in this environment.");
        }

        services.AddSwaggerGen(c =>
        {
            c.AddSecurityDefinition("C_AfterThrow", new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.ApiKey,
                In = ParameterLocation.Header,
                Name = "X-C-AfterThrow",
            });
        });
    }

    /// <summary>Chosen for the Development environment.</summary>
    public static void ConfigureDevelopment(SwaggerGenOptions c)
    {
        c.AddSecurityDefinition("C_ConfigureDevelopment", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-C-ConfigureDevelopment",
        });
    }

    /// <summary>Chosen for every other environment.</summary>
    public static void ConfigureProduction(SwaggerGenOptions c)
    {
        c.AddSecurityDefinition("C_ConfigureProduction", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-C-ConfigureProduction",
        });
    }
}

/// <summary>Looks up a spare service collection; there is none.</summary>
public static class SpareServices
{
    /// <summary>Returns no collection.</summary>
    public static IServiceCollection? Find() => null;
}
