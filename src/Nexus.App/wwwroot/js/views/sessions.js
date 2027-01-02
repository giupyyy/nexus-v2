import { invoke, on } from '../bridge.js';
import { icon } from '../icons.js';
import { esc, fmtBytes, fmtDuration, fmtDateTime, fmtElapsed, fmtRelative, emptyState, openModal, toast } from '../ui.js';
import { openSessionShareModal } from '../share.js';
import { openAddNoteModal } from '../session-notes.js';
import { openClipPlayerModal } from './clips.js';
import { hydrateClipThumbs } from '../clip-thumbs.js';
import { openSmartRecapModal } from '../clip-studio.js';

const GAME_ORDER = ['fortnite', 'valorant', 'cs2', 'lol', 'dota2', 'pubg', 'rocketleague', 'general'];
const GAME_META = {
  fortnite: { name: 'Fortnite', icon: 'target' },
  general: { name: 'Any game', icon: 'sessions' },
  valorant: { name: 'Valorant', icon: 'flame' },
  cs2: { name: 'Counter-Strike 2', icon: 'zap' },
  lol: { name: 'League of Legends', icon: 'star' },
  dota2: { name: 'Dota 2', icon: 'shield' },
  pubg: { name: 'PUBG: Battlegrounds', icon: 'radar' },
  rocketleague: { name: 'Rocket League', icon: 'star' }
};
const gameIdOf = (s) => String(s?.game || 'general').toLowerCase();
const gameMetaOf = (id) => GAME_META[id] || { name: id ? String(id).replace(/^\w/, (c) => c.toUpperCase()) : 'Other', icon: 'sessions' };
const baseName = (p) => String(p || '').split(/[\\/]/).pop();
const offsetLabel = (sec) => {
  const s = Math.max(0, Math.floor(Number(sec) || 0));
  const m = Math.floor(s / 60);
  return `${m}m ${String(s % 60).padStart(2, '0')}s`;
};
const linkedClipsSectionHtml = (clips) => `
  <div class="ses-section" id="ses-clips-section">
    <div class="ses-section-head">
      <div class="card-title">${icon('clips', 14)}<span>Linked clips</span></div>
      <div class="row" style="gap:8px;align-items:center">
        <span class="badge" id="ses-clips-count">${clips.length}</span>
        <button class="btn btn-xs" id="ses-clips-settings" type="button" title="Clips folder and auto-link settings">${icon('settings', 12)}<span>Clip settings</span></button>
      </div>
    </div>
    ${clips.length === 0
      ? `<div class="mini-empty ses-clips-empty">${icon('clips', 15)}<span>No clips linked to this session yet. A clip links automatically when its time overlaps a replay or the session time. Clip folders are set in Settings → Clips.</span></div>`
      : `<div class="ses-clips-grid" id="ses-clips-grid">
          ${clips.map((c) => {
            const when = c.recordedAtUtc || c.modifiedAtUtc || c.createdAtUtc || '';
            const length = Number(c.durationSeconds) > 0 ? fmtDuration(c.durationSeconds) : '';
            const linkLabel = c.matchLabel || c.trackedMatchLabel || c.sessionName || '';
            const isMatchLink = !!(c.matchId || c.trackedMatchId);
            const timeSource = c.timeSource || (c.recordedAtUtc ? 'video' : 'file');
            const timeLabel = timeSource === 'manual' ? 'Manual time' : timeSource === 'video' ? 'Video time' : 'File time';
            const timeTitle = timeSource === 'manual'
              ? 'Clip time set by hand'
              : timeSource === 'video'
                ? 'Clip time read from the video file'
                : 'No time in the video; using the file time only';
            return `<article class="ses-clip-card" data-clip-id="${esc(c.id)}">
              <div class="ses-clip-thumb clip-thumb" data-clip-id="${esc(c.id)}" data-path="${esc(c.filePath)}">
                <div class="clip-play-btn">${icon('play', 15)}</div>
                <div class="clip-thumb-bottom">${esc(fmtRelative(when))}</div>
              </div>
              <div class="ses-clip-body">
                <div class="ses-clip-name" title="${esc(c.fileName)}">${esc(c.fileName)}</div>
                <div class="ses-clip-meta">
                  <span class="ses-clip-when" title="Clip recorded time${length ? ' and length' : ''}">${esc(fmtDateTime(when))}${length ? ` · ${esc(length)}` : ''}</span>
                  ${isMatchLink && linkLabel ? `<span class="badge badge-cyan ses-clip-link" title="Linked by replay time">${icon('link', 10)} ${esc(linkLabel)}</span>` : `<span class="badge" title="Inside the session time">${icon('play', 10)} Session time</span>`}
                  <span class="badge ${timeSource === 'file' ? 'badge-warn' : ''} ses-clip-time-source" title="${esc(timeTitle)}">${esc(timeLabel)}</span>
                  ${c.needsReview ? `<span class="badge badge-warn ses-clip-review" title="${esc(c.reviewReason || 'Set the clip time or confirm the link.')}">${icon('info', 10)} Needs review</span>` : ''}
                  ${Number(c.duplicateCount) > 0 ? `<span class="badge ses-clip-copies" title="Same video in other folders; counted once">${Number(c.duplicateCount) + 1} copies</span>` : ''}
                </div>
                <div class="row-wrap ses-clip-actions">
                  <button class="btn btn-xs btn-primary ses-clip-play" data-id="${esc(c.id)}" type="button">${icon('play', 11)}<span>Play</span></button>
                  <button class="btn btn-xs ses-clip-reveal" data-path="${esc(c.filePath)}" type="button" title="Show clip file in its folder">${icon('folder', 11)}</button>
                </div>
              </div>
            </article>`;
          }).join('')}
        </div>`}
  </div>`;

const sessionTimelineHtml = (session, archived, tracked, clips) => {
  const toMs = (value) => {
    if (!value) return null;
    const t = Date.parse(value);
    return Number.isFinite(t) ? t : null;
  };
  const rows = [];
  const points = [];
  const addPoint = (ms) => { if (ms !== null && Number.isFinite(ms)) points.push(ms); };

  const sessionStart = toMs(session?.startedAtUtc);
  const sessionEnd = toMs(session?.endedAtUtc);
  addPoint(sessionStart);
  addPoint(sessionEnd !== null ? sessionEnd : (session?.status === 'active' ? Date.now() : sessionStart));

  (archived || []).forEach((m) => {
    const start = toMs(m.recordedAtUtc);
    if (start === null) return;
    const dur = Number(m.durationSeconds) > 0 ? Number(m.durationSeconds) : 0;
    const end = start + dur * 1000;
    addPoint(start); addPoint(end);
    rows.push({
      kind: 'replay',
      id: m.id || '',
      label: m.label || `Game ${m.gameNumber || ''}`.trim(),
      start, end, dur,
      warn: Number(m.timingMismatchSeconds) >= 120,
      title: `${m.label || 'Replay'} · ${fmtDateTime(m.recordedAtUtc)}${dur ? ` · ${fmtDuration(dur)}` : ''}${Number(m.timingMismatchSeconds) >= 120 ? ' · time refreshed from replay header' : ''}`
    });
  });

  (tracked || []).forEach((m) => {
    const start = toMs(m.startedAtUtc);
    if (start === null) return;
    const dur = Number(m.durationSeconds) > 0 ? Number(m.durationSeconds) : 0;
    const ended = toMs(m.endedAtUtc);
    const end = ended !== null && ended >= start ? ended : start + dur * 1000;
    addPoint(start); addPoint(end);
    const label = m.label || [m.map, m.agent].filter(Boolean).join(' · ') || m.mode || 'Tracked match';
    rows.push({
      kind: 'tracked',
      id: m.id || '',
      label,
      start, end, dur,
      warn: false,
      title: `${label} · ${fmtDateTime(m.startedAtUtc)} · ${fmtDuration(Math.max(0, (end - start) / 1000))}`
    });
  });

  (clips || []).forEach((c) => {
    const when = c.recordedAtUtc || c.modifiedAtUtc || c.createdAtUtc || '';
    const start = toMs(when);
    if (start === null) return;
    const dur = Number(c.durationSeconds) > 0 ? Number(c.durationSeconds) : 0;
    const end = start + dur * 1000;
    addPoint(start); addPoint(end);
    rows.push({
      kind: 'clip',
      id: c.id || '',
      label: c.fileName || 'Clip',
      start, end, dur,
      warn: !!c.needsReview,
      title: `${c.fileName || 'Clip'} · ${fmtDateTime(when)}${dur ? ` · ${fmtDuration(dur)}` : ' · no length'}`
    });
  });

  const hhmm = (ms) => new Date(ms).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });

  if (points.length === 0) {
    return `
      <div class="ses-section ses-timeline-section" id="ses-timeline">
        <div class="ses-section-head">
          <div class="card-title">${icon('sessions', 14)}<span>Session timeline</span></div>
        </div>
        <div class="mini-empty ses-timeline-empty">${icon('info', 15)}<span>No replay or clip times in this session yet. Start replay timing or add a linked clip to see the timeline.</span></div>
      </div>`;
  }

  let min = Math.min(...points);
  let max = Math.max(...points);
  const span = max - min;
  const pad = Math.max(5000, span * 0.02);
  min -= pad;
  max += span === 0 ? Math.max(30000, pad * 2) : pad;
  const total = Math.max(1, max - min);
  const pct = (ms) => Math.max(0, Math.min(100, ((ms - min) / total) * 100));

  const rowHtml = rows.map((r) => {
    const left = pct(r.start);
    const right = pct(r.end);
    const width = r.kind === 'clip' && r.dur <= 0
      ? 1
      : Math.max(r.kind === 'clip' ? 0.8 : 0.4, right - left);
    const cls = r.kind === 'replay'
      ? `ses-timeline-replay${r.warn ? ' is-warn' : ''}`
      : r.kind === 'tracked' ? 'ses-timeline-tracked' : `ses-timeline-clip${r.warn ? ' is-warn' : ''}`;
    const bar = r.kind === 'clip'
      ? `<button type="button" class="ses-timeline-bar ${cls}" data-clip-id="${esc(r.id)}" style="left:${left.toFixed(3)}%;width:${width.toFixed(3)}%" title="${esc(r.title)}" aria-label="Play clip ${esc(r.label)}"><span class="ses-timeline-bar-text">${esc(r.label)}</span></button>`
      : `<div class="ses-timeline-bar ${cls}" style="left:${left.toFixed(3)}%;width:${width.toFixed(3)}%" title="${esc(r.title)}"><span class="ses-timeline-bar-text">${esc(r.label)}</span></div>`;
    return `<div class="ses-timeline-row">
        <div class="ses-timeline-row-label" title="${esc(r.label)}">${esc(r.label)}</div>
        <div class="ses-timeline-track">${bar}</div>
      </div>`;
  }).join('');

  return `
    <div class="ses-section ses-timeline-section" id="ses-timeline">
      <div class="ses-section-head">
        <div class="card-title">${icon('sessions', 14)}<span>Session timeline</span></div>
        <div class="ses-timeline-legend">
          <span><i class="ses-timeline-dot replay"></i>Replay</span>
          <span><i class="ses-timeline-dot tracked"></i>Tracked</span>
          <span><i class="ses-timeline-dot clip"></i>Clip</span>
        </div>
      </div>
      <div class="ses-timeline-axis">
        <span>${esc(hhmm(min + (max - min) * 0.02))}</span>
        <span>${esc(hhmm(min + (max - min) * 0.5))}</span>
        <span>${esc(hhmm(max - (max - min) * 0.02))}</span>
      </div>
      <div class="ses-timeline-rows">${rowHtml}</div>
      <div class="ses-timeline-hint">Bars use the same time scale. Click a clip bar to play it.</div>
    </div>`;
};

const notesSectionHtml = (notes) => `
  <div class="ses-section" id="ses-notes-section">
    <div class="ses-section-head">
      <div class="card-title">${icon('edit', 14)}<span>Session notes</span></div>
      <div class="row" style="gap:8px;align-items:center">
        <span class="badge">${notes.length}</span>
        <button class="btn btn-sm" id="ses-add-note-btn" type="button">${icon('plus', 13)}<span>Add Note</span></button>
      </div>
    </div>
    ${notes.length === 0
      ? `<div class="mini-empty ses-notes-empty">${icon('info', 15)}<span>No notes yet. Add a quick note during or after a session to remember key moments.</span></div>`
      : `<div class="ses-notes-list">
          ${notes.map((n) => `
            <div class="ses-note-row" data-note-id="${esc(n.id)}">
              <div class="ses-note-time" title="Time since the session started">+${esc(offsetLabel(n.offsetSeconds))}</div>
              <div class="ses-note-main">
                <div class="ses-note-text">${esc(n.text)}</div>
                <div class="ses-note-meta">
                  <span>${esc(fmtDateTime(n.createdAtUtc))}</span>
                  ${n.nearestMatchLabel ? `<span class="ses-note-link">${icon('matches', 11)} Near ${esc(n.nearestMatchLabel)}</span>` : ''}
                  ${n.nearestClipLabel ? `<span class="ses-note-link">${icon('clips', 11)} Near ${esc(n.nearestClipLabel)}</span>` : ''}
                </div>
              </div>
              <button class="icon-btn ses-note-del" data-id="${esc(n.id)}" type="button" title="Delete note" aria-label="Delete note">${icon('trash', 13)}</button>
            </div>`).join('')}
        </div>`}
  </div>`;

export async function renderSessions(root, ctx, options = {}) {
  const [sessions, tournaments, dash] = await Promise.all([
    invoke('sessions:list'),
    invoke('tournaments:list'),
    invoke('dashboard:get')
  ]);

  const active = dash.activeSession;
  const watcher = dash.watcher;
  let selectedId = options.selectedId || active?.id || sessions[0]?.id || null;
  let detail = null;
  let notes = [];
  if (selectedId) {
    const [detailRes, notesRes] = await Promise.all([
      invoke('sessions:get', { id: selectedId }),
      invoke('notes:list', { sessionId: selectedId }).catch(() => ({ notes: [] }))
    ]);
    detail = detailRes;
    notes = Array.isArray(notesRes?.notes) ? notesRes.notes : [];
  }
  const archived = detail?.matches || [];
  const tracked = detail?.tracked || [];
  const clips = Array.isArray(detail?.clips) ? detail.clips : [];
  const deathOf = (m) => (m.deaths !== null && m.deaths !== undefined) ? m.deaths : (m.placement === 1 ? 0 : m.placement ? 1 : null);
  const trackedDeathOf = (m) => {
    if (m.deaths !== null && m.deaths !== undefined) return m.deaths;
    if ((m.game === 'fortnite' || m.game === 'pubg') && m.placement) return Number(m.placement) === 1 ? 0 : 1;
    return null;
  };
  const totalGames = archived.length + tracked.length;
  const totalElims = archived.reduce((a, m) => a + (m.eliminations ?? 0), 0) + tracked.reduce((a, m) => a + (m.kills ?? 0), 0);
  const totalDeaths = archived.reduce((a, m) => a + (deathOf(m) ?? 0), 0) + tracked.reduce((a, m) => a + (trackedDeathOf(m) ?? 0), 0);
  const totalAssists = archived.reduce((a, m) => a + (m.assists ?? 0), 0) + tracked.reduce((a, m) => a + (m.assists ?? 0), 0);
  const totalWins = archived.filter((m) => m.placement === 1).length
    + tracked.filter((m) => m.win === true || (m.win !== true && m.win !== false && Number(m.placement) === 1)).length;

  const groupIds = [...GAME_ORDER];
  for (const s of sessions) {
    const id = gameIdOf(s);
    if (!groupIds.includes(id)) groupIds.push(id);
  }
  const groups = groupIds.map((id) => ({
    id,
    meta: gameMetaOf(id),
    sessions: sessions.filter((s) => gameIdOf(s) === id)
  })).filter((g) => g.sessions.length > 0);
  const detailGame = gameMetaOf(gameIdOf(detail?.session));

  root.innerHTML = `
    <div class="stack-16">
      <!-- Top Control Bar -->
      <section class="card ${active ? 'hero-card session-active' : ''}" style="padding:18px 20px">
        <div class="row-between" style="flex-wrap:wrap;gap:14px">
          <div class="stack-8">
            <div class="row-wrap">
              ${active
                ? `<span class="badge badge-volt"><span class="status-dot live" style="width:6px;height:6px"></span> SESSION ACTIVE</span>
                   <span class="mono" style="font-size:12px;color:var(--text-secondary)" id="ses-timer">${fmtElapsed(active.startedAtUtc)}</span>`
                : `<span class="badge">NO ACTIVE SESSION</span>`}
              ${String(watcher.sourceFolder || '').trim()
                ? `<span class="badge ${watcher.sourceFolderExists ? 'badge-ok' : 'badge-warn'}">${watcher.sourceFolderExists ? `${watcher.sourceReplayCount} replay files found` : 'Replay folder missing'}</span>`
                : `<span class="badge">Replay watcher optional</span>`}
              <span class="badge">${sessions.length} session${sessions.length === 1 ? '' : 's'} saved</span>
            </div>
            <div style="font-size:12.5px;color:var(--text-secondary)">
              ${active
                ? `Recording into <strong>${esc(active.name)}</strong> (${esc((GAME_META[gameIdOf(active)] || {}).name || 'Any game')}). Enabled games attach their finished matches automatically.`
                : 'Start a session before you play, or let NEXUS track enabled games automatically (see Settings).'}
            </div>
            ${String(watcher.sourceFolder || '').trim() ? `<div style="font-size:11.5px;color:var(--text-muted)" class="mono">Replay folder (read-only): ${esc(watcher.sourceFolder)}</div>` : ''}
            ${watcher.lastError ? `<div style="font-size:12px;color:var(--warn)">${esc(watcher.lastError)}</div>` : ''}
          </div>
          <div class="row-wrap">
            <button class="btn" id="ses-bundle-import-btn" type="button" title="Import one session bundle (.nexus-session.zip)">${icon('upload', 15)}<span>Import Bundle</span></button>
            <button class="btn" id="ses-organize-btn" type="button" title="Rename archived replay files and folders to match their session names">${icon('folder', 15)}<span>Organize Files</span></button>
            <button class="btn" id="ses-import-btn" type="button">${icon('download', 15)}<span>Scan &amp; Import Replays</span></button>
            ${active
              ? `<button class="btn btn-danger" id="ses-stop-btn" type="button">${icon('stop', 15)}<span>Stop Session</span></button>`
              : `<button class="btn btn-primary" id="ses-start-btn" type="button">${icon('play', 15)}<span>Start Session</span></button>`}
          </div>
        </div>
      </section>

      <section class="grid-12">
        <!-- Session List -->
        <div class="card col-span-4">
          <div class="card-header">
            <div class="card-title">${icon('sessions', 15)}<span>Sessions (${sessions.length})</span></div>
          </div>
          ${sessions.length === 0
            ? emptyState({
                iconName: 'sessions',
                title: 'No sessions recorded',
                desc: 'Start a session before queuing up, or import existing replays.'
              })
            : `<div class="ses-folders">
                ${groups.map((g) => `
                  <div class="ses-folder" data-folder="${esc(g.id)}">
                    <button class="ses-folder-head" type="button" data-folder-toggle="${esc(g.id)}" aria-expanded="true">
                      <span class="ses-folder-ic">${icon(g.meta.icon, 14)}</span>
                      <span class="ses-folder-name">${esc(g.meta.name)}</span>
                      <span class="ses-folder-count">${g.sessions.length}</span>
                      <span class="ses-folder-caret">${icon('arrowDown', 13)}</span>
                    </button>
                    <div class="ses-folder-body">
                      ${g.sessions.map((s) => `
                        <button class="ses-pick ${s.id === selectedId ? 'active' : ''}" type="button" data-id="${esc(s.id)}">
                          <span class="ses-pick-main">
                            <span class="ses-pick-name">${esc(s.name)}</span>
                            <span class="ses-pick-sub">${fmtDateTime(s.startedAtUtc)} · ${esc(s.mode || '—')}</span>
                          </span>
                          <span class="ses-pick-side">
                            ${s.status === 'active' ? '<span class="badge badge-volt">LIVE</span>' : ''}
                            <span class="ses-pick-count" title="Matches">${s.matchCount}</span>
                          </span>
                        </button>`).join('')}
                    </div>
                  </div>`).join('')}
              </div>`}
        </div>

        <!-- Selected Session Detail -->
        <div class="card col-span-8">
          ${!detail
            ? emptyState({
                iconName: 'folder',
                title: 'Select or start a session',
                desc: 'Pick a session folder on the left to see its replays and tracked matches.'
              })
            : `
              <div class="card-header ses-detail-head">
                <div class="ses-detail-main">
                  <div class="row" style="gap:8px;align-items:center;flex-wrap:wrap">
                    <h3 style="font-family:var(--font-display);font-size:18px;font-weight:700">${esc(detail.session.name)}</h3>
                    ${detail.session.status === 'active' ? `<span class="badge badge-volt">ACTIVE</span>` : `<span class="badge">COMPLETED</span>`}
                    <span class="badge ses-game-badge">${icon(detailGame.icon, 11)} ${esc(detailGame.name)}</span>
                  </div>
                  <div class="card-sub">${fmtDateTime(detail.session.startedAtUtc)} · ${esc(detail.session.mode || 'No mode')} ${detail.session.tournamentName ? `· ${esc(detail.session.tournamentName)}` : ''}</div>
                </div>
                <div class="ses-detail-actions">
                  <span class="ses-selected-count" id="ses-selected-count">0 selected</span>
                  <button class="btn btn-sm" id="ses-merge-btn" type="button" title="Merge this session into another session" ${detail.session.status === 'active' ? 'disabled' : ''}>${icon('arrowRight', 14)}<span>Merge</span></button>
                  <button class="btn btn-sm" id="ses-move-btn" type="button" title="Move selected matches to another session" ${detail.session.status === 'active' ? 'disabled' : ''}>${icon('folder', 14)}<span>Move Selected</span></button>
                  <button class="btn btn-sm" id="ses-split-btn" type="button" title="Split selected matches into a new session" ${detail.session.status === 'active' ? 'disabled' : ''}>${icon('sessions', 14)}<span>Split Selected</span></button>
                  <button class="btn btn-sm" id="ses-bundle-export-btn" type="button" title="Export this session as a portable review bundle">${icon('download', 14)}<span>Export Bundle</span></button>
                  <button class="btn btn-sm" id="ses-share-btn" type="button">${icon('share', 14)}<span>Share Image</span></button>
                  <button class="btn btn-sm" id="ses-recap-video-btn" type="button" title="Build a video with the session title, stats and linked clips">${icon('clips', 14)}<span>Recap Video</span></button>
                  ${clips.length > 0 ? `<button class="btn btn-sm" id="ses-smart-recap-btn" type="button" title="Pick the best clips and best 15 seconds from this session">${icon('sparkles', 14)}<span>Highlight Recap</span></button>` : ''}
                  <button class="btn btn-sm" id="ses-open-archive" type="button" title="Copy archive folder path">${icon('copy', 14)}<span>Copy Path</span></button>
                  <button class="btn btn-sm" id="ses-edit-btn" type="button">${icon('edit', 14)}<span>Edit</span></button>
                  <button class="btn btn-sm btn-danger" id="ses-delete-btn" type="button" title="Delete session" aria-label="Delete session">${icon('trash', 14)}</button>
                </div>
              </div>

              <div class="row-wrap" style="margin-bottom:14px">
                <span class="stat-chip">Games <strong>${totalGames}</strong></span>
                <span class="stat-chip">Elims <strong>${totalElims}</strong></span>
                <span class="stat-chip">Deaths <strong>${totalDeaths}</strong></span>
                <span class="stat-chip">Assists <strong>${totalAssists}</strong></span>
                <span class="stat-chip">K/D <strong>${totalDeaths > 0 ? (totalElims / totalDeaths).toFixed(2) : '—'}</strong></span>
                <span class="stat-chip">Wins <strong>${totalWins}</strong></span>
                <span class="stat-chip">Clips <strong>${clips.length}</strong></span>
                ${detail.session.tournamentId ? `<span class="stat-chip" style="color:var(--accent-volt)">Points <strong>${detail.session.totalPoints}</strong></span>` : ''}
              </div>

              ${detail.session.notes ? `<div class="notice-bar" style="margin-bottom:14px">${icon('info', 15)}<span>${esc(detail.session.notes)}</span></div>` : ''}

              ${sessionTimelineHtml(detail.session, archived, tracked, clips)}

              ${totalGames === 0
                ? emptyState({
                    iconName: 'shield',
                    title: 'No matches in this session yet',
                    desc: ['fortnite', 'general'].includes(gameIdOf(detail.session))
                      ? 'Play an enabled game during this session and finished matches appear here. Finished .replay files are copied into the session folder and named after the session when it ends. Or import existing replays now.'
                      : 'Play a tracked match for this game. NEXUS adds it to this session automatically.',
                    actionHtml: ['fortnite', 'general'].includes(gameIdOf(detail.session))
                      ? `<button class="btn btn-sm" id="ses-empty-import" type="button">${icon('download', 14)}<span>Import Existing Replays</span></button>`
                      : ''
                  })
                : `
                  ${archived.length > 0 ? `
                    <div class="ses-section">
                      <div class="ses-section-head">
                        <div class="card-title">${icon('matches', 14)}<span>Matches &amp; replays</span></div>
                        <span class="badge">${archived.length}</span>
                      </div>
                      <div class="table-wrap">
                        <table class="data-table" id="ses-archive-table">
                          <thead>
                            <tr>
                              <th>Game</th>
                              <th>Recorded</th>
                              <th>Duration</th>
                              <th>Place</th>
                              <th>Elims</th>
                              <th>Deaths</th>
                              <th>Assists</th>
                              <th>Dmg</th>
                              <th>Size</th>
                              <th></th>
                            </tr>
                          </thead>
                          <tbody>
                            ${[...archived].sort((a, b) => a.gameNumber - b.gameNumber).map((m) => `
                              <tr>
                                <td>
                                  <div class="row" style="gap:6px;align-items:center">
                                    <input type="checkbox" class="ses-select-cb ses-archive-cb" data-id="${esc(m.id)}" title="Select replay" aria-label="Select ${esc(m.label)}" />
                                    <span style="font-weight:700">${esc(m.label)}</span>
                                    ${m.isEncrypted ? `<span class="badge" title="Encrypted replay internals">${icon('lock', 10)} Enc</span>` : ''}
                                    ${Number(m.timingMismatchSeconds) >= 120 ? `<span class="badge badge-warn" title="Replay header time differed by about ${Math.round(Number(m.timingMismatchSeconds) / 60)} minute(s); stored time now uses the replay header.">Time updated</span>` : ''}
                                  </div>
                                  <div class="mono ses-archive-file" title="${esc(baseName(m.archivedFilePath) || m.originalFileName)} · Original file: ${esc(m.originalFileName || 'none')}">${esc(baseName(m.archivedFilePath) || m.originalFileName || 'Manual entry · no replay file')}</div>
                                </td>
                                <td style="font-size:12px;color:var(--text-secondary);white-space:nowrap">${fmtDateTime(m.recordedAtUtc)}</td>
                                <td class="mono">${fmtDuration(m.durationSeconds)}</td>
                                <td class="mono">${m.placement ? `#${m.placement}` : ((m.archivedFilePath || m.originalFileName) ? `<span class="badge badge-warn">Missing</span>` : `<span class="badge">Manual</span>`)}</td>
                                <td class="mono">${m.eliminations !== null && m.eliminations !== undefined ? m.eliminations : '—'}</td>
                                <td class="mono">${deathOf(m) !== null ? deathOf(m) : '—'}</td>
                                <td class="mono">${m.assists !== null && m.assists !== undefined ? m.assists : '—'}</td>
                                <td class="mono">${m.damageDealt !== null && m.damageDealt !== undefined ? m.damageDealt : '—'}</td>
                                <td class="mono" style="color:var(--text-muted)">${m.fileSizeBytes ? fmtBytes(m.fileSizeBytes) : '—'}</td>
                                <td style="text-align:right;white-space:nowrap">
                                  <button class="icon-btn ses-open-replay" data-path="${esc(m.archivedFilePath)}" title="Open replay in its Windows app" aria-label="Open replay" ${m.archivedFilePath ? '' : 'disabled'}>${icon('play', 14)}</button>
                                  <button class="icon-btn ses-reveal-replay" data-path="${esc(m.archivedFilePath)}" title="Show replay file in its folder" aria-label="Show replay in folder" ${m.archivedFilePath ? '' : 'disabled'}>${icon('folder', 14)}</button>
                                  <button class="icon-btn ses-edit-match" data-id="${esc(m.id)}" title="Edit stats">${icon('edit', 14)}</button>
                                  <button class="icon-btn ses-reveal-match" data-path="${esc(m.archivedFilePath)}" title="Copy archived copy path">${icon('copy', 14)}</button>
                                </td>
                              </tr>
                            `).join('')}
                          </tbody>
                        </table>
                      </div>
                    </div>` : ''}
                  ${tracked.length > 0 ? `
                    <div class="ses-section">
                      <div class="ses-section-head">
                        <div class="card-title">${icon('radar', 14)}<span>Tracked matches</span></div>
                        <span class="badge">${tracked.length}</span>
                      </div>
                      <div class="table-wrap">
                        <table class="data-table" id="ses-tracked-table">
                          <thead>
                            <tr>
                              <th>Match</th>
                              <th>Result</th>
                              <th class="num">K</th>
                              <th class="num">D</th>
                              <th class="num">A</th>
                              <th class="num">K/D</th>
                              <th class="num">Dmg</th>
                              <th class="num">Duration</th>
                            </tr>
                          </thead>
                          <tbody>
                            ${[...tracked].sort((a, b) => new Date(a.startedAtUtc) - new Date(b.startedAtUtc)).map((m) => {
                              const k = m.kills;
                              const d = trackedDeathOf(m);
                              const kd = k !== null && k !== undefined && d !== null && d !== undefined && Number(d) > 0 ? (Number(k) / Number(d)).toFixed(2) : '—';
                              const isWin = m.win === true || (m.win !== true && m.win !== false && Number(m.placement) === 1);
                              const isLoss = m.win === false;
                              const resultText = isWin ? 'Win' : isLoss ? 'Loss' : (m.placement ? `#${m.placement}` : '—');
                              const title = [m.map, m.agent].filter(Boolean).join(' · ') || m.mode || 'Match';
                              const sub = [m.mode && m.map ? m.mode : '', fmtDateTime(m.startedAtUtc)].filter(Boolean).join(' · ');
                              return `
                                <tr class="ses-tracked-row">
                                  <td><div class="ses-row-title ses-row-title-check"><input type="checkbox" class="ses-select-cb ses-tracked-cb" data-id="${esc(m.id)}" title="Select match" aria-label="Select ${esc(title)}" /><span>${esc(title)}</span></div><div class="ses-row-sub">${esc(sub)}</div></td>
                                  <td><span class="${isWin ? 'tr-result win' : isLoss ? 'tr-result loss' : ''}">${esc(resultText)}</span></td>
                                  <td class="mono num">${k !== null && k !== undefined ? esc(k) : '—'}</td>
                                  <td class="mono num">${d !== null && d !== undefined ? esc(d) : '—'}</td>
                                  <td class="mono num">${m.assists !== null && m.assists !== undefined ? esc(m.assists) : '—'}</td>
                                  <td class="mono num">${esc(kd)}</td>
                                  <td class="mono num">${m.damage !== null && m.damage !== undefined ? esc(m.damage) : '—'}</td>
                                  <td class="mono num">${m.durationSeconds ? esc(fmtDuration(m.durationSeconds)) : '—'}</td>
                                </tr>`;
                            }).join('')}
                          </tbody>
                        </table>
                      </div>
                    </div>` : ''}
                `}
              ${linkedClipsSectionHtml(clips)}
              ${notesSectionHtml(notes)}
            `}
        </div>
      </section>
    </div>
  `;

  root.querySelector('#ses-start-btn')?.addEventListener('click', () => ctx.openStartSessionModal((s) => ctx.navigate('sessions', { selectedId: s.id })));
  root.querySelector('#ses-stop-btn')?.addEventListener('click', () => {
    if (typeof ctx.stopActiveSession === 'function') ctx.stopActiveSession();
  });

  const openImport = () => openImportReplaysModal(sessions, selectedId, () => {
    ctx.refreshShellStatus();
    ctx.navigate('sessions', { selectedId });
  });
  root.querySelector('#ses-import-btn')?.addEventListener('click', openImport);
  root.querySelector('#ses-empty-import')?.addEventListener('click', openImport);

  const openSessionBundleImport = async () => {
    let bundlePath = null;
    try {
      bundlePath = await invoke('dialog:pickFile', {
        title: 'Import Session Bundle',
        filter: 'NEXUS session bundle (*.nexus-session.zip)|*.nexus-session.zip|Zip files (*.zip)|*.zip|All files (*.*)|*.*'
      });
    } catch (err) {
      toast(err.message || 'Could not open the file picker.', 'error');
      return;
    }
    if (!bundlePath) return;
    let preview = null;
    try {
      preview = await invoke('sessionBundle:preview', { path: bundlePath });
    } catch (err) {
      toast(err.message || 'Could not read the session bundle.', 'error');
      return;
    }
    if (!preview?.valid) {
      toast(preview?.message || 'This file is not a valid NEXUS session bundle.', 'warn');
      return;
    }
    openModal({
      title: 'Import Session Bundle',
      size: 'wide',
      bodyHtml: `
        <div class="notice-bar">${icon('shield', 16)}<span>The bundle is imported as a <strong>new session copy</strong>. Existing sessions and files are not changed or overwritten.</span></div>
        <div class="card" style="padding:14px 16px">
          <div class="row-between" style="align-items:flex-start;gap:12px;flex-wrap:wrap">
            <div>
              <div class="data-row-title" style="font-size:15px">${esc(preview.sessionName || 'Session')}</div>
              <div class="data-row-sub">${esc(gameMetaOf(String(preview.game || 'general').toLowerCase()).name || 'Any game')} · ${fmtDateTime(preview.startedAtUtc)}</div>
            </div>
            <span class="badge badge-ok">Valid bundle</span>
          </div>
          <div class="row-wrap" style="margin-top:12px">
            <span class="stat-chip">Matches <strong>${Number(preview.matches) || 0}</strong></span>
            <span class="stat-chip">Tracked <strong>${Number(preview.tracked) || 0}</strong></span>
            <span class="stat-chip">Notes <strong>${Number(preview.notes) || 0}</strong></span>
            <span class="stat-chip">Replays <strong>${Number(preview.includedReplayFiles) || 0}</strong></span>
            <span class="stat-chip">Clips <strong>${Number(preview.includedClipFiles) || 0}</strong></span>
          </div>
        </div>
        <label class="mirror-toggle" style="margin-bottom:8px"><span class="switch"><input type="checkbox" id="sb-replays" ${preview.includedReplayFiles > 0 ? 'checked' : ''} ${preview.includedReplayFiles > 0 ? '' : 'disabled'} /><span class="switch-track"></span></span><span>Restore ${Number(preview.includedReplayFiles) || 0} replay file${preview.includedReplayFiles === 1 ? '' : 's'} into the archive folder</span></label>
        <label class="mirror-toggle"><span class="switch"><input type="checkbox" id="sb-clips" ${preview.includedClipFiles > 0 ? 'checked' : ''} ${preview.includedClipFiles > 0 ? '' : 'disabled'} /><span class="switch-track"></span></span><span>Restore ${Number(preview.includedClipFiles) || 0} clip file${preview.includedClipFiles === 1 ? '' : 's'} into your clips folder</span></label>
      `,
      footerHtml: `<button class="btn btn-ghost" id="sb-cancel" type="button">Cancel</button><button class="btn btn-primary" id="sb-confirm" type="button">${icon('upload', 14)}<span>Import Session</span></button>`,
      onMount: (el, close) => {
        el.querySelector('#sb-cancel').addEventListener('click', close);
        el.querySelector('#sb-confirm').addEventListener('click', async () => {
          const btn = el.querySelector('#sb-confirm');
          if (btn.disabled) return;
          btn.disabled = true;
          try {
            const res = await invoke('sessionBundle:import', {
              path: bundlePath,
              includeReplays: el.querySelector('#sb-replays')?.checked ?? false,
              includeClips: el.querySelector('#sb-clips')?.checked ?? false
            });
            close();
            toast(res?.message || 'Session bundle imported.', 'ok');
            await ctx.refreshShellStatus();
            ctx.navigate('sessions', { selectedId: res?.sessionId });
          } catch (err) {
            toast(err.message || 'Could not import the session bundle.', 'error');
            btn.disabled = false;
          }
        });
      }
    });
  };
  root.querySelector('#ses-bundle-import-btn')?.addEventListener('click', openSessionBundleImport);
  root.querySelector('#ses-organize-btn')?.addEventListener('click', async () => {
    const btn = root.querySelector('#ses-organize-btn');
    if (!btn || btn.disabled) return;
    btn.disabled = true;
    try {
      const res = await invoke('sessions:organizeArchive');
      const files = Number(res?.files) || 0;
      const touched = Number(res?.sessions) || 0;
      if (files > 0) toast(`Renamed ${files} replay file${files === 1 ? '' : 's'} to match session names${touched > 1 ? ` across ${touched} sessions` : ''}.`, 'ok');
      else if (touched > 0) toast(`Archive folders organized for ${touched} session${touched === 1 ? '' : 's'}.`, 'ok');
      else toast('Archive folders and replay files already match their sessions.', 'ok');
      await ctx.refreshShellStatus();
      ctx.navigate('sessions', { selectedId: selectedId || undefined });
    } catch (err) {
      toast(err.message || 'Could not organize the archive files.', 'error');
      btn.disabled = false;
    }
  });

  root.querySelectorAll('.ses-pick').forEach((btn) => {
    btn.addEventListener('click', () => ctx.navigate('sessions', { selectedId: btn.dataset.id }));
  });
  root.querySelectorAll('[data-folder-toggle]').forEach((btn) => {
    btn.addEventListener('click', () => {
      const folder = btn.closest('.ses-folder');
      if (!folder) return;
      const collapsed = folder.classList.toggle('collapsed');
      btn.setAttribute('aria-expanded', collapsed ? 'false' : 'true');
    });
  });

  if (detail) {
    const updateSelectedCount = () => {
      const n = root.querySelectorAll('.ses-select-cb:checked').length;
      const el = root.querySelector('#ses-selected-count');
      if (el) el.textContent = `${n} selected`;
    };
    root.querySelectorAll('.ses-select-cb').forEach((cb) => cb.addEventListener('change', updateSelectedCount));
    const selectedItems = () => ({
      matchIds: [...root.querySelectorAll('.ses-archive-cb:checked')].map((cb) => cb.dataset.id).filter(Boolean),
      trackedIds: [...root.querySelectorAll('.ses-tracked-cb:checked')].map((cb) => cb.dataset.id).filter(Boolean)
    });
    const afterOrganize = async (res, selectedAfter) => {
      await ctx.refreshShellStatus();
      ctx.navigate('sessions', selectedAfter ? { selectedId: selectedAfter } : {});
      toast(res?.message || 'Session updated.', 'ok', res?.undoId ? {
        label: 'Undo',
        onClick: async () => {
          try {
            const r = await invoke('sessions:undoOrganize', { undoId: res.undoId });
            toast(r?.message || 'Session changes undone.', 'ok');
            await ctx.refreshShellStatus();
            ctx.navigate('sessions', { selectedId: detail.session.id });
          } catch (err) {
            toast(err.message || 'Could not undo the session change.', 'error');
          }
        }
      } : null);
    };

    root.querySelector('#ses-add-note-btn')?.addEventListener('click', () => {
      openAddNoteModal(detail.session.id, () => ctx.navigate('sessions', { selectedId: detail.session.id }), ctx);
    });
    root.querySelectorAll('.ses-note-del').forEach((btn) => {
      btn.addEventListener('click', async () => {
        if (btn.disabled) return;
        btn.disabled = true;
        try {
          await invoke('notes:delete', { id: btn.dataset.id });
          toast('Note removed.', 'ok');
          await ctx.refreshShellStatus();
          ctx.navigate('sessions', { selectedId: detail.session.id });
        } catch (err) {
          toast(err.message || 'Could not remove the note.', 'error');
          btn.disabled = false;
        }
      });
    });

    root.querySelectorAll('.ses-open-replay').forEach((btn) => {
      btn.addEventListener('click', async () => {
        if (btn.disabled) return;
        const path = btn.dataset.path || '';
        if (!path) { toast('This match has no archived replay file.', 'warn'); return; }
        btn.disabled = true;
        try {
          await invoke('replays:open', { path });
          toast('Replay opened in its Windows app.', 'ok');
        } catch (err) {
          toast(err.message || 'Could not open the replay. Choose the default app for .replay files.', 'error');
        } finally {
          btn.disabled = false;
        }
      });
    });
    root.querySelectorAll('.ses-reveal-replay').forEach((btn) => {
      btn.addEventListener('click', async () => {
        if (btn.disabled) return;
        const path = btn.dataset.path || '';
        if (!path) return;
        try { await invoke('replays:reveal', { path }); }
        catch (err) { toast(err.message || 'Could not show the replay file.', 'error'); }
      });
    });

    root.querySelector('#ses-merge-btn')?.addEventListener('click', () => {
      const others = sessions.filter((s) => s.id !== detail.session.id);
      if (others.length === 0) { toast('Create another session before merging.', 'warn'); return; }
      openModal({
        title: 'Merge Session',
        bodyHtml: `
          <div class="notice-bar">${icon('info', 16)}<span>All archived replays, tracked matches and notes from <strong>${esc(detail.session.name)}</strong> move into the session you choose. The old session is removed. Replay files on disk stay where they are. You can undo this.</span></div>
          <div class="field">
            <label class="field-label" for="org-merge-target">Merge into</label>
            <select class="select" id="org-merge-target">
              ${others.map((s) => `<option value="${esc(s.id)}" ${s.status === 'active' ? 'disabled' : ''}>${esc(s.name)} · ${esc(gameMetaOf(gameIdOf(s)).name)}${s.status === 'active' ? ' (active)' : ''}</option>`).join('')}
            </select>
          </div>`,
        footerHtml: `<button class="btn btn-ghost" id="org-cancel" type="button">Cancel</button><button class="btn btn-primary" id="org-confirm" type="button">${icon('check', 14)}<span>Merge Sessions</span></button>`,
        onMount: (el, close) => {
          el.querySelector('#org-cancel').addEventListener('click', close);
          el.querySelector('#org-confirm').addEventListener('click', async () => {
            const btn = el.querySelector('#org-confirm');
            if (btn.disabled) return;
            const targetId = el.querySelector('#org-merge-target')?.value || '';
            btn.disabled = true;
            try {
              const res = await invoke('sessions:merge', { sourceId: detail.session.id, targetId });
              close();
              await afterOrganize(res, res?.targetSessionId || targetId);
            } catch (err) {
              toast(err.message || 'Could not merge the sessions.', 'error');
              btn.disabled = false;
            }
          });
        }
      });
    });

    const openMoveModal = () => {
      const sel = selectedItems();
      const count = sel.matchIds.length + sel.trackedIds.length;
      if (count === 0) { toast('Tick at least one replay or tracked match first.', 'warn'); return; }
      const others = sessions.filter((s) => s.id !== detail.session.id);
      openModal({
        title: 'Move Selected Matches',
        bodyHtml: `
          <div class="notice-bar">${icon('info', 16)}<span>Move ${count} selected match${count === 1 ? '' : 'es'} from <strong>${esc(detail.session.name)}</strong> to another session or a new session. You can undo this.</span></div>
          <div class="field">
            <label class="field-label" for="org-target">Destination</label>
            <select class="select" id="org-target">
              <option value="" selected>Create a new session…</option>
              ${others.map((s) => `<option value="${esc(s.id)}" ${s.status === 'active' ? 'disabled' : ''}>${esc(s.name)} · ${esc(gameMetaOf(gameIdOf(s)).name)}${s.status === 'active' ? ' (active)' : ''}</option>`).join('')}
            </select>
          </div>
          <div class="field" id="org-new-name-wrap">
            <label class="field-label" for="org-new-name">New session name</label>
            <input class="input" id="org-new-name" maxlength="80" autocomplete="off" spellcheck="false" placeholder="For example: Ranked session part 2" />
          </div>`,
        footerHtml: `<button class="btn btn-ghost" id="org-cancel" type="button">Cancel</button><button class="btn btn-primary" id="org-confirm" type="button">${icon('check', 14)}<span>Move Selected</span></button>`,
        onMount: (el, close) => {
          const targetSel = el.querySelector('#org-target');
          const nameWrap = el.querySelector('#org-new-name-wrap');
          const nameInput = el.querySelector('#org-new-name');
          const syncName = () => {
            const creating = !targetSel.value;
            nameWrap.style.display = creating ? '' : 'none';
            nameInput.disabled = !creating;
          };
          targetSel.addEventListener('change', syncName);
          syncName();
          el.querySelector('#org-cancel').addEventListener('click', close);
          el.querySelector('#org-confirm').addEventListener('click', async () => {
            const btn = el.querySelector('#org-confirm');
            if (btn.disabled) return;
            const targetId = targetSel.value || null;
            const newSessionName = targetId ? null : (nameInput.value.trim() || null);
            btn.disabled = true;
            try {
              const res = await invoke('sessions:moveItems', {
                sourceId: detail.session.id,
                targetId,
                newSessionName,
                matchIds: sel.matchIds,
                trackedIds: sel.trackedIds
              });
              close();
              await afterOrganize(res, res?.targetSessionId || detail.session.id);
            } catch (err) {
              toast(err.message || 'Could not move the selected matches.', 'error');
              btn.disabled = false;
            }
          });
        }
      });
    };
    root.querySelector('#ses-move-btn')?.addEventListener('click', openMoveModal);

    root.querySelector('#ses-split-btn')?.addEventListener('click', () => {
      const sel = selectedItems();
      const count = sel.matchIds.length + sel.trackedIds.length;
      if (count === 0) { toast('Tick at least one replay or tracked match first.', 'warn'); return; }
      openModal({
        title: 'Split Selected Matches',
        bodyHtml: `
          <div class="notice-bar">${icon('info', 16)}<span>Create a new session from ${count} selected match${count === 1 ? '' : 'es'}. The matches move out of <strong>${esc(detail.session.name)}</strong>. You can undo this.</span></div>
          <div class="field">
            <label class="field-label" for="org-split-name">New session name</label>
            <input class="input" id="org-split-name" maxlength="80" autocomplete="off" spellcheck="false" value="${esc(detail.session.name)} (split)" />
          </div>`,
        footerHtml: `<button class="btn btn-ghost" id="org-cancel" type="button">Cancel</button><button class="btn btn-primary" id="org-confirm" type="button">${icon('check', 14)}<span>Split Selected</span></button>`,
        onMount: (el, close) => {
          el.querySelector('#org-cancel').addEventListener('click', close);
          el.querySelector('#org-confirm').addEventListener('click', async () => {
            const btn = el.querySelector('#org-confirm');
            if (btn.disabled) return;
            const newName = el.querySelector('#org-split-name')?.value.trim() || '';
            if (!newName) { toast('Enter a name for the new session.', 'warn'); return; }
            btn.disabled = true;
            try {
              const res = await invoke('sessions:split', {
                sessionId: detail.session.id,
                newName,
                matchIds: sel.matchIds,
                trackedIds: sel.trackedIds
              });
              close();
              await afterOrganize(res, res?.newSessionId || detail.session.id);
            } catch (err) {
              toast(err.message || 'Could not split the selected matches.', 'error');
              btn.disabled = false;
            }
          });
        }
      });
    });

    root.querySelector('#ses-bundle-export-btn')?.addEventListener('click', async () => {
      const btn = root.querySelector('#ses-bundle-export-btn');
      if (!btn || btn.disabled) return;
      btn.disabled = true;
      try {
        const res = await invoke('sessionBundle:export', {
          sessionId: detail.session.id,
          includeReplays: true,
          includeClips: true
        });
        if (res?.cancelled) return;
        toast(res?.message || 'Session bundle saved.', 'ok', { durationMs: 6000 });
      } catch (err) {
        toast(err.message || 'Could not export the session bundle.', 'error');
      } finally {
        btn.disabled = false;
      }
    });
	root.querySelector('#ses-share-btn')?.addEventListener('click', async () => {
      try {
        const profile = await invoke('profile:get');
        openSessionShareModal({ profile, session: detail.session, matches: detail.matches, tracked: detail.tracked || [] });
      } catch (err) {
        toast(err.message, 'error');
      }
    });
    root.querySelector('#ses-recap-video-btn')?.addEventListener('click', async () => {
      const btn = root.querySelector('#ses-recap-video-btn');
      if (!btn || btn.disabled) return;
      const label = btn.querySelector('span');
      const old = label?.textContent || 'Recap Video';
      btn.disabled = true;
      if (label) label.textContent = 'Queuing…';
      try {
        const lines = [
          `${fmtDateTime(detail.session.startedAtUtc)} · ${detail.session.mode || gameMetaOf(gameIdOf(detail.session)).name}`,
          `${totalGames} match${totalGames === 1 ? '' : 'es'} · ${totalWins} win${totalWins === 1 ? '' : 's'}`,
          clips.length > 0 ? `${clips.length} linked clip${clips.length === 1 ? '' : 's'}` : 'No linked clips'
        ];
        const res = await invoke('clips:queueExport', {
          type: 'recap',
          title: detail.session.name || 'Session Recap',
          lines,
          clipIds: clips.map((c) => c.id)
        });
        if (res && res.ok === false) throw new Error(res.message || 'Could not add the recap video to the export queue.');
        toast('Recap added to the export queue.', 'ok');
      } catch (err) {
        toast(err.message || 'Could not add the recap video to the export queue.', 'error');
      } finally {
        btn.disabled = false;
        if (label) label.textContent = old;
      }
    });
    root.querySelector('#ses-smart-recap-btn')?.addEventListener('click', () => {
      if (clips.length === 0) { toast('No linked clips in this session yet.', 'warn'); return; }
      openSmartRecapModal({
        title: `${detail.session.name || 'Session'} · Highlights`,
        clips,
        lines: [
          fmtDateTime(detail.session.startedAtUtc),
          `${totalGames} match${totalGames === 1 ? '' : 'es'}${totalWins ? ` · ${totalWins} win${totalWins === 1 ? '' : 's'}` : ''}`,
          `${clips.length} clip${clips.length === 1 ? '' : 's'}`
        ],
        folderName: detail.session.name || 'Session'
      });
    });

    root.querySelector('#ses-open-archive')?.addEventListener('click', async () => {
      await invoke('clipboard:copy', { text: detail.session.archivePath || '' });
      toast('Archive folder path copied to clipboard.', 'ok');
    });

    root.querySelector('#ses-edit-btn')?.addEventListener('click', () => {
      openModal({
        title: 'Edit Session',
        bodyHtml: `
          <div class="field"><label class="field-label">Name</label><input class="input" id="es-name" value="${esc(detail.session.name)}" /><div class="field-hint" style="margin-top:5px">Archived replay files in this session are named after the session. Renaming updates the folder and file names.</div></div>
          <div class="form-grid-2">
            <div class="field"><label class="field-label">Mode</label><input class="input" id="es-mode" value="${esc(detail.session.mode)}" /></div>
            <div class="field"><label class="field-label">Tournament</label>
              <select class="select" id="es-tourney">
                <option value="">None</option>
                ${tournaments.map((t) => `<option value="${esc(t.id)}" ${t.id === detail.session.tournamentId ? 'selected' : ''}>${esc(t.name)}</option>`).join('')}
              </select>
            </div>
          </div>
          <div class="field"><label class="field-label">Notes</label><textarea class="textarea" id="es-notes">${esc(detail.session.notes)}</textarea></div>
        `,
        footerHtml: `<button class="btn btn-ghost" id="es-cancel">Cancel</button><button class="btn btn-primary" id="es-save">Save Changes</button>`,
        onMount: (el, close) => {
          el.querySelector('#es-cancel').addEventListener('click', close);
          el.querySelector('#es-save').addEventListener('click', async () => {
            const name = el.querySelector('#es-name').value.trim();
            if (!name) { toast('Session name cannot be empty.', 'error'); return; }
            let res;
            try {
              res = await invoke('sessions:update', {
                id: detail.session.id,
                name,
                mode: el.querySelector('#es-mode').value.trim(),
                tournamentId: el.querySelector('#es-tourney').value || null,
                notes: el.querySelector('#es-notes').value.trim()
              });
            } catch (err) {
              toast(err.message || 'Could not update the session.', 'error');
              return;
            }
            close();
            const renamed = Number(res?.renamedReplayCount) || 0;
            toast(renamed > 0 ? `Session updated. ${renamed} replay file${renamed === 1 ? '' : 's'} renamed.` : 'Session updated.', 'ok');
            ctx.refreshShellStatus();
            ctx.navigate('sessions', { selectedId: detail.session.id });
          });
        }
      });
    });

    root.querySelector('#ses-delete-btn')?.addEventListener('click', async () => {
      openModal({
        title: 'Delete Session?',
        bodyHtml: `<p style="color:var(--text-secondary)">This removes the session with its archived replays and tracked matches from NEXUS. Archived copy files on disk and original replay files will <strong>not</strong> be deleted. You can undo this from the toast or from Data &amp; Repair.</p>`,
        footerHtml: `<button class="btn btn-ghost" id="ds-cancel">Cancel</button><button class="btn btn-danger" id="ds-confirm">Delete Session</button>`,
        onMount: (el, close) => {
          el.querySelector('#ds-cancel').addEventListener('click', close);
          el.querySelector('#ds-confirm').addEventListener('click', async () => {
            const btn = el.querySelector('#ds-confirm');
            if (btn.disabled) return;
            btn.disabled = true;
            let res;
            try {
              res = await invoke('sessions:delete', { id: detail.session.id });
            } catch (err) {
              toast(err.message || 'Could not delete the session.', 'error');
              btn.disabled = false;
              return;
            }
            close();
            toast('Session removed from library.', 'ok', res?.undoId ? {
              label: 'Undo',
              onClick: async () => {
                const r = await invoke('data:restoreDeleted', { id: res.undoId });
                toast(r?.message || (r?.ok ? 'Session restored.' : 'Could not restore session.'), r?.ok ? 'ok' : 'error');
                await ctx.refreshShellStatus();
                ctx.navigate('sessions', r?.ok ? { selectedId: detail.session.id } : {});
              }
            } : null);
            await ctx.refreshShellStatus();
            ctx.navigate('sessions');
          });
        }
      });
    });

    root.querySelectorAll('.ses-edit-match').forEach((btn) => {
      btn.addEventListener('click', () => {
        const m = detail.matches.find((x) => x.id === btn.dataset.id);
        if (m) ctx.openEditMatchModal(m, tournaments, () => ctx.navigate('sessions', { selectedId: detail.session.id }));
      });
    });

    root.querySelectorAll('.ses-reveal-match').forEach((btn) => {
      btn.addEventListener('click', async () => {
        await invoke('clipboard:copy', { text: btn.dataset.path || '' });
        toast('Archived copy path copied to clipboard.', 'ok');
      });
    });

    const playClip = (clipId) => {
      const clip = clips.find((c) => c.id === clipId);
      if (!clip) return;
      openClipPlayerModal(clip, detail.matches || [], async () => ctx.navigate('sessions', { selectedId: detail.session.id }));
    };
    root.querySelectorAll('.ses-clip-play').forEach((btn) => {
      btn.addEventListener('click', () => playClip(btn.dataset.id));
    });
    root.querySelectorAll('.ses-timeline-clip').forEach((btn) => {
      btn.addEventListener('click', () => playClip(btn.dataset.clipId));
    });
    root.querySelectorAll('.ses-clip-thumb').forEach((thumb) => {
      thumb.addEventListener('click', () => playClip(thumb.dataset.clipId));
    });
    root.querySelectorAll('.ses-clip-reveal').forEach((btn) => {
      btn.addEventListener('click', async () => {
        const path = btn.dataset.path || '';
        if (!path) return;
        try { await invoke('replays:reveal', { path }); }
        catch (err) { toast(err.message || 'Could not show the clip file.', 'error'); }
      });
    });
    root.querySelector('#ses-clips-settings')?.addEventListener('click', () => ctx.navigate('settings'));
    hydrateClipThumbs(root, clips);
  }

  if (options.openImport) openImport();

  const unsub = on('replay:archived', () => ctx.navigate('sessions', { selectedId }));
  const timer = setInterval(() => {
    const el = root.querySelector('#ses-timer');
    if (el && active) el.textContent = fmtElapsed(active.startedAtUtc);
  }, 1000);

  return () => {
    unsub();
    clearInterval(timer);
  };
}

async function openImportReplaysModal(sessions, defaultSessionId, onDone) {
  let candidates = [];
  try {
    candidates = await invoke('sessions:scanCandidates', { limit: 40 });
  } catch (err) {
    toast(err.message, 'error');
    return;
  }

  const replaySessions = sessions.filter((s) => !s.game || ['fortnite', 'general'].includes(String(s.game).toLowerCase()));

  openModal({
    title: 'Scan & Import Replays (Read-Only Copy)',
    size: 'wide',
    bodyHtml: `
      <div class="notice-bar">
        ${icon('shield', 16)}
        <span>Originals stay completely untouched in your replay folder. Selected .replay files are copied read-only into the session folder. Finished sessions name their replay files after the session as <strong>Game 01, Game 02, …</strong></span>
      </div>
      <div class="field">
        <label class="field-label" for="imp-session">Target Session</label>
        <select class="select" id="imp-session">
          <option value="" selected>Create a new imported session</option>
          ${replaySessions.map((s) => `<option value="${esc(s.id)}">${esc(s.name)} (${s.matchCount} games)</option>`).join('')}
        </select>
      </div>
      <div class="field" id="imp-new-name-wrap">
        <label class="field-label" for="imp-new-name">New session name (optional)</label>
        <input class="input" id="imp-new-name" maxlength="80" autocomplete="off" spellcheck="false" placeholder="Imported (date and time)" />
        <div class="field-hint" style="margin-top:5px">Leave empty to use “Imported” with the current date and time. Replay files are named after the new session.</div>
      </div>
      ${candidates.length === 0
        ? `<div style="padding:20px;text-align:center;color:var(--text-muted)">No .replay files found in your replay folder. Choose the folder in Settings.</div>`
        : `<div class="row-between">
            <span style="font-size:12px;color:var(--text-muted)">${candidates.length} most recent .replay file(s)</span>
            <button class="btn btn-xs" id="imp-select-new" type="button">Select All Unarchived</button>
          </div>
          <div class="table-wrap" style="max-height:340px;overflow-y:auto">
            <table class="data-table">
              <thead><tr><th></th><th>File</th><th>Recorded</th><th>Duration</th><th>Size</th><th>Status</th></tr></thead>
              <tbody>
                ${candidates.map((c, idx) => `
                  <tr>
                    <td><input type="checkbox" class="imp-cb" data-idx="${idx}" ${c.alreadyArchived || c.isLive ? 'disabled' : ''} title="${c.isLive ? 'Replay is still in progress' : ''}" /></td>
                    <td class="mono" style="font-size:11.5px">${esc(c.fileName)}</td>
                    <td style="font-size:11.5px;color:var(--text-secondary)">${fmtDateTime(c.recordedAtUtc)}</td>
                    <td class="mono">${fmtDuration(c.durationSeconds)}</td>
                    <td class="mono" style="color:var(--text-muted)">${fmtBytes(c.fileSizeBytes)}</td>
                    <td>${c.alreadyArchived
                      ? `<span class="badge badge-ok">Archived</span>`
                      : c.isLive ? `<span class="badge badge-warn">In Progress</span>`
                      : `<span class="badge">Available</span>`}</td>
                  </tr>
                `).join('')}
              </tbody>
            </table>
          </div>`}
    `,
    footerHtml: `
      <button class="btn btn-ghost" id="imp-cancel" type="button">Cancel</button>
      <button class="btn btn-primary" id="imp-submit" type="button">${icon('download', 14)}<span>Copy Selected to NEXUS</span></button>
    `,
    onMount: (el, close) => {
      el.querySelector('#imp-cancel').addEventListener('click', close);
      const targetSel = el.querySelector('#imp-session');
      const nameWrap = el.querySelector('#imp-new-name-wrap');
      const nameInput = el.querySelector('#imp-new-name');
      const syncNameField = () => {
        const creatingNew = !targetSel.value;
        nameWrap.style.display = creatingNew ? '' : 'none';
        nameInput.disabled = !creatingNew;
      };
      targetSel.addEventListener('change', syncNameField);
      syncNameField();
      el.querySelector('#imp-select-new')?.addEventListener('click', () => {
        el.querySelectorAll('.imp-cb:not(:disabled)').forEach((cb) => { cb.checked = true; });
      });
      el.querySelector('#imp-submit').addEventListener('click', async () => {
        const btn = el.querySelector('#imp-submit');
        if (btn.disabled) return;
        const picked = Array.from(el.querySelectorAll('.imp-cb:checked'))
          .map((cb) => candidates[Number(cb.dataset.idx)]?.filePath)
          .filter(Boolean);
        if (picked.length === 0) {
          toast('Select at least one replay to import.', 'warn');
          return;
        }
        btn.disabled = true;
        const sessionId = targetSel.value || null;
        const sessionName = sessionId ? null : (nameInput.value.trim() || null);
        try {
          const res = await invoke('sessions:importReplays', { filePaths: picked, sessionId, sessionName });
          close();
          if (res.importedCount > 0) toast(`Copied ${res.importedCount} replay(s) safely into NEXUS.`, 'ok');
          if (res.duplicateCount > 0) {
            const names = (res.duplicates || []).slice(0, 3).join(', ');
            toast(`Duplicate warning: skipped ${res.duplicateCount} replay(s) already in NEXUS${names ? ` (${names}${res.duplicateCount > 3 ? ', …' : ''})` : ''}.`, 'warn', { durationMs: 8000 });
          }
          if (onDone) onDone();
        } catch (err) {
          toast(err.message || 'Could not import the selected replays.', 'error');
          btn.disabled = false;
        }
      });
    }
  });
}
