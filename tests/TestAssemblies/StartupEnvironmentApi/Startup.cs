using System.Text.Json;
using Microsoft.OpenApi;

namespace StartupEnvironmentApi;

/// <summary>Startup with ConfigureServices and an environment method.</summary>
public sealed class Startup
{
    /// <summary>Registers controllers, JSON options and the Swagger document.</summary>
    public void ConfigureServices(IServiceCollection services)
    {
        services.AddControllers().AddJsonOptions(o =>
            o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower);

        services.AddSwaggerGen(c =>
        {
            c.SwaggerDoc("v1", new OpenApiInfo
            {
                Title = "Startup Environment",
                Version = "1.0",
                License = new OpenApiLicense { Name = "Startup Environment License", Url = new Uri("https://license.example.com/key") },
            });
            c.AddSecurityDefinition("Key", new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.ApiKey,
                In = ParameterLocation.Header,
                Name = "X-Key",
            });
            c.AddSecurityRequirement(document => new OpenApiSecurityRequirement
            {
                [new OpenApiSecuritySchemeReference("Key", document)] = [],
            });
        });
    }

    /// <summary>Used by the host instead of ConfigureServices in the Development environment.</summary>
    public void ConfigureDevelopmentServices(IServiceCollection services)
    {
        services.AddControllers();
        services.AddSwaggerGen(c => c.AddSecurityDefinition("DevKey", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-Dev-Key",
        }));
    }

    /// <summary>Maps the controllers.</summary>
    public void Configure(IApplicationBuilder app)
    {
        app.UseRouting();
        app.UseEndpoints(endpoints => endpoints.MapControllers());
    }
}
