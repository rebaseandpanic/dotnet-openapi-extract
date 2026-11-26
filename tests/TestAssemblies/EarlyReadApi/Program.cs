using System.Text.Json;
using Asp.Versioning.ApiExplorer;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower);
builder.Services.AddApiVersioning().AddMvc().AddApiExplorer(o => o.SubstituteApiVersionInUrl = true);

builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new OpenApiInfo { Title = "Early Read", Version = "1.0" });
    c.AddSecurityDefinition("E_BeforeRead", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.ApiKey,
        In = ParameterLocation.Header,
        Name = "X-E-BeforeRead",
    });
});

using (var provider = builder.Services.BuildServiceProvider())
{
    _ = provider.GetRequiredService<IOptions<SwaggerGenOptions>>().Value;
    _ = provider.GetRequiredService<IOptions<ApiExplorerOptions>>().Value;
}

builder.Services.AddSwaggerGen(c =>
{
    c.AddSecurityDefinition("E_AfterRead", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.ApiKey,
        In = ParameterLocation.Header,
        Name = "X-E-AfterRead",
    });
});
builder.Services.Configure<ApiExplorerOptions>(o => o.SubstitutionFormat = "VV");

var app = builder.Build();
app.MapControllers();
app.Run();
