using AwesomeAssertions;
using DotNetOpenApiExtract.Core.Diagnostics;
using DotNetOpenApiExtract.Core.Tests.SourceAnalysis;
using DotNetOpenApiExtract.Core.Tests.SourceAnalysis.Configuration;
using Xunit;
using static DotNetOpenApiExtract.Core.Tests.SourceAnalysis.Configuration.WalkHarness;

namespace DotNetOpenApiExtract.Core.Tests.Security;

/// <summary>
/// The security of the document read from the trace of the configuration: the schemes and requirements a
/// form of the configuration sets reach the document when the walk proves it runs, and stay out of it,
/// with one warning, when it does not (US-2, US-3, US-4, US-9, ПР-4…ПР-6).
/// </summary>
public class SecurityOnTraceTests
{
    private static readonly string Dll = ConditionalFormsFixture.Dll;

    // =========================================================================
    // Startup chosen by the environment (M038)
    // =========================================================================

    [Fact]
    public void StartupWithEnvironmentMethods_GivesNoValueOfEitherAndOneWarningNamingBoth()
    {
        var (document, diagnostics) = TraceBuild.Fixture("StartupEnvironmentApi");

        TraceBuild.SchemeNames(document).Should().NotContain(["Key", "DevKey"]);
        var warning = diagnostics.NotApplied().Should().ContainSingle().Subject;
        warning.SourceLocation.Should().Be(TraceBuild.Line("StartupEnvironmentApi", "Program.cs", "UseStartup<Startup>()"));
        warning.Subjects[0].Should().Be("environment-methods");
        warning.Subjects.Should().Contain(["ConfigureServices", "ConfigureDevelopmentServices"]);
    }

    [Fact]
    public void StartupChosenInBranches_GivesNoValueOfEitherAndAWarningOnEachBranch()
    {
        var (document, diagnostics) = TraceBuild.Fixture("StartupBranchApi");

        TraceBuild.SchemeNames(document).Should().NotContain(["DevStartupKey", "ProdStartupKey"]);
        var warnings = diagnostics.NotApplied();
        warnings.Should().OnlyContain(d => d.Subjects[0] == "conditional");
        var dev = int.Parse(TraceBuild.Line("StartupBranchApi", "Program.cs", "UseStartup<DevStartup>").Split(':')[1]);
        var prod = int.Parse(TraceBuild.Line("StartupBranchApi", "Program.cs", "UseStartup<ProdStartup>").Split(':')[1]);
        warnings.Select(d => int.Parse(d.SourceLocation!.Split(':')[1])).Distinct().Should().HaveCount(2)
            .And.Contain(l => l < dev && dev - l <= 2)
            .And.Contain(l => l < prod && prod - l <= 2);
    }

    // =========================================================================
    // Receivers of unknown and known exact type (M040)
    // =========================================================================

    [Fact]
    public void VirtualCalls_ReadTheBodyOfAKnownExactTypeOnly()
    {
        var (document, diagnostics) = TraceBuild.Fixture("ReceiverFormsApi");

        // Unknown exact type, directly and as a method group: no body is chosen.
        TraceBuild.SchemeNames(document).Should().NotContain(["R_UnknownDirect", "R_UnknownGroup"]);
        diagnostics.NotApplied().Where(d => d.Subjects[0] == "unknown-receiver").Should().HaveCount(2);
        // The overriding body of a type created in a straight line or sealed, directly and as a group.
        TraceBuild.Text(document, "/components/securitySchemes/R_Created/name").Should().Be("X-R-Created-Override");
        TraceBuild.Text(document, "/components/securitySchemes/R_SealedDirect/name").Should().Be("X-R-SealedDirect-Override");
        TraceBuild.Text(document, "/components/securitySchemes/R_SealedGroup/name").Should().Be("X-R-SealedGroup-Override");
        // A static method group.
        TraceBuild.Text(document, "/components/securitySchemes/R_StaticGroup/name").Should().Be("X-R-StaticGroup");
    }

    // =========================================================================
    // Delegate variables (M042)
    // =========================================================================

    [Theory]
    [InlineData("F_DelegateLambda")]
    [InlineData("F_DelegateAnonymous")]
    [InlineData("F_DelegateGroup")]
    [InlineData("F_DelegateHelper")]
    [InlineData("F_DelegateHelperAnonymous")]
    [InlineData("F_DelegateHelperGroup")]
    [InlineData("F_DelegateChain")]
    public void DelegateVariableWithOneValue_IsRead(string scheme)
    {
        // (а) a lambda, an anonymous method and a method group, in the entry point and in a helper;
        // (г) a chain of ten variables in one body.
        var (document, _) = TraceBuild.Fixture("TraversalFormsApi");

        TraceBuild.Text(document, $"/components/securitySchemes/{scheme}/name").Should().Be($"X-{scheme.Replace('_', '-')}");
        TraceBuild.Requirements(document).Should().Contain(r => r.Contains(scheme));
    }

    private const string StraightDelegate = """
        Action<SwaggerGenOptions> configure = c => c.AddSecurityDefinition("D_Straight", Scheme("X-D-Straight"));
        builder.Services.AddSwaggerGen(configure);
        builder.Build().Run();
        """;

    public static TheoryData<string> DelegateWrittenAgain => new()
    {
        """
        Action<SwaggerGenOptions> configure = c => c.AddSecurityDefinition("D_Written", Scheme("X-D-Written"));
        configure = c => c.AddSecurityDefinition("D_Written", Scheme("X-D-Other"));
        builder.Services.AddSwaggerGen(configure); // registration
        builder.Build().Run();
        """,
        """
        Action<SwaggerGenOptions> configure = c => c.AddSecurityDefinition("D_Written", Scheme("X-D-Written"));
        configure += c => c.AddSecurityDefinition("D_Written", Scheme("X-D-Other"));
        builder.Services.AddSwaggerGen(configure); // registration
        builder.Build().Run();
        """,
        """
        Action<SwaggerGenOptions> configure = c => c.AddSecurityDefinition("D_Written", Scheme("X-D-Written"));
        Replace(out configure);
        builder.Services.AddSwaggerGen(configure); // registration
        builder.Build().Run();
        static void Replace(out Action<SwaggerGenOptions> a) => a = c => c.AddSecurityDefinition("D_Written", Scheme("X-D-Other"));
        """,
        // (в) a write through ref and through a ref alias
        """
        Action<SwaggerGenOptions> configure = c => c.AddSecurityDefinition("D_Written", Scheme("X-D-Written"));
        Change(ref configure);
        builder.Services.AddSwaggerGen(configure); // registration
        builder.Build().Run();
        static void Change(ref Action<SwaggerGenOptions> a) => a = c => c.AddSecurityDefinition("D_Written", Scheme("X-D-Other"));
        """,
        """
        Action<SwaggerGenOptions> configure = c => c.AddSecurityDefinition("D_Written", Scheme("X-D-Written"));
        ref var alias = ref configure;
        alias = c => c.AddSecurityDefinition("D_Written", Scheme("X-D-Other"));
        builder.Services.AddSwaggerGen(configure); // registration
        builder.Build().Run();
        """,
    };

    [Fact]
    public void DelegateVariableWithOneValue_WithoutPdb_IsRead()
    {
        // (б) without the PDB the variable has no symbol: the one straight form is still read.
        var (document, diagnostics) = TraceBuild.WithProgramWithoutPdb(Dll, ProgramHeader + StraightDelegate + SchemeFactory);

        TraceBuild.SchemeNames(document).Should().Contain("D_Straight");
        diagnostics.NotApplied().Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(DelegateWrittenAgain))]
    public void DelegateVariableWrittenAgain_GivesNoSchemeAndOneWarningAtTheRegistration(string statements)
    {
        var program = ProgramHeader + statements + SchemeFactory;

        foreach (var (document, diagnostics) in new[] { TraceBuild.WithProgram(Dll, program), TraceBuild.WithProgramWithoutPdb(Dll, program) })
        {
            TraceBuild.SchemeNames(document).Should().NotContain("D_Written");
            // ПР-9 (Р9): one warning per area the options of the registration set, at the registration.
            diagnostics.NotApplied().Select(d => (d.SourceLocation, d.Feature)).Should().BeEquivalentTo(
                [(ProgramLine(program, "// registration"), "info"), (ProgramLine(program, "// registration"), "security")]);
        }
    }

    // =========================================================================
    // The service collection of the host (M043)
    // =========================================================================

    [Theory]
    [InlineData("F_ServicesAlias")]
    [InlineData("F_BuilderExtension")]
    [InlineData("F_CollectionParameter")]
    [InlineData("F_HostConfigureServices")]
    public void HostCollectionReachedAnotherWay_GivesTheSchemeOfTheRegistration(string scheme)
    {
        var (document, _) = TraceBuild.Fixture("TraversalFormsApi");

        TraceBuild.Text(document, $"/components/securitySchemes/{scheme}/type").Should().Be("apiKey");
        TraceBuild.Text(document, $"/components/securitySchemes/{scheme}/in").Should().Be("header");
        TraceBuild.Text(document, $"/components/securitySchemes/{scheme}/name").Should().Be($"X-{scheme.Replace('_', '-')}");
    }

    // =========================================================================
    // The winner of the schemes and the requirements (M051)
    // =========================================================================

    [Fact]
    public void DefinitionsInIfAndElse_GiveNeitherAndTwoWarnings()
    {
        var program = ProgramHeader + """
            builder.Services.AddSwaggerGen(c =>
            {
                if (flag) { c.AddSecurityDefinition("A", Scheme("X-A")); } // if branch
                else { c.AddSecurityDefinition("B", Scheme("X-B")); } // else branch
                c.AddSecurityDefinition("Unconditional", Scheme("X-U"));
            });
            builder.Build().Run();
            """ + SchemeFactory;

        var (document, diagnostics) = TraceBuild.WithProgram(Dll, program);

        TraceBuild.SchemeNames(document).Should().NotContain(["A", "B"]).And.Contain("Unconditional");
        diagnostics.NotApplied().Should().HaveCount(2).And.OnlyContain(d => d.Feature == "security");
        diagnostics.NotApplied().Select(d => d.SourceLocation).Should()
            .BeEquivalentTo([ProgramLine(program, "// if branch"), ProgramLine(program, "// else branch")]);
    }

    [Fact]
    public void UnappliedDefinitionBeforeTheApplied_MakesTheNameUnknown_AfterIt_ChangesNothing()
    {
        var program = ProgramHeader + """
            builder.Services.AddSwaggerGen(c =>
            {
                if (flag) { c.AddSecurityDefinition("First", Scheme("X-Conditional")); }
                c.AddSecurityDefinition("First", Scheme("X-Unconditional"));
                c.AddSecurityDefinition("Second", Scheme("X-Unconditional"));
                if (flag) { c.AddSecurityDefinition("Second", Scheme("X-Conditional")); }
            });
            builder.Build().Run();
            """ + SchemeFactory;

        var (document, diagnostics) = TraceBuild.WithProgram(Dll, program);

        TraceBuild.SchemeNames(document).Should().NotContain("First");
        TraceBuild.Text(document, "/components/securitySchemes/Second/name").Should().Be("X-Unconditional");
        diagnostics.OfCode(ExtractionDiagnosticCodes.SecurityDuplicateScheme).Should().BeEmpty();
    }

    [Fact]
    public void JwtBearer_GoesBeforeTheExplicitDefinitions()
    {
        var program = ProgramHeader + """
            if (flag) { builder.Services.AddAuthentication().AddJwtBearer("Conditional", o => { }); }
            builder.Services.AddAuthentication().AddJwtBearer("Applied", o => { });
            builder.Services.AddSwaggerGen(c =>
            {
                c.AddSecurityDefinition("Conditional", Scheme("X-Conditional"));
                c.AddSecurityDefinition("Applied", Scheme("X-Applied"));
            });
            builder.Build().Run();
            """ + SchemeFactory;

        var (document, diagnostics) = TraceBuild.WithProgram(Dll, program);

        // An unapplied AddJwtBearer("X") before the explicit X: X is unknown.
        TraceBuild.SchemeNames(document).Should().NotContain("Conditional");
        // An applied AddJwtBearer("X") wins over the explicit X, which gives the warning of a duplicate.
        TraceBuild.Text(document, "/components/securitySchemes/Applied/type").Should().Be("http");
        diagnostics.OfCode(ExtractionDiagnosticCodes.SecurityDuplicateScheme).Should().ContainSingle()
            .Which.Subjects.Should().Equal("Applied");
    }

    [Fact]
    public void UnappliedRequirement_IsNotAdded_TheOthersKeepTheirGroups()
    {
        var program = ProgramHeader + """
            builder.Services.AddSwaggerGen(c =>
            {
                c.AddSecurityDefinition("A", Scheme("X-A"));
                c.AddSecurityDefinition("B", Scheme("X-B"));
                c.AddSecurityDefinition("C", Scheme("X-C"));
                c.AddSecurityRequirement(document => new OpenApiSecurityRequirement
                {
                    [new OpenApiSecuritySchemeReference("A", document)] = [],
                    [new OpenApiSecuritySchemeReference("B", document)] = [],
                });
                if (flag)
                {
                    c.AddSecurityRequirement(document => new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference("C", document)] = [] });
                }
                c.AddSecurityRequirement(document => new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference("B", document)] = [] });
            });
            builder.Build().Run();
            """ + SchemeFactory;

        var (document, _) = TraceBuild.WithProgram(Dll, program);

        TraceBuild.Requirements(document).Select(r => string.Join("+", r)).Should().Equal("A+B", "B");
    }

    // =========================================================================
    // Registrations (M063, M106)
    // =========================================================================

    [Fact]
    public void TryAddEnumerable_IsNotApplied_TheDefinitionsBeforeItStay()
    {
        var (document, diagnostics) = TraceBuild.Fixture("RegistrationScopeApi");

        TraceBuild.SchemeNames(document).Should().NotContain("S_TryAdded").And.Contain("S_BeforeTryAdd");
        diagnostics.NotApplied().Should().ContainSingle(d => d.Subjects[0] == "try-add")
            .Which.SourceLocation.Should().Be(TraceBuild.Line("RegistrationScopeApi", "Program.cs", "TryAddEnumerable("));
    }

    [Fact]
    public void RemoveAll_DropsTheSetReadBeforeIt_AndNotAfter()
    {
        var (document, _) = TraceBuild.Fixture("RegistrationScopeApi");

        TraceBuild.SchemeNames(document).Should().NotContain("S_BeforeRemoveAll").And.Contain("S_AfterRemoveAll");
    }

    [Fact]
    public void Replace_DropsTheSetReadBeforeIt_AndLeavesAnotherOptionsType()
    {
        var (document, _) = TraceBuild.Fixture("ReplaceScopeApi");

        TraceBuild.SchemeNames(document).Should().NotContain("S_BeforeReplace").And.Contain("S_AfterReplace");
        // The JSON of the controllers, set before the command, is another options type.
        ConfigFormsBuild.At(document, "/components/schemas/ItemDto/properties/item_id").Should().NotBeNull();
    }

    [Theory]
    [InlineData("F_AddTransient")]
    [InlineData("F_AddSingleton")]
    [InlineData("F_AddScoped")]
    [InlineData("F_ConfigureOptions")]
    [InlineData("F_PostConfigureClass")]
    public void OptionsClassRegistration_AppliesTheBodyOfTheClass(string scheme)
    {
        // (в) AddTransient, AddSingleton, AddScoped and ConfigureOptions; (д) IPostConfigureOptions.
        var (document, _) = TraceBuild.Fixture("TraversalFormsApi");

        TraceBuild.Text(document, $"/components/securitySchemes/{scheme}/name").Should().Be($"X-{scheme.Replace('_', '-')}");
    }

    [Fact]
    public void ForeignCollection_DoesNotAffectTheWinner_UntrackedCollection_MakesTheNameUnknown()
    {
        // (г) a registration on new ServiceCollection() is proved to be another collection; one on a collection
        // of untracked origin may reach the host's.
        var program = ProgramHeader + """
            new ServiceCollection().AddSwaggerGen(c => c.AddSecurityDefinition("S", Scheme("X-Foreign")));
            builder.Services.AddSwaggerGen(c => c.AddSecurityDefinition("S", Scheme("X-Host")));
            IServiceCollection untracked = Collections.Of(builder);
            untracked.AddSwaggerGen(c => c.AddSecurityDefinition("T", Scheme("X-Untracked")));
            builder.Services.AddSwaggerGen(c => c.AddSecurityDefinition("T", Scheme("X-Host")));
            builder.Build().Run();

            static class Collections
            {
                public static IServiceCollection Of(WebApplicationBuilder b) => b.Services;
            }
            """;

        var (document, diagnostics) = TraceBuild.WithProgram(Dll, program);

        TraceBuild.Text(document, "/components/securitySchemes/S/name").Should().Be("X-Host");
        TraceBuild.SchemeNames(document).Should().NotContain("T");
        diagnostics.NotApplied().Select(d => d.Subjects[0]).Should().BeEquivalentTo(["foreign-collection", "unknown-applicability"]);
    }

    [Fact]
    public void PostConfigureBeforeConfigure_TheConfigureDefinitionWins()
    {
        // (е) the phase of PostConfigure is after every Configure, whatever the order of the calls.
        var program = ProgramHeader + """
            builder.Services.PostConfigure<SwaggerGenOptions>(c => c.AddSecurityDefinition("S", Scheme("X-Post")));
            builder.Services.Configure<SwaggerGenOptions>(c => c.AddSecurityDefinition("S", Scheme("X-Configure")));
            builder.Build().Run();
            """ + SchemeFactory;

        var (document, diagnostics) = TraceBuild.WithProgram(Dll, program);

        TraceBuild.Text(document, "/components/securitySchemes/S/name").Should().Be("X-Configure");
        diagnostics.OfCode(ExtractionDiagnosticCodes.SecurityDuplicateScheme).Should().ContainSingle()
            .Which.Subjects.Should().Equal("S");
    }

    // =========================================================================
    // A repeated call is read again (Р-2, Ф1)
    // =========================================================================

    [Fact]
    public void HelperCalledTwiceWithTheSameArguments_DefinesItsSchemeTwice()
    {
        // Р-2: the second call of the helper runs its definition again — the duplicate of the name is reported,
        // and its requirement is added at each call.
        var program = ProgramHeader + """
            Setup.Add(builder.Services);
            Setup.Add(builder.Services);
            builder.Build().Run();

            static class Setup
            {
                public static void Add(IServiceCollection services) => services.AddSwaggerGen(c =>
                {
                    c.AddSecurityDefinition("S", Scheme("X-S"));
                    c.AddSecurityRequirement(document => new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference("S", document)] = [] });
                });
            }
            """;

        var (document, diagnostics) = TraceBuild.WithProgram(Dll, program);

        TraceBuild.Text(document, "/components/securitySchemes/S/name").Should().Be("X-S");
        diagnostics.OfCode(ExtractionDiagnosticCodes.SecurityDuplicateScheme).Should().ContainSingle()
            .Which.Subjects.Should().Equal("S");
        TraceBuild.Requirements(document).Select(r => string.Join("+", r)).Should().Equal("S", "S");
    }

    [Fact]
    public void UnreadRegistrationBeforeADefinition_MakesTheNameUnknown()
    {
        // ПР-6 (Ф2): a registration whose writes are not seen may define any name; before the first applied
        // definition of S it makes S unknown.
        var program = ProgramHeader + """
            Action<SwaggerGenOptions> configure = c => c.AddSecurityDefinition("Other", Scheme("X-Other"));
            configure = c => c.AddSecurityDefinition("S", Scheme("X-Other"));
            builder.Services.AddSwaggerGen(configure);
            builder.Services.AddSwaggerGen(c => c.AddSecurityDefinition("S", Scheme("X-S")));
            builder.Build().Run();
            """ + SchemeFactory;

        var (document, _) = TraceBuild.WithProgram(Dll, program);

        TraceBuild.SchemeNames(document).Should().NotContain("S");
    }

    [Fact]
    public void UnappliedDefinitionOfANameThatIsNotAConstant_MakesEveryLaterNameUnknown()
    {
        // ПР-6 (Ф4): the conditional definition may take any name first — S defined after it is unknown; a name
        // decided before it stays.
        var program = ProgramHeader + """
            var name = builder.Configuration["Scheme"];
            builder.Services.AddSwaggerGen(c =>
            {
                c.AddSecurityDefinition("Before", Scheme("X-Before"));
                if (flag) { c.AddSecurityDefinition(name, Scheme("X-Any")); }
                c.AddSecurityDefinition("S", Scheme("X-S"));
            });
            builder.Build().Run();
            """ + SchemeFactory;

        var (document, _) = TraceBuild.WithProgram(Dll, program);

        TraceBuild.SchemeNames(document).Should().Contain("Before").And.NotContain("S");
    }

    [Fact]
    public void SchemeLeftUnknown_IsNotParsed_AndDoesNotStopTheDocument()
    {
        // ПР-6 (Ф5): the conditional S comes first, so S is unknown; the unconditional OpenID Connect S without
        // its URL would be an error of extraction, but it is not in the document.
        var program = ProgramHeader + """
            builder.Services.AddSwaggerGen(c =>
            {
                if (flag) { c.AddSecurityDefinition("S", Scheme("X-S")); }
                c.AddSecurityDefinition("S", new OpenApiSecurityScheme { Type = SecuritySchemeType.OpenIdConnect });
                c.AddSecurityDefinition("Kept", Scheme("X-Kept"));
            });
            builder.Build().Run();
            """ + SchemeFactory;

        var (document, _) = TraceBuild.WithProgram(Dll, program);

        TraceBuild.SchemeNames(document).Should().Equal("Kept");
    }

    [Fact]
    public void NamedArgumentInItsPosition_KeepsThePositionsOfTheOthers()
    {
        // ПР-7 «аргумент — в момент вызова» (Ф7): header: is named in its own position, so "X-Third" is the
        // third parameter, not the second.
        var program = ProgramHeader + """
            Setup.Add(builder.Services, header: "X-Second", "Third");
            builder.Build().Run();

            static class Setup
            {
                public static void Add(IServiceCollection services, string header, string name) =>
                    services.AddSwaggerGen(c => c.AddSecurityDefinition(name, new OpenApiSecurityScheme
                    {
                        Type = SecuritySchemeType.ApiKey,
                        In = ParameterLocation.Header,
                        Name = header,
                    }));
            }
            """;

        var (document, _) = TraceBuild.WithProgram(Dll, program);

        TraceBuild.Text(document, "/components/securitySchemes/Third/name").Should().Be("X-Second");
    }

    [Fact]
    public void UnappliedJwtBearerOfANameThatIsNotAConstant_MakesTheLaterNamesUnknown()
    {
        // ПР-6 (Ф8): the conditional AddJwtBearer may register any name, not Bearer: the later Bearer and X are
        // unknown, a name decided before it stays.
        var program = ProgramHeader + """
            var name = builder.Configuration["Scheme"];
            builder.Services.AddAuthentication().AddJwtBearer("Before", o => { });
            if (flag) { builder.Services.AddAuthentication().AddJwtBearer(name, o => { }); }
            builder.Services.AddAuthentication().AddJwtBearer(o => { });
            builder.Services.AddSwaggerGen(c => c.AddSecurityDefinition("X", Scheme("X-X")));
            builder.Build().Run();
            """ + SchemeFactory;

        var (document, _) = TraceBuild.WithProgram(Dll, program);

        TraceBuild.SchemeNames(document).Should().Equal("Before");
    }

    [Fact]
    public void NestedValuesOfASchemeInAHelper_AreTheArgumentsOfItsCall()
    {
        // ПР-7 «аргумент — в момент вызова» (Ф15): the URL of a flow and the description of a scope come from
        // the parameters of the helper.
        var program = ProgramHeader + """
            Setup.Add(builder.Services, "https://login.example.com/authorize", "Read the items");
            builder.Build().Run();

            static class Setup
            {
                public static void Add(IServiceCollection services, string url, string text) =>
                    services.AddSwaggerGen(c => c.AddSecurityDefinition("OAuth", new OpenApiSecurityScheme
                    {
                        Type = SecuritySchemeType.OAuth2,
                        Flows = new OpenApiOAuthFlows
                        {
                            Implicit = new OpenApiOAuthFlow
                            {
                                AuthorizationUrl = new Uri(url),
                                Scopes = new Dictionary<string, string> { ["items.read"] = text },
                            },
                        },
                    }));
            }
            """;

        var (document, _) = TraceBuild.WithProgram(Dll, program);

        TraceBuild.Text(document, "/components/securitySchemes/OAuth/flows/implicit/authorizationUrl").Should().Be("https://login.example.com/authorize");
        TraceBuild.Text(document, "/components/securitySchemes/OAuth/flows/implicit/scopes/items.read").Should().Be("Read the items");
    }

    [Fact]
    public void RequirementsOfAHelperCalledAroundAnother_KeepTheOrderOfTheirRuns()
    {
        // Р-2, ИНВ-6 (Р1): each run adds its requirement in the order it runs — A, B, A in the array.
        var program = ProgramHeader + """
            builder.Services.AddSwaggerGen(c =>
            {
                c.AddSecurityDefinition("A", Scheme("X-A"));
                c.AddSecurityDefinition("B", Scheme("X-B"));
                Setup.A(c);
                Setup.B(c);
                Setup.A(c);
            });
            builder.Build().Run();

            static class Setup
            {
                public static void A(SwaggerGenOptions c) =>
                    c.AddSecurityRequirement(document => new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference("A", document)] = [] });
                public static void B(SwaggerGenOptions c) =>
                    c.AddSecurityRequirement(document => new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference("B", document)] = [] });
            }
            """;

        var (document, _) = TraceBuild.WithProgram(Dll, program);

        TraceBuild.Requirements(document).Should().BeEquivalentTo(new[] { new[] { "A" }, new[] { "B" }, new[] { "A" } },
            o => o.WithStrictOrdering());
    }

    [Fact]
    public void RequirementRepeatedBeyondTheSizeOfTheTrace_IsNotWritten_AndTheSchemesAre()
    {
        // Решение ведущего по Р1: ten levels, each calling the next four times, the leaf defines G and requires
        // it — 4^9 runs, more than the bodies of the trace hold entries. The order is not unfolded: no global
        // requirement, the scheme G, one warning of the security with «repetition» at the call of Level07, the
        // deepest body in which the leaf runs more times than that size (4^3 = 64 against about 45 entries).
        var levels = Enumerable.Range(1, 9).Select(i =>
            $"void Level{i:00}() {{ Level{i + 1:00}(); Level{i + 1:00}(); Level{i + 1:00}(); Level{i + 1:00}(); }} // level {i:00}");
        var program = ProgramHeader + "Level01();\nbuilder.Build().Run();\n\n" + string.Join("\n", levels) + "\n" + """
            void Level10()
            {
                builder.Services.AddSwaggerGen(c =>
                {
                    c.AddSecurityDefinition("G", Scheme("X-G"));
                    c.AddSecurityRequirement(document => new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference("G", document)] = [] });
                });
            }
            """;

        var (document, diagnostics) = TraceBuild.WithProgram(Dll, program);

        TraceBuild.SchemeNames(document).Should().Equal("G");
        TraceBuild.Requirements(document).Should().BeEmpty();
        var warning = diagnostics.NotApplied().Should().ContainSingle(TraceBuild.Seen(diagnostics)).Subject;
        warning.Feature.Should().Be("security");
        warning.Subjects.Should().Equal("repetition", "AddSecurityRequirement");
        warning.SourceLocation.Should().Be(ProgramLine(program, "// level 07"));
        diagnostics.Should().NotContain(d => d.Code == ExtractionDiagnosticCodes.SecurityRequirementsMayComeFromFilter);
    }

    [Fact]
    public void HelperCalledWithTwoConstantsOfOneName_DefinesTheValueOfEach()
    {
        // ПР-7 «аргумент — в момент вызова» (Р2): two methods pass a constant of the same name and of other
        // values to one helper; each call defines the name its constant holds.
        var program = ProgramHeader + """
            Setup.First(builder.Services);
            Setup.Second(builder.Services);
            builder.Build().Run();

            static class Setup
            {
                public static void First(IServiceCollection services)
                {
                    const string name = "First";
                    Shared.Add(services, name);
                }

                public static void Second(IServiceCollection services)
                {
                    const string name = "Second";
                    Shared.Add(services, name);
                }
            }

            static class Shared
            {
                public static void Add(IServiceCollection services, string name) =>
                    services.AddSwaggerGen(c => c.AddSecurityDefinition(name, Scheme("X-Shared")));
            }
            """;

        var (document, diagnostics) = TraceBuild.WithProgram(Dll, program);

        TraceBuild.SchemeNames(document).Should().BeEquivalentTo(["First", "Second"]);
        diagnostics.Should().NotContain(d => d.Code == ExtractionDiagnosticCodes.SecurityDuplicateScheme);
    }

    [Theory]
    [InlineData("if (flag) { builder.Services.AddAuthentication().AddJwtBearer(ConfigureJwt); }")]
    [InlineData("Action<Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerOptions> configure = ConfigureJwt; if (flag) { builder.Services.AddAuthentication().AddJwtBearer(configure); }")]
    [InlineData("if (flag) { Setup.Jwt(builder.Services, \"Partner\"); }")]
    public void ConditionalJwtBearerOfAKnownName_LeavesTheOtherNamesKnown(string statements)
    {
        // ПР-6 (Р5): the overload with one argument registers Bearer whatever the delegate is written as, and a
        // name a helper receives is the argument of its call — the conditional registration leaves that one
        // name unknown, the independent ApiKey stays.
        var program = ProgramHeader + statements + """

            builder.Services.AddSwaggerGen(c => c.AddSecurityDefinition("ApiKey", Scheme("X-Api-Key")));
            builder.Build().Run();

            static void ConfigureJwt(Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerOptions options) { }

            static class Setup
            {
                public static void Jwt(IServiceCollection services, string scheme) =>
                    services.AddAuthentication().AddJwtBearer(scheme, o => { });
            }
            """;

        var (document, _) = TraceBuild.WithProgram(Dll, program);

        TraceBuild.SchemeNames(document).Should().Equal("ApiKey");
    }

    [Fact]
    public void UnreadRegistrationRemovedBeforeADefinition_LeavesTheNameKnown()
    {
        // ПР-5, ПР-6 (Р6): RemoveAll takes the registration whose writes are not seen out of the options before
        // the readable one is made; it cannot define S, which stays.
        var program = "using Microsoft.Extensions.DependencyInjection.Extensions;\nusing Microsoft.Extensions.Options;\n" + ProgramHeader + """
            Action<SwaggerGenOptions> configure = c => c.AddSecurityDefinition("Other", Scheme("X-Other"));
            configure = c => c.AddSecurityDefinition("S", Scheme("X-Other"));
            builder.Services.AddSwaggerGen(configure);
            builder.Services.RemoveAll<IConfigureOptions<SwaggerGenOptions>>();
            builder.Services.AddSwaggerGen(c => c.AddSecurityDefinition("S", Scheme("X-S")));
            builder.Build().Run();
            """;

        var (document, _) = TraceBuild.WithProgram(Dll, program);

        TraceBuild.Text(document, "/components/securitySchemes/S/name").Should().Be("X-S");
    }
}
