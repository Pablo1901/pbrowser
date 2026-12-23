// PBrowser Reader Tint
// A small Manifest V3 content script that adds a floating "Reader Tint" pill
// to every web page. It does not need a toolbar popup, because WebView2 does
// not expose extension action buttons.
(() => {
  if (window.top !== window) return;
  if (document.getElementById('pbbrowser-reader-tint-host')) return;

  const STORAGE_KEY = 'pbbrowser-reader-tint';
  let enabled = false;
  try {
    enabled = sessionStorage.getItem(STORAGE_KEY) === '1';
  } catch (e) {
    enabled = false;
  }

  const host = document.createElement('div');
  host.id = 'pbbrowser-reader-tint-host';
  host.style.cssText = 'all: initial; position: fixed; right: 18px; bottom: 18px; z-index: 2147483647;';

  const shadow = host.attachShadow({ mode: 'open' });
  shadow.innerHTML = `
    <style>
      #tint {
        position: fixed;
        inset: 0;
        display: none;
        pointer-events: none;
        z-index: 2147483646;
        background: linear-gradient(180deg, rgba(255, 214, 150, 0.20), rgba(255, 236, 200, 0.16));
        mix-blend-mode: multiply;
      }
      #tint.on { display: block; }
      button {
        all: unset;
        box-sizing: border-box;
        display: inline-flex;
        align-items: center;
        gap: 7px;
        padding: 8px 13px;
        border-radius: 999px;
        cursor: pointer;
        user-select: none;
        font: 600 12px/1 "Segoe UI Variable Text", "Segoe UI", sans-serif;
        color: #f7f3ea;
        background: rgba(32, 32, 38, 0.86);
        border: 1px solid rgba(255, 255, 255, 0.16);
        box-shadow: 0 4px 14px rgba(0, 0, 0, 0.28);
        backdrop-filter: blur(10px);
      }
      button:hover { background: rgba(48, 48, 56, 0.94); }
      button:focus-visible { outline: 2px solid #f0b35b; outline-offset: 2px; }
      .dot {
        width: 8px;
        height: 8px;
        border-radius: 50%;
        background: #8a8a94;
        transition: background 120ms ease, box-shadow 120ms ease;
      }
      button[aria-pressed="true"] .dot {
        background: #f0b35b;
        box-shadow: 0 0 8px rgba(240, 179, 91, 0.8);
      }
    </style>
    <div id="tint" aria-hidden="true"></div>
    <button id="toggle" type="button" title="Toggle warm reading tint" aria-pressed="false">
      <span class="dot" aria-hidden="true"></span><span>Reader Tint</span>
    </button>
  `;

  const tint = shadow.getElementById('tint');
  const button = shadow.getElementById('toggle');

  const render = () => {
    tint.classList.toggle('on', enabled);
    button.setAttribute('aria-pressed', enabled ? 'true' : 'false');
  };

  button.addEventListener('click', () => {
    enabled = !enabled;
    try {
      sessionStorage.setItem(STORAGE_KEY, enabled ? '1' : '0');
    } catch (e) {
      // Storage can be blocked on some pages; the toggle still works for this page load.
    }
    render();
  });

  render();
  document.documentElement.appendChild(host);
})();
