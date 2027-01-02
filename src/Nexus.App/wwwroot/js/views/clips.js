import { invoke, on } from '../bridge.js';
import { icon } from '../icons.js';
import { esc, fmtBytes, fmtDateTime, fmtDuration, emptyState, openModal, toast } from '../ui.js';
import { hydrateClipThumbs } from '../clip-thumbs.js';
import { openTopPlaysModal } from '../top-plays.js';
import { openObsSettingsModal } from '../obs-settings.js';
import { openMontageModal, openTrimModal, openClipShareModal, openHighlightsModal, openDuplicatesModal, openPlaylistModal, openExportQueueModal, initExportQueueWatcher } from '../clip-studio.js';
import { openReviewQueueModal } from '../clip-review.js';

let activeClipsRefresh = null;
let clipsChangedBound = false;
let clipsChangedTimer = 0;

function bindClipsChanged() {
  if (clipsChangedBound) return;
  clipsChangedBound = true;
  try {
    on('clips:changed', () => {
      clearTimeout(clipsChangedTimer);
      clipsChangedTimer = setTimeout(() => {
        if (typeof activeClipsRefresh === 'function') {
          Promise.resolve(activeClipsRefresh()).catch(() => { });
        }
      }, 800);
    });
  } catch { }
}

const scissorsIcon = '<svg viewBox="0 0 24 24" width="13" height="13" fill="none" stroke="currentColor" stroke-width="1.85" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><circle cx="6" cy="6" r="3"/><circle cx="6" cy="18" r="3"/><path d="M8.1 8.1 20 20M8.1 15.9 20 4"/></svg>';

const folderOf = (c) => String(c?.folderGroup || '').trim() || 'Ungrouped';

const extractCovers = (res) => {
  if (!res || typeof res !== 'object' || Array.isArray(res)) return null;
  const wrapped = res.covers && typeof res.covers === 'object' && !Array.isArray(res.covers);
  const src = wrapped ? res.covers : res;
  const out = {};
  for (const [key, value] of Object.entries(src)) {
    if (typeof value === 'string' && value.trim()) out[key] = value.trim();
  }
  if (wrapped) return out;
  const keys = Object.keys(src);
  if (keys.length === 0) return null;
  if (keys.every((key) => ['ok', 'success', 'message', 'cancelled'].includes(key))) return null;
  return out;
};

const formatDateRange = (times) => {
  const dates = times.map((t) => new Date(t)).filter((d) => !Number.isNaN(d.getTime())).sort((a, b) => a - b);
  if (dates.length === 0) return '';
  const fmt = (d) => d.toLocaleDateString(undefined, { month: 'short', day: 'numeric', year: 'numeric' });
  const first = fmt(dates[0]);
  const last = fmt(dates[dates.length - 1]);
  return first === last ? first : `${first} – ${last}`;
};

const toLocalInputValue = (iso) => {
  if (!iso) return '';
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return '';
  const pad = (n) => String(n).padStart(2, '0');
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}T${pad(d.getHours())}:${pad(d.getMinutes())}:${pad(d.getSeconds())}`;
};

const timeSourceText = (clip) => clip.timeSource === 'manual'
  ? 'Manual time'
  : clip.timeSource === 'video' ? 'Video time' : 'File time';

const timeSourceClass = (clip) => clip.timeSource === 'manual'
  ? 'manual'
  : clip.timeSource === 'video' ? 'video' : 'file';

const relationText = (c) => {
  if (c.relation === 'overlaps') {
    return Number(c.overlapSeconds) > 0
      ? `Overlaps ${fmtDuration(c.overlapSeconds)}`
      : 'Starts inside replay';
  }
  if (c.relation === 'before') return `Starts ${fmtDuration(c.gapSeconds || 0)} before replay`;
  if (c.relation === 'after') return `Starts ${fmtDuration(c.gapSeconds || 0)} after replay`;
  return 'No clip time';
};

export async function renderClips(root, ctx, options = {}) {
  bindClipsChanged();
  let viewActive = true;
  let [clips, matches, obs, coversLoaded] = await Promise.all([
    invoke('clips:list'),
    invoke('matches:list'),
    invoke('obs:status').catch(() => null),
    invoke('clips:folderCovers').catch(() => null)
  ]);

  let search = options?.search || '';
  let favOnly = false;
  let reviewOnly = false;
  let scanning = false;
  let searchTimer = 0;
  let activeFolder = null;
  let folderCovers = extractCovers(coversLoaded) || {};
  let selectedIds = new Set();
  let selectMode = false;
  let bulkTagOpen = false;
  let bulkConfirmRemove = false;
  let undo = null;
  let undoTimer = 0;

  const armUndoTimer = () => {
    clearTimeout(undoTimer);
    if (!undo) return;
    const current = undo;
    undoTimer = setTimeout(() => {
      if (undo === current) {
        undo = null;
        root.querySelector('#cl-undo-bar')?.remove();
      }
    }, 15000);
  };
  const setUndo = (next) => {
    undo = next;
    armUndoTimer();
  };

  const render = () => {
    const searchWasFocused = document.activeElement?.id === 'cl-search';
    const caret = searchWasFocused ? { start: document.activeElement.selectionStart, end: document.activeElement.selectionEnd } : null;
    const clipWhen = (c) => c.recordedAtUtc || c.modifiedAtUtc || c.createdAtUtc || '';
    const clipLength = (c) => Number(c.durationSeconds) > 0 ? fmtDuration(c.durationSeconds) : '';
    const isLinked = (c) => Boolean(c.matchId || c.trackedMatchId || c.sessionId);
    const linkText = (c) => c.matchLabel || c.trackedMatchLabel || (c.sessionName ? `Session · ${c.sessionName}` : '');
    const isSuggested = (c) => !isLinked(c) && Boolean(c.suggestedMatchId || c.suggestedTrackedMatchId || c.suggestedSessionId);
    const allFolderMap = new Map();
    for (const c of clips) {
      const key = folderOf(c);
      if (!allFolderMap.has(key)) allFolderMap.set(key, []);
      allFolderMap.get(key).push(c);
    }
    if (activeFolder && !allFolderMap.has(activeFolder)) activeFolder = null;
    const folderEntries = [...allFolderMap.entries()]
      .map(([folder, list]) => {
        const sorted = [...list].sort((a, b) => String(clipWhen(b)).localeCompare(String(clipWhen(a))));
        const chosenId = String(folderCovers[folder] || '');
        const cover = sorted.find((c) => String(c.id) === chosenId) || sorted[0];
        const linked = list.filter(isLinked).length;
        return {
          folder,
          clips: sorted,
          cover,
          linked,
          unlinked: list.length - linked,
          review: list.filter((c) => c.needsReview).length,
          totalBytes: list.reduce((sum, c) => sum + (Number(c.fileSizeBytes) || 0), 0),
          dateRange: formatDateRange(list.map(clipWhen).filter(Boolean))
        };
      })
      .sort((a, b) => a.folder.localeCompare(b.folder, undefined, { sensitivity: 'base' }));
    const activeEntry = folderEntries.find((entry) => entry.folder === activeFolder) || null;
    const folderClips = activeEntry ? activeEntry.clips : [];
    const filtered = folderClips.filter((c) => {
      if (favOnly && !c.isFavorite) return false;
      if (reviewOnly && !c.needsReview) return false;
      if (search) {
        const q = search.toLowerCase();
        if (!`${c.fileName} ${c.title || ''} ${c.suggestedTitle || ''} ${c.folderGroup} ${c.tags} ${linkText(c)}`
          .toLowerCase().includes(q)) return false;
      }
      return true;
    });
    const suggestedCount = clips.filter(isSuggested).length;
    const reviewCount = clips.filter((c) => c.needsReview).length;
    const activeFolderInfo = activeEntry;
    const summaryCount = activeFolder ? folderClips.length : clips.length;
    const summaryLinked = activeFolder ? (activeFolderInfo?.linked || 0) : clips.filter(isLinked).length;
    const selectedCount = selectedIds.size;
    const selectedInView = filtered.filter((c) => selectedIds.has(String(c.id)));

    root.innerHTML = `
      <div class="stack-16 clips-page ${selectMode && activeFolder ? 'is-selecting' : ''}">
        ${undo ? `<div id="cl-undo-bar" class="cl-undo-bar" role="status">
          <span class="cl-undo-text" id="cl-undo-text">${esc(undo.text || 'Action applied.')}</span>
          <div class="row-wrap" style="gap:6px">
            <button class="btn btn-xs btn-cyan" id="cl-undo-btn" type="button">Undo</button>
            <button class="btn btn-xs btn-ghost" id="cl-undo-dismiss" type="button" aria-label="Dismiss undo">${icon('close', 11)}</button>
          </div>
        </div>` : ''}
        <div class="clips-overview">
          <div class="clips-summary">
            <span><strong>${summaryCount}</strong> clip${summaryCount === 1 ? '' : 's'}</span>
            ${activeFolder ? '' : `<span><strong>${folderEntries.length}</strong> folder${folderEntries.length === 1 ? '' : 's'}</span>`}
            <span><strong>${summaryLinked}</strong> linked</span>
            ${obs?.enabled ? '<span class="clips-summary-ok">OBS on</span>' : ''}
            ${suggestedCount > 0 ? `<span class="clips-summary-accent">${suggestedCount} suggested link${suggestedCount === 1 ? '' : 's'}</span>` : ''}
            ${reviewCount > 0 ? `<span class="clips-summary-warn">${reviewCount} need${reviewCount === 1 ? 's' : ''} review</span>` : ''}
          </div>
          ${activeFolder ? `<div class="clip-gallery-head">
            <div class="row-wrap clip-gallery-title-row">
              <button class="btn btn-sm clips-back" id="cl-back-folders" type="button">${icon('arrowRight', 13)}<span>All folders</span></button>
              <span class="clip-gallery-divider" aria-hidden="true"></span>
              <span class="clip-folder-icon">${icon('folder', 17)}</span>
              <h2 class="clip-gallery-title">${esc(activeFolder)}</h2>
              <span class="clip-folder-count">${folderClips.length}</span>
            </div>
            <span class="clip-folder-linked">${activeFolderInfo?.linked || 0} linked</span>
          </div>` : ''}
          <div class="clips-toolbar">
            ${activeFolder ? `<input class="input clips-search" id="cl-search" value="${esc(search)}" placeholder="Search ${esc(activeFolder)} clips…" />
            <div class="row-wrap clips-filter-actions">
              <button class="btn btn-sm ${favOnly ? 'btn-cyan' : ''}" id="cl-fav" type="button" aria-pressed="${favOnly}">${icon('star', 13)}<span>Favorites</span></button>
              <button class="btn btn-sm ${reviewOnly ? 'btn-cyan' : ''}" id="cl-review" type="button" aria-pressed="${reviewOnly}" title="Clips with weak file time or old automatic links that need a check">${icon('info', 13)}<span>Needs review (${activeFolderInfo?.review || 0})</span></button>
              ${suggestedCount > 0 ? `<button class="btn btn-sm btn-cyan" id="cl-autolink" type="button">${icon('link', 14)}<span>Auto-Link (${suggestedCount})</span></button>` : ''}
              <span class="clip-toolbar-sep" aria-hidden="true"></span>
              <button class="btn btn-sm ${selectMode ? 'btn-cyan' : ''}" id="cl-select-toggle" type="button" aria-pressed="${selectMode}" title="Select several clips">${icon('check', 13)}<span>Select</span></button>
              <button class="btn btn-sm" id="cl-play-all" type="button" title="Play clips in a row">${icon('play', 13)}<span>${selectedCount > 0 ? `Play Selected (${selectedCount})` : 'Play All'}</span></button>
              <button class="btn btn-sm" id="cl-montage" type="button" title="Join clips into one video">${icon('clips', 13)}<span>Montage</span></button>
              <button class="btn btn-sm" id="cl-highlights" type="button" title="Rank the best clips">${icon('sparkles', 13)}<span>Highlights</span></button>
            </div>` : ''}
            <div class="row-wrap clips-toolbar-actions">
              <button class="btn btn-sm cl-exports-btn" id="cl-exports-btn" type="button" title="Background exports">${icon('clips', 14)}<span>Exports</span><span class="cl-exports-count" id="cl-exports-count" hidden>0</span></button>
              <button class="btn btn-sm ${reviewCount > 0 ? 'btn-cyan' : ''}" id="cl-review-queue" type="button" title="Review clips that need a check one by one">${icon('check', 14)}<span>Review Queue${reviewCount > 0 ? ` (${reviewCount})` : ''}</span></button>
              <details class="clip-tools-menu" id="cl-more-menu">
                <summary class="btn btn-sm" title="More clip tools">${icon('grip', 14)}<span>Tools</span></summary>
                <div class="clip-tools-pop">
                  <button class="btn btn-sm" id="cl-recheck-links" type="button" title="Check automatic links against exact replay time">${icon('refresh', 14)}<span>Recheck Links</span></button>
                  <button class="btn btn-sm" id="cl-analyze" type="button" title="Analyze sound and motion locally to find highlight moments">${icon('sparkles', 14)}<span>Analyze Highlights</span></button>
                  <button class="btn btn-sm" id="cl-refresh-titles" type="button" title="Fill empty clip titles and tags from linked matches">${icon('check', 14)}<span>Refresh Smart Titles</span></button>
                  <button class="btn btn-sm" id="clips-top-plays" type="button">${icon('star', 14)}<span>Top Plays</span></button>
                  <button class="btn btn-sm" id="cl-duplicates" type="button" title="Find and clean duplicate copies in the index">${icon('copy', 14)}<span>Duplicate Cleaner</span></button>
                  <button class="btn btn-sm" id="clips-obs-settings" type="button" title="OBS Studio settings">${icon('settings', 14)}<span>OBS Settings</span></button>
                </div>
              </details>
              <button class="btn btn-sm ${obs?.enabled ? 'btn-cyan' : ''}" id="clips-obs-save" type="button" title="${obs?.enabled ? 'Save a clip from the OBS Replay Buffer' : 'Set up OBS Studio clip saving'}">${icon('zap', 14)}<span>Save OBS Clip</span></button>
              <button class="btn btn-sm btn-primary" id="cl-rescan" type="button" ${scanning ? 'disabled' : ''}>${icon('refresh', 14)}<span>${scanning ? 'Scanning...' : 'Rescan Folders'}</span></button>
            </div>
          </div>
        </div>
        <div class="clip-scan-progress" id="cl-scan-progress" style="display:none"></div>

        ${clips.length === 0
          ? emptyState({
              iconName: 'clips',
              title: 'No video clips indexed yet',
              desc: 'Choose a clips folder in Settings, then rescan to index .mp4/.mkv/.mov files. Clips link to replays when their times overlap.',
              actionHtml: `<button class="btn btn-primary btn-sm" id="cl-empty-scan" type="button" ${scanning ? 'disabled' : ''}>${icon('refresh', 14)}<span>${scanning ? 'Scanning...' : 'Rescan Folders'}</span></button><button class="btn btn-sm" id="cl-empty-settings" type="button">${icon('settings', 14)}<span>Clips Settings</span></button>`
            })
          : activeFolder
            ? `<section class="clip-folder-gallery" data-active-folder="${esc(activeFolder)}">
                ${selectMode ? `<div class="clip-bulk-bar" id="cl-bulk-bar">
                  <div class="clip-bulk-row">
                    <span class="clip-bulk-count"><strong>${selectedCount}</strong> selected</span>
                    <button class="btn btn-xs" id="cl-select-all" type="button">Select all</button>
                    <button class="btn btn-xs btn-ghost" id="cl-bulk-clear" type="button" ${selectedCount === 0 ? 'disabled' : ''}>Clear</button>
                    <span style="flex:1"></span>
                    <div class="row-wrap" style="gap:6px">
                      <button class="btn btn-xs" id="cl-bulk-fav" type="button" ${selectedCount === 0 ? 'disabled' : ''}>${icon('star', 12)}<span>Favorite</span></button>
                      <button class="btn btn-xs" id="cl-bulk-tag" type="button" ${selectedCount === 0 ? 'disabled' : ''}>${icon('plus', 12)}<span>Add tag</span></button>
                      <button class="btn btn-xs" id="cl-bulk-montage" type="button" ${selectedCount === 0 ? 'disabled' : ''}>${icon('clips', 12)}<span>Montage</span></button>
                      <button class="btn btn-xs" id="cl-bulk-trim" type="button" title="Trim works on one clip at a time" ${selectedCount === 0 ? 'disabled' : ''}>${scissorsIcon}<span>Trim</span></button>
                      <button class="btn btn-xs btn-ghost clip-bulk-danger" id="cl-bulk-remove" type="button" ${selectedCount === 0 ? 'disabled' : ''}>${icon('trash', 12)}<span>Remove from index</span></button>
                    </div>
                  </div>
                  ${bulkTagOpen ? `<div class="clip-bulk-inline" id="cl-bulk-tag-row"><input class="input" id="cl-bulk-tag-input" placeholder="Add tags, separate with commas" autocomplete="off" /><button class="btn btn-xs btn-primary" id="cl-bulk-tag-apply" type="button">${icon('check', 12)}<span>Apply</span></button><button class="btn btn-xs btn-ghost" id="cl-bulk-tag-cancel" type="button">Cancel</button></div>` : ''}
                  ${bulkConfirmRemove ? `<div class="clip-bulk-inline clip-bulk-confirm" id="cl-bulk-remove-row"><span>Remove ${selectedCount} selected clip${selectedCount === 1 ? '' : 's'} from the NEXUS index? Files stay on disk.</span><button class="btn btn-xs" id="cl-bulk-remove-no" type="button">Cancel</button><button class="btn btn-xs btn-primary" id="cl-bulk-remove-yes" type="button">Remove from index</button></div>` : ''}
                </div>` : ''}
                ${filtered.length === 0
                  ? emptyState({
                      iconName: 'clips',
                      title: 'No clips match your filters',
                      desc: 'Clear the search, Favorites or Needs review filter to see every clip in this folder.'
                    })
                  : `<div class="clips-grid">
                      ${filtered.map((c) => {
                        const sourceLabel = timeSourceText(c);
                        const sourceClass = timeSourceClass(c);
                        const linkSourceText = c.linkSource === 'manual' ? 'Linked by hand' : c.linkSource ? 'Linked automatically' : 'Linked';
                        const isCover = Boolean(activeFolder && String(folderCovers[activeFolder] || '') === String(c.id));
                        const isSelected = selectedIds.has(String(c.id));
                        const smartTitle = String(c.title || c.suggestedTitle || '').trim();
                        const primaryName = smartTitle || c.fileName;
                        const showFileSub = Boolean(smartTitle && smartTitle !== c.fileName);
                        const score = Number(c.highlightScore) || 0;
                        const reasons = Array.isArray(c.highlightReasons) ? c.highlightReasons : [];
                        const scoreTitle = score > 0 ? `Local highlight score ${Math.round(score)}/100${reasons.length ? ` · ${reasons.join(', ')}` : ''}` : '';
                        const hasHighlight = score >= 60;
                        return `
                        <article class="clip-card ${isSelected ? 'is-selected' : ''}" data-card-id="${esc(c.id)}">
                          <div class="clip-thumb cl-play" data-id="${esc(c.id)}" data-clip-id="${esc(c.id)}" title="${esc(clipWhen(c) ? `Recorded: ${fmtDateTime(clipWhen(c))}${clipLength(c) ? ` · Length ${clipLength(c)}` : ''}` : '')}">
                            <label class="clip-select-box" title="Select clip"><input type="checkbox" data-clip-select="${esc(c.id)}" ${isSelected ? 'checked' : ''} aria-label="Select ${esc(c.fileName)}" /><span class="clip-select-mark">${icon('check', 11)}</span></label>
                            ${(c.duplicateCount > 0 || c.isFavorite || isCover || hasHighlight) ? `<div class="clip-thumb-top">
                              <div class="row-wrap" style="gap:4px">
                                ${isCover ? `<span class="badge badge-cover clip-cover-badge" title="Cover frame for this folder">${icon('image', 10)} Cover</span>` : ''}
                                ${c.duplicateCount > 0 ? `<span class="badge clip-dup-badge" title="${c.duplicateCount} other copy(ies) in other folders; counted once">${c.duplicateCount + 1} copies</span>` : ''}
                                ${hasHighlight ? `<span class="badge cl-highlight-badge" title="${esc(scoreTitle)}">${icon('sparkles', 10)} ${Math.round(score)}</span>` : ''}
                              </div>
                              ${c.isFavorite ? `<span class="badge badge-volt">${icon('star', 10)}</span>` : ''}
                            </div>` : ''}
                            <div class="clip-play-btn">${icon('play', 18)}</div>
                            <div class="clip-thumb-bottom">${fmtBytes(c.fileSizeBytes)}</div>
                          </div>
                          <div class="clip-body">
                            <div class="clip-name" title="${esc(c.fileName)}">${esc(primaryName)}</div>
                            ${showFileSub ? `<div class="clip-file-sub" title="${esc(c.fileName)}">${esc(c.fileName)}</div>` : ''}
                            <div class="clip-time-line">
                              <span style="font-size:11px;color:var(--text-muted)">${fmtDateTime(clipWhen(c))}${clipLength(c) ? ` · ${esc(clipLength(c))}` : ''}</span>
                              <span class="clip-time-tag is-${sourceClass}" title="${sourceClass === 'video' ? 'Time read from the video file' : sourceClass === 'manual' ? 'Time set by hand' : 'File time only. The video has no recorded time.'}">${esc(sourceLabel)}</span>
                            </div>
                            <div class="row-between" style="margin-top:2px;flex-wrap:wrap;gap:4px">
                              <div class="row-wrap" style="gap:4px">
                                ${linkText(c)
                                  ? `<span class="badge badge-cyan" title="${esc(linkSourceText)}">${icon('link', 10)} ${esc(linkText(c))}</span>`
                                  : c.suggestedMatchLabel
                                    ? `<button class="btn btn-xs btn-cyan cl-accept-link" data-id="${esc(c.id)}" type="button" title="Link this clip automatically">${icon('link', 11)} Link ${esc(c.suggestedMatchLabel.split(' · ')[0])}</button>`
                                    : `<span class="badge">Unlinked</span>`}
                                ${c.needsReview ? `<span class="badge badge-warn clip-review-badge" title="${esc(c.reviewReason || 'Check this clip link and time')}">Needs review</span>` : ''}
                                ${c.hasTranscript ? `<span class="badge cl-transcript-badge" title="Clip text saved for local search">Text</span>` : ''}
                                ${c.duplicateCount > 0 ? `<span class="badge clip-dup-inline" title="${c.duplicateCount} other copy(ies) in other folders; counted once">${c.duplicateCount} other cop${c.duplicateCount === 1 ? 'y' : 'ies'}</span>` : ''}
                              </div>
                              <div class="row clip-card-tools" style="gap:1px">
                                <button class="icon-btn cl-share" data-id="${esc(c.id)}" title="Make a clip share card" style="width:26px;height:26px">${icon('share', 13)}</button>
                                <button class="icon-btn cl-trim" data-id="${esc(c.id)}" title="Trim and export a copy" style="width:26px;height:26px">${scissorsIcon}</button>
                                <button class="icon-btn cl-cover-btn ${isCover ? 'is-cover' : ''}" data-id="${esc(c.id)}" title="${isCover ? 'This is the folder cover' : 'Set as folder cover'}" style="width:26px;height:26px" ${isCover ? 'disabled' : ''}>${icon('image', 13)}</button>
                                <button class="icon-btn cl-reveal" data-path="${esc(c.filePath)}" title="Copy clip path" style="width:26px;height:26px">${icon('copy', 13)}</button>
                                <button class="icon-btn cl-manage" data-id="${esc(c.id)}" title="Link match, time & edit details" style="width:26px;height:26px">${icon('edit', 13)}</button>
                              </div>
                            </div>
                          </div>
                        </article>
                        `;
                      }).join('')}
                    </div>`}
              </section>`
            : `<div class="clip-folder-grid">
                ${folderEntries.map((entry) => {
                  const cover = entry.cover || entry.clips[0];
                  return `
                    <button class="clip-folder-card" type="button" data-clip-folder-open="${esc(entry.folder)}" title="Open ${esc(entry.folder)}">
                      <div class="clip-folder-cover clip-thumb" data-clip-id="${esc(cover.id)}" data-preview-src="${esc(cover.mediaUrl || '')}">
                        <video class="clip-folder-preview" muted loop playsinline preload="none" data-preview-src="${esc(cover.mediaUrl || '')}" tabindex="-1" aria-hidden="true"></video>
                        <span class="clip-folder-cover-icon">${icon('folder', 19)}</span>
                        <span class="clip-folder-open-chip"><span>Open gallery</span>${icon('arrowRight', 12)}</span>
                      </div>
                      <div class="clip-folder-card-body">
                        <div class="clip-folder-card-top">
                          <span class="clip-folder-name">${esc(entry.folder)}</span>
                          <span class="clip-folder-count">${entry.clips.length}</span>
                        </div>
                        <div class="clip-folder-meta">
                          <span>${entry.linked} linked</span>
                          ${entry.unlinked > 0 ? `<span>${entry.unlinked} unlinked</span>` : ''}
                          ${entry.review > 0 ? `<span class="clip-folder-review">${entry.review} need${entry.review === 1 ? 's' : ''} review</span>` : ''}
                        </div>
                        <div class="clip-folder-meta clip-folder-sub">
                          ${entry.dateRange ? `<span>${esc(entry.dateRange)}</span>` : ''}
                          <span>${esc(fmtBytes(entry.totalBytes))}</span>
                        </div>
                      </div>
                    </button>`;
                }).join('')}
              </div>`}
      </div>
    `;

    if (searchWasFocused) {
      const el = root.querySelector('#cl-search');
      if (el) {
        el.focus();
        const len = el.value.length;
        const start = Math.min(caret?.start ?? len, len);
        const end = Math.min(caret?.end ?? len, len);
        el.setSelectionRange(start, end);
      }
    }
    root.querySelector('#cl-search')?.addEventListener('input', (e) => {
      search = e.target.value;
      // Debounce the re-render so fast typing never lands on a replaced input.
      clearTimeout(searchTimer);
      searchTimer = setTimeout(() => { searchTimer = 0; if (root.isConnected && ctx.appState?.route === 'clips') render(); }, 160);
    });
    root.querySelector('#cl-fav')?.addEventListener('click', () => { favOnly = !favOnly; render(); });
    root.querySelector('#cl-review')?.addEventListener('click', () => { reviewOnly = !reviewOnly; render(); });
    root.querySelectorAll('[data-clip-folder-open]').forEach((btn) => {
      btn.addEventListener('click', () => {
        activeFolder = btn.dataset.clipFolderOpen || null;
        search = '';
        favOnly = false;
        reviewOnly = false;
        selectedIds = new Set();
        selectMode = false;
        bulkTagOpen = false;
        bulkConfirmRemove = false;
        render();
        requestAnimationFrame(() => root.scrollIntoView({ block: 'start' }));
      });
    });
    root.querySelector('#cl-back-folders')?.addEventListener('click', () => {
      activeFolder = null;
      search = '';
      favOnly = false;
      reviewOnly = false;
      selectedIds = new Set();
      selectMode = false;
      bulkTagOpen = false;
      bulkConfirmRemove = false;
      render();
      requestAnimationFrame(() => root.scrollIntoView({ block: 'start' }));
    });

    bindFolderPreviews();

    const setScanUi = (text) => {
      root.querySelectorAll('#cl-rescan span:last-child, #cl-empty-scan span:last-child').forEach((span) => { span.textContent = text; });
      const progress = root.querySelector('#cl-scan-progress');
      if (progress) {
        if (text === 'Rescan Folders') {
          progress.style.display = 'none';
          progress.textContent = '';
        } else {
          progress.style.display = '';
          progress.textContent = text;
        }
      }
    };

    const doScan = async (e) => {
      if (scanning) return;
      scanning = true;
      const clickBtn = e?.currentTarget;
      root.querySelectorAll('#cl-rescan, #cl-empty-scan').forEach((btn) => { btn.disabled = true; });
      try {
        let p = await invoke('clips:scanStart');
        while (p?.running) {
          const done = Number(p.done) || 0;
          const total = Number(p.total) || 0;
          setScanUi(`Scanning ${done}/${total}${p.currentFile ? ` · ${p.currentFile}` : ''}`);
          await new Promise((resolve) => setTimeout(resolve, 250));
          p = await invoke('clips:scanProgress');
        }
        if (p?.state === 'error') throw new Error(p.lastError || 'Could not scan clips.');
        setScanUi('Finishing...');
        clips = await invoke('clips:list');
        try { const cov = extractCovers(await invoke('clips:folderCovers').catch(() => null)); if (cov) folderCovers = cov; } catch { }
        const changed = Number(p?.changed) || 0;
        const skipped = Number(p?.skipped) || 0;
        const failed = Number(p?.failed) || 0;
        toast(`Indexed ${clips.length} clip(s). Changed ${changed}, skipped ${skipped}${failed > 0 ? `, failed ${failed}` : ''}.`, failed > 0 ? 'warn' : 'ok');
        await ctx.refreshShellStatus();
        scanning = false;
        const idsNow = new Set(clips.map((c) => String(c.id)));
        selectedIds = new Set([...selectedIds].filter((id) => idsNow.has(id)));
        render();
      } catch (err) {
        toast(err.message || 'Could not scan clips. Check the clip folders in Settings.', 'error');
        scanning = false;
        root.querySelectorAll('#cl-rescan, #cl-empty-scan').forEach((btn) => { btn.disabled = false; });
        setScanUi('Rescan Folders');
        if (clickBtn) clickBtn.disabled = false;
      }
    };
    root.querySelector('#cl-rescan')?.addEventListener('click', doScan);
    root.querySelector('#cl-empty-scan')?.addEventListener('click', doScan);
    root.querySelector('#clips-top-plays')?.addEventListener('click', () => {
      openTopPlaysModal({
        playClip: (c) => openClipPlayerModal(c, matches, reloadClips)
      });
    });
    root.querySelector('#cl-empty-settings')?.addEventListener('click', () => ctx.navigate('settings'));

    // ---------- Export queue button, smart tools, review queue and undo bar ----------
    root.querySelector('#cl-exports-btn')?.addEventListener('click', () => openExportQueueModal());
    const paintExportBadge = (count, jobs, info) => {
      const badge = root.querySelector('#cl-exports-count');
      const btn = root.querySelector('#cl-exports-btn');
      if (!badge || !btn) return;
      const active = Number(info?.active ?? count) || 0;
      const failed = Number(info?.failed) || 0;
      const list = Array.isArray(jobs) ? jobs : (Array.isArray(info?.jobs) ? info.jobs : []);
      const failedKnown = failed || list.filter((j) => j && j.status === 'failed').length;
      const show = active > 0 || failedKnown > 0;
      badge.hidden = !show;
      if (!show) {
        badge.textContent = '0';
        badge.classList.remove('is-failed');
        btn.classList.remove('has-failed');
        return;
      }
      if (active > 0) {
        badge.textContent = String(active);
        badge.classList.remove('is-failed');
        btn.classList.toggle('has-failed', failedKnown > 0 && active === 0);
      } else {
        badge.textContent = String(failedKnown);
        badge.classList.add('is-failed');
        btn.classList.add('has-failed');
      }
    };
    try { initExportQueueWatcher(paintExportBadge); } catch { }

    root.querySelector('#cl-review-queue')?.addEventListener('click', () => {
      openReviewQueueModal({
        clips: clips.filter((c) => c.needsReview),
        onDone: async () => { if (root.isConnected) await reloadClips(); }
      });
    });

    root.querySelector('#cl-analyze')?.addEventListener('click', async () => {
      const btn = root.querySelector('#cl-analyze');
      if (btn?.disabled) return;
      const label = btn?.querySelector('span');
      if (btn) btn.disabled = true;
      if (label) label.textContent = 'Analyzing…';
      try {
        const r = await invoke('clips:analyzeAll', {});
        const analyzed = Number(r?.analyzed) || 0;
        const failed = Number(r?.failed) || 0;
        const remaining = Number(r?.remaining) || 0;
        toast(`Analyzed ${analyzed} clip${analyzed === 1 ? '' : 's'}${failed > 0 ? `, ${failed} failed` : ''}${remaining > 0 ? `, ${remaining} left` : ''}.`, failed > 0 ? 'warn' : 'ok');
        await reloadClips();
      } catch (err) {
        toast(err.message || 'Could not analyze clips.', 'error');
        if (btn) btn.disabled = false;
        if (label) label.textContent = 'Analyze Highlights';
      }
    });

    root.querySelector('#cl-refresh-titles')?.addEventListener('click', async () => {
      const btn = root.querySelector('#cl-refresh-titles');
      if (btn?.disabled) return;
      if (btn) btn.disabled = true;
      try {
        const r = await invoke('clips:refreshSmartTitles', {});
        const updated = Number(r?.updated) || 0;
        toast(updated > 0 ? `Updated ${updated} smart title${updated === 1 ? '' : 's'}.` : 'Smart titles are already up to date.', 'ok');
        await reloadClips();
      } catch (err) {
        toast(err.message || 'Could not refresh smart titles.', 'error');
        if (btn) btn.disabled = false;
      }
    });

    root.querySelector('#cl-undo-dismiss')?.addEventListener('click', () => {
      clearTimeout(undoTimer);
      undo = null;
      root.querySelector('#cl-undo-bar')?.remove();
    });
    root.querySelector('#cl-undo-btn')?.addEventListener('click', async () => {
      const btn = root.querySelector('#cl-undo-btn');
      if (!undo || btn?.disabled) return;
      const action = undo;
      if (btn) btn.disabled = true;
      try {
        if (action.kind === 'fields') {
          for (const snap of action.snapshots || []) {
            await invoke('clips:update', {
              id: snap.id,
              matchId: snap.matchId || null,
              unlink: false,
              isFavorite: Boolean(snap.isFavorite),
              tags: snap.tags || '',
              notes: snap.notes || ''
            });
          }
        } else if (action.kind === 'restoreHidden') {
          await invoke('clips:restoreHidden');
        }
        clearTimeout(undoTimer);
        undo = null;
        toast('Bulk action undone.', 'ok');
        await reloadClips();
      } catch (err) {
        toast(err.message || 'Could not undo the bulk action.', 'error');
        if (btn) btn.disabled = false;
      }
    });

    const openObsSettings = () => openObsSettingsModal(obs, async (saved) => {
      obs = saved || await invoke('obs:status').catch(() => null);
      render();
    });
    root.querySelector('#clips-obs-settings')?.addEventListener('click', openObsSettings);
    root.querySelector('#clips-obs-save')?.addEventListener('click', async () => {
      const btn = root.querySelector('#clips-obs-save');
      if (btn?.disabled) return;
      if (!obs?.enabled) { openObsSettings(); return; }
      if (btn) btn.disabled = true;
      try {
        const result = await invoke('obs:saveClip');
        if (result?.ok) {
          toast(result.message || 'OBS saved a replay clip.', 'ok');
          clips = await invoke('clips:list');
          await ctx.refreshShellStatus();
          render();
        } else {
          toast(result?.message || 'Could not save an OBS clip.', 'warn');
          if (btn) btn.disabled = false;
        }
      } catch (err) {
        toast(err.message || 'Could not save an OBS clip. Check OBS Studio and the OBS settings on this page.', 'error');
        if (btn) btn.disabled = false;
      }
    });

    root.querySelector('#cl-recheck-links')?.addEventListener('click', async () => {
      const btn = root.querySelector('#cl-recheck-links');
      if (btn?.disabled) return;
      if (btn) btn.disabled = true;
      try {
        const r = await invoke('clips:recheckLinks');
        toast(`Kept ${Number(r?.kept) || 0}, fixed ${Number(r?.corrected) || 0}, moved ${Number(r?.flaggedForReview) || 0} to Needs review, manual links skipped ${Number(r?.manualSkipped) || 0}.`, (Number(r?.flaggedForReview) || 0) > 0 ? 'warn' : 'ok');
        await reloadClips();
      } catch (err) {
        toast(err.message || 'Could not recheck clip links.', 'error');
        if (btn) btn.disabled = false;
      }
    });

    root.querySelector('#cl-autolink')?.addEventListener('click', async () => {
      try {
        const r = await invoke('clips:autoLink');
        toast(`Linked ${r.linkedCount} clip(s) by matching timestamps.`, 'ok');
        await reloadClips();
      } catch (err) {
        toast(err.message || 'Could not auto-link clips.', 'error');
      }
    });

    root.querySelectorAll('.cl-accept-link').forEach((btn) => {
      btn.addEventListener('click', async () => {
        const c = clips.find((x) => x.id === btn.dataset.id);
        if (!c || !c.suggestedMatchId || btn.disabled) return;
        btn.disabled = true;
        try {
          await invoke('clips:update', {
            id: c.id,
            matchId: c.suggestedMatchId,
            isFavorite: c.isFavorite,
            tags: c.tags,
            notes: c.notes
          });
          toast(`Linked clip to ${c.suggestedMatchLabel}.`, 'ok');
          await reloadClips();
        } catch (err) {
          toast(err.message || 'Could not link the clip.', 'error');
          btn.disabled = false;
        }
      });
    });

    root.querySelectorAll('.cl-play').forEach((el) => {
      el.addEventListener('click', (e) => {
        if (e.target.closest('.clip-select-box')) return;
        const c = clips.find((x) => x.id === el.dataset.id);
        if (c) openClipPlayerModal(c, matches, reloadClips);
      });
    });

    // ---------- Selection, studio tools and new gallery actions ----------
    root.querySelectorAll('.clip-select-box').forEach((label) => {
      label.addEventListener('click', (e) => e.stopPropagation());
    });
    root.querySelectorAll('[data-clip-select]').forEach((cb) => {
      cb.addEventListener('click', (e) => e.stopPropagation());
      cb.addEventListener('change', () => {
        const id = String(cb.dataset.clipSelect || '');
        if (cb.checked) selectedIds.add(id); else selectedIds.delete(id);
        selectMode = true;
        bulkConfirmRemove = false;
        render();
      });
    });
    root.querySelector('#cl-select-toggle')?.addEventListener('click', () => {
      selectMode = !selectMode;
      if (!selectMode) { selectedIds.clear(); bulkTagOpen = false; bulkConfirmRemove = false; }
      render();
    });
    root.querySelector('#cl-select-all')?.addEventListener('click', () => {
      filtered.forEach((c) => selectedIds.add(String(c.id)));
      render();
    });
    root.querySelector('#cl-bulk-clear')?.addEventListener('click', () => {
      selectedIds.clear(); bulkTagOpen = false; bulkConfirmRemove = false; render();
    });
    root.querySelector('#cl-bulk-fav')?.addEventListener('click', async () => {
      const btn = root.querySelector('#cl-bulk-fav');
      if (btn?.disabled) return;
      const chosen = clips.filter((c) => selectedIds.has(String(c.id)));
      if (chosen.length === 0) return;
      if (btn) btn.disabled = true;
      const snapshots = chosen.map((c) => ({ id: c.id, matchId: c.matchId || null, isFavorite: Boolean(c.isFavorite), tags: c.tags || '', notes: c.notes || '' }));
      const applied = [];
      try {
        for (const c of chosen) {
          await invoke('clips:update', { id: c.id, matchId: c.matchId || null, isFavorite: true, tags: c.tags || '', notes: c.notes || '' });
          applied.push(c.id);
        }
        if (applied.length > 0) {
          setUndo({
            kind: 'fields',
            snapshots: snapshots.filter((s) => applied.includes(s.id)),
            text: `Marked ${applied.length} clip${applied.length === 1 ? '' : 's'} as favorite.`
          });
        }
        toast(`Marked ${chosen.length} clip${chosen.length === 1 ? '' : 's'} as favorite.`, 'ok');
        await reloadClips();
        armUndoTimer();
      } catch (err) {
        toast(err.message || 'Could not update the selected clips.', 'error');
        if (btn) btn.disabled = false;
      }
    });
    root.querySelector('#cl-bulk-tag')?.addEventListener('click', () => {
      bulkTagOpen = !bulkTagOpen; bulkConfirmRemove = false; render();
      requestAnimationFrame(() => root.querySelector('#cl-bulk-tag-input')?.focus());
    });
    root.querySelector('#cl-bulk-tag-cancel')?.addEventListener('click', () => { bulkTagOpen = false; render(); });
    root.querySelector('#cl-bulk-tag-apply')?.addEventListener('click', async () => {
      const btn = root.querySelector('#cl-bulk-tag-apply');
      if (btn?.disabled) return;
      const raw = root.querySelector('#cl-bulk-tag-input')?.value || '';
      const incoming = raw.split(',').map((t) => t.trim()).filter(Boolean);
      if (incoming.length === 0) { toast('Enter at least one tag.', 'warn'); return; }
      const chosen = clips.filter((c) => selectedIds.has(String(c.id)));
      if (chosen.length === 0) return;
      if (btn) btn.disabled = true;
      const snapshots = chosen.map((c) => ({ id: c.id, matchId: c.matchId || null, isFavorite: Boolean(c.isFavorite), tags: c.tags || '', notes: c.notes || '' }));
      const applied = [];
      try {
        for (const c of chosen) {
          const current = String(c.tags || '').split(',').map((t) => t.trim()).filter(Boolean);
          const seen = new Set(current.map((t) => t.toLowerCase()));
          for (const tag of incoming) {
            if (!seen.has(tag.toLowerCase())) { current.push(tag); seen.add(tag.toLowerCase()); }
          }
          await invoke('clips:update', { id: c.id, matchId: c.matchId || null, isFavorite: Boolean(c.isFavorite), tags: current.join(', '), notes: c.notes || '' });
          applied.push(c.id);
        }
        if (applied.length > 0) {
          setUndo({
            kind: 'fields',
            snapshots: snapshots.filter((s) => applied.includes(s.id)),
            text: `Added tag${incoming.length === 1 ? '' : 's'} to ${applied.length} clip${applied.length === 1 ? '' : 's'}.`
          });
        }
        toast(`Added tag${incoming.length === 1 ? '' : 's'} to ${chosen.length} clip${chosen.length === 1 ? '' : 's'}.`, 'ok');
        bulkTagOpen = false;
        await reloadClips();
        armUndoTimer();
      } catch (err) {
        toast(err.message || 'Could not add tags to the selected clips.', 'error');
        if (btn) btn.disabled = false;
      }
    });
    root.querySelector('#cl-bulk-montage')?.addEventListener('click', () => {
      const chosen = clips.filter((c) => selectedIds.has(String(c.id)));
      if (chosen.length === 0) { toast('Select clips for the montage first.', 'warn'); return; }
      openMontageModal({
        clips: activeFolder ? folderClips : clips,
        selectedIds: chosen.map((c) => String(c.id)),
        folderName: activeFolder || 'All clips',
        onDone: reloadClips
      });
    });
    root.querySelector('#cl-bulk-trim')?.addEventListener('click', () => {
      const chosen = clips.filter((c) => selectedIds.has(String(c.id)));
      if (chosen.length !== 1) { toast('Trim works on one clip at a time. Select one clip to trim.', 'warn'); return; }
      openTrimModal({ clip: chosen[0], onDone: reloadClips });
    });
    root.querySelector('#cl-bulk-remove')?.addEventListener('click', () => {
      bulkConfirmRemove = true; bulkTagOpen = false; render();
    });
    root.querySelector('#cl-bulk-remove-no')?.addEventListener('click', () => { bulkConfirmRemove = false; render(); });
    root.querySelector('#cl-bulk-remove-yes')?.addEventListener('click', async () => {
      const btn = root.querySelector('#cl-bulk-remove-yes');
      if (btn?.disabled) return;
      const chosen = clips.filter((c) => selectedIds.has(String(c.id)));
      if (chosen.length === 0) return;
      if (btn) btn.disabled = true;
      try {
        for (const c of chosen) await invoke('clips:removeFromIndex', { id: c.id });
        setUndo({
          kind: 'restoreHidden',
          text: `Removed ${chosen.length} clip${chosen.length === 1 ? '' : 's'} from the index. Files stay on disk.`
        });
        toast(`Removed ${chosen.length} clip${chosen.length === 1 ? '' : 's'} from the NEXUS index. Files stay on disk.`, 'ok');
        selectedIds = new Set(); selectMode = false; bulkConfirmRemove = false; bulkTagOpen = false;
        await reloadClips();
        armUndoTimer();
      } catch (err) {
        toast(err.message || 'Could not remove the selected clips from the index.', 'error');
        if (btn) btn.disabled = false;
      }
    });
    root.querySelector('#cl-play-all')?.addEventListener('click', () => {
      const selected = selectedIds.size > 0 ? filtered.filter((c) => selectedIds.has(String(c.id))) : [];
      const list = selected.length > 0 ? selected : filtered;
      if (list.length === 0) { toast('No clips to play in this view.', 'warn'); return; }
      openPlaylistModal({
        clips: list,
        startId: list[0]?.id,
        title: activeFolder ? `Playlist · ${activeFolder}` : 'Playlist · All clips'
      });
    });
    root.querySelector('#cl-montage')?.addEventListener('click', () => {
      openMontageModal({
        clips: activeFolder ? folderClips : clips,
        selectedIds: [...selectedIds],
        folderName: activeFolder || 'All clips',
        onDone: reloadClips
      });
    });
    root.querySelector('#cl-highlights')?.addEventListener('click', () => {
      openHighlightsModal({
        clips: activeFolder ? folderClips : clips,
        matches: matches || [],
        folderName: activeFolder || 'All clips',
        playClip: (c) => openClipPlayerModal(c, matches, reloadClips),
        onDone: reloadClips
      });
    });
    root.querySelector('#cl-duplicates')?.addEventListener('click', () => {
      openDuplicatesModal({ onChanged: reloadClips });
    });
    root.querySelectorAll('.cl-share').forEach((btn) => {
      btn.addEventListener('click', () => {
        const c = clips.find((x) => String(x.id) === String(btn.dataset.id));
        if (c) openClipShareModal({ clip: c, matches: matches || [] });
      });
    });
    root.querySelectorAll('.cl-trim').forEach((btn) => {
      btn.addEventListener('click', () => {
        const c = clips.find((x) => String(x.id) === String(btn.dataset.id));
        if (c) openTrimModal({ clip: c, onDone: reloadClips });
      });
    });
    root.querySelectorAll('.cl-cover-btn').forEach((btn) => {
      btn.addEventListener('click', async () => {
        if (btn.disabled || !activeFolder) return;
        const c = clips.find((x) => String(x.id) === String(btn.dataset.id));
        if (!c) return;
        btn.disabled = true;
        try {
          const res = await invoke('clips:setFolderCover', { folder: activeFolder, clipId: c.id });
          const cov = extractCovers(res);
          if (cov) folderCovers = cov;
          else folderCovers = { ...folderCovers, [String(activeFolder)]: String(c.id) };
          toast(`Set ${c.fileName} as the folder cover.`, 'ok');
          render();
        } catch (err) {
          toast(err.message || 'Could not set the folder cover.', 'error');
          btn.disabled = false;
        }
      });
    });

    root.querySelectorAll('.cl-manage').forEach((btn) => {
      btn.addEventListener('click', () => {
        const c = clips.find((x) => x.id === btn.dataset.id);
        if (c) openClipPlayerModal(c, matches, reloadClips);
      });
    });

    root.querySelectorAll('.cl-reveal').forEach((btn) => {
      btn.addEventListener('click', async () => {
        await invoke('clipboard:copy', { text: btn.dataset.path || '' });
        toast('Clip path copied to clipboard.', 'ok');
      });
    });

    hydrateClipThumbs(root, activeFolder ? filtered : clips);
  };

  const bindFolderPreviews = () => {
    if (activeFolder) return;
    root.querySelectorAll('.clip-folder-card').forEach((card) => {
      const video = card.querySelector('.clip-folder-preview');
      const cover = card.querySelector('.clip-folder-cover');
      if (!video || !cover) return;
      const src = video.dataset.previewSrc || '';
      if (!src) return;
      let timer = 0;
      const stop = () => {
        clearTimeout(timer);
        try { video.pause(); video.currentTime = 0; } catch { }
        video.classList.remove('is-playing');
        cover.classList.remove('preview-playing');
      };
      const start = () => {
        clearTimeout(timer);
        timer = setTimeout(async () => {
          try {
            if (!video.getAttribute('src')) { video.src = src; video.load(); }
            video.currentTime = 0;
            await video.play();
            video.classList.add('is-playing');
            cover.classList.add('preview-playing');
          } catch { stop(); }
        }, 260);
      };
      card.addEventListener('pointerenter', start);
      card.addEventListener('pointerleave', stop);
      card.addEventListener('focus', start);
      card.addEventListener('blur', stop);
    });
  };

  const reloadClips = async () => {
    const beforeCount = clips.length;
    try { clips = await invoke('clips:list'); } catch { }
    try {
      const cov = extractCovers(await invoke('clips:folderCovers').catch(() => null));
      if (cov) folderCovers = cov;
    } catch { }
    const ids = new Set(clips.map((c) => String(c.id)));
    selectedIds = new Set([...selectedIds].filter((id) => ids.has(String(id))));
    if (activeFolder && !clips.some((c) => folderOf(c) === activeFolder)) {
      activeFolder = null;
      selectedIds = new Set();
      selectMode = false;
      bulkTagOpen = false;
      bulkConfirmRemove = false;
    }
    if (viewActive) render();
    return clips.length - beforeCount;
  };

  const refreshFromWatch = async () => {
    if (!viewActive || !root.isConnected || !root.querySelector('.clips-page')) return;
    if (scanning) return;
    const added = await reloadClips();
    if (added > 0) toast('New clips indexed.', 'ok');
  };
  activeClipsRefresh = refreshFromWatch;

  render();
  return () => {
    viewActive = false;
    if (activeClipsRefresh === refreshFromWatch) activeClipsRefresh = null;
    clearTimeout(searchTimer);
    clearTimeout(undoTimer);
  };
}

export function openClipPlayerModal(clip, matches, onUpdated) {
  const timeLabel = timeSourceText(clip);
  const initialTimeValue = toLocalInputValue(clip.recordedAtUtc || clip.modifiedAtUtc || clip.createdAtUtc || '');
  const modalTitle = String(clip.title || clip.suggestedTitle || '').trim() || clip.fileName;
  const initialMetaParts = [clip.folderGroup, fmtBytes(clip.fileSizeBytes), fmtDateTime(clip.recordedAtUtc || clip.modifiedAtUtc || clip.createdAtUtc || '')];
  if (modalTitle !== clip.fileName) initialMetaParts.push(clip.fileName);
  if (Number(clip.durationSeconds) > 0) initialMetaParts.push(fmtDuration(clip.durationSeconds));
  openModal({
    title: modalTitle,
    size: 'video',
    bodyHtml: `
      <video class="video-player" controls preload="metadata" src="${esc(clip.mediaUrl)}"></video>
      <div class="row-between" style="flex-wrap:wrap;gap:8px;font-size:12px;color:var(--text-muted)">
        <span class="mono">${esc(initialMetaParts.filter(Boolean).join(' · '))}</span>
        <div class="row-wrap">
          <span class="clip-time-tag is-${timeSourceClass(clip)}">${esc(timeLabel)}</span>
          <button class="btn btn-xs" id="cp-copy" type="button">${icon('copy', 12)}<span>Copy Clip Path</span></button>
        </div>
      </div>
      ${clip.needsReview ? `<div class="notice-bar warn" id="cp-review-note">${icon('info', 15)}<span>${esc(clip.reviewReason || 'Check this clip time and link.')}</span></div>` : ''}
      ${clip.duplicateCount > 0 ? `<div class="notice-bar" id="cp-dup-note">${icon('info', 15)}<span>${clip.duplicateCount} other copy(ies) in other folders; NEXUS counts this clip once.</span></div>` : ''}
      <div class="field">
        <label class="field-label" for="cp-title">Title</label>
        <div class="cp-title-row">
          <input class="input" id="cp-title" value="${esc(clip.title || '')}" placeholder="${esc(clip.suggestedTitle || 'Optional clip title')}" />
          ${clip.suggestedTitle ? `<button class="btn btn-sm" id="cp-use-suggested-title" type="button" title="Use: ${esc(clip.suggestedTitle)}">Use suggested</button>` : ''}
        </div>
        <div class="field-hint" style="margin-top:5px">${clip.suggestedTitle ? `Suggested from linked match: ${esc(clip.suggestedTitle)}` : 'Titles show on clip cards and are used in export file names.'}</div>
      </div>
      <div class="form-grid-2">
        <div class="field">
          <label class="field-label">Linked match</label>
          ${clip.trackedMatchId && !clip.matchId
            ? `<div class="set-hint" style="margin-bottom:4px">Linked to tracked match by match time${clip.trackedMatchLabel ? `: ${esc(clip.trackedMatchLabel)}` : ''}. Pick an archived match to change it.</div>`
            : clip.sessionId && !clip.matchId && !clip.trackedMatchId
              ? `<div class="set-hint" style="margin-bottom:4px">Linked inside the session time${clip.sessionName ? `: ${esc(clip.sessionName)}` : ''}. Pick an archived match to change it.</div>`
              : ''}
          <select class="select" id="cp-match">
            <option value="">${(clip.trackedMatchId || (clip.sessionId && !clip.matchId)) ? 'Keep current automatic link' : 'Unlinked'}</option>
            ${(clip.trackedMatchId || (clip.sessionId && !clip.matchId)) ? '<option value="__unlink__">Remove link</option>' : ''}
            ${(matches || []).map((m) => `<option value="${esc(m.id)}" ${m.id === clip.matchId ? 'selected' : ''}>${esc(m.label)}${m.sessionName ? ` · ${esc(m.sessionName)}` : ''}</option>`).join('')}
          </select>
        </div>
        <div class="field">
          <label class="field-label">Tags</label>
          <input class="input" id="cp-tags" value="${esc(clip.tags || '')}" placeholder="1v2, headshot, endgame" />
        </div>
      </div>
      <div class="field" id="cp-time-field">
        <label class="field-label" for="cp-time">Clip recorded time (local)</label>
        <div class="cp-time-row">
          <input class="input" type="datetime-local" step="1" id="cp-time" value="${esc(initialTimeValue)}" />
          <button class="btn btn-sm" id="cp-time-save" type="button">${icon('check', 13)}<span>Save Clip Time</span></button>
          <button class="btn btn-sm btn-ghost" id="cp-time-reset" type="button" title="Remove the manual time and read the clip file again">Clear Override</button>
        </div>
        <div class="field-hint" style="margin-top:5px">${timeLabel}. ${clip.timeSource === 'file' ? 'The video has no recorded time, so NEXUS only uses the file time. Set the clip time by hand for exact linking.' : 'This time is used to overlap clips with replay time.'}</div>
      </div>
      <div class="cp-candidates-wrap">
        <div class="field-label">Pick a replay by time</div>
        <div id="cp-candidates" class="cp-candidates"><div class="cp-candidate-empty">Loading replay times…</div></div>
      </div>
      <label class="row-between cp-fav-row">
        <span style="font-size:12.5px;color:var(--text-secondary)">Mark as Favorite</span>
        <span class="switch"><input type="checkbox" id="cp-fav" ${clip.isFavorite ? 'checked' : ''} /><span class="switch-track"></span></span>
      </label>
      <div class="field">
        <label class="field-label">Notes</label>
        <textarea class="textarea" id="cp-notes" style="min-height:54px">${esc(clip.notes || '')}</textarea>
      </div>
      <div class="field" id="cp-transcript-field">
        <label class="field-label" for="cp-transcript">Clip text / transcript (local search)</label>
        <textarea class="textarea" id="cp-transcript" style="min-height:54px" placeholder="Words spoken in this clip, or paste a transcript…"></textarea>
        <div class="field-hint" style="margin-top:5px">Words typed here, or from a matching .srt/.txt file next to the clip, can be found when 'Search inside clip text' is on.</div>
        <div class="row-wrap" style="margin-top:6px;gap:8px">
          <button class="btn btn-sm" id="cp-save-transcript" type="button">${icon('check', 13)}<span>Save Text</span></button>
          <span class="field-hint" id="cp-transcript-status" style="margin:0"></span>
        </div>
      </div>
    `,
    footerHtml: `<button class="btn btn-ghost" id="cp-cancel" type="button">Close</button><button class="btn btn-primary" id="cp-save" type="button">${icon('check', 14)}<span>Save Metadata</span></button>`,
    onMount: (el, close) => {
      el.querySelector('#cp-cancel').addEventListener('click', close);
      el.querySelector('#cp-copy').addEventListener('click', async () => {
        await invoke('clipboard:copy', { text: clip.filePath || '' });
        toast('Clip path copied to clipboard.', 'ok');
      });
      el.querySelector('#cp-save').addEventListener('click', async () => {
        const btn = el.querySelector('#cp-save');
        if (btn.disabled) return;
        btn.disabled = true;
        const titleInput = el.querySelector('#cp-title');
        const titleValue = titleInput ? titleInput.value.trim() : '';
        try {
          const chosen = el.querySelector('#cp-match').value || '';
          await invoke('clips:update', {
            id: clip.id,
            matchId: chosen === '__unlink__' ? null : (chosen || null),
            unlink: chosen === '__unlink__',
            isFavorite: el.querySelector('#cp-fav').checked,
            tags: el.querySelector('#cp-tags').value.trim(),
            notes: el.querySelector('#cp-notes').value.trim()
          });
          if (titleInput && titleValue !== String(clip.title || '')) {
            await invoke('clips:setTitle', { id: clip.id, title: titleValue });
          }
        } catch (err) {
          toast(err.message || 'Could not update the clip.', 'error');
          btn.disabled = false;
          return;
        }
        toast('Clip updated.', 'ok');
        close();
        if (onUpdated) onUpdated();
      });

      el.querySelector('#cp-use-suggested-title')?.addEventListener('click', () => {
        const input = el.querySelector('#cp-title');
        if (!input) return;
        input.value = clip.suggestedTitle || '';
        input.focus();
        try { input.setSelectionRange(input.value.length, input.value.length); } catch { }
      });

      const transcriptEl = el.querySelector('#cp-transcript');
      const transcriptStatus = el.querySelector('#cp-transcript-status');
      let transcriptTouched = false;
      if (transcriptEl) {
        transcriptEl.addEventListener('input', () => { transcriptTouched = true; });
        (async () => {
          try {
            const res = await invoke('clips:getTranscript', { id: clip.id });
            if (!el.isConnected || transcriptTouched || !transcriptEl) return;
            transcriptEl.value = typeof res?.text === 'string' ? res.text : '';
            if (transcriptStatus) {
              const sources = Array.isArray(res?.sources)
                ? res.sources.filter(Boolean).join(', ')
                : (typeof res?.sources === 'string' ? res.sources : '');
              transcriptStatus.textContent = sources ? `Sources: ${sources}` : '';
            }
          } catch { }
        })();
      }
      el.querySelector('#cp-save-transcript')?.addEventListener('click', async () => {
        const btn = el.querySelector('#cp-save-transcript');
        if (!transcriptEl || btn?.disabled) return;
        if (btn) btn.disabled = true;
        const text = transcriptEl.value.trim();
        try {
          await invoke('clips:setTranscript', { id: clip.id, text });
          clip.hasTranscript = Boolean(text);
          if (transcriptStatus) transcriptStatus.textContent = text ? 'Saved for local search.' : 'Cleared.';
          toast(text ? 'Clip text saved for local search.' : 'Clip text cleared.', 'ok');
        } catch (err) {
          toast(err.message || 'Could not save clip text.', 'error');
        } finally {
          if (btn) btn.disabled = false;
        }
      });

      el.querySelector('#cp-time-save').addEventListener('click', async () => {
        const input = el.querySelector('#cp-time');
        const btn = el.querySelector('#cp-time-save');
        if (!input.value) { toast('Enter the clip recorded time first.', 'warn'); return; }
        const parsed = new Date(input.value);
        if (Number.isNaN(parsed.getTime())) { toast('Enter a valid clip time.', 'error'); return; }
        if (btn.disabled) return;
        btn.disabled = true;
        try {
          await invoke('clips:setTime', { id: clip.id, recordedAtUtc: parsed.toISOString() });
          toast('Clip time saved. Links rechecked.', 'ok');
          close();
          if (onUpdated) onUpdated();
        } catch (err) {
          toast(err.message || 'Could not save the clip time.', 'error');
          btn.disabled = false;
        }
      });

      el.querySelector('#cp-time-reset').addEventListener('click', async () => {
        const btn = el.querySelector('#cp-time-reset');
        if (btn.disabled) return;
        btn.disabled = true;
        try {
          await invoke('clips:setTime', { id: clip.id, recordedAtUtc: null });
          toast('Clip time reset. Links rechecked.', 'ok');
          close();
          if (onUpdated) onUpdated();
        } catch (err) {
          toast(err.message || 'Could not reset the clip time.', 'error');
          btn.disabled = false;
        }
      });

      const candidatesEl = el.querySelector('#cp-candidates');
      (async () => {
        try {
          const candidates = await invoke('clips:candidates', { id: clip.id });
          if (!el.isConnected || !candidatesEl) return;
          if (!Array.isArray(candidates) || candidates.length === 0) {
            candidatesEl.innerHTML = '<div class="cp-candidate-empty">No replays with exact time yet.</div>';
            return;
          }
          candidatesEl.innerHTML = candidates.slice(0, 8).map((c) => `
            <div class="cp-candidate ${c.isCurrent ? 'is-current' : ''}" data-target="${esc(c.targetId)}">
              <div class="cp-candidate-main">
                <div class="cp-candidate-title">
                  <span>${esc(c.label)}</span>
                  <span class="badge">${c.targetType === 'tracked' ? 'Tracked match' : 'Replay'}</span>
                  ${c.isCurrent ? '<span class="badge badge-cyan">Current link</span>' : ''}
                </div>
                <div class="cp-candidate-meta">
                  ${c.sessionName ? `${esc(c.sessionName)} · ` : ''}${esc(fmtDateTime(c.startUtc))} – ${esc(fmtDateTime(c.endUtc))} · ${esc(fmtDuration(c.durationSeconds))} · ${esc(relationText(c))}
                </div>
              </div>
              <div class="cp-candidate-actions">
                <button class="btn btn-xs btn-cyan cp-pick" data-target="${esc(c.targetId)}" type="button">${icon('link', 11)}<span>Link</span></button>
              </div>
            </div>
          `).join('');
          candidatesEl.querySelectorAll('.cp-pick').forEach((btn) => {
            btn.addEventListener('click', async () => {
              const cand = candidates.find((x) => String(x.targetId) === String(btn.dataset.target));
              if (!cand || btn.disabled) return;
              btn.disabled = true;
              try {
                await invoke('clips:update', {
                  id: clip.id,
                  matchId: cand.targetId,
                  unlink: false,
                  isFavorite: el.querySelector('#cp-fav').checked,
                  tags: el.querySelector('#cp-tags').value.trim(),
                  notes: el.querySelector('#cp-notes').value.trim()
                });
                toast(`Linked clip to ${cand.label}.`, 'ok');
                close();
                if (onUpdated) onUpdated();
              } catch (err) {
                toast(err.message || 'Could not link the clip.', 'error');
                btn.disabled = false;
              }
            });
          });
        } catch (err) {
          if (candidatesEl) {
            candidatesEl.innerHTML = `<div class="cp-candidate-empty">${esc(err.message || 'Could not load replay times.')}</div>`;
          }
        }
      })();
    }
  });
}
