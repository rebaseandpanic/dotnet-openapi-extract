using InfoExtensionApi;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddInfoSwagger();

var app = builder.Build();
app.Run();
