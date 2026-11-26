using InfoBuilderExtensionApi;

var builder = WebApplication.CreateBuilder(args);
builder.AddInfoSwagger();

var app = builder.Build();
app.Run();
