using System.Text.Json;
using Microsoft.OpenApi;

namespace StartupBranchApi;

/// <summary>Startup of every other environment.</summary>
public sealed class ProdStartup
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
                Title = "Prod Startup",
                Version = "1.0",
                License = new OpenApiLicense { Name = "Prod Startup License", Url = new Uri("https://license.example.com/prodstartupkey") },
            });
            c.AddSecurityDefinition("ProdStartupKey", new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.ApiKey,
                In = ParameterLocation.Header,
                Name = "X-Prod-Startup",
            });
            c.AddSecurityRequirement(document => new OpenApiSecurityRequirement
            {
                [new OpenApiSecuritySchemeReference("ProdStartupKey", document)] = [],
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
