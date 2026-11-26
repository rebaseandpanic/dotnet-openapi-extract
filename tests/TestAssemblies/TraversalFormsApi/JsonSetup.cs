using System.Text.Json;

namespace TraversalFormsApi;

/// <summary>JSON serializer settings of the application.</summary>
public static class JsonSetup
{
    /// <summary>Sets the property naming policy of <paramref name="options"/>.</summary>
    public static void Apply(JsonSerializerOptions options, JsonNamingPolicy policy)
    {
        options.PropertyNamingPolicy = policy;
    }
}
