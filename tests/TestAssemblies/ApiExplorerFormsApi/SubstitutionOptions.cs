using Asp.Versioning.ApiExplorer;
using Microsoft.Extensions.Options;

namespace ApiExplorerFormsApi;

/// <summary>Turns on the substitution of the API version in URLs.</summary>
public sealed class SubstitutionOptions : IConfigureOptions<ApiExplorerOptions>
{
    /// <inheritdoc />
    public void Configure(ApiExplorerOptions options)
    {
        options.SubstituteApiVersionInUrl = true;
    }
}
