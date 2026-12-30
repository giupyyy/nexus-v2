// Promise-based RPC bridge to the C# WebView2 host
const pending = new Map();
const listeners = new Map();
let seq = 0;

const hasHost = Boolean(window.chrome && window.chrome.webview);

if (hasHost) {
  window.chrome.webview.addEventListener('message', (event) => {
    const msg = typeof event.data === 'string' ? JSON.parse(event.data) : event.data;
    if (!msg) return;

    if (msg.type === 'response') {
      const entry = pending.get(msg.id);
      if (!entry) return;
      pending.delete(msg.id);
      if (msg.ok) entry.resolve(msg.result);
      else entry.reject(new Error(msg.error || 'Command failed'));
    } else if (msg.type === 'event') {
      const handlers = listeners.get(msg.eventName);
      if (handlers) {
        handlers.forEach((fn) => {
          try { fn(msg.payload); } catch (err) { console.error(err); }
        });
      }
    }
  });
}

if (hasHost) window.__nexusInvoke = invoke;

export function invoke(method, params = {}) {
  if (!hasHost) {
    return Promise.reject(new Error('NEXUS native host is unavailable outside the desktop app.'));
  }
  const id = `req_${++seq}_${Date.now()}`;
  return new Promise((resolve, reject) => {
    pending.set(id, { resolve, reject });
    window.chrome.webview.postMessage({ id, method, params });
  });
}

export function on(eventName, handler) {
  if (!listeners.has(eventName)) listeners.set(eventName, new Set());
  listeners.get(eventName).add(handler);
  return () => listeners.get(eventName)?.delete(handler);
}
