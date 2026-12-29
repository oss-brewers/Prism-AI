// The launcher of Prism AI Studio's embedded chat (T9.2; design 06, section 7.1). A site loads it with an embed token and gets a button that
// opens the app's chat in a frame of Studio's embedded page, which only the token's origins may frame:
//   <script src="https://studio.example/api/v1/public/launcher.js" integrity="sha384-…" crossorigin="anonymous" data-token="pet_…" async></script>
// The integrity hash is GET /api/v1/public/launcher. Optional attributes: data-title (the button's text and the frame's name), data-position
// ("left" or "right", the default), data-open ("true" opens the chat at once). It sets styles through the object model only, so that a site's
// content security policy without inline styles still allows it, and it reads nothing of the site's page.
(function () {
  'use strict';
  var script = document.currentScript;
  if (!script || !script.src) return;
  var token = script.getAttribute('data-token') || '';
  if (!/^pet_[a-z0-9]{12}_[A-Za-z0-9_-]{43}$/.test(token)) {
    if (window.console) window.console.warn('Prism AI Studio: the launcher needs a data-token attribute with an embed token.');
    return;
  }

  var origin = new URL(script.src).origin;
  var side = script.getAttribute('data-position') === 'left' ? 'left' : 'right';
  var title = script.getAttribute('data-title') || 'Chat';
  var frame = null;

  var button = document.createElement('button');
  button.type = 'button';
  button.textContent = title;
  button.setAttribute('aria-expanded', 'false');
  var b = button.style;
  b.position = 'fixed';
  b.bottom = '20px';
  b[side] = '20px';
  b.zIndex = '2147483000';
  b.padding = '12px 18px';
  b.border = '0';
  b.borderRadius = '24px';
  b.cursor = 'pointer';
  b.font = '600 14px system-ui, sans-serif';
  b.background = '#0f6cbd';
  b.color = '#ffffff';
  b.boxShadow = '0 4px 12px rgba(0, 0, 0, 0.2)';

  function toggle() {
    if (frame === null) {
      frame = document.createElement('iframe');
      frame.src = origin + '/embed.html?token=' + encodeURIComponent(token);
      frame.title = title;
      var f = frame.style;
      f.position = 'fixed';
      f.bottom = '76px';
      f[side] = '20px';
      f.width = 'min(400px, calc(100vw - 40px))';
      f.height = 'min(640px, calc(100vh - 96px))';
      f.border = '0';
      f.borderRadius = '12px';
      f.boxShadow = '0 8px 24px rgba(0, 0, 0, 0.25)';
      f.background = '#ffffff';
      f.zIndex = '2147483000';
      document.body.appendChild(frame);
    } else {
      frame.hidden = !frame.hidden;
    }

    button.setAttribute('aria-expanded', String(!frame.hidden));
  }

  function mount() {
    button.addEventListener('click', toggle);
    document.body.appendChild(button);
    if (script.getAttribute('data-open') === 'true') toggle();
  }

  if (document.body) mount();
  else document.addEventListener('DOMContentLoaded', mount);
})();
