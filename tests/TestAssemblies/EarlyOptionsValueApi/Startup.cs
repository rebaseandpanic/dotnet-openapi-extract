using Asp.Versioning.ApiExplorer;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace EarlyOptionsValueApi;

/// <summary>Startup that receives options from the hosting provider and reads them in ConfigureServices.</summary>
public sealed class Startup
{
    private readonly IOptions<SwaggerGenOptions> _swaggerOptions;
    private readonly IOptions<ApiExplorerOptions> _explorerOptions;

    /// <summary>Takes the options the host resolves from the registrations made so far.</summary>
    public Startup(IOptions<SwaggerGenOptions> swaggerOptions, IOptions<ApiExplorerOptions> explorerOptions)
    {
        _swaggerOptions = swaggerOptions;
        _explorerOptions = explorerOptions;
    }

    /// <summary>Reads the options values, then registers more configuration.</summary>
    public void ConfigureServices(IServiceCollection services)
    {
        _ = _swaggerOptions.Value;
        _ = _explorerOptions.Value;

        services.AddSwaggerGen(c =>
        {
            c.AddSecurityDefinition("V_AfterRead", new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.ApiKey,
                In = ParameterLocation.Header,
                Name = "X-V-AfterRead",
            });
        });
        services.Configure<ApiExplorerOptions>(o => o.SubstitutionFormat = "VV");
    }

    /// <summary>Maps the controllers.</summary>
    public void Configure(IApplicationBuilder app)
    {
        app.UseRouting();
        app.UseEndpoints(endpoints => endpoints.MapControllers());
    }
}
