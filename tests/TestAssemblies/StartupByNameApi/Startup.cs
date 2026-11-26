using System.Text.Json;
using Microsoft.OpenApi;

namespace StartupByNameApi;

/// <summary>Startup found by the host through the assembly name.</summary>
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
                Title = "Startup By Name",
                Version = "1.0",
                License = new OpenApiLicense { Name = "Startup By Name License", Url = new Uri("https://license.example.com/bynamekey") },
            });
            c.AddSecurityDefinition("ByNameKey", new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.ApiKey,
                In = ParameterLocation.Header,
                Name = "X-By-Name",
            });
            c.AddSecurityRequirement(document => new OpenApiSecurityRequirement
            {
                [new OpenApiSecuritySchemeReference("ByNameKey", document)] = [],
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
