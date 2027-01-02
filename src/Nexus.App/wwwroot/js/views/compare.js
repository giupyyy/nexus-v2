import { invoke } from '../bridge.js';
import { icon } from '../icons.js';
import { esc, emptyState, toast, fmtDateTime, fmtDuration } from '../ui.js';
import { openComparisonShareModal } from '../share.js';

const GAME_META = {
  fortnite: { name: 'Fortnite', short: 'FN', icon: 'target' },
  valorant: { name: 'Valorant', short: 'VAL', icon: 'flame' },
  cs2: { name: 'Counter-Strike 2', short: 'CS2', icon: 'zap' },
  lol: { name: 'League of Legends', short: 'LOL', icon: 'star' },
  dota2: { name: 'Dota 2', short: 'DOTA', icon: 'shield' },
  pubg: { name: 'PUBG: Battlegrounds', short: 'PUBG', icon: 'trendUp' },
  rocketleague: { name: 'Rocket League', short: 'RL', icon: 'star' },
  general: { name: 'Any game', short: 'ANY', icon: 'sessions' }
};

const METRICS = [
  { key: 'kd', label: 'K/D', hint: 'Kills ÷ deaths · higher is better' },
  { key: 'kda', label: 'K/D/A ratio', hint: '(Kills + assists) ÷ deaths · higher is better' },
  { key: 'kills', label: 'Kills / match', hint: 'Higher is better' },
  { key: 'deaths', label: 'Deaths / match', hint: 'Lower is better' },
  { key: 'assists', label: 'Assists / match', hint: 'Higher is better' },
  { key: 'damage', label: 'Damage / match', hint: 'Higher is better' },
  { key: 'score', label: 'Score / match', hint: 'Higher is better' },
  { key: 'winRate', label: 'Win rate', hint: 'Higher is better' },
  { key: 'placement', label: 'Avg placement', hint: 'Lower is better' }
];

const isNum = (v) => v !== null && v !== undefined && Number.isFinite(Number(v));
const fmtInt = (v) => (isNum(v) ? Math.round(Number(v)).toLocaleString('en-US') : '—');
const gameLabel = (id) => GAME_META[id]?.name || (id ? String(id).replace(/^\w/, (c) => c.toUpperCase()) : '—');

function fmtMetric(key, v) {
  if (!isNum(v)) return 'N/A';
  switch (key) {
    case 'kd': return Number(v).toFixed(2);
    case 'kda': return Number(v).toFixed(2);
    case 'kills': return Number(v).toFixed(1);
    case 'deaths': return Number(v).toFixed(1);
    case 'assists': return Number(v).toFixed(1);
    case 'damage': return Math.round(Number(v)).toLocaleString('en-US');
    case 'score': return Math.round(Number(v)).toLocaleString('en-US');
    case 'placement': return `#${Number(v).toFixed(1)}`;
    case 'winRate': return `${Number(v).toFixed(1)}%`;
    default: return String(v);
  }
}

function fmtDelta(key, delta) {
  if (delta === null || delta === undefined) return 'N/A';
  const n = Number(delta);
  const sign = n > 0 ? '+' : n < 0 ? '−' : '±';
  const abs = Math.abs(n);
  if (key === 'winRate') return `${sign}${abs.toFixed(1)} pts`;
  if (key === 'damage' || key === 'score') return `${sign}${Math.round(abs).toLocaleString('en-US')}`;
  if (key === 'kills' || key === 'deaths' || key === 'assists' || key === 'placement') return `${sign}${abs.toFixed(1)}`;
  return `${sign}${abs.toFixed(2)}`;
}

function fmtExtra(unit, v) {
  if (!isNum(v)) return 'N/A';
  const n = Number(v);
  switch (unit) {
    case 'int': return Math.round(n).toLocaleString('en-US');
    case 'num2': return n.toFixed(2);
    case 'pct': return `${n.toFixed(1)}%`;
    case 'm1': return `${n.toFixed(1)} m`;
    case 'meters': return `${Math.round(n).toLocaleString('en-US')} m`;
    case 'duration': return fmtDuration(n);
    case 'num1':
    default: return n.toFixed(1);
  }
}

function fmtExtraDelta(unit, delta) {
  if (delta === null || delta === undefined) return 'N/A';
  const n = Number(delta);
  const sign = n > 0 ? '+' : n < 0 ? '−' : '±';
  const abs = Math.abs(n);
  switch (unit) {
    case 'int': return `${sign}${Math.round(abs).toLocaleString('en-US')}`;
    case 'num2': return `${sign}${abs.toFixed(2)}`;
    case 'pct': return `${sign}${abs.toFixed(1)} pts`;
    case 'm1': return `${sign}${abs.toFixed(1)} m`;
    case 'meters': return `${sign}${Math.round(abs).toLocaleString('en-US')} m`;
    case 'duration': return `${sign}${fmtDuration(abs)}`;
    case 'num1':
    default: return `${sign}${abs.toFixed(1)}`;
  }
}

function fmtShortDate(iso) {
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return '';
  return d.toLocaleDateString(undefined, { month: 'short', day: 'numeric' });
}

function recordLabel(stats) {
  const s = stats || {};
  return Number(s.decided) > 0 ? `${s.wins}W–${s.losses}L` : '—';
}

function matchResult(m) {
  if (isNum(m.placement)) {
    const p = Math.round(Number(m.placement));
    return { text: `#${p}`, cls: p === 1 ? 'w' : '' };
  }
  if (m.win === true) return { text: 'Win', cls: 'w' };
  if (m.win === false) return { text: 'Loss', cls: 'l' };
  return { text: '—', cls: '' };
}

function kdaLine(m) {
  const k = isNum(m.kills) ? Math.round(Number(m.kills)) : null;
  const d = isNum(m.deaths) ? Math.round(Number(m.deaths)) : null;
  const a = isNum(m.assists) ? Math.round(Number(m.assists)) : null;
  if (k === null && d === null && a === null) return '—';
  if (k !== null && d !== null && a !== null) return `${k} / ${d} / ${a}`;
  return [k !== null ? `${k} K` : '', d !== null ? `${d} D` : '', a !== null ? `${a} A` : ''].filter(Boolean).join(' · ');
}

export async function renderCompare(root, ctx) {
  let overview = null;
  let result = null;
  let game = '';
  let mode = 'sessions'; // sessions | matches
  let sessionA = '';
  let sessionB = '';
  let matchA = '';
  let matchB = '';
  let busy = false;
  let queued = false;
  let disposed = false;

  try {
    overview = await invoke('compare:overview');
  } catch (err) {
    root.innerHTML = `<div class="notice-bar warn">${icon('info', 16)}<span>${esc(err.message)}</span></div>`;
    return;
  }

  const sessions = (overview?.sessions || []).filter((s) => s.trackedCount > 0);
  const matches = overview?.matches || [];
  const sessionsOf = (g) => sessions.filter((s) => (s.game || 'general') === g);
  const matchesOf = (g) => matches.filter((m) => m.game === g);
  // Every comparison is for one game only. Each mode offers only games that can be compared.
  const gamesForMode = (m) => {
    if (m === 'sessions') {
      return [...new Set(sessions.map((s) => s.game || 'general'))].filter((g) => sessionsOf(g).length >= 2);
    }
    return [...new Set(matches.map((x) => x.game).filter(Boolean))].filter((g) => matchesOf(g).length >= 2);
  };
  const modeAvailable = (m) => gamesForMode(m).length > 0;
  if (modeAvailable('sessions')) mode = 'sessions';
  else mode = 'matches';
  game = gamesForMode(mode)[0] || '';

  const matchName = (m) => `${fmtDateTime(m.startedAtUtc)} · ${m.label}`;
  const sessionById = (id) => sessions.find((s) => s.id === id);
  const matchById = (id) => matches.find((m) => m.id === id);

  const ensureSelection = () => {
    const games = gamesForMode(mode);
    if (!games.includes(game)) game = games[0] || '';
    if (mode === 'sessions') {
      const list = sessionsOf(game);
      if (!list.some((s) => s.id === sessionA)) sessionA = list[0]?.id || '';
      if (!list.some((s) => s.id === sessionB) || sessionB === sessionA) {
        sessionB = list.find((s) => s.id !== sessionA)?.id || '';
      }
    } else if (mode === 'matches') {
      const list = matchesOf(game);
      if (!list.some((m) => m.id === matchA)) matchA = list[0]?.id || '';
      if (!list.some((m) => m.id === matchB) || matchB === matchA) {
        matchB = list.find((m) => m.id !== matchA)?.id || '';
      }
    }
  };
  ensureSelection();

  const buildPayloads = () => {
    if (!game) return null;
    if (mode === 'sessions') {
      if (!sessionA || !sessionB || sessionA === sessionB) return null;
      return {
        a: { type: 'session', sessionId: sessionA, preset: '30d' },
        b: { type: 'session', sessionId: sessionB, preset: '30d' }
      };
    }
    if (!matchA || !matchB || matchA === matchB) return null;
    return {
      a: { type: 'match', matchId: matchA, preset: '30d' },
      b: { type: 'match', matchId: matchB, preset: '30d' }
    };
  };

  const runCompare = async () => {
    // Changing the game, mode or picker while a comparison is still loading must not drop the new choice.
    if (busy) { queued = true; return; }
    const payloads = buildPayloads();
    if (!payloads) {
      result = null;
      if (!disposed) paintResults();
      return;
    }
    busy = true;
    try {
      result = await invoke('compare:run', { a: payloads.a, b: payloads.b, game });
    } catch (err) {
      toast(err.message, 'error');
    } finally {
      busy = false;
    }
    if (disposed) return;
    if (queued) {
      queued = false;
      await runCompare();
      return;
    }
    paintResults();
  };

  const sessionInfoHtml = (which) => {
    const s = sessionById(which === 'a' ? sessionA : sessionB);
    if (!s) return '<div class="cmp-pick-info"><span class="cmp-pick-empty">Pick a session</span></div>';
    const st = s.stats || {};
    return `
      <div class="cmp-pick-info">
        <span>${esc(fmtDateTime(s.startedAtUtc))}</span>
        <span class="cmp-pick-chip">${esc(recordLabel(st))}</span>
        <span class="cmp-pick-chip">K/D <strong>${esc(fmtMetric('kd', st.kd))}</strong></span>
        <span class="cmp-pick-chip">K/D/A <strong>${esc(fmtMetric('kda', st.kda))}</strong></span>
      </div>`;
  };

  const matchInfoHtml = (which) => {
    const m = matchById(which === 'a' ? matchA : matchB);
    if (!m) return '<div class="cmp-pick-info"><span class="cmp-pick-empty">Pick a match</span></div>';
    return `
      <div class="cmp-pick-info">
        <span>${esc(fmtDateTime(m.startedAtUtc))}</span>
        ${m.sessionName
          ? `<span class="cmp-pick-chip" title="${esc(m.sessionName)}">${esc(m.sessionName)}</span>`
          : `<span class="cmp-pick-chip">${esc(gameLabel(m.game))}</span>`}
      </div>`;
  };

  const pickerHtml = (which) => {
    const isA = which === 'a';
    const sideLabel = isA ? 'A' : 'B';
    const title = mode === 'sessions' ? `Session ${sideLabel}` : `Match ${sideLabel}`;
    const list = mode === 'sessions' ? sessionsOf(game) : matchesOf(game);
    const role = mode === 'sessions' ? 'session' : 'match';
    let body;
    if (list.length === 0) {
      body = `<div class="cmp-pick-info"><span class="cmp-pick-empty">No ${role}s for this game.</span></div>`;
    } else if (mode === 'sessions') {
      const val = isA ? sessionA : sessionB;
      const other = isA ? sessionB : sessionA;
      body = `
        <select class="select cmp-select" data-side="${which}" data-role="session" aria-label="Session ${sideLabel}">
          ${list.map((s) => `<option value="${esc(s.id)}" ${s.id === val ? 'selected' : ''} ${s.id === other ? 'disabled' : ''}>${esc(s.name)} · ${s.trackedCount} match${s.trackedCount === 1 ? '' : 'es'}</option>`).join('')}
        </select>
        ${sessionInfoHtml(which)}`;
    } else {
      const val = isA ? matchA : matchB;
      const other = isA ? matchB : matchA;
      body = `
        <select class="select cmp-select" data-side="${which}" data-role="match" aria-label="Match ${sideLabel}">
          ${list.map((m) => `<option value="${esc(m.id)}" ${m.id === val ? 'selected' : ''} ${m.id === other ? 'disabled' : ''}>${esc(matchName(m))}</option>`).join('')}
        </select>
        ${matchInfoHtml(which)}`;
    }
    return `
      <div class="cmp-pick ${which}" data-pick="${which}">
        <div class="cmp-pick-head">
          <span class="cmp-tag ${which}">${sideLabel}</span>
          <span class="cmp-pick-title">${title}</span>
        </div>
        ${body}
      </div>`;
  };

  const controlsHtml = () => {
    const games = gamesForMode(mode);
    const meta = GAME_META[game] || { icon: 'target' };
    const gameField = games.length > 1
      ? `<label class="cmp-game-field" for="cmp-game-select">
           <span class="eyebrow">Game</span>
           <select class="select cmp-game-select" id="cmp-game-select" aria-label="Game">
             ${games.map((g) => `<option value="${esc(g)}" ${g === game ? 'selected' : ''}>${esc(gameLabel(g))}</option>`).join('')}
           </select>
         </label>`
      : `<div class="cmp-game-field"><span class="eyebrow">Game</span><span class="cmp-game-pill">${icon(meta.icon, 12)}<span>${esc(gameLabel(game))}</span></span></div>`;
    return `
      <section class="card cmp-controls">
        <div class="cmp-topline">
          <div class="segmented cmp-seg cmp-mode-seg">
            <button type="button" data-mode="sessions" class="${mode === 'sessions' ? 'active' : ''}" ${gamesForMode('sessions').length === 0 ? 'disabled' : ''}>Two sessions</button>
            <button type="button" data-mode="matches" class="${mode === 'matches' ? 'active' : ''}" ${gamesForMode('matches').length === 0 ? 'disabled' : ''}>Two matches</button>
          </div>
          <div class="cmp-tools">
            ${gameField}
          </div>
        </div>
        <div class="cmp-pickers">
          ${pickerHtml('a')}
          <button class="icon-btn cmp-swap" type="button" id="cmp-swap" title="Swap sides" aria-label="Swap sides">${icon('compare', 16)}</button>
          ${pickerHtml('b')}
        </div>
      </section>`;
  };

  const metricRowHtml = (m, d) => {
    const aTxt = fmtMetric(m.key, d.a);
    const bTxt = fmtMetric(m.key, d.b);
    const verdict = d.better === 'a' ? 'a' : d.better === 'b' ? 'b' : d.better === 'even' ? 'even' : 'na';
    const verdictText = verdict === 'a' ? 'A better' : verdict === 'b' ? 'B better' : verdict === 'even' ? 'Even' : 'N/A';
    const arrow = verdict === 'a' || verdict === 'b' ? icon('trendUp', 12) : '';
    return `
      <div class="cmp-row verdict-${verdict}">
        <div class="cmp-metric">
          <span class="cmp-metric-label">${esc(m.label)}</span>
          <span class="cmp-metric-hint">${esc(m.hint)}</span>
        </div>
        <div class="cmp-val a ${aTxt === 'N/A' ? 'na' : ''}">${esc(aTxt)}</div>
        <div class="cmp-delta">
          <span class="cmp-delta-num">${esc(fmtDelta(m.key, d.delta))}</span>
          <span class="cmp-verdict ${verdict}">${verdict === 'na' ? '' : arrow}<span>${esc(verdictText)}</span></span>
        </div>
        <div class="cmp-val b ${bTxt === 'N/A' ? 'na' : ''}">${esc(bTxt)}</div>
      </div>`;
  };

  const extraRowHtml = (d) => {
    const aTxt = fmtExtra(d.unit, d.a);
    const bTxt = fmtExtra(d.unit, d.b);
    const verdict = d.better === 'a' ? 'a' : d.better === 'b' ? 'b' : d.better === 'even' ? 'even' : 'na';
    const verdictText = verdict === 'a' ? 'A better' : verdict === 'b' ? 'B better' : verdict === 'even' ? 'Even' : 'N/A';
    const arrow = verdict === 'a' || verdict === 'b' ? icon('trendUp', 12) : '';
    return `
      <div class="cmp-row verdict-${verdict}">
        <div class="cmp-metric">
          <span class="cmp-metric-label">${esc(d.label)}</span>
          <span class="cmp-metric-hint">${esc(d.hint)}</span>
        </div>
        <div class="cmp-val a ${aTxt === 'N/A' ? 'na' : ''}">${esc(aTxt)}</div>
        <div class="cmp-delta">
          <span class="cmp-delta-num">${esc(fmtExtraDelta(d.unit, d.delta))}</span>
          <span class="cmp-verdict ${verdict}">${verdict === 'na' ? '' : arrow}<span>${esc(verdictText)}</span></span>
        </div>
        <div class="cmp-val b ${bTxt === 'N/A' ? 'na' : ''}">${esc(bTxt)}</div>
      </div>`;
  };

  const coreMetric = (gameId, m) => (gameId === 'rocketleague' && m.key === 'kills'
    ? { ...m, label: 'Goals / match', hint: 'Goals scored per match · higher is better' }
    : m);

  const overallAvailable = (key) => isNum(result?.overallA?.[key]) || isNum(result?.overallB?.[key]);

  const sessionMeta = (side) => {
    if (mode === 'sessions') {
      const s = sessionById(side === 'a' ? sessionA : sessionB);
      if (s) return [fmtDateTime(s.startedAtUtc), gameLabel(s.game)].filter(Boolean).join(' · ');
    }
    if (mode === 'matches') {
      const m = matchById(side === 'a' ? matchA : matchB);
      if (m) return [fmtDateTime(m.startedAtUtc), gameLabel(m.game)].filter(Boolean).join(' · ');
    }
    return gameLabel(game);
  };

  const sideCardHtml = (which, letter, label, m, meta) => {
    const tiles = [];
    if (overallAvailable('kd')) tiles.push(['K/D', fmtMetric('kd', m.kd)]);
    if (overallAvailable('kda')) tiles.push(['K/D/A ratio', fmtMetric('kda', m.kda)]);
    if (overallAvailable('winRate')) tiles.push(['Win rate', fmtMetric('winRate', m.winRate)]);
    if (isNum(m.wins) && isNum(m.losses) && Number(m.decided) > 0) tiles.push(['Record', `${m.wins}W–${m.losses}L`]);
    if (overallAvailable('kills')) tiles.push(['Kills / match', fmtMetric('kills', m.kills)]);
    if (overallAvailable('deaths')) tiles.push(['Deaths / match', fmtMetric('deaths', m.deaths)]);
    if (overallAvailable('assists')) tiles.push(['Assists / match', fmtMetric('assists', m.assists)]);
    if (overallAvailable('damage')) tiles.push(['Damage / match', fmtMetric('damage', m.damage)]);
    if (overallAvailable('score')) tiles.push(['Score / match', fmtMetric('score', m.score)]);
    if (overallAvailable('placement')) tiles.push(['Avg placement', fmtMetric('placement', m.placement)]);
    return `
      <div class="cmp-side-card ${which}">
        <div class="cmp-side-head">
          <span class="cmp-tag ${which}">${letter}</span>
          <div class="cmp-side-id">
            <div class="cmp-side-name" title="${esc(label)}">${esc(label)}</div>
            <div class="cmp-side-meta">${esc(meta)}</div>
          </div>
        </div>
        <div class="cmp-side-grid">
          ${tiles.map(([k, v]) => `<div class="cmp-side-stat"><span>${esc(k)}</span><strong class="${v === 'N/A' ? 'na' : ''}">${esc(v)}</strong></div>`).join('')}
        </div>
      </div>`;
  };

  const totalsHtml = (g) => {
    const box = (which, letter, m) => {
      const chips = [];
      if (Number(m.decided) > 0) chips.push(`Record <strong>${m.wins}W–${m.losses}L</strong>`);
      if (isNum(m.totalKills)) chips.push(`Kills <strong>${fmtInt(m.totalKills)}</strong>`);
      if (isNum(m.totalDeaths)) chips.push(`Deaths <strong>${fmtInt(m.totalDeaths)}</strong>`);
      if (isNum(m.totalAssists)) chips.push(`Assists <strong>${fmtInt(m.totalAssists)}</strong>`);
      if (isNum(m.totalDamage)) chips.push(`Damage <strong>${fmtInt(m.totalDamage)}</strong>`);
      if (isNum(m.totalScore)) chips.push(`Score <strong>${fmtInt(m.totalScore)}</strong>`);
      if (isNum(m.durationSeconds)) chips.push(`Avg match <strong>${esc(fmtDuration(m.durationSeconds))}</strong>`);
      const streak = which === 'a' ? g.streakA : g.streakB;
      if (streak?.currentLength) chips.push(`Streak <strong>${esc(`${streak.currentType}${streak.currentLength}`)}</strong>`);
      if (chips.length === 0 && !m.bestMatchLabel) return '';
      return `
        <div class="cmp-total-box ${which}">
          <div class="cmp-block-title"><span class="cmp-tag ${which}">${letter}</span> Totals · ${esc(which === 'a' ? result.labelA : result.labelB)}</div>
          ${chips.length ? `<div class="cmp-total-chips">${chips.map((c) => `<span class="cmp-total-chip">${c}</span>`).join('')}</div>` : ''}
          ${m.bestMatchLabel ? `<div class="cmp-best-match"><span class="eyebrow">Best match</span><span>${esc(m.bestMatchLabel)}</span></div>` : ''}
        </div>`;
    };
    const a = box('a', 'A', g.a || {});
    const b = box('b', 'B', g.b || {});
    if (!a && !b) return '';
    return `<div class="cmp-totals">${a}${b}</div>`;
  };

  const matchLogsHtml = (g) => {
    const col = (which, letter, label, list) => {
      if (!list || list.length === 0) {
        return `
          <div class="cmp-matchlog ${which}">
            <div class="cmp-block-title"><span class="cmp-tag ${which}">${letter}</span> ${esc(label)} · 0 matches</div>
            <div class="cmp-hint">No matches on this side for this game.</div>
          </div>`;
      }
      const ordered = [...list].reverse();
      return `
        <div class="cmp-matchlog ${which}">
          <div class="cmp-block-title"><span class="cmp-tag ${which}">${letter}</span> ${esc(label)} · ${list.length} match${list.length === 1 ? '' : 'es'}</div>
          <div class="cmp-ml-rows">
            ${ordered.map((m) => {
              const r = matchResult(m);
              const titleParts = [m.map, m.agent].filter(Boolean);
              const title = titleParts.length ? titleParts.join(' · ') : (m.label || 'Match');
              const extra = [
                isNum(m.damage) ? `${fmtInt(m.damage)} dmg` : '',
                isNum(m.score) ? `${fmtInt(m.score)} score` : '',
                fmtShortDate(m.startedAtUtc)
              ].filter(Boolean).join(' · ');
              return `
                <div class="cmp-matchlog-row" data-match-id="${esc(m.id)}">
                  <span class="cmp-ml-res ${r.cls}">${esc(r.text)}</span>
                  <div class="cmp-ml-main">
                    <div class="cmp-ml-title" title="${esc(title)}">${esc(title)}</div>
                    <div class="cmp-ml-sub">${esc(extra || '—')}</div>
                  </div>
                  <span class="cmp-ml-kda mono" title="Kills / deaths / assists">${esc(kdaLine(m))}</span>
                </div>`;
            }).join('')}
          </div>
        </div>`;
    };
    const a = col('a', 'A', result.labelA || 'A', g.matchesA || []);
    const b = col('b', 'B', result.labelB || 'B', g.matchesB || []);
    return `<div class="cmp-matchlogs">${a}${b}</div>`;
  };

  const breakdownHtml = (g) => {
    const rows = g.breakdown || [];
    if (rows.length === 0) return '';
    const sideCells = (r, side) => {
      const m = r[side] || {};
      const rec = Number(m.decided) > 0 ? `${m.wins}–${m.losses}` : '—';
      return `
        <td class="mono">${r[side]?.matches ?? 0}</td>
        <td class="mono">${esc(rec)}</td>
        <td class="mono ${!isNum(m.winRate) ? 'muted' : ''}">${esc(fmtMetric('winRate', m.winRate))}</td>
        <td class="mono">${esc(fmtMetric('kd', m.kd))}</td>
        <td class="mono">${esc(fmtMetric('kills', m.kills))}</td>
        <td class="mono">${esc(fmtMetric('deaths', m.deaths))}</td>
        <td class="mono">${esc(fmtMetric('assists', m.assists))}</td>`;
    };
    return `
      <div class="cmp-breakdown">
        <div class="cmp-block-title">Map &amp; agent breakdown</div>
        <div class="table-wrap">
          <table class="data-table cmp-bd-table">
            <thead>
              <tr>
                <th>Map / Agent</th>
                <th>A games</th><th>A W–L</th><th>A win %</th><th>A K/D</th><th>A kills</th><th>A deaths</th><th>A assists</th>
                <th>B games</th><th>B W–L</th><th>B win %</th><th>B K/D</th><th>B kills</th><th>B deaths</th><th>B assists</th>
              </tr>
            </thead>
            <tbody>
              ${rows.map((r) => `
                <tr>
                  <td><span class="cmp-bd-dim">${r.dimension === 'map' ? 'Map' : 'Agent'}</span>${esc(r.name)}</td>
                  ${sideCells(r, 'a')}
                  ${sideCells(r, 'b')}
                </tr>`).join('')}
            </tbody>
          </table>
        </div>
      </div>`;
  };

  const gameHtml = (g) => {
    const meta = GAME_META[g.game] || { name: g.game, icon: 'target' };
    const deltas = g.deltas || [];
    const extras = (g.extras || []).filter((d) => isNum(d.a) || isNum(d.b));
    const byKey = Object.fromEntries(deltas.map((d) => [d.key, d]));
    const aWins = deltas.filter((d) => d.better === 'a').length + extras.filter((d) => d.better === 'a').length;
    const bWins = deltas.filter((d) => d.better === 'b').length + extras.filter((d) => d.better === 'b').length;
    const visible = METRICS.filter((m) => {
      const d = byKey[m.key];
      return d && (isNum(d.a) || isNum(d.b));
    });
    const rows = visible.map((m) => metricRowHtml(coreMetric(g.game, m), byKey[m.key])).join('')
      + extras.map((d) => extraRowHtml(d)).join('');
    return `
      <section class="card cmp-game" data-game-card="${esc(g.game)}">
        <div class="cmp-game-head">
          <div class="row" style="gap:10px;min-width:0">
            <span class="tracker-glyph">${icon(meta.icon, 18)}</span>
            <div style="min-width:0">
              <div class="cmp-game-name">${esc(meta.name)}</div>
              <div class="cmp-game-sub">${g.a.matches} match${g.a.matches === 1 ? '' : 'es'} in A · ${g.b.matches} match${g.b.matches === 1 ? '' : 'es'} in B</div>
            </div>
          </div>
          <div class="cmp-tally">
            <span class="cmp-tally-pill a">A ${aWins}</span>
            <span class="cmp-tally-pill b">B ${bWins}</span>
          </div>
        </div>
        ${rows
          ? `<div class="cmp-table">
              <div class="cmp-row cmp-row-head">
                <div class="cmp-metric">Stat</div>
                <div class="cmp-val a">A</div>
                <div class="cmp-delta">Difference</div>
                <div class="cmp-val b">B</div>
              </div>
              ${rows}
            </div>`
          : `<div class="cmp-hint">No detailed stats recorded for this game yet.</div>`}
        ${totalsHtml(g)}
        ${matchLogsHtml(g)}
        ${breakdownHtml(g)}
      </section>`;
  };

  const resultsHtml = () => {
    if (!result) {
      const hasPair = mode === 'sessions'
        ? (sessionA && sessionB && sessionA !== sessionB)
        : (matchA && matchB && matchA !== matchB);
      const hint = !hasPair
        ? (mode === 'sessions' ? 'Pick two sessions from the same game.' : 'Pick two matches from the same game.')
        : '';
      return `<div class="card"><div class="tracker-empty">${icon('compare', 18)}<div class="tracker-empty-title">${esc(hint || 'Comparing…')}</div></div></div>`;
    }
    const games = result.games || [];
    if (games.length === 0) {
      return `<div class="card">${emptyState({
        iconName: 'compare',
        title: 'No saved matches in these two selections',
        desc: 'Pick other sessions or matches for this game.',
        actionHtml: `<button class="btn btn-sm btn-primary" id="cmp-empty-tracker" type="button">${icon('radar', 14)}<span>Open Auto Tracking</span></button>`
      })}</div>`;
    }
    let aLead = 0, bLead = 0, even = 0, na = 0;
    for (const g of games) for (const d of [...(g.deltas || []), ...(g.extras || [])]) {
      if (d.better === 'a') aLead++;
      else if (d.better === 'b') bLead++;
      else if (d.better === 'even') even++;
      else na++;
    }
    const leader = aLead > bLead ? 'a' : bLead > aLead ? 'b' : 'even';
    const headline = leader === 'a' ? 'Side A has the better numbers' : leader === 'b' ? 'Side B has the better numbers' : 'Both sides are close';
    return `
      <section class="card cmp-summary">
        <div class="cmp-summary-top">
          <div class="cmp-summary-main">
            <span class="cmp-summary-tag ${leader}">${leader === 'even' ? 'EVEN' : `${leader.toUpperCase()} AHEAD`}</span>
            <div class="cmp-summary-title">${esc(headline)}</div>
            <div class="cmp-summary-sides">
              <span class="cmp-side-label a"><i class="dot a"></i><strong>A</strong> ${esc(result.labelA || 'A')}${result.aAvailable ? '' : ' (not available)'}</span>
              <span class="cmp-side-label b"><i class="dot b"></i><strong>B</strong> ${esc(result.labelB || 'B')}${result.bAvailable ? '' : ' (not available)'}</span>
            </div>
          </div>
          <div class="cmp-score">
            <div class="cmp-score-item a" title="Stats where side A is better"><strong>${aLead}</strong><span>A better</span></div>
            <div class="cmp-score-item b" title="Stats where side B is better"><strong>${bLead}</strong><span>B better</span></div>
            <div class="cmp-score-item"><strong>${even}</strong><span>Even</span></div>
            ${na > 0 ? `<div class="cmp-score-item muted" title="Stats without data on both sides"><strong>${na}</strong><span>N/A</span></div>` : ''}
          </div>
        </div>
        <div class="cmp-versus">
          ${sideCardHtml('a', 'A', result.labelA || 'A', result.overallA || {}, sessionMeta('a'))}
          <div class="cmp-versus-vs">VS</div>
          ${sideCardHtml('b', 'B', result.labelB || 'B', result.overallB || {}, sessionMeta('b'))}
        </div>
        <div class="cmp-summary-foot">
          <div class="cmp-hint"></div>
          <button class="btn btn-sm" id="cmp-share-btn" type="button">${icon('share', 14)}<span>Share Image</span></button>
        </div>
      </section>
      ${games.map((g) => gameHtml(g)).join('')}`;
  };

  const paintResults = () => {
    const holder = root.querySelector('#cmp-results');
    if (!holder) return;
    holder.innerHTML = resultsHtml();
    holder.querySelector('#cmp-empty-tracker')?.addEventListener('click', () => ctx.navigate('tracker'));
    holder.querySelector('#cmp-share-btn')?.addEventListener('click', async () => {
      if (!result) return;
      try {
        const profile = await invoke('profile:get').catch(() => null);
        openComparisonShareModal({ profile, result });
      } catch (err) { toast(err.message, 'error'); }
    });
  };

  root.innerHTML = `
    <div class="stack-16 compare-page">
      <div id="cmp-controls"></div>
      <div id="cmp-results" class="stack-16"></div>
    </div>`;

  const paintControls = () => {
    const holder = root.querySelector('#cmp-controls');
    if (!holder) return;
    holder.innerHTML = controlsHtml();
    holder.querySelectorAll('[data-mode]').forEach((btn) => {
      btn.addEventListener('click', () => {
        if (btn.disabled) return;
        mode = btn.dataset.mode;
        ensureSelection();
        paintControls();
        runCompare();
      });
    });
    holder.querySelectorAll('select[data-side]').forEach((sel) => {
      sel.addEventListener('change', () => {
        const which = sel.dataset.side;
        if (sel.dataset.role === 'session') { if (which === 'a') sessionA = sel.value; else sessionB = sel.value; }
        else { if (which === 'a') matchA = sel.value; else matchB = sel.value; }
        ensureSelection();
        paintControls();
        runCompare();
      });
    });
    holder.querySelector('#cmp-game-select')?.addEventListener('change', (e) => {
      game = e.target.value;
      ensureSelection();
      paintControls();
      runCompare();
    });
    holder.querySelector('#cmp-swap')?.addEventListener('click', () => {
      if (mode === 'sessions') { const t = sessionA; sessionA = sessionB; sessionB = t; }
      else { const t = matchA; matchA = matchB; matchB = t; }
      ensureSelection();
      paintControls();
      runCompare();
    });
  };

  if ((overview?.totalTracked || 0) === 0) {
    root.innerHTML = `
      <div class="compare-page">
        <div class="card">
          ${emptyState({
            iconName: 'compare',
            title: 'Nothing to compare yet',
            desc: 'NEXUS saves a record for every finished match and every archived replay. Play a tracked game or import replays, then compare two sessions or two matches here with K/D, K/D/A, kills, deaths, assists, damage, score, placement, win rate and match lists.',
            actionHtml: `<div class="row-wrap" style="justify-content:center">
              <button class="btn btn-primary btn-sm" id="cmp-go-tracker" type="button">${icon('radar', 14)}<span>Open Auto Tracking</span></button>
              <button class="btn btn-sm" id="cmp-go-sessions" type="button">${icon('sessions', 14)}<span>Open Sessions</span></button>
            </div>`
          })}
        </div>
      </div>`;
    root.querySelector('#cmp-go-tracker')?.addEventListener('click', () => ctx.navigate('tracker'));
    root.querySelector('#cmp-go-sessions')?.addEventListener('click', () => ctx.navigate('sessions'));
    return;
  }

  paintControls();
  await runCompare();

  window.addEventListener('resize', paintResults);
  return () => {
    disposed = true;
    window.removeEventListener('resize', paintResults);
  };
}
