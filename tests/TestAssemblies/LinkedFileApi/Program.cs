using LinkedFileApi;

var builder = WebApplication.CreateBuilder(args);
LinkedSwaggerSetup.AddLinkedSwagger(builder.Services);
LocalSwaggerSetup.AddLocalSwagger(builder.Services);

var app = builder.Build();
app.Run();
