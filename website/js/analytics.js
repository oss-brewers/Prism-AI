/**
 * Prism AI Suite — Google Analytics 4 (gtag.js) & Telemetry Helper
 */
(function (window, document) {
  "use strict";

  var OVERRIDE_KEY = "prism_site_overrides_v1";
  var EVENTS_KEY = "prism_analytics_events_v1";
  var MAX_LOCAL_EVENTS = 150;

  function deepMerge(base, override) {
    var out = JSON.parse(JSON.stringify(base || {}));
    if (!override || typeof override !== "object") return out;
    Object.keys(override).forEach(function (k) {
      if (
        override[k] &&
        typeof override[k] === "object" &&
        !Array.isArray(override[k]) &&
        out[k] &&
        typeof out[k] === "object"
      ) {
        out[k] = deepMerge(out[k], override[k]);
      } else {
        out[k] = override[k];
      }
    });
    return out;
  }

  function getOverrides() {
    try {
      var raw = localStorage.getItem(OVERRIDE_KEY);
      return raw ? JSON.parse(raw) : {};
    } catch (e) {
      return {};
    }
  }

  function getEffectiveConfig() {
    return deepMerge(window.PRISM_SITE_CONFIG || {}, getOverrides());
  }

  function isRealMeasurementId(id) {
    return typeof id === "string" && /^G-[A-Z0-9]{6,}$/i.test(id) && id !== "G-PRISMAI000" && id !== "G-XXXXXXXXXX";
  }

  function logLocalEvent(name, params) {
    try {
      var existing = JSON.parse(localStorage.getItem(EVENTS_KEY) || "[]");
      existing.unshift({
        id: Date.now().toString(36) + "-" + Math.random().toString(36).slice(2, 6),
        timestamp: new Date().toISOString(),
        event: name,
        page: window.location.pathname.split("/").pop() || "index.html",
        params: params || {}
      });
      if (existing.length > MAX_LOCAL_EVENTS) {
        existing.length = MAX_LOCAL_EVENTS;
      }
      localStorage.setItem(EVENTS_KEY, JSON.stringify(existing));
    } catch (e) {
      // Ignore storage quota errors
    }
  }

  function initGoogleAnalytics() {
    var cfg = getEffectiveConfig();
    var ga = cfg.analytics || {};
    var footerStatus = document.getElementById("footer-ga-status");

    window.dataLayer = window.dataLayer || [];
    window.gtag = window.gtag || function () {
      window.dataLayer.push(arguments);
    };

    if (!ga.enabled) {
      if (footerStatus) footerStatus.textContent = "Disabled";
      return;
    }

    var id = (ga.measurementId || "").trim();
    if (isRealMeasurementId(id)) {
      var script = document.createElement("script");
      script.async = true;
      script.src = "https://www.googletagmanager.com/gtag/js?id=" + encodeURIComponent(id);
      document.head.appendChild(script);

      window.gtag("js", new Date());
      window.gtag("config", id, {
        anonymize_ip: ga.anonymizeIp !== false,
        debug_mode: Boolean(ga.debugMode)
      });

      if (footerStatus) footerStatus.textContent = "GA4 Active (" + id + ")";
    } else {
      if (footerStatus) footerStatus.textContent = "GA4 Local Preview (configure ID in Admin)";
    }

    logLocalEvent("page_view", {
      title: document.title,
      measurement_id: id || "unset"
    });
  }

  function trackEvent(eventName, params) {
    var cfg = getEffectiveConfig();
    var ga = cfg.analytics || {};
    logLocalEvent(eventName, params);

    if (ga.enabled && typeof window.gtag === "function" && isRealMeasurementId(ga.measurementId)) {
      window.gtag("event", eventName, params || {});
    }
  }

  function wireDeclarativeEvents() {
    document.addEventListener("click", function (ev) {
      var el = ev.target && ev.target.closest ? ev.target.closest("[data-ga-event]") : null;
      if (!el) return;
      trackEvent(el.getAttribute("data-ga-event"), {
        label: el.getAttribute("data-ga-label") || el.textContent.trim().slice(0, 40)
      });
    });
  }

  window.PrismAnalytics = {
    OVERRIDE_KEY: OVERRIDE_KEY,
    EVENTS_KEY: EVENTS_KEY,
    getEffectiveConfig: getEffectiveConfig,
    isRealMeasurementId: isRealMeasurementId,
    trackEvent: trackEvent,
    getLocalEvents: function () {
      try {
        return JSON.parse(localStorage.getItem(EVENTS_KEY) || "[]");
      } catch (e) {
        return [];
      }
    },
    clearLocalEvents: function () {
      localStorage.removeItem(EVENTS_KEY);
    }
  };

  if (document.readyState === "loading") {
    document.addEventListener("DOMContentLoaded", function () {
      initGoogleAnalytics();
      wireDeclarativeEvents();
    });
  } else {
    initGoogleAnalytics();
    wireDeclarativeEvents();
  }
})(window, document);
