/**
 * Prism AI Suite — Theme Toggle (Dark / Light)
 */
(function (window, document) {
  "use strict";

  var STORAGE_KEY = "prism-theme";

  function applyTheme(theme) {
    if (theme === "light") {
      document.documentElement.setAttribute("data-theme", "light");
    } else {
      document.documentElement.removeAttribute("data-theme");
    }
    localStorage.setItem(STORAGE_KEY, theme);

    var meta = document.querySelector('meta[name="theme-color"]');
    if (meta) {
      meta.setAttribute("content", theme === "light" ? "#ffffff" : "#0d1117");
    }
  }

  document.addEventListener("DOMContentLoaded", function () {
    var btn = document.getElementById("theme-toggle");
    if (!btn) return;

    btn.addEventListener("click", function () {
      var isLight = document.documentElement.getAttribute("data-theme") === "light";
      var next = isLight ? "dark" : "light";
      applyTheme(next);
      if (window.PrismAnalytics) {
        window.PrismAnalytics.trackEvent("theme_toggle", { theme: next });
      }
    });
  });
})(window, document);
