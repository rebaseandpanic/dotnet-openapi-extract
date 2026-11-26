using InfoHelperLambdaApi;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSwaggerGen(o => SwaggerSetup.Configure(o));

var app = builder.Build();
app.Run();
