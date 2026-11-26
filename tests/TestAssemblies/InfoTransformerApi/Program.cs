using InfoTransformerApi;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddOpenApi(o => OpenApiSetup.Configure(o));

var app = builder.Build();
app.Run();
