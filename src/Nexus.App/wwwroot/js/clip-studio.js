// Clip studio UI: montage builder, quick trim, share cards, auto highlights,
// duplicate cleaner and playlist mode. All data comes from the local NEXUS bridge.
import { invoke, on } from './bridge.js';
import { icon } from './icons.js';
import { esc, fmtBytes, fmtDateTime, fmtDuration, openModal, closeModal, toast } from './ui.js';
import { hydrateClipThumbs } from './clip-thumbs.js';

const clipWhen = (c) => c?.recordedAtUtc || c?.modifiedAtUtc || c?.createdAtUtc || '';
const clipLength = (c) => Number(c?.durationSeconds) > 0 ? fmtDuration(c.durationSeconds) : '';
const isLinked = (c) => Boolean(c?.matchId || c?.trackedMatchId || c?.sessionId);
const linkText = (c) => c?.matchLabel || c?.trackedMatchLabel || (c?.sessionName ? `Session · ${c.sessionName}` : '');
const clipFolder = (c) => String(c?.folderGroup || '').trim() || 'Ungrouped';
const fmtDateTimeShort = (iso) => {
  if (!iso) return '';
  try { return new Date(iso).toLocaleDateString(undefined, { month: 'short', day: 'numeric', year: 'numeric' }); }
  catch { return fmtDateTime(iso).split(',')[0] || ''; }
};
const safeSlug = (text, fallback = 'clip') => String(text || '').toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-+|-+$/g, '').slice(0, 42) || fallback;

function thumbDataUrl(clip) {
  if (!clip || !clip.id) return '';
  const id = String(clip.id);
  try {
    const nodes = document.querySelectorAll('.clip-thumb[data-clip-id]');
    for (const node of nodes) {
      if (String(node.dataset.clipId || '') !== id) continue;
      const img = node.querySelector('.clip-thumb-img');
      if (img && img.src && img.complete && img.naturalWidth > 0) return img.src;
    }
  } catch { }
  try {
    const direct = `nx-clip-thumb-v1:${clip.id}:${clip.modifiedAtUtc || ''}:${clip.fileSizeBytes || 0}`;
    const value = localStorage.getItem(direct);
    if (value) return value;
    const prefix = 'nx-clip-thumb-v1:' + clip.id + ':';
    for (let i = 0; i < localStorage.length; i++) {
      const key = localStorage.key(i);
      if (key && key.startsWith(prefix)) {
        const v = localStorage.getItem(key);
        if (v) return v;
      }
    }
  } catch { }
  return '';
}

function loadImage(src) {
  return new Promise((resolve) => {
    if (!src || !/^data:image\/(png|jpeg|jpg|webp);base64,/i.test(src)) { resolve(null); return; }
    const img = new Image();
    img.onload = () => resolve(img);
    img.onerror = () => resolve(null);
    img.src = src;
  });
}

function roundRect(ctx, x, y, w, h, r) {
  const rad = Math.max(0, Math.min(r, w / 2, h / 2));
  ctx.beginPath();
  ctx.moveTo(x + rad, y);
  ctx.lineTo(x + w - rad, y);
  ctx.quadraticCurveTo(x + w, y, x + w, y + rad);
  ctx.lineTo(x + w, y + h - rad);
  ctx.quadraticCurveTo(x + w, y + h, x + w - rad, y + h);
  ctx.lineTo(x + rad, y + h);
  ctx.quadraticCurveTo(x, y + h, x, y + h - rad);
  ctx.lineTo(x, y + rad);
  ctx.quadraticCurveTo(x, y, x + rad, y);
  ctx.closePath();
}

function wrapCanvasText(ctx, text, maxWidth, maxLines = 2) {
  const source = String(text || '').replace(/\s+/g, ' ').trim();
  if (!source) return [];
  const lines = [];
  let line = '';
  const push = (value) => { lines.push(value); line = ''; };
  for (const word of source.split(' ')) {
    const test = line ? `${line} ${word}` : word;
    if (ctx.measureText(test).width <= maxWidth) { line = test; continue; }
    if (line) push(line);
    if (ctx.measureText(word).width <= maxWidth) { line = word; continue; }
    let chunk = '';
    for (const ch of word) {
      if (ctx.measureText(chunk + ch).width > maxWidth) { push(chunk); chunk = ch; }
      else chunk += ch;
    }
    line = chunk;
  }
  if (line) lines.push(line);
  if (lines.length > maxLines) {
    const cut = lines.slice(0, maxLines);
    let last = cut[maxLines - 1];
    while (last.length > 1 && ctx.measureText(`${last}…`).width > maxWidth) last = last.slice(0, -1);
    cut[maxLines - 1] = `${last.trimEnd()}…`;
    return cut;
  }
  return lines;
}

const cssAccent = () => {
  try {
    const value = getComputedStyle(document.body).getPropertyValue('--accent-volt').trim()
      || getComputedStyle(document.body).getPropertyValue('--accent').trim();
    if (/^#[0-9a-f]{6}$/i.test(value)) return value;
  } catch { }
  return '#C8F135';
};

// ---------- Background export queue ----------

const queueState = { jobs: [], exportDir: '', ffmpegAvailable: true };
let queueListenersReady = false;
let queueChangeCallback = null;
let queuePollTimer = null;
let queueFetching = false;
let queueModalOpen = false;

const activeQueueCount = () => queueState.jobs.filter((j) => j && (j.status === 'queued' || j.status === 'running')).length;
const failedQueueCount = () => queueState.jobs.filter((j) => j && j.status === 'failed').length;

function normalizeQueueJobs(res) {
  if (!res || typeof res !== 'object') return;
  if (Array.isArray(res.jobs)) queueState.jobs = res.jobs;
  if (typeof res.exportDir === 'string') queueState.exportDir = res.exportDir;
  if (typeof res.ffmpegAvailable === 'boolean') queueState.ffmpegAvailable = res.ffmpegAvailable;
  try {
    const id = queueState._currentId;
    if (id) {
      const job = queueState.jobs.find((j) => String(j.id) === String(id));
      if (job) queueState._currentId = null;
    }
  } catch { }
}

function notifyQueueChange() {
  const info = {
    active: activeQueueCount(),
    failed: failedQueueCount(),
    jobs: queueState.jobs,
    exportDir: queueState.exportDir,
    ffmpegAvailable: queueState.ffmpegAvailable
  };
  if (typeof queueChangeCallback === 'function') {
    try { queueChangeCallback(info.active, queueState.jobs, info); } catch { }
  }
  if (typeof renderOpenQueueModal === 'function') renderOpenQueueModal();
  scheduleQueuePoll();
}

function mergeQueueJob(job) {
  if (!job || !job.id) return;
  const idx = queueState.jobs.findIndex((j) => String(j.id) === String(job.id));
  if (idx >= 0) queueState.jobs[idx] = { ...queueState.jobs[idx], ...job };
  else queueState.jobs = [job, ...queueState.jobs];
}

async function refreshExportQueue() {
  if (queueFetching) return;
  queueFetching = true;
  try {
    const res = await invoke('clips:exportQueue', {});
    normalizeQueueJobs(res);
  } catch {
    // Keep the last known state if the host is busy or the route is not ready.
  } finally {
    queueFetching = false;
  }
  notifyQueueChange();
}

function scheduleQueuePoll() {
  if (queuePollTimer) { clearTimeout(queuePollTimer); queuePollTimer = null; }
  const shouldPoll = activeQueueCount() > 0 || queueModalOpen;
  if (!shouldPoll) return;
  queuePollTimer = setTimeout(() => {
    queuePollTimer = null;
    if (queueModalOpen && !document.getElementById('export-queue-modal')) queueModalOpen = false;
    refreshExportQueue();
  }, 2200);
}

function bindQueueEvents() {
  if (queueListenersReady) return;
  queueListenersReady = true;
  try {
    on('clips:exportProgress', (job) => {
      mergeQueueJob(job);
      notifyQueueChange();
    });
    on('clips:exportDone', (job) => {
      mergeQueueJob(job);
      notifyQueueChange();
      refreshExportQueue();
    });
  } catch { }
}

export function initExportQueueWatcher(onChange) {
  queueChangeCallback = typeof onChange === 'function' ? onChange : null;
  bindQueueEvents();
  refreshExportQueue();
  return () => { queueChangeCallback = null; };
}

let renderOpenQueueModal = null;

const queueStatusLabel = (job) => {
  const status = String(job?.status || 'queued');
  if (status === 'queued') return 'Queued';
  if (status === 'running') return 'Exporting';
  if (status === 'done') return 'Done';
  if (status === 'failed') return 'Failed';
  if (status === 'cancelled') return 'Cancelled';
  return status;
};

const queueStatusTone = (job) => {
  const status = String(job?.status || '');
  if (status === 'done') return 'is-done';
  if (status === 'failed') return 'is-failed';
  if (status === 'cancelled') return 'is-cancelled';
  if (status === 'running') return 'is-running';
  return 'is-queued';
};

export function openExportQueueModal() {
  bindQueueEvents();
  queueModalOpen = true;
  openModal({
    title: 'Export Queue',
    size: 'wide',
    dismissible: true,
    bodyHtml: `
      <div class="studio-wrap" id="export-queue-modal">
        <div class="queue-head">
          <div class="studio-hint" id="export-queue-hint">Exports run in the background. You can keep using NEXUS while a video builds.</div>
          <div class="row-wrap" style="gap:6px">
            <button class="btn btn-xs" id="export-queue-open-folder" type="button">${icon('folder', 12)}<span>Open exports folder</span></button>
            <button class="btn btn-xs btn-ghost" id="export-queue-refresh" type="button">${icon('refresh', 12)}<span>Refresh</span></button>
          </div>
        </div>
        <div class="queue-list" id="export-queue-list"><div class="mini-empty">${icon('refresh', 16)}<span>Loading exports…</span></div></div>
      </div>`,
    footerHtml: `<button class="btn btn-ghost" id="export-queue-close" type="button">Close</button>`,
    onMount: (el, close) => {
      const listEl = el.querySelector('#export-queue-list');
      const hintEl = el.querySelector('#export-queue-hint');

      const paint = () => {
        if (!listEl || !listEl.isConnected) return;
        const jobs = Array.isArray(queueState.jobs) ? queueState.jobs : [];
        if (hintEl) {
          hintEl.textContent = queueState.ffmpegAvailable === false
            ? 'FFmpeg is needed to export videos.'
            : 'Exports run in the background. You can keep using NEXUS while a video builds.';
        }
        if (jobs.length === 0) {
          listEl.innerHTML = `<div class="studio-empty"><div><div class="studio-empty-title">No exports yet</div><div class="studio-hint">Montages, trims and recaps you build appear here with progress.</div></div></div>`;
          return;
        }
        listEl.innerHTML = jobs.map((job) => {
          const status = String(job?.status || 'queued');
          const progress = Math.max(0, Math.min(100, Number(job?.progress) || (status === 'done' ? 100 : 0)));
          const running = status === 'running' || status === 'queued';
          const canRetry = status === 'failed' || status === 'cancelled';
          const canRemove = status !== 'running' && status !== 'queued';
          const detail = job?.error || job?.message || '';
          return `
            <div class="queue-row" data-id="${esc(job.id)}">
              <div class="queue-row-head">
                <div class="queue-title-wrap">
                  <span class="queue-title">${esc(job.title || 'Export')}</span>
                  <span class="badge queue-type">${esc(job.type || 'video')}</span>
                </div>
                <span class="queue-status ${queueStatusTone(job)}">${esc(queueStatusLabel(job))}</span>
              </div>
              <div class="queue-progress" role="progressbar" aria-valuemin="0" aria-valuemax="100" aria-valuenow="${progress}"><span style="width:${progress}%"></span></div>
              ${detail ? `<div class="queue-row-detail ${status === 'failed' ? 'is-error' : ''}">${esc(detail)}</div>` : ''}
              ${job.outputPath ? `<div class="queue-path mono" title="${esc(job.outputPath)}">${esc(job.outputPath)}</div>` : ''}
              <div class="queue-actions">
                ${running ? `<button class="btn btn-xs btn-ghost queue-cancel" data-id="${esc(job.id)}" type="button">${icon('close', 11)}<span>Cancel</span></button>` : ''}
                ${canRetry ? `<button class="btn btn-xs queue-retry" data-id="${esc(job.id)}" type="button">${icon('refresh', 11)}<span>Retry</span></button>` : ''}
                ${job.outputPath ? `<button class="btn btn-xs queue-copy" data-path="${esc(job.outputPath)}" type="button">${icon('copy', 11)}<span>Copy path</span></button>` : ''}
                ${canRemove ? `<button class="btn btn-xs btn-ghost queue-remove" data-id="${esc(job.id)}" type="button">${icon('trash', 11)}<span>Remove</span></button>` : ''}
              </div>
            </div>`;
        }).join('');
      };

      const runAction = async (method, id, rowBtn) => {
        if (rowBtn) rowBtn.disabled = true;
        try {
          const res = await invoke(method, { id });
          if (res && res.ok === false) throw new Error(res.message || 'Export action failed.');
          if (res?.job) mergeQueueJob(res.job);
          await refreshExportQueue();
        } catch (err) {
          toast(err?.message || 'Export action failed.', 'error');
          if (rowBtn) rowBtn.disabled = false;
        }
      };

      listEl?.addEventListener('click', async (e) => {
        const cancelBtn = e.target.closest('.queue-cancel');
        if (cancelBtn) { runAction('clips:cancelExport', cancelBtn.dataset.id, cancelBtn); return; }
        const retryBtn = e.target.closest('.queue-retry');
        if (retryBtn) { runAction('clips:retryExport', retryBtn.dataset.id, retryBtn); return; }
        const removeBtn = e.target.closest('.queue-remove');
        if (removeBtn) { runAction('clips:removeExportJob', removeBtn.dataset.id, removeBtn); return; }
        const copyBtn = e.target.closest('.queue-copy');
        if (copyBtn) {
          try { await invoke('clipboard:copy', { text: copyBtn.dataset.path || '' }); toast('Export path copied to clipboard.', 'ok'); }
          catch (err) { toast(err?.message || 'Could not copy the path.', 'error'); }
        }
      });

      el.querySelector('#export-queue-close')?.addEventListener('click', close);
      el.querySelector('#export-queue-refresh')?.addEventListener('click', () => { refreshExportQueue(); });
      el.querySelector('#export-queue-open-folder')?.addEventListener('click', async () => {
        try {
          const res = await invoke('studio:openFolder', { target: 'exports' });
          if (res && res.ok === false) throw new Error(res.message || 'Could not open the exports folder.');
        } catch (err) {
          toast(err?.message || 'Could not open the exports folder.', 'error');
        }
      });

      renderOpenQueueModal = () => {
        if (!document.getElementById('export-queue-modal')) {
          queueModalOpen = false;
          renderOpenQueueModal = null;
          scheduleQueuePoll();
          return;
        }
        paint();
      };
      paint();
      refreshExportQueue();
      scheduleQueuePoll();
    }
  });
}

// ---------- Montage builder ----------

const baseClipName = (c) => String(c?.fileName || 'clip').replace(/\.[^.]+$/, '');

function bestRangeForClip(c) {
  const dur = Number(c?.durationSeconds) > 0 ? Number(c.durationSeconds) : 0;
  if (!dur) return null;
  const len = Math.min(15, dur);
  let center = Number(c?.highlightPeakSeconds);
  if (!Number.isFinite(center) || center <= 0) center = dur / 2;
  center = Math.max(0, Math.min(dur, center));
  const start = Math.max(0, Math.min(dur - len, center - len / 2));
  const round1 = (n) => Math.round(n * 10) / 10;
  const s = round1(start);
  const e = round1(Math.min(dur, start + len));
  return { start: s, end: e > s ? e : round1(dur) };
}

const bestRangeError = 'Clip length is not known yet, so the best 15 seconds cannot be picked.';

export function openMontageModal({ clips = [], selectedIds = [], folderName = '', onDone = null, title = '', lines = [], smartMode = false } = {}) {
  const list = (Array.isArray(clips) ? clips : []).filter((c) => c && c.id);
  if (list.length === 0) { toast('No clips to add to a montage.', 'warn'); return; }
  const byId = new Map(list.map((c) => [String(c.id), c]));
  const wanted = (Array.isArray(selectedIds) ? selectedIds : []).map(String).filter((id) => byId.has(id));
  const cutState = new Map();
  let order = list.map((c) => String(c.id));
  let checked;

  if (smartMode) {
    const ranked = list.slice().sort((a, b) =>
      (Number(b.highlightScore) || 0) - (Number(a.highlightScore) || 0) ||
      (Number(Boolean(b.isFavorite)) - Number(Boolean(a.isFavorite))) ||
      (Number(Boolean(isLinked(b))) - Number(Boolean(isLinked(a)))) ||
      String(clipWhen(b)).localeCompare(String(clipWhen(a))));
    const topIds = ranked.slice(0, 6).map((c) => String(c.id));
    order = [...topIds, ...order.filter((id) => !topIds.includes(id))];
    checked = new Set(topIds);
    for (const id of topIds) {
      const range = bestRangeForClip(byId.get(id));
      if (range) cutState.set(id, { start: String(range.start), end: String(range.end) });
    }
  } else {
    checked = new Set(wanted.length > 0 ? wanted : list.map((c) => String(c.id)));
    if (wanted.length > 0) {
      const first = wanted.filter((id) => byId.has(id));
      order = [...first, ...order.filter((id) => !first.includes(id))];
    }
  }
  let building = false;

  const smartHint = (c) => {
    const score = Number(c?.highlightScore) || 0;
    const reasons = Array.isArray(c?.highlightReasons) ? c.highlightReasons.filter(Boolean).slice(0, 2) : [];
    if (score <= 0 && reasons.length === 0) return '';
    const parts = [];
    if (score > 0) parts.push(`Highlight ${Math.round(score)}`);
    if (reasons.length) parts.push(reasons.join(' · '));
    return `<div class="m-smart-hint" title="From local sound and motion analysis">${icon('sparkles', 10)}<span>${esc(parts.join(' · '))}</span></div>`;
  };

  const rowHtml = (id, index) => {
    const c = byId.get(id);
    if (!c) return '';
    const on = checked.has(id);
    const cut = cutState.get(id) || {};
    const startVal = cut.start !== undefined && cut.start !== null ? String(cut.start) : '';
    const endVal = cut.end !== undefined && cut.end !== null ? String(cut.end) : '';
    return `
      <div class="montage-row ${on ? 'is-checked' : ''}" data-id="${esc(id)}">
        <label class="montage-check"><input type="checkbox" data-m-check="${esc(id)}" ${on ? 'checked' : ''} /><span>${icon('check', 11)}</span></label>
        <div class="montage-mini clip-thumb" data-clip-id="${esc(c.id)}"></div>
        <div class="montage-info">
          <div class="montage-name" title="${esc(c.fileName)}">${esc(c.title || c.suggestedTitle || c.fileName)}</div>
          <div class="montage-meta">${esc(clipFolder(c))} · ${esc(fmtDateTimeShort(clipWhen(c)) || 'No date')}${clipLength(c) ? ` · ${esc(clipLength(c))}` : ''}</div>
          ${smartHint(c)}
          <div class="montage-cuts">
            <label class="m-cut-field"><span>Start</span><input class="input m-start" data-id="${esc(id)}" type="number" min="0" step="0.1" value="${esc(startVal)}" placeholder="0" aria-label="Start seconds for ${esc(c.fileName)}" /></label>
            <label class="m-cut-field"><span>End</span><input class="input m-end" data-id="${esc(id)}" type="number" min="0" step="0.1" value="${esc(endVal)}" placeholder="Full" aria-label="End seconds for ${esc(c.fileName)}" /></label>
            <button class="btn btn-xs m-best" data-id="${esc(id)}" type="button" title="Use 15 seconds around the detected highlight">${icon('sparkles', 11)}<span>Best 15s</span></button>
          </div>
        </div>
        <div class="montage-order">
          <button class="icon-btn m-up" data-id="${esc(id)}" type="button" title="Move up" ${index === 0 ? 'disabled' : ''}>${icon('arrowUp', 12)}</button>
          <button class="icon-btn m-down" data-id="${esc(id)}" type="button" title="Move down" ${index === order.length - 1 ? 'disabled' : ''}>${icon('arrowDown', 12)}</button>
        </div>
      </div>`;
  };

  const selectedClipIds = () => order.filter((id) => checked.has(id));
  const defaultTitle = title || `${folderName || 'NEXUS'} Montage`;
  const linesHint = Array.isArray(lines) && lines.filter(Boolean).length
    ? `<div class="studio-smart-lines">${lines.filter(Boolean).map((l) => `<span>${esc(l)}</span>`).join('')}</div>`
    : '';

  openModal({
    title: smartMode ? 'Smart Recap Builder' : 'Montage Builder',
    size: 'wide',
    dismissible: true,
    bodyHtml: `
      <div class="studio-wrap" id="montage-modal">
        <div class="studio-grid-2">
          <div class="field">
            <label class="field-label" for="montage-title">Montage title</label>
            <input class="input" id="montage-title" value="${esc(defaultTitle)}" maxlength="80" autocomplete="off" />
          </div>
          <div class="field studio-montage-options">
            <label class="studio-toggle"><input type="checkbox" id="montage-title-card" checked /><span>Add title card at the start</span></label>
            <label class="studio-toggle"><input type="checkbox" id="montage-burn-title" /><span>Burn title onto video</span></label>
            <label class="studio-toggle"><input type="checkbox" id="montage-privacy" /><span>Hide file details (metadata + neutral file name)</span></label>
            <div class="field-hint">Original files are never changed. Exports run in the background.</div>
          </div>
        </div>
        <div class="studio-export-options">
          <div class="studio-option-field">
            <label class="field-label" for="montage-aspect">Video shape</label>
            <select class="select" id="montage-aspect">
              <option value="landscape" selected>Landscape · 16:9</option>
              <option value="square">Square · 1:1</option>
              <option value="portrait">Portrait · 9:16 (Shorts / TikTok / Reels)</option>
            </select>
          </div>
          <div class="studio-option-field">
            <label class="field-label" for="montage-resolution">Quality</label>
            <select class="select" id="montage-resolution">
              <option value="720p" selected>720p</option>
              <option value="1080p">1080p</option>
            </select>
          </div>
          <div class="studio-option-field">
            <label class="field-label" for="montage-size">Target file size</label>
            <select class="select" id="montage-size">
              <option value="0" selected>Best quality</option>
              <option value="25">About 25 MB</option>
              <option value="50">About 50 MB</option>
              <option value="100">About 100 MB</option>
            </select>
          </div>
        </div>
        ${linesHint}
        <div class="studio-list-head">
          <span class="field-label">Clips <span class="badge" id="montage-count">0</span></span>
          <div class="row-wrap" style="gap:6px">
            <button class="btn btn-xs" id="montage-all" type="button">Select all</button>
            <button class="btn btn-xs btn-ghost" id="montage-none" type="button">Clear</button>
          </div>
        </div>
        <div class="montage-list" id="montage-list"></div>
        <div class="studio-status" id="montage-status" hidden></div>
      </div>`,
    footerHtml: `<button class="btn btn-ghost" id="montage-close" type="button">Close</button><button class="btn btn-primary" id="montage-build" type="button">${icon('clips', 14)}<span>${smartMode ? 'Build Recap' : 'Build Montage'}</span></button>`,
    onMount: (el, close) => {
      const listEl = el.querySelector('#montage-list');
      const countEl = el.querySelector('#montage-count');
      const statusEl = el.querySelector('#montage-status');
      const buildBtn = el.querySelector('#montage-build');
      const buildLabelText = smartMode ? 'Build Recap' : 'Build Montage';
      const setStatus = (text, tone = '') => {
        if (!statusEl) return;
        if (!text) { statusEl.hidden = true; statusEl.className = 'studio-status'; statusEl.textContent = ''; return; }
        statusEl.hidden = false;
        statusEl.className = `studio-status ${tone ? `is-${tone}` : ''}`;
        statusEl.textContent = text;
      };
      const updateCount = () => {
        const n = selectedClipIds().length;
        if (countEl) countEl.textContent = `${n} / ${order.length}`;
        if (buildBtn) buildBtn.disabled = building || n === 0;
      };
      const paint = () => {
        listEl.innerHTML = order.map((id, i) => rowHtml(id, i)).join('');
        hydrateClipThumbs(listEl, list);
        updateCount();
      };
      listEl.addEventListener('click', (e) => {
        const best = e.target.closest('.m-best');
        if (best) {
          const id = best.dataset.id;
          if (!checked.has(id)) { checked.add(id); }
          const range = bestRangeForClip(byId.get(id));
          if (!range) { toast(bestRangeError, 'warn'); return; }
          cutState.set(id, { start: String(range.start), end: String(range.end) });
          paint();
          return;
        }
        const up = e.target.closest('.m-up');
        const down = e.target.closest('.m-down');
        if (!up && !down) return;
        const id = (up || down).dataset.id;
        const from = order.indexOf(id);
        const to = up ? from - 1 : from + 1;
        if (from < 0 || to < 0 || to >= order.length) return;
        const tmp = order[from];
        order[from] = order[to];
        order[to] = tmp;
        paint();
      });
      listEl.addEventListener('input', (e) => {
        const inp = e.target.closest('.m-start, .m-end');
        if (!inp) return;
        const id = inp.dataset.id;
        const cur = { ...(cutState.get(id) || {}) };
        if (inp.classList.contains('m-start')) cur.start = inp.value;
        else cur.end = inp.value;
        cutState.set(id, cur);
      });
      listEl.addEventListener('change', (e) => {
        const cb = e.target.closest('[data-m-check]');
        if (!cb) return;
        const id = cb.dataset.mCheck;
        if (cb.checked) checked.add(id); else checked.delete(id);
        cb.closest('.montage-row')?.classList.toggle('is-checked', cb.checked);
        updateCount();
        setStatus('');
      });
      el.querySelector('#montage-all')?.addEventListener('click', () => { order.forEach((id) => checked.add(id)); paint(); setStatus(''); });
      el.querySelector('#montage-none')?.addEventListener('click', () => { checked.clear(); paint(); setStatus(''); });
      el.querySelector('#montage-close')?.addEventListener('click', close);
      buildBtn?.addEventListener('click', async () => {
        if (building) return;
        const ids = selectedClipIds();
        if (ids.length === 0) { toast('Select at least one clip for the montage.', 'warn'); return; }
        const specs = [];
        let rangeError = '';
        for (const id of ids) {
          const cut = cutState.get(id) || {};
          const startRaw = String(cut.start ?? '').trim();
          const endRaw = String(cut.end ?? '').trim();
          const start = startRaw === '' ? null : Number(startRaw);
          const end = endRaw === '' ? null : Number(endRaw);
          if (start !== null && (!Number.isFinite(start) || start < 0)) { rangeError = 'Start time must be 0 seconds or more.'; break; }
          if (end !== null && (!Number.isFinite(end) || end <= 0)) { rangeError = 'End time must be longer than 0 seconds.'; break; }
          if (start !== null && end !== null && !(end > start)) { rangeError = 'End time must be greater than start time.'; break; }
          const spec = { clipId: id };
          if (start !== null) spec.startSeconds = start;
          if (end !== null) spec.endSeconds = end;
          specs.push(spec);
        }
        if (rangeError) { setStatus(rangeError, 'error'); toast(rangeError, 'warn'); return; }
        building = true;
        updateCount();
        const label = buildBtn.querySelector('span');
        if (label) label.textContent = 'Queuing…';
        setStatus(`Adding montage from ${ids.length} clip(s) to the export queue…`, 'working');
        try {
          const targetSize = Number(el.querySelector('#montage-size')?.value) || 0;
          const res = await invoke('clips:queueExport', {
            type: 'montage',
            title: (el.querySelector('#montage-title')?.value || defaultTitle).trim() || defaultTitle,
            lines: (Array.isArray(lines) ? lines : []).filter(Boolean),
            clips: specs,
            addTitleCard: Boolean(el.querySelector('#montage-title-card')?.checked),
            aspect: el.querySelector('#montage-aspect')?.value || 'landscape',
            resolution: el.querySelector('#montage-resolution')?.value || '720p',
            targetSizeMb: targetSize > 0 ? targetSize : 0,
            burnTitle: Boolean(el.querySelector('#montage-burn-title')?.checked),
            hideMetadata: Boolean(el.querySelector('#montage-privacy')?.checked),
            privacy: { hideFileName: Boolean(el.querySelector('#montage-privacy')?.checked) }
          });
          if (res && res.ok === false) throw new Error(res.message || 'Could not add the montage to the export queue.');
          if (res?.job) mergeQueueJob(res.job);
          close();
          toast('Montage added to the export queue.', 'ok');
          refreshExportQueue();
          if (typeof onDone === 'function') { try { await onDone(); } catch { } }
        } catch (err) {
          const msg = err?.message || 'Could not add the montage to the export queue.';
          setStatus(msg, 'error');
          toast(msg, 'error');
        }
        building = false;
        if (label) label.textContent = buildLabelText;
        updateCount();
      });
      paint();
    }
  });
}

export function openSmartRecapModal({ title = '', clips = [], lines = [], folderName = '', onDone = null } = {}) {
  const list = (Array.isArray(clips) ? clips : []).filter((c) => c && c.id);
  if (list.length === 0) { toast('No clips available for a recap.', 'warn'); return; }
  const ranked = list.slice().sort((a, b) =>
    (Number(b.highlightScore) || 0) - (Number(a.highlightScore) || 0) ||
    (Number(Boolean(b.isFavorite)) - Number(Boolean(a.isFavorite))) ||
    (Number(Boolean(isLinked(b))) - Number(Boolean(isLinked(a)))) ||
    String(clipWhen(b)).localeCompare(String(clipWhen(a))));
  openMontageModal({
    clips: ranked,
    selectedIds: ranked.slice(0, 6).map((c) => c.id),
    folderName: folderName || 'Recap',
    title: title || 'Smart Recap',
    lines: Array.isArray(lines) ? lines : [],
    smartMode: true,
    onDone
  });
}

// ---------- Quick trim and share export ----------

export function openTrimModal({ clip, onDone = null } = {}) {
  if (!clip || !clip.id) { toast('Choose a clip to trim first.', 'warn'); return; }
  const knownDuration = Number(clip.durationSeconds) > 0 ? Number(clip.durationSeconds) : 0;
  openModal({
    title: `Trim Copy · ${clip.fileName}`,
    size: 'video',
    dismissible: true,
    bodyHtml: `
      <div class="studio-wrap" id="trim-modal">
        <video class="video-player studio-trim-video" id="trim-video" controls preload="metadata" src="${esc(clip.mediaUrl || '')}"></video>
        <div class="studio-trim-presets">
          <button class="btn btn-sm" type="button" data-trim-preset="first15">First 15s</button>
          <button class="btn btn-sm" type="button" data-trim-preset="last15">Last 15s</button>
          <button class="btn btn-sm" type="button" data-trim-preset="full">Full clip</button>
        </div>
        <div class="form-grid-2">
          <div class="field">
            <label class="field-label" for="trim-start">Start (seconds)</label>
            <input class="input" id="trim-start" type="number" min="0" step="0.1" value="0" />
          </div>
          <div class="field">
            <label class="field-label" for="trim-end">End (seconds)</label>
            <input class="input" id="trim-end" type="number" min="0.1" step="0.1" value="${knownDuration ? knownDuration.toFixed(1) : ''}" placeholder="End of clip" />
          </div>
        </div>
        <div class="studio-export-options">
          <div class="studio-option-field">
            <label class="field-label" for="trim-aspect">Video shape</label>
            <select class="select" id="trim-aspect">
              <option value="landscape" selected>Landscape · 16:9</option>
              <option value="square">Square · 1:1</option>
              <option value="portrait">Portrait · 9:16 (Shorts / TikTok / Reels)</option>
            </select>
          </div>
          <div class="studio-option-field">
            <label class="field-label" for="trim-resolution">Quality</label>
            <select class="select" id="trim-resolution">
              <option value="720p" selected>720p</option>
              <option value="1080p">1080p</option>
            </select>
          </div>
          <div class="studio-option-field">
            <label class="field-label" for="trim-size">Target file size</label>
            <select class="select" id="trim-size">
              <option value="0" selected>Best quality</option>
              <option value="25">About 25 MB</option>
              <option value="50">About 50 MB</option>
              <option value="100">About 100 MB</option>
            </select>
          </div>
          <label class="studio-toggle trim-burn-toggle"><input type="checkbox" id="trim-burn-title" /><span>Burn clip title on video</span></label>
          <label class="studio-toggle trim-burn-toggle"><input type="checkbox" id="trim-privacy" /><span>Hide file details (metadata + neutral file name)</span></label>
        </div>
        <div class="studio-trim-info">
          <span id="trim-length">${knownDuration ? `Length: ${esc(fmtDuration(knownDuration))}` : 'Length: read from video'}</span>
          <span class="studio-hint">A new copy is saved in the background. The original clip is not changed.</span>
        </div>
        <div class="studio-status" id="trim-status" hidden></div>
      </div>`,
    footerHtml: `<button class="btn btn-ghost" id="trim-close" type="button">Close</button><button class="btn btn-primary" id="trim-export" type="button">${icon('arrowRight', 14)}<span>Export Trimmed Copy</span></button>`,
    onMount: (el, close) => {
      const video = el.querySelector('#trim-video');
      const startEl = el.querySelector('#trim-start');
      const endEl = el.querySelector('#trim-end');
      const lengthEl = el.querySelector('#trim-length');
      const statusEl = el.querySelector('#trim-status');
      const exportBtn = el.querySelector('#trim-export');
      const label = exportBtn.querySelector('span');
      let duration = knownDuration;
      const setStatus = (text, tone = '') => {
        if (!statusEl) return;
        if (!text) { statusEl.hidden = true; statusEl.className = 'studio-status'; statusEl.textContent = ''; return; }
        statusEl.hidden = false;
        statusEl.className = `studio-status ${tone ? `is-${tone}` : ''}`;
        statusEl.textContent = text;
      };
      const readRange = () => {
        const start = Math.max(0, Number(startEl.value) || 0);
        let end = endEl.value === '' ? (duration || 0) : Number(endEl.value);
        if (!Number.isFinite(end) || end <= 0) end = duration || 0;
        if (duration > 0) end = Math.min(end, duration);
        return { start, end };
      };
      const updateEstimate = () => {
        const { start, end } = readRange();
        const len = Math.max(0, end - start);
        lengthEl.textContent = len > 0 ? `Length: ${fmtDuration(len)} (${len.toFixed(1)}s)` : 'Enter a start and end time.';
      };
      const syncFromVideo = () => {
        const d = Number(video.duration);
        if (Number.isFinite(d) && d > 0) {
          duration = d;
          startEl.max = String(d);
          endEl.max = String(d);
          if (!endEl.value || Number(endEl.value) > d) endEl.value = d.toFixed(1);
          updateEstimate();
        }
      };
      video?.addEventListener('loadedmetadata', syncFromVideo);
      if (video && video.readyState >= 1) syncFromVideo();
      startEl.addEventListener('input', updateEstimate);
      endEl.addEventListener('input', updateEstimate);
      el.querySelectorAll('[data-trim-preset]').forEach((btn) => {
        btn.addEventListener('click', () => {
          const d = duration || 0;
          const preset = btn.dataset.trimPreset;
          if (preset === 'first15') { startEl.value = '0'; endEl.value = String(Math.min(15, d || 15)); }
          else if (preset === 'last15') { startEl.value = String(Math.max(0, d - 15)); endEl.value = String(d || 15); }
          else { startEl.value = '0'; endEl.value = d ? String(d) : ''; }
          if (video) {
            const t = Math.max(0, Number(startEl.value) || 0);
            try { video.currentTime = Math.min(t, Math.max(0, (d || 0.1) - 0.1)); } catch { }
          }
          updateEstimate();
        });
      });
      el.querySelector('#trim-close')?.addEventListener('click', close);
      exportBtn?.addEventListener('click', async () => {
        if (exportBtn.disabled) return;
        const { start, end } = readRange();
        if (!(end > start)) { toast('End time must be greater than start time.', 'warn'); return; }
        exportBtn.disabled = true;
        label.textContent = 'Queuing…';
        setStatus('Adding trimmed copy to the export queue…', 'working');
        try {
          const targetSize = Number(el.querySelector('#trim-size')?.value) || 0;
          const res = await invoke('clips:queueExport', {
            type: 'trim',
            clipId: clip.id,
            startSeconds: start,
            endSeconds: end,
            title: String(clip.title || clip.suggestedTitle || baseClipName(clip)).trim(),
            aspect: el.querySelector('#trim-aspect')?.value || 'landscape',
            resolution: el.querySelector('#trim-resolution')?.value || '720p',
            targetSizeMb: targetSize > 0 ? targetSize : 0,
            burnTitle: Boolean(el.querySelector('#trim-burn-title')?.checked),
            hideMetadata: Boolean(el.querySelector('#trim-privacy')?.checked),
            privacy: { hideFileName: Boolean(el.querySelector('#trim-privacy')?.checked) }
          });
          if (res && res.ok === false) throw new Error(res.message || 'Could not add the trimmed clip to the export queue.');
          if (res?.job) mergeQueueJob(res.job);
          close();
          toast('Trim added to the export queue.', 'ok');
          refreshExportQueue();
          if (typeof onDone === 'function') { try { await onDone(); } catch { } }
        } catch (err) {
          const msg = err?.message || 'Could not add the trimmed clip to the export queue.';
          setStatus(msg, 'error');
          toast(msg, 'error');
          exportBtn.disabled = false;
          label.textContent = 'Export Trimmed Copy';
          return;
        }
      });
      updateEstimate();
    }
  });
}

// ---------- Clip share card ----------

async function paintClipCard(canvas, clip, matches, options = {}) {
  const opts = {
    title: String(options?.title ?? clip.title ?? clip.suggestedTitle ?? baseClipName(clip)).trim(),
    hideName: Boolean(options?.hideName),
    hideDate: Boolean(options?.hideDate),
    hideSize: Boolean(options?.hideSize),
    hideFolder: Boolean(options?.hideFolder)
  };
  const W = 1080;
  const H = 1080;
  canvas.width = W;
  canvas.height = H;
  const ctx = canvas.getContext('2d');
  const accent = cssAccent();
  const accent2 = '#22D3EE';
  const bg = ctx.createLinearGradient(0, 0, W, H);
  bg.addColorStop(0, '#0C1017');
  bg.addColorStop(0.55, '#0A0D12');
  bg.addColorStop(1, '#07090D');
  ctx.fillStyle = bg;
  ctx.fillRect(0, 0, W, H);
  const glow = ctx.createRadialGradient(W * 0.88, 0, 10, W * 0.88, 0, 620);
  glow.addColorStop(0, 'rgba(200,241,53,0.18)');
  glow.addColorStop(1, 'rgba(200,241,53,0)');
  ctx.fillStyle = glow;
  ctx.fillRect(0, 0, W, 720);
  const glow2 = ctx.createRadialGradient(40, H, 10, 40, H, 560);
  glow2.addColorStop(0, 'rgba(34,211,238,0.14)');
  glow2.addColorStop(1, 'rgba(34,211,238,0)');
  ctx.fillStyle = glow2;
  ctx.fillRect(0, H - 600, W, 600);
  ctx.strokeStyle = 'rgba(255,255,255,0.08)';
  ctx.lineWidth = 2;
  roundRect(ctx, 28, 28, W - 56, H - 56, 38);
  ctx.stroke();

  // Header
  ctx.textBaseline = 'middle';
  ctx.textAlign = 'left';
  ctx.fillStyle = accent;
  roundRect(ctx, 76, 76, 38, 38, 10);
  ctx.fill();
  ctx.fillStyle = '#0A0D12';
  ctx.font = '800 24px Segoe UI, Arial, sans-serif';
  ctx.textAlign = 'center';
  ctx.fillText('N', 95, 96);
  ctx.textAlign = 'left';
  ctx.fillStyle = '#F4F7FA';
  ctx.font = '800 30px Segoe UI, Arial, sans-serif';
  ctx.fillText('NEXUS', 130, 96);
  ctx.textAlign = 'right';
  ctx.fillStyle = 'rgba(255,255,255,0.62)';
  ctx.font = '700 18px Segoe UI, Arial, sans-serif';
  ctx.fillText('CLIP CARD', W - 78, 96);
  ctx.textAlign = 'left';
  ctx.fillStyle = 'rgba(255,255,255,0.09)';
  ctx.fillRect(76, 136, W - 152, 2);
  ctx.textBaseline = 'alphabetic';

  // Preview panel
  const px = 76, py = 176, pw = W - 152, ph = 438;
  ctx.save();
  roundRect(ctx, px, py, pw, ph, 28);
  ctx.clip();
  const panelBg = ctx.createLinearGradient(px, py, px + pw, py + ph);
  panelBg.addColorStop(0, '#1A2432');
  panelBg.addColorStop(1, '#111722');
  ctx.fillStyle = panelBg;
  ctx.fillRect(px, py, pw, ph);
  const img = await loadImage(thumbDataUrl(clip));
  if (img) {
    const iw = img.naturalWidth || img.width;
    const ih = img.naturalHeight || img.height;
    const scale = Math.max(pw / iw, ph / ih);
    const sw = pw / scale, sh = ph / scale;
    const sx = (iw - sw) / 2, sy = (ih - sh) / 2;
    ctx.drawImage(img, sx, sy, sw, sh, px, py, pw, ph);
  } else {
    ctx.fillStyle = 'rgba(255,255,255,0.06)';
    ctx.beginPath();
    ctx.arc(px + pw / 2, py + ph / 2, 74, 0, Math.PI * 2);
    ctx.fill();
    ctx.fillStyle = accent;
    ctx.beginPath();
    ctx.moveTo(px + pw / 2 - 18, py + ph / 2 - 28);
    ctx.lineTo(px + pw / 2 + 34, py + ph / 2);
    ctx.lineTo(px + pw / 2 - 18, py + ph / 2 + 28);
    ctx.closePath();
    ctx.fill();
  }
  const shade = ctx.createLinearGradient(0, py + ph - 190, 0, py + ph);
  shade.addColorStop(0, 'rgba(5,7,10,0)');
  shade.addColorStop(1, 'rgba(5,7,10,0.78)');
  ctx.fillStyle = shade;
  ctx.fillRect(px, py + ph - 190, pw, 190);
  ctx.restore();
  ctx.strokeStyle = 'rgba(255,255,255,0.16)';
  ctx.lineWidth = 2;
  roundRect(ctx, px, py, pw, ph, 28);
  ctx.stroke();

  // Duration pill in the panel
  const len = clipLength(clip);
  if (len) {
    ctx.font = '700 20px Segoe UI, Arial, sans-serif';
    const tw = ctx.measureText(len).width + 28;
    ctx.fillStyle = 'rgba(8,12,22,0.8)';
    roundRect(ctx, px + 22, py + ph - 54, tw, 36, 18);
    ctx.fill();
    ctx.fillStyle = '#F4F7FA';
    ctx.textAlign = 'center';
    ctx.fillText(len, px + 22 + tw / 2, py + ph - 30);
    ctx.textAlign = 'left';
  }
  if (clip.isFavorite) {
    ctx.font = '700 20px Segoe UI, Arial, sans-serif';
    const fav = '★ FAVORITE';
    const fw = ctx.measureText(fav).width + 28;
    ctx.fillStyle = 'rgba(8,12,22,0.8)';
    roundRect(ctx, px + pw - fw - 22, py + 22, fw, 38, 19);
    ctx.fill();
    ctx.fillStyle = '#FACC15';
    ctx.textAlign = 'center';
    ctx.fillText(fav, px + pw - fw / 2 - 22, py + 47);
    ctx.textAlign = 'left';
  }

  // Folder + name
  let y = 684;
  const folder = clipFolder(clip);
  if (!opts.hideFolder) {
    ctx.font = '700 20px Segoe UI, Arial, sans-serif';
    const fW = ctx.measureText(folder.toUpperCase()).width + 30;
    ctx.fillStyle = 'rgba(200,241,53,0.12)';
    roundRect(ctx, 76, y - 26, fW, 38, 19);
    ctx.fill();
    ctx.strokeStyle = 'rgba(200,241,53,0.45)';
    ctx.lineWidth = 1.5;
    ctx.stroke();
    ctx.fillStyle = accent;
    ctx.fillText(folder.toUpperCase(), 91, y - 1);
  }

  y += 70;
  ctx.fillStyle = '#F4F7FA';
  ctx.font = '800 46px Segoe UI, Arial, sans-serif';
  const displayName = opts.hideName
    ? (opts.title || clip.title || clip.suggestedTitle || baseClipName(clip))
    : (clip.fileName || opts.title || 'Clip');
  const nameLines = wrapCanvasText(ctx, displayName, W - 152, 2);
  for (const line of nameLines) { ctx.fillText(line, 76, y); y += 54; }

  y += 8;
  const metaParts = [
    opts.hideDate ? '' : fmtDateTime(clipWhen(clip)),
    len,
    opts.hideSize ? '' : fmtBytes(clip.fileSizeBytes || 0)
  ].filter(Boolean);
  if (metaParts.length) {
    ctx.fillStyle = 'rgba(255,255,255,0.68)';
    ctx.font = '500 23px Segoe UI, Arial, sans-serif';
    ctx.fillText(metaParts.join('  ·  '), 76, y);
  }

  y += 48;
  const tags = String(clip.tags || '').split(',').map((t) => t.trim()).filter(Boolean).slice(0, 5);
  if (tags.length) {
    let x = 76;
    ctx.font = '600 19px Segoe UI, Arial, sans-serif';
    for (const tag of tags) {
      const text = `#${tag}`;
      const tw = ctx.measureText(text).width + 24;
      if (x + tw > W - 76) break;
      ctx.fillStyle = 'rgba(255,255,255,0.07)';
      roundRect(ctx, x, y - 24, tw, 36, 18);
      ctx.fill();
      ctx.fillStyle = 'rgba(244,247,250,0.85)';
      ctx.fillText(text, x + 12, y + 1);
      x += tw + 10;
    }
    y += 46;
  }

  const linked = linkText(clip);
  const match = (matches || []).find((m) => String(m.id) === String(clip.matchId || ''));
  const details = [];
  if (linked) details.push(linked);
  if (match) {
    if (match.placement) details.push(`#${match.placement}`);
    if (match.eliminations !== null && match.eliminations !== undefined) details.push(`${match.eliminations} elims`);
  }
  if (details.length) {
    ctx.fillStyle = accent2;
    ctx.font = '600 22px Segoe UI, Arial, sans-serif';
    ctx.fillText(details.join('  ·  '), 76, y);
  }

  // Footer
  ctx.fillStyle = 'rgba(255,255,255,0.09)';
  ctx.fillRect(76, H - 112, W - 152, 2);
  ctx.fillStyle = 'rgba(255,255,255,0.5)';
  ctx.font = '600 19px Segoe UI, Arial, sans-serif';
  ctx.fillText('Made with NEXUS', 76, H - 70);
  ctx.textAlign = 'right';
  ctx.fillStyle = accent;
  ctx.fillText('CLIPS', W - 76, H - 70);
  ctx.textAlign = 'left';
}

export function openClipShareModal({ clip, matches = [] } = {}) {
  if (!clip || !clip.id) { toast('Choose a clip first.', 'warn'); return; }
  const defaultTitle = String(clip.title || clip.suggestedTitle || baseClipName(clip)).trim();
  openModal({
    title: 'Clip Share Card',
    size: 'wide',
    dismissible: true,
    bodyHtml: `
      <div class="studio-wrap clip-share-wrap" id="clip-share-modal">
        <div class="clip-share-layout">
          <canvas class="clip-share-canvas" id="clip-share-canvas" width="1080" height="1080" aria-label="Share card preview"></canvas>
          <div class="clip-share-controls">
            <div class="field">
              <label class="field-label" for="share-title-input">Display title</label>
              <input class="input" id="share-title-input" value="${esc(defaultTitle)}" maxlength="70" autocomplete="off" />
              <div class="field-hint">Shown on the card when the file name is hidden.</div>
            </div>
            <div class="share-privacy-list">
              <label class="studio-toggle"><input type="checkbox" id="share-hide-name" checked /><span>Hide file name</span></label>
              <label class="studio-toggle"><input type="checkbox" id="share-hide-folder" /><span>Hide folder name</span></label>
              <label class="studio-toggle"><input type="checkbox" id="share-hide-date" /><span>Hide date</span></label>
              <label class="studio-toggle"><input type="checkbox" id="share-hide-size" /><span>Hide file size</span></label>
            </div>
            <div class="studio-hint">File paths are never shown on the card.</div>
          </div>
        </div>
        <div class="studio-hint" id="clip-share-hint">Preparing preview…</div>
      </div>`,
    footerHtml: `<button class="btn btn-ghost" id="share-copy-summary" type="button">${icon('copy', 13)}<span>Copy Summary</span></button><button class="btn" id="share-copy" type="button">${icon('copy', 13)}<span>Copy Image</span></button><span style="flex:1"></span><button class="btn" id="share-close" type="button">Close</button><button class="btn btn-primary" id="share-save" type="button">${icon('download', 14)}<span>Save PNG</span></button>`,
    onMount: (el, close) => {
      const canvas = el.querySelector('#clip-share-canvas');
      const hint = el.querySelector('#clip-share-hint');
      const saveBtn = el.querySelector('#share-save');
      const copyImageBtn = el.querySelector('#share-copy');
      const titleInput = el.querySelector('#share-title-input');
      let paintSeq = 0;
      const readOptions = () => ({
        title: String(titleInput?.value || '').trim(),
        hideName: Boolean(el.querySelector('#share-hide-name')?.checked),
        hideFolder: Boolean(el.querySelector('#share-hide-folder')?.checked),
        hideDate: Boolean(el.querySelector('#share-hide-date')?.checked),
        hideSize: Boolean(el.querySelector('#share-hide-size')?.checked)
      });
      const repaint = () => {
        const seq = ++paintSeq;
        const opts = readOptions();
        return paintClipCard(canvas, clip, matches, opts)
          .then(() => { if (seq === paintSeq && hint) hint.textContent = '1080 × 1080 PNG. Ready to save or copy.'; })
          .catch(() => { if (seq === paintSeq && hint) hint.textContent = 'Could not draw the clip card.'; });
      };
      el.querySelector('#share-close')?.addEventListener('click', close);
      titleInput?.addEventListener('input', repaint);
      ['#share-hide-name', '#share-hide-folder', '#share-hide-date', '#share-hide-size'].forEach((sel) => {
        el.querySelector(sel)?.addEventListener('change', repaint);
      });
      repaint();
      copyImageBtn?.addEventListener('click', async () => {
        if (copyImageBtn.disabled) return;
        copyImageBtn.disabled = true;
        try {
          const data = canvas.toDataURL('image/png');
          const res = await invoke('clipboard:copyPng', { data });
          if (res && res.ok === false) throw new Error(res.message || 'Could not copy the clip card image.');
          toast('Clip card image copied to clipboard.', 'ok');
        } catch (err) {
          toast(err?.message || 'Could not copy the clip card image.', 'error');
        }
        copyImageBtn.disabled = false;
      });
      saveBtn?.addEventListener('click', async () => {
        if (saveBtn.disabled) return;
        saveBtn.disabled = true;
        try {
          const data = canvas.toDataURL('image/png');
          const opts = readOptions();
          const base = safeSlug(String(clip.fileName || 'clip').replace(/\.[^.]+$/, ''), 'clip');
          const defaultName = opts.hideName ? 'nexus-clip-card.png' : `${base}-clip-card.png`;
          const res = await invoke('dialog:savePng', { data, defaultName });
          if (res?.cancelled) { /* user closed the save dialog */ }
          else if (res?.ok) { toast(`Clip card saved.${res.path ? ` ${res.path}` : ''}`, 'ok'); }
          else throw new Error(res?.message || 'Could not save the clip card.');
        } catch (err) {
          toast(err?.message || 'Could not save the clip card.', 'error');
        }
        saveBtn.disabled = false;
      });
      el.querySelector('#share-copy-summary')?.addEventListener('click', async () => {
        const opts = readOptions();
        const match = (matches || []).find((m) => String(m.id) === String(clip.matchId || ''));
        const displayName = opts.hideName
          ? (opts.title || clip.title || clip.suggestedTitle || baseClipName(clip))
          : (clip.fileName || 'Clip');
        const lines = [
          displayName,
          opts.hideFolder ? '' : `Folder: ${clipFolder(clip)}`,
          (opts.hideDate || !clipWhen(clip)) ? '' : `Date: ${fmtDateTime(clipWhen(clip))}`,
          lenText(clip) ? `Length: ${lenText(clip)}` : '',
          opts.hideSize ? '' : `Size: ${fmtBytes(clip.fileSizeBytes || 0)}`,
          clip.isFavorite ? 'Favorite: yes' : '',
          clip.tags ? `Tags: ${clip.tags}` : '',
          linkText(clip) ? `Linked: ${linkText(clip)}` : '',
          match?.placement ? `Placement: #${match.placement}` : '',
          (match?.eliminations !== null && match?.eliminations !== undefined) ? `Eliminations: ${match.eliminations}` : ''
        ].filter(Boolean);
        try {
          await invoke('clipboard:copy', { text: lines.join('\n') });
          toast('Clip summary copied to clipboard.', 'ok');
        } catch (err) {
          toast(err?.message || 'Could not copy the summary.', 'error');
        }
      });
    }
  });
}

const lenText = (clip) => clipLength(clip);

// ---------- Auto highlights ----------

export function openHighlightsModal({ clips = [], matches = [], folderName = '', playClip = null, onDone = null } = {}) {
  const list = (Array.isArray(clips) ? clips : []).filter((c) => c && c.id);
  if (list.length === 0) { toast('No clips to rank yet.', 'warn'); return; }
  const matchById = new Map((Array.isArray(matches) ? matches : []).map((m) => [String(m.id), m]));
  const ranked = list.map((c) => {
    const match = c.matchId ? matchById.get(String(c.matchId)) : null;
    let score = 0;
    const reasons = [];
    if (isLinked(c)) { score += 15; reasons.push('Linked'); }
    if (c.isFavorite) { score += 12; reasons.push('Favorite'); }
    if (match) {
      const place = match.placement !== null && match.placement !== undefined ? Number(match.placement) : null;
      if (place === 1 || match.win === true) { score += 32; reasons.push('Win'); }
      else if (place !== null) {
        reasons.push(`#${place}`);
        score += place <= 3 ? 20 : place <= 10 ? 10 : 3;
      }
      const elims = match.eliminations !== null && match.eliminations !== undefined ? Number(match.eliminations) : null;
      if (elims !== null) { reasons.push(`${elims} elims`); score += Math.min(45, Math.max(0, elims) * 3); }
      const assists = match.assists !== null && match.assists !== undefined ? Number(match.assists) : null;
      if (assists !== null && assists > 0) score += Math.min(9, assists);
      const damage = match.damageDealt !== null && match.damageDealt !== undefined ? Number(match.damageDealt) : null;
      if (damage !== null && damage > 0) score += Math.min(10, damage / 250);
    }
    if (String(c.tags || '').trim()) { score += 3; reasons.push('Tagged'); }
    if (String(c.notes || '').trim()) score += 2;
    if (Number(c.durationSeconds) > 0) score += 1;
    return { clip: c, match, score, reasons: reasons.slice(0, 4) };
  }).sort((a, b) => b.score - a.score || String(clipWhen(b.clip)).localeCompare(String(clipWhen(a.clip))));

  const top = ranked.slice(0, 12);
  const picked = new Set(top.slice(0, Math.min(3, top.length)).map((it) => String(it.clip.id)));

  openModal({
    title: `Auto Highlights${folderName ? ` · ${folderName}` : ''}`,
    size: 'wide',
    dismissible: true,
    bodyHtml: `
      <div class="studio-wrap" id="highlights-modal">
        <div class="studio-hint">Ranked by match result, eliminations, favorites, links and tags. Scores use your local match data only.</div>
        <div class="hl-list" id="hl-list"></div>
      </div>`,
    footerHtml: `<button class="btn btn-ghost" id="hl-close" type="button">Close</button><span style="flex:1"></span><button class="btn btn-primary" id="hl-build" type="button">${icon('clips', 14)}<span>Build Montage</span></button>`,
    onMount: (el, close) => {
      const listEl = el.querySelector('#hl-list');
      const buildBtn = el.querySelector('#hl-build');
      const label = buildBtn.querySelector('span');
      const updateBuild = () => {
        buildBtn.disabled = picked.size === 0;
        label.textContent = picked.size > 0 ? `Build Montage (${picked.size})` : 'Build Montage';
      };
      const paint = () => {
        listEl.innerHTML = top.map((it, i) => {
          const c = it.clip;
          return `
            <div class="hl-row" data-id="${esc(c.id)}">
              <label class="hl-check" title="Include in montage"><input type="checkbox" data-hl-pick="${esc(c.id)}" ${picked.has(String(c.id)) ? 'checked' : ''} /><span>${icon('check', 11)}</span></label>
              <span class="hl-rank">#${i + 1}</span>
              <div class="hl-thumb clip-thumb" data-clip-id="${esc(c.id)}"></div>
              <div class="hl-info">
                <div class="hl-name" title="${esc(c.fileName)}">${esc(c.fileName)}</div>
                <div class="hl-reasons">
                  ${it.reasons.map((r) => `<span class="badge badge-cyan">${esc(r)}</span>`).join('')}
                </div>
                <div class="hl-meta">${esc(it.match?.label || linkText(c) || 'No linked match')}${it.match?.sessionName ? ` · ${esc(it.match.sessionName)}` : ''} · ${esc(fmtBytes(c.fileSizeBytes || 0))}</div>
              </div>
              <div class="hl-actions">
                <button class="btn btn-sm hl-play" data-id="${esc(c.id)}" type="button">${icon('play', 13)}<span>Play</span></button>
              </div>
            </div>`;
        }).join('');
        hydrateClipThumbs(listEl, list);
        updateBuild();
      };
      listEl.addEventListener('change', (e) => {
        const cb = e.target.closest('[data-hl-pick]');
        if (!cb) return;
        const id = String(cb.dataset.hlPick);
        if (cb.checked) picked.add(id); else picked.delete(id);
        updateBuild();
      });
      listEl.addEventListener('click', (e) => {
        const btn = e.target.closest('.hl-play');
        if (!btn) return;
        const c = list.find((x) => String(x.id) === String(btn.dataset.id));
        if (!c) return;
        if (typeof playClip === 'function') { close(); playClip(c); }
        else toast('Clip player is not available here.', 'warn');
      });
      el.querySelector('#hl-close')?.addEventListener('click', close);
      buildBtn?.addEventListener('click', () => {
        const chosen = top.filter((it) => picked.has(String(it.clip.id)));
        if (chosen.length === 0) { toast('Select at least one highlight.', 'warn'); return; }
        const chosenClips = chosen.map((it) => it.clip);
        close();
        openMontageModal({
          clips: chosenClips,
          selectedIds: chosenClips.map((c) => c.id),
          folderName: folderName || 'Highlights',
          onDone
        });
      });
      paint();
    }
  });
}

// ---------- Duplicate cleaner ----------

const shortPath = (p) => {
  const s = String(p || '');
  if (s.length <= 74) return s;
  return `…${s.slice(-71)}`;
};

export async function openDuplicatesModal({ onChanged = null } = {}) {
  let data = { groups: [], hiddenCount: 0, hidden: [] };
  let loading = true;
  let error = '';
  let pending = null;
  let recyclePending = null;
  let compareGroups = new Set();
  let canUndo = false;
  let busy = false;

  const modal = openModal({
    title: 'Duplicate Cleaner',
    size: 'wide',
    dismissible: true,
    bodyHtml: `<div class="studio-wrap" id="dup-modal"><div class="dup-body" id="dup-body"><div class="mini-empty">${icon('refresh', 16)}<span>Checking for duplicate copies…</span></div></div></div>`,
    footerHtml: `<button class="btn btn-ghost" id="dup-undo" type="button" hidden title="Undo the last index-only duplicate cleanup">Undo last change</button><span style="flex:1"></span><button class="btn btn-ghost" id="dup-close" type="button">Close</button>`,
    onMount: (el, close) => {
      const body = el.querySelector('#dup-body');
      const undoBtn = el.querySelector('#dup-undo');
      el.querySelector('#dup-close')?.addEventListener('click', close);

      const normalize = (res) => ({
        groups: Array.isArray(res?.groups) ? res.groups : (Array.isArray(res?.duplicates) ? res.duplicates : (Array.isArray(res) ? res : [])),
        hidden: Array.isArray(res?.hidden) ? res.hidden : [],
        hiddenCount: Number(res?.hiddenCount ?? (Array.isArray(res?.hidden) ? res.hidden.length : 0)) || 0
      });

      const syncUndo = () => {
        if (!undoBtn) return;
        undoBtn.hidden = !canUndo;
        undoBtn.disabled = busy;
      };

      const paint = () => {
        syncUndo();
        if (loading) {
          body.innerHTML = `<div class="mini-empty">${icon('refresh', 16)}<span>Checking for duplicate copies…</span></div>`;
          return;
        }
        if (error) {
          body.innerHTML = `<div class="studio-status is-error">${esc(error)}</div><div style="margin-top:10px"><button class="btn btn-sm" id="dup-retry" type="button">Try Again</button></div>`;
          body.querySelector('#dup-retry')?.addEventListener('click', () => load());
          return;
        }
        const groups = data.groups || [];
        const hidden = data.hidden || [];
        const hiddenCount = Math.max(Number(data.hiddenCount) || 0, hidden.length);
        let html = '';
        if (hiddenCount > 0) {
          html += `<div class="dup-hidden-bar"><span>${hiddenCount} hidden cop${hiddenCount === 1 ? 'y is' : 'ies are'} out of the NEXUS index. Files stay on disk.</span><button class="btn btn-xs" id="dup-restore" type="button" ${busy ? 'disabled' : ''}>Restore hidden copies</button></div>`;
          if (hidden.length) {
            html += `<details class="dup-hidden-list"><summary>Show hidden files</summary>${hidden.map((h) => `<div class="dup-hidden-row"><span>${esc(h.fileName || h.FileName || 'Copy')}</span><span class="mono" title="${esc(h.filePath || h.FilePath || '')}">${esc(shortPath(h.filePath || h.FilePath || ''))}</span></div>`).join('')}</details>`;
          }
        }
        if (groups.length === 0) {
          html += `<div class="studio-empty">${icon('check', 20)}<div><div class="studio-empty-title">No duplicate clips in the index</div><div class="studio-hint">Every indexed clip is a single unique video.</div></div></div>`;
        } else {
          html += `<div class="studio-hint">Choose <strong>Keep this copy</strong> to remove extra copies from the NEXUS index only, or use <strong>Move extras to Recycle Bin</strong> after a side-by-side check.</div>`;
          html += groups.map((g, gi) => {
            const copies = Array.isArray(g.copies) ? g.copies : [];
            const primaryId = String(g.primaryClipId || copies[0]?.id || '');
            const hash = String(g.contentHash || '').slice(0, 10);
            const comparing = compareGroups.has(gi);
            const rows = copies.map((c) => {
              const isPrimary = String(c.id) === primaryId;
              const id = String(c.id);
              return `
                <div class="dup-copy ${isPrimary ? 'is-primary' : ''}">
                  <div class="dup-copy-main">
                    <div class="dup-copy-title">
                      <span>${esc(c.folderGroup || 'Ungrouped')}</span>
                      <span class="dup-file">${esc(c.fileName || 'Clip')}</span>
                      ${isPrimary ? '<span class="badge badge-cyan">In index</span>' : '<span class="badge">Extra copy</span>'}
                      ${c.isFavorite ? `<span class="badge badge-volt">${icon('star', 10)}</span>` : ''}
                      ${isLinked(c) ? `<span class="badge">${icon('link', 10)} Linked</span>` : ''}
                    </div>
                    <div class="dup-path mono" title="${esc(c.filePath || '')}">${esc(shortPath(c.filePath || ''))}</div>
                    <div class="dup-copy-meta">${esc(fmtBytes(c.fileSizeBytes || 0))}${clipWhen(c) ? ` · ${esc(fmtDateTime(clipWhen(c)))}` : ''}</div>
                  </div>
                  <div class="dup-copy-actions">
                    <button class="icon-btn dup-copy-path" data-path="${esc(c.filePath || '')}" type="button" title="Copy path">${icon('copy', 13)}</button>
                    <button class="btn btn-xs dup-keep" data-group="${gi}" data-id="${esc(id)}" type="button" ${busy || copies.length <= 1 ? 'disabled' : ''}>Keep this copy</button>
                  </div>
                </div>`;
            }).join('');
            let compareHtml = '';
            if (comparing) {
              const items = copies.slice(0, 2).map((c) => {
                const isPrimary = String(c.id) === primaryId;
                return `
                  <div class="dup-compare-item ${isPrimary ? 'is-primary' : ''}">
                    <video class="dup-compare-video" controls preload="metadata" src="${esc(c.mediaUrl || '')}"></video>
                    <div class="dup-compare-name">${esc(c.folderGroup || 'Ungrouped')} · ${esc(c.fileName || 'Clip')}</div>
                    <div class="dup-compare-meta">${esc(fmtBytes(c.fileSizeBytes || 0))} · ${isPrimary ? 'Kept copy' : 'Extra copy'}</div>
                  </div>`;
              }).join('');
              compareHtml = `
                <div class="dup-compare-panel" data-group="${gi}">
                  <div class="dup-compare-grid">${items}</div>
                  <div class="studio-hint">Side-by-side preview of the copies. Play both to compare before you clean up.</div>
                </div>`;
            }
            let confirmHtml = '';
            if (pending && pending.group === gi) {
              const keep = copies.find((c) => String(c.id) === pending.id);
              const others = copies.length - 1;
              confirmHtml = `
                <div class="dup-confirm">
                  <span>Keep <strong>${esc(keep?.folderGroup || 'this folder')} / ${esc(keep?.fileName || 'this copy')}</strong> and remove ${others} other cop${others === 1 ? 'y' : 'ies'} from the NEXUS index? Files are not deleted.</span>
                  <div class="row-wrap" style="gap:6px">
                    <button class="btn btn-xs btn-ghost dup-cancel" type="button" ${busy ? 'disabled' : ''}>Cancel</button>
                    <button class="btn btn-xs btn-primary dup-confirm-btn" data-group="${gi}" data-id="${esc(pending.id)}" type="button" ${busy ? 'disabled' : ''}>Remove ${others} from index</button>
                  </div>
                </div>`;
            }
            let recycleHtml = '';
            if (recyclePending && recyclePending.group === gi) {
              const kept = copies.find((c) => String(c.id) === primaryId);
              const extras = recyclePending.extras || [];
              recycleHtml = `
                <div class="dup-recycle-confirm" data-group="${gi}">
                  <span>Move ${extras.length} extra cop${extras.length === 1 ? 'y' : 'ies'} (${esc(fmtBytes(recyclePending.totalBytes || 0))}) to the Windows Recycle Bin? Kept copy: <strong>${esc(kept?.folderGroup || 'this folder')} / ${esc(kept?.fileName || 'this copy')}</strong> stays. Extra copies go to the Windows Recycle Bin. The kept copy stays.</span>
                  <div class="row-wrap" style="gap:6px">
                    <button class="btn btn-xs btn-ghost dup-recycle-cancel" type="button" ${busy ? 'disabled' : ''}>Cancel</button>
                    <button class="btn btn-xs btn-danger dup-recycle-confirm-btn" data-group="${gi}" type="button" ${busy ? 'disabled' : ''}>${icon('trash', 11)}<span>Move to Recycle Bin</span></button>
                  </div>
                </div>`;
            }
            return `
              <section class="dup-group" data-group="${gi}">
                <div class="dup-group-head">
                  <span>${copies.length} copies</span>
                  <span class="mono">hash ${esc(hash || '—')}…</span>
                  <div class="dup-group-tools">
                    <button class="btn btn-xs dup-compare" data-group="${gi}" type="button" ${busy ? 'disabled' : ''}>${icon('compare', 11)}<span>${comparing ? 'Hide side-by-side' : 'Compare side by side'}</span></button>
                    <button class="btn btn-xs dup-recycle" data-group="${gi}" type="button" ${busy || copies.length <= 1 ? 'disabled' : ''}>${icon('trash', 11)}<span>Move extras to Recycle Bin</span></button>
                  </div>
                </div>
                ${rows}
                ${compareHtml}
                ${confirmHtml}
                ${recycleHtml}
              </section>`;
          }).join('');
        }
        body.innerHTML = html;
        body.querySelector('#dup-restore')?.addEventListener('click', () => restoreHidden());
        body.querySelectorAll('.dup-copy-path').forEach((btn) => btn.addEventListener('click', async () => {
          try { await invoke('clipboard:copy', { text: btn.dataset.path || '' }); toast('Clip path copied to clipboard.', 'ok'); }
          catch (err) { toast(err?.message || 'Could not copy the path.', 'error'); }
        }));
        body.querySelectorAll('.dup-keep').forEach((btn) => btn.addEventListener('click', () => {
          if (busy) return;
          recyclePending = null;
          pending = { group: Number(btn.dataset.group), id: btn.dataset.id };
          paint();
        }));
        body.querySelector('.dup-cancel')?.addEventListener('click', () => { pending = null; paint(); });
        body.querySelectorAll('.dup-compare').forEach((btn) => btn.addEventListener('click', () => {
          const gi = Number(btn.dataset.group);
          if (compareGroups.has(gi)) compareGroups.delete(gi); else compareGroups.add(gi);
          pending = null;
          recyclePending = null;
          paint();
        }));
        body.querySelectorAll('.dup-recycle').forEach((btn) => btn.addEventListener('click', async () => {
          if (busy) return;
          const gi = Number(btn.dataset.group);
          const group = (data.groups || [])[gi];
          if (!group) return;
          btn.disabled = true;
          try {
            const res = await invoke('clips:recyclePreview', { contentHash: group.contentHash, keepId: group.primaryClipId });
            if (res && res.ok === false) throw new Error(res.message || 'Could not check the duplicate copies.');
            const extras = Array.isArray(res?.extras) ? res.extras : [];
            if (extras.length === 0) { toast('No extra copies are available to move.', 'info'); btn.disabled = false; return; }
            pending = null;
            recyclePending = { group: gi, extras, totalBytes: Number(res?.totalBytes) || extras.reduce((a, x) => a + (Number(x.sizeBytes) || 0), 0) };
            paint();
          } catch (err) {
            toast(err?.message || 'Could not check the duplicate copies.', 'error');
            btn.disabled = false;
          }
        }));
        body.querySelector('.dup-recycle-cancel')?.addEventListener('click', () => { recyclePending = null; paint(); });
        body.querySelector('.dup-recycle-confirm-btn')?.addEventListener('click', async () => {
          if (busy || !recyclePending) return;
          const gi = recyclePending.group;
          const group = (data.groups || [])[gi];
          if (!group) return;
          busy = true;
          paint();
          try {
            const res = await invoke('clips:recycleExtraCopies', { contentHash: group.contentHash, keepId: group.primaryClipId });
            if (res && res.ok === false) throw new Error(res.message || 'Could not move the extra copies to the Recycle Bin.');
            const moved = Number(res?.moved) || 0;
            const failed = Number(res?.failed) || 0;
            const msg = res?.message || `Moved ${moved} extra cop${moved === 1 ? 'y' : 'ies'} to the Windows Recycle Bin${failed ? ` · ${failed} failed` : ''}.`;
            toast(msg, failed ? 'warn' : 'ok', { durationMs: 6000 });
            recyclePending = null;
            compareGroups.delete(gi);
            if (typeof onChanged === 'function') { try { await onChanged(); } catch { } }
            await load(false);
          } catch (err) {
            toast(err?.message || 'Could not move the extra copies to the Recycle Bin.', 'error');
            busy = false;
            paint();
          }
        });
        body.querySelector('.dup-confirm-btn')?.addEventListener('click', async () => {
          const gi = Number(body.querySelector('.dup-confirm-btn').dataset.group);
          const keepId = String(body.querySelector('.dup-confirm-btn').dataset.id);
          const group = (data.groups || [])[gi];
          if (!group || busy) return;
          busy = true;
          paint();
          try {
            const others = (group.copies || []).filter((c) => String(c.id) !== keepId);
            for (const c of others) await invoke('clips:removeFromIndex', { id: c.id });
            toast(`Kept 1 copy. Removed ${others.length} extra cop${others.length === 1 ? 'y' : 'ies'} from the index. Files stay on disk.`, 'ok');
            pending = null;
            canUndo = true;
            if (typeof onChanged === 'function') { try { await onChanged(); } catch { } }
            await load(false);
          } catch (err) {
            toast(err?.message || 'Could not remove the duplicate copies from the index.', 'error');
            busy = false;
            paint();
          }
        });
      };

      const restoreHidden = async (undoMessage = '') => {
        if (busy) return;
        busy = true;
        try {
          const res = await invoke('clips:restoreHidden');
          const n = Number(res?.restored) || Number(data.hiddenCount) || 0;
          toast(undoMessage || `Restored ${n} hidden cop${n === 1 ? 'y' : 'ies'}. Rescan to index them again.`, 'ok');
          canUndo = false;
          if (typeof onChanged === 'function') { try { await onChanged(); } catch { } }
          await load(false);
        } catch (err) {
          busy = false;
          toast(err?.message || 'Could not restore hidden copies.', 'error');
          paint();
        }
      };

      undoBtn?.addEventListener('click', () => restoreHidden('Restored hidden duplicate clips.'));

      const load = async (showSpinner = true) => {
        if (showSpinner) { loading = true; error = ''; paint(); }
        try {
          const res = await invoke('clips:duplicates');
          data = normalize(res);
          loading = false;
          busy = false;
          error = '';
        } catch (err) {
          loading = false;
          busy = false;
          error = err?.message || 'Could not check duplicates.';
        }
        paint();
      };
      load();
    }
  });
  return modal;
}

// ---------- Playlist mode ----------

export function openPlaylistModal({ clips = [], startId = '', title = '', onDone = null } = {}) {
  const baseList = (Array.isArray(clips) ? clips : []).filter((c) => c && c.id && c.mediaUrl);
  if (baseList.length === 0) { toast('No playable clips in this view.', 'warn'); return; }
  const startIndex = Math.max(0, baseList.findIndex((c) => String(c.id) === String(startId || '')));
  const modalTitle = title || `Playlist · ${baseList.length} clip${baseList.length === 1 ? '' : 's'}`;
  openModal({
    title: modalTitle,
    size: 'video',
    dismissible: true,
    bodyHtml: `
      <div class="pl-wrap" id="pl-modal">
        <div class="pl-stage">
          <video class="video-player pl-video" id="pl-video" controls playsinline preload="metadata"></video>
          <div class="pl-finished" id="pl-finished" hidden>
            <div class="pl-finished-icon">${icon('check', 22)}</div>
            <div class="pl-finished-title">Playlist finished</div>
            <button class="btn btn-primary btn-sm" id="pl-replay" type="button">${icon('refresh', 13)}<span>Replay</span></button>
          </div>
        </div>
        <div class="pl-info">
          <div class="pl-info-main">
            <div class="pl-title" id="pl-title"></div>
            <div class="pl-meta" id="pl-meta"></div>
          </div>
          <span class="pl-counter" id="pl-counter">1 / ${baseList.length}</span>
        </div>
        <div class="pl-controls">
          <div class="row-wrap" style="gap:6px">
            <button class="btn btn-sm" id="pl-prev" type="button" title="Previous clip (Left / P)"><span class="pl-flip-icon">${icon('arrowRight', 13)}</span><span>Prev</span></button>
            <button class="btn btn-sm" id="pl-next" type="button" title="Next clip (Right / N)"><span>Next</span>${icon('arrowRight', 13)}</button>
          </div>
          <div class="row-wrap" style="gap:6px">
            <button class="btn btn-sm" id="pl-shuffle" type="button" aria-pressed="false" title="Shuffle order">${icon('refresh', 13)}<span>Shuffle</span></button>
            <button class="btn btn-sm btn-cyan" id="pl-autoplay" type="button" aria-pressed="true" title="Play the next clip automatically">${icon('play', 13)}<span>Autoplay</span></button>
            <label class="pl-speed-wrap"><span>Speed</span><select class="select pl-speed" id="pl-speed" aria-label="Playback speed"><option value="0.5">0.5×</option><option value="1" selected>1×</option><option value="1.5">1.5×</option><option value="2">2×</option></select></label>
          </div>
        </div>
        <div class="pl-hint">Keyboard: Space play/pause · ← or P previous · → or N next · Esc close</div>
      </div>`,
    footerHtml: `<button class="btn btn-ghost" id="pl-close" type="button">Close</button>`,
    onMount: (el, close) => {
      const video = el.querySelector('#pl-video');
      const titleEl = el.querySelector('#pl-title');
      const metaEl = el.querySelector('#pl-meta');
      const counterEl = el.querySelector('#pl-counter');
      const finishedEl = el.querySelector('#pl-finished');
      const shuffleBtn = el.querySelector('#pl-shuffle');
      const autoplayBtn = el.querySelector('#pl-autoplay');
      const speedSel = el.querySelector('#pl-speed');
      const prevBtn = el.querySelector('#pl-prev');
      const nextBtn = el.querySelector('#pl-next');

      let order = baseList.slice();
      let idx = startIndex;
      let currentClip = order[idx];
      let shuffle = false;
      let autoplay = true;
      let speed = 1;
      let cleaned = false;

      const updateInfo = () => {
        counterEl.textContent = `${idx + 1} / ${order.length}`;
        titleEl.textContent = currentClip?.fileName || 'Clip';
        metaEl.textContent = currentClip
          ? [clipFolder(currentClip), clipWhen(currentClip) ? fmtDateTime(clipWhen(currentClip)) : '', clipLength(currentClip), linkText(currentClip)].filter(Boolean).join(' · ')
          : '';
      };
      const showFinished = () => {
        try { video.pause(); } catch { }
        finishedEl.hidden = false;
      };
      const hideFinished = () => { finishedEl.hidden = true; };
      const load = (shouldPlay = true) => {
        if (!currentClip) return;
        hideFinished();
        video.src = currentClip.mediaUrl;
        video.playbackRate = speed;
        updateInfo();
        try { video.load(); } catch { }
        if (shouldPlay) {
          const p = video.play();
          if (p && typeof p.catch === 'function') p.catch(() => { });
        }
      };
      const goNext = () => {
        if (idx >= order.length - 1) { showFinished(); return; }
        idx += 1;
        currentClip = order[idx];
        load(true);
      };
      const goPrev = () => {
        hideFinished();
        if (idx <= 0) { idx = 0; }
        else idx -= 1;
        currentClip = order[idx];
        load(true);
      };
      const setToggle = (btn, on) => {
        btn.classList.toggle('btn-cyan', on);
        btn.setAttribute('aria-pressed', on ? 'true' : 'false');
      };
      const toggleShuffle = () => {
        shuffle = !shuffle;
        if (shuffle) {
          const others = baseList.filter((c) => String(c.id) !== String(currentClip.id));
          for (let i = others.length - 1; i > 0; i--) {
            const j = Math.floor(Math.random() * (i + 1));
            [others[i], others[j]] = [others[j], others[i]];
          }
          order = [currentClip, ...others];
          idx = 0;
        } else {
          order = baseList.slice();
          idx = Math.max(0, baseList.findIndex((c) => String(c.id) === String(currentClip.id)));
        }
        setToggle(shuffleBtn, shuffle);
        updateInfo();
      };
      const toggleAutoplay = () => {
        autoplay = !autoplay;
        setToggle(autoplayBtn, autoplay);
      };

      video.addEventListener('ended', () => {
        if (autoplay && idx < order.length - 1) goNext();
        else if (idx >= order.length - 1) showFinished();
      });
      video.addEventListener('loadedmetadata', () => {
        try { video.playbackRate = speed; } catch { }
      });
      prevBtn.addEventListener('click', goPrev);
      nextBtn.addEventListener('click', goNext);
      shuffleBtn.addEventListener('click', toggleShuffle);
      autoplayBtn.addEventListener('click', toggleAutoplay);
      speedSel.addEventListener('change', () => {
        speed = Number(speedSel.value) || 1;
        try { video.playbackRate = speed; } catch { }
      });
      el.querySelector('#pl-replay')?.addEventListener('click', () => {
        idx = 0;
        currentClip = order[0];
        hideFinished();
        load(true);
      });
      el.querySelector('#pl-close')?.addEventListener('click', () => { closeModal(true); });

      const onKey = (e) => {
        if (!document.getElementById('pl-modal') || document.getElementById('modal-backdrop')?.classList.contains('hidden')) {
          cleanup();
          return;
        }
        if (e.key === 'Escape') {
          e.preventDefault();
          e.stopPropagation();
          closeModal(true);
          return;
        }
        if (e.ctrlKey || e.metaKey || e.altKey) return;
        const target = e.target;
        if (target && (target.tagName === 'INPUT' || target.tagName === 'TEXTAREA' || target.tagName === 'SELECT' || target.isContentEditable)) return;
        const key = String(e.key || '').toLowerCase();
        if (e.code === 'Space' || e.key === ' ') {
          e.preventDefault();
          e.stopPropagation();
          if (video.paused) { const p = video.play(); if (p?.catch) p.catch(() => { }); }
          else video.pause();
        } else if (e.key === 'ArrowRight' || key === 'n') {
          e.preventDefault();
          e.stopPropagation();
          goNext();
        } else if (e.key === 'ArrowLeft' || key === 'p') {
          e.preventDefault();
          e.stopPropagation();
          goPrev();
        }
      };
      const observer = new MutationObserver(() => {
        if (!document.getElementById('pl-modal')) cleanup();
      });
      const cleanup = () => {
        if (cleaned) return;
        cleaned = true;
        document.removeEventListener('keydown', onKey, true);
        try { observer.disconnect(); } catch { }
      };
      observer.observe(document.getElementById('modal-container'), { childList: true, subtree: true });
      document.addEventListener('keydown', onKey, true);

      setToggle(shuffleBtn, false);
      setToggle(autoplayBtn, true);
      load(true);
    }
  });
}
