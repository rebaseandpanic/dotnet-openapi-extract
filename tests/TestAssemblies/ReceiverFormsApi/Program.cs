using ReceiverFormsApi;

var builder = WebApplication.CreateBuilder(args);

// Unknown exact type: the factory chooses the class at run time.
UnknownSetupBase unknownSetup = SetupFactory.CreateUnknown(builder.Environment);
builder.Services.AddSwaggerGen(c => unknownSetup.Configure(c));

GroupSetupBase groupSetup = SetupFactory.CreateGroup(builder.Environment);
builder.Services.AddSwaggerGen(groupSetup.Configure);

// Known exact type: created in a straight line, or sealed.
var createdSetup = new CreatedSetup();
builder.Services.AddSwaggerGen(c => createdSetup.Configure(c));

SealedSetup sealedSetup = SetupFactory.CreateSealed();
builder.Services.AddSwaggerGen(c => sealedSetup.Configure(c));

SealedGroupSetup sealedGroupSetup = SetupFactory.CreateSealedGroup();
builder.Services.AddSwaggerGen(sealedGroupSetup.Configure);

// Static method group.
builder.Services.AddSwaggerGen(StaticSetup.Configure);

var app = builder.Build();
app.Run();
