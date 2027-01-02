import { invoke } from '../bridge.js';
import { icon } from '../icons.js';
import { drawBarChart, drawLineChart } from '../charts.js';
import { esc, fmtDuration, fmtDateTime, emptyState, openModal, toast, makeTableSortable } from '../ui.js';
import { accentColor, accent2Color } from '../customization.js';

export async function renderMatches(root, ctx, options = {}) {
  const [matches, tournaments] = await Promise.all([
    invoke('matches:list'),
    invoke('tournaments:list')
  ]);

  let activeTab = options.tab || 'library';
  let filterTourney = options.tournamentId || '';
  let filterMissing = false;
  let search = options.search || '';
  let sortBy = options.sort || 'newest';
  let searchTimer = 0;

  const SORT_LABELS = {
    newest: 'Newest first',
    oldest: 'Oldest first',
    placement: 'Best placement',
    elims: 'Most eliminations',
    damage: 'Most damage',
    points: 'Most points'
  };

  const getFiltered = () => {
    const list = matches.filter((m) => {
      if (filterTourney && m.tournamentId !== filterTourney) return false;
      if (filterMissing && m.statsComplete) return false;
      if (search) {
        const q = search.toLowerCase();
        const hay = `${m.label} ${m.sessionName || ''} ${m.mode} ${m.dropSpot} ${m.tags} ${m.originalFileName}`.toLowerCase();
        if (!hay.includes(q)) return false;
      }
      return true;
    });
    const numDesc = (pick) => (a, b) => {
      const av = pick(a);
      const bv = pick(b);
      if (av === null || av === undefined) return bv === null || bv === undefined ? 0 : 1;
      if (bv === null || bv === undefined) return -1;
      return bv - av;
    };
    const numAsc = (pick) => (a, b) => {
      const av = pick(a);
      const bv = pick(b);
      if (av === null || av === undefined) return bv === null || bv === undefined ? 0 : 1;
      if (bv === null || bv === undefined) return -1;
      return av - bv;
    };
    if (sortBy === 'oldest') return list.slice().reverse();
    if (sortBy === 'placement') return list.slice().sort(numAsc((m) => m.placement));
    if (sortBy === 'elims') return list.slice().sort(numDesc((m) => m.eliminations));
    if (sortBy === 'damage') return list.slice().sort(numDesc((m) => m.damageDealt));
    if (sortBy === 'points') return list.slice().sort(numDesc((m) => m.tournamentId ? m.computedPoints : null));
    return list;
  };

  const render = () => {
    const searchWasFocused = document.activeElement?.id === 'm-search';
    const caret = searchWasFocused ? { start: document.activeElement.selectionStart, end: document.activeElement.selectionEnd } : null;
    const filtered = getFiltered();
    const withPlace = filtered.filter((m) => m.placement !== null && m.placement !== undefined);
    const withElims = filtered.filter((m) => m.eliminations !== null && m.eliminations !== undefined);
    const withDmg = filtered.filter((m) => m.damageDealt !== null && m.damageDealt !== undefined);
    const wins = withPlace.filter((m) => m.placement === 1).length;
    const avgPlace = withPlace.length ? (withPlace.reduce((a, b) => a + b.placement, 0) / withPlace.length).toFixed(1) : '—';
    const avgElims = withElims.length ? (withElims.reduce((a, b) => a + b.eliminations, 0) / withElims.length).toFixed(2) : '—';
    const avgDmg = withDmg.length ? Math.round(withDmg.reduce((a, b) => a + b.damageDealt, 0) / withDmg.length) : '—';

    root.innerHTML = `
      <div class="stack-16">
        <div class="row-between" style="flex-wrap:wrap;gap:12px">
          <div class="tabs">
            <button class="tab-btn ${activeTab === 'library' ? 'active' : ''}" data-tab="library" type="button">Match Library (${matches.length})</button>
            <button class="tab-btn ${activeTab === 'analytics' ? 'active' : ''}" data-tab="analytics" type="button">Analytics &amp; Charts</button>
          </div>
          <div class="row-wrap">
            <button class="btn btn-sm btn-primary" id="m-add-manual" type="button" title="Add a match by hand for games without automatic tracking">${icon('plus', 14)}<span>Add Manual Match</span></button>
            <button class="btn btn-sm" id="m-import" type="button">${icon('download', 14)}<span>Import Replays</span></button>
            <button class="btn btn-sm" id="m-export" type="button" ${matches.length === 0 ? 'disabled' : ''}>${icon('external', 14)}<span>Export CSV</span></button>
          </div>
        </div>

        <div class="row-wrap" style="gap:10px">
          <div style="position:relative;flex:1;min-width:200px;max-width:340px">
            <input class="input" id="m-search" value="${esc(search)}" placeholder="Search game, session, drop spot, tag…" />
          </div>
          <select class="select" id="m-tourney-filter" style="width:190px">
            <option value="">All Tournaments</option>
            ${tournaments.map((t) => `<option value="${esc(t.id)}" ${t.id === filterTourney ? 'selected' : ''}>${esc(t.name)}</option>`).join('')}
          </select>
          <select class="select" id="m-sort" style="width:170px" title="Sort matches">
            ${Object.entries(SORT_LABELS).map(([k, label]) => `<option value="${k}" ${sortBy === k ? 'selected' : ''}>Sort: ${label}</option>`).join('')}
          </select>
          <button class="btn btn-sm ${filterMissing ? 'btn-cyan' : ''}" id="m-missing-toggle" type="button">Missing Stats Only</button>
        </div>

        <!-- Summary Strip (Computed purely from real entered data) -->
        <div class="form-grid-4">
          <div class="kpi-card">
            <div class="kpi-top"><span>Matches</span></div>
            <div class="kpi-val">${filtered.length}</div>
            <div class="kpi-foot">${wins} win(s) recorded</div>
          </div>
          <div class="kpi-card">
            <div class="kpi-top"><span>Avg Placement</span></div>
            <div class="kpi-val">${avgPlace === '—' ? '—' : `#${avgPlace}`}</div>
            <div class="kpi-foot">${withPlace.length} match(es) entered</div>
          </div>
          <div class="kpi-card">
            <div class="kpi-top"><span>Avg Eliminations</span></div>
            <div class="kpi-val">${avgElims}</div>
            <div class="kpi-foot">${withElims.length} match(es) entered</div>
          </div>
          <div class="kpi-card">
            <div class="kpi-top"><span>Avg Damage</span></div>
            <div class="kpi-val">${avgDmg}</div>
            <div class="kpi-foot">${withDmg.length} match(es) entered</div>
          </div>
        </div>

        ${activeTab === 'library' ? `
          <div class="card">
            <div class="card-sub" id="m-manual-hint" style="margin-bottom:10px">${icon('edit', 13)} Games without automatic tracking (Apex Legends, Overwatch 2, Marvel Rivals) or any custom game can be recorded with <strong>Add Manual Match</strong>.</div>
            ${filtered.length === 0
              ? emptyState({
                  iconName: 'matches',
                  title: matches.length === 0 ? 'Your match library is empty' : 'No matches match your filters',
                  desc: matches.length === 0
                    ? 'Start a session, import existing .replay files, or add a match by hand for games without automatic tracking (Apex Legends, Overwatch 2, Marvel Rivals, or a custom game).'
                    : 'Clear search or tournament filters to view all archived matches.',
                  actionHtml: matches.length === 0
                    ? `<button class="btn btn-primary btn-sm" id="m-empty-manual" type="button">${icon('plus', 14)}<span>Add Manual Match</span></button> <button class="btn btn-sm" id="m-empty-import" type="button">${icon('download', 14)}<span>Scan &amp; Import Replays</span></button>`
                    : ''
                })
              : `<div class="table-wrap">
                  <table class="data-table" id="matches-table">
                    <thead>
                      <tr>
                        <th data-sort="game" data-sort-type="text">Game</th>
                        <th data-sort="session" data-sort-type="text">Session / Tourney</th>
                        <th data-sort="recorded" data-sort-type="text">Recorded</th>
                        <th data-sort="place" data-sort-type="num">Place</th>
                        <th data-sort="elims" data-sort-type="num">Elims</th>
                        <th data-sort="deaths" data-sort-type="num">Deaths</th>
                        <th data-sort="assists" data-sort-type="num">Assists</th>
                        <th data-sort="dmg" data-sort-type="num">Dmg</th>
                        <th data-sort="dur" data-sort-type="num">Dur</th>
                        <th data-sort="pts" data-sort-type="num">Pts</th>
                        <th data-sort="clips" data-sort-type="num">Clips</th>
                        <th></th>
                      </tr>
                    </thead>
                    <tbody>
                      ${filtered.map((m) => `
                        <tr>
                          <td data-sort-value="${esc(m.label)}">
                            <div style="font-weight:700">${esc(m.label)}</div>
                            <div style="font-size:11px;color:var(--text-muted)">${esc(m.dropSpot || m.mode || '—')}</div>
                          </td>
                          <td data-sort-value="${esc(m.sessionName || '')}">
                            <div>${esc(m.sessionName || '—')}</div>
                            ${m.tournamentName ? `<div style="font-size:11px;color:var(--accent-cyan)">${esc(m.tournamentName)}</div>` : ''}
                          </td>
                          <td style="font-size:11.5px;color:var(--text-secondary)" data-sort-value="${esc(m.recordedAtUtc || '')}">${fmtDateTime(m.recordedAtUtc)}</td>
                          <td class="mono" data-sort-value="${m.placement ?? ''}">${m.placement ? `<span class="${m.placement === 1 ? 'badge badge-volt' : ''}">#${m.placement}</span>` : `<span class="badge badge-warn">Edit</span>`}</td>
                          <td class="mono" data-sort-value="${m.eliminations ?? ''}">${m.eliminations ?? '—'}</td>
                          <td class="mono" data-sort-value="${m.deaths ?? ''}">${m.deaths ?? '—'}</td>
                          <td class="mono" data-sort-value="${m.assists ?? ''}">${m.assists ?? '—'}</td>
                          <td class="mono" data-sort-value="${m.damageDealt ?? ''}">${m.damageDealt ?? '—'}</td>
                          <td class="mono" style="color:var(--text-secondary)" data-sort-value="${m.durationSeconds ?? ''}">${fmtDuration(m.durationSeconds)}</td>
                          <td class="mono" style="color:var(--accent-volt);font-weight:700" data-sort-value="${m.tournamentId ? m.computedPoints : ''}">${m.tournamentId ? m.computedPoints : '—'}</td>
                          <td class="mono" style="color:var(--text-secondary)" data-sort-value="${m.clipCount || ''}">${m.clipCount || '—'}</td>
                          <td style="text-align:right;white-space:nowrap">
                            <button class="icon-btn m-edit" data-id="${esc(m.id)}" title="Edit stats">${icon('edit', 14)}</button>
                            <button class="icon-btn m-reveal" data-path="${esc(m.archivedFilePath)}" title="Copy archived copy path">${icon('copy', 14)}</button>
                            <button class="icon-btn m-del" data-id="${esc(m.id)}" title="Delete match record">${icon('trash', 14)}</button>
                          </td>
                        </tr>
                      `).join('')}
                    </tbody>
                  </table>
                </div>`}
          </div>
        ` : `
          <div class="grid-12">
            <div class="card col-span-6">
              <div class="card-header">
                <div class="card-title">${icon('matches', 15)}<span>Eliminations per Match</span></div>
                <span class="badge">${withElims.length} data pts</span>
              </div>
              ${withElims.length === 0
                ? emptyState({ iconName: 'edit', title: 'Enter eliminations to plot', desc: 'Edit matches in the library tab to record eliminations from encrypted replays.' })
                : `<div class="chart-box"><canvas class="chart-canvas" id="chart-elims"></canvas></div>`}
            </div>
            <div class="card col-span-6">
              <div class="card-header">
                <div class="card-title">${icon('trophy', 15)}<span>Tournament Points Trend</span></div>
              </div>
              ${filtered.filter((m) => m.tournamentId && m.statsComplete).length === 0
                ? emptyState({ iconName: 'trophy', title: 'No scored tournament games yet', desc: 'Link matches to a tournament and enter placement + eliminations.' })
                : `<div class="chart-box"><canvas class="chart-canvas" id="chart-pts"></canvas></div>`}
            </div>
            <div class="card col-span-12">
              <div class="card-header">
                <div class="card-title">${icon('sessions', 15)}<span>Placement Distribution</span></div>
                <span class="badge">${withPlace.length} match(es)</span>
              </div>
              ${withPlace.length === 0
                ? emptyState({ iconName: 'edit', title: 'No placements entered yet', desc: 'Once you enter placements, your consistency buckets (Top 1, Top 5, Top 10, Top 25, 26+) appear here.' })
                : `<div class="chart-box short"><canvas class="chart-canvas" id="chart-dist"></canvas></div>`}
            </div>
          </div>
        `}
      </div>
    `;

    root.querySelectorAll('.tab-btn').forEach((btn) => {
      btn.addEventListener('click', () => { activeTab = btn.dataset.tab; render(); });
    });
    makeTableSortable(root.querySelector('#matches-table'));
    if (searchWasFocused) {
      const el = root.querySelector('#m-search');
      if (el) {
        el.focus();
        const len = el.value.length;
        const start = Math.min(caret?.start ?? len, len);
        const end = Math.min(caret?.end ?? len, len);
        el.setSelectionRange(start, end);
      }
    }
    root.querySelector('#m-search')?.addEventListener('input', (e) => {
      search = e.target.value;
      // Debounce the re-render so fast typing never lands on a replaced input.
      clearTimeout(searchTimer);
      searchTimer = setTimeout(() => { searchTimer = 0; if (root.isConnected && ctx.appState?.route === 'matches') render(); }, 160);
    });
    root.querySelector('#m-tourney-filter')?.addEventListener('change', (e) => { filterTourney = e.target.value; render(); });
    root.querySelector('#m-sort')?.addEventListener('change', (e) => { sortBy = e.target.value; render(); });
    root.querySelector('#m-missing-toggle')?.addEventListener('click', () => { filterMissing = !filterMissing; render(); });
    const openManual = () => openManualMatchModal(async () => {
      try { if (ctx.refreshShellStatus) await ctx.refreshShellStatus(); } catch { }
      ctx.navigate('matches', { tab: activeTab, tournamentId: filterTourney, search, sort: sortBy });
    });
    root.querySelector('#m-add-manual')?.addEventListener('click', openManual);
    root.querySelector('#m-empty-manual')?.addEventListener('click', openManual);
    root.querySelector('#m-import')?.addEventListener('click', () => ctx.navigate('sessions', { openImport: true }));
    root.querySelector('#m-empty-import')?.addEventListener('click', () => ctx.navigate('sessions', { openImport: true }));
    root.querySelector('#m-export')?.addEventListener('click', async () => {
      try {
        const r = await invoke('matches:exportCsv');
        if (r.ok) toast(`Exported ${r.count} matches to CSV.`, 'ok');
      } catch (err) {
        toast(err.message || 'Could not export matches.', 'error');
      }
    });

    root.querySelectorAll('.m-edit').forEach((btn) => {
      btn.addEventListener('click', () => {
        const m = matches.find((x) => x.id === btn.dataset.id);
        if (m) openEditMatchModal(m, tournaments, () => ctx.navigate('matches', { tab: activeTab, tournamentId: filterTourney, search, sort: sortBy }));
      });
    });

    root.querySelectorAll('.m-reveal').forEach((btn) => {
      btn.addEventListener('click', async () => {
        await invoke('clipboard:copy', { text: btn.dataset.path || '' });
        toast('Replay copy path copied to clipboard.', 'ok');
      });
    });

    root.querySelectorAll('.m-del').forEach((btn) => {
      btn.addEventListener('click', () => {
        const m = matches.find((x) => x.id === btn.dataset.id);
        if (!m) return;
        openModal({
          title: `Delete ${m.label}?`,
          bodyHtml: `<p style="color:var(--text-secondary)">Removes this match entry and its linked tracked match from NEXUS. Your original replay file is never deleted.</p>`,
          footerHtml: `<button class="btn btn-ghost" id="md-no">Cancel</button><button class="btn btn-danger" id="md-yes">Delete Entry</button>`,
          onMount: (el, close) => {
            el.querySelector('#md-no').addEventListener('click', close);
            el.querySelector('#md-yes').addEventListener('click', async () => {
              const dbtn = el.querySelector('#md-yes');
              if (dbtn.disabled) return;
              dbtn.disabled = true;
              let res;
              try {
                res = await invoke('matches:delete', { id: m.id });
              } catch (err) {
                toast(err.message || 'Could not delete the match.', 'error');
                dbtn.disabled = false;
                return;
              }
              close();
              toast('Match entry removed.', 'ok', res?.undoId ? {
                label: 'Undo',
                onClick: async () => {
                  const r = await invoke('data:restoreDeleted', { id: res.undoId });
                  toast(r?.message || (r?.ok ? 'Match restored.' : 'Could not restore match.'), r?.ok ? 'ok' : 'error');
                  await ctx.refreshShellStatus();
                  ctx.navigate('matches', { tab: activeTab, tournamentId: filterTourney, search, sort: sortBy });
                }
              } : null);
              await ctx.refreshShellStatus();
              ctx.navigate('matches', { tab: activeTab, tournamentId: filterTourney, search, sort: sortBy });
            });
          }
        });
      });
    });

    if (activeTab === 'analytics') {
      const chronoElims = withElims.slice().reverse();
      if (chronoElims.length > 0) {
        drawBarChart(
          root.querySelector('#chart-elims'),
          chronoElims.map((m) => `G${m.gameNumber}`),
          chronoElims.map((m) => m.eliminations),
          accent2Color()
        );
      }
      const scored = filtered.filter((m) => m.tournamentId && m.statsComplete).slice().reverse();
      if (scored.length > 0) {
        drawLineChart(
          root.querySelector('#chart-pts'),
          [{ color: accentColor(), fill: true, dots: true, values: scored.map((m) => m.computedPoints) }],
          { labels: scored.map((m) => `G${m.gameNumber}`) }
        );
      }
      if (withPlace.length > 0) {
        const buckets = [
          { label: 'Win #1', count: withPlace.filter((m) => m.placement === 1).length },
          { label: 'Top 2–5', count: withPlace.filter((m) => m.placement >= 2 && m.placement <= 5).length },
          { label: 'Top 6–10', count: withPlace.filter((m) => m.placement >= 6 && m.placement <= 10).length },
          { label: 'Top 11–25', count: withPlace.filter((m) => m.placement >= 11 && m.placement <= 25).length },
          { label: 'Top 26+', count: withPlace.filter((m) => m.placement > 25).length }
        ];
        drawBarChart(
          root.querySelector('#chart-dist'),
          buckets.map((b) => b.label),
          buckets.map((b) => b.count),
          accentColor()
        );
      }
    }
  };

  render();
  return () => clearTimeout(searchTimer);
}

export async function openManualMatchModal(onCreated) {
  let sessions = [];
  let games = [
    { id: 'apex', name: 'Apex Legends' },
    { id: 'overwatch2', name: 'Overwatch 2' },
    { id: 'marvel_rivals', name: 'Marvel Rivals' },
    { id: 'custom', name: 'Custom game', custom: true }
  ];
  try {
    const [sessionList, gameList] = await Promise.all([
      invoke('sessions:list').catch(() => []),
      invoke('manual:games').catch(() => null)
    ]);
    sessions = Array.isArray(sessionList) ? sessionList : [];
    if (Array.isArray(gameList?.games) && gameList.games.length > 0) games = gameList.games;
  } catch { }

  openModal({
    title: 'Add Manual Match',
    size: 'wide',
    bodyHtml: `
      <div class="notice-bar">
        ${icon('edit', 16)}
        <span>Use this for games without automatic tracking (Apex Legends, Overwatch 2, Marvel Rivals) or any custom game. The match is saved in your local NEXUS database. No capture or game access is used.</span>
      </div>
      <div class="form-grid-3">
        <div class="field">
          <label class="field-label" for="mm-game">Game</label>
          <select class="select" id="mm-game">
            ${games.map((g) => `<option value="${esc(g.id)}">${esc(g.name)}</option>`).join('')}
          </select>
        </div>
        <div class="field" id="mm-custom-wrap" style="display:none">
          <label class="field-label" for="mm-game-custom">Custom game name</label>
          <input class="input" id="mm-game-custom" placeholder="e.g. Rocket Arena" maxlength="60" />
        </div>
        <div class="field">
          <label class="field-label" for="mm-session">Session</label>
          <select class="select" id="mm-session">
            <option value="__new__">+ New session</option>
            ${sessions.map((s) => `<option value="${esc(s.id)}">${esc(s.name)}${s.game ? ` · ${esc(s.game)}` : ''}</option>`).join('')}
          </select>
        </div>
        <div class="field" id="mm-new-session-wrap">
          <label class="field-label" for="mm-session-name">New session name</label>
          <input class="input" id="mm-session-name" placeholder="e.g. Apex Ranked Night" maxlength="90" />
        </div>
      </div>
      <div class="form-grid-3">
        <div class="field">
          <label class="field-label" for="mm-label">Match label (optional)</label>
          <input class="input" id="mm-label" placeholder="Manual Match 1" maxlength="120" />
        </div>
        <div class="field">
          <label class="field-label" for="mm-map">Map / drop spot</label>
          <input class="input" id="mm-map" placeholder="e.g. World's Edge" />
        </div>
        <div class="field">
          <label class="field-label" for="mm-agent">Agent / character</label>
          <input class="input" id="mm-agent" placeholder="e.g. Wraith" />
        </div>
      </div>
      <div class="form-grid-4">
        <div class="field"><label class="field-label" for="mm-place">Placement (#)</label><input class="input mono" type="number" min="1" id="mm-place" placeholder="1–100" /></div>
        <div class="field"><label class="field-label" for="mm-elims">Eliminations</label><input class="input mono" type="number" min="0" id="mm-elims" placeholder="0" /></div>
        <div class="field"><label class="field-label" for="mm-deaths">Deaths</label><input class="input mono" type="number" min="0" id="mm-deaths" placeholder="0" /></div>
        <div class="field"><label class="field-label" for="mm-assists">Assists</label><input class="input mono" type="number" min="0" id="mm-assists" placeholder="0" /></div>
        <div class="field"><label class="field-label" for="mm-damage">Damage dealt</label><input class="input mono" type="number" min="0" id="mm-damage" placeholder="0" /></div>
        <div class="field"><label class="field-label" for="mm-duration">Duration (min)</label><input class="input mono" type="number" min="0" max="1440" id="mm-duration" placeholder="min" /></div>
        <div class="field" style="display:flex;align-items:flex-end">
          <label class="mirror-toggle" style="margin:0"><span class="switch"><input type="checkbox" id="mm-win" /><span class="switch-track"></span></span><span>Win (placement #1)</span></label>
        </div>
      </div>
      <div class="field">
        <label class="field-label" for="mm-tags">Tags (comma separated)</label>
        <input class="input" id="mm-tags" placeholder="ranked, clutch, vod-review" />
      </div>
      <div class="field">
        <label class="field-label" for="mm-notes">Notes</label>
        <textarea class="textarea" id="mm-notes" placeholder="What went well, what to review…"></textarea>
      </div>
    `,
    footerHtml: `<button class="btn btn-ghost" id="mm-cancel" type="button">Cancel</button><button class="btn btn-primary" id="mm-save" type="button">${icon('check', 14)}<span>Save Match</span></button>`,
    onMount: (el, close) => {
      const gameSelect = el.querySelector('#mm-game');
      const customWrap = el.querySelector('#mm-custom-wrap');
      const sessionSelect = el.querySelector('#mm-session');
      const newSessionWrap = el.querySelector('#mm-new-session-wrap');
      const winBox = el.querySelector('#mm-win');
      const placeInput = el.querySelector('#mm-place');
      const syncGame = () => {
        const custom = gameSelect.value === 'custom' || gameSelect.selectedOptions?.[0]?.textContent === 'Custom game';
        if (custom) gameSelect.value = games.find((g) => g.custom)?.id || 'custom';
        customWrap.style.display = custom ? '' : 'none';
      };
      const syncSession = () => {
        newSessionWrap.style.display = sessionSelect.value === '__new__' ? '' : 'none';
      };
      syncGame();
      syncSession();
      gameSelect.addEventListener('change', syncGame);
      sessionSelect.addEventListener('change', syncSession);
      winBox.addEventListener('change', () => {
        if (winBox.checked) placeInput.value = '1';
        else if (placeInput.value === '1') placeInput.value = '';
      });
      el.querySelector('#mm-cancel').addEventListener('click', close);
      const numOrNull = (sel) => {
        const v = el.querySelector(sel).value.trim();
        return v === '' ? null : Number(v);
      };
      const save = el.querySelector('#mm-save');
      save.addEventListener('click', async () => {
        if (save.disabled) return;
        const isCustom = gameSelect.value === 'custom' || gameSelect.selectedOptions?.[0]?.textContent === 'Custom game';
        const game = isCustom ? el.querySelector('#mm-game-custom').value.trim() : gameSelect.value;
        const sessionId = sessionSelect.value === '__new__' ? null : sessionSelect.value;
        const sessionName = sessionSelect.value === '__new__' ? el.querySelector('#mm-session-name').value.trim() : null;
        if (!game) { toast('Choose a game or enter a custom game name.', 'error'); return; }
        if (!sessionId && !sessionName) { toast('Choose an existing session or enter a new session name.', 'error'); return; }
        save.disabled = true;
        try {
          const payload = {
            sessionId,
            sessionName,
            game,
            label: el.querySelector('#mm-label').value.trim(),
            map: el.querySelector('#mm-map').value.trim(),
            agent: el.querySelector('#mm-agent').value.trim(),
            placement: numOrNull('#mm-place'),
            eliminations: numOrNull('#mm-elims'),
            deaths: numOrNull('#mm-deaths'),
            assists: numOrNull('#mm-assists'),
            damageDealt: numOrNull('#mm-damage'),
            durationMinutes: numOrNull('#mm-duration'),
            notes: el.querySelector('#mm-notes').value.trim(),
            tags: el.querySelector('#mm-tags').value.trim(),
            win: winBox.checked ? true : null
          };
          const res = await invoke('manual:create', payload);
          close();
          toast(`Added ${res?.match?.label || 'manual match'}.`, 'ok');
          if (onCreated) await onCreated(res);
        } catch (err) {
          toast(err.message || 'Could not save the manual match.', 'error');
          save.disabled = false;
        }
      });
    }
  });
}

export function openEditMatchModal(match, tournaments, onSaved) {
  openModal({
    title: `Edit ${match.label}`,
    size: 'wide',
    bodyHtml: `
      ${match.isEncrypted ? `
        <div class="notice-bar warn">
          ${icon('lock', 16)}
          <span>This replay's internal match events are encrypted by the game. Metadata (duration, date, size) was read automatically; enter your stats below.</span>
        </div>
      ` : ''}
      <div class="form-grid-3">
        <div class="field"><label class="field-label">Label</label><input class="input" id="em-label" value="${esc(match.label)}" /></div>
        <div class="field"><label class="field-label">Mode</label><input class="input" id="em-mode" value="${esc(match.mode || '')}" placeholder="Ranked Solo" /></div>
        <div class="field"><label class="field-label">Tournament</label>
          <select class="select" id="em-tourney">
            <option value="">None</option>
            ${(tournaments || []).map((t) => `<option value="${esc(t.id)}" ${t.id === match.tournamentId ? 'selected' : ''}>${esc(t.name)}</option>`).join('')}
          </select>
        </div>
      </div>
      <div class="form-grid-4">
        <div class="field"><label class="field-label">Placement (#)</label><input class="input mono" type="number" min="1" max="100" id="em-place" value="${match.placement ?? ''}" placeholder="1–100" /></div>
        <div class="field"><label class="field-label">Eliminations</label><input class="input mono" type="number" min="0" id="em-elims" value="${match.eliminations ?? ''}" placeholder="0" /></div>
        <div class="field"><label class="field-label">Deaths</label><input class="input mono" type="number" min="0" id="em-deaths" value="${match.deaths ?? ''}" placeholder="0" /></div>
        <div class="field"><label class="field-label">Assists</label><input class="input mono" type="number" min="0" id="em-assists" value="${match.assists ?? ''}" placeholder="0" /></div>
        <div class="field"><label class="field-label">Duration (sec)</label><input class="input mono" type="number" min="0" id="em-dur" value="${match.durationSeconds ?? ''}" placeholder="sec" /></div>
      </div>
      <div class="form-grid-3">
        <div class="field"><label class="field-label">Damage Dealt</label><input class="input mono" type="number" min="0" id="em-dmgd" value="${match.damageDealt ?? ''}" /></div>
        <div class="field"><label class="field-label">Damage Taken</label><input class="input mono" type="number" min="0" id="em-dmgt" value="${match.damageTaken ?? ''}" /></div>
        <div class="field"><label class="field-label">Drop Spot</label><input class="input" id="em-drop" value="${esc(match.dropSpot || '')}" placeholder="e.g. Seaport City" /></div>
      </div>
      <div class="field"><label class="field-label">Tags (comma separated)</label><input class="input" id="em-tags" value="${esc(match.tags || '')}" placeholder="endgame, clutch, vod-review" /></div>
      <div class="field"><label class="field-label">VOD Review Notes</label><textarea class="textarea" id="em-notes">${esc(match.notes || '')}</textarea></div>
    `,
    footerHtml: `<button class="btn btn-ghost" id="em-cancel" type="button">Cancel</button><button class="btn btn-primary" id="em-save" type="button">${icon('check', 14)}<span>Save Stats</span></button>`,
    onMount: (el, close) => {
      const numOrNull = (sel) => {
        const v = el.querySelector(sel).value.trim();
        return v === '' ? null : Number(v);
      };
      el.querySelector('#em-cancel').addEventListener('click', close);
      el.querySelector('#em-save').addEventListener('click', async () => {
        try {
          await invoke('matches:update', {
            id: match.id,
            label: el.querySelector('#em-label').value.trim() || match.label,
            mode: el.querySelector('#em-mode').value.trim(),
            tournamentId: el.querySelector('#em-tourney').value || null,
            placement: numOrNull('#em-place'),
            eliminations: numOrNull('#em-elims'),
            deaths: numOrNull('#em-deaths'),
            assists: numOrNull('#em-assists'),
            durationSeconds: numOrNull('#em-dur'),
            damageDealt: numOrNull('#em-dmgd'),
            damageTaken: numOrNull('#em-dmgt'),
            dropSpot: el.querySelector('#em-drop').value.trim(),
            tags: el.querySelector('#em-tags').value.trim(),
            notes: el.querySelector('#em-notes').value.trim()
          });
          close();
          toast(`Saved stats for ${match.label}.`, 'ok');
          if (onSaved) onSaved();
        } catch (err) {
          toast(err.message, 'error');
        }
      });
    }
  });
}
