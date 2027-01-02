import { invoke, on } from '../bridge.js';
import { icon } from '../icons.js';
import { esc, toast, openModal, fmtDateTime, fmtRelative, fmtDuration, makeTableSortable } from '../ui.js';
import { drawLineChart } from '../charts.js';

const GAME_ORDER = ['fortnite', 'valorant', 'cs2', 'lol', 'dota2', 'pubg', 'rocketleague'];
const META = {
  fortnite: { name: 'Fortnite', short: 'FN', icon: 'target' },
  valorant: { name: 'Valorant', short: 'VAL', icon: 'flame' },
  cs2: { name: 'Counter-Strike 2', short: 'CS2', icon: 'zap' },
  lol: { name: 'League of Legends', short: 'LOL', icon: 'star' },
  dota2: { name: 'Dota 2', short: 'DOTA', icon: 'shield' },
  pubg: { name: 'PUBG: Battlegrounds', short: 'PUBG', icon: 'trendUp' },
  rocketleague: { name: 'Rocket League', short: 'RL', icon: 'trendUp' }
};

// Games that are not added because no safe automatic source exists.
const UNSUPPORTED = [
  { name: 'Apex Legends', reason: 'No official match-history API and no local game data interface. Community APIs need a private key and special Discord whitelisting, so they are not safe or stable enough for automatic tracking.' },
  { name: 'Overwatch 2', reason: 'Blizzard publishes no Overwatch 2 match-history API (its Community APIs cover StarCraft II, Diablo III and Overwatch League only). There is no local game data interface for live match data.' },
  { name: 'Marvel Rivals', reason: 'No official public match-history API. Third-party sites use unofficial endpoints with their own keys, and live data needs the separate Overwolf overlay app. Not safe or automatic.' }
];

const KEY_PAGES = {
  valorant: { url: 'https://docs.henrikdev.xyz/authentication', label: 'Open HenrikDev API docs (get a key)' },
  pubg: { url: 'https://developer.pubg.com', label: 'Open PUBG developer portal (free key)' }
};

function gameName(id) { return META[id]?.name || id; }
function nOrNa(v) { return v === null || v === undefined ? 'N/A' : String(v); }
function rate(v, d = 2) { return v === null || v === undefined ? 'N/A' : Number(v).toFixed(d).replace(/\.00$/, '') ; }
function pct(v) { return v === null || v === undefined ? 'N/A' : `${v}%`; }
function matchKd(m) {
  if (m.kills === null || m.kills === undefined || m.deaths === null || m.deaths === undefined || m.deaths === 0) return null;
  return (m.kills / m.deaths).toFixed(2);
}

function badgeClass(state) {
  return state === 'ready' ? 'badge-ok' : state === 'running' ? 'badge-volt' : state === 'needs_setup' || state === 'needs_session' ? 'badge-warn' : state === 'error' ? 'badge-danger' : '';
}

function resultLabel(m) {
  if (m.placement !== null && m.placement !== undefined) {
    return `#${m.placement}${m.win === true ? ' · Win' : ''}`;
  }
  if (m.win === true) return 'Win';
  if (m.win === false) return 'Loss';
  return 'N/A';
}

function resultClass(m) {
  if (m.win === true || m.placement === 1) return 'tr-result win';
  if (m.win === false) return 'tr-result loss';
  return 'tr-result';
}

function detailText(m) {
  return [m.agent, m.map, m.mode].filter((s) => s && String(s).trim().length > 0).join(' · ') || '—';
}

export async function renderTracker(root, ctx, options = {}) {
  let overview = null;
  let bundle = null;
  let health = null;
  let sessionList = [];
  let activeTab = options?.game || 'all';
  let disposed = false;
  let renderTimer = null;
  let searchTimer = null;
  let statSearch = options?.search || '';
  let favOnly = false;
  let activePane = options?.pane === 'stats' ? 'stats' : 'games';

  const loadAll = async () => {
    const [ov, st, sessions, healthReport] = await Promise.all([
      invoke('tracking:overview'),
      invoke('tracking:stats', {}),
      invoke('sessions:list').catch(() => []),
      invoke('tracking:health').catch(() => null)
    ]);
    overview = ov;
    bundle = st;
    health = healthReport;
    sessionList = Array.isArray(sessions) ? sessions : [];
  };

  const summaryFor = (tab) => {
    if (!bundle) return null;
    if (tab === 'all') return bundle.all;
    return bundle.byGame?.[tab] || null;
  };

  const heroHtml = () => {
    const active = overview?.activeGame;
    const ready = (overview?.games || []).filter((g) => g.enabled && g.configured).length;
    const pending = overview?.pendingCount || 0;
    const autoAll = overview?.trackAllGamesWhenEnabled === true;
    const waiting = overview?.waitingGame;
    const waitingName = overview?.waitingGameName || (waiting ? gameName(waiting) : '');
    const openSession = overview?.openSessionName || '';

    const heroBadge = active
      ? `<span class="badge badge-volt"><span class="status-dot live" style="width:6px;height:6px"></span> RECORDING</span>`
      : waiting
        ? `<span class="badge badge-warn">SESSION NEEDED</span>`
        : openSession
          ? `<span class="badge badge-volt"><span class="status-dot live" style="width:6px;height:6px"></span> SESSION ACTIVE</span>`
          : overview?.watching
            ? (autoAll ? `<span class="badge badge-ok">WATCHING FOR GAMES</span>` : `<span class="badge badge-cyan">SESSION MODE</span>`)
            : `<span class="badge">STARTING…</span>`;

    const heroTitle = active
      ? `Tracking ${esc(overview.activeGameName || gameName(active))}`
      : waiting
        ? `${esc(waitingName)} is running — start a session to record`
        : openSession
          ? `Session open — ${esc(openSession)}`
          : ready > 0
            ? (autoAll ? `${ready} game${ready === 1 ? '' : 's'} armed — start a game` : `${ready} game${ready === 1 ? '' : 's'} ready — start a session, then play`)
            : autoAll ? 'Set up a game to start automatic tracking' : 'Start a session to record your games';

    const heroSub = active
      ? `Session: ${esc(overview.activeSessionName || '—')} · started ${esc(fmtDateTime(overview.activeSinceUtc))}`
      : waiting
        ? 'Game is running but not recorded. Start a session first, or turn on "Track all games when Auto Tracking is enabled" in Settings.'
        : openSession
          ? 'Enabled games are recorded into this session while it stays open. Stop the session to finish it.'
          : autoAll
            ? 'Sessions start and end by themselves. No manual steps, no screenshots.'
            : 'Recording starts only during a session. Enable a game above, start a session and play — or turn on "Track all games when Auto Tracking is enabled" in Settings.';

    return `
      <section class="card tracker-hero">
        <div class="row-between" style="flex-wrap:wrap;gap:14px">
          <div class="stack-8">
            <div class="row-wrap" style="gap:8px">
              ${heroBadge}
              ${pending > 0 ? `<span class="badge badge-warn">${pending} match${pending === 1 ? '' : 'es'} waiting for API</span>` : ''}
              ${overview?.closeToTray ? '<span class="badge">TRAY: ON</span>' : ''}
              ${overview?.startWithWindows ? '<span class="badge">STARTS WITH WINDOWS</span>' : ''}
            </div>
            <div class="tracker-hero-title">${heroTitle}</div>
            <div class="tracker-hero-sub">${active ? heroSub : esc(heroSub)}</div>
          </div>
          <div class="tracker-hero-right">
            <div class="tracker-session-chip">
              <div class="tracker-chip-label">${icon('shield', 12)}<span>Local &amp; private</span></div>
              <div class="tracker-chip-text">No game memory, no screen capture, no input automation.</div>
            </div>
          </div>
        </div>
      </section>
    `;
  };

  const healthHtml = () => {
    if (!health) return '';
    const overall = health.overall || 'ok';
    const overallBadge = overall === 'error' ? 'badge-danger' : overall === 'warning' ? 'badge-warn' : 'badge-ok';
    const overallLabel = overall === 'error' ? 'Needs attention' : overall === 'warning' ? 'Check' : 'Healthy';
    const totals = health.totals || {};
    const rows = (health.games || []).map((g) => {
      const meta = META[g.game] || { short: String(g.game || '').slice(0, 3).toUpperCase(), name: g.name || g.game || 'Game' };
      const sevBadge = g.severity === 'error' ? 'badge-danger' : g.severity === 'warning' ? 'badge-warn' : 'badge-ok';
      const sevText = g.severity === 'error' ? 'Problem' : g.severity === 'warning' ? 'Check' : (g.enabled ? 'OK' : 'Off');
      const issues = Array.isArray(g.issues) ? g.issues : [];
      const canSync = g.enabled && g.configured && g.supportsHistorySync;
      return `
        <div class="health-game-row" data-health-game="${esc(g.game)}">
          <div class="health-main">
            <span class="tracker-game-tag">${esc(meta.short || g.game)}</span>
            <div style="min-width:0;flex:1">
              <div class="health-name">${esc(g.name || meta.name || g.game)} <span class="badge ${sevBadge}">${esc(sevText)}</span>${g.recording ? ' <span class="badge badge-volt">LIVE</span>' : ''}${g.pendingCount > 0 ? ` <span class="badge badge-warn">${g.pendingCount} pending</span>` : ''}</div>
              <div class="health-meta">${g.enabled ? esc(g.statusText || (g.configured ? 'Enabled' : 'Setup incomplete')) : 'Off'} · ${g.lastMatchAtUtc ? `Last match ${esc(fmtRelative(g.lastMatchAtUtc))}` : 'No match saved yet'}${g.lastMatchAtUtc ? ` (${esc(fmtDateTime(g.lastMatchAtUtc))})` : ''}</div>
              ${issues.length ? `<div class="health-issues">${issues.map((issue) => `<div class="health-issue">${icon('info', 12)}<span>${esc(issue)}</span></div>`).join('')}</div>` : ''}
              ${g.recommendation ? `<div class="health-reco">${esc(g.recommendation)}</div>` : ''}
            </div>
          </div>
          <div class="row-wrap health-actions">
            ${canSync ? `<button class="btn btn-sm health-sync" type="button" data-health-sync="${esc(g.game)}" title="Import recent matches from the API">${icon('refresh', 13)}<span>Sync history</span></button>` : ''}
            <button class="btn btn-sm health-setup" type="button" data-health-setup="${esc(g.game)}">${icon('settings', 13)}<span>${g.configured ? 'Setup' : 'Set up'}</span></button>
          </div>
        </div>`;
    }).join('');
    return `
      <section class="card stack-12" id="tracker-health-card" data-overall="${esc(overall)}">
        <div class="card-header" style="margin-bottom:2px">
          <div>
            <div class="card-title">${icon('shield', 15)}<span>Tracking Health</span></div>
            <div class="card-sub">Last matches, pending matches and clear problems for each game.</div>
          </div>
          <span class="badge ${overallBadge}" id="tracker-health-overall">${esc(overallLabel)}</span>
        </div>
        <div class="row-wrap">
          <span class="stat-chip">Enabled <strong>${totals.enabled ?? 0}</strong></span>
          <span class="stat-chip">Ready <strong>${totals.configured ?? 0}</strong></span>
          <span class="stat-chip">Pending <strong>${totals.pending ?? health.pendingCount ?? 0}</strong></span>
          <span class="stat-chip">Problems <strong>${totals.problems ?? 0}</strong></span>
        </div>
        <div class="health-list">${rows || `<div class="mini-empty">${icon('info', 15)}<span>No games to check yet.</span></div>`}</div>
      </section>`;
  };

  const liveHtml = () => {
    const games = (overview?.games || []).slice().sort((a, b) => GAME_ORDER.indexOf(a.game) - GAME_ORDER.indexOf(b.game));
    const cards = games.map((g) => {
      const meta = META[g.game] || { short: g.game.toUpperCase(), icon: 'target' };
      const showStatus = g.recording || g.enabled || (g.statusText && g.statusText !== 'Off');
      return `
        <div class="card tracker-game" data-game-card="${esc(g.game)}">
          <div class="row-between" style="align-items:flex-start">
            <div class="row" style="gap:10px;min-width:0">
              <span class="tracker-glyph">${icon(meta.icon, 18)}</span>
              <div style="min-width:0">
                <div class="tracker-game-name">${esc(g.name)}</div>
                <div class="tracker-game-src">${esc(g.source)}</div>
              </div>
            </div>
            <label class="switch" title="Enable automatic tracking">
              <input type="checkbox" data-enable="${esc(g.game)}" ${g.enabled ? 'checked' : ''} />
              <span class="switch-track"></span>
            </label>
          </div>
          ${showStatus ? `<div class="row-wrap" style="gap:6px">
            <span class="badge ${badgeClass(g.state)}">${esc(g.statusText)}</span>
            ${g.recording ? '<span class="badge badge-volt">LIVE</span>' : ''}
          </div>` : ''}
          <div class="tracker-detail" title="${esc(g.detail || '')}">${esc(g.detail || 'No details yet.')}</div>
          <div class="row-between" style="margin-top:auto;gap:8px;flex-wrap:wrap">
            <span class="tracker-last">${g.lastMatchAtUtc ? `Last match ${esc(fmtRelative(g.lastMatchAtUtc))}` : 'No match saved yet'}</span>
            <div class="row-wrap" style="gap:6px">
              ${g.supportsHistorySync && g.configured ? `<button class="btn btn-sm" type="button" data-sync="${esc(g.game)}" title="Import recent matches from the API">${icon('refresh', 13)}<span>Sync history</span></button>` : ''}
              <button class="btn btn-sm" type="button" data-setup="${esc(g.game)}">${icon('settings', 13)}<span>${g.configured ? 'Setup' : 'Set up'}</span></button>
            </div>
          </div>
        </div>
      `;
    }).join('');

    const unsupported = UNSUPPORTED.map((u) => `<div class="tracker-unsupported-row">
      <div class="tracker-unsupported-main">
        <div class="tracker-unsupported-name">${esc(u.name)}</div>
        <div class="tracker-unsupported-reason">${esc(u.reason)}</div>
      </div>
      <button class="btn btn-xs" type="button" data-open-manual="${esc(u.name)}" title="Open Matches & Stats to add a manual match">${icon('plus', 12)}<span>Add manually</span></button>
    </div>`).join('');

    return `
      <div class="stack-16">
        ${heroHtml()}
        ${healthHtml()}
        <section class="tracker-grid">${cards}</section>
        ${pendingHtml()}
        <section class="card stack-12">
          <div class="card-header" style="margin-bottom:2px">
            <div class="card-title">${icon('info', 15)}<span>Games without safe automatic tracking</span></div>
            <span class="card-sub">No safe automatic source exists. Use Add Manual Match on Matches &amp; Stats to record these games.</span>
          </div>
          <div class="stack-8">${unsupported}</div>
        </section>
      </div>`;
  };

  const kpi = (label, value, foot = '') => `
    <div class="tracker-kpi">
      <div class="tracker-kpi-label">${esc(label)}</div>
      <div class="tracker-kpi-val">${esc(value)}</div>
      ${foot ? `<div class="tracker-kpi-foot">${esc(foot)}</div>` : ''}
    </div>
  `;

  const statsHtml = () => {
    const tabs = ['all', ...GAME_ORDER].map((t) => {
      const sum = t === 'all' ? bundle?.all : bundle?.byGame?.[t];
      const count = sum?.matches ?? 0;
      return `<button class="tracker-tab ${activeTab === t ? 'active' : ''}" type="button" data-tab="${t}">${t === 'all' ? 'All games' : esc(gameName(t))}<span class="tracker-tab-count">${count}</span></button>`;
    }).join('');

    const s = summaryFor(activeTab);
    if (!s || s.matches === 0) {
      return `
        <div class="card stack-12">
          <div class="card-header" style="margin-bottom:2px">
            <div class="card-title">${icon('matches', 15)}<span>Tracked Stats</span></div>
          </div>
          <div class="row-wrap" style="gap:6px">${tabs}</div>
          <div class="tracker-empty">
            ${icon('target', 20)}
            <div class="tracker-empty-title">No tracked matches yet</div>
            <div class="tracker-empty-desc">${activeTab === 'all'
              ? 'Enable a game, start a session, then play. Each finished match is saved here automatically.'
              : `${esc(gameName(activeTab))} has no saved matches yet. Enable it above, start a session and play a match.`}</div>
          </div>
          ${pendingHtml()}
        </div>
      `;
    }

    const kpis = [
      kpi('Matches', String(s.matches)),
      kpi('Record', s.decided > 0 ? `${s.wins}W – ${s.losses}L` : 'N/A', s.winRate !== null && s.winRate !== undefined ? `${s.winRate}% win rate` : ''),
      kpi('Avg K/D', rate(s.kd, 2), s.kd === null || s.kd === undefined ? '' : 'Kills ÷ deaths'),
      kpi('Avg Kills', rate(s.avgKills, 1), s.totalKills !== null && s.totalKills !== undefined ? `${Math.round(s.totalKills)} total` : ''),
      kpi('Avg Deaths', rate(s.avgDeaths, 1)),
      kpi('Avg Assists', rate(s.avgAssists, 1)),
      kpi('Avg Damage', rate(s.avgDamage, 0)),
      kpi('Avg Placement', rate(s.avgPlacement, 1), s.bestPlacement !== null && s.bestPlacement !== undefined ? `Best #${s.bestPlacement}` : ''),
      kpi('Avg Duration', s.avgDurationSeconds !== null && s.avgDurationSeconds !== undefined ? fmtDuration(s.avgDurationSeconds) : 'N/A')
    ].join('');

    const recentAll = (bundle.recent || []).filter((m) => activeTab === 'all' || m.game === activeTab);
    const needle = statSearch.trim().toLowerCase();
    const recent = recentAll.filter((m) => {
      if (favOnly && !m.isFavorite) return false;
      if (!needle) return true;
      const hay = `${gameName(m.game)} ${m.map || ''} ${m.agent || ''} ${m.mode || ''} ${m.label || ''} ${m.notes || ''} ${resultLabel(m)} ${m.kills ?? ''} ${m.deaths ?? ''} ${m.assists ?? ''}`.toLowerCase();
      return hay.includes(needle);
    });
    const rows = recent.map((m) => {
      const kd = matchKd(m);
      return `
        <tr data-match-row="${esc(m.id)}">
          <td class="mono tr-date" data-sort-value="${esc(m.startedAtUtc || '')}">${esc(fmtDateTime(m.startedAtUtc))}</td>
          <td data-sort-value="${esc(gameName(m.game))}"><span class="tracker-game-tag">${esc(META[m.game]?.short || m.game)}</span></td>
          <td class="tr-detail" data-sort-value="${esc(detailText(m))}">${esc(detailText(m))}${m.corrected ? ' <span class="badge">CORRECTED</span>' : ''}${m.source === 'auto' ? ' <span class="badge badge-ok">AUTO</span>' : ''}</td>
          <td class="${resultClass(m)}" data-sort-value="${esc(resultLabel(m))}">${esc(resultLabel(m))}</td>
          <td class="mono num" data-sort-value="${m.kills ?? ''}">${esc(nOrNa(m.kills))}</td>
          <td class="mono num" data-sort-value="${m.deaths ?? ''}">${esc(nOrNa(m.deaths))}</td>
          <td class="mono num" data-sort-value="${m.assists ?? ''}">${esc(nOrNa(m.assists))}</td>
          <td class="mono num" data-sort-value="${kd === null ? '' : kd}">${esc(kd === null ? 'N/A' : kd)}</td>
          <td class="mono num" data-sort-value="${m.damage ?? ''}">${esc(nOrNa(m.damage))}</td>
          <td class="mono num" data-sort-value="${m.durationSeconds ?? ''}">${m.durationSeconds ? esc(fmtDuration(m.durationSeconds)) : 'N/A'}</td>
          <td class="tr-actions">
            <button class="icon-btn tr-fav-btn ${m.isFavorite ? 'is-fav' : ''}" type="button" data-fav-match="${esc(m.id)}" title="${m.isFavorite ? 'Remove from favorites' : 'Add to favorites'}" aria-pressed="${m.isFavorite ? 'true' : 'false'}">${icon('star', 14)}</button>
            <button class="icon-btn" type="button" data-edit-match="${esc(m.id)}" title="Correct stats">${icon('edit', 14)}</button>
            <button class="icon-btn" type="button" data-delete-match="${esc(m.id)}" title="Delete match">${icon('trash', 14)}</button>
          </td>
        </tr>
      `;
    }).join('');

    const trend = s.trend || [];
    const hasTrend = trend.some((p) => p.value !== null && p.value !== undefined);
    const trendTitle = 'Kills trend';

    return `
      <div class="card stack-12">
        <div class="card-header tracker-stats-head" style="margin-bottom:2px">
          <div class="card-title">${icon('matches', 15)}<span>Tracked Stats</span></div>
          ${s.bestMatchLabel ? `<div class="tracker-best-chip" title="${esc(s.bestMatchLabel)}">
            <span class="tracker-best-label">Best match</span>
            <span class="tracker-best-val">${esc(s.bestMatchLabel)}</span>
          </div>` : ''}
        </div>
        <div class="row-wrap" style="gap:6px">${tabs}</div>
        <div class="tracker-stat-tools">
          <input class="input tracker-stat-search" id="tracker-stat-search" value="${esc(statSearch)}" placeholder="Search map, agent, mode, notes…" autocomplete="off" spellcheck="false" />
          <button class="btn btn-sm ${favOnly ? 'btn-cyan' : ''}" id="tracker-fav-toggle" type="button" aria-pressed="${favOnly ? 'true' : 'false'}" title="Show favorites only">${icon('star', 13)}<span>Favorites</span></button>
          <span class="tracker-stat-count">${recent.length} of ${recentAll.length}</span>
          <button class="btn btn-sm" id="tracker-export-csv" type="button" title="Export tracked matches to CSV">${icon('external', 13)}<span>Export CSV</span></button>
        </div>
        <div class="tracker-kpi-grid">${kpis}</div>
        ${hasTrend ? `
          <div class="tracker-chart-wrap">
            <div class="tracker-chart-title">${esc(trendTitle)} <span>· last ${trend.filter((p) => p.value !== null && p.value !== undefined).length} matches</span></div>
            <canvas id="tracker-trend" height="170"></canvas>
          </div>` : ''}
        ${pendingHtml()}
        <div class="tracker-table-wrap">
          <table class="tracker-table" id="tracker-stats-table">
            <thead>
              <tr>
                <th data-sort="date" data-sort-type="text">Date</th><th data-sort="game" data-sort-type="text">Game</th><th data-sort="details" data-sort-type="text">Details</th><th data-sort="result" data-sort-type="text">Result</th>
                <th class="num" data-sort="k" data-sort-type="num">K</th><th class="num" data-sort="d" data-sort-type="num">D</th><th class="num" data-sort="a" data-sort-type="num">A</th><th class="num" data-sort="kd" data-sort-type="num">K/D</th>
                <th class="num" data-sort="damage" data-sort-type="num">Damage</th><th class="num" data-sort="duration" data-sort-type="num">Duration</th><th></th>
              </tr>
            </thead>
            <tbody>${rows || '<tr><td colspan="11" class="tr-empty">No matches match your search or favorites filter.</td></tr>'}</tbody>
          </table>
        </div>
      </div>
    `;
  };

  const pendingHtml = () => {
    const pending = bundle?.pending || [];
    if (pending.length === 0) return '';
    const games = [...new Set(pending.map((p) => gameName(p.game)))].join(', ');
    return `<div class="notice-bar">${icon('refresh', 16)}<span>${pending.length} delayed match${pending.length === 1 ? '' : 'es'} waiting for the API (${esc(games)}). NEXUS retries automatically — no duplicate entries.</span></div>`;
  };

  const bindLive = (scope = root) => {
    scope.querySelectorAll('[data-enable]').forEach((el) => {
      el.addEventListener('change', async () => {
        const game = el.dataset.enable;
        try {
          await invoke('tracking:saveConfig', { game, enabled: el.checked });
          await refreshAll();
        } catch (err) {
          toast(err.message, 'error');
          el.checked = !el.checked;
        }
      });
    });
    scope.querySelectorAll('[data-setup]').forEach((el) => {
      el.addEventListener('click', () => openWizard(el.dataset.setup));
    });
    scope.querySelectorAll('[data-sync]').forEach((el) => {
      el.addEventListener('click', async () => {
        const game = el.dataset.sync;
        el.disabled = true;
        try {
          const res = await invoke('tracking:syncHistory', { game });
          toast(res.message || (res.ok ? 'History synced.' : 'History sync failed.'), res.ok ? 'ok' : 'error');
          await refreshAll();
        } catch (err) {
          toast(err.message, 'error');
        }
        el.disabled = false;
      });
    });
    scope.querySelectorAll('[data-health-sync]').forEach((el) => {
      el.addEventListener('click', async () => {
        const game = el.dataset.healthSync;
        if (el.disabled) return;
        el.disabled = true;
        try {
          const res = await invoke('tracking:syncHistory', { game });
          toast(res.message || (res.ok ? 'History synced.' : 'History sync failed.'), res.ok ? 'ok' : 'error');
          await refreshAll();
        } catch (err) {
          toast(err.message || 'History sync failed.', 'error');
          el.disabled = false;
        }
      });
    });
    scope.querySelectorAll('[data-health-setup]').forEach((el) => {
      el.addEventListener('click', () => openWizard(el.dataset.healthSetup));
    });
    scope.querySelectorAll('[data-open-manual]').forEach((el) => {
      el.addEventListener('click', () => ctx.navigate('matches'));
    });
  };

  const paintLive = () => {
    const holder = root.querySelector('#tracker-pane-games');
    if (!holder) return;
    holder.innerHTML = liveHtml();
    bindLive(holder);
  };

  const paintStats = () => {
    const holder = root.querySelector('#tracker-pane-stats');
    if (!holder) return;
    const activeEl = document.activeElement;
    const wasSearch = activeEl?.id === 'tracker-stat-search';
    const caret = wasSearch ? { start: activeEl.selectionStart, end: activeEl.selectionEnd } : null;
    holder.innerHTML = statsHtml();
    makeTableSortable(holder.querySelector('#tracker-stats-table'));
    bindStats();
    if (wasSearch) {
      const el = holder.querySelector('#tracker-stat-search');
      if (el) {
        el.focus({ preventScroll: true });
        const len = el.value.length;
        const start = Math.min(caret?.start ?? len, len);
        const end = Math.min(caret?.end ?? len, len);
        try { el.setSelectionRange(start, end); } catch { }
      }
    }
  };

  const applyPane = () => {
    const panes = { games: '#tracker-pane-games', stats: '#tracker-pane-stats' };
    for (const [key, sel] of Object.entries(panes)) {
      const el = root.querySelector(sel);
      if (el) el.classList.toggle('hidden', key !== activePane);
    }
    root.querySelectorAll('[data-pane]').forEach((b) => b.classList.toggle('active', b.dataset.pane === activePane));
    if (activePane === 'stats') drawTrend();
  };

  const drawTrend = () => {
    const canvas = root.querySelector('#tracker-trend');
    if (!canvas) return;
    const s = summaryFor(activeTab);
    if (!s) return;
    const values = (s.trend || []).map((p) => (p.value === null || p.value === undefined ? NaN : Number(p.value)));
    const labels = (s.trend || []).map((p) => p.label || '');
    const accent = getComputedStyle(document.documentElement).getPropertyValue('--accent').trim() || '#C8F135';
    drawLineChart(canvas, [{ color: accent, fill: true, dots: true, values }], { labels });
  };

  const bindStats = () => {
    root.querySelectorAll('[data-tab]').forEach((el) => {
      el.addEventListener('click', () => {
        activeTab = el.dataset.tab;
        root.querySelectorAll('[data-tab]').forEach((b) => b.classList.toggle('active', b === el));
        paintStats();
      });
    });
    const searchEl = root.querySelector('#tracker-stat-search');
    searchEl?.addEventListener('input', (e) => {
      statSearch = e.target.value;
      clearTimeout(searchTimer);
      searchTimer = setTimeout(() => {
        searchTimer = null;
        if (!disposed && ctx.appState?.route === 'tracker') paintStats();
      }, 140);
    });
    root.querySelector('#tracker-fav-toggle')?.addEventListener('click', () => {
      favOnly = !favOnly;
      paintStats();
    });
    root.querySelector('#tracker-export-csv')?.addEventListener('click', async (e) => {
      const btn = e.currentTarget;
      if (btn.disabled) return;
      btn.disabled = true;
      try {
        const r = await invoke('tracking:exportCsv');
        if (r?.ok) toast(`Exported ${r.count} tracked match${r.count === 1 ? '' : 'es'} to CSV.`, 'ok');
      } catch (err) {
        toast(err.message || 'Could not export tracked matches.', 'error');
      }
      btn.disabled = false;
    });
    root.querySelectorAll('[data-fav-match]').forEach((el) => {
      el.addEventListener('click', async () => {
        const m = (bundle.recent || []).find((x) => x.id === el.dataset.favMatch);
        if (!m) return;
        el.disabled = true;
        const next = !m.isFavorite;
        try {
          await invoke('tracking:updateMatch', { id: m.id, isFavorite: next });
          m.isFavorite = next;
          paintStats();
          toast(next ? 'Added to favorites.' : 'Removed from favorites.', 'ok');
        } catch (err) {
          toast(err.message || 'Could not update the match.', 'error');
          el.disabled = false;
        }
      });
    });
    root.querySelectorAll('[data-edit-match]').forEach((el) => {
      el.addEventListener('click', () => {
        const m = (bundle.recent || []).find((x) => x.id === el.dataset.editMatch);
        if (m) openEditModal(m);
      });
    });
    root.querySelectorAll('[data-delete-match]').forEach((el) => {
      el.addEventListener('click', () => {
        const m = (bundle.recent || []).find((x) => x.id === el.dataset.deleteMatch);
        if (m) openDeleteModal(m);
      });
    });
  };

  const refreshAll = async () => {
    try {
      await loadAll();
      if (disposed) return;
      paintLive();
      paintStats();
      applyPane();
    } catch (err) {
      toast(err.message, 'error');
    }
  };

  const scheduleRefresh = () => {
    clearTimeout(renderTimer);
    renderTimer = setTimeout(refreshAll, 350);
  };

  // ---------- Wizard ----------

  const openWizard = async (game) => {
    let view;
    try {
      view = await invoke('tracking:getConfig', { game });
    } catch (err) {
      toast(err.message, 'error');
      return;
    }
    const cfg = view.config || {};
    const status = view.status || {};
    const meta = META[game] || { name: gameName(game) };
    const keyPage = KEY_PAGES[game];

    const steps = {
      fortnite: [
        'Start Fortnite normally. Nothing else is needed.',
        'NEXUS watches your replay folder read-only and copies each new finished .replay into the active session while a session is open.',
        'Every copy is parsed in a separate worker process with a timeout and an EventsOnly fallback.',
        'Stats saved per match: eliminations, deaths, assists, damage, placement, win, accuracy and lobby size.'
      ],
      valorant: [
        'Create or sign in to your HenrikDev account and copy your API key.',
        'Enter the Riot ID you play on (name and tag, without the #).',
        'Pick your region (affinity) and platform, then press Test connection.',
        'Enable tracking and save. While Valorant runs, NEXUS checks the API and records each completed match once.'
      ],
      cs2: [
        'Find the Counter-Strike Global Offensive folder (auto-detect uses your Steam libraries).',
        'Write the NEXUS config file into game\\csgo\\cfg. NEXUS asks before writing.',
        'Start CS2. The game reads the config at launch and sends map data to 127.0.0.1 in real time.',
        'Each played map (competitive, casual, wingman…) is saved when the map ends. Kills, deaths, assists, score, MVPs, rounds and win/loss are saved.'
      ],
      lol: [
        'No setup and no key are needed.',
        'While League of Legends runs, NEXUS reads the official Live Client Data API on 127.0.0.1:2999 (only available in a match).',
        'The game is saved when the match ends. Kills, deaths, assists, CS, wards, level and win/loss are saved.'
      ],
      dota2: [
        'Find the dota 2 beta folder (auto-detect uses your Steam libraries).',
        'Write the NEXUS config file into game\\dota\\cfg\\gamestate_integration. NEXUS asks before writing.',
        'Start Dota 2. The game reads the config at launch and sends game data to 127.0.0.1 in real time.',
        'Each game is saved when it ends. Kills, deaths, assists, hero damage, GPM, XPM, last hits, denies, hero level, net worth and win/loss are saved.'
      ],
      pubg: [
        'Create a free developer account at developer.pubg.com and copy your API key.',
        'Enter your exact in-game player name and choose your platform (shard).',
        'Press Test connection to confirm the name is found.',
        'Enable tracking and save. While PUBG runs, NEXUS checks the official API and records each finished match once.'
      ],
      rocketleague: [
        'No API key is needed. Enter your exact in-game Rocket League name so NEXUS can find your row in the stats.',
        'NEXUS writes the official Stats API settings (PacketSendRate=5, Port=49123) into TAStatsAPI.ini in the game folder. Close Rocket League first; NEXUS asks before writing.',
        'Start Rocket League. While it runs, NEXUS connects to the local Stats API on 127.0.0.1:49123.',
        'When a match ends, goals, assists, saves, shots, demos, score and win/loss are saved automatically.'
      ]
    }[game] || [];

    const stepsHtml = steps.map((s, i) => `<li><span class="tracker-step-n">${i + 1}</span><span>${esc(s)}</span></li>`).join('');

    let fieldsHtml = '';
    let extraHtml = '';

    if (game === 'fortnite') {
      fieldsHtml = `
        <label class="tracker-toggle-row">
          <span class="tracker-toggle-text">Tournament sessions: parse replays only after the session ends<span class="tracker-field-hint">Slower start, lower CPU during play.</span></span>
          <span class="switch"><input type="checkbox" id="wz-tourn" ${cfg.tournamentParseOnly !== false ? 'checked' : ''} /><span class="switch-track"></span></span>
        </label>
        <div class="notice-bar">${icon('info', 16)}<span>Replay source folder (Settings): <span class="mono">${esc(status.detail || 'checked by Test')}</span></span></div>
      `;
    } else if (game === 'valorant') {
      fieldsHtml = `
        <div class="form-grid-2">
          <div class="field"><label class="field-label" for="wz-name">Riot ID name</label><input class="input" id="wz-name" value="${esc(cfg.riotName || '')}" placeholder="e.g. Player" spellcheck="false" /></div>
          <div class="field"><label class="field-label" for="wz-tag">Riot ID tag (without #)</label><input class="input" id="wz-tag" value="${esc(cfg.riotTag || '')}" placeholder="e.g. EUW" spellcheck="false" /></div>
          <div class="field"><label class="field-label" for="wz-affinity">Region (affinity)</label>
            <select class="select" id="wz-affinity">${['eu', 'na', 'ap', 'kr', 'br', 'latam'].map((v) => `<option value="${v}" ${(cfg.affinity || 'eu') === v ? 'selected' : ''}>${v.toUpperCase()}</option>`).join('')}</select>
          </div>
          <div class="field"><label class="field-label" for="wz-platform">Platform</label>
            <select class="select" id="wz-platform">${['pc', 'console'].map((v) => `<option value="${v}" ${(cfg.platform || 'pc') === v ? 'selected' : ''}>${v === 'pc' ? 'PC' : 'Console'}</option>`).join('')}</select>
          </div>
        </div>
        <div class="field">
          <label class="field-label" for="wz-secret">HenrikDev API key ${view.hasSecret ? '<span class="badge badge-ok">SAVED · ENCRYPTED</span>' : ''}</label>
          <input class="input mono" id="wz-secret" type="password" value="" placeholder="${view.hasSecret ? '•••••••• (leave empty to keep the saved key)' : 'Paste your API key'}" autocomplete="off" spellcheck="false" />
          <div class="tracker-field-hint">Stored encrypted with Windows DPAPI. The key is never shown again and never written to logs.</div>
        </div>
      `;
    } else if (game === 'pubg') {
      fieldsHtml = `
        <div class="form-grid-2">
          <div class="field"><label class="field-label" for="wz-name">In-game player name</label><input class="input" id="wz-name" value="${esc(cfg.playerName || '')}" placeholder="Exact player name" spellcheck="false" /></div>
          <div class="field"><label class="field-label" for="wz-shard">Platform (shard)</label>
            <select class="select" id="wz-shard">${['steam', 'kakao', 'psn', 'xbox'].map((v) => `<option value="${v}" ${(cfg.shard || 'steam') === v ? 'selected' : ''}>${v}</option>`).join('')}</select>
          </div>
        </div>
        <div class="field">
          <label class="field-label" for="wz-secret">PUBG API key ${view.hasSecret ? '<span class="badge badge-ok">SAVED · ENCRYPTED</span>' : ''}</label>
          <input class="input mono" id="wz-secret" type="password" value="" placeholder="${view.hasSecret ? '•••••••• (leave empty to keep the saved key)' : 'Paste your API key'}" autocomplete="off" spellcheck="false" />
          <div class="tracker-field-hint">Free key from developer.pubg.com (10 requests per minute; match details are not rate limited). Stored encrypted with Windows DPAPI.</div>
        </div>
      `;
    } else if (game === 'cs2' || game === 'dota2' || game === 'rocketleague') {
      const folderLabel = game === 'cs2' ? 'Counter-Strike Global Offensive folder' : game === 'dota2' ? 'dota 2 beta folder' : 'Rocket League folder (contains TAGame)';
      fieldsHtml = `
        ${game === 'rocketleague' ? `
        <div class="field">
          <label class="field-label" for="wz-name">In-game player name</label>
          <input class="input" id="wz-name" value="${esc(cfg.playerName || '')}" placeholder="Exact name shown in Rocket League" spellcheck="false" />
          <div class="tracker-field-hint">Used to find your row in the match stats. Case does not matter.</div>
        </div>` : ''}
        <div class="field">
          <label class="field-label" for="wz-folder">${esc(folderLabel)}</label>
          <div class="row" style="gap:8px">
            <input class="input mono" id="wz-folder" value="${esc(cfg.configPath || '')}" placeholder="Paste the game folder or use Set up automatically" spellcheck="false" />
            <button class="btn btn-sm" type="button" id="wz-detect">${icon('search', 13)}<span>Auto-detect</span></button>
            <button class="btn btn-sm" type="button" id="wz-browse">${icon('folder', 13)}<span>Browse</span></button>
          </div>
          <div class="tracker-field-hint">Config file target: <span class="mono" id="wz-cfgpath">${esc(view.configFilePath || 'not set')}</span> <span id="wz-cfgexists" class="badge ${view.configFileExists ? 'badge-ok' : 'badge-warn'}">${view.configFileExists ? 'INSTALLED' : 'NOT WRITTEN'}</span></div>
        </div>
        <div class="tracker-cfg-actions" id="wz-cfg-actions">
          <button class="btn btn-sm btn-primary" type="button" id="wz-autosetup">${icon('zap', 13)}<span>Set up automatically</span></button>
          <button class="btn btn-sm" type="button" id="wz-write">${icon('download', 13)}<span>Write config file…</span></button>
          <button class="btn btn-sm btn-ghost" type="button" id="wz-remove">${icon('trash', 13)}<span>${game === 'rocketleague' ? 'Disable Stats API' : 'Remove config file'}</span></button>
        </div>
        <div class="tracker-confirm hidden" id="wz-confirm">
          <div class="tracker-confirm-text" id="wz-confirm-text"></div>
          <div class="row" style="gap:8px;justify-content:flex-end">
            <button class="btn btn-sm btn-ghost" type="button" id="wz-confirm-no">Cancel</button>
            <button class="btn btn-sm btn-primary" type="button" id="wz-confirm-yes">Confirm</button>
          </div>
        </div>
        <div class="notice-bar">${icon('info', 16)}<span>NEXUS never writes into game folders without your confirmation. ${game === 'rocketleague' ? 'The config enables the official local Stats API on 127.0.0.1:49123. Close Rocket League before writing the file.' : 'The config only tells the game to send data to NEXUS on this PC (127.0.0.1).'}</span></div>
      `;
    } else {
      fieldsHtml = `<div class="notice-bar">${icon('info', 16)}<span>The League of Legends API needs no key and no files. Nothing else to configure.</span></div>`;
    }

    if (keyPage) {
      extraHtml = `<div class="tracker-key-link"><a href="${keyPage.url}" target="_blank" rel="noopener" class="btn btn-sm">${icon('external', 13)}<span>${esc(keyPage.label)}</span></a></div>`;
    }

    const body = `
      <div class="stack-12">
        <div class="row-wrap" style="gap:8px">
          <span class="badge ${badgeClass(status.state || 'off')}">${esc(status.statusText || 'Off')}</span>
          <span class="tracker-game-src">${esc(status.source || '')}</span>
        </div>
        <ol class="tracker-steps">${stepsHtml}</ol>
        ${extraHtml}
        ${fieldsHtml}
        <div class="tracker-test-result hidden" id="wz-test-result"></div>
      </div>
    `;

    openModal({
      title: `Auto Tracking · ${meta.name} Setup`,
      size: 'wide',
      bodyHtml: body,
      footerHtml: `
        <label class="wz-enable-toggle" title="Enable automatic tracking">
          <span class="switch"><input type="checkbox" id="wz-enabled" ${view.enabled ? 'checked' : ''} /><span class="switch-track"></span></span>
          <span>Enable automatic tracking</span>
        </label>
        <button class="btn btn-ghost" type="button" id="wz-cancel">Close</button>
        <button class="btn" type="button" id="wz-test">${icon('zap', 14)}<span>Test connection</span></button>
        <button class="btn btn-primary" type="button" id="wz-save">${icon('check', 14)}<span>Save setup</span></button>
      `,
      onMount: (el, close) => {
        const q = (sel) => el.querySelector(sel);
        const setResult = (res) => {
          const box = q('#wz-test-result');
          if (!box) return;
          box.classList.remove('hidden');
          box.className = `tracker-test-result ${res.ok ? 'ok' : 'fail'}`;
          box.innerHTML = `<div class="tracker-test-title">${icon(res.ok ? 'check' : 'close', 14)}<span>${esc(res.ok ? 'Connection OK' : 'Not connected')}</span></div><div>${esc(res.message || '')}</div>${res.detail ? `<div class="tracker-test-detail mono">${esc(res.detail)}</div>` : ''}`;
        };

        const collectConfig = () => {
          const c = {};
          if (game === 'fortnite') {
            c.tournamentParseOnly = q('#wz-tourn')?.checked ?? true;
          } else if (game === 'valorant') {
            c.riotName = q('#wz-name')?.value.trim() || '';
            c.riotTag = q('#wz-tag')?.value.trim() || '';
            c.affinity = q('#wz-affinity')?.value || 'eu';
            c.platform = q('#wz-platform')?.value || 'pc';
          } else if (game === 'pubg') {
            c.playerName = q('#wz-name')?.value.trim() || '';
            c.shard = q('#wz-shard')?.value || 'steam';
          } else if (game === 'cs2' || game === 'dota2') {
            c.configPath = q('#wz-folder')?.value.trim() || '';
          } else if (game === 'rocketleague') {
            c.playerName = q('#wz-name')?.value.trim() || '';
            c.configPath = q('#wz-folder')?.value.trim() || '';
          }
          return c;
        };
        const secretVal = () => q('#wz-secret')?.value.trim() || '';

        const save = async (forceEnable = false) => {
          const enabled = forceEnable ? true : (q('#wz-enabled')?.checked ?? false);
          const payload = { game, enabled, config: collectConfig() };
          if (secretVal()) payload.secret = secretVal();
          return invoke('tracking:saveConfig', payload);
        };

        const updateCfgInfo = (saved) => {
          if (!q('#wz-cfgpath')) return;
          q('#wz-cfgpath').textContent = saved.configFilePath || 'not set';
          const badge = q('#wz-cfgexists');
          badge.textContent = saved.configFileExists ? 'INSTALLED' : 'NOT WRITTEN';
          badge.className = `badge ${saved.configFileExists ? 'badge-ok' : 'badge-warn'}`;
        };

        q('#wz-cancel')?.addEventListener('click', () => { close(); refreshAll(); });

        q('#wz-test')?.addEventListener('click', async () => {
          const btn = q('#wz-test');
          btn.disabled = true;
          try {
            const res = await invoke('tracking:test', { game, config: collectConfig(), secret: secretVal() });
            setResult(res);
          } catch (err) {
            setResult({ ok: false, message: err.message });
          }
          btn.disabled = false;
        });

        q('#wz-save')?.addEventListener('click', async () => {
          try {
            await save();
            close();
            toast(`${meta.name} setup saved.`, 'ok');
            await ctx.refreshShellStatus();
            await refreshAll();
          } catch (err) {
            toast(err.message, 'error');
          }
        });

        // CS2 / Dota 2 / Rocket League folder helpers (one-click setup + manual options)
        if (game === 'cs2' || game === 'dota2' || game === 'rocketleague') {
          const confirmBox = q('#wz-confirm');
          let pendingAction = null;

          q('#wz-detect')?.addEventListener('click', async () => {
            try {
              const res = await invoke('tracking:cfg', { game, action: 'detect' });
              if (res.folder) {
                q('#wz-folder').value = res.folder;
                toast(res.exists ? `Found game folder. Config file already installed.` : `Found game folder: ${res.folder}`, 'ok');
              } else {
                toast('Game folder not found automatically. Press Browse and pick the game folder.', 'error');
              }
            } catch (err) {
              toast(err.message, 'error');
            }
          });

          q('#wz-browse')?.addEventListener('click', async () => {
            const pickTitle = game === 'cs2'
              ? 'Select the Counter-Strike Global Offensive folder'
              : game === 'dota2'
                ? 'Select the dota 2 beta folder'
                : 'Select the Rocket League folder (the one that contains TAGame)';
            const folder = await invoke('dialog:pickFolder', { title: pickTitle });
            if (folder) q('#wz-folder').value = folder;
          });

          const askConfirm = (text, label, action) => {
            pendingAction = action;
            q('#wz-confirm-text').innerHTML = text;
            q('#wz-confirm-yes').innerHTML = `${icon('check', 13)}<span>${esc(label)}</span>`;
            confirmBox.classList.remove('hidden');
          };
          q('#wz-confirm-no')?.addEventListener('click', () => { pendingAction = null; confirmBox.classList.add('hidden'); refreshAll(); });
          q('#wz-confirm-yes')?.addEventListener('click', async () => {
            const action = pendingAction;
            pendingAction = null;
            confirmBox.classList.add('hidden');
            if (!action) return;
            try {
              await action();
            } catch (err) {
              toast(err.message, 'error');
            }
          });

          q('#wz-autosetup')?.addEventListener('click', async () => {
            try {
              if (game === 'rocketleague' && !(q('#wz-name')?.value.trim())) {
                toast('Enter your in-game Rocket League name first.', 'error');
                return;
              }
              const found = await invoke('tracking:cfg', { game, action: 'detect' });
              if (!found.folder) {
                toast('Game folder not found automatically. Paste the folder path or press Browse, then write the config file.', 'error');
                return;
              }
              q('#wz-folder').value = found.folder;
              // Save the folder path only. Tracking stays off until the config file is written.
              const saved = await save();
              updateCfgInfo(saved);
              const path = saved.configFilePath;
              if (!path) { toast('Could not resolve the config file path.', 'error'); return; }
              askConfirm(
                `NEXUS found ${esc(meta.name)} at<div class="mono tracker-confirm-path">${esc(found.folder)}</div><div class="tracker-field-hint">This writes the config file, turns on automatic tracking and listens locally (127.0.0.1). ${game === 'rocketleague' ? 'Close Rocket League before writing the file.' : 'Restart the game if it is open.'}</div>`,
                'Write config & enable',
                async () => {
                  const res = await invoke('tracking:cfg', { game, action: 'write' });
                  if (res.written) {
                    q('#wz-cfgpath').textContent = res.path;
                    const badge = q('#wz-cfgexists');
                    badge.textContent = 'INSTALLED';
                    badge.className = 'badge badge-ok';
                    try { setResult(await invoke('tracking:test', { game })); } catch (_) { /* test is informational */ }
                    q('#wz-enabled').checked = true;
                    const enabledSaved = await save(true);
                    updateCfgInfo(enabledSaved);
                    toast(`Setup complete. Start ${meta.name} (or restart it) and play a match.`, 'ok');
                    await ctx.refreshShellStatus();
                    await refreshAll();
                  }
                }
              );
            } catch (err) {
              toast(err.message, 'error');
            }
          });

          q('#wz-write')?.addEventListener('click', async () => {
            try {
              if (!collectConfig().configPath) { toast('Choose the game folder first.', 'error'); return; }
              if (game === 'rocketleague' && !collectConfig().playerName) { toast('Enter your in-game Rocket League name first.', 'error'); return; }
              const saved = await save();
              updateCfgInfo(saved);
              const path = saved.configFilePath;
              if (!path) { toast('Could not resolve the config file path.', 'error'); return; }
              const confirmText = game === 'rocketleague'
                ? `NEXUS will enable the official Stats API in:<div class="mono tracker-confirm-path">${esc(path)}</div><div class="tracker-field-hint">Other settings in the file stay intact. Close Rocket League before writing. You can turn it off later with "Disable Stats API".</div>`
                : `NEXUS will write this file into your game folder:<div class="mono tracker-confirm-path">${esc(path)}</div><div class="tracker-field-hint">The game reads it at launch. You can remove it at any time with "Remove config file".</div>`;
              askConfirm(
                confirmText,
                'Write config file',
                async () => {
                  const res = await invoke('tracking:cfg', { game, action: 'write' });
                  if (res.written) {
                    q('#wz-cfgpath').textContent = res.path;
                    const badge = q('#wz-cfgexists');
                    badge.textContent = 'INSTALLED';
                    badge.className = 'badge badge-ok';
                    toast(game === 'rocketleague'
                      ? 'Config file written. Restart Rocket League if it was open, then play a match.'
                      : 'Config file written. Start the game to begin tracking.', 'ok');
                  }
                }
              );
            } catch (err) {
              toast(err.message, 'error');
            }
          });

          q('#wz-remove')?.addEventListener('click', async () => {
            try {
              if (!collectConfig().configPath) { toast('No config file path set.', 'error'); return; }
              const saved = await save();
              updateCfgInfo(saved);
              const path = saved.configFilePath;
              const confirmText = game === 'rocketleague'
                ? `Turn off the NEXUS Stats API settings in:<div class="mono tracker-confirm-path">${esc(path || '')}</div><div class="tracker-field-hint">NEXUS sets PacketSendRate=0 and keeps the rest of the file.</div>`
                : `Remove the NEXUS config file from the game folder?<div class="mono tracker-confirm-path">${esc(path || '')}</div>`;
              askConfirm(
                confirmText,
                game === 'rocketleague' ? 'Disable' : 'Remove file',
                async () => {
                  const res = await invoke('tracking:cfg', { game, action: 'remove' });
                  if (game === 'rocketleague') {
                    toast(res.removed ? 'Stats API disabled in the config file.' : 'Config file was not found.', res.removed ? 'ok' : 'info');
                  } else {
                    toast(res.removed ? 'Config file removed.' : 'Config file was not found.', res.removed ? 'ok' : 'info');
                  }
                  updateCfgInfo(await invoke('tracking:getConfig', { game }));
                }
              );
            } catch (err) {
              toast(err.message, 'error');
            }
          });
        }
      }
    });
  };

  // ---------- Correction / delete modals ----------

  const EXTRA_LABELS = {
    headshots: 'Headshots', bodyshots: 'Body shots', legshots: 'Leg shots', damageTaken: 'Damage taken',
    roundsWon: 'Rounds won', roundsLost: 'Rounds lost', mvps: 'MVPs', rounds: 'Rounds',
    cs: 'CS', wards: 'Ward score', level: 'Level',
    lastHits: 'Last hits', denies: 'Denies', gpm: 'GPM', xpm: 'XPM', netWorth: 'Net worth', heroLevel: 'Hero level',
    dbnos: 'DBNOs', headshotKills: 'Headshot kills', killStreaks: 'Kill streaks', longestKill: 'Longest kill',
    killPlace: 'Kill place', boosts: 'Boosts', heals: 'Heals', revives: 'Revives', distance: 'Distance travelled',
    walkDistance: 'Walk distance', rideDistance: 'Ride distance', swimDistance: 'Swim distance',
    timeSurvived: 'Time survived', weaponsAcquired: 'Weapons acquired', vehicleDestroys: 'Vehicles destroyed',
    roadKills: 'Road kills', teamKills: 'Team kills',
    saves: 'Saves', shots: 'Shots', demos: 'Demos', accuracy: 'Accuracy', players: 'Players in match'
  };

  const fmtExtraStat = (key, v) => {
    if (key === 'timeSurvived') {
      const s = Math.max(0, Math.floor(v));
      const h = Math.floor(s / 3600), m = Math.floor((s % 3600) / 60), r = s % 60;
      return h > 0 ? `${h}h ${String(m).padStart(2, '0')}m` : `${m}m ${String(r).padStart(2, '0')}s`;
    }
    if (key === 'accuracy') return `${Number(v).toFixed(1)}%`;
    if (key === 'longestKill') return `${Number(v).toFixed(1)} m`;
    if (['distance', 'walkDistance', 'rideDistance', 'swimDistance'].includes(key)) return `${Math.round(v).toLocaleString('en-US')} m`;
    if (key === 'netWorth') return Math.round(v).toLocaleString('en-US');
    return Number.isInteger(v) ? v.toLocaleString('en-US') : Number(v).toFixed(1);
  };

  const extraChipsHtml = (m) => {
    const e = m.extra || {};
    const num = (k) => (e[k] !== null && e[k] !== undefined && Number.isFinite(Number(e[k])) ? Number(e[k]) : null);
    const chips = [];
    for (const [key, label] of Object.entries(EXTRA_LABELS)) {
      const v = num(key);
      if (v !== null) chips.push([label, fmtExtraStat(key, v)]);
    }
    const hs = num('headshots'), body = num('bodyshots'), leg = num('legshots');
    if (hs !== null && (body !== null || leg !== null)) {
      const shots = hs + (body || 0) + (leg || 0);
      if (shots > 0) chips.push(['Headshot %', `${(hs / shots * 100).toFixed(1)}%`]);
    }
    const rounds = num('rounds') ?? ((num('roundsWon') !== null || num('roundsLost') !== null) ? (num('roundsWon') || 0) + (num('roundsLost') || 0) : null);
    if (rounds && rounds > 0) {
      if (m.damage !== null && m.damage !== undefined) chips.push(['ADR', (Number(m.damage) / rounds).toFixed(1)]);
      if (m.game === 'valorant' && m.score !== null && m.score !== undefined) chips.push(['ACS', String(Math.round(Number(m.score) / rounds))]);
    }
    const cs = num('cs');
    if (cs !== null && m.durationSeconds) chips.push(['CS / min', (cs / (m.durationSeconds / 60)).toFixed(1)]);
    if (num('headshotKills') !== null && m.kills) chips.push(['Headshot kill %', `${(num('headshotKills') / m.kills * 100).toFixed(1)}%`]);
    if (m.game === 'rocketleague' && num('shots') > 0 && m.kills !== null && m.kills !== undefined) chips.push(['Shooting %', `${(m.kills / num('shots') * 100).toFixed(1)}%`]);
    if (chips.length === 0) return '';
    return `<div class="field"><label class="field-label">Stats from the game source (read-only)</label><div class="row-wrap" style="gap:6px">${chips.map(([l, v]) => `<span class="cmp-pick-chip">${esc(l)} <strong>${esc(v)}</strong></span>`).join('')}</div></div>`;
  };

  const openEditModal = (m) => {
    const val = (v) => (v === null || v === undefined ? '' : String(v));
    openModal({
      title: `Match Details & Correction · ${gameName(m.game)}`,
      size: 'wide',
      bodyHtml: `
        <div class="notice-bar">${icon('edit', 16)}<span>Edit the recorded match values below.</span></div>
        ${extraChipsHtml(m)}
        <div class="form-grid-2">
          <div class="field"><label class="field-label" for="em-k">Kills</label><input class="input" id="em-k" type="number" min="0" value="${esc(val(m.kills))}" /></div>
          <div class="field"><label class="field-label" for="em-d">Deaths</label><input class="input" id="em-d" type="number" min="0" value="${esc(val(m.deaths))}" /></div>
          <div class="field"><label class="field-label" for="em-a">Assists</label><input class="input" id="em-a" type="number" min="0" value="${esc(val(m.assists))}" /></div>
          <div class="field"><label class="field-label" for="em-dmg">Damage</label><input class="input" id="em-dmg" type="number" min="0" value="${esc(val(m.damage))}" /></div>
          <div class="field"><label class="field-label" for="em-place">Placement</label><input class="input" id="em-place" type="number" min="1" value="${esc(val(m.placement))}" /></div>
          <div class="field"><label class="field-label" for="em-win">Result</label>
            <select class="select" id="em-win">
              <option value="" ${m.win === null || m.win === undefined ? 'selected' : ''}>Not set</option>
              <option value="true" ${m.win === true ? 'selected' : ''}>Win</option>
              <option value="false" ${m.win === false ? 'selected' : ''}>Loss</option>
            </select>
          </div>
          <div class="field"><label class="field-label" for="em-dur">Duration (seconds)</label><input class="input" id="em-dur" type="number" min="0" value="${esc(val(m.durationSeconds))}" /></div>
          <div class="field"><label class="field-label" for="em-mode">Mode</label><input class="input" id="em-mode" value="${esc(m.mode || '')}" /></div>
          <div class="field"><label class="field-label" for="em-map">Map</label><input class="input" id="em-map" value="${esc(m.map || '')}" /></div>
          <div class="field"><label class="field-label" for="em-agent">Agent / Champion / Hero</label><input class="input" id="em-agent" value="${esc(m.agent || '')}" /></div>
          <div class="field"><label class="field-label" for="em-session">Session</label>
            <select class="select" id="em-session">
              <option value="" ${!m.sessionId ? 'selected' : ''}>No session</option>
              ${sessionList.map((s) => `<option value="${esc(s.id)}" ${s.id === m.sessionId ? 'selected' : ''}>${esc(s.name)}${s.tournamentName ? ` · ${esc(s.tournamentName)}` : ''}</option>`).join('')}
            </select>
          </div>
        </div>
        <div class="field"><label class="field-label" for="em-notes">Notes</label><textarea class="textarea" id="em-notes">${esc(m.notes || '')}</textarea></div>
      `,
      footerHtml: `<button class="btn btn-ghost" type="button" id="em-cancel">Cancel</button><button class="btn btn-primary" type="button" id="em-save">${icon('check', 14)}<span>Save correction</span></button>`,
      onMount: (el, close) => {
        const num = (sel) => {
          const raw = el.querySelector(sel)?.value.trim();
          if (raw === '' || raw === undefined) return null;
          const n = Number(raw);
          return Number.isFinite(n) ? Math.round(n) : null;
        };
        el.querySelector('#em-cancel')?.addEventListener('click', close);
        el.querySelector('#em-save')?.addEventListener('click', async () => {
          const winRaw = el.querySelector('#em-win')?.value ?? '';
          try {
            await invoke('tracking:updateMatch', {
              id: m.id,
              kills: num('#em-k'),
              deaths: num('#em-d'),
              assists: num('#em-a'),
              damage: num('#em-dmg'),
              placement: num('#em-place'),
              win: winRaw === '' ? null : winRaw === 'true',
              durationSeconds: num('#em-dur'),
              mode: el.querySelector('#em-mode')?.value.trim() || '',
              map: el.querySelector('#em-map')?.value.trim() || '',
              agent: el.querySelector('#em-agent')?.value.trim() || '',
              notes: el.querySelector('#em-notes')?.value || '',
              sessionId: el.querySelector('#em-session')?.value || null
            });
            close();
            toast('Match correction saved.', 'ok');
            if (typeof ctx.refreshShellStatus === 'function') await ctx.refreshShellStatus();
            await refreshAll();
          } catch (err) {
            toast(err.message, 'error');
          }
        });
      }
    });
  };

  const openDeleteModal = (m) => {
    openModal({
      title: 'Delete tracked match?',
      bodyHtml: `<p style="color:var(--text-secondary)">This removes the saved record of ${esc(gameName(m.game))} from ${esc(fmtDateTime(m.startedAtUtc))} (${esc(resultLabel(m))}) and its linked archived replay entry. Original replay files are never touched.</p>`,
      footerHtml: `<button class="btn btn-ghost" type="button" id="dm-cancel">Cancel</button><button class="btn btn-danger" type="button" id="dm-yes">${icon('trash', 14)}<span>Delete match</span></button>`,
      onMount: (el, close) => {
        el.querySelector('#dm-cancel')?.addEventListener('click', close);
        el.querySelector('#dm-yes')?.addEventListener('click', async () => {
          close();
          try {
            const res = await invoke('tracking:deleteMatch', { id: m.id });
            toast('Tracked match deleted.', 'ok', res?.undoId ? {
              label: 'Undo',
              onClick: async () => {
                const r = await invoke('data:restoreDeleted', { id: res.undoId });
                toast(r?.message || (r?.ok ? 'Tracked match restored.' : 'Could not restore match.'), r?.ok ? 'ok' : 'error');
                await refreshAll();
              }
            } : null);
            await refreshAll();
          } catch (err) {
            toast(err.message, 'error');
          }
        });
      }
    });
  };

  // ---------- Initial render ----------

  root.innerHTML = `
    <div class="stack-16 tracker-page">
      <div class="tracker-pane-tabs" role="tablist">
        <button class="tracker-tab ${activePane === 'games' ? 'active' : ''}" type="button" data-pane="games">${icon('settings', 13)}<span>Games &amp; setup</span></button>
        <button class="tracker-tab ${activePane === 'stats' ? 'active' : ''}" type="button" data-pane="stats">${icon('matches', 13)}<span>History &amp; stats</span></button>
      </div>
      <div id="tracker-pane-games" class="tracker-pane${activePane === 'games' ? '' : ' hidden'}"><div class="card">${icon('refresh', 16)} Loading tracking status…</div></div>
      <div id="tracker-pane-stats" class="tracker-pane${activePane === 'stats' ? '' : ' hidden'}"></div>
    </div>
  `;
  root.querySelectorAll('[data-pane]').forEach((b) => b.addEventListener('click', () => {
    activePane = b.dataset.pane;
    applyPane();
  }));

  await loadAll();
  if (disposed) return;
  // A game tile opens that game's stats. Fall back to All games if it has no tab yet.
  if (activeTab !== 'all' && !bundle?.byGame?.[activeTab]) activeTab = 'all';
  paintLive();
  paintStats();
  applyPane();

  if (options?.matchId) {
    const row = root.querySelector(`[data-match-row="${CSS.escape(String(options.matchId))}"]`);
    if (row) {
      row.classList.add('tr-highlight');
      try { row.scrollIntoView({ block: 'center' }); } catch { }
    }
  }

  // Quick-edit jump from the Dashboard opens the correction modal for this match.
  if (options?.editMatchId) {
    const matchToEdit = (bundle?.recent || []).find((x) => x.id === String(options.editMatchId));
    if (matchToEdit) openEditModal(matchToEdit);
  }

  const offStatus = on('tracking:status', (ov) => {
    if (disposed) return;
    overview = ov;
    paintLive();
  });
  const offMatch = on('tracking:match', () => scheduleRefresh());

  return () => {
    disposed = true;
    clearTimeout(renderTimer);
    clearTimeout(searchTimer);
    offStatus?.();
    offMatch?.();
  };
}
