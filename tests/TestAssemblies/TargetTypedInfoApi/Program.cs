using TargetTypedInfoApi;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddTargetTypedSwagger();

var app = builder.Build();
app.Run();
