import { invoke } from './bridge.js';
import { icon } from './icons.js';
import { esc, openModal, toast } from './ui.js';

export function openObsSettingsModal(status, onSaved) {
  const st = status || {};
  let busy = false;

  openModal({
    title: 'OBS Studio Clip Saving',
    bodyHtml: `
      <div class="stack-12 obs-settings">
        <div class="notice-bar">
          ${icon('info', 15)}
          <span>Connect to OBS Studio on this PC with its WebSocket server. <strong>Save OBS Clip</strong> saves the OBS Replay Buffer, then NEXUS indexes the new clip from your clip folders.</span>
        </div>
        <div class="field">
          <label class="field-label" for="obs-host">OBS WebSocket Host</label>
          <input class="input mono" id="obs-host" value="${esc(st.host || '127.0.0.1')}" placeholder="127.0.0.1" spellcheck="false" />
        </div>
        <div class="form-grid-2">
          <div class="field">
            <label class="field-label" for="obs-port">Port</label>
            <input class="input mono" id="obs-port" type="number" min="1" max="65535" value="${esc(st.port || 4455)}" />
          </div>
          <div class="field">
            <label class="field-label" for="obs-password">WebSocket Password</label>
            <input class="input" id="obs-password" type="password" autocomplete="new-password" placeholder="${st.hasPassword ? 'Saved password (leave blank to keep)' : 'Password from OBS WebSocket settings'}" />
          </div>
        </div>
        ${st.hasPassword ? `
        <label class="obs-toggle-row">
          <span>Remove saved OBS password</span>
          <span class="switch"><input type="checkbox" id="obs-clear-password" /><span class="switch-track"></span></span>
        </label>` : ''}
        <label class="obs-toggle-row">
          <span>Enable OBS clip saving</span>
          <span class="switch"><input type="checkbox" id="obs-enabled" ${st.enabled ? 'checked' : ''} /><span class="switch-track"></span></span>
        </label>
        <div class="notice-bar hidden" id="obs-status"></div>
        <div class="obs-hint">
          In OBS: Tools &gt; WebSocket Server Settings &gt; Enable WebSocket server. Turn on Replay Buffer in OBS, then click Save OBS Clip on the Clips page.
        </div>
      </div>
    `,
    footerHtml: `
      <button class="btn btn-ghost" id="obs-cancel" type="button">Cancel</button>
      <button class="btn" id="obs-test" type="button">${icon('zap', 14)}<span>Test Connection</span></button>
      <button class="btn btn-primary" id="obs-save" type="button">${icon('check', 14)}<span>Save OBS Settings</span></button>
    `,
    onMount: (el, close) => {
      const statusEl = el.querySelector('#obs-status');
      const setStatus = (text, ok) => {
        if (!statusEl) return;
        statusEl.className = `notice-bar ${ok ? '' : 'warn'}`;
        statusEl.innerHTML = `${icon(ok ? 'check' : 'info', 15)}<span>${esc(text || '')}</span>`;
      };
      const payload = () => ({
        enabled: !!el.querySelector('#obs-enabled')?.checked,
        host: (el.querySelector('#obs-host')?.value || '').trim(),
        port: Number(el.querySelector('#obs-port')?.value || 4455),
        password: (el.querySelector('#obs-password')?.value || '').trim(),
        clearPassword: !!el.querySelector('#obs-clear-password')?.checked
      });
      const setBusy = (value) => {
        busy = value;
        el.querySelectorAll('#obs-test, #obs-save, #obs-cancel').forEach((b) => { b.disabled = value; });
      };

      el.querySelector('#obs-cancel')?.addEventListener('click', close);
      el.querySelector('#obs-save')?.addEventListener('click', async () => {
        if (busy) return;
        setBusy(true);
        try {
          const saved = await invoke('obs:configure', payload());
          toast(saved.enabled ? 'OBS clip saving enabled.' : 'OBS settings saved.', 'ok');
          close();
          if (onSaved) onSaved(saved);
        } catch (err) {
          setStatus(err.message || 'Could not save OBS settings.', false);
          setBusy(false);
        }
      });
      el.querySelector('#obs-test')?.addEventListener('click', async () => {
        if (busy) return;
        setBusy(true);
        statusEl?.classList.add('hidden');
        try {
          // Save first so the test uses exactly the host, port and password shown here.
          const saved = await invoke('obs:configure', payload());
          if (onSaved) onSaved(saved);
          const result = await invoke('obs:test');
          setStatus(result?.message || (result?.ok ? 'Connected to OBS.' : 'Could not connect to OBS.'), !!result?.ok);
          toast(result?.message || 'OBS test finished.', result?.ok ? 'ok' : 'warn');
        } catch (err) {
          setStatus(err.message || 'Could not connect to OBS.', false);
          toast(err.message || 'Could not connect to OBS.', 'error');
        } finally {
          setBusy(false);
        }
      });
    }
  });
}
