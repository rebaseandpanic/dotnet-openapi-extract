using InfoInstanceMethodApi;

var builder = WebApplication.CreateBuilder(args);
var setup = new SwaggerSetup();
builder.Services.AddSwaggerGen(c => setup.Configure(c));

var app = builder.Build();
app.Run();
