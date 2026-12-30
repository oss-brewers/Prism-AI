/**
 * Prism AI Suite — Central Site & Analytics Configuration
 *
 * You can edit this file directly or export an updated copy from /admin.html.
 * Values saved in the Admin Portal (localStorage) override these defaults in the browser.
 */
window.PRISM_SITE_CONFIG = {
  siteName: "Prism AI Suite",
  siteUrl: "https://github.com/oss-brewers/Prism-AI",
  analytics: {
    // Replace with your Google Analytics 4 Measurement ID (e.g. "G-ABC123XYZ9")
    measurementId: "G-PRISMAI000",
    enabled: true,
    debugMode: false,
    anonymizeIp: true
  },
  announcement: {
    enabled: true,
    badge: "Pre-release",
    text: "Nothing is released yet. All 5 Prism AI Suite components are built in one repository, oss-brewers/Prism-AI — Apache-2.0 licensed, on .NET 11.",
    linkText: "Explore Repository",
    linkUrl: "https://github.com/oss-brewers/Prism-AI"
  },
  admin: {
    // Default demo passphrase for client-side admin gate: "prism-admin"
    // Change this SHA-256 hex digest before deploying publicly.
    passphraseHash: "4621b8d10fb2bfb03ca6637e7cbe49f2713dc3375ed0a749fad9ce467198b620",
    defaultHint: "prism-admin"
  }
};
