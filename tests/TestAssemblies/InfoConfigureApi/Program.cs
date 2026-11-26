using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSwaggerGen();
builder.Services.Configure<SwaggerGenOptions>(c => c.SwaggerDoc("v1", new OpenApiInfo
{
    Title = "Configure Info",
    Version = "1.0",
    License = new OpenApiLicense { Name = "Configure Info License", Url = new Uri("https://license.example.com/configure-info") },
}));

var app = builder.Build();
app.Run();
