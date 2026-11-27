using AwesomeAssertions;
using DotNetOpenApiExtract.Core.SourceAnalysis;
using DotNetOpenApiExtract.Core.SourceAnalysis.Configuration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace DotNetOpenApiExtract.Core.Tests.SourceAnalysis.Configuration;

/// <summary>The trace the emitter reads: the actions on their full paths, bound to the occurrence of their registration.</summary>
public class ConfigurationTraceTests
{
    [Fact]
    public void HelperCalledTwice_GivesTwoRegistrationOccurrences_AndANestedWriteKeepsItsOwn()
    {
        // Edge cases of the spec: a method of the project called from several places is read at each call
        // with its arguments — two calls of a helper are two sets of actions; a nested helper writing into
        // the serializer options belongs to the registration the object came from (Р-3).
        const string source = """
            var builder = WebApplication.CreateBuilder(args);
            Add(builder.Services);
            Add(builder.Services);

            static void Add(IServiceCollection services) =>
                services.AddControllers().AddJsonOptions(o => Json.Apply(o.JsonSerializerOptions));

            static class Json
            {
                public static void Apply(JsonSerializerOptions options) => options.WriteIndented = true;
            }
            """;
        var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest));
        var compilation = CSharpCompilation.Create("Occurrences", [tree], options: new CSharpCompilationOptions(OutputKind.ConsoleApplication));
        var context = new SourceAnalysisContext(new SourceCompilationResult(string.Empty, compilation, [tree]), tree.GetCompilationUnitRoot());
        var registration = tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>()
            .Single(i => i.Expression is MemberAccessExpressionSyntax { Name.Identifier.Text: "AddJsonOptions" });
        var calls = tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>()
            .Where(i => i.Expression is IdentifierNameSyntax { Identifier.Text: "Add" })
            .ToList();

        var writes = context.Trace.Actions.Where(a => a.Action.Kind == ActionKind.FieldWrite).ToList();

        writes.Should().HaveCount(2);
        writes.Select(w => w.Registration!.Registration).Should().AllSatisfy(r => r.Should().BeSameAs(registration));
        writes.Select(w => w.Registration!.CallPath.Single()).Should().Equal(calls[0], calls[1]);
    }
}
