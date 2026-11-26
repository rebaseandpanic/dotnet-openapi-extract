using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;
using ReferencesFormsApi;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddControllers();

// Overloaded extension: the IServiceCollection overload is the one called.
builder.Services.AddApiSwagger();

// Extensions on OpenApiOptions.
builder.Services.AddOpenApi(o => o.ConfigureDocs());
builder.Services.AddOpenApi("tuned", o =>
{
    o.Tune();
    o.Shape();
});

// Receiver of unknown exact type.
SwaggerSetupBase setup = SwaggerSetupFactory.Create(builder.Environment);
builder.Services.AddSwaggerGen(c => setup.Configure(c));

var app = builder.Build();
app.MapControllers();
app.Run();

static void UncalledDocs(SwaggerGenOptions c)
{
    c.SwaggerDoc("uncalled", new OpenApiInfo { Title = "Uncalled", Version = "1.0" });
}
