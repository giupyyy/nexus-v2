import { invoke, on } from './bridge.js';
import { icon } from './icons.js';
import { esc, toast, openModal, closeModal } from './ui.js';
import { isTourOpen } from './tour.js';

let startupTimer = null;

// Called once when the interface opens. Shows the update window only when a newer
// version exists and the user did not skip that version in Settings.
export async function checkUpdatesOnStartup() {
  if (isTourOpen()) {
    clearTimeout(startupTimer);
    startupTimer = setTimeout(() => { startupTimer = null; checkUpdatesOnStartup(); }, 15000);
    return;
  }
  try {
    const r = await invoke('update:autoCheck');
    if (r?.ok && r.hasUpdate && !r.skipped) showUpdateModal(r, { automatic: true });
  } catch { }
}

function linkify(escaped) {
  return escaped.replace(/(https?:\/\/[^\s<)]+)/g, '<a href="$1" target="_blank" rel="noopener noreferrer">$1</a>');
}

function renderNotes(notes) {
  const lines = String(notes || '')
    .split(/\r?\n/)
    .map((l) => l.trim())
    .filter((l) => l && !/^full changelog/i.test(l) && !/^\*\*full changelog\*\*/i.test(l));
  if (!lines.length) return '<div class="upd-hint">This release has no written notes. Open the release page for details.</div>';
  const shown = lines.slice(0, 16);
  const html = shown.map((line) => {
    if (/^#{1,3}\s+/.test(line)) return `<div class="upd-note-head">${linkify(esc(line.replace(/^#{1,3}\s+/, '')))}</div>`;
    if (/^[-*]\s+/.test(line)) return `<div class="upd-note-item"><span class="upd-dot"></span><span>${linkify(esc(line.replace(/^[-*]\s+/, '').replace(/\*\*/g, '')))}</span></div>`;
    return `<div class="upd-note-line">${linkify(esc(line.replace(/\*\*/g, '')))}</div>`;
  }).join('');
  const more = lines.length > shown.length ? `<div class="upd-hint">…and ${lines.length - shown.length} more lines on the release page.</div>` : '';
  return html + more;
}

export function showUpdateModal(info, opts = {}) {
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
      <div class="notice-bar">${icon('shield', 15)}<span><strong>Your settings and data are safe.</strong> Updating keeps your settings, sessions, matches, tracked stats, clips and tournaments. NEXUS saves a data backup before it updates.</span></div>
      <div class="upd-notes">${renderNotes(info.notes)}</div>
      <div id="upd-progress-wrap" class="upd-progress-wrap" style="display:none">
        <div class="upd-progress"><span id="upd-progress-bar"></span></div>
        <div id="upd-progress-text" class="upd-hint">Preparing…</div>
      </div>
      <div id="upd-error" class="upd-error" style="display:none"></div>
    </div>`;
  const footerHtml = `
    <button class="btn btn-sm" id="upd-skip" type="button">Skip this version</button>
    <span style="flex:1"></span>
    <a class="btn btn-sm" href="${esc(info.releaseUrl || 'https://github.com/giupyyy/nexus-v2/releases')}" target="_blank" rel="noopener noreferrer">Release page</a>
    <button class="btn btn-sm" id="upd-later" type="button">Later</button>
    <button class="btn btn-primary btn-sm" id="upd-install" type="button">${icon('download', 14)}<span>Update now</span></button>`;

  openModal({
    title: opts.automatic ? 'New version available' : 'Update NEXUS',
    bodyHtml,
    footerHtml,
    size: 'wide',
    onMount(container) {
      const installBtn = container.querySelector('#upd-install');
      const laterBtn = container.querySelector('#upd-later');
      const skipBtn = container.querySelector('#upd-skip');
      const progressWrap = container.querySelector('#upd-progress-wrap');
      const progressBar = container.querySelector('#upd-progress-bar');
      const progressText = container.querySelector('#upd-progress-text');
      const errorEl = container.querySelector('#upd-error');
      let unsub = null;

      const stopListening = () => { if (unsub) { try { unsub(); } catch { } unsub = null; } };

      // Loading progress from the native host (download %, backup, install start).
      unsub = on('update:progress', (p) => {
        if (!p || !document.getElementById('upd-progress-bar')) { stopListening(); return; }
        const pct = Math.max(0, Math.min(100, Number(p.percent) || 0));
        progressBar.style.width = `${p.phase === 'downloading' ? pct : 100}%`;
        progressText.textContent = p.message || 'Working…';
      });

      laterBtn.addEventListener('click', () => { stopListening(); closeModal(); });

      skipBtn.addEventListener('click', async () => {
        skipBtn.disabled = true;
        try {
          await invoke('update:skip', { version: info.latestVersion || '' });
          stopListening();
          closeModal();
          toast(`Skipped v${info.latestVersion}. You can still check in Settings.`, 'ok');
        } catch (err) {
          skipBtn.disabled = false;
          errorEl.style.display = '';
          errorEl.textContent = err.message || 'Could not save this choice.';
        }
      });

      installBtn.addEventListener('click', async () => {
        errorEl.style.display = 'none';
        installBtn.disabled = true;
        laterBtn.disabled = true;
        skipBtn.disabled = true;
        progressWrap.style.display = '';
        progressBar.style.width = '0%';
        progressText.textContent = 'Preparing the update…';
        const label = installBtn.querySelector('span');
        if (label) label.textContent = 'Updating…';
        try {
          const res = await invoke('update:install');
          if (!res?.ok) throw new Error(res?.message || 'The update could not be started.');
          progressBar.style.width = '100%';
          progressText.textContent = `${res.message || 'NEXUS is restarting to finish the update.'}${res.backupPath ? ' A backup of your data was saved.' : ''}`;
          if (label) label.textContent = 'Restarting…';
        } catch (err) {
          stopListening();
          progressWrap.style.display = 'none';
          errorEl.style.display = '';
          errorEl.textContent = err.message || 'The update failed. Nothing was changed.';
          installBtn.disabled = false;
          laterBtn.disabled = false;
          skipBtn.disabled = false;
          if (label) label.textContent = 'Try again';
        }
      });
    }
  });
}
