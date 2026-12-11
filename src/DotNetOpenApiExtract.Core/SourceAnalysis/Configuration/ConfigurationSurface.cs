using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DotNetOpenApiExtract.Core.SourceAnalysis.Configuration;

/// <summary>The part of the document a configuration action sets: the <c>Feature</c> of its warnings.</summary>
internal enum ConfigurationArea
{
    /// <summary>info, license, externalDocs: <c>SwaggerDoc</c>, <c>AddOpenApi</c>, the built-in transformer.</summary>
    Info,

    /// <summary>Security schemes and requirements: <c>AddSecurityDefinition</c>, <c>AddSecurityRequirement</c>, <c>AddJwtBearer</c>.</summary>
    Security,

    /// <summary>The JSON options of controllers and minimal APIs.</summary>
    Json,

    /// <summary>The <c>Asp.Versioning</c> API explorer options, which shape the paths.</summary>
    Paths,
}

/// <summary>An options type the configuration of the document is read from.</summary>
internal enum OptionsKind
{
    /// <summary>Swashbuckle <c>SwaggerGenOptions</c>: info and security.</summary>
    SwaggerGen,

    /// <summary>Microsoft.AspNetCore.OpenApi <c>OpenApiOptions</c>: only as the delegate parameter of <c>AddOpenApi</c>.</summary>
    OpenApi,

    /// <summary><c>Microsoft.AspNetCore.Mvc.JsonOptions</c>: the controllers' JSON.</summary>
    MvcJson,

    /// <summary><c>Microsoft.AspNetCore.Http.Json.JsonOptions</c>: the minimal APIs' JSON.</summary>
    HttpJson,

    /// <summary>A <c>JsonOptions</c> whose type does not bind: which of the two is unknown.</summary>
    JsonUnknownContext,

    /// <summary><c>Asp.Versioning.ApiExplorer.ApiExplorerOptions</c>.</summary>
    ApiExplorer,
}

/// <summary>When a registration of options runs relative to the others of the same options (Microsoft.Extensions.Options).</summary>
internal enum OptionsPhase
{
    /// <summary><c>Configure</c>, a registration delegate, <c>IConfigureOptions&lt;T&gt;</c>: in execution order.</summary>
    Configure,

    /// <summary><c>PostConfigure</c>, <c>IPostConfigureOptions&lt;T&gt;</c>: after every <see cref="Configure"/> of the same options.</summary>
    PostConfigure,
}

/// <summary>What a receiver of a configuration call is, as the walk traces it or as its type binds.</summary>
internal enum ReceiverKind
{
    /// <summary>An <c>IServiceCollection</c>.</summary>
    Services,

    /// <summary><c>WebApplicationBuilder</c> / <c>HostApplicationBuilder</c>: has <c>Services</c>, <c>Host</c>, <c>WebHost</c>.</summary>
    ApplicationBuilder,

    /// <summary><c>IHostBuilder</c> (also <c>builder.Host</c>).</summary>
    HostBuilder,

    /// <summary><c>IWebHostBuilder</c> (also <c>builder.WebHost</c>, the parameter of <c>ConfigureWebHostDefaults</c>).</summary>
    WebHostBuilder,

    /// <summary><c>IMvcBuilder</c> / <c>IMvcCoreBuilder</c>.</summary>
    MvcBuilder,

    /// <summary><c>AuthenticationBuilder</c>.</summary>
    AuthenticationBuilder,

    /// <summary>The <c>Asp.Versioning</c> builder (<c>IApiVersioningBuilder</c>).</summary>
    ApiVersioningBuilder,

    /// <summary><c>OptionsBuilder&lt;T&gt;</c>.</summary>
    OptionsBuilder,

    /// <summary>An options object of one of the <see cref="OptionsKind"/> types.</summary>
    Options,

    /// <summary>An <c>IServiceProvider</c> built from the configuration.</summary>
    ServiceProvider,
}

/// <summary>What a recognized call of the configuration surface does.</summary>
internal enum SurfaceKind
{
    /// <summary>A configuration call of the list: <c>SwaggerDoc</c>, <c>AddSecurityDefinition</c>, <c>AddSecurityRequirement</c>, <c>AddJwtBearer</c>.</summary>
    ConfigurationCall,

    /// <summary>
    /// A known registration whose delegate the host runs (ПР-4): <c>AddSwaggerGen</c>, <c>AddOpenApi</c>,
    /// <c>AddJsonOptions</c>, <c>ConfigureHttpJsonOptions</c>, <c>AddApiExplorer</c>,
    /// <c>Configure&lt;T&gt;</c> / <c>PostConfigure&lt;T&gt;</c> / <c>ConfigureAll&lt;T&gt;</c> /
    /// <c>PostConfigureAll&lt;T&gt;</c>, <c>OptionsBuilder&lt;T&gt;.Configure</c> / <c>.PostConfigure</c>.
    /// </summary>
    Registration,

    /// <summary>A registration of the host builder whose delegate the host runs: <c>ConfigureWebHostDefaults</c>, <c>ConfigureWebHost</c>, <c>ConfigureServices</c>.</summary>
    HostRegistration,

    /// <summary><c>UseStartup&lt;T&gt;()</c>, <c>UseStartup(typeof(T))</c>, <c>UseStartup(assemblyName)</c>.</summary>
    Startup,

    /// <summary>
    /// A registration of an options class: <c>ConfigureOptions&lt;T&gt;()</c>,
    /// <c>AddTransient|AddSingleton|AddScoped&lt;IConfigureOptions&lt;X&gt;, T&gt;()</c>.
    /// </summary>
    OptionsClassRegistration,

    /// <summary>The same as <see cref="OptionsClassRegistration"/> with <c>TryAdd…</c>: applied only when nothing is registered, which is not known.</summary>
    TryAddRegistration,

    /// <summary><c>RemoveAll&lt;T&gt;()</c> / <c>Replace(…)</c> of a service of an options type.</summary>
    Removal,

    /// <summary>Binding of options to a configuration section: <c>Bind</c>, <c>BindConfiguration</c>, <c>Configure&lt;T&gt;(section)</c>.</summary>
    SectionBinding,

    /// <summary>A filter or a transformer: <c>OperationFilter&lt;T&gt;</c>, <c>AddDocumentTransformer</c> and the like.</summary>
    FilterOrTransformer,

    /// <summary>An intermediate builder that carries the ownership of the host collection: <c>AddControllers</c>, <c>AddAuthentication</c>, <c>AddApiVersioning</c>, <c>AddOptions&lt;T&gt;</c>.</summary>
    Builder,

    /// <summary><c>BuildServiceProvider()</c> on a service collection before the end of the configuration.</summary>
    ServiceProviderBuild,
}

/// <summary>One entry of the surface table: a name on a receiver kind.</summary>
/// <param name="Name">The simple method name.</param>
/// <param name="Receiver">The receiver it is recognized on.</param>
/// <param name="Kind">What the call does.</param>
/// <param name="Area">The area of a configuration call; <see langword="null"/> for the other kinds.</param>
/// <param name="Result">The receiver kind of the call's result, for a builder or a call that returns its receiver.</param>
/// <param name="Phase">The phase of a registration.</param>
/// <param name="AllNames">The registration applies to every name of the options (<c>…All</c>).</param>
/// <param name="ImpliedOptions">The options type a registration names by itself (<c>AddSwaggerGen</c> → <c>SwaggerGenOptions</c>).</param>
internal sealed record SurfaceEntry(
    string Name,
    ReceiverKind Receiver,
    SurfaceKind Kind,
    ConfigurationArea? Area = null,
    ReceiverKind? Result = null,
    OptionsPhase Phase = OptionsPhase.Configure,
    bool AllNames = false,
    OptionsKind? ImpliedOptions = null);

/// <summary>A call recognized on the configuration surface.</summary>
/// <param name="Entry">The table entry.</param>
/// <param name="Options">
/// The options type the call configures: the implied one of <see cref="SurfaceEntry.ImpliedOptions"/>, or
/// the one its type argument names; <see langword="null"/> when there is none or it is not readable.
/// </param>
/// <param name="Deferred">
/// A deferred node of the list (US-8): <c>…&lt;OpenApiOptions&gt;</c>, a class
/// <c>IConfigureOptions</c> / <c>IPostConfigureOptions&lt;OpenApiOptions&gt;</c>,
/// <c>IConfigureNamedOptions&lt;T&gt;</c>. It is a configuration node, but it gives no action.
/// </param>
/// <param name="BySymbol">The call is recognized by its bound symbol, not by its name on a traced receiver.</param>
internal sealed record SurfaceCall(SurfaceEntry Entry, OptionsKind? Options, bool Deferred, bool BySymbol)
{
    /// <summary>The simple method name.</summary>
    public string Name => Entry.Name;

    /// <summary>What the call does.</summary>
    public SurfaceKind Kind => Entry.Kind;
}

/// <summary>
/// The one definition of the configuration surface: which calls are configuration nodes (the list of
/// US-8), which registrations the host runs the delegate of (ПР-4), the options classes and their
/// registrations, removal and <c>TryAdd…</c>, binding to a configuration section, filters and
/// transformers, the intermediate builders that carry the ownership of the host collection, and the
/// readable options types with their areas. Every reader of the configuration takes these from here.
/// </summary>
/// <remarks>
/// A call is recognized in one of two ways. When the call binds to a method of another assembly, its
/// symbol decides: the name and the type of its receiver (the <c>this</c> parameter of an extension, the
/// containing type of an instance method). A call that binds to a method of the project is never a
/// call of the surface, whatever its name. When the call does not bind, its name is recognized only on a
/// receiver the walk traced syntactically (ПР-8): a chain from <c>builder.Services</c>, the parameter of
/// <c>ConfigureServices</c>, the parameter of a delegate of a registration recognized the same way. A
/// call of the same name on another object is not read.
/// </remarks>
internal static class ConfigurationSurface
{
    /// <summary>
    /// The configuration calls and registrations of the list of US-8, by simple name. The classes of
    /// options (<see cref="OptionsClassInterfaces"/>) complete the list.
    /// </summary>
    public static readonly IReadOnlyList<string> ListedCalls =
    [
        "SwaggerDoc", "AddOpenApi", "AddSecurityDefinition", "AddSecurityRequirement", "AddJwtBearer",
        "AddSwaggerGen", "AddJsonOptions", "ConfigureHttpJsonOptions", "AddApiExplorer",
        "Configure", "PostConfigure", "ConfigureAll", "PostConfigureAll",
    ];

    /// <summary>
    /// The registrations of the list that are configuration nodes only with a delegate (US-8):
    /// <c>AddSwaggerGen()</c> and <c>AddApiExplorer()</c> without one configure nothing.
    /// </summary>
    public static readonly IReadOnlySet<string> ListedOnlyWithDelegate =
        new HashSet<string>(StringComparer.Ordinal) { "AddSwaggerGen", "AddApiExplorer" };

    /// <summary>The interfaces of options classes, with the phase their method runs in.</summary>
    public static readonly IReadOnlyDictionary<string, (string Method, OptionsPhase Phase, bool Deferred)> OptionsClassInterfaces =
        new Dictionary<string, (string, OptionsPhase, bool)>(StringComparer.Ordinal)
        {
            ["IConfigureOptions"]      = ("Configure", OptionsPhase.Configure, false),
            ["IPostConfigureOptions"]  = ("PostConfigure", OptionsPhase.PostConfigure, false),
            ["IConfigureNamedOptions"] = ("Configure", OptionsPhase.Configure, true),
        };

    /// <summary>The interfaces that read options during configuration (ПР-7), with the member that reads the value.</summary>
    public static readonly IReadOnlyDictionary<string, string> OptionsAccessors =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["IOptions"]         = "Value",
            ["IOptionsSnapshot"] = "Value",
            ["IOptionsMonitor"]  = "CurrentValue",
        };

    /// <summary>The service-provider methods that resolve a service, read with the type argument.</summary>
    public static readonly IReadOnlySet<string> ServiceResolutions =
        new HashSet<string>(StringComparer.Ordinal) { "GetRequiredService", "GetService" };

    /// <summary>The areas the actions of an options type can set.</summary>
    public static IReadOnlyList<ConfigurationArea> AreasOf(OptionsKind kind) => kind switch
    {
        OptionsKind.SwaggerGen  => [ConfigurationArea.Info, ConfigurationArea.Security],
        OptionsKind.OpenApi     => [ConfigurationArea.Info],
        OptionsKind.ApiExplorer => [ConfigurationArea.Paths],
        _                       => [ConfigurationArea.Json],
    };

    /// <summary>
    /// Whether the options of <paramref name="kind"/> are filtered by the options name (ПР-5): JSON and
    /// <c>ApiExplorerOptions</c> are read from the instance of the default name; the documents of
    /// <c>AddOpenApi</c> and the schemes of <c>AddJwtBearer</c> are keyed by their own names instead.
    /// </summary>
    public static bool IsNameFiltered(OptionsKind kind) =>
        kind is OptionsKind.MvcJson or OptionsKind.HttpJson or OptionsKind.JsonUnknownContext or OptionsKind.ApiExplorer;

    /// <summary>The options type name of the <c>SubstituteApiVersionInUrl</c> / <c>SubstitutionFormat</c> settings.</summary>
    public const string ApiExplorerOptionsName = "ApiExplorerOptions";

    /// <summary>The <c>ApiExplorerOptions</c> fields the document reads.</summary>
    public static readonly IReadOnlySet<string> ApiExplorerFields =
        new HashSet<string>(StringComparer.Ordinal) { "SubstituteApiVersionInUrl", "SubstitutionFormat" };

    /// <summary>The members of the JSON options that hold the serializer options.</summary>
    public static readonly IReadOnlySet<string> JsonSerializerMembers =
        new HashSet<string>(StringComparer.Ordinal) { "JsonSerializerOptions", "SerializerOptions" };

    /// <summary>
    /// The methods of the framework on a service collection that return that same collection, through
    /// which a chain keeps the origin of its receiver. The result of any other method of another assembly
    /// is a collection of untracked origin (ПР-5).
    /// </summary>
    public static readonly IReadOnlySet<string> SameCollectionReturns = new HashSet<string>(StringComparer.Ordinal)
    {
        "AddEndpointsApiExplorer", "AddRouting", "AddHttpContextAccessor", "AddLogging", "AddProblemDetails",
        "AddCors", "AddAuthorization", "AddMemoryCache", "AddDistributedMemoryCache", "AddResponseCompression",
        "AddResponseCaching", "AddOutputCache", "AddRateLimiter", "AddRequestTimeouts", "AddAntiforgery",
        "AddHsts", "AddHttpsRedirection", "AddHostedService", "AddHttpClient", "AddSingleton", "AddScoped",
        "AddTransient", "AddKeyedSingleton", "AddKeyedScoped", "AddKeyedTransient",
    };

    /// <summary>The members of an application builder that give a builder or the host collection.</summary>
    public static readonly IReadOnlyDictionary<string, ReceiverKind> ApplicationBuilderMembers =
        new Dictionary<string, ReceiverKind>(StringComparer.Ordinal)
        {
            ["Services"] = ReceiverKind.Services,
            ["Host"]     = ReceiverKind.HostBuilder,
            ["WebHost"]  = ReceiverKind.WebHostBuilder,
        };

    /// <summary>The static factories of host builders, as <c>Type.Method</c>.</summary>
    public static readonly IReadOnlyDictionary<string, ReceiverKind> BuilderFactories =
        new Dictionary<string, ReceiverKind>(StringComparer.Ordinal)
        {
            ["WebApplication.CreateBuilder"]      = ReceiverKind.ApplicationBuilder,
            ["WebApplication.CreateSlimBuilder"]  = ReceiverKind.ApplicationBuilder,
            ["WebApplication.CreateEmptyBuilder"] = ReceiverKind.ApplicationBuilder,
            ["Host.CreateApplicationBuilder"]     = ReceiverKind.ApplicationBuilder,
            ["Host.CreateEmptyApplicationBuilder"] = ReceiverKind.ApplicationBuilder,
            ["Host.CreateDefaultBuilder"]         = ReceiverKind.HostBuilder,
            ["WebHost.CreateDefaultBuilder"]      = ReceiverKind.WebHostBuilder,
        };

    /// <summary>
    /// The conventional name of the application builder of a Program.cs: without a symbol, <c>builder</c>
    /// that is not declared in the source (a Program.cs given without its own declaration) is read as one.
    /// </summary>
    public const string ConventionalBuilderName = "builder";

    /// <summary>The name of the method that ends the configuration of a host builder.</summary>
    public const string BuildMethodName = "Build";

    private static readonly SurfaceEntry[] Entries =
    [
        // Configuration calls on the options of SwaggerGen.
        new("SwaggerDoc", ReceiverKind.Options, SurfaceKind.ConfigurationCall, ConfigurationArea.Info),
        new("AddSecurityDefinition", ReceiverKind.Options, SurfaceKind.ConfigurationCall, ConfigurationArea.Security),
        new("AddSecurityRequirement", ReceiverKind.Options, SurfaceKind.ConfigurationCall, ConfigurationArea.Security),
        new("OperationFilter", ReceiverKind.Options, SurfaceKind.FilterOrTransformer),
        new("DocumentFilter", ReceiverKind.Options, SurfaceKind.FilterOrTransformer),
        new("SchemaFilter", ReceiverKind.Options, SurfaceKind.FilterOrTransformer),
        new("ParameterFilter", ReceiverKind.Options, SurfaceKind.FilterOrTransformer),
        new("RequestBodyFilter", ReceiverKind.Options, SurfaceKind.FilterOrTransformer),
        new("AddOperationFilterInstance", ReceiverKind.Options, SurfaceKind.FilterOrTransformer),
        new("AddDocumentFilterInstance", ReceiverKind.Options, SurfaceKind.FilterOrTransformer),
        // Transformers on the options of AddOpenApi.
        new("AddDocumentTransformer", ReceiverKind.Options, SurfaceKind.FilterOrTransformer, ImpliedOptions: OptionsKind.OpenApi),
        new("AddOperationTransformer", ReceiverKind.Options, SurfaceKind.FilterOrTransformer, ImpliedOptions: OptionsKind.OpenApi),
        new("AddSchemaTransformer", ReceiverKind.Options, SurfaceKind.FilterOrTransformer, ImpliedOptions: OptionsKind.OpenApi),

        // Registrations on the host collection.
        new("AddSwaggerGen", ReceiverKind.Services, SurfaceKind.Registration, Result: ReceiverKind.Services, ImpliedOptions: OptionsKind.SwaggerGen),
        new("AddOpenApi", ReceiverKind.Services, SurfaceKind.Registration, ConfigurationArea.Info, Result: ReceiverKind.Services, ImpliedOptions: OptionsKind.OpenApi),
        new("ConfigureHttpJsonOptions", ReceiverKind.Services, SurfaceKind.Registration, Result: ReceiverKind.Services, ImpliedOptions: OptionsKind.HttpJson),
        new("Configure", ReceiverKind.Services, SurfaceKind.Registration, Result: ReceiverKind.Services),
        new("PostConfigure", ReceiverKind.Services, SurfaceKind.Registration, Result: ReceiverKind.Services, Phase: OptionsPhase.PostConfigure),
        new("ConfigureAll", ReceiverKind.Services, SurfaceKind.Registration, Result: ReceiverKind.Services, AllNames: true),
        new("PostConfigureAll", ReceiverKind.Services, SurfaceKind.Registration, Result: ReceiverKind.Services, Phase: OptionsPhase.PostConfigure, AllNames: true),
        new("ConfigureOptions", ReceiverKind.Services, SurfaceKind.OptionsClassRegistration, Result: ReceiverKind.Services),
        new("AddTransient", ReceiverKind.Services, SurfaceKind.OptionsClassRegistration, Result: ReceiverKind.Services),
        new("AddSingleton", ReceiverKind.Services, SurfaceKind.OptionsClassRegistration, Result: ReceiverKind.Services),
        new("AddScoped", ReceiverKind.Services, SurfaceKind.OptionsClassRegistration, Result: ReceiverKind.Services),
        new("TryAddTransient", ReceiverKind.Services, SurfaceKind.TryAddRegistration),
        new("TryAddSingleton", ReceiverKind.Services, SurfaceKind.TryAddRegistration),
        new("TryAddScoped", ReceiverKind.Services, SurfaceKind.TryAddRegistration),
        new("TryAddEnumerable", ReceiverKind.Services, SurfaceKind.TryAddRegistration),
        new("RemoveAll", ReceiverKind.Services, SurfaceKind.Removal, Result: ReceiverKind.Services),
        new("Replace", ReceiverKind.Services, SurfaceKind.Removal, Result: ReceiverKind.Services),
        new("BuildServiceProvider", ReceiverKind.Services, SurfaceKind.ServiceProviderBuild, Result: ReceiverKind.ServiceProvider),

        // Intermediate builders that carry the ownership of the host collection.
        new("AddControllers", ReceiverKind.Services, SurfaceKind.Builder, Result: ReceiverKind.MvcBuilder),
        new("AddControllersWithViews", ReceiverKind.Services, SurfaceKind.Builder, Result: ReceiverKind.MvcBuilder),
        new("AddMvc", ReceiverKind.Services, SurfaceKind.Builder, Result: ReceiverKind.MvcBuilder),
        new("AddMvcCore", ReceiverKind.Services, SurfaceKind.Builder, Result: ReceiverKind.MvcBuilder),
        new("AddRazorPages", ReceiverKind.Services, SurfaceKind.Builder, Result: ReceiverKind.MvcBuilder),
        new("AddAuthentication", ReceiverKind.Services, SurfaceKind.Builder, Result: ReceiverKind.AuthenticationBuilder),
        new("AddApiVersioning", ReceiverKind.Services, SurfaceKind.Builder, Result: ReceiverKind.ApiVersioningBuilder),
        new("AddOptions", ReceiverKind.Services, SurfaceKind.Builder, Result: ReceiverKind.OptionsBuilder),

        // Registrations on the intermediate builders.
        new("AddJsonOptions", ReceiverKind.MvcBuilder, SurfaceKind.Registration, Result: ReceiverKind.MvcBuilder, ImpliedOptions: OptionsKind.MvcJson),
        // Without a symbol, by its name on the host collection too (ПР-8): AddJsonOptions binds only on an
        // MVC builder, so a call that binds never reaches this entry.
        new("AddJsonOptions", ReceiverKind.Services, SurfaceKind.Registration, Result: ReceiverKind.MvcBuilder, ImpliedOptions: OptionsKind.MvcJson),
        new("AddJwtBearer", ReceiverKind.AuthenticationBuilder, SurfaceKind.ConfigurationCall, ConfigurationArea.Security, Result: ReceiverKind.AuthenticationBuilder),
        new("AddMvc", ReceiverKind.ApiVersioningBuilder, SurfaceKind.Builder, Result: ReceiverKind.ApiVersioningBuilder),
        new("AddApiExplorer", ReceiverKind.ApiVersioningBuilder, SurfaceKind.Registration, Result: ReceiverKind.ApiVersioningBuilder, ImpliedOptions: OptionsKind.ApiExplorer),
        new("Configure", ReceiverKind.OptionsBuilder, SurfaceKind.Registration, Result: ReceiverKind.OptionsBuilder),
        new("PostConfigure", ReceiverKind.OptionsBuilder, SurfaceKind.Registration, Result: ReceiverKind.OptionsBuilder, Phase: OptionsPhase.PostConfigure),
        new("Bind", ReceiverKind.OptionsBuilder, SurfaceKind.SectionBinding, Result: ReceiverKind.OptionsBuilder),
        new("BindConfiguration", ReceiverKind.OptionsBuilder, SurfaceKind.SectionBinding, Result: ReceiverKind.OptionsBuilder),

        // Host builders.
        new("ConfigureWebHostDefaults", ReceiverKind.HostBuilder, SurfaceKind.HostRegistration, Result: ReceiverKind.HostBuilder),
        new("ConfigureWebHost", ReceiverKind.HostBuilder, SurfaceKind.HostRegistration, Result: ReceiverKind.HostBuilder),
        new("ConfigureServices", ReceiverKind.HostBuilder, SurfaceKind.HostRegistration, Result: ReceiverKind.HostBuilder),
        new("ConfigureServices", ReceiverKind.WebHostBuilder, SurfaceKind.HostRegistration, Result: ReceiverKind.WebHostBuilder),
        new("UseStartup", ReceiverKind.WebHostBuilder, SurfaceKind.Startup, Result: ReceiverKind.WebHostBuilder),
    ];

    private static readonly ILookup<(ReceiverKind, string), SurfaceEntry> ByReceiverAndName =
        Entries.ToLookup(e => (e.Receiver, e.Name));

    /// <summary>The surface entry of <paramref name="name"/> on <paramref name="receiver"/>, or <see langword="null"/>.</summary>
    public static SurfaceEntry? Find(ReceiverKind receiver, string name) =>
        ByReceiverAndName[(receiver, name)].FirstOrDefault();

    /// <summary>
    /// The simple name of the method a call expression names: <c>M</c> of <c>M(…)</c>, <c>x.M(…)</c>,
    /// <c>M&lt;T&gt;(…)</c>, and of <c>x?.M(…)</c>, whose expression is a member binding — as the compiler reads it
    /// (<c>@M</c> is <c>M</c>).
    /// </summary>
    public static string? MethodName(ExpressionSyntax expression) => expression switch
    {
        MemberBindingExpressionSyntax binding => binding.Name.Identifier.ValueText,
        _ => InvocationMatcher.GetSimpleMethodName(expression),
    };

    /// <summary>Whether <paramref name="name"/> is the name of any call of the surface.</summary>
    public static bool IsSurfaceName(string name) => Entries.Any(e => e.Name == name);

    /// <summary>
    /// The area a call of the configuration list sets by its name alone, for a call recognized only
    /// by its name; <see langword="null"/> for a name that sets no area by itself.
    /// </summary>
    public static ConfigurationArea? AreaOfName(string name) => name switch
    {
        "SwaggerDoc" or "AddOpenApi" => ConfigurationArea.Info,
        "AddSecurityDefinition" or "AddSecurityRequirement" or "AddJwtBearer" => ConfigurationArea.Security,
        "AddJsonOptions" or "ConfigureHttpJsonOptions" => ConfigurationArea.Json,
        "AddApiExplorer" => ConfigurationArea.Paths,
        _ => null,
    };

    /// <summary>
    /// Recognizes <paramref name="invocation"/> on the surface. With <paramref name="symbol"/> (the call
    /// binds) the symbol decides: a method of the project is not a call of the surface, a method of another
    /// assembly is recognized by its name on the kind of its receiver type. Without a symbol the name is
    /// recognized only on <paramref name="tracedReceiver"/> — the receiver the walk traced; a call on an
    /// object it did not trace is not recognized. <paramref name="tracedOptions"/> is the options type of a
    /// traced options receiver.
    /// </summary>
    public static SurfaceCall? Recognize(
        InvocationExpressionSyntax invocation,
        IMethodSymbol? symbol,
        ReceiverKind? tracedReceiver,
        OptionsKind? tracedOptions)
    {
        if (ConfigurationSurface.MethodName(invocation.Expression) is not { } name)
            return null;

        if (symbol != null)
        {
            if (IsDeclaredInSource(symbol))
                return null;
            var receiverType = ReceiverType(symbol);
            if (receiverType == null || KindOfType(receiverType) is not { } kind)
                return null;
            var optionsOfReceiver = kind == ReceiverKind.Options ? OptionsOfType(receiverType) : tracedOptions;
            return Build(Find(kind, name), invocation, symbol, optionsOfReceiver, bySymbol: true);
        }

        if (tracedReceiver is not { } receiver)
            return null;
        return Build(Find(receiver, name), invocation, symbol: null, tracedOptions, bySymbol: false);
    }

    private static SurfaceCall? Build(
        SurfaceEntry? entry, InvocationExpressionSyntax invocation, IMethodSymbol? symbol, OptionsKind? receiverOptions, bool bySymbol)
    {
        if (entry == null)
            return null;

        // A call on options belongs to options of its kind: SwaggerDoc on SwaggerGenOptions, a transformer
        // on OpenApiOptions. The same name on the other options is not this call.
        if (entry.Receiver == ReceiverKind.Options)
        {
            var expected = entry.ImpliedOptions ?? OptionsKind.SwaggerGen;
            if (receiverOptions != expected)
                return null;
            return new SurfaceCall(entry, expected, Deferred: false, bySymbol);
        }

        var options = entry.ImpliedOptions;
        var deferred = false;
        switch (entry.Kind)
        {
            case SurfaceKind.Registration when options == null:
            case SurfaceKind.SectionBinding:
                // Configure<T>, PostConfigure<T>, …All<T>; OptionsBuilder<T>.Configure — T is the options type.
                options = entry.Receiver == ReceiverKind.OptionsBuilder
                    ? receiverOptions
                    : OptionsOfTypeArgument(invocation, symbol, index: 0);
                // Options of another type (Configure<KestrelServerOptions>) are not the document's.
                if (options == null)
                    return null;
                deferred = options == OptionsKind.OpenApi;
                break;

            case SurfaceKind.Builder when entry.Name == "AddOptions":
                options = OptionsOfTypeArgument(invocation, symbol, index: 0);
                break;

            case SurfaceKind.OptionsClassRegistration or SurfaceKind.TryAddRegistration or SurfaceKind.Removal:
                if (OptionsServiceOf(invocation, symbol) is not { } service)
                    return null;
                options = service.Options;
                deferred = service.Deferred;
                break;
        }

        return new SurfaceCall(entry, options, deferred, bySymbol);
    }

    /// <summary>
    /// The options service an options-class registration, a <c>TryAdd…</c> or a removal names:
    /// <c>IConfigureOptions&lt;X&gt;</c> and the like as the first type argument of
    /// <c>AddTransient&lt;IConfigureOptions&lt;X&gt;, T&gt;()</c>, <c>RemoveAll&lt;IConfigureOptions&lt;X&gt;&gt;()</c>,
    /// inside <c>Replace(ServiceDescriptor.Singleton&lt;IConfigureOptions&lt;X&gt;, T&gt;())</c> or
    /// <c>TryAddEnumerable(…)</c>, or the options class of <c>ConfigureOptions&lt;T&gt;()</c> (resolved by
    /// the walk). <see langword="null"/> when the call does not concern options of the document.
    /// </summary>
    private static (OptionsKind? Options, bool Deferred)? OptionsServiceOf(InvocationExpressionSyntax invocation, IMethodSymbol? symbol)
    {
        if (ConfigurationSurface.MethodName(invocation.Expression) == "ConfigureOptions")
            return (null, false);

        // Type arguments of the call itself, then of a ServiceDescriptor factory in its arguments.
        foreach (var type in TypeArgumentsOf(invocation).Concat(
                     invocation.ArgumentList.Arguments
                         .SelectMany(a => a.Expression.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>())
                         .SelectMany(TypeArgumentsOf)))
        {
            if (OptionsInterfaceOf(type) is { } options)
                return (options.Options, options.Deferred);
        }

        if (symbol is { TypeArguments: [var first, ..] } && OptionsInterfaceOfSymbol(first) is { } bound)
            return (bound.Options, bound.Deferred);
        return null;
    }

    /// <summary>
    /// The options type of an options interface type <paramref name="type"/> (<c>IConfigureOptions&lt;X&gt;</c>,
    /// <c>IPostConfigureOptions&lt;X&gt;</c>, <c>IConfigureNamedOptions&lt;X&gt;</c>) and whether it is deferred;
    /// <see langword="null"/> when <paramref name="type"/> is not one or <c>X</c> is not an options type of the document.
    /// </summary>
    public static (OptionsKind Options, OptionsPhase Phase, bool Deferred)? OptionsInterfaceOf(TypeSyntax type)
    {
        if (UnqualifiedGeneric(type) is not { } generic
            || !OptionsClassInterfaces.TryGetValue(generic.Identifier.Text, out var shape)
            || generic.TypeArgumentList.Arguments is not [var argument]
            || OptionsOfTypeSyntax(argument) is not { } options)
            return null;
        return (options, shape.Phase, shape.Deferred || options == OptionsKind.OpenApi);
    }

    /// <summary>The same as <see cref="OptionsInterfaceOf(TypeSyntax)"/> for a bound type.</summary>
    public static (OptionsKind Options, OptionsPhase Phase, bool Deferred)? OptionsInterfaceOfSymbol(ITypeSymbol type)
    {
        if (type is not INamedTypeSymbol { IsGenericType: true, TypeArguments: [var argument] } named
            || !OptionsClassInterfaces.TryGetValue(named.Name, out var shape)
            || named.ContainingNamespace?.ToDisplayString() != "Microsoft.Extensions.Options"
            || OptionsOfType(argument) is not { } options)
            return null;
        return (options, shape.Phase, shape.Deferred || options == OptionsKind.OpenApi);
    }

    /// <summary>The options type the type argument at <paramref name="index"/> names, by symbol or by syntax.</summary>
    private static OptionsKind? OptionsOfTypeArgument(InvocationExpressionSyntax invocation, IMethodSymbol? symbol, int index)
    {
        if (symbol is { } bound && bound.TypeArguments.Length > index)
            return OptionsOfType(bound.TypeArguments[index]);
        var arguments = TypeArgumentsOf(invocation).ToList();
        return arguments.Count > index ? OptionsOfTypeSyntax(arguments[index]) : null;
    }

    private static IEnumerable<TypeSyntax> TypeArgumentsOf(InvocationExpressionSyntax invocation) =>
        invocation.Expression switch
        {
            MemberAccessExpressionSyntax { Name: GenericNameSyntax generic } => generic.TypeArgumentList.Arguments,
            MemberBindingExpressionSyntax { Name: GenericNameSyntax generic } => generic.TypeArgumentList.Arguments,
            GenericNameSyntax generic => generic.TypeArgumentList.Arguments,
            _ => [],
        };

    private static GenericNameSyntax? UnqualifiedGeneric(TypeSyntax type) => type switch
    {
        GenericNameSyntax generic => generic,
        QualifiedNameSyntax { Right: GenericNameSyntax generic } => generic,
        AliasQualifiedNameSyntax { Name: GenericNameSyntax generic } => generic,
        _ => null,
    };

    /// <summary>
    /// The options type a type written in the source names, by its last identifier and qualifier:
    /// <c>SwaggerGenOptions</c>, <c>OpenApiOptions</c>, <c>ApiExplorerOptions</c>, <c>Mvc.JsonOptions</c>,
    /// <c>Http.Json.JsonOptions</c>; a bare <c>JsonOptions</c> is a JSON options of an unknown context.
    /// </summary>
    public static OptionsKind? OptionsOfTypeSyntax(TypeSyntax type)
    {
        var (qualifier, name) = type switch
        {
            IdentifierNameSyntax id => (string.Empty, id.Identifier.Text),
            QualifiedNameSyntax qualified => (qualified.Left.ToString(), qualified.Right.Identifier.Text),
            AliasQualifiedNameSyntax aliased => (aliased.Alias.ToString(), aliased.Name.Identifier.Text),
            _ => (string.Empty, string.Empty),
        };
        return name switch
        {
            "SwaggerGenOptions" => OptionsKind.SwaggerGen,
            "OpenApiOptions" => OptionsKind.OpenApi,
            ApiExplorerOptionsName => OptionsKind.ApiExplorer,
            "JsonOptions" when qualifier.EndsWith("Mvc", StringComparison.Ordinal) => OptionsKind.MvcJson,
            "JsonOptions" when qualifier.EndsWith("Json", StringComparison.Ordinal) => OptionsKind.HttpJson,
            "JsonOptions" => OptionsKind.JsonUnknownContext,
            _ => null,
        };
    }

    /// <summary>The options type a bound type is, by its name and namespace.</summary>
    public static OptionsKind? OptionsOfType(ITypeSymbol type)
    {
        if (type is IErrorTypeSymbol)
            return null;
        var ns = type.ContainingNamespace?.ToDisplayString() ?? string.Empty;
        return type.Name switch
        {
            "SwaggerGenOptions" when ns == "Swashbuckle.AspNetCore.SwaggerGen" => OptionsKind.SwaggerGen,
            "OpenApiOptions" when ns == "Microsoft.AspNetCore.OpenApi" => OptionsKind.OpenApi,
            "JsonOptions" when ns == "Microsoft.AspNetCore.Mvc" => OptionsKind.MvcJson,
            "JsonOptions" when ns == "Microsoft.AspNetCore.Http.Json" => OptionsKind.HttpJson,
            ApiExplorerOptionsName when ns.StartsWith("Asp.Versioning", StringComparison.Ordinal) => OptionsKind.ApiExplorer,
            _ => null,
        };
    }

    /// <summary>The receiver kind a bound type is: the service collection, a builder, an options object of the document.</summary>
    public static ReceiverKind? KindOfType(ITypeSymbol type)
    {
        if (type is IErrorTypeSymbol)
            return null;
        if (OptionsOfType(type) != null)
            return ReceiverKind.Options;
        return type.Name switch
        {
            "IServiceCollection" or "ServiceCollection" => ReceiverKind.Services,
            "WebApplicationBuilder" or "HostApplicationBuilder" or "IHostApplicationBuilder" => ReceiverKind.ApplicationBuilder,
            "IHostBuilder" or "ConfigureHostBuilder" or "HostBuilder" => ReceiverKind.HostBuilder,
            "IWebHostBuilder" or "ConfigureWebHostBuilder" or "WebHostBuilder" => ReceiverKind.WebHostBuilder,
            "IMvcBuilder" or "IMvcCoreBuilder" => ReceiverKind.MvcBuilder,
            "AuthenticationBuilder" => ReceiverKind.AuthenticationBuilder,
            "IApiVersioningBuilder" => ReceiverKind.ApiVersioningBuilder,
            "OptionsBuilder" => ReceiverKind.OptionsBuilder,
            "IServiceProvider" or "ServiceProvider" => ReceiverKind.ServiceProvider,
            _ => null,
        };
    }

    /// <summary>The type the receiver of <paramref name="symbol"/> has: the <c>this</c> parameter of an extension, else the containing type.</summary>
    private static ITypeSymbol? ReceiverType(IMethodSymbol symbol)
    {
        if (symbol.ReducedFrom != null)
            return symbol.ReceiverType;
        if (symbol.IsExtensionMethod && symbol.Parameters.Length > 0)
            return symbol.Parameters[0].Type;
        return symbol.IsStatic ? null : symbol.ContainingType;
    }

    /// <summary>
    /// Whether the argument of a <c>Configure&lt;T&gt;</c>-like registration binds the options to a
    /// configuration section (<c>Configure&lt;T&gt;(configuration.GetSection("X"))</c>) instead of
    /// passing a delegate: by the bound parameter type <c>IConfiguration</c>, else by the form of the
    /// argument — a <c>GetSection</c> call or a member named <c>Configuration</c>.
    /// </summary>
    public static bool IsSectionArgument(ExpressionSyntax argument, IParameterSymbol? parameter)
    {
        if (parameter?.Type is { } type && type is not IErrorTypeSymbol)
            return type.Name is "IConfiguration" or "IConfigurationSection" || type.AllInterfaces.Any(i => i.Name == "IConfiguration");

        var value = ObjectCreations.Unwrap(argument);
        return value is InvocationExpressionSyntax invocation
               && ConfigurationSurface.MethodName(invocation.Expression) is "GetSection" or "GetRequiredSection"
               || value is MemberAccessExpressionSyntax { Name.Identifier.Text: "Configuration" }
               || value is IdentifierNameSyntax { Identifier.Text: "Configuration" or "configuration" };
    }

    /// <summary>Whether <paramref name="symbol"/> is a method of the project: declared in the source of the compilation.</summary>
    public static bool IsDeclaredInSource(ISymbol symbol)
    {
        var original = (symbol as IMethodSymbol)?.ReducedFrom ?? symbol.OriginalDefinition;
        return original.Locations.Any(l => l.IsInSource);
    }
}
