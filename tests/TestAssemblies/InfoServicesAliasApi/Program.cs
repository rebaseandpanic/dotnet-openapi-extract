using Microsoft.OpenApi;

var builder = WebApplication.CreateBuilder(args);
var services = builder.Services;
services.AddSwaggerGen(c => c.SwaggerDoc("v1", new OpenApiInfo
{
    Title = "Services Alias Info",
    Version = "1.0",
    License = new OpenApiLicense { Name = "Services Alias Info License", Url = new Uri("https://license.example.com/services-alias-info") },
}));

var app = builder.Build();
app.Run();
