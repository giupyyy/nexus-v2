import { invoke } from './bridge.js';
import { icon } from './icons.js';
import { esc, fmtDateTime, fmtDuration, openModal, toast } from './ui.js';

const timeSourceText = (clip) => clip?.timeSource === 'manual'
  ? 'Manual time'
  : clip?.timeSource === 'video' ? 'Video time' : 'File time';

const relationText = (c) => {
  if (!c) return '';
  if (c.relation === 'overlaps') {
    return Number(c.overlapSeconds) > 0
      ? `Overlaps ${fmtDuration(c.overlapSeconds)}`
      : 'Starts inside replay';
  }
  if (c.relation === 'before') return `Starts ${fmtDuration(c.gapSeconds || 0)} before replay`;
  if (c.relation === 'after') return `Starts ${fmtDuration(c.gapSeconds || 0)} after replay`;
  return 'No clip time';
};

// A top suggestion is high-confidence when the clip starts inside the replay
// time (or overlaps it) with a small gap.
const highConfidenceCandidate = (candidates) => {
  const top = Array.isArray(candidates) && candidates.length > 0 ? candidates[0] : null;
  if (!top || top.relation !== 'overlaps') return null;
  if (top.gapSeconds !== null && top.gapSeconds !== undefined && Number(top.gapSeconds) > 120) return null;
  return top;
};

const pickDefaultCandidate = (candidates) => {
  if (!Array.isArray(candidates) || candidates.length === 0) return '';
  const current = candidates.find((c) => c && c.isCurrent);
  if (current) return String(current.targetId);
  const overlap = candidates.find((c) => c && c.relation === 'overlaps');
  if (overlap) return String(overlap.targetId);
  return String(candidates[0].targetId || '');
};

export function openReviewQueueModal({ clips = [], onDone = null } = {}) {
  const items = (Array.isArray(clips) ? clips : []).filter((c) => c && c.needsReview);
  const cache = new Map();
  let index = 0;
  let busy = false;
  let selectedTarget = '';
  let rootEl = null;
  let closeFn = null;
  let modalOpen = true;
  let loadToken = 0;
  let prefetchRunning = false;

  const notifyDone = () => {
    if (typeof onDone !== 'function') return;
    try {
      const res = onDone();
      if (res && typeof res.catch === 'function') res.catch(() => { });
    } catch { }
  };

  const isAlive = () => modalOpen && Boolean(rootEl) && rootEl.isConnected;

  const loadCandidates = async (clipId) => {
    if (!clipId) return [];
    if (cache.has(clipId)) return cache.get(clipId);
    try {
      const res = await invoke('clips:candidates', { id: clipId });
      const list = Array.isArray(res)
        ? res
        : (Array.isArray(res?.candidates) ? res.candidates : []);
      cache.set(clipId, list);
      return list;
    } catch {
      cache.set(clipId, []);
      return [];
    }
  };

  const autoCount = () => items.reduce((count, item) => (
    highConfidenceCandidate(cache.get(item.id) || []) ? count + 1 : count
  ), 0);

  const refreshAutoButton = () => {
    const btn = rootEl?.querySelector('#rq-auto');
    if (!btn) return;
    const count = autoCount();
    const span = btn.querySelector('span');
    if (span) span.textContent = `Apply high-confidence links (${count})`;
    btn.disabled = busy || count === 0;
  };

  const refreshLinkButton = () => {
    const btn = rootEl?.querySelector('#rq-link');
    if (!btn) return;
    const item = items[index];
    const hasChoice = Boolean(item && selectedTarget);
    btn.disabled = busy || !hasChoice;
  };

  const paint = () => {
    if (!rootEl || !rootEl.isConnected) return;
    if (items.length === 0) {
      rootEl.innerHTML = `
        <div class="rq-empty">
          <div class="rq-empty-icon">${icon('check', 24)}</div>
          <div class="rq-empty-title">Nothing to review — all clips look good.</div>
          <div class="rq-hint">Close this window to go back to your clips.</div>
        </div>`;
      return;
    }
    const item = items[index] || items[0];
    const cached = cache.get(item.id);
    const loading = !Array.isArray(cached);
    const candidates = Array.isArray(cached) ? cached : [];
    const primaryName = String(item.title || item.suggestedTitle || '').trim() || item.fileName;
    const showFileSub = Boolean(primaryName !== item.fileName);
    const when = item.recordedAtUtc || item.modifiedAtUtc || item.createdAtUtc || '';
    const length = Number(item.durationSeconds) > 0 ? fmtDuration(item.durationSeconds) : '';
    const reasons = Array.isArray(item.highlightReasons) ? item.highlightReasons : [];
    const score = Number(item.highlightScore) || 0;
    const progressText = `Clip ${index + 1} of ${items.length} · ${items.length} left`;
    const auto = autoCount();
    const candidateRows = candidates.slice(0, 8).map((c) => {
      const value = String(c.targetId || '');
      const checked = value === String(selectedTarget);
      return `
        <label class="rq-candidate ${checked ? 'is-selected' : ''} ${c.isCurrent ? 'is-current' : ''}">
          <input type="radio" name="rq-candidate" value="${esc(value)}" ${checked ? 'checked' : ''} ${busy ? 'disabled' : ''} />
          <span class="rq-candidate-main">
            <span class="rq-candidate-title">
              <span>${esc(c.label || 'Replay')}</span>
              <span class="badge">${c.targetType === 'tracked' ? 'Tracked match' : 'Replay'}</span>
              ${c.isCurrent ? '<span class="badge badge-cyan">Current link</span>' : ''}
            </span>
            <span class="rq-candidate-meta">
              ${c.sessionName ? `${esc(c.sessionName)} · ` : ''}${esc(fmtDateTime(c.startUtc))} – ${esc(fmtDateTime(c.endUtc))} · ${esc(fmtDuration(c.durationSeconds))} · ${esc(relationText(c))}
            </span>
          </span>
        </label>`;
    }).join('');
    rootEl.innerHTML = `
      <div class="rq-head">
        <div class="rq-progress" id="rq-progress">${esc(progressText)}</div>
        <div class="rq-nav">
          <button class="btn btn-xs" id="rq-prev" type="button" ${index <= 0 || busy ? 'disabled' : ''}><span class="rq-prev-icon">${icon('arrowRight', 11)}</span><span>Previous</span></button>
          <button class="btn btn-xs" id="rq-skip" type="button" ${busy ? 'disabled' : ''}>Skip</button>
          <button class="btn btn-xs" id="rq-next" type="button" ${index >= items.length - 1 || busy ? 'disabled' : ''}><span>Next</span>${icon('arrowRight', 11)}</button>
        </div>
      </div>
      <div class="rq-card">
        <div class="rq-preview-col">
          ${item.mediaUrl
            ? `<video class="rq-video" controls preload="metadata" src="${esc(item.mediaUrl)}"></video>`
            : `<div class="rq-no-video">${icon('clips', 20)}<span>No preview</span></div>`}
        </div>
        <div class="rq-info-col">
          <div class="rq-title">${esc(primaryName)}</div>
          ${showFileSub ? `<div class="rq-filename mono">${esc(item.fileName)}</div>` : ''}
          <div class="rq-meta">
            <span class="badge">${icon('folder', 10)} ${esc(item.folderGroup || 'Ungrouped')}</span>
            <span class="clip-time-tag is-${item.timeSource === 'manual' ? 'manual' : item.timeSource === 'video' ? 'video' : 'file'}">${esc(timeSourceText(item))}</span>
            ${when ? `<span>${esc(fmtDateTime(when))}</span>` : ''}
            ${length ? `<span>${esc(length)}</span>` : ''}
            ${score > 0 ? `<span class="badge cl-highlight-badge" title="${esc(reasons.join(', '))}">${icon('sparkles', 10)} ${Math.round(score)}</span>` : ''}
          </div>
          ${item.reviewReason ? `<div class="rq-reason">${icon('info', 13)}<span>${esc(item.reviewReason)}</span></div>` : ''}
          ${item.tags ? `<div class="rq-tags"><span class="rq-tags-label">Tags</span><span>${esc(item.tags)}</span></div>` : ''}
          ${item.suggestedTitle ? `<div class="rq-suggested-title">Smart title: <strong>${esc(item.suggestedTitle)}</strong></div>` : ''}
        </div>
      </div>
      <div class="rq-candidates-head">
        <span>Suggested replays by time</span>
        ${loading ? '<span class="rq-loading-inline">Loading…</span>' : ''}
      </div>
      <div class="rq-candidates" id="rq-candidates">
        ${loading
          ? `<div class="rq-loading">${icon('refresh', 14)}<span>Loading replay times…</span></div>`
          : candidates.length === 0
            ? `<div class="rq-empty-inline">No replay times found. You can link manually from Manage.</div>`
            : candidateRows}
      </div>
      <div class="rq-actions">
        <button class="btn btn-primary" id="rq-link" type="button" ${busy || !selectedTarget ? 'disabled' : ''}>${icon('link', 13)}<span>Link selected replay</span></button>
        <button class="btn" id="rq-auto" type="button" ${busy || auto === 0 ? 'disabled' : ''}>${icon('sparkles', 13)}<span>Apply high-confidence links (${auto})</span></button>
        <span class="rq-skip-note">Skip keeps this clip in the queue.</span>
      </div>`;
  };

  const ensureCurrent = async () => {
    const token = ++loadToken;
    const item = items[index];
    if (!item) { paint(); return; }
    if (!cache.has(item.id)) paint();
    const candidates = await loadCandidates(item.id);
    if (!isAlive() || token !== loadToken) return;
    if (!items[index] || items[index].id !== item.id) return;
    if (!selectedTarget || !candidates.some((c) => String(c.targetId) === String(selectedTarget))) {
      selectedTarget = pickDefaultCandidate(candidates);
    }
    paint();
  };

  const goTo = (nextIndex) => {
    if (items.length === 0) { paint(); return; }
    index = Math.max(0, Math.min(nextIndex, items.length - 1));
    const item = items[index];
    selectedTarget = pickDefaultCandidate(cache.get(item.id) || []);
    paint();
    ensureCurrent();
  };

  const prefetchAll = async () => {
    if (prefetchRunning) return;
    prefetchRunning = true;
    try {
      for (const item of [...items]) {
        if (!isAlive()) return;
        if (!cache.has(item.id)) await loadCandidates(item.id);
      }
      if (isAlive() && !busy) {
        refreshAutoButton();
        refreshLinkButton();
      }
    } finally {
      prefetchRunning = false;
    }
  };

  const closeReview = () => {
    notifyDone();
    modalOpen = false;
    if (typeof closeFn === 'function') closeFn();
  };

  const linkCurrent = async () => {
    if (busy) return;
    const clip = items[index];
    if (!clip) return;
    const candidates = cache.get(clip.id) || [];
    const cand = candidates.find((c) => String(c.targetId) === String(selectedTarget));
    if (!cand) { toast('Choose a suggested replay first.', 'warn'); return; }
    busy = true;
    paint();
    try {
      await invoke('clips:update', {
        id: clip.id,
        matchId: cand.targetId,
        unlink: false,
        isFavorite: Boolean(clip.isFavorite),
        tags: clip.tags || '',
        notes: clip.notes || ''
      });
      items.splice(index, 1);
      if (index >= items.length) index = Math.max(0, items.length - 1);
      selectedTarget = '';
      toast(`Linked clip to ${cand.label}.`, 'ok');
      notifyDone();
      busy = false;
      if (items.length === 0) { closeReview(); return; }
      goTo(index);
    } catch (err) {
      busy = false;
      toast(err?.message || 'Could not link the clip.', 'error');
      if (isAlive()) paint();
    }
  };

  const autoApply = async () => {
    if (busy) return;
    const snapshot = [...items];
    if (snapshot.length === 0) return;
    busy = true;
    paint();
    let linked = 0;
    let failed = 0;
    try {
      for (const clip of snapshot) {
        if (!items.some((it) => it.id === clip.id)) continue;
        const candidates = await loadCandidates(clip.id);
        const top = highConfidenceCandidate(candidates);
        if (!top) continue;
        try {
          await invoke('clips:update', {
            id: clip.id,
            matchId: top.targetId,
            unlink: false,
            isFavorite: Boolean(clip.isFavorite),
            tags: clip.tags || '',
            notes: clip.notes || ''
          });
          linked += 1;
          const pos = items.findIndex((it) => it.id === clip.id);
          if (pos >= 0) items.splice(pos, 1);
        } catch {
          failed += 1;
        }
      }
    } finally {
      busy = false;
    }
    if (linked > 0) {
      notifyDone();
      toast(`Linked ${linked} clip${linked === 1 ? '' : 's'} with high-confidence suggestions.${failed > 0 ? ` ${failed} failed.` : ''}`, failed > 0 ? 'warn' : 'ok');
    } else if (failed > 0) {
      toast(`Could not link ${failed} clip${failed === 1 ? '' : 's'}.`, 'error');
    } else {
      toast('No high-confidence links left.', 'info');
    }
    if (!isAlive()) return;
    if (items.length === 0) { closeReview(); return; }
    if (index >= items.length) index = items.length - 1;
    goTo(index);
  };

  openModal({
    title: 'Review Queue',
    size: 'wide',
    bodyHtml: `<div id="review-queue-modal" class="rq-wrap"><div class="rq-loading">${icon('refresh', 14)}<span>Loading review queue…</span></div></div>`,
    footerHtml: `<button class="btn btn-ghost" id="rq-close" type="button">Close</button>`,
    onMount: (el, close) => {
      closeFn = close;
      rootEl = el.querySelector('#review-queue-modal');
      el.querySelector('#rq-close')?.addEventListener('click', closeReview);

      rootEl?.addEventListener('click', (e) => {
        const target = e.target instanceof Element ? e.target : null;
        if (!target) return;
        if (target.closest('#rq-prev')) {
          if (busy || index <= 0) return;
          goTo(index - 1);
          return;
        }
        if (target.closest('#rq-next')) {
          if (busy || index >= items.length - 1) return;
          goTo(index + 1);
          return;
        }
        if (target.closest('#rq-skip')) {
          if (busy) return;
          if (index >= items.length - 1) closeReview();
          else goTo(index + 1);
          return;
        }
        if (target.closest('#rq-link')) { linkCurrent(); return; }
        if (target.closest('#rq-auto')) { autoApply(); }
      });

      rootEl?.addEventListener('change', (e) => {
        const input = e.target;
        if (!(input instanceof HTMLInputElement) || input.name !== 'rq-candidate') return;
        selectedTarget = input.value;
        rootEl?.querySelectorAll('.rq-candidate').forEach((row) => {
          const radio = row.querySelector('input[name="rq-candidate"]');
          row.classList.toggle('is-selected', Boolean(radio && radio.checked));
        });
        refreshLinkButton();
      });

      if (items.length === 0) {
        paint();
        return;
      }
      const first = items[0];
      selectedTarget = pickDefaultCandidate(cache.get(first.id) || []);
      paint();
      ensureCurrent();
      prefetchAll();
    }
  });
}
