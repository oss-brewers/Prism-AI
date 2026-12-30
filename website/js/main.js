/**
 * Prism AI Suite — Landing Page Interactivity
 */
(function (window, document) {
  "use strict";

  var TERM_COMMANDS = {
    workflow: [
      "git clone https://github.com/oss-brewers/Prism-AI.git",
      "cd Prism-AI/products/Prism-Workflow",
      "",
      "dotnet build Prism.Workflows.slnx",
      "dotnet test Prism.Workflows.slnx",
      "dotnet run --project src/Prism.Workflows.Service/Prism.Workflows.Service.csproj"
    ].join("\n"),
    gateway: [
      "cd Prism-AI/products/Prism-Gateway",
      "./build.ps1 build",
      "./build.ps1 test-unit",
      "./build.ps1 verify"
    ].join("\n"),
    agents: [
      "cd Prism-AI/products/Prism-Agents",
      "./build.ps1 gateway-feed",
      "./build.ps1 workflow-feed",
      "./build.ps1 build && ./build.ps1 test-unit"
    ].join("\n"),
    rag: [
      "# Requires .NET SDK 11.0.100, Node.js 22+, PowerShell 7",
      "cd Prism-AI/products/Prism-RAG/Prism-RAG",
      "./build.ps1 restore",
      "./build.ps1 verify && ./build.ps1 test-unit"
    ].join("\n"),
    studio: [
      "cd Prism-AI/products/Prism-Studio",
      "./build.ps1 feeds   # packs Gateway, Workflow & Agents locally",
      "./build.ps1 build"
    ].join("\n")
  };

  var CODE_SNIPPETS = {
    agent: [
      "// Governed agent with budgets, MCP policy & audit store",
      "builder.Services.AddPrismAgents(agents =>",
      "{",
      "    agents.UseGatewayClient();",
      "    agents.UseWorkflowDurability();",
      "    agents.WithDefaultLimits(maxSteps: 12, maxTokens: 32_000);",
      "    agents.RequireApprovalFor(\"filesystem.write\", \"sql.execute\");",
      "    agents.AddAuditStore(postgresConnectionString);",
      "});"
    ].join("\n"),
    workflow: [
      "// Durable workflow with checkpointing & quorum approval gate",
      "var flow = WorkflowBuilder.Create(\"invoice-review\")",
      "    .Step(\"extract\", ctx => ctx.RunAgentAsync(\"extractor\"))",
      "    .WaitForApproval(\"finance-signoff\", gate => gate",
      "        .RequireQuorum(2)",
      "        .EnforceSegregationOfDuties()",
      "        .WithDeadline(TimeSpan.FromHours(24)))",
      "    .Step(\"post-ledger\", ctx => ctx.InvokeToolAsync(\"erp.post\"))",
      "    .Build();"
    ].join("\n"),
    rag: [
      "// Cited hybrid + graph retrieval via Prism RAG .NET client",
      "var response = await ragClient.QueryAsync(new RagQueryRequest",
      "{",
      "    TenantId = tenant.Id,",
      "    KnowledgeBaseId = \"engineering-handbook\",",
      "    Query = \"What is our W3C traceparent contract across seams?\",",
      "    Strategy = RetrievalStrategy.HybridGraph,",
      "    IncludeCitations = true",
      "});"
    ].join("\n"),
    gateway: [
      "// Unified OpenAI-shaped gateway with fallback & tenant cost ledger",
      "builder.Services.AddPrismGateway(gw =>",
      "{",
      "    gw.AddProvider(\"azure-openai\", cfg => cfg.WithPrimaryModel(\"gpt-4.1\"));",
      "    gw.AddFallback(\"anthropic\", cfg => cfg.WithModel(\"claude-sonnet-4\"));",
      "    gw.EnforceTenantQuotas(monthlyUsdCap: 500m);",
      "    gw.EnableUsageLedger(postgresConnectionString);",
      "});"
    ].join("\n")
  };

  var DIAGRAMS = {
    overview: {
      src: "assets/images/prism-suite-overview.svg",
      alt: "Prism AI Suite 4-layer architecture overview",
      caption: "Five components in four layers. Dependencies point down; tenant, run, trace, and audit cross every seam."
    },
    request: {
      src: "assets/images/prism-suite-request.svg",
      alt: "Prism AI Suite end-to-end request sequence diagram",
      caption: "One request end-to-end: Studio -> Agents -> Workflow & RAG -> Gateway with W3C traceparent propagation."
    },
    lineage: {
      src: "assets/images/prism-suite-lineage.svg",
      alt: "Prism AI Suite audit lineage diagram",
      caption: "Immutable audit lineage linking workspace, published version, run ID, tool calls, and model usage."
    },
    minimal: {
      src: "assets/images/prism-suite-minimal-profile.svg",
      alt: "Prism AI Suite minimal single-container profile",
      caption: "Minimal deployment profile: one .NET host container and PostgreSQL with in-process seams."
    },
    plan: {
      src: "assets/images/prism-suite-plan-order.svg",
      alt: "Prism AI Suite simplification plan phases",
      caption: "Phased simplification plan ensuring single ownership for every concern across the suite."
    }
  };

  function applyAnnouncement() {
    var cfg = window.PrismAnalytics ? window.PrismAnalytics.getEffectiveConfig() : (window.PRISM_SITE_CONFIG || {});
    var bar = document.getElementById("prism-announcement");
    if (!bar || !cfg.announcement || !cfg.announcement.enabled) return;

    document.getElementById("announcement-badge").textContent = cfg.announcement.badge || "Update";
    document.getElementById("announcement-text").textContent = cfg.announcement.text || "";
    var link = document.getElementById("announcement-link");
    if (cfg.announcement.linkUrl) {
      link.href = cfg.announcement.linkUrl;
      link.textContent = (cfg.announcement.linkText || "Learn more") + " \u2192";
    } else {
      link.hidden = true;
    }
    bar.hidden = false;
  }

  function setupMobileNav() {
    var nav = document.getElementById("top-nav");
    var toggle = document.getElementById("nav-toggle");
    if (!nav || !toggle) return;

    toggle.addEventListener("click", function () {
      var open = nav.classList.toggle("is-open");
      toggle.setAttribute("aria-expanded", String(open));
    });
  }

  function setupTerminalTabs() {
    var buttons = document.querySelectorAll("[data-term-tab]");
    var codeEl = document.getElementById("term-code");
    var copyBtn = document.getElementById("copy-term-btn");
    if (!buttons.length || !codeEl) return;

    buttons.forEach(function (btn) {
      btn.addEventListener("click", function () {
        var key = btn.getAttribute("data-term-tab");
        buttons.forEach(function (b) { b.classList.remove("is-active"); });
        btn.classList.add("is-active");
        codeEl.textContent = TERM_COMMANDS[key] || "";
        if (window.PrismAnalytics) {
          window.PrismAnalytics.trackEvent("tab_switch", { group: "quickstart", tab: key });
        }
      });
    });

    if (copyBtn) {
      copyBtn.addEventListener("click", function () {
        copyText(codeEl.textContent, copyBtn, "Copy");
        if (window.PrismAnalytics) {
          window.PrismAnalytics.trackEvent("copy_command", { group: "quickstart" });
        }
      });
    }
  }

  function setupCodeTabs() {
    var buttons = document.querySelectorAll("[data-code-tab]");
    var codeEl = document.getElementById("code-snippet");
    var copyBtn = document.getElementById("copy-code-btn");
    if (!buttons.length || !codeEl) return;

    codeEl.textContent = CODE_SNIPPETS.agent;

    buttons.forEach(function (btn) {
      btn.addEventListener("click", function () {
        var key = btn.getAttribute("data-code-tab");
        buttons.forEach(function (b) { b.classList.remove("is-active"); });
        btn.classList.add("is-active");
        codeEl.textContent = CODE_SNIPPETS[key] || "";
        if (window.PrismAnalytics) {
          window.PrismAnalytics.trackEvent("tab_switch", { group: "code_example", tab: key });
        }
      });
    });

    if (copyBtn) {
      copyBtn.addEventListener("click", function () {
        copyText(codeEl.textContent, copyBtn, "Copy Snippet");
        if (window.PrismAnalytics) {
          window.PrismAnalytics.trackEvent("copy_command", { group: "code_example" });
        }
      });
    }
  }

  function setupArchitectureSwitcher() {
    var diagramBtns = document.querySelectorAll("[data-diagram-btn]");
    var layers = document.querySelectorAll(".prism-layer[data-diagram]");
    var img = document.getElementById("diagram-img");
    var caption = document.getElementById("diagram-caption");
    var rawLink = document.getElementById("diagram-open-raw");
    if (!img) return;

    function selectDiagram(key) {
      var info = DIAGRAMS[key];
      if (!info) return;
      img.src = info.src;
      img.alt = info.alt;
      if (caption) caption.textContent = info.caption;
      if (rawLink) rawLink.href = info.src;

      diagramBtns.forEach(function (b) {
        b.classList.toggle("is-active", b.getAttribute("data-diagram-btn") === key);
      });
      layers.forEach(function (l) {
        l.classList.toggle("is-active", l.getAttribute("data-diagram") === key);
      });

      if (window.PrismAnalytics) {
        window.PrismAnalytics.trackEvent("diagram_view", { diagram: key });
      }
    }

    diagramBtns.forEach(function (btn) {
      btn.addEventListener("click", function () {
        selectDiagram(btn.getAttribute("data-diagram-btn"));
      });
    });

    layers.forEach(function (layer) {
      layer.addEventListener("click", function () {
        selectDiagram(layer.getAttribute("data-diagram"));
      });
    });
  }

  function copyText(text, btn, defaultLabel) {
    if (navigator.clipboard && navigator.clipboard.writeText) {
      navigator.clipboard.writeText(text).then(function () {
        btn.textContent = "Copied!";
        setTimeout(function () { btn.textContent = defaultLabel; }, 1600);
      });
    }
  }

  document.addEventListener("DOMContentLoaded", function () {
    applyAnnouncement();
    setupMobileNav();
    setupTerminalTabs();
    setupCodeTabs();
    setupArchitectureSwitcher();
  });
})(window, document);
