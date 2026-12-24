using System.Text.Json;

namespace PBrowser;

/// <summary>JavaScript injected into top-level web documents.</summary>
public static class BrowserScripts
{
    /// <summary>
    /// WebView2 browser accelerator keys are disabled for the page; this script
    /// forwards browser shortcuts to the host, where MainWindow handles them.
    /// </summary>
    public const string ShortcutScript = """
        (() => {
          if (window.top !== window) return;
          if (!window.chrome || !window.chrome.webview) return;
          window.addEventListener('keydown', (e) => {
            if (e.isComposing || e.repeat) return;
            const k = (e.key || '').toLowerCase();
            const ctrl = e.ctrlKey || e.metaKey;
            const shift = e.shiftKey;
            const alt = e.altKey;
            let shortcut = null;

            if (alt && !ctrl && k === 'arrowleft') shortcut = 'alt-left';
            else if (alt && !ctrl && k === 'arrowright') shortcut = 'alt-right';
            else if (!ctrl && !alt && k === 'f5') shortcut = 'reload';
            else if (!ctrl && !alt && k === 'f11') shortcut = 'fullscreen';
            else if (!ctrl && !alt && k === 'f12') shortcut = 'devtools';
            else if (!ctrl && !alt && k === 'escape') shortcut = 'escape';
            else if (ctrl && !alt) {
              if (shift && k === 't') shortcut = 'reopen-tab';
              else if (!shift && k === 't') shortcut = 'new-tab';
              else if (!shift && k === 'w') shortcut = 'close-tab';
              else if (shift && k === 'w') shortcut = 'close-window';
              else if (!shift && k === 'l') shortcut = 'focus-address';
              else if (!shift && (k === 'k' || k === 'e')) shortcut = 'focus-address';
              else if (shift && k === 'b') shortcut = 'toggle-bookmarks-bar';
              else if (shift && k === 'j') shortcut = 'devtools';
              else if (!shift && k === 'r') shortcut = 'reload';
              else if (!shift && k === 'd') shortcut = 'bookmark';
              else if (!shift && k === 'h') shortcut = 'history';
              else if (!shift && k === 'j') shortcut = 'downloads';
              else if (!shift && k === 'f') shortcut = 'find';
              else if (!shift && k === 'p') shortcut = 'print';
              else if (shift && k === 'n') shortcut = 'new-private';
              else if (!shift && k === 'n') shortcut = 'new-window';
              else if (k === 'tab') shortcut = shift ? 'prev-tab' : 'next-tab';
              else if (shift && k === 'o') shortcut = 'bookmarks';
              else if (shift && k === 'delete') shortcut = 'clear-data';
              else if (k === ',') shortcut = 'settings';
              else if (k === '=' || k === '+') shortcut = 'zoom-in';
              else if (k === '-' || k === '_') shortcut = 'zoom-out';
              else if (k === '0') shortcut = 'zoom-reset';
              else if (!shift && k >= '1' && k <= '9') shortcut = 'tab-' + k;
            }

            if (!shortcut) return;
            if (shortcut === 'escape') {
              window.chrome.webview.postMessage({ source: 'pbbrowser', type: 'shortcut', key: shortcut });
              return;
            }
            e.preventDefault();
            e.stopPropagation();
            window.chrome.webview.postMessage({ source: 'pbbrowser', type: 'shortcut', key: shortcut });
          }, true);
        })();
        """;

    /// <summary>
    /// Runs on Chrome Web Store and Microsoft Edge Add-ons detail pages. WebView2
    /// cannot install an extension from a store page by itself, so the script
    /// replaces the store's own install button text with "Install in PBrowser"
    /// and sends the page link to the host when it is clicked. The host cancels
    /// any CRX download and installs the extension through the store installer.
    /// A floating "Install in PBrowser" button is shown only on a detail page
    /// where no store install button can be found.
    /// </summary>
    public const string StoreInstallScript = """
        (() => {
          if (window.top !== window) return;
          if (!window.chrome || !window.chrome.webview) return;
          const hostName = location.hostname.toLowerCase();
          const isChrome = hostName === 'chromewebstore.google.com' || hostName === 'chrome.google.com';
          const isEdge = hostName === 'microsoftedge.microsoft.com';
          if (!isChrome && !isEdge) return;

          const label = 'Install in PBrowser';
          const labelKey = label.toLowerCase();
          const selector = 'button, [role="button"], a, cr-button, [data-pbbrowser-install]';

          const extensionId = () => {
            const match = location.pathname.match(/\/([a-p]{32})(?:\/|$)/i);
            return match ? match[1].toLowerCase() : '';
          };
          const send = () => {
            if (!extensionId()) return;
            window.chrome.webview.postMessage({ source: 'pbbrowser', type: 'install-store-extension', url: location.href });
          };

          const uiHost = document.createElement('div');
          uiHost.style.cssText = 'position:fixed;right:20px;bottom:20px;z-index:2147483647;display:none;';
          const shadow = uiHost.attachShadow({ mode: 'closed' });
          const button = document.createElement('button');
          button.type = 'button';
          button.textContent = label;
          button.style.cssText = 'font:600 14px "Segoe UI Variable Text", "Segoe UI", sans-serif;color:#ffffff;' +
            'background:#0f6cbd;border:0;border-radius:999px;padding:10px 18px;cursor:pointer;' +
            'box-shadow:0 4px 14px rgba(0,0,0,0.28);';
          button.addEventListener('click', (event) => { event.preventDefault(); event.stopPropagation(); send(); });
          shadow.appendChild(button);

          const matchesStoreButton = (element) => {
            if (!element) return false;
            const text = (element.textContent || '').replace(/\s+/g, ' ').trim().toLowerCase();
            const aria = (element.getAttribute('aria-label') || '').trim().toLowerCase();
            if (isChrome) {
              return text.includes('add to chrome') || text.startsWith('add extension') ||
                aria.includes('add to chrome') || aria.startsWith('add extension');
            }
            if (!element.matches('button, [role="button"], cr-button')) return false;
            if (/\b(help|support|more info)\b/.test(aria)) return false;
            if (text === 'get' || text === 'get extension' || text === 'add' || text === 'add to edge' || text.startsWith('get ')) return true;
            return aria === 'get' || (aria.startsWith('get ') && aria.length < 60);
          };

          const isUsable = (element) =>
            element && !element.disabled && element.getAttribute('aria-disabled') !== 'true';

          // The store's own install buttons on the current page.
          const findStoreButtons = () => {
            const out = [];
            let nodes;
            try { nodes = document.querySelectorAll(selector); } catch (e) { return out; }
            for (const element of nodes) {
              if (!isUsable(element)) continue;
              if (element.parentElement && element.parentElement.closest(selector)) continue;
              const marked = element.hasAttribute('data-pbbrowser-install');
              if (marked) {
                const text = (element.textContent || '').replace(/\s+/g, ' ').trim().toLowerCase();
                // The store may reuse the button for another action; drop the
                // mark when it no longer reads as an install button.
                if (text !== labelKey && !matchesStoreButton(element)) {
                  element.removeAttribute('data-pbbrowser-install');
                  continue;
                }
                out.push(element);
              } else if (matchesStoreButton(element)) {
                out.push(element);
              }
            }
            return out;
          };

          // Replace the store's install button label with the PBrowser label.
          const relabelButtons = () => {
            const detail = !!extensionId();
            let count = 0;
            if (detail) {
              for (const element of findStoreButtons()) {
                const text = (element.textContent || '').replace(/\s+/g, ' ').trim();
                if (text !== label) element.textContent = label;
                if (element.getAttribute('aria-label') !== label) element.setAttribute('aria-label', label);
                if (element.getAttribute('title') !== label) element.title = label;
                if (!element.hasAttribute('data-pbbrowser-install')) element.setAttribute('data-pbbrowser-install', '1');
                count++;
              }
            }
            uiHost.style.display = detail && count === 0 ? 'block' : 'none';
          };

          document.addEventListener('click', (event) => {
            if (!event.isTrusted || event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
            if (!extensionId()) return;
            let element = event.target && event.target.closest ? event.target.closest('[data-pbbrowser-install]') : null;
            if (!element && event.target && event.target.closest) {
              const candidate = event.target.closest(selector);
              if (isUsable(candidate) && matchesStoreButton(candidate)) element = candidate;
            }
            if (!element) return;
            event.preventDefault();
            event.stopPropagation();
            event.stopImmediatePropagation();
            send();
          }, true);

          const attach = () => {
            if (!document.documentElement) return;
            if (!uiHost.isConnected) document.documentElement.appendChild(uiHost);
            relabelButtons();
          };

          let scheduled = false;
          const schedule = () => {
            if (scheduled) return;
            scheduled = true;
            setTimeout(() => { scheduled = false; attach(); }, 60);
          };

          attach();
          document.addEventListener('DOMContentLoaded', attach, { once: true });
          // The stores change pages and re-render buttons without a reload, so
          // keep the label in place and watch the address with a slow interval.
          try {
            new MutationObserver(schedule).observe(document.documentElement, { childList: true, subtree: true, characterData: true });
          } catch (e) {}
          setInterval(attach, 600);
        })();
        """;

    /// <summary>
    /// Applies page zoom. The WinUI WebView2 control does not expose the
    /// controller ZoomFactor, so the standardized CSS zoom property on the root
    /// element is used instead.
    /// </summary>
    public static string BuildZoomScript(double factor)
    {
        var clamped = Math.Clamp(Math.Round(factor, 2), 0.25, 5.0);
        if (Math.Abs(clamped - 1.0) < 0.001)
            return "(() => { try { document.documentElement.style.removeProperty('zoom'); } catch (e) {} })()";
        var value = clamped.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return $"(() => {{ try {{ document.documentElement.style.zoom = '{value}'; }} catch (e) {{}} }})()";
    }

    public static string BuildFindScript(string query, bool backwards)
    {
        var q = JsonSerializer.Serialize(query);
        var back = backwards ? "true" : "false";
        return $"(() => {{ try {{ return !!window.find({q}, false, {back}, true, false); }} catch (e) {{ return false; }} }})()";
    }

    /// <summary>
    /// Reports when the pointer is over a video element, including videos inside
    /// shadow roots and frames. The host uses this to auto-hide the cursor over
    /// videos in normal view, like it does for fullscreen video.
    /// </summary>
    public const string VideoHoverScript = """
        (() => {
          if (!window.chrome || !window.chrome.webview) return;

          let hover = false;
          let hasPoint = false;
          let lastX = 0;
          let lastY = 0;
          let frame = 0;
          let poll = 0;

          const hasVideoAt = (x, y) => {
            let found = false;
            const visit = (root) => {
              if (found || !root) return;
              let elements = [];
              try { elements = root.elementsFromPoint ? root.elementsFromPoint(x, y) : []; } catch (e) { return; }
              for (const el of elements || []) {
                if (!el) continue;
                if (el.tagName === 'VIDEO') {
                  const rect = el.getBoundingClientRect();
                  if (rect.width > 0 && rect.height > 0) { found = true; return; }
                }
                if (el.shadowRoot) visit(el.shadowRoot);
                if (found) return;
              }
            };
            visit(document);
            return found;
          };

          const publish = () => {
            if (!window.chrome || !window.chrome.webview) return;
            try {
              window.chrome.webview.postMessage({ source: 'pbbrowser', type: 'video-hover', hover: hover });
            } catch (e) {}
            if (hover && !poll) {
              poll = setInterval(check, 500);
            } else if (!hover && poll) {
              clearInterval(poll);
              poll = 0;
            }
          };

          const check = () => {
            frame = 0;
            if (!hasPoint) return;
            const next = hasVideoAt(lastX, lastY);
            if (next !== hover) {
              hover = next;
              publish();
            }
          };

          const schedule = (event) => {
            if (!event) return;
            lastX = event.clientX;
            lastY = event.clientY;
            hasPoint = true;
            if (!frame) frame = requestAnimationFrame(check);
          };

          const leave = () => {
            hasPoint = false;
            if (frame) { cancelAnimationFrame(frame); frame = 0; }
            if (hover) { hover = false; publish(); }
          };

          document.addEventListener('pointermove', schedule, true);
          document.addEventListener('mousemove', schedule, true);
          document.addEventListener('pointerover', schedule, true);
          document.addEventListener('mouseleave', leave, true);
          document.addEventListener('mouseout', (event) => { if (!event.relatedTarget) leave(); }, true);
          window.addEventListener('blur', leave);
          window.addEventListener('scroll', () => { if (hasPoint && !frame) frame = requestAnimationFrame(check); }, true);
          window.addEventListener('resize', () => { if (hasPoint && !frame) frame = requestAnimationFrame(check); });
        })();
        """;

    /// <summary>
    /// Watches media on the page (video and audio elements plus the Media Session
    /// metadata) and sends its state to the host for the toolbar media control and
    /// the Windows media overlay. Page media-session action handlers are captured
    /// so the host can send play, pause, next, and previous commands.
    /// </summary>
    public const string MediaSessionScript = """
        (() => {
          if (!window.chrome || !window.chrome.webview) return;

          const handlers = {};
          try {
            const session = navigator.mediaSession;
            if (session && session.setActionHandler) {
              const original = session.setActionHandler.bind(session);
              session.setActionHandler = function (action, handler) {
                handlers[action] = handler || null;
                try { return original(action, handler); } catch (e) { return undefined; }
              };
            }
          } catch (e) {}

          const pickMedia = () => {
            let list;
            try { list = Array.from(document.querySelectorAll('video, audio')); } catch (e) { return null; }
            for (const el of list) {
              if (!el.paused && !el.ended) return el;
            }
            let fallback = null;
            for (const el of list) {
              if (el.ended) continue;
              if (el.currentTime > 0 || (isFinite(el.duration) && el.duration > 0)) { fallback = el; break; }
            }
            return fallback;
          };

          // Artwork: resolve the URL against the page and turn inline data: images
          // into short blob: URLs, so the state message stays small. The host
          // fetches blob: artwork from the page itself.
          const artworkCache = new Map();
          const resolveArtwork = (raw) => {
            if (!raw) return '';
            let src = raw;
            try { src = new URL(raw, document.baseURI).href; } catch (e) { return ''; }
            if (src.startsWith('data:')) {
              if (artworkCache.has(src)) return artworkCache.get(src);
              if (artworkCache.size < 20) {
                artworkCache.set(src, '');
                try {
                  fetch(src).then((response) => response.blob()).then((blob) => {
                    if (blob && blob.size > 0 && blob.size <= 4 * 1024 * 1024) {
                      artworkCache.set(src, URL.createObjectURL(blob));
                      setTimeout(() => send(true), 100);
                    }
                  }).catch(() => {});
                } catch (e) {}
              }
              return '';
            }
            if (src.startsWith('http:') || src.startsWith('https:') || src.startsWith('blob:')) return src;
            return '';
          };

          const readMeta = () => {
            const meta = { title: '', artist: '', album: '', artwork: '', hasMetadata: false };
            try {
              const session = navigator.mediaSession;
              const md = session && session.metadata;
              if (md) {
                meta.hasMetadata = true;
                meta.title = md.title || '';
                meta.artist = md.artist || '';
                meta.album = md.album || '';
                if (md.artwork && md.artwork.length) {
                  meta.artwork = resolveArtwork(md.artwork[md.artwork.length - 1].src || '');
                }
              }
            } catch (e) {}
            return meta;
          };

          const snapshot = () => {
            const media = pickMedia();
            const meta = readMeta();
            const playing = !!media && !media.paused && !media.ended;
            const duration = media && isFinite(media.duration) && media.duration > 0 ? media.duration : 0;
            const position = media && isFinite(media.currentTime) ? media.currentTime : 0;
            let title = (meta.title || '').trim();
            if (!title && media) title = (media.getAttribute('title') || '').trim();
            if (!title && media) title = (document.title || '').trim();

            const hasElement = !!media && !media.ended && (playing || position > 0 || duration > 0);
            const hasSession = meta.hasMetadata && title.length > 0;
            if (!hasElement && !hasSession) {
              return { title: '', artist: '', album: '', artwork: '', playing: false, position: 0, duration: 0, canNext: false, canPrevious: false };
            }
            return {
              title: title || 'Media',
              artist: (meta.artist || '').trim(),
              album: (meta.album || '').trim(),
              artwork: meta.artwork || '',
              playing: playing,
              position: position,
              duration: duration,
              canNext: typeof handlers.nexttrack === 'function',
              canPrevious: typeof handlers.previoustrack === 'function'
            };
          };

          let lastKey = '';
          let lastSentAt = 0;
          let lastPlaying = false;
          const send = (force) => {
            try {
              const state = snapshot();
              lastPlaying = state.playing;
              const key = [state.title, state.artist, state.album, state.artwork, state.playing,
                Math.round(state.position), Math.round(state.duration), state.canNext, state.canPrevious].join('|');
              const now = Date.now();
              if (!force && key === lastKey && now - lastSentAt < 1000) return;
              if (!force && key === lastKey && !state.playing) return;
              lastKey = key;
              lastSentAt = now;
              window.chrome.webview.postMessage({ source: 'pbbrowser', type: 'media-state', payload: state });
            } catch (e) {}
          };

          ['play', 'pause', 'ended', 'seeking', 'seeked', 'loadedmetadata', 'durationchange', 'emptied'].forEach((name) => {
            document.addEventListener(name, () => setTimeout(() => send(true), 60), true);
          });
          // Only poll for position while something plays. Frames without media
          // (for example ads in iframes) do no DOM work every second.
          setInterval(() => { if (lastPlaying) send(false); }, 1000);
          setTimeout(() => send(true), 400);

          window.__pbMedia = {
            command(name) {
              try {
                const media = pickMedia();
                if (name === 'play') {
                  if (media && media.play) { const p = media.play(); if (p && p.catch) p.catch(() => {}); }
                  else if (typeof handlers.play === 'function') handlers.play({ action: 'play' });
                } else if (name === 'pause') {
                  if (media && media.pause) media.pause();
                  else if (typeof handlers.pause === 'function') handlers.pause({ action: 'pause' });
                } else if (name === 'toggle') {
                  if (media) {
                    if (media.paused || media.ended) { const p = media.play(); if (p && p.catch) p.catch(() => {}); }
                    else media.pause();
                  } else {
                    const info = snapshot();
                    const handler = info.playing ? handlers.pause : handlers.play;
                    if (typeof handler === 'function') handler({ action: info.playing ? 'pause' : 'play' });
                  }
                } else if (name === 'next' && typeof handlers.nexttrack === 'function') {
                  handlers.nexttrack({ action: 'nexttrack' });
                } else if (name === 'previous' && typeof handlers.previoustrack === 'function') {
                  handlers.previoustrack({ action: 'previoustrack' });
                }
              } catch (e) {}
              setTimeout(() => send(true), 250);
              return true;
            }
          };
        })();
        """;

    /// <summary>
    /// Asks the page for a media artwork image (blob:, data:, or same-origin) as
    /// a data URL. Used when the host cannot download the cover image directly.
    /// </summary>
    public static string BuildArtworkScript(string url) => $$"""
        (async () => {
          try {
            const response = await fetch({{JsonSerializer.Serialize(url ?? "")}}, { credentials: 'include' });
            if (!response || !response.ok) return '';
            const blob = await response.blob();
            if (!blob || blob.size === 0 || blob.size > 4 * 1024 * 1024) return '';
            const type = (blob.type || '').toLowerCase();
            if (!type.startsWith('image/')) return '';
            return await new Promise((resolve) => {
              const reader = new FileReader();
              reader.onload = () => resolve(typeof reader.result === 'string' ? reader.result : '');
              reader.onerror = () => resolve('');
              reader.readAsDataURL(blob);
            });
          } catch (e) { return ''; }
        })()
        """;

    /// <summary>
    /// Returns the page's declared icon URLs (including web app manifest icons,
    /// largest sizes first when the page declares sizes). The host downloads
    /// them and keeps the icon with the largest pixel size.
    /// </summary>
    public const string FaviconCandidatesScript = """
        (async () => {
          try {
            const candidates = [];
            const add = (value) => {
              if (!value || candidates.length >= 12) return;
              try {
                const url = new URL(value, document.baseURI).href;
                if (!/^https?:/i.test(url)) return;
                if (!candidates.some((item) => item.url.toLowerCase() === url.toLowerCase())) {
                  candidates.push({ url, size: 0 });
                }
              } catch (e) {}
            };
            const sizeOf = (text) => {
              let best = 0;
              for (const part of (text || '').toLowerCase().split(/\s+/)) {
                const match = /^(\d+)x(\d+)$/.exec(part);
                if (match) best = Math.max(best, Math.min(parseInt(match[1], 10), parseInt(match[2], 10)));
              }
              return best;
            };
            for (const link of document.querySelectorAll('link[rel]')) {
              const rel = (link.getAttribute('rel') || '').toLowerCase().split(/\s+/);
              if (!rel.some((token) => token === 'icon' || token === 'apple-touch-icon' || token === 'apple-touch-icon-precomposed'))
                continue;
              const href = (link.getAttribute('href') || '').trim();
              if (!href || href.toLowerCase().startsWith('data:')) continue;
              add(link.href || href);
              const url = candidates.length > 0 ? candidates[candidates.length - 1].url : '';
              const declared = sizeOf(link.getAttribute('sizes'));
              if (url && declared > 0) {
                for (const item of candidates) {
                  if (item.url.toLowerCase() === url.toLowerCase()) item.size = Math.max(item.size, declared);
                }
              } else if (url && rel.includes('apple-touch-icon')) {
                for (const item of candidates) {
                  if (item.url.toLowerCase() === url.toLowerCase()) item.size = Math.max(item.size, 180);
                }
              }
            }
            try {
              const manifestLink = document.querySelector('link[rel~="manifest"]');
              if (manifestLink && manifestLink.href) {
                const response = await Promise.race([
                  fetch(manifestLink.href, { credentials: 'include' }),
                  new Promise((resolve) => setTimeout(() => resolve(null), 800))
                ]);
                if (response && response.ok) {
                  const manifest = await response.json();
                  for (const icon of (manifest && manifest.icons) || []) {
                    if (!icon || !icon.src) continue;
                    const url = new URL(icon.src, manifestLink.href).href;
                    add(url);
                    const declared = sizeOf(icon.sizes);
                    if (declared > 0) {
                      for (const item of candidates) {
                        if (item.url.toLowerCase() === url.toLowerCase()) item.size = Math.max(item.size, declared);
                      }
                    }
                  }
                }
              }
            } catch (e) {}
            add(new URL('/favicon.ico', location.origin).href);
            add(new URL('/apple-touch-icon.png', location.origin).href);
            candidates.sort((a, b) => b.size - a.size);
            return candidates.map((item) => item.url);
          } catch (e) {
            return [];
          }
        })()
        """;

    /// <summary>Calls a command (play, pause, toggle, next, previous) in the page media script.</summary>
    public static string BuildMediaCommandScript(string command)
    {
        var action = (command ?? "").Trim().ToLowerInvariant();
        if (action is not ("play" or "pause" or "toggle" or "next" or "previous"))
            action = "toggle";
        return "(() => { try { return !!(window.__pbMedia && window.__pbMedia.command('" + action + "')); } catch (e) { return false; } })()";
    }

}
