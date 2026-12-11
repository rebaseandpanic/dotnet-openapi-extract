# DotNetOpenApiExtract

[![NuGet](https://img.shields.io/nuget/v/DotNetOpenApiExtract)](https://www.nuget.org/packages/DotNetOpenApiExtract)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)

CLI tool that extracts OpenAPI specifications from compiled .NET assemblies (DLL + XML docs) using static reflection — **no application startup required**.

## Installation

```bash
dotnet tool install -g DotNetOpenApiExtract
```

A global tool is run by its command name, `openapi-extract`. As a local tool (`dotnet new tool-manifest`, then `dotnet tool install DotNetOpenApiExtract`) it is run as `dotnet openapi-extract` from the directory of the manifest; the examples below use the global form.

## Usage

```bash
openapi-extract --assembly bin/Debug/net9.0/MyApi.dll --output openapi.json
```

## Why

The standard ways to get an OpenAPI file out of an ASP.NET Core app run the app's own startup code. The Swashbuckle CLI (`swagger tofile`) loads your startup assembly and builds its host. [Build-time generation in `Microsoft.AspNetCore.OpenApi`](https://learn.microsoft.com/aspnet/core/fundamentals/openapi/aspnetcore-openapi#generate-openapi-documents-at-build-time) invokes your entry point with a mock server. Neither serves requests, but every service registration and configuration read in `Program.cs` executes. If that code connects to a database or message broker, calls an external API, or fails fast on a missing required environment variable, document generation fails without that infrastructure. The usual fix is to guard startup code for the generator: a `GetDocument.Insider` entry-assembly check for Microsoft's generator, or a `SwaggerHostFactory` for the Swashbuckle CLI.

DotNetOpenApiExtract reads metadata straight from the compiled DLL via `MetadataLoadContext`. It never executes any code from your assembly, so it needs no guards in your startup code — only the build output directory.

This means you can generate OpenAPI specs:
- In CI/CD without any infrastructure
- On developer machines without Docker or databases running

The tool itself runs on .NET 10. References of the target assembly are resolved from its build output directory and from the shared frameworks (`Microsoft.NETCore.App`, `Microsoft.AspNetCore.App`) of the .NET runtime that runs the tool, not from the target framework of the project. The test fixtures of this repository target `net10.0`; assemblies built for earlier .NET versions are not covered by them.

## CLI Parameters

| Parameter | Required | Default | Description |
|-----------|----------|---------|-------------|
| `--assembly <path>` | yes | — | Path to the compiled DLL |
| `--output <path>` | no | `swagger.json` | Output file path |
| `--format <json\|yaml>` | no | `json` | Output format |
| `--title <string>` | no | `[AssemblyTitle]`, `[AssemblyProduct]`, then `SwaggerDoc` `Title`, then assembly name | API title in the info block |
| `--version <string>` | no | `SwaggerDoc` `Version`, then `v1` | API version in the info block |
| `--description <string>` | no | `[AssemblyDescription]`, then `SwaggerDoc` `Description` | API description |
| `--xml <path>` | no | auto-detect | Path to XML documentation file. Repeatable — each `--xml` adds one more source. Sources are merged with first-added winning on key collision. The project's XML next to the DLL is detected automatically and added after the explicit paths; framework/SDK ref-pack XMLs are also discovered automatically and added last (lowest priority). |
| `--source <path>` | no | — | Reserved; currently not used (the entry point is found under `--source-root`) |
| `--source-root <dir>` | no | auto-detect | Project root for Roslyn analysis of the configuration: the entry point and the code it runs |
| `--naming-policy <policy>` | no | `camelCase` | `camelCase`, `snake_case_lower`, `snake_case_upper`, `kebab-case-lower`, `kebab-case-upper`, `preserve`. Used only when no JSON setting at all (of any kind, not only the naming policy) is applied in either serialization context, wherever the code that sets it is: the entry point, a method it calls, `Configure<T>` / `PostConfigure<T>` or an options class. A setting that is not applied (conditional, unknown receiver, …) does not count. Otherwise each serialization context uses its own setting or the ASP.NET Core default (camelCase) |
| `--enum-as-string` | no | `false` | Serialize enums as strings |
| `--no-enum-auto-description` | no | off | Disable the per-value bullet list in the description of enum schemas. The description is not removed: it is whatever the enum type summary or the property gives without the list. `x-enum-descriptions` and `x-enum-varnames` still emit. |
| `--no-enum-varnames` | no | off | Disable the `x-enum-varnames` extension on enum schemas |
| `--path-base-emission <mode>` | no | `prefix` | How to emit `UsePathBase`: `prefix` (prepend to paths) or `servers` (add to `servers[]`) |
| `--openapi-version <3.0\|3.1\|3.2>` | no | `3.0` | OpenAPI version the document is built, validated and serialized for. Any other value is an error (exit 2) |
| `--exclude-path <prefix>` | no | — | Exclude paths by prefix (repeatable) |
| `--api-version <version>` | no | — | API version (Asp.Versioning) the document describes, as in `[ApiVersion]` (`1`, `1.0`, `2.0-beta`; `1` and `1.0` are one version): operations of other versions are left out, version-neutral and unversioned ones stay, and it is the version substituted into the URL. A value that is not a version or that no operation declares is an error (exit 2) |
| `--substitute-api-version-in-url` | no | from the source | Substitute the API version into the URL (`api/v{version:apiVersion}/items` → `/api/v1/items`), as `ApiExplorerOptions.SubstituteApiVersionInUrl = true` does. The flag turns the substitution on over the value in the code. Without it, the value comes from the configuration the entry point runs (`Startup`, methods of the project, `Configure<ApiExplorerOptions>`, options classes), else `false` |
| `--api-version-format <format>` | no | from the source, else `VVV` | Format of the substituted version, as `ApiExplorerOptions.SubstitutionFormat`: `V`, `VV`, `VVV`, `VVVV`, `v`, `S`, `P[n]`, `PP`, `PPP`, `PPPP`, `p[n]` and quoted literals |
| `--contact-name <string>` | no | `[AssemblyCompany]`, then `SwaggerDoc` `Contact.Name` | `info.contact.name` |
| `--contact-email <string>` | no | `SwaggerDoc` `Contact.Email` | `info.contact.email` |
| `--contact-url <url>` | no | `SwaggerDoc` `Contact.Url` | `info.contact.url` |
| `--license-name <string>` | no | `SwaggerDoc` `License.Name` | `info.license.name` |
| `--license-url <url>` | no | `SwaggerDoc` `License.Url` | `info.license.url` |
| `--license-identifier <spdx>` | no | `SwaggerDoc` `License.Identifier` | `info.license.identifier` (OpenAPI 3.1+; `x-oai-license-identifier` with a warning for 3.0); needs `--license-name`, excludes `--license-url` |
| `--default-security-scheme <name>` | no | — | The scheme that `[Authorize]` without `AuthenticationSchemes` stands for — the application's default authentication scheme, which the tool does not read from the code. The name is a security scheme of the document (from `AddSecurityDefinition` or `AddJwtBearer`), or an authentication scheme that `--security-scheme-map` maps to one. Such operations get a requirement of this scheme (with their roles), in place of the document's requirements; `[AllowAnonymous]` keeps `security: []`, an explicit `AuthenticationSchemes` its own. A name whose resulting definition the document lacks is an error (exit 2) |
| `--security-scheme-map <scheme>=<definition>` | no | — | The security definition (a name from `AddSecurityDefinition`) an authentication scheme named in `[Authorize(AuthenticationSchemes = ...)]` stands for, when the names differ (repeatable). A requirement read from the attribute names the definition, with its roles; a scheme without an entry keeps its own name. A malformed entry, one scheme mapped to two definitions, or a definition the document does not define is an error (exit 2) |
| `--oauth-authorization-url <scheme>=<url>` | no | — | `authorizationUrl` of the OAuth 2 scheme defined as `<scheme>` with `AddSecurityDefinition`, set in its `implicit` and `authorizationCode` flows over the address in the code, computed or not (repeatable for different schemes). The name is the text before the first `=`, compared exactly, case included. A scheme omitted only for addresses that applied flags set is written with them; a scheme with another value not computed stays omitted. A flag not applied — no such scheme, not OAuth 2, no flow with the field, not a URI reference, the scheme omitted for another reason — sets nothing and gives `security.url-flag-unused` (the flag, the scheme, the reason and, for a scheme omitted for another reason, its cause; never the address); the scheme then has the outcome it has without the flag, including the extraction error of a missing required address. An entry without `=`, with an empty name or address, or a second one for the same scheme is an error (exit 2) |
| `--oauth-token-url <scheme>=<url>` | no | — | `tokenUrl` of the OAuth 2 scheme `<scheme>`, set in its `password`, `clientCredentials`, `authorizationCode` and `deviceAuthorization` flows; as `--oauth-authorization-url` |
| `--oauth-refresh-url <scheme>=<url>` | no | — | `refreshUrl` of the OAuth 2 scheme `<scheme>`, set in every one of its flows; as `--oauth-authorization-url` |
| `--openid-connect-url <scheme>=<url>` | no | — | `openIdConnectUrl` of the OpenID Connect scheme `<scheme>`; as `--oauth-authorization-url`, a scheme of another type does not take it |
| `--summary <text>` | no | `SwaggerDoc` `Summary` | `info.summary` (OpenAPI 3.1+; omitted with a warning for 3.0); wins over `OpenApiInfo.Summary` in the code |
| `--terms-of-service <url>` | no | `SwaggerDoc` `TermsOfService` | `info.termsOfService` |
| `--server <url>` | no | — | Server URL in `servers[]` (repeatable) |
| `--server-name <name>` | no | — | Name of the k-th `--server` (`servers[].name`, OpenAPI 3.2; `x-oai-name` with a warning before); repeatable, none or one per `--server`, non-empty and unique |
| `--self-url <uri>` | no | — | `$self` (OpenAPI 3.2; `x-oai-$self` with a warning before); a URI reference without a fragment |
| `--json-schema-dialect <uri>` | no | — | `jsonSchemaDialect`: `https://spec.openapis.org/oas/3.1/dialect/base` for 3.1, `https://spec.openapis.org/oas/3.2/dialect/2025-09-17` for 3.2; for 3.0 either, omitted with a warning |

### Validation flags

| Parameter | Required | Default | Description |
|-----------|----------|---------|-------------|
| `--validate` | no | off | Enable validation (errors block CI via exit 1; `--help` prints the rule counts) |
| `--skip-rule <id>` | no | — | Disable a rule (repeatable). Unknown IDs print a warning to stderr, as for `--warn-rule`, `--error-rule` and `--enable-rule` |
| `--warn-rule <id>` | no | — | Demote error → warning (repeatable) |
| `--error-rule <id>` | no | — | Promote warning → error (repeatable) |
| `--enable-rule <id>` | no | — | Enable an off-by-default rule (repeatable) |
| `--strict` | no | `false` | Treat all warnings as errors (CI-strict mode) |
| `--min-description-length <N>` | no | `5` | Minimum length for description-rule checks (global default) |
| `--rule-min-length <id>:<N>` | no | — | Per-rule override for min-description-length (repeatable). Example: `--rule-min-length enum.value-description:3` |
| `--require-response-code <method>:<code>` | no | — | Required response code for a method filter (repeatable). Used by the `operation.has-required-response-codes` rule, which is off by default: pass `--enable-rule operation.has-required-response-codes` too, or the codes are not checked. Method: `GET`/`POST`/`PUT`/`PATCH`/`DELETE`/`HEAD`/`OPTIONS`/`TRACE`/`QUERY` or groups `safe` (GET, HEAD, OPTIONS, TRACE, QUERY), `mutating` (any other method, including non-standard ones) and `*` |
| `--exclude-validation-path <prefix>` | no | — | Path prefixes skipped by `operation.has-error-response`, `operation.success-response`, `operation.has-required-response-codes` (repeatable) |
| `--validation-report <path>` | no | — | Write JSON report to file (else printed to stdout) |

## Validation

Running `--validate` checks the extracted spec against the completeness rules; `openapi-extract --help` prints how many run as errors, how many as warnings and how many are off by default (the counts come from the rule registry).

Exit codes: `0` success, `1` validation errors, `2` any other error — a command line that does not parse (an unknown option, a missing value or required option) included.

| Severity | Exit code | When to use |
|----------|----------:|-------------|
| Error | 1 | OpenAPI-spec MUST violations, broken codegen, required documentation completeness (summaries, descriptions, `operationId`, tags) |
| Warning | 0 | Industry best-practice (Spectral / Redocly consensus) |
| Off by default (error or warning when enabled) | 0 (disabled) | Opt-in via `--enable-rule`. Includes: `operation.has-required-response-codes`, `operation.operation-id-pascal-case`, `schema.additional-properties-explicit`, `response.content-type-json-default`, `spec.servers-defined`, `tag.description`, `component.no-unused`, `spec.no-eval-in-markdown`, `spec.no-script-tags-in-markdown` |

**Typical CI usage:**

```bash
# Block on errors, ignore warnings
openapi-extract --assembly bin/Debug/net9.0/MyApi.dll --validate

# Strict: block on any violation including warnings
openapi-extract --assembly bin/Debug/net9.0/MyApi.dll --validate --strict

# Skip a noisy rule
openapi-extract --assembly bin/Debug/net9.0/MyApi.dll --validate --skip-rule operation.has-error-response

# Enforce 422 on mutating endpoints (your org convention)
openapi-extract --assembly bin/Debug/net9.0/MyApi.dll --validate \
  --enable-rule operation.has-required-response-codes \
  --require-response-code mutating:422

# Different min-length per rule
openapi-extract --assembly bin/Debug/net9.0/MyApi.dll --validate \
  --min-description-length 10 \
  --rule-min-length enum.value-description:3 \
  --rule-min-length operation.description:30

# JSON report for tooling/agents
openapi-extract --assembly bin/Debug/net9.0/MyApi.dll --validate --validation-report report.json
```

**Standalone validation** — validate an existing spec file without extracting:

```bash
openapi-extract validate --spec openapi.json --validation-report report.json
```

Rules run for the version of the document: the `--openapi-version` of the build, or the `openapi:` field of a standalone file. Some levels depend on it — `response.description` is an error for 3.0/3.1 and a warning for 3.2, where a response description is optional (`--strict` promotes it like any other warning). `response.schema-when-body` accepts `itemSchema` (3.2) and `x-oai-itemSchema` (3.0/3.1) as the schema of a streaming response, and a sequential media type without a schema (`text/event-stream`, `application/x-ndjson`, `application/jsonl`, `application/json-seq`) is not a violation: it is a stream the action writes itself, and the generator warns when it writes one without the item type (`response.sequence-item-type-unknown`).

Rules for the document structure of newer versions: `spec.license-identifier-or-url` (3.1+: a license has an identifier or a url, not both), `spec.paths-or-webhooks-or-components` (3.0: `paths` is required; 3.1/3.2: at least one of `paths`, `webhooks`, `components` — an empty object counts as present, a missing one does not), `tag.parent-defined` and `tag.no-parent-cycle` (3.2: a tag's `parent` names a declared tag, and parents never form a cycle), `spec.server-names-unique` (3.2: top-level server names are unique), `discriminator.default-mapping-when-optional` (3.2: a discriminator whose property an instance may lack — required-ness followed through `allOf`, `oneOf`, `anyOf` and `$ref` — has a `defaultMapping`; the tool's own polymorphism output always passes it). A rule for one version does not run for another.

`schema.description` and `schema.property-description` are errors for the application's own types: those of the assembly and of the libraries it references as projects (by its `*.deps.json`). A component whose type comes from a NuGet package, the framework or a DLL referenced directly (`<Reference>`) is reported by `schema.external-description` / `schema.external-property-description` instead — warnings that name the assembly, since its author cannot document it; a property counts by the type that declares it, so the properties a project type inherits from a package type are external too. A package's description comes from its XML documentation, which the build does not copy next to the assembly by default: set `<CopyDocumentationFilesFromPackages>true</CopyDocumentationFilesFromPackages>` in the project file, or pass the file with `--xml` (for any other assembly, `--xml` is the way). `--error-rule schema.external-property-description` makes them errors; `--skip-rule` and `--warn-rule` given for `schema.description` / `schema.property-description` do not apply to them. Without a `*.deps.json` every type counts as the application's.

`schema.required-consistency` reports a property the code declares required — `[Required]`, `[JsonRequired]` or the C# `required` modifier — that the schema's `required` does not list. A non-nullable value type without such a declaration is optional, as the generator writes it (System.Text.Json reads its default when the member is absent). The property is found by `[JsonPropertyName]` or by its name under any naming policy, positional record parameters included; in standalone validation the rule does not run.

`operation.security` reports an `[Authorize]` operation without a requirement when the document has no global one. Pass `--default-security-scheme` for the application's default authentication scheme, which the tool does not read, or declare a global `AddSecurityRequirement` in the configuration the entry point runs. `[Authorize(AuthenticationSchemes = "...")]` names an authentication scheme, not a security definition: when the definition given to `AddSecurityDefinition` has another name (`app.cookie` and `CookieSession`), map it with `--security-scheme-map <scheme>=<definition>` — renaming the scheme in the attribute to match the definition would change how requests are authenticated.

`schema.property-constraints` checks the schema against the validation attributes the way the generator applies them: lengths by shape (string, array, dictionary) and at least as tight as the attribute, `[Range]` for every constructor with inclusive and exclusive bounds on their own keywords (on the numeric branch when number handling makes the property an `anyOf`). `component.no-unused` (off by default) counts references through `itemSchema`, `contentSchema`, `propertyNames`, compositions and discriminator mappings.

`schema.property-format` asks for the format the generator writes, by the same priority: `[SwaggerSchema(Format)]`, then `[EmailAddress]` / `[Url]` / `[Phone]`, then `[DataType]` (`DateTime` → `date-time`, `Date` → `date`, `Time` → `time`, `Duration` → `duration`, none on a `TimeSpan`, `EmailAddress` → `email`, `Password` → `password`, `Url` / `ImageUrl` → `uri`, `PhoneNumber` → `phone`, `Upload` → `binary`; other members give no format), then the CLR type (`Guid` → `uuid`, `DateTime` / `DateTimeOffset` → `date-time`, `DateOnly` → `date`, `TimeOnly` → `time`). A source without a format requires none.

`schema.array-items` (an array schema without `items`) is a code-generation policy, not an OpenAPI requirement: JSON Schema 2020-12, used by OpenAPI 3.1 and 3.2, allows an array without `items`. It stays an error by default because SDK generators turn such an array into a list of untyped values; skip it with `--skip-rule schema.array-items` when that is intended.

Standalone `validate` takes the version from the file's `openapi:` field and walks operations under `paths` and `webhooks`; a 3.1/3.2 file with only `components` or only `webhooks` is a valid document.

All severity/skip/enable flags apply to both modes. Run `openapi-extract --help` and `openapi-extract validate --help` for the full rule list with per-rule severities.

## What It Extracts

- Controllers (`[ApiController]`, `ControllerBase` inheritance); a controller with `[NonController]`, and a controller or an action with `[ApiExplorerSettings(IgnoreApi = true)]`, is left out
- Routes (`[Route]`, `[HttpGet]`, `[HttpPost]`, etc., and `[AcceptVerbs]` with one or several methods and a named `Route`) with full template resolution; an action whose HTTP methods are not statically visible (an empty `[AcceptVerbs()]`, a custom `HttpMethodAttribute` subclass) is skipped with a warning
- Polymorphism (`[JsonPolymorphic]` / `[JsonDerivedType]`, or Swashbuckle `[SwaggerDiscriminator]` / `[SwaggerSubType]`) as unions: `oneOf` of per-type variants (with a `discriminator` for an abstract base or interface; plus a base branch for a concrete base), or `anyOf` when some derived types have no discriminator value
- Parameters (`[FromRoute]`, `[FromQuery]`, `[FromBody]`, `[FromHeader]`, `[FromForm]`) with `[ApiController]` inference; `[FromServices]` parameters are left out
- `operationId` from `[SwaggerOperation(OperationId)]`, else the `Name` of the attribute that produced the operation (`[HttpGet(Name = …)]`, `[AcceptVerbs(…, Name = …)]`); it is never synthesized, so an action with neither has no `operationId`
- `[JsonExtensionData]` (`IDictionary<string, object>`, `IDictionary<string, JsonElement>` and implementing types, `JsonObject`): not a property, the object gets `additionalProperties: {}`; shapes System.Text.Json rejects (other key/value types, two such properties, one bound to a constructor parameter, combined with `[JsonUnmappedMemberHandling(Disallow)]`) are extraction errors (exit 2)
- Dictionary keys (OpenAPI 3.1/3.2): `propertyNames` never narrower than what System.Text.Json writes and accepts — `Guid` keys `format: uuid`, integer keys a sign-and-digits `pattern`; string and enum keys unconstrained; a key converter unknown to the extractor leaves the keys unconstrained with a warning. `[MinLength]` / `[MaxLength]` on a dictionary give `minProperties` / `maxProperties`
- `[AllowedValues]` → `enum` (one string value: `const` for 3.1/3.2), `[DeniedValues]` → `not: {enum}`, typed by the schema; combined with the schema's own constraints (an enum type keeps its own `enum`, the allowed values are a second `allOf` element); values of another JSON type give a warning and no constraint
- `[JsonNumberHandling]` (property, then type, then the global option): the schema is the union of what System.Text.Json writes and reads — `anyOf` [number, numeric string] for the string flags, plus `enum: ["NaN", "Infinity", "-Infinity"]` for `float` / `double` / `Half`; ranges stay on the numeric branch, nullable covers the whole union
- Base64 data (`byte[]`, `[Base64String] string`): `format: byte` for OpenAPI 3.0, `contentEncoding: base64` without `format` for 3.1/3.2
- Responses (`[ProducesResponseType]` incl. `[ProducesResponseType<T>]`, `[SwaggerResponse]`, `[ProducesDefaultResponseType]`) on the action and on the controller (for one status code the action wins), with return type inference. `IAsyncEnumerable<T>` (also inside `Task<>` / `ValueTask<>` / `ActionResult<>`, or a type implementing it) is written by MVC as a JSON array and becomes `type: array, items: T`, with no component for the sequence type; a declared sequential media type (`application/jsonl`, `application/x-ndjson`, `application/json-seq`) gets `itemSchema: T` instead (OpenAPI 3.2; `x-oai-itemSchema` with a warning for 3.0/3.1), and `text/event-stream` gets no schema and a warning, since standard MVC cannot write server-sent events. A type declared for a sequential JSON media type — `[ProducesResponseType(typeof(Frame), 200, "application/x-ndjson")]` on an action that writes the stream to the response body itself — is the type of one item, `itemSchema: Frame`: a `schema` of a sequential media type describes the whole content, read as an array of the items (OpenAPI 3.2 §4.14.3), so a declared array (`typeof(Frame[])`) or file type stays `schema`. Declared without a type (`[Produces("application/x-ndjson")]` with `[ProducesResponseType(200)]`), the media type is written without a schema and with the warning `response.sequence-item-type-unknown`. `ServerSentEventsResult<T>` becomes `text/event-stream` with the event schema of OpenAPI 3.2 as `itemSchema` (`data` with `contentMediaType: application/json` and `contentSchema: T`; plain string data for `string` and `byte[]`). Typed results (`Ok<T>`, `Created<T>`, `NotFound`, `NoContent`, `ValidationProblem`, `Results<…>` by its variants, …) give one response per status with their body; explicit `[ProducesResponseType]` wins; a result whose status is not statically known gets a warning (its `Results<…>` siblings are still described; with no known response at all, a 200 without a schema stands in). File content (`FileResult` and derived types, `IFileHttpResult` results, `Stream`, `IFormFile`) is `type: string, format: binary` in every version, under the declared media type or `application/octet-stream`. `[SwaggerResponse(code, description, typeof(T), contentTypes…)]` media types are written as the response's content keys. The body type of a response comes from the type declared for its status code, then (for 200) `[Produces(typeof(T))]` / `[Produces<T>]`, then the return type; as in ASP.NET Core ApiExplorer, `[Produces(typeof(T))]` declares a 200 response and the return type is used only when nothing declares a response
- Schemas from DTO classes — primitives, nullable, collections, dictionaries, enums, generics, inheritance, self-referencing types
- String enums list the names on the wire, by the converter in force (property, then global, then type — System.Text.Json's order): System.Text.Json's `JsonStringEnumConverter` reads `[JsonStringEnumMemberName]`, Newtonsoft's `StringEnumConverter` reads `[EnumMember(Value)]`; defaults and allowed values use the same names. Path, query, header and form parameters, which model binding reads by member name, list the member names
- Enum extensions: `x-enum-varnames` (always, matches `enum[]` length), `x-enum-descriptions` (when any value is documented), markdown auto-glue `description` combining type summary + per-value bullet list
- Enum value description sources: XML `<summary>` (primary) with `[Description]` attribute fallback
- Validation attributes (`[Required]`, `[StringLength]`, `[Range]`, `[RegularExpression]`, `[Length]`, etc.) on DTO properties and on action parameters (the same keywords and forms). `[Length(min, max)]` gives `minLength` / `maxLength` on strings, `minItems` / `maxItems` on collections and `minProperties` / `maxProperties` on dictionaries. `[Range]`: every overload, exclusive sides (`exclusiveMinimum: n` for 3.1/3.2, `minimum: n` + `exclusiveMinimum: true` for 3.0), string bounds of `Range(Type, string, string)` parsed in the invariant culture without losing decimal digits; only on numeric schemas
- JSON attributes (`[JsonPropertyName]`, `[JsonIgnore]`, `[JsonRequired]`)
- Swagger annotations (`[SwaggerOperation]`, `[SwaggerParameter]`, `[SwaggerTag]`, `[SwaggerSchema]`)
- `[SwaggerParameter(Required = …)]` wins over the inferred `required` (a path parameter stays required, with a warning); `[SwaggerTag(description, externalDocsUrl)]` gives the controller's tag `externalDocs.url`
- `format` of a property, one winner: `[SwaggerSchema(Format)]`, then `[EmailAddress]` / `[Url]` / `[Phone]`, then `[DataType]` (`DateTime` → `date-time`, `Date` → `date`, `Time` → `time`, `Duration` → `duration`, none on a `TimeSpan`, `EmailAddress` → `email`, `Password` → `password`, `Url` / `ImageUrl` → `uri`, `PhoneNumber` → `phone`, `Upload` → `binary`; other members give none), then the format of the type, which a source without a format leaves in place
- `readOnly` from `[SwaggerSchema(ReadOnly)]`, else `[ReadOnly]` (an explicit `ReadOnly = false` wins over `[ReadOnly(true)]`), `writeOnly` from `[SwaggerSchema(WriteOnly)]`, `title` from `[SwaggerSchema(Title)]`; a property both read-only and write-only is an extraction error (exit 2)
- XML documentation (`<summary>`, `<remarks>`, `<param>`, `<response>` on the action and on the controller)
- XML `<param name="x" example="…">` on action parameters, parsed by the parameter's schema: `parameter.example` for path, query and header parameters, the media type `example` of the request body for `[FromBody]`, and for `[FromForm]` fields one object keyed by their form field names; an example that does not parse is not written and gives a warning. XML `<param>` is found by the C# name also when `Name =` renames the parameter
- XML `<example>` on DTO properties (inherited ones and positional-record parameters via `<param name="X" example="…">` included) and on DTO types: parsed by the schema (numbers, booleans, objects and arrays as JSON, strings as they are, `null` only for a nullable schema) and written as `example` for OpenAPI 3.0, `examples: [v]` for 3.1/3.2; on a reference property next to `$ref` (3.1/3.2) or on its `allOf` wrapper (3.0), and on the numeric branch of a number read from strings. An example that does not parse is not written and gives a warning; of several `<example>` elements the first is used, with a warning
- Nullable reference types via NRT attribute analysis, also for collection elements, array elements and dictionary values annotated `?` (`List<string?>`, `Dictionary<string, Item?>`) in properties, parameters, request bodies and response bodies from the action's signature
- A reference property with keywords of its own (description, `deprecated`, constraints, …): the keywords stand next to `$ref` in OpenAPI 3.1/3.2 and on an `allOf: [$ref]` wrapper in 3.0; a nullable reference is `anyOf: [$ref, null branch]`
- Description fallback chains: Swagger attrs > `[Description]` > XML docs; for properties XML `<summary>` > `[SwaggerSchema(Description)]` > `[Description]` > `[Display(Description)]`, as Swashbuckle with `EnableAnnotations()` and `IncludeXmlComments()` at run time
- `[Obsolete]` → `deprecated: true` on operations, schemas, enums
- API versioning (`[ApiVersion]`, `[MapToApiVersion]`, `[ApiVersionNeutral]`) as `x-api-version` extension. A route parameter with the `apiVersion` constraint (`api/v{version:apiVersion}/items`) is a required string path parameter. With `ApiExplorerOptions.SubstituteApiVersionInUrl = true` — read from the code the entry point runs and the methods of the project it calls, at each call, transitively — a local function, method or lambda is read only where it is called (an extension method such as `services.AddHttpSurface()` that calls `AddApiVersioning().AddApiExplorer(o => …)`, or `Configure<ApiExplorerOptions>(o => …)`) — the version replaces the parameter, written in `SubstitutionFormat` (default `VVV`: `1.0` → `/api/v1/items`), and the parameter is gone, as in the Swagger of the running service. A document describes one API version: the one `--api-version` chooses, else the single version the versioned operations declare; with several and no `--api-version` the parameter stays, with the warning `api-version.several-versions`. A route of an operation without `[ApiVersion]` keeps the parameter (`api-version.operation-unversioned`: its version is the application's default, which is not read)
- Rate limiting (`[EnableRateLimiting]`, `[DisableRateLimiting]`) as `x-rate-limit-*` extensions
- Response caching (`[ResponseCache]`, `[OutputCache]`) as `Cache-Control` header description
- Well-known `[JsonConverter]` types (`JsonStringEnumConverter`, `IsoDateTimeConverter`, `UnixDateTimeConverter`, `StringEnumConverter`, etc.) mapped via built-in registry
- Per-endpoint security from `[Authorize]` / `[AllowAnonymous]` / `[Authorize(AuthenticationSchemes=...)]`; `[Authorize(Roles=...)]` roles in the requirement values for OpenAPI 3.1/3.2 (OR inside an attribute, AND across attributes)

From the source code via Roslyn (when sources are available) — the entry point and the code it runs, as
described in [What the tool cannot see in the configuration](#what-the-tool-cannot-see-in-the-configuration):

Only the source files compiled into the assembly are read. Their list comes from the portable PDB
(`<assembly>.pdb` next to the DLL, or embedded), matched to the source root by path tail, so absolute
paths of another machine and `PathMap` paths (`/_/…`) work. When two locations under the source root
match the PDB equally well (a root `Program.cs` next to `Api/Program.cs`), the checksums the PDB records
decide; if they do not, no source is read and the warning `source.compiled-files-ambiguous` names
the files. A file under the source root that is not
in the assembly — `Program.Old.cs`, a file excluded with `<Compile Remove>`, a file added after the
build — is ignored. A compiled file whose content no longer has the checksum the PDB records (edited
after the build) is read as it is now, with the warning `source.file-changed-since-build` at that file:
rebuild before extracting. Without a PDB that confirms the compiled files — no readable portable PDB, no
match under the source root, or a partial match (a source document of the PDB has no file under the root)
— every `.cs` file under the root is read as compiled, without generated files, with one warning
`source.compiled-files-unconfirmed` naming the reason; a copy excluded from the build cannot be told from
the real file then. The entry point is a file that holds top-level statements or `Main` of the
entry-point type. With a partial match it is the one candidate the PDB names; with no PDB or no match
and several candidates, the `Program.cs` nearest to the source root. The warning
`source.entry-point-ambiguous` names the candidates when there are several, or, with a partial match,
when the PDB names none of them; when no single one is chosen, no configuration is read.

The compilation the sources are bound in references the assemblies the reflection reader resolves (the
assembly's folder and the ASP.NET Core shared framework of the tool, the application's copy winning
over the framework's), without the target assembly itself, and takes the implicit and global `using`
directives of the build, so target-typed `new()`, extension methods and framework constants
(`JwtBearerDefaults.AuthenticationScheme`) bind. When an input the configuration types need is missing,
configuration calls are recognized by name, a step that cannot be proved without binding is not applied,
and one `source.references-incomplete` names the missing inputs. The sources are read with the
preprocessor symbols the assembly was built with (the Compilation Options record of its PDB): a
configuration call in an inactive `#if` / `#elif` / `#else` branch gives no configuration and gets
`source.inactive-preprocessor-branch`. Without that record the sources are read without symbols, and
one `source.preprocessor-symbols-unknown` is reported when any compiled source holds an `#if`; no
`source.inactive-preprocessor-branch` is reported then.

- Security schemes (`AddSecurityDefinition`, `AddJwtBearer`, `AddSecurityRequirement`) — including lambda-factory form; OAuth2 flows (implicit, password, client credentials, authorization code, device authorization) with their URLs and scopes, the OpenID Connect URL, and the OpenAPI 3.2 `oauth2MetadataUrl` / `deprecated` (extensions with a warning before 3.2). A literal OAuth2 or OpenID Connect declaration without flows or URL is an extraction error; one built from variables is omitted with a warning; `mutualTLS` for 3.1/3.2 (removed for 3.0 with a warning naming the changed requirements). Of several definitions of one name, the first that is written wins (one whose values are not computed or whose URI is invalid gives way to the next), `AddJwtBearer` registrations counting before the explicit definitions; a definition not applied before it leaves the name out (`document.configuration-not-applied`), and a literal declaration missing required data stops the extraction even after a scheme of that name is written; requirements accumulate, AND inside one `AddSecurityRequirement`, OR across calls. An OAuth 2 / OpenID Connect address the code does not give or the tool cannot compute is set with `--oauth-authorization-url`, `--oauth-token-url`, `--oauth-refresh-url` or `--openid-connect-url`
- `UsePathBase("/prefix")` — prepended to paths or emitted as `servers[].url`
- `AddProblemDetails()` — auto-injects default 400 / 422 / 500 responses with RFC 7807 `ProblemDetails` schema
- JSON serializer options: `PropertyNamingPolicy`, `DictionaryKeyPolicy`, `DefaultIgnoreCondition`, `NumberHandling`, global `Converters.Add(...)` (with the naming policy of a string-enum converter). Read separately per serialization context, as ASP.NET Core applies them: controller bodies follow `AddControllers().AddJsonOptions(...)` and `Configure<Microsoft.AspNetCore.Mvc.JsonOptions>` only; `ConfigureHttpJsonOptions(...)` and `Configure<Microsoft.AspNetCore.Http.Json.JsonOptions>` configure minimal APIs, typed `IResult` bodies and server-sent events data and never reach controllers. `PostConfigure<T>`, `ConfigureAll<T>` / `PostConfigureAll<T>`, `AddOptions<T>().Configure(…)` and options classes (`IConfigureOptions<T>` / `IPostConfigureOptions<T>`) of either `JsonOptions` go to the context of their options type, as does a helper given the options or their nested `JsonSerializerOptions`; a registration for another options name does not reach the document. A scalar setting is the last one applied, `PostConfigure` after every `Configure`; converters are added in the order the code runs. When the two differ in naming policy, ignore condition, number handling or converters, a type used in both contexts gets a second component `{Id}Http` described by the HTTP options, and one warning names those types
- Global response headers from middleware (`app.Use(...)`, `UseMiddleware<T>`) — `Response.Headers.Append/Add/TryAdd` and indexer assignments
- Global `[Consumes]` / `[Produces]` from MVC filter registrations
- Request body media types from `[Consumes]` (action, then controller, then a global filter; default `application/json`); a form body uses its `[Consumes]` media type (e.g. `application/x-www-form-urlencoded`), default `multipart/form-data`
- Document-level tags with descriptions, `externalDocs` and the OpenAPI 3.2 `summary` / `parent` / `kind` from `c.AddTag(...)`; `info.title`, `description`, `version`, `summary`, `termsOfService`, the contact (`name`, `email`, `url`) and the license (`name`, `url`, `identifier`) from the `OpenApiInfo` of `SwaggerDoc(...)` / `AddOpenApi(...)`, the latter including an `OpenApiInfo` created and assigned to `document.Info` in a lambda given to `AddDocumentTransformer` (writing a field of the existing `document.Info`, a document transformer type and a transformer instance are not read: `document.configuration-not-applied` with `Feature` `info` there). Each field comes from the first source that sets it. Title, description and the contact name: the CLI flag (option), then the assembly attributes (`[AssemblyTitle]` / `[AssemblyProduct]`, `[AssemblyDescription]`, `[AssemblyCompany]`), then `SwaggerDoc` / `AddOpenApi`, then the assembly file name (title only). An attribute equal to the assembly name is the MSBuild default and counts as unset, so `SwaggerDoc` goes before it. When an attribute the project set and `SwaggerDoc` differ and no flag chooses, the attribute is written and the warning `document.info-sources-differ` names both (the document the running service serves shows the `SwaggerDoc` / `AddOpenApi` text). Version, terms of service, contact email and URL have no attribute: the flag, then `SwaggerDoc`, then `v1` (version). With several documents (`SwaggerDoc("v1", …)`, `SwaggerDoc("operator", …)`, several `AddOpenApi`) the info and the root `externalDocs` are those of the first applied declaration in the order the options apply them — the order the code runs, `PostConfigure` after every `Configure` (`AddOpenApi` without a name is `v1`, its names compare in lower case); a declaration not applied before it that may name another document leaves the choice unknown, and no info field or `externalDocs` comes from the sources then; and `SwaggerDoc` / `AddOpenApi` above means its own declarations only: another document's info is never read. The operations and the `AddTag` metadata are not chosen by document: every operation of the application is in the document
- FQN-prefixed types and enums (`new Microsoft.OpenApi.OpenApiSecurityScheme { Type = Microsoft.OpenApi.SecuritySchemeType.ApiKey }`), and target-typed creations (`c.SwaggerDoc("v1", new() { License = new() { Name = "MIT", Url = new("…") } })`, `AddSecurityDefinition("x", new() { … })`, `Reference = new() { … }`, `[new("x", document)] = []`). An `OpenApiInfo` or a security scheme built in several statements is read as the configuration leaves it: `var info = new OpenApiInfo { Title = "A" }; info.Version = "1"; c.SwaggerDoc("v1", info);`, a write after the registration, an alias (`var alias = info;`), nested objects (`info.License.Name = …`, `scheme.Flows.Implicit.Scopes["read"] = …`), an object passed to a method of the project (read there in its state at the call); a variable a registration's delegate captures is read in its last value. A value that does not come out of straight statements — a member written on some paths only with no later unconditional write, a variable given another object under a condition or passed by `ref` / `out`, an object handed to code the tool does not read — is not written: `document.metadata-not-static`, `security.scheme-not-static` (the scheme is omitted) or `json-options.non-literal-setting` at the place that made it unknown. Document metadata that is neither (`c.SwaggerDoc("v1", BuildInfo())`, `AddTag(tag)`) is reported with the warning `document.metadata-not-static`; a security definition given by a call is omitted with `security.scheme-not-static`
- Strings from literals (plain, verbatim, raw `"""…"""`), literal concatenation, in-project `const string` members of any class, `nameof(...)` and interpolation of constants (`SemanticModel.GetConstantValue`)
- Both Swashbuckle API generations: `Microsoft.OpenApi.Models.*` with `Reference = new OpenApiReference { … }` (Swashbuckle ≤ 9) and `Microsoft.OpenApi.*` with `new OpenApiSecuritySchemeReference("x", document)` as a collection or index initializer key, in an expression or block lambda (Swashbuckle 10)

Info, license and `externalDocs`, security schemes and requirements, JSON options and `ApiExplorerOptions`
are read wherever the walk from the entry point reaches them, and only what it proves to run on every
start is applied. Document tags (`AddTag`), `UsePathBase`, `AddProblemDetails`, global `[Consumes]` /
`[Produces]` filters and response-header middleware are read from the calls in the entry point itself,
by syntax, as before: a condition around them is not checked and gives no warning. The `Invoke` /
`InvokeAsync` of a middleware type registered there with `UseMiddleware<T>()` is read from any file.

### OpenAPI 3.0, 3.1 and 3.2

The document is built for the `--openapi-version` (default `3.0`). A field the target version has no place for is written as an extension or omitted, with a warning. QUERY and non-standard methods (`[AcceptVerbs("QUERY")]`) are `query` / `additionalOperations` in 3.2 and move with the whole operation under `x-oai-additionalOperations` in 3.0/3.1; the item schema of a streaming response is `itemSchema` in 3.2 and `x-oai-itemSchema` before; server names, `$self` and the 3.2 OAuth2 fields become `x-oai-name`, `x-oai-$self`, `x-oai-oauth2-metadata-url`, `x-oai-deprecated`, `x-oai-deviceAuthorization` before 3.2; tag `summary` / `parent` / `kind` become `x-oas-summary` / `x-oas-parent` / `x-oas-kind` before 3.2; the license identifier is `x-oai-license-identifier` in 3.0; `info.summary` and `jsonSchemaDialect` are omitted in 3.0, and a `mutualTLS` scheme is removed in 3.0, with its name in every security requirement.

For every OpenAPI field the tool emits, could emit or never emits — its source in C#, its form in OpenAPI 3.0, 3.1 and 3.2, its warning and its validation rule — see the [OpenAPI Field Catalog](docs/specs/openapi-field-catalog.md).

## Library

The extractor is also published as the NuGet package `DotNetOpenApiExtract.Core` (namespace `DotNetOpenApiExtract.Core`). `OpenApiDocumentBuilder.Build(OpenApiDocumentOptions)` returns a `Microsoft.OpenApi` `OpenApiDocument`; `OpenApiDocumentBuilder.BuildWithValidation(options, validationContext, out var validationResult)` also runs the validation rules (`ValidationContext` in `DotNetOpenApiExtract.Core.Validation`). `OpenApiDocumentOptions` carries the extraction settings of the CLI flags, with `AssemblyPath` required, and `OnDiagnostic` receives the extraction warnings as `ExtractionDiagnostic` records instead of stderr. Without a subscriber each warning is one stderr line that starts with its code: `Warning: [document.info-sources-differ] …`.

## Limitations

| What | Why |
|------|-----|
| `IOperationFilter`, `IDocumentFilter`, `ISchemaFilter` | Arbitrary C# code executed at runtime — cannot be analyzed statically |
| Document configuration the code from the entry point does not reach, or does not run on every start | The configuration is read as source code along the calls the entry point makes, never run: for info, security, JSON options and `ApiExplorerOptions`, what is reached and proved unconditional is applied, and the rest gives a warning; tags, `UsePathBase`, `AddProblemDetails`, global `[Consumes]` / `[Produces]` and header middleware are read from the entry point by syntax, without that check — see [What the tool cannot see in the configuration](#what-the-tool-cannot-see-in-the-configuration) |
| Conventional routing (`MapControllerRoute`) | Routes defined in runtime code, not in attributes |
| Minimal API endpoints (`app.MapGet(...)`) | Endpoints defined in `Program.cs`, not via controllers |
| Unknown `[JsonConverter]` types | Arbitrary runtime code — falls back to default schema. Well-known converters are recognized via built-in registry |
| `[ModelBinder]` custom binding | Runtime behavior, not interpretable statically |
| Runtime Swashbuckle filters | Any filter that modifies the document at runtime is invisible to static analysis |
| Range of a number read from a string | With `[JsonNumberHandling]` / `NumberHandling` a number is `anyOf: [number, numeric string]`; `[Range]`, `[AllowedValues]` and the format constrain the numeric branch only. The string branch keeps the grammar System.Text.Json reads (`"+1"`, `"01"`, `"1.5e3"`), which a pattern cannot bound by value, so an out-of-range number sent as a string passes the schema and is rejected by the server |
| Dictionary keys (`propertyNames`, OpenAPI 3.1/3.2) | An approximation that is never narrower than System.Text.Json: integer keys are a digit pattern without the type's range (`"300"` passes for a `byte` key), unsigned keys also accept a leading `+` that System.Text.Json 10 rejects, and string and enum keys are not constrained. OpenAPI 3.0 has no `propertyNames` and leaves keys unconstrained |
| Serializing a library-built document into another OpenAPI version | The document is built for `OpenApiDocumentOptions.OpenApiVersion` (default 3.0) and is serialized only into that version; the CLI always builds, validates and serializes for one version |

### What the tool cannot see in the configuration

The configuration is read as source code and never run: from the entry point, along the code it runs
(a `Startup` class, the methods of the project it calls, extension methods, options classes and
`Configure<T>` / `PostConfigure<T>` registrations). Configuration that exists only when the application
runs is therefore not seen:

| Pattern | Example | Why |
|---------|---------|-----|
| `IConfiguration` and environment values | `Name = builder.Configuration["Auth:Header"]`, `Summary = Environment.GetEnvironmentVariable("API_SUMMARY")` | Value comes from `appsettings.json` / env vars at runtime |
| Values computed at startup | `Description = BuildDescription()`, `SwaggerDoc("v1", BuildInfo())` | The code that computes them is not run |
| Configuration the walk from the entry point does not reach | a class found by assembly scanning or reflection, a delegate handed to a method of another assembly, a local function nothing calls, an unsupported registration form | Only what the code from the entry point runs is read; each such call or options class gets `document.configuration-not-in-entry-point`. A configuration reached but not proved to run on every start gets `document.configuration-not-applied` — for the fields of `ApiExplorerOptions`, `api-version.setting-conditional` / `api-version.setting-not-static`; a step not proved only for lack of the inputs of binding is named in the one `source.references-incomplete` |
| Deferred forms | `Configure<OpenApiOptions>(…)` and its relatives, an `IConfigureOptions<OpenApiOptions>` / `IPostConfigureOptions<OpenApiOptions>` class, the named `Configure` of an `IConfigureNamedOptions<T>` class | Not read yet; each gives `document.configuration-not-in-entry-point`, and no value of the deferred form is applied. A class that also implements other options interfaces — of another options type, or `IPostConfigureOptions<T>` of the same `T` — has those read |
| Swashbuckle filters and `AddOpenApi` transformers | `c.OperationFilter<SecurityRequirementsFilter>()`, `o.AddDocumentTransformer<T>()` | Arbitrary code that edits the document at runtime. The one form read is an `OpenApiInfo` created and assigned to `document.Info` in a lambda given to `AddDocumentTransformer`; another form of document transformer gives `document.configuration-not-applied` with `Feature` `info`. Independently, a registered filter or transformer of any kind gives `security.requirements-may-come-from-filter` when no `AddSecurityRequirement` is read |
| Conditional configuration | `if (env.IsDevelopment()) c.AddSecurityDefinition(…)`, `UseStartup<DevStartup>()` in a branch, `Configure<SwaggerGenOptions>(dev ? ConfigureDev : ConfigureProd)`, a call after `if (x) return;`, a loop | Depends on the runtime environment. A configuration action not proved to run on every start is not applied, whichever branch it is in: one `document.configuration-not-applied` per deciding step and area. A value such an action could have decided (an earlier title, a later naming policy) is left unknown rather than guessed: the next source applies — a flag, the assembly, the default |
| The body that runs is chosen at run time | `setup.Configure(c)` on a virtual or interface receiver not created by `new` in straight code, `UseStartup<Startup>()` into a class with `Configure{Environment}Services`, `UseStartup("AssemblyName")` | None of the possible bodies is applied: `document.configuration-not-applied` at the call |
| `#if` branches | `#if DEBUG c.SwaggerDoc(…) #else c.SwaggerDoc(…) #endif` | The branch active under the symbols the assembly was built with is read; a configuration call in another branch gets `source.inactive-preprocessor-branch`. Without the symbols record in the PDB, the sources are read without symbols and any `#if` in them gives the one `source.preprocessor-symbols-unknown` |
| DI-factory registration | `services.AddScoped<ISchemeProvider>(sp => sp.GetRequiredService<X>())` | Resolved from runtime DI graph |
| Assembly-scan plugin discovery | `services.Scan(...).AddClasses(...)` | Types discovered by runtime reflection |
| Runtime interpolation | `Headers.Append($"X-{variable}", ...)` | Variable value known only at runtime |

Values written as literals (plain, verbatim, raw `"""…"""`), concatenations of literals, `const`
members of any class of the project, `nameof(...)` and interpolations of constants are read. A value
the tool recognizes but cannot compute is never dropped silently: it gives a warning, with its
`file:line` (`ExtractionDiagnostic.SourceLocation`) where the warning has a place in the source and, where
one exists, the CLI flag that sets it:

| Warning code | When | Result |
|---|---|---|
| `document.metadata-not-static` | `SwaggerDoc` info, its `Title`, `Description`, `Version`, `Summary`, `TermsOfService`, `Contact` (`Name`, `Email`, `Url`), `License` (`Name`, `Url`, `Identifier`) or `ExternalDocs` is not a creation / literal / constant | the field is not taken from `SwaggerDoc` (the next source applies); the subjects end with the flags that set it (`--title`, `--description`, `--version`, `--summary`, `--terms-of-service`, `--contact-*`, `--license-*`) |
| `document.configuration-not-in-entry-point` | a configuration call or options class of the project (`SwaggerDoc`, `AddOpenApi`, `AddSecurityDefinition`, `AddSecurityRequirement`, `AddJwtBearer`, `AddSwaggerGen` / `AddApiExplorer` with a delegate, `AddJsonOptions`, `ConfigureHttpJsonOptions`, `Configure<T>` / `PostConfigure<T>` / `ConfigureAll<T>` / `PostConfigureAll<T>`, `IConfigureOptions<T>` / `IPostConfigureOptions<T>` / `IConfigureNamedOptions<T>` for the document, JSON and API explorer options) stands in an active branch, but the walk from the entry point does not reach it (reflection or assembly scanning, a delegate handed to a method of another assembly, an uncalled local function, an unsupported registration form) — one per call or class, with or without a package reference; or the assembly references `Swashbuckle.AspNetCore.SwaggerGen` or `Microsoft.AspNetCore.OpenApi` and no configuration of that package is reached — one warning per package, named in its subjects, at the first call of the entry point named after it (`…Swagger…`, `…OpenApi…`), else the entry point. A registration of the package without a delegate (`AddSwaggerGen()`) that the walk reaches counts as configured. The package warning is not reported when that call already has its own unreached warning for the package, nor when, with the build's symbols known, a call of the package stands in an inactive `#if` branch and the check has no active candidate of its own (its place is the entry point or a method of the project, and no call of the package is left unreached); each package is checked on its own. An options class whose only registrations stand in inactive branches gets `source.inactive-preprocessor-branch` there, not this warning | the unreached configuration is not read; set the metadata with the flags |
| `document.configuration-not-applied` | the walk reached a configuration action but it is not proved to run on every start: a condition (`if`, `switch`, `?:`, a loop, `catch`, `&&` / `\|\|` / `??`, `?.`, code after a conditional exit), an unknown receiver or body, `UseStartup` into a class with environment methods or by assembly name, a registration on another collection or options name, `RemoveAll` / `Replace`, a `TryAdd…` registration, options bound to a configuration section, a delegate the tool does not read, a collection or name it cannot trace to the host's options, a body outside the compilation, a call that does not bind and fits several declarations of the project, a transformer form that is not read, options read during configuration; or, with the reason `repetition`, a converter change of a JSON context or an `AddSecurityRequirement` runs more times than the bodies the walk reads hold entries all together (nested calls that each call the next several times), or a method of the project is called in more distinct states than the tool follows for one method. The first subject is the reason: `conditional`, `unknown-receiver`, `unknown-body`, `environment-methods`, `startup-by-name`, `foreign-collection`, `foreign-name`, `unknown-applicability`, `removed`, `try-add`, `section-binding`, `unreadable-delegate`, `not-compiled`, `ambiguous-declarations`, `unreadable-transformer`, `early-read`, `repetition`. One per deciding step and area (`info`, `security`, `json` in `Feature`); a step without an area (`UseStartup` by assembly name) gives one warning with an empty `Feature` | the value is not taken from the sources; the subjects give the reason and the affected calls, the message the step and its `file:line:column`; for a repeated converter change or requirement the converters of that context or the global requirements are left out (the schemes stay), at the call from which the number of runs exceeds that size; a call not followed is not read, and the registrations made before it may be left out |
| `security.url-flag-unused` | an `--oauth-authorization-url`, `--oauth-token-url`, `--oauth-refresh-url` or `--openid-connect-url` flag names a scheme the document lacks, a scheme of another type, an OAuth 2 scheme without a flow with the field, has a value that is not a URI reference, or its scheme is omitted for another reason | the flag sets no address; the subjects give the flag, the scheme name and the reason (`no-scheme`, `other-type`, `no-flow`, `not-uri`, `scheme-omitted`), never the address; after `scheme-omitted`, a fourth subject gives the cause: the flags of the addresses still not computed (comma-separated), `value-not-computed`, `invalid-uri`, `missing-<Member>` (an error the scheme hits), `name-unknown` (an unapplied definition of the name comes first), `not-reached` (the extraction stopped at an earlier scheme) or `not-written` |
| `source.compiled-files-unconfirmed` | the PDB does not confirm the compiled files: no readable portable PDB, no match under the source root, or a partial match (a source document of the PDB has no file under the root). One per extraction | every source file under the root is read as compiled, without generated files; the subject is the reason (`no-pdb`, `no-match`, `partial-match`) |
| `source.references-incomplete` | an input the configuration types need is missing: no ASP.NET Core shared framework, a referenced `Swashbuckle.AspNetCore.SwaggerGen` / `Microsoft.AspNetCore.OpenApi` / `Microsoft.OpenApi` DLL absent or unreadable, the implicit `using` file of the build absent, the full compilation not built, or a configuration type or member that does not bind. A missing DLL of another package is not an input. One per extraction, no source location | configuration calls are recognized by name; a step that cannot be proved without binding is not applied; the subjects give the missing inputs, then the calls not applied because of them |
| `source.inactive-preprocessor-branch` | a configuration call or options-class registration stands in an `#if` / `#elif` / `#else` branch inactive under the symbols the assembly was built with. One per call, `Feature` is its area (`info`, `security`, `json`, `paths`) | the call gives no configuration |
| `source.preprocessor-symbols-unknown` | the PDB has no readable Compilation Options record, so the build's preprocessor symbols are unknown, and the compiled sources hold at least one `#if` directive: any of them may change the configuration. One per extraction; none without a directive | the sources are read without symbols, and `source.inactive-preprocessor-branch` is not reported |
| `security.scheme-not-static` | `Type`, `In`, `Name`, `Scheme` of a security scheme, or a value an OAuth2 / OpenID Connect scheme needs | the scheme is omitted, with the requirements that name it; the subjects name the `--oauth-authorization-url`, `--oauth-token-url`, `--oauth-refresh-url` or `--openid-connect-url` flag of each address not computed, and a scheme whose only unknown values are addresses those flags set is written with them |
| `json-options.non-literal-setting` | a JSON options setting is not a literal / constant, the object it is written on became unknown, or the options type is bound to neither `JsonOptions` | a scalar setting (naming policy, ignore condition, number handling) is unknown from that write until the next applied one: the ASP.NET Core default, not an earlier value; a setting on options of neither context is applied to neither; a converter the tool cannot identify, added or removed, leaves the converters of that context out until a `Clear()`. The subject is the setting. The place in the source is given for a value the walk could not follow and for a converter operation; a computed value that is not one the tool recognizes and a setting on options of neither context are reported without it |
| `security.scheme-field-not-static` | `Description` or `BearerFormat` of a security scheme | the scheme is written without the field |
| `security.requirement-not-static` | `AddSecurityRequirement(requirement)` or a lambda returning something that is not an object creation | the requirement is not written |
| `api-version.setting-not-static` | `SubstituteApiVersionInUrl` or `SubstitutionFormat` of `ApiExplorerOptions` is not a literal / constant | the setting is unknown: not substituted, or the default format; set it with `--substitute-api-version-in-url` / `--api-version-format` |
| `api-version.setting-conditional` | `SubstituteApiVersionInUrl` or `SubstitutionFormat` is assigned in code that runs only under a condition (`if`, `switch`, `?:`, a loop, `catch`, `&&` / `\|\|` / `??`, `?.`, code after a conditional exit), here or on any step of the walk to it | the setting is unknown from there until an unconditional assignment; set it with `--substitute-api-version-in-url` / `--api-version-format` |
| `api-version.substitution-not-computed` | the substitution format uses a group version specifier (`F`, `G`, `M`, `d`, `y`) or a run the tool does not compute, or the version is a group (date) version | the version stays a path parameter; set a format with `--api-version-format` |
| `security.requirements-may-come-from-filter` | a document / operation filter or transformer is registered and no `AddSecurityRequirement` is read | nothing changes; the filter may set requirements the document lacks |

A flag always wins over `SwaggerDoc` for its own field. Set document metadata the tool cannot see with `--title`, `--version`, `--description`, `--summary`, `--contact-name`,
`--contact-email`, `--contact-url`, `--license-name`, `--license-url`, `--license-identifier`,
`--terms-of-service` and `--server`; the addresses of OAuth 2 and OpenID Connect schemes with
`--oauth-authorization-url`, `--oauth-token-url`, `--oauth-refresh-url` and `--openid-connect-url`
(which also win over the code); the API version substitution with `--substitute-api-version-in-url` and
`--api-version-format`; the JSON naming policy of an application without any applied JSON setting with
`--naming-policy`. If your project relies heavily on runtime-resolved configuration,
consider a [Swashbuckle CLI tofile](https://github.com/domaindrivendev/Swashbuckle.AspNetCore/blob/master/README.md#swashbuckle-cli-tool-for-net-core)
approach which executes the assembly partially instead of analyzing it statically.

## Dependencies

| Package | Version | Purpose |
|---------|---------|---------|
| `Microsoft.OpenApi` | 3.10.2 | OpenAPI document model, JSON/YAML serialization, validation |
| `Microsoft.OpenApi.YamlReader` | 3.10.2 | Reading YAML spec files in `validate` (YAML output comes from `Microsoft.OpenApi`) |
| `System.Reflection.MetadataLoadContext` | 10.0.12 | Load DLLs without executing code, read attributes and types |
| `Microsoft.CodeAnalysis.CSharp` | 5.9.0 | Roslyn parsing and binding of the configuration sources (`LanguageVersion.Latest`, i.e. C# 14) |
| `System.CommandLine` | 2.0.12 | CLI argument parsing |

Does **not** depend on: ASP.NET Core, Swashbuckle, Entity Framework, or any infrastructure packages.

## Requirements

- .NET 10 SDK (to run the tool)
- The target assembly's build output directory with all reference DLLs (the tool needs them to resolve types)

## Building

```bash
dotnet build
dotnet test --solution DotNetOpenApiExtract.slnx
```

## License

MIT
