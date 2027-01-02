import { invoke } from '../bridge.js';
import { icon } from '../icons.js';
import { esc, fmtBytes, fmtDateTime, fmtDuration, emptyState, openModal, toast } from '../ui.js';
import { hydrateClipThumbs } from '../clip-thumbs.js';
import { openTopPlaysModal } from '../top-plays.js';
import { openObsSettingsModal } from '../obs-settings.js';

export async function renderClips(root, ctx, options = {}) {
  let [clips, matches, obs] = await Promise.all([
    invoke('clips:list'),
    invoke('matches:list'),
    invoke('obs:status').catch(() => null)
  ]);

  let folderFilter = 'ALL';
  let search = options?.search || '';
  let favOnly = false;
  let searchTimer = 0;

  const render = () => {
    const searchWasFocused = document.activeElement?.id === 'cl-search';
    const caret = searchWasFocused ? { start: document.activeElement.selectionStart, end: document.activeElement.selectionEnd } : null;
    const groups = Array.from(new Set(clips.map((c) => c.folderGroup))).sort();
    const clipWhen = (c) => c.recordedAtUtc || c.modifiedAtUtc || c.createdAtUtc || '';
    const clipLength = (c) => Number(c.durationSeconds) > 0 ? fmtDuration(c.durationSeconds) : '';
    const isLinked = (c) => Boolean(c.matchId || c.trackedMatchId || c.sessionId);
    const linkText = (c) => c.matchLabel || c.trackedMatchLabel || (c.sessionName ? `Session · ${c.sessionName}` : '');
    const isSuggested = (c) => !isLinked(c) && Boolean(c.suggestedMatchId || c.suggestedTrackedMatchId || c.suggestedSessionId);
    const filtered = clips.filter((c) => {
      if (folderFilter !== 'ALL' && c.folderGroup !== folderFilter) return false;
      if (favOnly && !c.isFavorite) return false;
      if (search) {
        const q = search.toLowerCase();
        if (!`${c.fileName} ${c.folderGroup} ${c.tags} ${linkText(c)}`
          .toLowerCase().includes(q)) return false;
      }
      return true;
    });
    const suggestedCount = clips.filter(isSuggested).length;

    root.innerHTML = `
      <div class="stack-16">
        <div class="row-between" style="flex-wrap:wrap;gap:12px">
          <div class="row-wrap">
            <span class="stat-chip">Total <strong>${clips.length}</strong></span>
            <span class="stat-chip">Linked <strong>${clips.filter(isLinked).length}</strong></span>
            ${suggestedCount > 0 ? `<span class="stat-chip" style="color:var(--accent-cyan)">Suggested links <strong>${suggestedCount}</strong></span>` : ''}
            ${obs?.enabled ? `<span class="stat-chip" style="color:var(--accent-cyan)">OBS <strong>On</strong></span>` : ''}
          </div>
          <div class="row-wrap">
            ${suggestedCount > 0 ? `<button class="btn btn-sm btn-cyan" id="cl-autolink" type="button">${icon('link', 14)}<span>Auto-Link (${suggestedCount})</span></button>` : ''}
            <button class="btn btn-sm btn-cyan" id="clips-top-plays" type="button">${icon('star', 14)}<span>Top Plays</span></button>
            <button class="btn btn-sm ${obs?.enabled ? 'btn-cyan' : ''}" id="clips-obs-save" type="button" title="${obs?.enabled ? 'Save a clip from the OBS Replay Buffer' : 'Set up OBS Studio clip saving'}">${icon('zap', 14)}<span>Save OBS Clip</span></button>
            <button class="btn btn-sm" id="clips-obs-settings" type="button" title="OBS Studio settings">${icon('settings', 14)}<span>OBS${obs?.enabled ? ' · On' : ''}</span></button>
            <button class="btn btn-sm" id="cl-rescan" type="button">${icon('refresh', 14)}<span>Rescan Folders</span></button>
          </div>
        </div>

        <div class="row-wrap" style="gap:10px">
          <input class="input" id="cl-search" value="${esc(search)}" placeholder="Search clip filename, tag, or match…" style="max-width:300px" />
          <select class="select" id="cl-folder" style="width:190px">
            <option value="ALL" ${folderFilter === 'ALL' ? 'selected' : ''}>All Folders (${clips.length})</option>
            ${groups.map((g) => `<option value="${esc(g)}" ${folderFilter === g ? 'selected' : ''}>${esc(g)}</option>`).join('')}
          </select>
          <button class="btn btn-sm ${favOnly ? 'btn-cyan' : ''}" id="cl-fav" type="button">${icon('star', 13)}<span>Favorites</span></button>
        </div>

        ${filtered.length === 0
          ? emptyState({
              iconName: 'clips',
              title: clips.length === 0 ? 'No video clips indexed yet' : 'No clips match your filters',
              desc: 'Choose a clips folder in Settings, then rescan to index .mp4/.mkv/.mov files. Clips link to replays when their times overlap.',
              actionHtml: `<button class="btn btn-primary btn-sm" id="cl-empty-scan" type="button">${icon('refresh', 14)}<span>Rescan Folders</span></button><button class="btn btn-sm" id="cl-empty-settings" type="button">${icon('settings', 14)}<span>Clips Settings</span></button>`
            })
          : `<div class="clips-grid">
              ${filtered.map((c) => `
                <article class="clip-card">
                  <div class="clip-thumb cl-play" data-id="${esc(c.id)}" data-clip-id="${esc(c.id)}" title="${esc(clipWhen(c) ? `Recorded: ${fmtDateTime(clipWhen(c))}${clipLength(c) ? ` · Length ${clipLength(c)}` : ''}` : '')}">
                    <div class="clip-thumb-top">
                      <span class="badge">${esc(c.folderGroup)}</span>
                      ${c.isFavorite ? `<span class="badge badge-volt">${icon('star', 10)}</span>` : ''}
                    </div>
                    <div class="clip-play-btn">${icon('play', 18)}</div>
                    <div class="clip-thumb-bottom">${fmtBytes(c.fileSizeBytes)}</div>
                  </div>
                  <div class="clip-body">
                    <div class="clip-name" title="${esc(c.fileName)}">${esc(c.fileName)}</div>
                    <div style="font-size:11px;color:var(--text-muted)">${fmtDateTime(clipWhen(c))}${clipLength(c) ? ` · ${esc(clipLength(c))}` : ''}</div>
                    <div class="row-between" style="margin-top:2px">
                      ${linkText(c)
                        ? `<span class="badge badge-cyan">${icon('link', 10)} ${esc(linkText(c))}</span>`
                        : c.suggestedMatchLabel
                          ? `<button class="btn btn-xs btn-cyan cl-accept-link" data-id="${esc(c.id)}" type="button" title="Link this clip automatically">${icon('link', 11)} Link ${esc(c.suggestedMatchLabel.split(' · ')[0])}</button>`
                          : `<span class="badge">Unlinked</span>`}
                      <div class="row" style="gap:2px">
                        <button class="icon-btn cl-reveal" data-path="${esc(c.filePath)}" title="Copy clip path" style="width:26px;height:26px">${icon('copy', 13)}</button>
                        <button class="icon-btn cl-manage" data-id="${esc(c.id)}" title="Link match & edit details" style="width:26px;height:26px">${icon('edit', 13)}</button>
                      </div>
                    </div>
                  </div>
                </article>
              `).join('')}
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
    root.querySelector('#cl-folder')?.addEventListener('change', (e) => { folderFilter = e.target.value; render(); });
    root.querySelector('#cl-fav')?.addEventListener('click', () => { favOnly = !favOnly; render(); });

    const doScan = async (e) => {
      const btn = e?.currentTarget;
      if (btn?.disabled) return;
      if (btn) btn.disabled = true;
      try {
        clips = await invoke('clips:scan');
        toast(`Indexed ${clips.length} clip(s).`, 'ok');
        await ctx.refreshShellStatus();
        render();
      } catch (err) {
        toast(err.message || 'Could not scan clips. Check the clip folders in Settings.', 'error');
        if (btn) btn.disabled = false;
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

    hydrateClipThumbs(root, filtered);
  };

  render();
  return () => clearTimeout(searchTimer);
}

export function openClipPlayerModal(clip, matches, onUpdated) {
  openModal({
    title: clip.fileName,
    size: 'video',
    bodyHtml: `
      <video class="video-player" controls preload="metadata" src="${esc(clip.mediaUrl)}"></video>
      <div class="row-between" style="flex-wrap:wrap;gap:8px;font-size:12px;color:var(--text-muted)">
        <span class="mono">${esc(clip.folderGroup)} · ${fmtBytes(clip.fileSizeBytes)} · ${fmtDateTime(clip.recordedAtUtc || clip.modifiedAtUtc || clip.createdAtUtc || '')}${Number(clip.durationSeconds) > 0 ? ` · ${fmtDuration(clip.durationSeconds)}` : ''}</span>
        <div class="row-wrap">
          <button class="btn btn-xs" id="cp-copy" type="button">${icon('copy', 12)}<span>Copy Clip Path</span></button>
        </div>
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
    }
  });
}
