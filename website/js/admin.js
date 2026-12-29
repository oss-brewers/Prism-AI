/**
 * Prism AI Suite — Admin Portal Logic
 */
(function (window, document) {
  "use strict";

  var SESSION_KEY = "prism_admin_authenticated_v1";

  async function sha256Hex(text) {
    var data = new TextEncoder().encode(text);
    var hash = await window.crypto.subtle.digest("SHA-256", data);
    return Array.from(new Uint8Array(hash))
      .map(function (b) { return b.toString(16).padStart(2, "0"); })
      .join("");
  }

  function showToast(id, message, isError) {
    var el = document.getElementById(id);
    if (!el) return;
    el.textContent = message;
    el.classList.toggle("admin-toast--error", Boolean(isError));
    el.hidden = false;
    setTimeout(function () { el.hidden = true; }, 3500);
  }

  function saveOverrides(patch) {
    var current = {};
    try {
      current = JSON.parse(localStorage.getItem(window.PrismAnalytics.OVERRIDE_KEY) || "{}");
    } catch (e) {
      current = {};
    }
    Object.keys(patch).forEach(function (k) {
      current[k] = patch[k];
    });
    localStorage.setItem(window.PrismAnalytics.OVERRIDE_KEY, JSON.stringify(current));
  }

  function renderDashboard() {
    var cfg = window.PrismAnalytics.getEffectiveConfig();
    var ga = cfg.analytics || {};
    var ann = cfg.announcement || {};
    var events = window.PrismAnalytics.getLocalEvents();

    // Populate GA4 form
    document.getElementById("ga-measurement-id").value = ga.measurementId || "";
    document.getElementById("ga-enabled").checked = Boolean(ga.enabled);
    document.getElementById("ga-anonymize").checked = ga.anonymizeIp !== false;
    document.getElementById("ga-debug").checked = Boolean(ga.debugMode);

    // Populate Banner form
    document.getElementById("banner-enabled").checked = Boolean(ann.enabled);
    document.getElementById("banner-badge").value = ann.badge || "";
    document.getElementById("banner-text").value = ann.text || "";
    document.getElementById("banner-link-text").value = ann.linkText || "";
    document.getElementById("banner-link-url").value = ann.linkUrl || "";

    // Update KPIs
    var isReal = window.PrismAnalytics.isRealMeasurementId(ga.measurementId);
    document.getElementById("kpi-ga-id").textContent = ga.measurementId || "Unset";
    document.getElementById("kpi-ga-state").textContent = !ga.enabled
      ? "Tracking disabled"
      : (isReal ? "Live GA4 measurement active" : "Placeholder ID (local preview)");
    document.getElementById("kpi-events-count").textContent = String(events.length);
    document.getElementById("kpi-pageviews-count").textContent = String(
      events.filter(function (e) { return e.event === "page_view"; }).length
    );
    document.getElementById("kpi-banner-state").textContent = ann.enabled ? "Enabled" : "Hidden";

    renderEventsTable(events);
  }

  function renderEventsTable(events) {
    var tbody = document.getElementById("events-tbody");
    if (!tbody) return;
    tbody.innerHTML = "";

    if (!events.length) {
      var emptyRow = document.createElement("tr");
      var td = document.createElement("td");
      td.colSpan = 4;
      td.textContent = "No events recorded yet.";
      td.style.color = "var(--text-tertiary)";
      emptyRow.appendChild(td);
      tbody.appendChild(emptyRow);
      return;
    }

    events.slice(0, 40).forEach(function (item) {
      var tr = document.createElement("tr");

      var tdTime = document.createElement("td");
      tdTime.textContent = new Date(item.timestamp).toLocaleString();
      tr.appendChild(tdTime);

      var tdEvent = document.createElement("td");
      var badge = document.createElement("span");
      badge.className = "admin-badge";
      badge.textContent = item.event;
      tdEvent.appendChild(badge);
      tr.appendChild(tdEvent);

      var tdPage = document.createElement("td");
      tdPage.textContent = item.page || "index.html";
      tr.appendChild(tdPage);

      var tdParams = document.createElement("td");
      var code = document.createElement("code");
      code.textContent = JSON.stringify(item.params || {});
      tdParams.appendChild(code);
      tr.appendChild(tdParams);

      tbody.appendChild(tr);
    });
  }

  function unlockDashboard() {
    document.getElementById("admin-login-view").hidden = true;
    document.getElementById("admin-dashboard-view").hidden = false;
    document.getElementById("admin-logout-btn").hidden = false;
    renderDashboard();
  }

  function downloadFile(filename, content, mimeType) {
    var blob = new Blob([content], { type: mimeType || "text/plain" });
    var url = URL.createObjectURL(blob);
    var a = document.createElement("a");
    a.href = url;
    a.download = filename;
    document.body.appendChild(a);
    a.click();
    document.body.removeChild(a);
    URL.revokeObjectURL(url);
  }

  document.addEventListener("DOMContentLoaded", function () {
    var loginForm = document.getElementById("admin-login-form");
    var logoutBtn = document.getElementById("admin-logout-btn");

    if (sessionStorage.getItem(SESSION_KEY) === "1") {
      unlockDashboard();
    }

    if (loginForm) {
      loginForm.addEventListener("submit", async function (ev) {
        ev.preventDefault();
        var input = document.getElementById("admin-passphrase").value;
        var expected = (window.PRISM_SITE_CONFIG && window.PRISM_SITE_CONFIG.admin && window.PRISM_SITE_CONFIG.admin.passphraseHash) || "";
        var digest = await sha256Hex(input);
        if (digest === expected) {
          sessionStorage.setItem(SESSION_KEY, "1");
          document.getElementById("login-error").hidden = true;
          window.PrismAnalytics.trackEvent("admin_login", { status: "success" });
          unlockDashboard();
        } else {
          document.getElementById("login-error").hidden = false;
          window.PrismAnalytics.trackEvent("admin_login", { status: "failed" });
        }
      });
    }

    if (logoutBtn) {
      logoutBtn.addEventListener("click", function () {
        sessionStorage.removeItem(SESSION_KEY);
        window.location.reload();
      });
    }

    document.getElementById("ga-form").addEventListener("submit", function (ev) {
      ev.preventDefault();
      var measurementId = document.getElementById("ga-measurement-id").value.trim();
      saveOverrides({
        analytics: {
          measurementId: measurementId,
          enabled: document.getElementById("ga-enabled").checked,
          anonymizeIp: document.getElementById("ga-anonymize").checked,
          debugMode: document.getElementById("ga-debug").checked
        }
      });
      window.PrismAnalytics.trackEvent("admin_ga_updated", { measurement_id: measurementId });
      renderDashboard();
      showToast("ga-toast", "Google Analytics settings saved to browser storage. Use Export config.js to persist in repo.");
    });

    document.getElementById("ga-test-btn").addEventListener("click", function () {
      window.PrismAnalytics.trackEvent("admin_test_event", { source: "admin_portal" });
      renderDashboard();
      showToast("ga-toast", "Test event dispatched to gtag() and recorded in local telemetry log.");
    });

    document.getElementById("banner-form").addEventListener("submit", function (ev) {
      ev.preventDefault();
      saveOverrides({
        announcement: {
          enabled: document.getElementById("banner-enabled").checked,
          badge: document.getElementById("banner-badge").value.trim(),
          text: document.getElementById("banner-text").value.trim(),
          linkText: document.getElementById("banner-link-text").value.trim(),
          linkUrl: document.getElementById("banner-link-url").value.trim()
        }
      });
      window.PrismAnalytics.trackEvent("admin_banner_updated", {});
      renderDashboard();
      showToast("banner-toast", "Announcement banner updated.");
    });

    document.getElementById("refresh-events-btn").addEventListener("click", renderDashboard);

    document.getElementById("clear-events-btn").addEventListener("click", function () {
      window.PrismAnalytics.clearLocalEvents();
      renderDashboard();
    });

    document.getElementById("export-events-btn").addEventListener("click", function () {
      var events = window.PrismAnalytics.getLocalEvents();
      downloadFile("prism-telemetry-events.json", JSON.stringify(events, null, 2), "application/json");
    });

    document.getElementById("export-config-btn").addEventListener("click", function () {
      var cfg = window.PrismAnalytics.getEffectiveConfig();
      var output = "window.PRISM_SITE_CONFIG = " + JSON.stringify(cfg, null, 2) + ";\n";
      downloadFile("config.js", output, "application/javascript");
    });

    document.getElementById("reset-overrides-btn").addEventListener("click", function () {
      localStorage.removeItem(window.PrismAnalytics.OVERRIDE_KEY);
      renderDashboard();
      showToast("ga-toast", "Browser overrides cleared; reverted to js/config.js defaults.");
    });
  });
})(window, document);
