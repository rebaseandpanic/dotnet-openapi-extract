using System.Text.Json;
using Microsoft.OpenApi;

namespace StartupMainApi;

/// <summary>Startup whose ConfigureServices holds the whole document configuration.</summary>
public sealed class Startup
{
    private readonly IConfiguration _configuration;
    private readonly IWebHostEnvironment _environment;

    /// <summary>Takes the configuration and the environment the host injects.</summary>
    public Startup(IConfiguration configuration, IWebHostEnvironment environment)
    {
        ProbeMarker.Touch("StartupConstructor");
        _configuration = configuration;
        _environment = environment;
    }

    /// <summary>Registers controllers, JSON options and the Swagger document.</summary>
    public void ConfigureServices(IServiceCollection services)
    {
        ProbeMarker.Touch("StartupConfigureServices");

        services.AddControllers().AddJsonOptions(o =>
            o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower);

        services.AddSwaggerGen(c =>
        {
            c.SwaggerDoc("v1", new OpenApiInfo
            {
                Title = "Startup Main",
                Version = "1.0",
                License = new OpenApiLicense { Name = "Startup Main License", Url = new Uri("https://license.example.com/startup-main") },
            });

            c.AddSecurityDefinition("F_StartupMain", new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.ApiKey,
                In = ParameterLocation.Header,
                Name = "X-Startup-Main",
            });
            c.AddSecurityRequirement(document => new OpenApiSecurityRequirement
            {
                [new OpenApiSecuritySchemeReference("F_StartupMain", document)] = [],
            });

            c.AddSecurityDefinition("FromConfiguration", new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.ApiKey,
                In = ParameterLocation.Header,
                Name = _configuration["Security:HeaderName"],
                Description = _environment.EnvironmentName,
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
