using System.Text.Json.Nodes;
using PrismRag.Migration.Agents;

namespace PrismRag.Migration.Tests;

/// <summary>The best-effort conversion of the source's agent graphs (FR-MIG-002; MAPPING.md, section 7), on the fixture's graphs.</summary>
[Trait("Category", "Unit")]
public sealed class AgentDefinitionConverterTests
{
    /// <summary>Every element of the fixture's "Feedback router" that cannot be converted, by kind and element, in the order they are found.</summary>
    public static readonly (string Kind, string Element)[] RouterUnmapped =
    [
        ("node", "CodeExec:OddBirdsHop"),
        ("node", "Iteration:LongRoadsWind"),
        ("node", "Message:InnerLoopNote"),
        ("setting", "begin (Begin)"),
        ("setting", "Route review (Categorize:TallTreesWave)"),
        ("setting", "Switch:SharpEdgesCut"),
        ("edge", "Switch:SharpEdgesCut → CodeExec:OddBirdsHop"),
        ("reference", "Agent:KindWolvesHowl"),
        ("setting", "Agent:KindWolvesHowl tool TavilySearch"),
        ("tool", "Agent:KindWolvesHowl tool YahooFinance"),
        ("reference", "Agent:KindWolvesHowl"),
        ("tool", "Agent:KindWolvesHowl tool Agent"),
        ("tool", "Agent:KindWolvesHowl MCP server orders"),
        ("reference", "Message:SoftRainFalls"),
    ];

    private static readonly AgentConversionContext _context = new(
        id => id is "kb-manuals" or "kb-faq" ? $"dataset:{id}" : null,
        reference => reference == "scripted-chat@FixtureAI" ? "scripted-chat@fixtureai@scripted" : null);

    private static JsonObject Definition(string id) => TestExports.Read().Agents.Single(agent => agent.Id == id).Definition;

    [Fact]
    public void Mapped_nodes_equivalent_on_fixtures()
    {
        var converted = AgentDefinitionConverter.Convert(Definition("cv-qa"), _context);

        var expected = JsonNode.Parse("""
            {
              "schemaVersion": "1.0",
              "kind": "agent",
              "nodes": [
                { "id": "begin", "type": "begin", "name": "Begin", "config": { "mode": "conversational", "greeting": "Ask me about the manuals." } },
                { "id": "retrieval_calmriversflow", "type": "retrieval", "name": "Search manuals", "config": {
                    "query": "{{sys.query}}", "datasets": ["dataset:kb-manuals"],
                    "settings": { "similarityThreshold": 0.2, "keywordWeight": 0.7, "rerankCandidates": 1024, "topN": 8 } } },
                { "id": "agent_braveowlssing", "type": "agent", "name": "Answer", "config": {
                    "model": "scripted-chat@fixtureai@scripted",
                    "systemPrompt": "Answer from the passages and cite them.",
                    "userPrompt": "Question: {{sys.query}}\nPassages: {{retrieval_calmriversflow.formalized_content}}",
                    "generation": { "temperature": 0.1 },
                    "history": true, "windowSize": 6, "retries": 2, "retryDelayMs": 1000, "maxReflectionRounds": 3 } },
                { "id": "message_quickfoxesjump", "type": "message", "name": "Reply", "config": { "text": "{{agent_braveowlssing.content}}" } }
              ],
              "edges": [
                { "from": "begin", "to": "retrieval_calmriversflow" },
                { "from": "retrieval_calmriversflow", "to": "agent_braveowlssing" },
                { "from": "agent_braveowlssing", "to": "message_quickfoxesjump" }
              ]
            }
            """);
        JsonNode.DeepEquals(converted.Canvas, expected).Should().BeTrue(converted.Canvas.ToJsonString());
        converted.Unmapped.Should().BeEmpty();
        converted.Warnings.Should().BeEmpty();
        converted.DatasetKeys.Should().Equal("dataset:kb-manuals");
        converted.NodeMap.Should().HaveCount(4).And.Contain("Agent:BraveOwlsSing", "agent_braveowlssing");
    }

    [Fact]
    public void Every_unmapped_element_listed()
    {
        var converted = AgentDefinitionConverter.Convert(Definition("cv-router"), _context);

        converted.Unmapped.Select(element => (element.Kind, element.Element)).Should().Equal(RouterUnmapped);
        converted.Unmapped.Select(element => element.Detail).Should().Equal(
            "the node type CodeExec has no equivalent; rebuild it with the nodes of Prism-RAG's catalogue.",
            "the node type Iteration has no equivalent; rebuild it with the nodes of Prism-RAG's catalogue.",
            "it sits inside Iteration:LongRoadsWind, in a container (Iteration or Loop), which is not converted; rebuild the container and its nodes with Prism-RAG's Iteration or Loop node.",
            "the input rating has the type slider, which has no equivalent; it is a text input.",
            "its model mystery-model@UnknownVendor is not imported; it uses the workspace's default chat model.",
            "case 2: the operator 'matches regex' has no equivalent; the condition was left out.",
            "its target was not converted; connect the node again once the target is rebuilt.",
            "it reads sys.date, which Prism-RAG does not have.",
            "its credential is not carried over; give the tool web_search a credential in Prism-RAG.",
            "the tool YahooFinance has no equivalent in Prism-RAG's tool catalogue.",
            "the dataset kb-unknown is not in the export; choose the node's datasets again.",
            "a sub-agent (Refund checker) is not converted; make it an agent of its own and add it to the node's agents, or use a Multi-agent node.",
            "MCP servers are registered again in Prism-RAG, then given to the node.",
            "it reads CodeExec:OddBirdsHop@result, from a node that was not converted.");
        converted.Warnings.Should().ContainSingle().Which.Should().Contain("had 2 alternative texts");
    }

    [Fact]
    public void The_router_s_mapped_part_keeps_its_branches()
    {
        var converted = AgentDefinitionConverter.Convert(Definition("cv-router"), _context);
        var nodes = converted.Canvas["nodes"]!.AsArray().OfType<JsonObject>().ToDictionary(node => node["id"]!.GetValue<string>());

        nodes.Keys.Should().Equal("begin", "categorize_talltreeswave", "message_warmsunsrise", "switch_sharpedgescut", "agent_kindwolveshowl", "message_softrainfalls");
        JsonNode.DeepEquals(nodes["begin"]["config"], JsonNode.Parse("""
            {"mode":"conversational","inputs":[
              {"name":"review","label":"Customer review","type":"paragraph","required":true},
              {"name":"channel","label":"Channel","type":"dropdown","required":false,"options":["web","store"]},
              {"name":"rating","label":"Rating","type":"text","required":false}]}
            """)).Should().BeTrue(nodes["begin"].ToJsonString());
        JsonNode.DeepEquals(nodes["categorize_talltreeswave"]["config"], JsonNode.Parse("""
            {"query":"{{begin.review}}","categories":[
              {"name":"Praise","description":"The customer is happy.","examples":["Great product","I love it"]},
              {"name":"Complaint","description":"The customer is unhappy.","examples":["It broke"]}]}
            """)).Should().BeTrue(nodes["categorize_talltreeswave"].ToJsonString());
        nodes["message_warmsunsrise"]["config"]!["text"]!.GetValue<string>().Should().Be("Thank you! ({{categorize_talltreeswave.category_name}})");
        JsonNode.DeepEquals(nodes["switch_sharpedgescut"]["config"], JsonNode.Parse("""
            {"cases":[
              {"name":"case_1","condition":{"kind":"group","logic":"and","conditions":[
                {"kind":"condition","left":"{{begin.review}}","operator":"contains","right":"refund"},
                {"kind":"condition","left":"{{sys.query}}","operator":"not_empty"}]}},
              {"name":"case_2","condition":{"kind":"group","logic":"or","conditions":[
                {"kind":"condition","left":"{{begin.channel}}","operator":"equals","right":"store"}]}}]}
            """)).Should().BeTrue(nodes["switch_sharpedgescut"].ToJsonString());
        JsonNode.DeepEquals(nodes["agent_kindwolveshowl"]["config"], JsonNode.Parse("""
            {"systemPrompt":"You handle refunds. Today is {{sys.date}}.","userPrompt":"{{begin.review}}","tools":["web_search"],"datasets":["dataset:kb-faq"]}
            """)).Should().BeTrue(nodes["agent_kindwolveshowl"].ToJsonString());
        nodes["message_softrainfalls"]["config"]!["text"]!.GetValue<string>().Should().Be("{{agent_kindwolveshowl.content}} {{codeexec_oddbirdshop.result}}");

        converted.Canvas["edges"]!.AsArray().Select(edge => $"{edge!["from"]}>{edge["to"]}:{edge["port"]}").Should().Equal(
            "begin>categorize_talltreeswave:",
            "categorize_talltreeswave>message_warmsunsrise:Praise",
            "categorize_talltreeswave>switch_sharpedgescut:Complaint",
            "switch_sharpedgescut>agent_kindwolveshowl:case_1",
            "switch_sharpedgescut>message_softrainfalls:case_2",
            "agent_kindwolveshowl>message_softrainfalls:");
        converted.DatasetKeys.Should().Equal("dataset:kb-faq");
    }

    [Fact]
    public void Other_node_types_convert_too()
    {
        var definition = JsonNode.Parse("""
            {"components":{
              "LLM:Old":{"obj":{"component_name":"LLM","params":{"llm_id":"scripted-chat@FixtureAI","sys_prompt":"Be brief.","user_prompt":"{env.topic}","temperature":"0.5","maxTokensEnabled":true,"max_tokens":200,"presence_penalty":0.1,"presencePenaltyEnabled":true,"message_history_window_size":0,"visual_files_var":"sys.files"}},"downstream":["UserFillUp:Ask"]},
              "UserFillUp:Ask":{"obj":{"component_name":"UserFillUp","params":{"tips":"Which size? {LLM:Old@content}","inputs":{"size":{"name":"Size","type":"options","optional":false,"options":["S","M"]},"count":{"name":"Count","type":"integer","optional":true}}}},"downstream":["StringTransform:Split"]},
              "StringTransform:Split":{"obj":{"component_name":"StringTransform","params":{"method":"split","split_ref":"UserFillUp:Ask@size","delimiters":[","]}},"downstream":["Invoke:Call"]},
              "Invoke:Call":{"obj":{"component_name":"Invoke","params":{"method":"post","url":"https://api.example.test/items?q={sys.query}","timeout":5,"headers":"{\"X-Trace\":\"{StringTransform:Split@result}\"}","variables":[{"key":"size","ref":"UserFillUp:Ask@size"},{"key":"fixed","value":3}],"proxy":"http://proxy.example.test"}},"downstream":["VariableAggregator:Join"]},
              "VariableAggregator:Join":{"obj":{"component_name":"VariableAggregator","params":{"groups":[{"group_name":"first","variables":[{"value":"Invoke:Call@result"}]},{"group_name":"second","variables":[]}]}},"downstream":["Message:End"]},
              "Message:End":{"obj":{"component_name":"Message","params":{"content":"{VariableAggregator:Join@first}"}},"downstream":["Nowhere:Gone"]},
              "Retrieval:Memory":{"obj":{"component_name":"Retrieval","params":{"retrieval_from":"memory","use_kg":true,"rerank_id":"rr@X","cross_languages":["German","Martian"],"empty_response":"Nothing.","rerank_candidates_count":10,"top_n":50}},"downstream":[]},
              "Ghost":{"obj":{}}
            }}
            """)!.AsObject();

        var converted = AgentDefinitionConverter.Convert(definition, _context);

        var nodes = converted.Canvas["nodes"]!.AsArray().OfType<JsonObject>().ToDictionary(node => node["id"]!.GetValue<string>());
        nodes.Keys.Should().Equal("begin", "llm_old", "userfillup_ask", "stringtransform_split", "invoke_call", "variableaggregator_join", "message_end", "retrieval_memory");
        converted.Warnings.Should().HaveCount(2).And.Contain(warning => warning.Contains("no Begin node", StringComparison.Ordinal)).And.Contain(warning => warning.Contains("knowledge graph", StringComparison.Ordinal));
        JsonNode.DeepEquals(nodes["llm_old"]["config"], JsonNode.Parse("""
            {"model":"scripted-chat@fixtureai@scripted","systemPrompt":"Be brief.","userPrompt":"{{conv.topic}}","generation":{"temperature":0.5,"presencePenalty":0.1,"maxOutputTokens":200},"history":false}
            """)).Should().BeTrue(nodes["llm_old"].ToJsonString());
        JsonNode.DeepEquals(nodes["userfillup_ask"]["config"], JsonNode.Parse("""
            {"prompt":"Which size? {{llm_old.content}}","schema":{"type":"object","properties":{"size":{"type":"string","title":"Size","enum":["S","M"]},"count":{"type":"integer","title":"Count"}},"required":["size"]}}
            """)).Should().BeTrue(nodes["userfillup_ask"].ToJsonString());
        JsonNode.DeepEquals(nodes["stringtransform_split"]["config"], JsonNode.Parse("""
            {"operation":"split","text":"{{userfillup_ask.answer.size}}","delimiters":[","]}
            """)).Should().BeTrue(nodes["stringtransform_split"].ToJsonString());
        JsonNode.DeepEquals(nodes["invoke_call"]["config"], JsonNode.Parse("""
            {"method":"POST","url":"https://api.example.test/items?q={{sys.query}}","responseType":"auto","timeoutMs":5000,"headers":{"X-Trace":"{{stringtransform_split.text}}"},"body":{"size":"{{userfillup_ask.answer.size}}","fixed":3}}
            """)).Should().BeTrue(nodes["invoke_call"].ToJsonString());
        JsonNode.DeepEquals(nodes["variableaggregator_join"]["config"], JsonNode.Parse("""{"sources":["{{invoke_call.body}}"]}""")).Should().BeTrue(nodes["variableaggregator_join"].ToJsonString());
        nodes["message_end"]["config"]!["text"]!.GetValue<string>().Should().Be("{{variableaggregator_join.value}}");
        JsonNode.DeepEquals(nodes["retrieval_memory"]["config"], JsonNode.Parse("""
            {"query":"{{sys.query}}","datasets":[],"settings":{"rerankCandidates":10,"topN":10,"expandGraph":true,"crossLanguages":["de"]}}
            """)).Should().BeTrue(nodes["retrieval_memory"].ToJsonString());
        converted.Unmapped.Select(element => element.Detail).Should().Contain(
        [
            "it has no type.",
            "its image input (sys.files) is not carried over; attach files with the run instead.",
            "its proxy is not carried over; the deployment's egress settings apply.",
            "it had 2 groups; Prism-RAG's aggregator takes one, so only the first (first) is kept. Add an aggregator for each other group.",
            "its target was not converted; connect the node again once the target is rebuilt.",
            "it searched memory, which is not converted; it searches its datasets.",
            "its rerank model rr@X is not imported; it ranks without one.",
            "its answer when nothing is found is not carried over; follow the node with a Switch on an empty result.",
        ]);
    }

    [Theory]
    [InlineData("Agent:QuietFoxesRun", "agent_quietfoxesrun")]
    [InlineData("begin", "begin")]
    [InlineData("1st step", "n_1st_step")]
    [InlineData("::", "node")]
    [InlineData("Message--Two", "message_two")]
    public void Node_ids_are_normalised(string source, string expected) => AgentDefinitionConverter.Normalise(source).Should().Be(expected);

    [Fact]
    public void Ids_that_normalise_alike_are_kept_apart()
    {
        var definition = JsonNode.Parse("""
            {"components":{
              "begin":{"obj":{"component_name":"Begin","params":{"mode":"task"}},"downstream":["A:b","a_b"]},
              "A:b":{"obj":{"component_name":"Message","params":{"content":["one"]}},"downstream":[]},
              "a_b":{"obj":{"component_name":"Message","params":{"content":["two"]}},"downstream":[]}
            }}
            """)!.AsObject();

        var converted = AgentDefinitionConverter.Convert(definition, _context);

        converted.NodeMap.Should().Equal(new Dictionary<string, string> { ["begin"] = "begin", ["A:b"] = "a_b", ["a_b"] = "a_b_2" });
        converted.Canvas["nodes"]![0]!["config"]!["mode"]!.GetValue<string>().Should().Be("task");
        converted.Unmapped.Should().BeEmpty();
    }
}
