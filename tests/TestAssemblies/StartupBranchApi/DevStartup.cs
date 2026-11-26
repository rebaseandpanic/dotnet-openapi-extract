using System.Text.Json;
using Microsoft.OpenApi;

namespace StartupBranchApi;

/// <summary>Startup of the Development environment.</summary>
public sealed class DevStartup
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
                Title = "Dev Startup",
                Version = "1.0",
                License = new OpenApiLicense { Name = "Dev Startup License", Url = new Uri("https://license.example.com/devstartupkey") },
            });
            c.AddSecurityDefinition("DevStartupKey", new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.ApiKey,
                In = ParameterLocation.Header,
                Name = "X-Dev-Startup",
            });
            c.AddSecurityRequirement(document => new OpenApiSecurityRequirement
            {
                [new OpenApiSecuritySchemeReference("DevStartupKey", document)] = [],
            });
        });
    }

    /// <summary>Maps the controllers.</summary>
    public void Configure(IApplicationBuilder app)
    {
        app.UseRouting();
        app.UseEndpoints(endpoints => endpoints.MapControllers());
    }
}
