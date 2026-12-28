using System.Collections.Frozen;
using System.Text.Json;
using System.Text.Json.Nodes;
using Prism.Studio.Canvas.Nodes;
using Prism.Studio.Canvas.Validation;
using Prism.Studio.Nodes;

namespace Prism.Studio.Canvas.Tests.Validation;

/// <summary>For each code of the catalogue, a smallest document that raises exactly it, and a neighbour that does not (T5.5).</summary>
public sealed class RuleTests
{
    // Studio's own types, and three made for the cases a built-in type cannot isolate.
    internal static readonly NodeCatalogue Catalogue = new([
        .. BuiltInNodes.Instance.Describe(),
        new NodeDescriptor { TypeId = "once", DisplayName = "Once", Category = "data", Repeatable = false, Inputs = [new NodePort("in", "any")], Outputs = [new NodePort("default", "any")] },
        new NodeDescriptor { TypeId = "free", DisplayName = "Free", Category = "data", Outputs = [new NodePort("default", "any")] },
        new NodeDescriptor { TypeId = "probe", DisplayName = "Probe", Category = "attachments", Kinds = [CanvasKind.Agent], Role = NodeRole.Attachment, Outputs = [new NodePort("attach", "any")],
            UiHints = new Dictionary<string, string> { ["port"] = "sandbox" }.ToFrozenDictionary() },
    ]);

    private static readonly HashSet<string> All = [NodeCapabilities.Context, NodeCapabilities.Sandbox, NodeCapabilities.Memory];

    private const string Begin = """{"id":"begin","type":"begin","config":{"mode":"task"}}""";
    private const string Hub = """{"id":"agent","type":"agent","config":{"instructions":"Help.","model":"default"}}""";

    private static string Message(string id, string text = "hi") => "{\"id\":\"" + id + "\",\"type\":\"message\",\"config\":{\"text\":\"" + text + "\"}}";

    private static string Doc(string kind, string nodes, string edges = "[]", string settings = "{}", string variables = "{}") =>
        "{\"schemaVersion\":\"2.0\",\"kind\":\"" + kind + "\",\"settings\":" + settings + ",\"variables\":" + variables + ",\"nodes\":" + nodes + ",\"edges\":" + edges + "}";

    private static string Flow(string nodes, string edges = "[]", string settings = "{}", string variables = "{}") => Doc("flow", nodes, edges, settings, variables);

    private static string Chain(params string[] ids) => "[" + string.Join(",", ids.Zip(ids.Skip(1)).Select(p => "{\"from\":\"" + p.First + "\",\"to\":\"" + p.Second + "\"}")) + "]";

    private static string Agent(string attachments, string edges) => Doc("agent", $"[{Hub}{(attachments.Length > 0 ? "," + attachments : string.Empty)}]", edges);

    private static string Attach(params string[] ids) => "[" + string.Join(",", ids.Select(id => "{\"from\":\"" + id + "\",\"to\":\"agent\"}")) + "]";

    private static string Nested(int depth)
    {
        var inner = "{\"nodes\":[" + Message("deep") + "],\"edges\":[]}";
        for (var i = depth - 1; i >= 1; i--)
        {
            inner = "{\"nodes\":[{\"id\":\"p" + i.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\",\"type\":\"parallel\",\"body\":" + inner + "}],\"edges\":[]}";
        }

        return Flow($"[{Begin},{inner[10..^13]}]", """[{"from":"begin","to":"p1"}]""");
    }

    private sealed class Judge : IPolicyJudge
    {
        private static IReadOnlyList<Finding> When(bool forbidden, string code) =>
            forbidden ? [new Finding(code, FindingSeverity.Error, null, "", code) { Arguments = new Dictionary<string, string> { ["rule"] = code } }] : [];

        public IReadOnlyList<Finding> Model(string target) => When(target.Contains("forbidden", StringComparison.Ordinal), "policy.model.not_permitted");

        public IReadOnlyList<Finding> Tool(string name, string risk) => When(risk == "destructive", "policy.tool.risk_exceeds");

        public IReadOnlyList<Finding> McpServer(string host) => When(host.Contains("forbidden", StringComparison.Ordinal), "policy.mcp.host");

        public IReadOnlyList<Finding> Sandbox(string profile, string isolation, JsonElement limits) => When(isolation == "none", "policy.sandbox.isolation_below");

        public IReadOnlyList<Finding> Limits(LimitSettings limits) => When(limits.MaxSteps > 1000, "policy.limits.exceed_ceiling");

        public IReadOnlyList<string> RequiredGuardrails { get; init; } = [];

        public IReadOnlyList<Finding> Context(string binding) => When(binding.Contains("forbidden", StringComparison.Ordinal), "policy.context.binding_not_allowed");

        public IReadOnlyList<Finding> Host(string host) => When(host.Contains("forbidden", StringComparison.Ordinal), "policy.tool.host_not_allowed");
    }

    private static ValidationContext Context(Func<ValidationContext, ValidationContext>? change = null)
    {
        var context = new ValidationContext { Nodes = Catalogue, Capabilities = All };
        return change is null ? context : change(context);
    }

    private static CatalogueIndex Items(params CatalogueItem[] items) => new() { Items = items };

    private static SolutionIndex Designs(string? current, params SolutionDesign[] designs) =>
        new() { Current = current, Designs = designs.ToDictionary(d => d.Slug, StringComparer.Ordinal) };

    private sealed record Case(string Document, string Neighbour, Func<ValidationContext, ValidationContext>? Change = null);

    private static readonly string Body = "{\"nodes\":[" + Message("inner", "{{a.text}}") + "],\"edges\":[]}";

    // A context layer with nothing to say of it: a dataset, its stages and a strategy.
    private static readonly string Layer = Doc("context", """[{"id":"ds","type":"dataset","config":{"dataset":"d"}},{"id":"p","type":"parse"},{"id":"c","type":"chunk"},{"id":"i","type":"index"},{"id":"s","type":"strategy"}]""",
        Chain("ds", "p", "c", "i"), """{"binding":"main"}""");

    private static readonly Dictionary<string, Case> Cases = new(StringComparer.Ordinal)
    {
        // Pass 1
        ["CNV-101"] = new(Flow("""[{"id":"begin","type":"begin","name":3,"config":{"mode":"task"}}]"""), Flow($"[{Begin}]")),
        ["CNV-102"] = new(Flow($"[{Begin}]").Replace("\"2.0\"", "\"1.0\"", StringComparison.Ordinal), Flow($"[{Begin}]")),
        ["CNV-103"] = new(Flow($"[{Begin},{Message("begin")}]"), Flow($"[{Begin},{Message("m")}]", Chain("begin", "m"))),
        ["CNV-104"] = new(Nested(7), Nested(6)),
        ["CNV-105"] = new(Flow($"[{Begin}]", variables: """{"conversation":[{"key":"1bad"}]}"""), Flow($"[{Begin}]", variables: """{"conversation":[{"key":"good"}]}""")),
        ["CNV-106"] = new(Flow($"[{Begin}]", variables: """{"environment":[{"key":"k","secret":true}]}"""), Flow($"[{Begin}]", variables: """{"environment":[{"key":"k","secret":true,"credential":"c"}]}""")),
        ["CNV-107"] = new(Flow($"[{Begin}]", settings: """{"pattern":"supervisor"}"""), Flow($"[{Begin}]", settings: """{"limits":{"maxSteps":10}}""")),

        // Pass 2
        ["CNV-201"] = new(Flow($"[{Begin},{Message("m")}]", """[{"from":"begin","to":"m"},{"from":"m","to":"ghost"}]"""), Flow($"[{Begin},{Message("m")}]", Chain("begin", "m"))),
        ["CNV-202"] = new(Flow($"[{Begin},{Message("m")},{Message("n")}]", """[{"from":"begin","to":"m"},{"from":"m","port":"nope","to":"n"}]"""), Flow($"[{Begin},{Message("m")},{Message("n")}]", Chain("begin", "m", "n"))),
        ["CNV-203"] = new(Doc("context", """[{"id":"ds","type":"dataset","config":{"dataset":"d"}},{"id":"p","type":"parse"},{"id":"c","type":"chunk"},{"id":"i","type":"index"},{"id":"a","type":"answer-settings"}]""", Chain("ds", "p", "c", "i")),
            Doc("context", """[{"id":"ds","type":"dataset","config":{"dataset":"d"}},{"id":"p","type":"parse"},{"id":"c","type":"chunk"},{"id":"i","type":"index"},{"id":"s","type":"strategy"},{"id":"a","type":"answer-settings"}]""", Chain("ds", "p", "c", "i")[..^1] + ",{\"from\":\"s\",\"to\":\"a\"}]")),
        ["CNV-204"] = new(Flow("[" + Begin + ",{\"id\":\"a\",\"type\":\"once\"},{\"id\":\"b\",\"type\":\"once\"}]", Chain("begin", "a", "b")), Flow("[" + Begin + ",{\"id\":\"a\",\"type\":\"once\"}]", Chain("begin", "a"))),
        ["CNV-205"] = new(Flow("""[{"id":"f","type":"free"}]"""), Flow("[" + Begin + "]")),
        ["CNV-206"] = new(Flow("[" + Begin + ",{\"id\":\"f\",\"type\":\"free\"}]"), Flow("[" + Begin + "," + Message("m") + "]", Chain("begin", "m"))),
        ["CNV-207"] = new(Flow($"[{Begin},{Message("m1")},{Message("m2")}]", """[{"from":"begin","to":"m1"},{"from":"m1","to":"m2"},{"from":"m2","to":"m1"}]"""), Flow($"[{Begin},{Message("m1")},{Message("m2")}]", Chain("begin", "m1", "m2"))),
        ["CNV-208"] = new(Flow("[" + Begin + ",{\"id\":\"each\",\"type\":\"iteration\",\"config\":{\"items\":\"{{sys.files}}\"},\"body\":{\"nodes\":[],\"edges\":[]}}]", Chain("begin", "each")),
            Flow("[" + Begin + ",{\"id\":\"each\",\"type\":\"iteration\",\"config\":{\"items\":\"{{sys.files}}\"},\"body\":{\"nodes\":[" + Message("m") + "],\"edges\":[]}}]", Chain("begin", "each"))),
        ["CNV-209"] = new(Flow("""[{"id":"begin","type":"begin"},{"id":"t","type":"text","config":{"operation":"split","text":"a"}}]""", Chain("begin", "t")), Flow("[{\"id\":\"begin\",\"type\":\"begin\"}," + Message("m") + "]", Chain("begin", "m"))),
        ["CNV-210"] = new(Doc("agent", """[{"id":"t","type":"tool","config":{"tool":"x"}}]"""), Agent(string.Empty, "[]")),
        ["CNV-211"] = new(Agent("""{"id":"t","type":"tool","config":{"tool":"x"}}""", "[]"), Agent("""{"id":"t","type":"tool","config":{"tool":"x"}}""", Attach("t"))),
        ["CNV-212"] = new(Agent("""{"id":"s1","type":"probe"},{"id":"s2","type":"probe"}""", Attach("s1", "s2")), Agent("""{"id":"s1","type":"probe"}""", Attach("s1"))),
        ["CNV-220"] = new(Doc("team", """[{"id":"m","type":"member","config":{"design":"a"}}]""", settings: """{"pattern":"supervisor"}"""),
            Doc("team", """[{"id":"lead","type":"lead","config":{"design":"l"}},{"id":"m","type":"member","config":{"design":"a"}}]""", Chain("lead", "m"), """{"pattern":"supervisor"}""")),
        ["CNV-221"] = new(Doc("team", """[{"id":"lead","type":"lead","config":{"design":"l"}},{"id":"m","type":"member","config":{"design":"a"}}]""", settings: """{"pattern":"supervisor"}"""),
            Doc("team", """[{"id":"lead","type":"lead","config":{"design":"l"}},{"id":"m","type":"member","config":{"design":"a"}}]""", Chain("lead", "m"), """{"pattern":"supervisor"}""")),
        ["CNV-230"] = new(Doc("context", """[{"id":"ds","type":"dataset","config":{"dataset":"d"}},{"id":"p","type":"parse"},{"id":"c","type":"chunk"},{"id":"i","type":"index"},{"id":"s","type":"strategy"}]""", Chain("ds", "p", "c", "i", "s")),
            Doc("context", """[{"id":"ds","type":"dataset","config":{"dataset":"d"}},{"id":"p","type":"parse"},{"id":"c","type":"chunk"},{"id":"i","type":"index"},{"id":"s","type":"strategy"}]""", Chain("ds", "p", "c", "i"))),
        ["CNV-231"] = new(Doc("context", """[{"id":"ds","type":"dataset","config":{"dataset":"d"}},{"id":"p","type":"parse"},{"id":"c","type":"chunk"},{"id":"i","type":"index"}]""", Chain("ds", "c", "p", "i")),
            Doc("context", """[{"id":"ds","type":"dataset","config":{"dataset":"d"}},{"id":"p","type":"parse"},{"id":"c","type":"chunk"},{"id":"i","type":"index"}]""", Chain("ds", "p", "c", "i"))),
        ["CNV-232"] = new(Doc("context", """[{"id":"ds","type":"dataset","config":{"dataset":"d"}},{"id":"r1","type":"route"},{"id":"p1","type":"parse"},{"id":"c1","type":"chunk"},{"id":"i1","type":"index"},{"id":"r2","type":"route"},{"id":"p2","type":"parse"},{"id":"c2","type":"chunk"},{"id":"i2","type":"index"}]""",
                """[{"from":"ds","to":"r1"},{"from":"r1","to":"p1"},{"from":"p1","to":"c1"},{"from":"c1","to":"i1"},{"from":"ds","to":"r2"},{"from":"r2","to":"p2"},{"from":"p2","to":"c2"},{"from":"c2","to":"i2"}]"""),
            Doc("context", """[{"id":"ds","type":"dataset","config":{"dataset":"d"}},{"id":"r1","type":"route","config":{"match":{"left":"{{item.type}}","operator":"equals","right":"pdf"}}},{"id":"p1","type":"parse"},{"id":"c1","type":"chunk"},{"id":"i1","type":"index"},{"id":"r2","type":"route"},{"id":"p2","type":"parse"},{"id":"c2","type":"chunk"},{"id":"i2","type":"index"}]""",
                """[{"from":"ds","to":"r1"},{"from":"r1","to":"p1"},{"from":"p1","to":"c1"},{"from":"c1","to":"i1"},{"from":"ds","to":"r2"},{"from":"r2","to":"p2"},{"from":"p2","to":"c2"},{"from":"c2","to":"i2"}]""")),
        ["CNV-234"] = new(Doc("context", """[{"id":"ds","type":"dataset","config":{"dataset":"d"}},{"id":"r1","type":"route","config":{"match":{"left":"{{item.type}}","operator":"equals","right":"pdf"}}},{"id":"p1","type":"parse"},{"id":"c1","type":"chunk"},{"id":"i1","type":"index"},{"id":"r2","type":"route"},{"id":"p2","type":"parse"},{"id":"c2","type":"chunk"},{"id":"i2","type":"index"}]""",
                """[{"from":"ds","to":"r1"},{"from":"r1","to":"p1"},{"from":"p1","to":"c1"},{"from":"c1","to":"i1"},{"from":"ds","to":"r2"},{"from":"r2","to":"p2"},{"from":"p2","to":"c2"},{"from":"c2","to":"i2"}]"""),
            Doc("context", """[{"id":"ds","type":"dataset","config":{"dataset":"d"}},{"id":"r1","type":"route","config":{"match":{"left":"{{item.mediaType}}","operator":"equals","right":"application/pdf"}}},{"id":"p1","type":"parse"},{"id":"c1","type":"chunk"},{"id":"i1","type":"index"},{"id":"r2","type":"route"},{"id":"p2","type":"parse"},{"id":"c2","type":"chunk"},{"id":"i2","type":"index"}]""",
                """[{"from":"ds","to":"r1"},{"from":"r1","to":"p1"},{"from":"p1","to":"c1"},{"from":"c1","to":"i1"},{"from":"ds","to":"r2"},{"from":"r2","to":"p2"},{"from":"p2","to":"c2"},{"from":"c2","to":"i2"}]""")),
        ["CNV-233"] = new(Doc("context", """[{"id":"s","type":"strategy"}]"""), Doc("context", """[{"id":"ds","type":"dataset","config":{"dataset":"d"}},{"id":"p","type":"parse"},{"id":"c","type":"chunk"},{"id":"i","type":"index"}]""", Chain("ds", "p", "c", "i"))),

        // Pass 3
        ["CNV-301"] = new(Flow("[" + Begin + ",{\"id\":\"x\",\"type\":\"nope\"}]", Chain("begin", "x")), Flow($"[{Begin},{Message("x")}]", Chain("begin", "x"))),
        ["CNV-302"] = new(Flow("[" + Begin + ",{\"id\":\"c\",\"type\":\"code\",\"config\":{\"source\":\"x\"}}]", Chain("begin", "c")), Flow("[" + Begin + "," + Message("m") + "]", Chain("begin", "m")),
            c => c with { Capabilities = new HashSet<string> { NodeCapabilities.Context } }),
        ["CNV-303"] = new(Flow("[" + Begin + ",{\"id\":\"m\",\"type\":\"message\"}]", Chain("begin", "m")), Flow($"[{Begin},{Message("m")}]", Chain("begin", "m"))),
        ["CNV-304"] = new(Flow($"[{Begin},{Message("m", "bad")}]", Chain("begin", "m")), Flow($"[{Begin},{Message("m")}]", Chain("begin", "m")),
            c => c with { NodeChecks = new Dictionary<string, Func<CanvasNode, IReadOnlyList<string>>> { ["message"] = n => n.Config.GetProperty("text").GetString() == "bad" ? ["bad text"] : [] } }),
        ["CNV-305"] = new(Flow("[" + Begin + ",{\"id\":\"m\",\"type\":\"message\",\"config\":{\"text\":\"hi\",\"onError\":{\"retries\":11}}}]", Chain("begin", "m")), Flow("[" + Begin + ",{\"id\":\"m\",\"type\":\"message\",\"config\":{\"text\":\"hi\",\"onError\":{\"retries\":10}}}]", Chain("begin", "m"))),
        ["CNV-306"] = new(Flow($"[{Begin},{Message("m")}]", Chain("begin", "m")), Flow($"[{Begin}]"),
            c => c with { SupportedTypeVersions = new Dictionary<string, IReadOnlySet<string>> { ["message"] = new HashSet<string> { "2" }, ["begin"] = new HashSet<string> { "1" } } }),

        // Pass 4
        ["CNV-401"] = new(Flow("[" + Begin + "," + Message("m", "{{a.text}}") + ",{\"id\":\"a\",\"type\":\"agent\"}]", Chain("begin", "m", "a")), Flow("[" + Begin + ",{\"id\":\"a\",\"type\":\"agent\"}," + Message("m", "{{a.text}}") + "]", Chain("begin", "a", "m"))),
        ["CNV-402"] = new(Flow("[" + Begin + ",{\"id\":\"route\",\"type\":\"switch\",\"config\":{\"cases\":[{\"name\":\"yes\",\"rule\":{\"left\":\"{{sys.query}}\",\"operator\":\"is_empty\"}}]}},{\"id\":\"a\",\"type\":\"agent\"}," + Message("m", "{{a.text}}") + "]",
                """[{"from":"begin","to":"route"},{"from":"route","port":"yes","to":"a"},{"from":"a","to":"m"},{"from":"route","port":"else","to":"m"}]"""),
            Flow("[" + Begin + ",{\"id\":\"a\",\"type\":\"agent\"}," + Message("m", "{{a.text}}") + "]", Chain("begin", "a", "m"))),
        ["CNV-403"] = new(Flow("[" + Begin + ",{\"id\":\"box\",\"type\":\"parallel\",\"body\":" + Body + "},{\"id\":\"a\",\"type\":\"agent\"}]", Chain("begin", "box", "a")),
            Flow("[" + Begin + ",{\"id\":\"a\",\"type\":\"agent\"},{\"id\":\"box\",\"type\":\"parallel\",\"body\":" + Body + "}]", Chain("begin", "a", "box"))),
        ["CNV-404"] = new(Flow($"[{Begin},{Message("m", "{{m.text}}")}]", Chain("begin", "m")), Flow($"[{Begin},{Message("m", "{{begin.query}}")}]", Chain("begin", "m"))),
        ["CNV-405"] = new(Flow("[" + Begin + ",{\"id\":\"box\",\"type\":\"parallel\",\"body\":{\"nodes\":[{\"id\":\"inner\",\"type\":\"agent\"}],\"edges\":[]}}," + Message("m", "{{inner.text}}") + "]", Chain("begin", "box", "m")),
            Flow("[" + Begin + ",{\"id\":\"box\",\"type\":\"parallel\",\"body\":{\"nodes\":[{\"id\":\"inner\",\"type\":\"agent\"}],\"edges\":[]}}," + Message("m", "{{box.results}}") + "]", Chain("begin", "box", "m"))),
        ["CNV-406"] = new(Flow("[" + Begin + ",{\"id\":\"both\",\"type\":\"parallel\",\"body\":{\"nodes\":[{\"id\":\"left\",\"type\":\"agent\"}," + Message("lm", "{{right.text}}") + ",{\"id\":\"right\",\"type\":\"agent\"}],\"edges\":" + Chain("left", "lm") + "}}]", Chain("begin", "both")),
            Flow("[" + Begin + ",{\"id\":\"both\",\"type\":\"parallel\",\"body\":{\"nodes\":[{\"id\":\"left\",\"type\":\"agent\"}," + Message("lm", "{{left.text}}") + ",{\"id\":\"right\",\"type\":\"agent\"}],\"edges\":" + Chain("left", "lm") + "}}]", Chain("begin", "both"))),
        ["CNV-407"] = new(Flow("[" + Begin + ",{\"id\":\"a\",\"type\":\"agent\"}," + Message("m", "{{a.colour}}") + "]", Chain("begin", "a", "m")), Flow("[" + Begin + ",{\"id\":\"a\",\"type\":\"agent\"}," + Message("m", "{{a.text}}") + "]", Chain("begin", "a", "m"))),
        ["CNV-408"] = new(Flow($"[{Begin},{Message("m", "{{env.key}}")}]", Chain("begin", "m"), variables: """{"environment":[{"key":"key","secret":true,"credential":"c"}]}"""),
            Flow($"[{Begin},{Message("m", "{{env.key}}")}]", Chain("begin", "m"), variables: """{"environment":[{"key":"key","value":"v"}]}""")),
        ["CNV-409"] = new(Flow($"[{Begin},{Message("m", "{{ begin. }}")}]", Chain("begin", "m")), Flow($"[{Begin},{Message("m", "{{ begin.query }}")}]", Chain("begin", "m"))),
        ["CNV-410"] = new(Flow($"[{Begin},{Message("m", "{{conv.missing}}")}]", Chain("begin", "m")), Flow($"[{Begin},{Message("m", "{{conv.here}}")}]", Chain("begin", "m"), variables: """{"conversation":[{"key":"here"}]}""")),
        ["CNV-411"] = new(Flow($"[{Begin},{Message("m", "{{item.value}}")}]", Chain("begin", "m")),
            Flow("[" + Begin + ",{\"id\":\"each\",\"type\":\"iteration\",\"config\":{\"items\":\"{{sys.files}}\"},\"body\":{\"nodes\":[" + Message("m", "{{item.value}}") + "],\"edges\":[]}}]", Chain("begin", "each"))),

        // Pass 5
        ["CNV-501"] = new(Flow("[" + Begin + ",{\"id\":\"a\",\"type\":\"agent\",\"config\":{\"design\":\"ghost\"}}]", Chain("begin", "a")), Flow("[" + Begin + ",{\"id\":\"a\",\"type\":\"agent\",\"config\":{\"design\":\"helper\"}}]", Chain("begin", "a")),
            c => c with { Solution = Designs(null, new SolutionDesign("helper", CanvasKind.Agent)) }),
        ["CNV-502"] = new(Flow("[" + Begin + ",{\"id\":\"a\",\"type\":\"agent\",\"config\":{\"design\":\"helper\"}}]", Chain("begin", "a")), Flow("[" + Begin + ",{\"id\":\"a\",\"type\":\"agent\",\"config\":{\"design\":\"other\"}}]", Chain("begin", "a")),
            c => c with { Solution = Designs("me", new SolutionDesign("helper", CanvasKind.Agent) { References = ["me"] }, new SolutionDesign("other", CanvasKind.Agent), new SolutionDesign("me", CanvasKind.Flow)) }),
        ["CNV-503"] = new(Agent("""{"id":"t","type":"tool","config":{"tool":"ghost"}}""", Attach("t")), Agent("""{"id":"t","type":"tool","config":{"tool":"orders"}}""", Attach("t")),
            c => c with { Catalogue = Items(new CatalogueItem("tool", "orders")) }),
        ["CNV-504"] = new(Agent("""{"id":"s","type":"skill","config":{"skill":"sk","version":"9"}}""", Attach("s")), Agent("""{"id":"s","type":"skill","config":{"skill":"sk","version":"1"}}""", Attach("s")),
            c => c with { Catalogue = Items(new CatalogueItem("skill", "sk") { Versions = ["1"] }) }),
        ["CNV-505"] = new(Agent("""{"id":"t1","type":"tool","config":{"tool":"a"}},{"id":"t2","type":"tool","config":{"tool":"b"}}""", Attach("t1", "t2")),
            Agent("""{"id":"t1","type":"tool","config":{"tool":"a"}},{"id":"t2","type":"tool","config":{"tool":"c"}}""", Attach("t1", "t2")),
            c => c with { Catalogue = Items(new CatalogueItem("tool", "a") { ModelNames = ["lookup"] }, new CatalogueItem("tool", "b") { ModelNames = ["lookup"] }, new CatalogueItem("tool", "c") { ModelNames = ["other"] }) }),
        ["CNV-506"] = new(Agent("""{"id":"t","type":"tool","config":{"tool":"crm"}}""", Attach("t")), Agent("""{"id":"t","type":"tool","config":{"tool":"crm","credential":"crm-key"}}""", Attach("t")),
            c => c with { Catalogue = Items(new CatalogueItem("tool", "crm") { Credential = "api-key" }) with { Secrets = new Dictionary<string, string> { ["crm-key"] = "api-key" } } }),
        ["CNV-507"] = new(Agent("""{"id":"s","type":"skill","config":{"skill":"py"}}""", Attach("s")), Agent("""{"id":"s","type":"skill","config":{"skill":"py"}},{"id":"box","type":"sandbox","config":{"profile":"std"}}""", Attach("s", "box")),
            c => c with { Catalogue = Items(new CatalogueItem("skill", "py") { HasScripts = true }, new CatalogueItem("sandbox", "std")) }),
        ["CNV-508"] = new(Flow($"[{Begin}]", variables: """{"environment":[{"key":"k","secret":true,"credential":"ghost"}]}"""), Flow($"[{Begin}]", variables: """{"environment":[{"key":"k","secret":true,"credential":"real"}]}"""),
            c => c with { Catalogue = new CatalogueIndex { Secrets = new Dictionary<string, string> { ["real"] = "secret" } } }),
        ["CNV-509"] = new(Flow("[" + Begin + ",{\"id\":\"a\",\"type\":\"agent\",\"config\":{\"design\":\"helper\"}}]", Chain("begin", "a")), Flow("[" + Begin + ",{\"id\":\"a\",\"type\":\"agent\",\"config\":{\"design\":\"done\"}}]", Chain("begin", "a")),
            c => c with { Stage = PublicationStage.Publish, Solution = Designs(null, new SolutionDesign("helper", CanvasKind.Agent), new SolutionDesign("done", CanvasKind.Agent) { Published = true }) }),
        ["CNV-510"] = new(Flow("[" + Begin + ",{\"id\":\"a\",\"type\":\"agent\",\"config\":{\"limits\":{\"maxTokens\":9000}}}]", Chain("begin", "a"), settings: """{"limits":{"maxTokens":5000}}"""),
            Flow("[" + Begin + ",{\"id\":\"a\",\"type\":\"agent\",\"config\":{\"limits\":{\"maxTokens\":4000}}}]", Chain("begin", "a"), settings: """{"limits":{"maxTokens":5000}}""")),
        ["CNV-511"] = new(Agent("""{"id":"t","type":"tool","config":{"tool":"ls","approval":"always"}}""", Attach("t")), Agent("""{"id":"t","type":"tool","config":{"tool":"ls","approval":"policy"}}""", Attach("t")),
            c => c with { Solution = new SolutionIndex { ServedByApi = true } }),

        // Pass 6
        ["CNV-601"] = new(Agent(string.Empty, "[]").Replace("\"default\"", "\"forbidden/gpt\"", StringComparison.Ordinal), Agent(string.Empty, "[]"), c => c with { Policy = new Judge() }),
        ["CNV-602"] = new(Agent("""{"id":"t","type":"tool","config":{"tool":"rm"}}""", Attach("t")), Agent("""{"id":"t","type":"tool","config":{"tool":"ls"}}""", Attach("t")),
            c => c with { Policy = new Judge(), Catalogue = Items(new CatalogueItem("tool", "rm") { Risk = "destructive" }, new CatalogueItem("tool", "ls") { Risk = "read-only" }) }),
        ["CNV-603"] = new(Agent("""{"id":"m","type":"mcp-server","config":{"server":"bad"}}""", Attach("m")), Agent("""{"id":"m","type":"mcp-server","config":{"server":"good"}}""", Attach("m")),
            c => c with { Policy = new Judge(), Catalogue = Items(new CatalogueItem("mcp-server", "bad") { Host = "forbidden.example" }, new CatalogueItem("mcp-server", "good") { Host = "ok.example" }) }),
        ["CNV-604"] = new(Agent("""{"id":"s","type":"sandbox","config":{"profile":"loose"}}""", Attach("s")), Agent("""{"id":"s","type":"sandbox","config":{"profile":"tight"}}""", Attach("s")),
            c => c with { Policy = new Judge(), Catalogue = Items(new CatalogueItem("sandbox", "loose") { Isolation = "none" }, new CatalogueItem("sandbox", "tight") { Isolation = "VirtualMachine" }) }),
        ["CNV-605"] = new(Flow($"[{Begin}]", settings: """{"limits":{"maxSteps":5000}}"""), Flow($"[{Begin}]", settings: """{"limits":{"maxSteps":500}}"""), c => c with { Policy = new Judge() }),
        ["CNV-606"] = new(Agent(string.Empty, "[]"), Agent("""{"id":"g","type":"guardrail","config":{"guardrail":"pii"}}""", Attach("g")), c => c with { Policy = new Judge { RequiredGuardrails = ["pii"] } }),
        ["CNV-607"] = new(Doc("context", """[{"id":"s","type":"strategy"},{"id":"ds","type":"dataset","config":{"dataset":"d"}},{"id":"p","type":"parse"},{"id":"c","type":"chunk"},{"id":"i","type":"index"}]""", Chain("ds", "p", "c", "i"), """{"binding":"forbidden"}"""),
            Doc("context", """[{"id":"s","type":"strategy"},{"id":"ds","type":"dataset","config":{"dataset":"d"}},{"id":"p","type":"parse"},{"id":"c","type":"chunk"},{"id":"i","type":"index"}]""", Chain("ds", "p", "c", "i"), """{"binding":"main"}"""),
            c => c with { Policy = new Judge() }),
        ["CNV-608"] = new(Flow("[" + Begin + ",{\"id\":\"h\",\"type\":\"http-request\",\"config\":{\"url\":\"https://forbidden.example/{{sys.query}}\"}}]", Chain("begin", "h")),
            Flow("[" + Begin + ",{\"id\":\"h\",\"type\":\"http-request\",\"config\":{\"url\":\"https://ok.example/{{sys.query}}\"}}]", Chain("begin", "h")), c => c with { Policy = new Judge() }),

        // Pass 7 (T10.2): what Prism-RAG said lands on a context layer, whatever its nodes; a flow has no pass 7.
        ["CNV-701"] = new(Layer, Flow($"[{Begin}]"), c => c with
        {
            Context = new ContextValidation
            {
                TemplateFindings = [new Finding("TPL-210", FindingSeverity.Error, null, "/templates/0/stages/chunk/chunker", "context.template.finding")],
                Origins = [new TemplateOrigin(0, "/stages/chunk/chunker", "c", "/config/chunker")],
            },
        }),
        ["CNV-702"] = new(TwoDatasets("""{"route":"embeddings"}""", "\"openai/text-embedding-3-large\""), TwoDatasets("""{"route":"embeddings"}""", """{"route":"embeddings"}"""),
            c => c with { Context = new ContextValidation() }),
        ["CNV-703"] = new(Layer.Replace("\"type\":\"strategy\"", "\"type\":\"strategy\",\"config\":{\"strategy\":\"agentic\"}", StringComparison.Ordinal), Layer,
            c => c with { Context = new ContextValidation { Strategies = new Dictionary<string, string?> { ["hybrid"] = null, ["agentic"] = "Prism-Agents is not registered there" } } }),
    };

    private static string TwoDatasets(string first, string second) =>
        Doc("context", "[{\"id\":\"d1\",\"type\":\"dataset\",\"config\":{\"dataset\":\"a\",\"embedding\":" + first + "}},{\"id\":\"p1\",\"type\":\"parse\"},{\"id\":\"c1\",\"type\":\"chunk\"},{\"id\":\"i1\",\"type\":\"index\"},"
            + "{\"id\":\"d2\",\"type\":\"dataset\",\"config\":{\"dataset\":\"b\",\"embedding\":" + second + "}},{\"id\":\"p2\",\"type\":\"parse\"},{\"id\":\"c2\",\"type\":\"chunk\"},{\"id\":\"i2\",\"type\":\"index\"},"
            + "{\"id\":\"s\",\"type\":\"strategy\",\"config\":{\"datasets\":[\"a\",\"d2\"]}}]",
            Chain("d1", "p1", "c1", "i1")[..^1] + "," + Chain("d2", "p2", "c2", "i2")[1..], """{"binding":"main"}""");

    public static TheoryData<string> Codes => [.. Cases.Keys.Order(StringComparer.Ordinal)];

    private static IReadOnlyList<Finding> Findings(string json, Func<ValidationContext, ValidationContext>? change) =>
        new CanvasValidator().Validate(JsonNode.Parse(json), Context(change)).Findings;

    [Theory]
    [MemberData(nameof(Codes))]
    public void Each_code_has_a_document_that_raises_exactly_it_and_a_neighbour_that_does_not(string code)
    {
        var (document, neighbour, change) = Cases[code];

        var raised = Findings(document, change);
        var quiet = Findings(neighbour, change);

        raised.Select(f => f.Code).Distinct().Should().Equal([code], string.Join("; ", raised.Select(f => $"{f.Code} {f.NodeId} {f.Pointer}")));
        quiet.Select(f => f.Code).Should().NotContain(code, string.Join("; ", quiet.Select(f => $"{f.Code} {f.NodeId} {f.Pointer}")));
        raised.Should().AllSatisfy(f =>
        {
            f.MessageKey.Should().Be(RuleCatalogue.Find(code)!.MessageKey);
            f.FixKey.Should().Be(RuleCatalogue.Find(code)!.FixKey);
        });
    }

    [Fact]
    public void A_whole_reference_is_judged_by_its_type_not_as_a_string()
    {
        // loop.maxCount is an integer: a number from a node fits it, text does not; neither is a string against the schema (CNV-303).
        const string number = """{"schemaVersion":"2.0","kind":"flow","nodes":[{"id":"begin","type":"begin","config":{"mode":"task"}},{"id":"code","type":"code","config":{"source":"x","outputs":[{"name":"n","type":"number"}]}},{"id":"again","type":"loop","config":{"maxCount":"{{code.n}}"},"body":{"nodes":[{"id":"m","type":"message","config":{"text":"hi"}}],"edges":[]}}],"edges":[{"from":"begin","to":"code"},{"from":"code","to":"again"}]}""";
        var text = number.Replace("{{code.n}}", "{{begin.query}}", StringComparison.Ordinal);

        Findings(number, null).Should().BeEmpty();
        var mismatch = Findings(text, null).Should().ContainSingle().Which;
        mismatch.Code.Should().Be("CNV-407");
        mismatch.Arguments["type"].Should().Be("string");
        mismatch.Arguments["accepts"].Should().Be("integer");
    }

    [Fact]
    public void A_begin_inside_a_body_is_one_begin_too_many()
    {
        var findings = Findings(Flow("[" + Begin + ",{\"id\":\"both\",\"type\":\"parallel\",\"body\":{\"nodes\":[{\"id\":\"again\",\"type\":\"begin\",\"config\":{\"mode\":\"task\"}}],\"edges\":[]}}]", Chain("begin", "both")), null);

        findings.Should().ContainSingle(f => f.Code == "CNV-205").Which.Pointer.Should().Be("/nodes/1/body/nodes/0");
    }

    [Fact]
    public void An_index_judges_missing_only_the_kinds_it_holds_and_a_tool_reads_its_default_credential()
    {
        // T8.2: the catalogue's kinds arrive one package at a time; an index that holds tools alone says nothing of a skill or an environment secret.
        var tools = new CatalogueIndex { Kinds = new HashSet<string> { "tool" }, Items = [new CatalogueItem("tool", "crm") { Credential = "bearer", DefaultCredential = "crm-key" }] };
        var document = Agent("""{"id":"t","type":"tool","config":{"tool":"crm"}},{"id":"s","type":"skill","config":{"skill":"ghost"}},{"id":"g","type":"tool","config":{"tool":"ghost"}}""", Attach("t", "s", "g"));

        var findings = Findings(document, c => c with { Catalogue = tools });
        findings.Where(f => f.Code == "CNV-503").Select(f => f.NodeId).Should().Equal("g");
        findings.Should().ContainSingle(f => f.Code == "CNV-506" && f.NodeId == "t", "the default credential is not set in the workspace");
        Findings(document, c => c with { Catalogue = tools with { Secrets = new Dictionary<string, string> { ["crm-key"] = "bearer" } } }).Should().NotContain(f => f.Code == "CNV-506");
        Findings(Flow($"[{Begin}]", variables: """{"environment":[{"key":"k","secret":true,"credential":"ghost"}]}"""), c => c with { Catalogue = tools })
            .Should().NotContain(f => f.Code == "CNV-508", "the index does not hold the secrets in full");
    }

    [Fact]
    public void Every_code_of_the_catalogue_has_its_pair()
    {
        RuleCatalogue.All.Select(r => r.Code).Should().BeEquivalentTo(Cases.Keys);
    }
}
