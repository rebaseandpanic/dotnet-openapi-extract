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

    [Fact]
    public void ConverterChanges_AreJsonWritesInExecutionOrder_AConditionalOneNotApplied()
    {
        // Table of consumers: converters are added in execution order; a conditional one is not applied (ПР-3).
        const string source = """
            var builder = WebApplication.CreateBuilder(args);
            var flag = args.Length > 0;
            builder.Services.AddControllers().AddJsonOptions(o =>
            {
                o.JsonSerializerOptions.Converters.Add(new FirstConverter());
                o.JsonSerializerOptions.Converters.Insert(0, new SecondConverter());
                if (flag) { o.JsonSerializerOptions.Converters.Add(new ThirdConverter()); }
            });
            """;
        var context = InMemory(source);

        var writes = context.Trace.Actions.Where(a => a.Action.Kind == ActionKind.FieldWrite).ToList();

        writes.Select(w => (w.Action.Field, w.Action.View.Last().Expression.ToString(), w.Verdict.Kind)).Should().Equal(
            ("JsonSerializerOptions.Converters", "new FirstConverter()", VerdictKind.Applied),
            ("JsonSerializerOptions.Converters", "new SecondConverter()", VerdictKind.Applied),
            ("JsonSerializerOptions.Converters", "new ThirdConverter()", VerdictKind.NotApplied));
        writes[2].Verdict.Reason.Should().Be(LinkReason.Conditional);
    }

    /// <summary>The counterexamples of the order of repeated helpers (Р1): converters on one alias, requirements A, B, A.</summary>
    public static TheoryData<string> RepeatedHelpers => new()
    {
        // Add, then Clear between two calls of one helper
        """
        builder.Services.AddControllers().AddJsonOptions(o => { var json = o.JsonSerializerOptions; Json.A(json); json.Converters.Clear(); Json.A(json); });
        """,
        // AddA, AddB, RemoveAt(0), AddA
        """
        builder.Services.AddControllers().AddJsonOptions(o => { var json = o.JsonSerializerOptions; Json.A(json); Json.B(json); json.Converters.RemoveAt(0); Json.A(json); });
        """,
        // the requirements A, B, A
        """
        builder.Services.AddSwaggerGen(c => { Security.A(c); Security.B(c); Security.A(c); });
        """,
    };

    [Theory]
    [MemberData(nameof(RepeatedHelpers))]
    public void ExecutionOrderOfTheFold_IsTheOrderOfTheFullExpansion(string statements)
    {
        // Р-2, ИНВ-6 (Р1): the runs a consumer of the order reads come in the order of the full expansion.
        var context = InMemory("""
            var builder = WebApplication.CreateBuilder(args);
            STATEMENTS

            static class Json
            {
                public static void A(JsonSerializerOptions options) => options.Converters.Add(new FirstConverter());
                public static void B(JsonSerializerOptions options) => options.Converters.Add(new SecondConverter());
            }

            static class Security
            {
                public static void A(SwaggerGenOptions c) => c.AddSecurityRequirement(new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference("A")] = [] });
                public static void B(SwaggerGenOptions c) => c.AddSecurityRequirement(new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference("B")] = [] });
            }
            """.Replace("STATEMENTS", statements));
        static bool Ordered(ConfigurationAction a) => a.Kind == ActionKind.FieldWrite || a.Name == "AddSecurityRequirement";

        var expanded = context.Trace.Actions.Where(a => Ordered(a.Action)).Select(a => a.Action.Node).ToList();
        var order = context.Trace.InExecutionOrder(r => Ordered(r.Action));

        expanded.Should().HaveCountGreaterThan(2);
        order.Runs.Should().NotBeNull();
        order.Runs!.Select(r => r.Action.Node).Should().Equal(expanded);
    }

    [Fact]
    public void ActionOfADeepGraph_CountsEveryPathToIt()
    {
        // Р-2 «повторный вызов читается повторно» (Р3): 64 levels, each calling the next twice — the write of
        // the leaf runs once per path, 2^63 times, a number no 64-bit count holds.
        var levels = Enumerable.Range(1, 63).Select(i => $"void Level{i:00}() {{ Level{i + 1:00}(); Level{i + 1:00}(); }}");
        var context = InMemory("var builder = WebApplication.CreateBuilder(args);\nLevel01();\n" + string.Join("\n", levels) + """

            void Level64() => builder.Services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.WriteIndented = true);
            """);

        var write = context.Trace.ConsumedActions.Should().ContainSingle(a => a.Action.Kind == ActionKind.FieldWrite).Subject;

        write.Count.Should().Be(System.Numerics.BigInteger.Pow(2, 63));
    }

    private static SourceAnalysisContext InMemory(string source)
    {
        var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest));
        var compilation = CSharpCompilation.Create("InMemory", [tree], options: new CSharpCompilationOptions(OutputKind.ConsoleApplication));
        return new SourceAnalysisContext(new SourceCompilationResult(string.Empty, compilation, [tree]), tree.GetCompilationUnitRoot());
    }
}
