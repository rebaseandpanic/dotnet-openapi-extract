using System.Text.Json;
using Microsoft.Extensions.Options;

namespace EarlyJsonValueApi;

/// <summary>Startup that receives the JSON options from the hosting provider and reads them in ConfigureServices.</summary>
public sealed class Startup
{
    private readonly IOptions<Microsoft.AspNetCore.Mvc.JsonOptions> _jsonOptions;

    /// <summary>Takes the JSON options the host resolves from the registrations made so far.</summary>
    public Startup(IOptions<Microsoft.AspNetCore.Mvc.JsonOptions> jsonOptions)
    {
        _jsonOptions = jsonOptions;
    }

    /// <summary>Reads the JSON options value, then registers another naming policy.</summary>
    public void ConfigureServices(IServiceCollection services)
    {
        _ = _jsonOptions.Value;

        services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.KebabCaseLower);
    }

    /// <summary>Maps the controllers.</summary>
    public void Configure(IApplicationBuilder app)
    {
        app.UseRouting();
        app.UseEndpoints(endpoints => endpoints.MapControllers());
    }
}
