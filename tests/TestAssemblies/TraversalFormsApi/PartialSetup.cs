using Swashbuckle.AspNetCore.SwaggerGen;

namespace TraversalFormsApi;

/// <summary>Swagger helper declared as a partial method; the implementation is in PartialSetup.Implementation.cs.</summary>
public static partial class PartialSetup
{
    /// <summary>Declares the scheme of the partial method form.</summary>
    public static partial void Apply(SwaggerGenOptions c);
}
