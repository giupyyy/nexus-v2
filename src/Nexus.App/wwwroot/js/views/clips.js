import { invoke } from '../bridge.js';
import { icon } from '../icons.js';
import { esc, fmtBytes, fmtDateTime, fmtDuration, emptyState, openModal, toast } from '../ui.js';
import { hydrateClipThumbs } from '../clip-thumbs.js';
import { openTopPlaysModal } from '../top-plays.js';
import { openObsSettingsModal } from '../obs-settings.js';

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
  let [clips, matches, obs] = await Promise.all([
    invoke('clips:list'),
    invoke('matches:list'),
    invoke('obs:status').catch(() => null)
  ]);

  let search = options?.search || '';
  let favOnly = false;
  let reviewOnly = false;
  let scanning = false;
  let searchTimer = 0;
  let activeFolder = null;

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
      const key = String(c.folderGroup || '').trim() || 'Ungrouped';
      if (!allFolderMap.has(key)) allFolderMap.set(key, []);
      allFolderMap.get(key).push(c);
    }
    if (activeFolder && !allFolderMap.has(activeFolder)) activeFolder = null;
    const folderEntries = [...allFolderMap.entries()]
      .map(([folder, list]) => ({
        folder,
        clips: [...list].sort((a, b) => String(clipWhen(b)).localeCompare(String(clipWhen(a)))),
        linked: list.filter(isLinked).length,
        review: list.filter((c) => c.needsReview).length
      }))
      .sort((a, b) => a.folder.localeCompare(b.folder, undefined, { sensitivity: 'base' }));
    const folderClips = activeFolder ? (allFolderMap.get(activeFolder) || []) : [];
    const filtered = folderClips.filter((c) => {
      if (favOnly && !c.isFavorite) return false;
      if (reviewOnly && !c.needsReview) return false;
      if (search) {
        const q = search.toLowerCase();
        if (!`${c.fileName} ${c.folderGroup} ${c.tags} ${linkText(c)}`
          .toLowerCase().includes(q)) return false;
      }
      return true;
    });
    const suggestedCount = clips.filter(isSuggested).length;
    const reviewCount = clips.filter((c) => c.needsReview).length;
    const activeFolderInfo = folderEntries.find((entry) => entry.folder === activeFolder) || null;
    const summaryCount = activeFolder ? folderClips.length : clips.length;
    const summaryLinked = activeFolder ? (activeFolderInfo?.linked || 0) : clips.filter(isLinked).length;

    root.innerHTML = `
      <div class="stack-16 clips-page">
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
            </div>` : ''}
            <div class="row-wrap clips-toolbar-actions">
              <details class="clip-tools-menu" id="cl-more-menu">
                <summary class="btn btn-sm" title="More clip tools">${icon('grip', 14)}<span>Tools</span></summary>
                <div class="clip-tools-pop">
                  <button class="btn btn-sm" id="cl-recheck-links" type="button" title="Check automatic links against exact replay time">${icon('refresh', 14)}<span>Recheck Links</span></button>
                  <button class="btn btn-sm" id="clips-top-plays" type="button">${icon('star', 14)}<span>Top Plays</span></button>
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
                        return `
                        <article class="clip-card">
                          <div class="clip-thumb cl-play" data-id="${esc(c.id)}" data-clip-id="${esc(c.id)}" title="${esc(clipWhen(c) ? `Recorded: ${fmtDateTime(clipWhen(c))}${clipLength(c) ? ` · Length ${clipLength(c)}` : ''}` : '')}">
                            ${(c.duplicateCount > 0 || c.isFavorite) ? `<div class="clip-thumb-top">
                              ${c.duplicateCount > 0 ? `<span class="badge clip-dup-badge" title="${c.duplicateCount} other copy(ies) in other folders; counted once">${c.duplicateCount + 1} copies</span>` : ''}
                              ${c.isFavorite ? `<span class="badge badge-volt">${icon('star', 10)}</span>` : ''}
                            </div>` : ''}
                            <div class="clip-play-btn">${icon('play', 18)}</div>
                            <div class="clip-thumb-bottom">${fmtBytes(c.fileSizeBytes)}</div>
                          </div>
                          <div class="clip-body">
                            <div class="clip-name" title="${esc(c.fileName)}">${esc(c.fileName)}</div>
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
                                ${c.duplicateCount > 0 ? `<span class="badge clip-dup-inline" title="${c.duplicateCount} other copy(ies) in other folders; counted once">${c.duplicateCount} other cop${c.duplicateCount === 1 ? 'y' : 'ies'}</span>` : ''}
                              </div>
                              <div class="row" style="gap:2px">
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
                  const cover = entry.clips[0];
                  return `
                    <button class="clip-folder-card" type="button" data-clip-folder-open="${esc(entry.folder)}" title="Open ${esc(entry.folder)}">
                      <div class="clip-folder-cover clip-thumb" data-clip-id="${esc(cover.id)}">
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
                          ${entry.review > 0 ? `<span class="clip-folder-review">${entry.review} need${entry.review === 1 ? 's' : ''} review</span>` : '<span>Folder</span>'}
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
        render();
        requestAnimationFrame(() => root.scrollIntoView({ block: 'start' }));
      });
    });
    root.querySelector('#cl-back-folders')?.addEventListener('click', () => {
      activeFolder = null;
      search = '';
      favOnly = false;
      reviewOnly = false;
      render();
      requestAnimationFrame(() => root.scrollIntoView({ block: 'start' }));
    });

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
        const changed = Number(p?.changed) || 0;
        const skipped = Number(p?.skipped) || 0;
        const failed = Number(p?.failed) || 0;
        toast(`Indexed ${clips.length} clip(s). Changed ${changed}, skipped ${skipped}${failed > 0 ? `, failed ${failed}` : ''}.`, failed > 0 ? 'warn' : 'ok');
        await ctx.refreshShellStatus();
        scanning = false;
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
        playClip: (c) => openClipPlayerModal(c, matches, async () => { clips = await invoke('clips:list'); render(); })
      });
    });
    root.querySelector('#cl-empty-settings')?.addEventListener('click', () => ctx.navigate('settings'));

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
        clips = await invoke('clips:list');
        render();
      } catch (err) {
        toast(err.message || 'Could not recheck clip links.', 'error');
        if (btn) btn.disabled = false;
      }
    });

    root.querySelector('#cl-autolink')?.addEventListener('click', async () => {
      try {
        const r = await invoke('clips:autoLink');
        toast(`Linked ${r.linkedCount} clip(s) by matching timestamps.`, 'ok');
        clips = await invoke('clips:list');
        render();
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
          clips = await invoke('clips:list');
          render();
        } catch (err) {
          toast(err.message || 'Could not link the clip.', 'error');
          btn.disabled = false;
        }
      });
    });

    root.querySelectorAll('.cl-play').forEach((el) => {
      el.addEventListener('click', () => {
        const c = clips.find((x) => x.id === el.dataset.id);
        if (c) openClipPlayerModal(c, matches, async () => { clips = await invoke('clips:list'); render(); });
      });
    });

    root.querySelectorAll('.cl-manage').forEach((btn) => {
      btn.addEventListener('click', () => {
        const c = clips.find((x) => x.id === btn.dataset.id);
        if (c) openClipPlayerModal(c, matches, async () => { clips = await invoke('clips:list'); render(); });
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

  render();
  return () => clearTimeout(searchTimer);
}

export function openClipPlayerModal(clip, matches, onUpdated) {
  const timeLabel = timeSourceText(clip);
  const initialTimeValue = toLocalInputValue(clip.recordedAtUtc || clip.modifiedAtUtc || clip.createdAtUtc || '');
  const initialMetaParts = [clip.folderGroup, fmtBytes(clip.fileSizeBytes), fmtDateTime(clip.recordedAtUtc || clip.modifiedAtUtc || clip.createdAtUtc || '')];
  if (Number(clip.durationSeconds) > 0) initialMetaParts.push(fmtDuration(clip.durationSeconds));
  openModal({
    title: clip.fileName,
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
        } catch (err) {
          toast(err.message || 'Could not update the clip.', 'error');
          btn.disabled = false;
          return;
        }
        toast('Clip updated.', 'ok');
        close();
        if (onUpdated) onUpdated();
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
