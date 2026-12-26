using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using PrismRag.Fixtures.Violations;

namespace PrismRag.ArchitectureTests;

/// <summary>The assemblies and folders the rules are applied to.</summary>
internal static partial class Product
{
    private static readonly string[] _notProduct = ["ArchitectureTests", "FrameworkProbe", "Fixtures", "Testing", "Conformance", ".Tests", ".E2E"];

    /// <summary>Every product assembly beside the tests: the building blocks, the modules, the plugins and the hosts.</summary>
    public static IReadOnlyList<Assembly> Assemblies { get; } =
        [.. Directory.GetFiles(AppContext.BaseDirectory, "PrismRag.*.dll")
            .Select(Path.GetFileNameWithoutExtension)
            .OfType<string>()
            .Where(name => !_notProduct.Any(part => name.Contains(part, StringComparison.Ordinal)))
            .Order(StringComparer.Ordinal)
            .Select(Assembly.Load)];

    public static IReadOnlyList<AssemblyNode> Nodes { get; } = [.. Assemblies.Select(AssemblyNode.Of)];

    public static string SolutionRoot { get; } = FindSolutionRoot();

    public static Assembly Named(string name) => Assemblies.Single(assembly => assembly.GetName().Name == name);

    /// <summary>The pre-release packages a project resolves although it is not on the list of projects that may.</summary>
    public static IReadOnlyList<string> PreviewViolations(string project, string lockFileJson, IReadOnlyCollection<string> allowedProjects)
    {
        if (allowedProjects.Contains(project))
        {
            return [];
        }

        using var document = JsonDocument.Parse(lockFileJson);
        return [.. document.RootElement.GetProperty("dependencies").EnumerateObject()
            .SelectMany(framework => framework.Value.EnumerateObject())
            .Where(package => package.Value.GetProperty("type").GetString() != "Project")
            .Select(package => (Id: package.Name, Version: package.Value.TryGetProperty("resolved", out var resolved) ? resolved.GetString() ?? string.Empty : string.Empty))
            .Where(package => package.Version.Contains('-', StringComparison.Ordinal))
            // The suite's own components (Prism Gateway) are pre-release until they are published; they come from the local feed.
            .Where(package => !package.Id.StartsWith("PrismAI.", StringComparison.Ordinal))
            .Select(package => $"{project} resolves the pre-release package {package.Id} {package.Version}.")
            .Distinct(StringComparer.Ordinal)];
    }

    /// <summary>The test classes of a source file that name no tier although their project has no default tier.</summary>
    public static IReadOnlyList<string> TestClassesWithoutCategory(string fileName, string source)
    {
        var classes = ClassDeclaration().Matches(source);
        var violations = new List<string>();

        for (var index = 0; index < classes.Count; index++)
        {
            var declaration = classes[index];
            var body = source[declaration.Index..(index + 1 < classes.Count ? classes[index + 1].Index : source.Length)];
            var isTestClass = body.Contains("[Fact", StringComparison.Ordinal) || body.Contains("[Theory", StringComparison.Ordinal);

            if (isTestClass && !declaration.Groups["abstract"].Success && !declaration.Groups["attributes"].Value.Contains("Trait(\"Category\"", StringComparison.Ordinal))
            {
                violations.Add($"{fileName}: the test class {declaration.Groups["name"].Value} names no tier, and its project has no default tier.");
            }
        }

        return violations;
    }

    private static string FindSolutionRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "PrismRag.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("The solution root was not found above the test output directory.");
    }

    [GeneratedRegex(@"(?m)^(?<attributes>(?:\[[^\n]*\]\r?\n)*)public (?:sealed |static |(?<abstract>abstract ))*(?:partial )?class (?<name>\w+)")]
    private static partial Regex ClassDeclaration();
}

public sealed class ModuleBoundaryTests
{
    [Fact]
    public void Modules__reference_one_another_only_through_contracts_and_along_the_module_graph()
    {
        ArchitectureRules.ModuleBoundaryViolations(Product.Nodes).Should().BeEmpty();
    }

    [Fact]
    public void Modules__have_no_cycles()
    {
        ArchitectureRules.ModuleCycles(Product.Nodes).Should().BeEmpty();
    }

    [Fact]
    public void Module_graph__as_designed__has_no_cycles_and_names_only_modules()
    {
        var designed = ArchitectureRules.AllowedModuleDependencies
            .Select(entry => new AssemblyNode($"PrismRag.{entry.Key}", [.. entry.Value.Select(module => $"PrismRag.{module}.Contracts")]))
            .ToArray();

        ArchitectureRules.ModuleCycles(designed).Should().BeEmpty();
        ArchitectureRules.AllowedModuleDependencies.Keys.Concat(ArchitectureRules.AllowedModuleDependencies.Values.SelectMany(modules => modules))
            .Should().OnlyContain(module => ArchitectureRules.Modules.Contains(module));
        ArchitectureRules.Modules.Should().HaveCount(13).And.OnlyHaveUniqueItems();
    }

    [Fact]
    public void Every_project_under_src__is_checked_by_these_tests()
    {
        // A new module, plugin or adapter must be referenced by this test project, or no rule would ever see it.
        var projects = new[] { "BuildingBlocks", "Modules", "Plugins", "Adapters", "Clients" }
            .Select(folder => Path.Combine(Product.SolutionRoot, "src", folder))
            .Where(Directory.Exists)
            .SelectMany(folder => Directory.EnumerateFiles(folder, "*.csproj", SearchOption.AllDirectories))
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}templates{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(Path.GetFileNameWithoutExtension)
            .ToArray();

        projects.Should().NotBeEmpty();
        projects.Should().BeSubsetOf(Product.Assemblies.Select(assembly => assembly.GetName().Name));
    }
}

public sealed class LayeringTests
{
    public static TheoryData<string> ProductAssemblies => [.. Product.Assemblies.Select(assembly => assembly.GetName().Name!)];

    [Theory]
    [MemberData(nameof(ProductAssemblies))]
    public void Domain_types__do_not_depend_on_the_persistence_web_or_agent_framework(string assemblyName)
    {
        ArchitectureRules.DomainFrameworkDependencies(Product.Named(assemblyName)).Should().BeEmpty();
    }

    [Fact]
    public void Abstractions__reference_only_the_assemblies_on_the_list()
    {
        ArchitectureRules.DisallowedAbstractionsReferences(AssemblyNode.Of(Product.Named("PrismRag.Abstractions"))).Should().BeEmpty();
    }

    [Fact]
    public void Contracts_projects__expose_no_type_of_a_framework()
    {
        var contracts = Product.Assemblies.Where(assembly => assembly.GetName().Name!.EndsWith(".Contracts", StringComparison.Ordinal));

        contracts.SelectMany(ArchitectureRules.ContractFrameworkDependencies).Should().BeEmpty();
    }
}

public sealed class VisibilityTests
{
    [Fact]
    public void Module_projects__make_only_their_module_type_public()
    {
        var violations = ArchitectureRules.Modules
            .Select(module => (Module: module, Assembly: Product.Assemblies.SingleOrDefault(assembly => assembly.GetName().Name == $"PrismRag.{module}")))
            .Where(entry => entry.Assembly is not null)
            .SelectMany(entry => ArchitectureRules.PublicTypesOfModule(entry.Assembly!, entry.Module));

        violations.Should().BeEmpty();
    }

    [Theory]
    [InlineData("PrismRag.Abstractions")]
    [InlineData("PrismRag.Abstractions.Agents")]
    [InlineData("PrismRag.SharedKernel")]
    [InlineData("PrismRag.Plugins.Sdk")]
    public void Contract_assemblies__document_every_public_type(string assemblyName)
    {
        ArchitectureRules.UndocumentedPublicTypes(Product.Named(assemblyName)).Should().BeEmpty();
    }
}

public sealed class ConventionTests
{
    public static TheoryData<string> ProductAssemblies => [.. Product.Assemblies.Select(assembly => assembly.GetName().Name!)];

    [Theory]
    [MemberData(nameof(ProductAssemblies))]
    public void Async_methods__end_with_Async_and_take_a_cancellation_token(string assemblyName)
    {
        ArchitectureRules.AsyncConventionViolations(Product.Named(assemblyName)).Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(ProductAssemblies))]
    public void Endpoints_and_handlers__do_not_open_a_system_scope(string assemblyName)
    {
        ArchitectureRules.SystemScopeInRequestPath(Product.Named(assemblyName)).Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(ProductAssemblies))]
    public void Model_clients__are_obtained_only_from_the_model_resolver(string assemblyName)
    {
        ArchitectureRules.ProviderFactoryUsers(Product.Named(assemblyName)).Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(ProductAssemblies))]
    public void Search__only_the_retrieval_module_searches_the_index(string assemblyName)
    {
        ArchitectureRules.IndexSearchCallers(Product.Named(assemblyName)).Should().BeEmpty();
    }
    [Theory]
    [MemberData(nameof(ProductAssemblies))]
    public void Repositories__take_no_workspace_context_parameter(string assemblyName)
    {
        ArchitectureRules.RepositoryContextParameters(Product.Named(assemblyName)).Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(ProductAssemblies))]
    public void Handlers__return_result_types(string assemblyName)
    {
        ArchitectureRules.HandlersWithoutResult(Product.Named(assemblyName)).Should().BeEmpty();
    }

    [Fact]
    public void Test_classes__name_their_tier_or_inherit_the_default_of_their_project()
    {
        var violations = new List<string>();
        var testProjects = Directory.EnumerateFiles(Path.Combine(Product.SolutionRoot, "tests"), "*.csproj", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}fixtures{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .ToArray();

        foreach (var project in testProjects)
        {
            // A project inherits the Unit tier unless it clears the default; only then must each class name its own.
            if (!File.ReadAllText(project).Contains("<DefaultTestCategory></DefaultTestCategory>", StringComparison.Ordinal))
            {
                continue;
            }

            foreach (var file in Directory.EnumerateFiles(Path.GetDirectoryName(project)!, "*.cs", SearchOption.AllDirectories)
                         .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                             && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
            {
                violations.AddRange(Product.TestClassesWithoutCategory(Path.GetFileName(file), File.ReadAllText(file)));
            }
        }

        testProjects.Should().NotBeEmpty();
        violations.Should().BeEmpty();
    }

    [Fact]
    public void Text__is_tokenised_only_by_the_analyser__never_with_a_regular_expression()
    {
        // ADR-023: the analyser is the single tokenisation path. A pattern that matches words or their boundaries, or
        // a split by a pattern, outside the analysis plugins is a second one.
        string[] signs = [@"\w", @"\b", @"\p{L}", @"\p{N}", @"\W", "Regex.Split("];
        var violations = Directory.EnumerateFiles(Path.Combine(Product.SolutionRoot, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !path.Contains($"{Path.DirectorySeparatorChar}Analysis{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(path => File.ReadLines(path)
                .Select((line, index) => (line, index))
                .Where(entry => (entry.line.Contains("Regex", StringComparison.Ordinal) || entry.line.Contains("GeneratedRegex", StringComparison.Ordinal))
                    && signs.Any(sign => entry.line.Contains(sign, StringComparison.Ordinal)))
                .Select(entry => $"{Path.GetRelativePath(Product.SolutionRoot, path)}:{entry.index + 1}"))
            .ToList();

        violations.Should().BeEmpty();
    }
}

public sealed class PreviewDependencyTests
{
    [Fact]
    public void Only_the_listed_adapter_projects__resolve_pre_release_packages()
    {
        var allowed = File.ReadAllLines(Path.Combine(Product.SolutionRoot, "build", "PreviewAdapters.txt"))
            .Select(line => line.Trim())
            .Where(line => line.Length > 0 && !line.StartsWith('#', StringComparison.Ordinal))
            .ToArray();
        var lockFiles = Directory.EnumerateFiles(Product.SolutionRoot, "packages.lock.json", SearchOption.AllDirectories)
            .Where(path => !Regex.IsMatch(path, @"[\\/](bin|obj|node_modules|artifacts)[\\/]"))
            .ToArray();

        var violations = lockFiles.SelectMany(path => Product.PreviewViolations(new FileInfo(path).Directory!.Name, File.ReadAllText(path), allowed));

        lockFiles.Should().NotBeEmpty();
        violations.Should().BeEmpty();
    }
}

/// <summary>Each rule, run against something that breaks it. A rule that cannot fail proves nothing when it passes.</summary>
public sealed class SeededViolationTests
{
    private static readonly Assembly _violations = typeof(ViolationsModule).Assembly;

    [Fact]
    public void Module_boundary__a_direct_reference_a_missing_edge_and_a_plugin__are_each_found()
    {
        AssemblyNode[] seeded =
        [
            new("PrismRag.Retrieval", ["PrismRag.Knowledge", "PrismRag.Models.Contracts", "PrismRag.SharedKernel"]),
            new("PrismRag.Knowledge", ["PrismRag.Agents.Contracts", "PrismRag.Identity.Contracts"]),
            new("PrismRag.Memory", ["PrismRag.Plugins.Search.Postgres", "PrismRag.Models.Contracts"]),
            new("PrismRag.Api", ["PrismRag.Plugins.Search.Postgres", "PrismRag.Knowledge"]),
        ];

        var violations = ArchitectureRules.ModuleBoundaryViolations(seeded);

        violations.Should().HaveCount(3);
        violations.Should().Contain(violation => violation.StartsWith("PrismRag.Retrieval references PrismRag.Knowledge.", StringComparison.Ordinal));
        violations.Should().Contain(violation => violation.Contains("no edge from Knowledge to Agents", StringComparison.Ordinal));
        violations.Should().Contain(violation => violation.StartsWith("PrismRag.Memory references the plugin", StringComparison.Ordinal));
    }

    [Fact]
    public void Module_cycles__a_cycle_through_contracts__is_found()
    {
        AssemblyNode[] seeded =
        [
            new("PrismRag.Retrieval", ["PrismRag.Knowledge.Contracts"]),
            new("PrismRag.Knowledge", ["PrismRag.Ingestion.Contracts"]),
            new("PrismRag.Ingestion.Contracts", ["PrismRag.Retrieval.Contracts"]),
            new("PrismRag.Memory", ["PrismRag.Models.Contracts"]),
        ];

        ArchitectureRules.ModuleCycles(seeded).Should().ContainSingle().Which.Should().Be("Ingestion -> Retrieval -> Knowledge -> Ingestion");
    }

    [Fact]
    public void Tenancy__a_system_scope_in_an_endpoint_or_a_handler__is_found()
    {
        var violations = ArchitectureRules.SystemScopeInRequestPath(_violations);

        violations.Should().HaveCount(2);
        violations.Should().Contain(violation => violation.Contains("ReportEndpoints", StringComparison.Ordinal));
        violations.Should().Contain(violation => violation.Contains("PurgeHandler", StringComparison.Ordinal));
    }

    [Fact]
    public void Model_clients__a_feature_that_calls_a_provider_factory__is_found_and_the_provider_is_not()
    {
        var violations = ArchitectureRules.ProviderFactoryUsers(_violations);

        violations.Should().ContainSingle().Which.Should().Contain("DirectModelCaller");
    }

    [Fact]
    public void Search__a_feature_that_searches_the_index__is_found_and_a_store_is_not()
    {
        var violations = ArchitectureRules.IndexSearchCallers(_violations);

        violations.Should().ContainSingle().Which.Should().Contain("DirectSearcher");
    }
    [Fact]
    public void Layering__a_domain_type_with_a_framework_dependency__is_found()
    {
        var violations = ArchitectureRules.DomainFrameworkDependencies(_violations);

        violations.Should().ContainSingle().Which.Should().Contain("OrderWithHttpContext");
    }

    [Fact]
    public void Layering__a_contract_that_exposes_a_framework_type__is_found()
    {
        ArchitectureRules.ContractFrameworkDependencies(_violations).Should().Contain(violation => violation.Contains("IContractWithFrameworkType", StringComparison.Ordinal));
    }

    [Fact]
    public void Layering__a_reference_the_port_contracts_may_not_have__is_found()
    {
        var seeded = new AssemblyNode("PrismRag.Abstractions", ["System.Runtime", "PrismRag.SharedKernel", "Microsoft.EntityFrameworkCore", "PrismRag.Infrastructure"]);

        ArchitectureRules.DisallowedAbstractionsReferences(seeded).Should().HaveCount(2);
    }

    [Fact]
    public void Visibility__a_public_type_in_a_module__is_found_and_the_module_type_is_not()
    {
        var violations = ArchitectureRules.PublicTypesOfModule(_violations, "Violations");

        violations.Should().NotBeEmpty();
        violations.Should().Contain(violation => violation.Contains("OrderRepository", StringComparison.Ordinal));
        violations.Should().NotContain(violation => violation.StartsWith("PrismRag.Fixtures.Violations.ViolationsModule ", StringComparison.Ordinal));
    }

    [Fact]
    public void Visibility__an_undocumented_public_type__is_found()
    {
        ArchitectureRules.UndocumentedPublicTypes(_violations).Should().ContainSingle().Which.Should().Contain("UndocumentedPublicType");
    }

    [Fact]
    public void Conventions__an_async_method_without_the_suffix_or_the_token__is_found()
    {
        var violations = ArchitectureRules.AsyncConventionViolations(_violations);

        violations.Should().HaveCount(3);
        violations.Should().Contain(violation => violation.Contains("IBadlyNamedService.Load is asynchronous and its name does not end with Async", StringComparison.Ordinal));
        violations.Should().Contain(violation => violation.Contains("IBadlyNamedService.Load is asynchronous and takes no CancellationToken", StringComparison.Ordinal));
        violations.Should().Contain(violation => violation.Contains("IBadlyNamedService.CountAsync is asynchronous and takes no CancellationToken", StringComparison.Ordinal));
        violations.Should().NotContain(violation => violation.Contains("DisposeAsync", StringComparison.Ordinal), "a member of an interface from outside the product is not ours to shape");
    }

    [Fact]
    public void Conventions__a_repository_method_that_takes_the_workspace_context__is_found()
    {
        ArchitectureRules.RepositoryContextParameters(_violations).Should().ContainSingle().Which.Should().Contain("OrderRepository.Find ");
    }

    [Fact]
    public void Conventions__a_handler_that_returns_a_bare_value__is_found()
    {
        ArchitectureRules.HandlersWithoutResult(_violations).Should().ContainSingle().Which.Should().Contain("CreateOrderHandler.HandleAsync");
    }

    [Fact]
    public void Conventions__a_test_class_without_a_tier__is_found()
    {
        const string Source = """
            namespace Example.Tests;

            [Trait("Category", "Unit")]
            public sealed class WithTier
            {
                [Fact]
                public void Works() { }
            }

            public sealed class WithoutTier
            {
                [Theory]
                public void Works() { }
            }

            public abstract class Kit
            {
                [Fact]
                public void Works() { }
            }

            public sealed class NotATestClass;
            """;

        Product.TestClassesWithoutCategory("Example.cs", Source).Should().ContainSingle().Which.Should().Contain("WithoutTier");
    }

    [Fact]
    public void Preview_dependencies__a_pre_release_package_outside_the_list__is_found()
    {
        const string LockFile = """
            {
              "version": 2,
              "dependencies": {
                "net10.0": {
                  "Stable.Package": { "type": "Direct", "resolved": "1.2.3" },
                  "Preview.Package": { "type": "Transitive", "resolved": "2.0.0-preview.4" },
                  "prism.rag.sharedkernel": { "type": "Project" }
                }
              }
            }
            """;

        Product.PreviewViolations("PrismRag.Knowledge", LockFile, ["PrismRag.Plugins.Adapters.Preview"]).Should().ContainSingle().Which.Should().Contain("Preview.Package 2.0.0-preview.4");
        Product.PreviewViolations("PrismRag.Plugins.Adapters.Preview", LockFile, ["PrismRag.Plugins.Adapters.Preview"]).Should().BeEmpty();
    }
}

/// <summary>The run service reaches execution only through the workflow host port (ADR-028; WP-3.6).</summary>
public sealed class RunServiceHostBoundaryTests
{
    [Fact]
    public void Runs__only_the_built_in_host_uses_its_types__and_the_run_service_does_not_execute_workflows_itself()
    {
        var ai = Product.Named("PrismRag.AI");

        ArchitectureRules.HostTypesUsedOutsideTheHost(ai, ArchitectureRules.BuiltInHostNamespace).Should().BeEmpty();
        ArchitectureRules.ForbiddenDependency(ai, "WorkflowRunService", "Microsoft.Agents.AI.Workflows.InProcessExecution").Should().BeEmpty();
        Types().Should().Contain("PrismRag.AI.Runs.InProcess.InProcessWorkflowHost", "the rule has types to check");

        IEnumerable<string> Types() => ai.GetTypes().Select(type => type.FullName!);
    }

    [Fact]
    public void Runs__a_host_type_used_outside_the_host__and_a_run_service_that_executes__are_found()
    {
        var outside = ArchitectureRules.HostTypesUsedOutsideTheHost(typeof(ViolationsModule).Assembly, "PrismRag.Fixtures.Violations.Runs.InProcess");
        var executing = ArchitectureRules.ForbiddenDependency(typeof(ViolationsModule).Assembly, "WorkflowRunService", "System.Threading.Tasks.Parallel");

        outside.Should().ContainSingle().Which.Should().Contain("ServiceThatKnowsTheHost");
        executing.Should().ContainSingle().Which.Should().Contain("WorkflowRunService");
        ArchitectureRules.HostTypesUsedOutsideTheHost(typeof(ViolationsModule).Assembly, "PrismRag.Fixtures.Violations.Nowhere").Should().BeEmpty();
    }
}
