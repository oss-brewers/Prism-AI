/*
 * The Prism-RAG chat widget (FR-CHAT-019). A page embeds an assistant with
 *
 *   <script src="https://rag.example.com/embed/v1.js" data-assistant="ast_…" data-token="pet_…" async></script>
 *
 * or an agent with data-agent="agt_…" in place of data-assistant, and the script mounts, next to itself, a frame of
 * the assistant's or the agent's public page on the platform that served it. The
 * page reads the embed token, the theme and the locale from the frame's address; the platform lets the frame mount only
 * on the origins the token allows. The script has no dependencies and reads only its own data attributes:
 * data-assistant or data-agent, data-token, data-theme, data-locale, data-title, data-width and data-height.
 */
(function () {
  'use strict';

  var script = document.currentScript;
  if (!script || !script.dataset) {
    return;
  }

  var settings = script.dataset;
  var target = settings.agent
    ? 'agents/' + encodeURIComponent(settings.agent)
    : settings.assistant
      ? 'assistants/' + encodeURIComponent(settings.assistant)
      : null;
  if (!target || !settings.token) {
    console.warn('Prism-RAG widget: data-assistant or data-agent, and data-token, are required.');
    return;
  }

  var address = new URL('/public/' + target, new URL(script.src, document.baseURI).origin);
  address.searchParams.set('token', settings.token);
  ['theme', 'locale'].forEach(function (name) {
    if (settings[name]) {
      address.searchParams.set(name, settings[name]);
    }
  });

  var frame = document.createElement('iframe');
  frame.src = address.toString();
  frame.title = settings.title || 'Chat';
  frame.setAttribute('data-prismrag-widget', settings.agent || settings.assistant);
  frame.style.border = '0';
  frame.style.width = settings.width || '400px';
  frame.style.height = settings.height || '600px';
  script.parentNode.insertBefore(frame, script.nextSibling);
})();
