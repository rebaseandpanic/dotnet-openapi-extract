using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;
using ReferencesFormsApi;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddControllers();

// The first declared document: AddOpenApi with the info set by ConfigureDocs.
builder.Services.AddOpenApi(o => o.ConfigureDocs());

// Overloaded extension: the IServiceCollection overload is the one called.
builder.Services.AddApiSwagger();

// Extensions on OpenApiOptions declared twice.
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
