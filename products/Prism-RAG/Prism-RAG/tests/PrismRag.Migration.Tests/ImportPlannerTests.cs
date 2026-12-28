using PrismRag.Migration.Planning;
using PrismRag.Migration.Reporting;

namespace PrismRag.Migration.Tests;

/// <summary>The planner (MAPPING.md, sections 4 to 6): the settings mapping table per template, and the plan of the fixture.</summary>
[Trait("Category", "Unit")]
public sealed class ImportPlannerTests
{
    private const string SizedSettings = """{"chunk_token_num":300,"delimiter":"\n!","overlapped_percent":20,"children_delimiter":"\n","enable_children":true,"auto_keywords":5,"auto_questions":2,"filename_embd_weight":0.3}""";

    // The settings mapping table: each template, and what each setting becomes under it.
    public static TheoryData<string, string, string[], string[]> Templates => new()
    {
        { "naive", "general", ["chunk_token_num", "delimiter", "overlapped_percent", "children_delimiter", "enable_children"], [] },
        { "general", "general", ["chunk_token_num", "delimiter", "overlapped_percent", "children_delimiter", "enable_children"], [] },
        { "manual", "manual", ["chunk_token_num", "delimiter", "overlapped_percent", "children_delimiter", "enable_children"], [] },
        { "paper", "paper", ["chunk_token_num", "delimiter", "overlapped_percent", "children_delimiter", "enable_children"], [] },
        { "book", "book", ["chunk_token_num", "delimiter", "overlapped_percent", "children_delimiter", "enable_children"], [] },
        { "laws", "laws", ["chunk_token_num", "delimiter", "overlapped_percent", "children_delimiter", "enable_children"], [] },
        { "audio", "audio", ["chunk_token_num", "delimiter", "overlapped_percent", "children_delimiter", "enable_children"], [] },
        { "email", "email", ["chunk_token_num", "delimiter", "overlapped_percent", "children_delimiter", "enable_children"], [] },
        { "qa", "qa", [], ["chunk_token_num", "delimiter", "overlapped_percent", "children_delimiter", "enable_children"] },
        { "table", "table", [], ["chunk_token_num", "delimiter", "overlapped_percent", "children_delimiter", "enable_children"] },
        { "presentation", "presentation", [], ["chunk_token_num", "delimiter", "overlapped_percent", "children_delimiter", "enable_children"] },
        { "picture", "picture", [], ["chunk_token_num", "delimiter", "overlapped_percent", "children_delimiter", "enable_children"] },
        { "one", "one", [], ["chunk_token_num", "delimiter", "overlapped_percent", "children_delimiter", "enable_children"] },
    };

    [Theory]
    [MemberData(nameof(Templates))]
    public void Settings_mapping_table_per_template(string source, string template, string[] chunking, string[] unused)
    {
        var report = new MigrationReport();

        var request = DatasetSettingsMapping.Map(TestExports.Dataset(source, SizedSettings), report, out var results);

        request["ingestionTemplate"]!["extends"]!.GetValue<string>().Should().Be("builtin/" + template + "@1");
        request["templates"]!.AsArray().Select(pin => pin!.GetValue<string>()).Should().Equal(request["ingestionTemplate"]!["name"]!.GetValue<string>());
        var stages = request["ingestionTemplate"]!["stages"]!;
        results.Where(result => result.Handling == SettingHandling.Mapped).Select(result => result.Setting).Should().BeEquivalentTo([.. chunking, "auto_keywords", "auto_questions", "filename_embd_weight"]);
        results.Where(result => result.Handling == SettingHandling.NotUsedByTemplate).Select(result => result.Setting).Should().BeEquivalentTo(unused);
        Enricher(stages, "keywords").Should().Be(5);
        Enricher(stages, "questions").Should().Be(2);
        stages["embed"]!["filenameWeight"]!.GetValue<double>().Should().Be(0.3);
        stages["embed"]!["fields"]!.AsArray().Select(field => field!.GetValue<string>()).Should().Equal("text");
        if (chunking.Length > 0)
        {
            stages["chunk"]!["chunker"]!.GetValue<string>().Should().Be(template == "general" ? "token" : template);
            stages["chunk"]!["chunkSize"]!.GetValue<int>().Should().Be(300);
            stages["chunk"]!["overlapPercent"]!.GetValue<int>().Should().Be(20);
            stages["chunk"]!["delimiters"]!.GetValue<string>().Should().Be("\n!");
            stages["chunk"]!["childDelimiters"]!.GetValue<string>().Should().Be("\n");
        }
        else
        {
            stages.AsObject().ContainsKey("chunk").Should().BeFalse("the template does not chunk by size");
        }

        report.Unmapped.Should().BeEmpty("every setting of this dataset is in the mapping table");
        report.Findings.Should().ContainSingle(finding => finding.Kind == FindingKind.Action, "enrichment needs a chat model");
    }

    [Fact]
    public void Unknown_settings_reported()
    {
        var report = new MigrationReport();

        DatasetSettingsMapping.Map(TestExports.Dataset("naive", """{"chunk_token_num":512,"mystery_option":true,"another":{"deep":[1,2,3,4,5,6,7,8,9,10,11,12,13,14,15,16,17,18,19,20,21,22,23,24,25]}}"""), report, out var results);

        results.Where(result => result.Handling == SettingHandling.Unknown).Select(result => result.Setting).Should().Equal("another", "mystery_option");
        report.Unmapped.Select(finding => finding.Message).Should().BeEquivalentTo(
        [
            "The setting another is not in the mapping and was left out (value {\"deep\":[1,2,3,4,5,6,7,8,9,10,11,12,13,14,15,16,17,18,19,...).",
            "The setting mystery_option is not in the mapping and was left out (value true).",
        ]);
    }

    [Fact]
    public void Settings_without_an_equivalent_are_reported_only_when_in_use()
    {
        var report = new MigrationReport();

        DatasetSettingsMapping.Map(
            TestExports.Dataset("naive", """{"raptor":{"use_raptor":true},"graphrag":{"use_graphrag":false},"tag_kb_ids":["kb-x"],"topn_tags":0,"toc_extraction":false,"table_context_size":2,"layout_recognize":"a layout model","html4excel":true,"task_page_size":12,"entity_types":[]}"""),
            report,
            out var results);

        results.Should().AllSatisfy(result => result.Handling.Should().Be(SettingHandling.NotCarriedOver));
        report.Unmapped.Select(finding => finding.Message.Split(':')[0]).Should().BeEquivalentTo(
            ["The setting raptor is not carried over", "The setting tag_kb_ids is not carried over", "The setting table_context_size is not carried over"]);
    }

    [Fact]
    public void Values_out_of_range_are_brought_within_it_with_a_warning()
    {
        var report = new MigrationReport();

        var request = DatasetSettingsMapping.Map(
            TestExports.Dataset("laws", """{"chunk_token_num":20000,"overlapped_percent":0.8,"auto_keywords":99,"auto_questions":40,"filename_embd_weight":3,"pages":[[3,10],[20,30]],"layout_recognize":false}""", language: "Klingon", priority: 150),
            report,
            out _);

        var stages = request["ingestionTemplate"]!["stages"]!;
        stages["chunk"]!["chunkSize"]!.GetValue<int>().Should().Be(8192);
        stages["chunk"]!["overlapPercent"]!.GetValue<int>().Should().Be(50, "a fraction is read as a share and capped at half");
        Enricher(stages, "keywords").Should().Be(30);
        Enricher(stages, "questions").Should().Be(10);
        stages["embed"]!["filenameWeight"]!.GetValue<double>().Should().Be(1);
        stages["parse"]!["pageRanges"]!.GetValue<string>().Should().Be("3-10,20-30");
        stages["parse"]!["ocr"]!.GetValue<bool>().Should().BeFalse("plain text reading is the closest to no layout recognition");
        request["priority"]!.GetValue<int>().Should().Be(100);
        request.ContainsKey("language").Should().BeFalse();
        report.Findings.Where(finding => finding.Kind == FindingKind.Warning).Should().HaveCount(3);
        report.Unmapped.Should().ContainSingle().Which.Message.Should().Contain("Klingon");
    }

    [Fact]
    public void An_unknown_template_becomes_general_and_is_reported()
    {
        var report = new MigrationReport();

        var request = DatasetSettingsMapping.Map(TestExports.Dataset("knowledge_graph", "{}"), report, out _);

        request["templates"]!.AsArray().Select(pin => pin!.GetValue<string>()).Should().Equal("builtin/general@1");
        request.ContainsKey("ingestionTemplate").Should().BeFalse("nothing differs from the built-in template");
        report.Unmapped.Should().ContainSingle().Which.Message.Should().Contain("'knowledge_graph'");
    }

    [Theory]
    [InlineData("\n", new[] { "\n" })]
    [InlineData("\n!?。", new[] { "\n", "!", "?", "。" })]
    [InlineData("`##`\n`---`", new[] { "##", "\n", "---" })]
    [InlineData("!!`", new[] { "!", "`" })]
    [InlineData("😀a", new[] { "😀", "a" })]
    public void Delimiters_are_characters__or_text_between_backticks(string text, string[] expected) =>
        DatasetSettingsMapping.Delimiters(text).Should().Equal(expected);

    [Fact]
    public void Plan_of_the_fixture()
    {
        var plan = ImportPlanner.Plan(TestExports.Read(), TestExports.ScriptedOptions());

        plan.Steps.Select(step => step.Key).Should().Equal(
            "user:u-alice", "user:u-bob", "user:u-carol",
            "workspace:u-alice", "workspace:u-bob",
            "member:ut-1", "member:ut-2", "member:ut-3", "member:ut-4",
            "provider:u-alice:fixtureai", "model:1", "model:2",
            "default:u-alice:chat", "default:u-alice:embedding",
            "dataset:kb-manuals", "dataset:kb-faq", "dataset:kb-bob",
            "document:doc-warranty", "document:doc-returns", "document:doc-faq", "document:doc-bob",
            "assistant:dlg-support",
            "agent:cv-qa", "agent:cv-router");
        for (var index = 0; index < plan.Steps.Count; index++)
        {
            plan.Steps[index].DependsOn.Should().AllSatisfy(key => plan.Steps.Take(index).Select(step => step.Key).Should().Contain(key), $"{plan.Steps[index].Key} runs after what it needs");
        }

        var members = plan.Steps.OfType<MemberStep>().ToDictionary(step => step.Key, step => step.Role);
        members.Should().Equal(new Dictionary<string, string> { ["member:ut-1"] = "admin", ["member:ut-2"] = "editor", ["member:ut-3"] = "admin", ["member:ut-4"] = "editor" });
        plan.Steps.OfType<UserStep>().Single(step => step.Key == "user:u-carol").Active.Should().BeFalse();
        var provider = plan.Steps.OfType<ProviderStep>().Single();
        (provider.ProviderId, provider.Name, provider.BaseUrl, provider.SourceFactory).Should().Be(("scripted", "fixtureai", null, "FixtureAI"));
        plan.Steps.OfType<ModelStep>().Select(step => (step.Name, string.Join(',', step.Capabilities))).Should().Equal(("scripted-chat", "chat"), ("scripted-embed", "embedding"));
        plan.Steps.OfType<DefaultModelStep>().Select(step => (step.Capability, step.Reference)).Should().Equal(("chat", "scripted-chat@fixtureai@scripted"), ("embedding", "scripted-embed@fixtureai@scripted"));

        var manuals = plan.Steps.OfType<DatasetStep>().First();
        manuals.Request.ToJsonString().Should().Be(
            """{"name":"Product manuals","description":"Warranty and returns","priority":10,"language":"en","ingestionTemplate":{"template":"prism.rag/1.0","kind":"ingestion","name":"import-kbmanuals","description":"The settings of the imported dataset Product manuals.","extends":"builtin/general@1","stages":{"parse":{"ocr":false,"parser":"auto"},"chunk":{"chunker":"token","chunkSize":256,"overlapPercent":10,"delimiters":"\n\u3002\u0060##\u0060"},"embed":{"fields":["text"],"filenameWeight":0.2}}},"templates":["import-kbmanuals"],"sharingScope":"workspace","embeddingModel":"scripted-embed@fixtureai@scripted"}""");
        manuals.Uses.Should().Equal(new SoftReference("embeddingModel", "model:2"));
        var bob = plan.Steps.OfType<DatasetStep>().Last();
        bob.Request["language"]!.GetValue<string>().Should().Be("zh");
        bob.Request.ContainsKey("embeddingModel").Should().BeFalse();

        var document = plan.Steps.OfType<DocumentStep>().First();
        document.FilePath.Should().EndWith(Path.Combine("objects", "folder-1", "warranty.txt"));
        document.WorkspaceKey.Should().Be("workspace:u-alice");

        var report = plan.Report;
        report.Unmapped.Select(finding => finding.Subject + ": " + finding.Message).Should().Contain(
        [
            "UnknownVendor in Alice's team: The provider UnknownVendor has no Prism-RAG provider in the mapping; its 1 models are not imported. Name one in the import options' \"providers\" and run the import again.",
            "Product manuals (kb-manuals): The setting mystery_option is not in the mapping and was left out (value true).",
            "Support FAQ (kb-faq): The setting raptor is not carried over: summary trees are made by a compilation template group in Prism-RAG; set one up for the dataset.",
            "Bob notes (kb-bob): The setting graphrag is not carried over: knowledge graphs are made by a compilation template group in Prism-RAG; set one up for the dataset.",
            "Bob notes (kb-bob): The setting tag_kb_ids is not carried over: tag sets are set up again in Prism-RAG (the dataset's auto tags, from a tag-source dataset).",
            "Bob notes (kb-bob): Its embedding model other-embed@ElsewhereAI is not imported; it uses the workspace's default embedding model.",
            "Ingest PDFs (cv-pipeline): It is a 'dataflow_canvas' graph, an ingestion pipeline, which is not imported; build it again as a Prism-RAG pipeline.",
        ]);
        report.Findings.Should().Contain(finding => finding.Kind == FindingKind.Action && finding.Message.Contains("alice@example.com owned it", StringComparison.Ordinal));
        report.Findings.Should().Contain(finding => finding.Kind == FindingKind.Action && finding.Message.StartsWith("Its API key is not carried over", StringComparison.Ordinal), "the options gave no key");
        report.Findings.Should().Contain(finding => finding.Kind == FindingKind.Action && finding.Message.StartsWith("Passwords are not carried over", StringComparison.Ordinal));
        report.Findings.Should().Contain(finding => finding.Kind == FindingKind.Warning && finding.Subject == "Support FAQ (kb-faq)" && finding.Message.StartsWith("Only its creator saw it", StringComparison.Ordinal));
        report.Findings.Should().Contain(finding => finding.Kind == FindingKind.Note && finding.Area == "export" && finding.Message.Contains("secret values", StringComparison.Ordinal));
        report.Findings.Should().Contain(finding => finding.Kind == FindingKind.Note && finding.Area == "user" && finding.Message.Contains("deactivated", StringComparison.Ordinal));
    }

    [Fact]
    public void Without_the_options_the_fixture_s_provider_is_unmapped__and_what_needs_it_falls_back_to_the_defaults()
    {
        var plan = ImportPlanner.Plan(TestExports.Read(), new ImportOptions());

        plan.Steps.OfType<ProviderStep>().Should().BeEmpty();
        plan.Steps.OfType<ModelStep>().Should().BeEmpty();
        plan.Steps.OfType<DefaultModelStep>().Should().BeEmpty();
        plan.Steps.OfType<DatasetStep>().Should().AllSatisfy(step => step.Request.ContainsKey("embeddingModel").Should().BeFalse());
        plan.Steps.OfType<AssistantStep>().Single().Request.ContainsKey("chatModel").Should().BeFalse();
        plan.Report.Unmapped.Select(finding => finding.Subject).Should().Contain(["FixtureAI in Alice's team", "default chat model of Alice's team", "default embedding model of Alice's team"]);
    }

    [Fact]
    public void A_credential_in_the_options_leaves_no_action_for_the_key()
    {
        var plan = ImportPlanner.Plan(TestExports.Read(), TestExports.ScriptedOptions("given-at-run-time"));

        plan.Report.Findings.Should().NotContain(finding => finding.Message.StartsWith("Its API key is not carried over", StringComparison.Ordinal));
        plan.Steps.Select(step => step.Fingerprint).Should().OnlyHaveUniqueItems();
        string.Concat(plan.Steps.Select(step => step.Fingerprint)).Should().NotContain("given-at-run-time");
        plan.Steps.OfType<ProviderStep>().Single().Fingerprint.Should().Be(ImportPlanner.Plan(TestExports.Read(), TestExports.ScriptedOptions()).Steps.OfType<ProviderStep>().Single().Fingerprint, "a key is not part of what a step is");
    }

    [Fact]
    public void Assistant_settings_mapped()
    {
        var plan = ImportPlanner.Plan(TestExports.Read(), TestExports.ScriptedOptions());

        var assistant = plan.Steps.OfType<AssistantStep>().Single();
        assistant.Request.ToJsonString().Should().Be(
            """{"name":"Support assistant","description":"Answers from the manuals","chatModel":"scripted-chat@fixtureai@scripted","temperature":0.2,"topP":0.9,"maxOutputTokens":512,"preset":"manual","emptyResponse":"I could not find that in the manuals.","variables":[{"key":"tone","optional":true}],"greeting":"Hello! Ask me about our products.","systemPrompt":"You answer from the knowledge base.\n{knowledge}\nAnswer in a {tone} tone.","features":{"keywordAnalysis":false,"citations":true,"multiTurn":true,"textToSpeech":false},"retrieval":{"similarityThreshold":0.1,"keywordWeight":0.7,"rerankCandidates":1024,"topN":6,"keywordAnalysis":false,"multiTurn":true}}""");
        assistant.DatasetKeys.Should().Equal("dataset:kb-manuals");
        assistant.Uses.Should().Equal(new SoftReference("chatModel", "model:1"));
        plan.Report.Unmapped.Where(finding => finding.Area == "assistant").Select(finding => finding.Message).Should().BeEquivalentTo(
            ["The prompt setting reasoning is not in the mapping and was left out.", "Its dataset kb-gone is not in the export; it answers without it."]);
    }

    [Fact]
    public void Agents_are_converted_in_the_plan_with_their_unmapped_elements_reported()
    {
        var plan = ImportPlanner.Plan(TestExports.Read(), TestExports.ScriptedOptions());

        var qa = plan.Steps.OfType<AgentStep>().First();
        qa.Name.Should().Be("Manual helper");
        qa.Tags.Should().Equal("support", "manuals");
        qa.DatasetKeys.Should().Equal("dataset:kb-manuals");
        qa.DependsOn.Should().Equal("workspace:u-alice", "dataset:kb-manuals");
        plan.Report.Unmapped.Where(finding => finding.Area == "agent" && finding.Subject.StartsWith("Manual helper", StringComparison.Ordinal)).Should().BeEmpty();
        plan.Report.Unmapped.Count(finding => finding.Area == "agent" && finding.Subject.StartsWith("Feedback router", StringComparison.Ordinal)).Should().Be(AgentDefinitionConverterTests.RouterUnmapped.Length);
    }

    [Fact]
    public void Duplicate_emails_and_orphans_are_reported()
    {
        var export = TestExports.Read();
        var broken = export with
        {
            Users = [.. export.Users, export.Users[0] with { Id = "u-alice-2", Email = "ALICE@example.com" }],
            Memberships = [.. export.Memberships, new Export.SourceMembership("ut-9", "u-nobody", "u-alice", "normal", Export.SourceDefaults.None), new Export.SourceMembership("ut-10", "u-bob", "u-bob", "guest", Export.SourceDefaults.None)],
            Datasets = [.. export.Datasets, export.Datasets[0] with { Id = "kb-orphan", TenantId = "t-none" }],
            Documents = [.. export.Documents, export.Documents[0] with { Id = "doc-orphan", DatasetId = "kb-none" }, export.Documents[1] with { Id = "doc-other", Template = "qa" }],
            Assistants = [.. export.Assistants, export.Assistants[0] with { Id = "dlg-orphan", TenantId = "t-none", MetadataFilter = true }, export.Assistants[0] with { Id = "dlg-filter", MetadataFilter = true, RerankModel = "rerank-x@FixtureAI" }],
            Agents = [.. export.Agents, export.Agents[0] with { Id = "cv-orphan", TenantId = "t-none" }],
        };

        var plan = ImportPlanner.Plan(broken, TestExports.ScriptedOptions());

        var messages = plan.Report.Findings.Select(finding => $"{finding.Kind} {finding.Subject}: {finding.Message}").ToList();
        messages.Should().Contain("Warning ALICE@example.com (u-alice-2): Another user of the export has the same email address; this one is not imported.");
        messages.Should().Contain("Note ut-9: Its user or its tenant is not in the export; it is not imported.");
        messages.Should().Contain("Unmapped bob@example.com in Bob's space: The role 'guest' has no equivalent; the user is invited as an editor.");
        messages.Should().Contain("Warning Product manuals (kb-orphan): Its tenant is not in the export; it is not imported.");
        messages.Should().Contain("Note warranty.txt (doc-orphan): Its dataset is not imported; it is not imported either.");
        messages.Should().Contain("Warning returns.md (doc-other): It was chunked with the template 'qa' and its dataset with 'naive'; it is ingested with the dataset's.");
        messages.Should().Contain("Warning Support assistant (dlg-orphan): Its tenant is not in the export; it is not imported.");
        messages.Should().Contain("Unmapped Support assistant (dlg-filter): Its metadata filter is not carried over; set the retrieval's metadata filter again.");
        messages.Should().Contain("Unmapped Support assistant (dlg-filter): Its rerank model rerank-x@FixtureAI is not imported; it ranks without one.");
        messages.Should().Contain("Warning Manual helper (cv-orphan): Its tenant is not in the export; it is not imported.");
    }

    private static int Enricher(System.Text.Json.Nodes.JsonNode stages, string enricher) =>
        stages["enrich"]!.AsArray().Single(item => item!["enricher"]!.GetValue<string>() == enricher)!["count"]!.GetValue<int>();
}
