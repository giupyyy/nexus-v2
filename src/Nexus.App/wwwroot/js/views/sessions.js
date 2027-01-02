import { invoke, on } from '../bridge.js';
import { icon } from '../icons.js';
import { esc, fmtBytes, fmtDuration, fmtDateTime, fmtElapsed, emptyState, openModal, toast } from '../ui.js';
import { openSessionShareModal } from '../share.js';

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
  if (selectedId) {
    detail = await invoke('sessions:get', { id: selectedId });
  }
  const archived = detail?.matches || [];
  const tracked = detail?.tracked || [];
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
                  <button class="btn btn-sm" id="ses-share-btn" type="button">${icon('share', 14)}<span>Share Image</span></button>
                  <button class="btn btn-sm" id="ses-open-archive" type="button" title="Copy archive folder path">${icon('copy', 14)}<span>Copy Path</span></button>
                  <button class="btn btn-sm" id="ses-edit-btn" type="button">${icon('edit', 14)}<span>Edit</span></button>
                  <button class="btn btn-sm btn-danger" id="ses-delete-btn" type="button">${icon('trash', 14)}</button>
                </div>
              </div>

              <div class="row-wrap" style="margin-bottom:14px">
                <span class="stat-chip">Games <strong>${totalGames}</strong></span>
                <span class="stat-chip">Elims <strong>${totalElims}</strong></span>
                <span class="stat-chip">Deaths <strong>${totalDeaths}</strong></span>
                <span class="stat-chip">Assists <strong>${totalAssists}</strong></span>
                <span class="stat-chip">K/D <strong>${totalDeaths > 0 ? (totalElims / totalDeaths).toFixed(2) : '—'}</strong></span>
                <span class="stat-chip">Wins <strong>${totalWins}</strong></span>
                ${detail.session.tournamentId ? `<span class="stat-chip" style="color:var(--accent-volt)">Points <strong>${detail.session.totalPoints}</strong></span>` : ''}
              </div>

              ${detail.session.notes ? `<div class="notice-bar" style="margin-bottom:14px">${icon('info', 15)}<span>${esc(detail.session.notes)}</span></div>` : ''}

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
                        <div class="card-title">${icon('matches', 14)}<span>Archived replays</span></div>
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
                                  <div class="row" style="gap:6px">
                                    <span style="font-weight:700">${esc(m.label)}</span>
                                    ${m.isEncrypted ? `<span class="badge" title="Encrypted replay internals">${icon('lock', 10)} Enc</span>` : ''}
                                  </div>
                                  <div class="mono ses-archive-file" title="${esc(baseName(m.archivedFilePath) || m.originalFileName)} · Original file: ${esc(m.originalFileName)}">${esc(baseName(m.archivedFilePath) || m.originalFileName)}</div>
                                </td>
                                <td style="font-size:12px;color:var(--text-secondary);white-space:nowrap">${fmtDateTime(m.recordedAtUtc)}</td>
                                <td class="mono">${fmtDuration(m.durationSeconds)}</td>
                                <td class="mono">${m.placement ? `#${m.placement}` : `<span class="badge badge-warn">Missing</span>`}</td>
                                <td class="mono">${m.eliminations !== null && m.eliminations !== undefined ? m.eliminations : '—'}</td>
                                <td class="mono">${deathOf(m) !== null ? deathOf(m) : '—'}</td>
                                <td class="mono">${m.assists !== null && m.assists !== undefined ? m.assists : '—'}</td>
                                <td class="mono">${m.damageDealt !== null && m.damageDealt !== undefined ? m.damageDealt : '—'}</td>
                                <td class="mono" style="color:var(--text-muted)">${fmtBytes(m.fileSizeBytes)}</td>
                                <td style="text-align:right;white-space:nowrap">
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
                                  <td><div class="ses-row-title">${esc(title)}</div><div class="ses-row-sub">${esc(sub)}</div></td>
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
    root.querySelector('#ses-share-btn')?.addEventListener('click', async () => {
      try {
        const profile = await invoke('profile:get');
        openSessionShareModal({ profile, session: detail.session, matches: detail.matches, tracked: detail.tracked || [] });
      } catch (err) {
        toast(err.message, 'error');
      }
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
