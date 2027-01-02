import { invoke, on } from './bridge.js';
import { icon } from './icons.js';
import { esc, openModal, closeModal, toast } from './ui.js';
import { isTourOpen } from './tour.js';

let pendingUpdate = null;
let tourWaitTimer = null;

const AUTO_CHECK_KEY = 'nx-auto-update-check-v1';
const AUTO_CHECK_INTERVAL_MS = 12 * 60 * 60 * 1000;

function readLastAutoCheck() {
  try {
    const value = Number(localStorage.getItem(AUTO_CHECK_KEY) || 0);
    return Number.isFinite(value) ? value : 0;
  } catch { return 0; }
}

function markAutoCheck() {
  try { localStorage.setItem(AUTO_CHECK_KEY, String(Date.now())); } catch { }
}

async function loadCurrentSettings() {
  try {
    const res = await invoke('settings:get');
    return res?.settings || {};
  } catch { return {}; }
}

// Called when the interface opens. Checks GitHub at most once every 12 hours.
// A newer version shows an optional update window: close it with Later or Skip.
// On the very first run it waits until the tour is closed so two dialogs never stack.
export async function checkUpdatesOnStartup() {
  const last = readLastAutoCheck();
  if (last > 0 && Date.now() >= last && Date.now() - last < AUTO_CHECK_INTERVAL_MS) return;

  let r;
  try { r = await invoke('update:check'); } catch { return; }
  if (!r?.ok) return;
  markAutoCheck();
  if (!r.hasUpdate) return;

  const settings = await loadCurrentSettings();
  if (r.latestVersion && String(settings.skippedUpdateVersion || '') === String(r.latestVersion)) return;

  if (isTourOpen()) {
    pendingUpdate = r;
    clearInterval(tourWaitTimer);
    tourWaitTimer = setInterval(() => {
      if (isTourOpen()) return;
      clearInterval(tourWaitTimer);
      tourWaitTimer = null;
      const info = pendingUpdate;
      pendingUpdate = null;
      if (info) showUpdateModal(info, { automatic: true });
    }, 300);
    return;
  }
  pendingUpdate = null;
  showUpdateModal(r, { automatic: true });
}

function linkify(escaped) {
  return escaped.replace(/(https?:\/\/[^\s<)]+)/g, '<a href="$1" target="_blank" rel="noopener noreferrer">$1</a>');
}

function cleanInlineMarkdown(text) {
  return String(text || '')
    .replace(/`([^`]+)`/g, '$1')
    .replace(/\[([^\]]+)\]\((https?:\/\/[^)\s]+)\)/g, '$1')
    .replace(/\*\*/g, '');
}

function renderNotes(notes) {
  const lines = String(notes || '')
    .split(/\r?\n/)
    .map((l) => l.trim())
    .filter((l) => l && !/^full changelog/i.test(l) && !/^\*\*full changelog\*\*/i.test(l)
      // Skip the release download table and links: the update window already has the Update now button.
      && !/^\|/.test(l) && !/^#{1,3}\s*Downloads\s*$/i.test(l));
  if (!lines.length) return '<div class="upd-hint">This release has no written notes. Open the release page for details.</div>';
  const shown = lines.slice(0, 60);
  const html = shown.map((line) => {
    if (/^#{1,3}\s+/.test(line)) return `<div class="upd-note-head">${linkify(esc(cleanInlineMarkdown(line.replace(/^#{1,3}\s+/, ''))))}</div>`;
    if (/^[-*]\s+/.test(line)) return `<div class="upd-note-item"><span class="upd-dot"></span><span>${linkify(esc(cleanInlineMarkdown(line.replace(/^[-*]\s+/, ''))))}</span></div>`;
    return `<div class="upd-note-line">${linkify(esc(cleanInlineMarkdown(line)))}</div>`;
  }).join('');
  const more = lines.length > shown.length ? `<div class="upd-hint">…and ${lines.length - shown.length} more lines on the release page.</div>` : '';
  return html + more;
}

export function showUpdateModal(info) {
  // Ignore a second request while the update window is already open.
  if (document.getElementById('upd-install')) return;

  const modeLabel = info.installMode === 'portable' ? 'Portable build: the app files in this folder are replaced.' : 'Installed build: only the app files are replaced.';
  const bodyHtml = `
    <div class="upd-wrap">
      <div class="upd-head">
        <div class="upd-icon">${icon('sparkles', 22)}</div>
        <div>
          <div class="upd-title">NEXUS v${esc(info.latestVersion || '')} is available</div>
          <div class="upd-sub">You have v${esc(info.currentVersion || '')} · ${esc(modeLabel)}</div>
        </div>
      </div>
      <div class="notice-bar">${icon('shield', 15)}<span><strong>This update is optional.</strong> Choose <strong>Update now</strong> to download and install it. You can also choose <strong>Later</strong> or close this window; nothing is installed unless you press Update now. Your settings and data stay safe; a backup is saved first.</span></div>
      <div class="upd-notes">${renderNotes(info.notes)}</div>
      <div id="upd-progress-wrap" class="upd-progress-wrap" style="display:none">
        <div class="upd-progress"><span id="upd-progress-bar"></span></div>
        <div id="upd-progress-text" class="upd-hint">Preparing…</div>
      </div>
      <div id="upd-error" class="upd-error" style="display:none"></div>
    </div>`;
  const footerHtml = `
    <a class="btn btn-sm" id="upd-release-link" href="${esc(info.releaseUrl || 'https://github.com/giupyyy/nexus-v2/releases')}" target="_blank" rel="noopener noreferrer">Release page</a>
    <span style="flex:1"></span>
    ${info.latestVersion ? `<button class="btn btn-sm btn-ghost" id="upd-skip" type="button" title="Do not ask again for this version">Skip this version</button>` : ''}
    <button class="btn btn-sm" id="upd-later" type="button">Later</button>
    <button class="btn btn-primary" id="upd-install" type="button">${icon('download', 14)}<span>Update now</span></button>`;

  openModal({
    title: 'Update available',
    bodyHtml,
    footerHtml,
    size: 'wide',
    dismissible: true,
    onMount(container, close) {
      const installBtn = container.querySelector('#upd-install');
      const progressWrap = container.querySelector('#upd-progress-wrap');
      const progressBar = container.querySelector('#upd-progress-bar');
      const progressText = container.querySelector('#upd-progress-text');
      const errorEl = container.querySelector('#upd-error');
      const label = installBtn.querySelector('span');
      const laterBtn = container.querySelector('#upd-later');
      const skipBtn = container.querySelector('#upd-skip');
      let busy = false;

      // Loading progress from the native host (download %, backup, install start).
      on('update:progress', (p) => {
        if (!p || !document.getElementById('upd-progress-bar')) return;
        const pct = Math.max(0, Math.min(100, Number(p.percent) || 0));
        progressBar.style.width = `${p.phase === 'downloading' ? pct : 100}%`;
        progressText.textContent = p.message || 'Working…';
      });

      laterBtn?.addEventListener('click', () => { if (!busy) close(); });
      skipBtn?.addEventListener('click', async () => {
        if (busy) return;
        busy = true;
        skipBtn.disabled = true;
        try {
          const settings = await loadCurrentSettings();
          if (info.latestVersion) {
            await invoke('settings:save', { ...settings, skippedUpdateVersion: info.latestVersion });
          }
          toast(`NEXUS will not ask about v${info.latestVersion} again.`, 'ok');
          close();
        } catch (err) {
          busy = false;
          skipBtn.disabled = false;
          toast(err?.message || 'Could not save the skipped version.', 'error');
        }
      });

      installBtn.addEventListener('click', async () => {
        if (busy) return;
        busy = true;
        if (laterBtn) laterBtn.disabled = true;
        if (skipBtn) skipBtn.disabled = true;
        errorEl.style.display = 'none';
        installBtn.disabled = true;
        progressWrap.style.display = '';
        progressBar.style.width = '0%';
        progressText.textContent = 'Preparing the update…';
        label.textContent = 'Updating…';
        try {
          const res = await invoke('update:install');
          if (!res?.ok) throw new Error(res?.message || 'The update could not be started.');
          progressBar.style.width = '100%';
          progressText.textContent = `${res.message || 'NEXUS is restarting to finish the update.'}${res.backupPath ? ' A backup of your data was saved.' : ''}`;
          label.textContent = 'Restarting…';
          // NEXUS closes itself here. The update helper installs the new files and starts NEXUS again.
        } catch (err) {
          busy = false;
          const msg = err?.message || 'The update failed. Nothing was changed.';
          if (/already up to date/i.test(msg)) { closeModal(true); return; }
          progressWrap.style.display = 'none';
          errorEl.style.display = '';
          errorEl.textContent = `${msg} Check your internet connection, then choose Update now again.`;
          if (laterBtn) laterBtn.disabled = false;
          if (skipBtn) skipBtn.disabled = false;
          installBtn.disabled = false;
          label.textContent = 'Update now';
        }
      });
    }
  });
}
