using AwesomeAssertions;
using DotNetOpenApiExtract.Core.Tests.Harness;
using DotNetOpenApiExtract.Core.Tests.SourceAnalysis;
using DotNetOpenApiExtract.Core.Tests.SourceAnalysis.Configuration;
using Xunit;
using static DotNetOpenApiExtract.Core.Tests.SourceAnalysis.Configuration.WalkHarness;

namespace DotNetOpenApiExtract.Core.Tests.Metadata;

/// <summary>
/// The info of the document read from the trace (ПР-6, US-9): first the choice of the document — the first
/// one declared — then each field from the first declaration of it that sets the field. An unapplied
/// declaration that could have been the first makes the choice unknown; an unapplied value before the
/// first applied one of its field makes that field unknown; after it, it changes nothing.
/// </summary>
public class InfoOnTraceTests
{
    private static readonly string SwaggerDll = ConditionalFormsFixture.Dll;

    private static readonly string OpenApiDll = TestPaths.FixtureDll("InfoTransformerApi");

    private const string OpenApiHeader = """
        using Microsoft.AspNetCore.OpenApi;
        using Microsoft.OpenApi;

        var builder = WebApplication.CreateBuilder(args);
        var flag = builder.Environment.IsDevelopment();

        """;

    [Fact]
    public void ConditionalTitleBeforeTheUnconditional_LeavesTheTitleUnknown_WithOneWarning()
    {
        var program = ProgramHeader + """
            builder.Services.AddSwaggerGen(c =>
            {
                if (flag) { c.SwaggerDoc("v1", new OpenApiInfo { Title = "A", Version = "1" }); }
                c.SwaggerDoc("v1", new OpenApiInfo { Title = "B", Version = "1" });
            });
            builder.Build().Run();
            """;

        var (document, diagnostics) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.Text(document, "/info/title").Should().NotBe("A").And.NotBe("B");
        diagnostics.NotApplied().Should().ContainSingle().Which.Feature.Should().Be("info");
    }

    [Fact]
    public void ConditionalTitleAfterTheUnconditional_ChangesNothing()
    {
        var program = ProgramHeader + """
            builder.Services.AddSwaggerGen(c =>
            {
                c.SwaggerDoc("v1", new OpenApiInfo { Title = "B", Version = "1" });
                if (flag) { c.SwaggerDoc("v1", new OpenApiInfo { Title = "A", Version = "1" }); }
            });
            builder.Build().Run();
            """;

        var (document, _) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.Text(document, "/info/title").Should().Be("B");
    }

    [Fact]
    public void ConditionalFirstDocument_MakesTheChoiceUnknown_NoFieldFromTheSource()
    {
        var program = OpenApiHeader + """
            if (flag)
            {
                builder.Services.AddOpenApi("internal", o => o.AddDocumentTransformer((document, context, ct) =>
                {
                    document.Info = new OpenApiInfo { Title = "Internal", Version = "9", Description = "Internal description" };
                    return Task.CompletedTask;
                }));
            }
            builder.Services.AddOpenApi("public", o => o.AddDocumentTransformer((document, context, ct) =>
            {
                document.Info = new OpenApiInfo { Title = "Public", Version = "2", Description = "Public description" };
                return Task.CompletedTask;
            }));
            builder.Build().Run();
            """;

        var (document, _) = TraceBuild.WithProgram(OpenApiDll, program);

        TraceBuild.Text(document, "/info/title").Should().NotBe("Internal").And.NotBe("Public");
        TraceBuild.At(document, "/info/description").Should().BeNull();
    }

    [Fact]
    public void UnconditionalDeclarationBeforeAConditionalChoice_KeepsTheDocumentAndItsFields()
    {
        var program = ProgramHeader + """
            var first = new OpenApiInfo { Title = "First", Version = "1" };
            var second = new OpenApiInfo { Title = "Second", Version = "1" };
            builder.Services.AddSwaggerGen(c =>
            {
                c.SwaggerDoc("v1", new OpenApiInfo { Title = "Kept", Version = "1", Description = "Kept description" });
                c.SwaggerDoc("v1", flag ? first : second);
            });
            builder.Build().Run();
            """;

        var (document, _) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.Text(document, "/info/title").Should().Be("Kept");
        TraceBuild.Text(document, "/info/description").Should().Be("Kept description");
    }

    [Fact]
    public void ConditionalFieldAfterTheUnconditionalDeclaration_MakesOnlyItselfUnknown()
    {
        var program = ProgramHeader + """
            builder.Services.AddSwaggerGen(c =>
            {
                c.SwaggerDoc("v1", new OpenApiInfo { Title = "Declared", Version = "1" });
                if (flag) { c.SwaggerDoc("v1", new OpenApiInfo { Description = "Conditional description" }); }
                c.SwaggerDoc("v1", new OpenApiInfo { Description = "Later description", Summary = "Later summary" });
            });
            builder.Build().Run();
            """;

        var (document, _) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.Text(document, "/info/title").Should().Be("Declared");
        TraceBuild.At(document, "/info/description").Should().BeNull();
        TraceBuild.Text(document, "/info/summary").Should().Be("Later summary");
    }

    [Fact]
    public void UnreadRegistrationBeforeTheFirstDeclaration_MakesTheChoiceUnknown()
    {
        // ПР-6 (Ф2): a registration of SwaggerGenOptions whose writes are not seen may declare the first document.
        var program = ProgramHeader + """
            Action<SwaggerGenOptions> configure = c => c.SwaggerDoc("other", new OpenApiInfo { Title = "Other", Version = "1" });
            configure = c => c.SwaggerDoc("v1", new OpenApiInfo { Title = "Unseen", Version = "1" });
            builder.Services.AddSwaggerGen(configure);
            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", new OpenApiInfo { Title = "Declared", Version = "1" }));
            builder.Build().Run();
            """;

        var (document, _) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.Text(document, "/info/title").Should().NotBe("Declared").And.NotBe("Unseen");
    }

    [Fact]
    public void UnappliedDeclarationWithAValueThatIsNotStatic_MakesThatFieldUnknown()
    {
        // ПР-6 (Ф3): the conditional declaration writes Description, though its value is not a constant; when it
        // runs it sets the field first, so the later description is unknown.
        var program = ProgramHeader + """
            var text = builder.Configuration["Description"];
            builder.Services.AddSwaggerGen(c =>
            {
                c.SwaggerDoc("v1", new OpenApiInfo { Title = "Declared", Version = "1" });
                if (flag) { c.SwaggerDoc("v1", new OpenApiInfo { Description = text }); }
                c.SwaggerDoc("v1", new OpenApiInfo { Description = "Later description" });
            });
            builder.Build().Run();
            """;

        var (document, _) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.Text(document, "/info/title").Should().Be("Declared");
        TraceBuild.At(document, "/info/description").Should().BeNull();
    }

    [Fact]
    public void UnreadRegistrationRemovedBeforeTheFirstDeclaration_LeavesTheChoiceKnown()
    {
        // ПР-5, ПР-6 (Р6): the registration whose writes are not seen is removed before the readable one; it
        // cannot declare the first document, so the title of the declared one is written.
        var program = "using Microsoft.Extensions.DependencyInjection.Extensions;\nusing Microsoft.Extensions.Options;\n" + ProgramHeader + """
            Action<SwaggerGenOptions> configure = c => c.SwaggerDoc("other", new OpenApiInfo { Title = "Other", Version = "1" });
            configure = c => c.SwaggerDoc("v1", new OpenApiInfo { Title = "Unseen", Version = "1" });
            builder.Services.AddSwaggerGen(configure);
            builder.Services.RemoveAll<IConfigureOptions<SwaggerGenOptions>>();
            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", new OpenApiInfo { Title = "Declared", Version = "1" }));
            builder.Build().Run();
            """;

        var (document, _) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.Text(document, "/info/title").Should().Be("Declared");
    }

    [Fact]
    public void UnreadRegistrationOfSwashbuckleAfterTheChoiceOfAnOpenApiDocument_DoesNotSetItsFields()
    {
        // Table of consumers «документы не смешиваются» (Р8): AddOpenApi("v1") is chosen first; a registration of
        // SwaggerGenOptions whose writes are not seen cannot set the fields of that document, so the info of
        // its transformer is written.
        var program = """
            using Microsoft.AspNetCore.OpenApi;
            using Microsoft.OpenApi;
            using Swashbuckle.AspNetCore.SwaggerGen;

            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddControllers();
            builder.Services.AddOpenApi("v1");
            Action<SwaggerGenOptions> configure = c => c.SwaggerDoc("other", new OpenApiInfo { Title = "Other", Version = "1" });
            configure = c => c.SwaggerDoc("v1", new OpenApiInfo { Title = "Unseen", Version = "1" });
            builder.Services.AddSwaggerGen(configure);
            builder.Services.AddOpenApi("v1", o => o.AddDocumentTransformer((document, context, ct) =>
            {
                document.Info = new OpenApiInfo { Title = "Built", Version = "1" };
                return Task.CompletedTask;
            }));
            var app = builder.Build();
            app.MapControllers();
            app.Run();
            """;

        var (document, _) = TraceBuild.WithProgram(TestPaths.FixtureDll("ReferencesFormsApi"), program);

        TraceBuild.Text(document, "/info/title").Should().Be("Built");
    }

    [Theory]
    [InlineData("Contact = null")]
    [InlineData("Contact = default")]
    public void UnappliedDeclarationWithANestedObjectKnownToBeAbsent_LeavesItsFieldsKnown(string member)
    {
        // ПР-6, «первое побеждает» по полю (Р10): the conditional declaration sets no field of a contact it gives
        // as absent, so the email of the later declaration is written.
        var program = ProgramHeader + """
            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", new OpenApiInfo { Title = "First", Version = "1" }));
            if (flag) { builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", new OpenApiInfo { MEMBER })); }
            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", new OpenApiInfo { Contact = new OpenApiContact { Email = "team@example.com" } }));
            builder.Build().Run();
            """.Replace("MEMBER", member);

        var (document, _) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.Text(document, "/info/contact/email").Should().Be("team@example.com");
    }

    [Fact]
    public void UnappliedDeclarationWithANestedObjectThatIsNotRead_LeavesItsFieldsUnknown()
    {
        // ПР-6 (Р10): a contact that is not a creation may set the email first — the later email is unknown.
        var program = ProgramHeader + """
            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", new OpenApiInfo { Title = "First", Version = "1" }));
            if (flag) { builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", new OpenApiInfo { Contact = Contacts.Team() })); }
            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", new OpenApiInfo { Contact = new OpenApiContact { Email = "team@example.com" } }));
            builder.Build().Run();

            static class Contacts
            {
                public static OpenApiContact Team() => new() { Email = "other@example.com" };
            }
            """;

        var (document, _) = TraceBuild.WithProgram(SwaggerDll, program);

        TraceBuild.Text(document, "/info/contact/email").Should().BeNull();
    }
}
