using Asp.Versioning.ApiExplorer;
using ApiExplorerFormsApi;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddControllers();
builder.Services.AddApiVersioning().AddMvc().AddApiExplorer();
builder.Services.ConfigureOptions<SubstitutionOptions>();
builder.Services.PostConfigure<ApiExplorerOptions>(o => o.SubstitutionFormat = "VVV");
builder.Services.AddSwaggerGen();

var app = builder.Build();
app.MapControllers();
app.Run();
