using InfoConfigureOptionsApi;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSwaggerGen();
builder.Services.ConfigureOptions<ConfigureSwagger>();

var app = builder.Build();
app.Run();
