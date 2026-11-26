using InfoMethodGroupApi;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSwaggerGen(SwaggerSetup.Configure);

var app = builder.Build();
app.Run();
