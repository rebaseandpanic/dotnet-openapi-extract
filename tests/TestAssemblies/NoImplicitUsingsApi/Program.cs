using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using NoImplicitUsingsApi;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddExplicitSwagger();

var app = builder.Build();
app.Run();
