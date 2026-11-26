using Microsoft.Extensions.Options;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace RegistrationScopeApi;

/// <summary>Put in by Replace.</summary>
public sealed class ReplacingSwaggerOptions : IConfigureOptions<SwaggerGenOptions>
{
    /// <inheritdoc />
    public void Configure(SwaggerGenOptions c)
    {
        c.AddSecurityDefinition("S_Replacing", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-S-Replacing",
        });
    }
}

/// <summary>Put in by TryAddEnumerable.</summary>
public sealed class TryAddedSwaggerOptions : IConfigureOptions<SwaggerGenOptions>
{
    /// <inheritdoc />
    public void Configure(SwaggerGenOptions c)
    {
        c.AddSecurityDefinition("S_TryAdded", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-S-TryAdded",
        });
    }
}

/// <summary>Hands out the host's service collection through a method call.</summary>
public static class ServiceCollectionSource
{
    /// <summary>Returns the services of <paramref name="builder"/>.</summary>
    public static IServiceCollection Get(WebApplicationBuilder builder) => builder.Services;
}
