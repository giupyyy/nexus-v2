import { invoke } from '../bridge.js';
import { icon } from '../icons.js';
import { esc, emptyState, toast } from '../ui.js';
import { drawLineChart } from '../charts.js';

const GAME_META = {
  fortnite: { name: 'Fortnite', short: 'FN', icon: 'target' },
  valorant: { name: 'Valorant', short: 'VAL', icon: 'flame' },
  cs2: { name: 'Counter-Strike 2', short: 'CS2', icon: 'zap' },
  lol: { name: 'League of Legends', short: 'LOL', icon: 'star' },
  dota2: { name: 'Dota 2', short: 'DOTA', icon: 'shield' },
  pubg: { name: 'PUBG: Battlegrounds', short: 'PUBG', icon: 'trendUp' }
};

const METRICS = [
  { key: 'kd', label: 'K/D', better: 'Higher is better' },
  { key: 'kills', label: 'Kills', better: 'Higher is better' },
  { key: 'deaths', label: 'Deaths', better: 'Lower is better' },
  { key: 'damage', label: 'Damage', better: 'Higher is better' },
  { key: 'placement', label: 'Placement', better: 'Lower is better' },
  { key: 'winRate', label: 'Win rate', better: 'Higher is better' }
];

const PERIODS = [
  ['7d', 'Last 7 days'],
  ['30d', 'Last 30 days'],
  ['90d', 'Last 90 days'],
  ['all', 'All time'],
  ['prev', 'Previous period']
];

function fmtMetric(key, v) {
  if (v === null || v === undefined || !Number.isFinite(Number(v))) return 'N/A';
  switch (key) {
    case 'kd': return Number(v).toFixed(2);
    case 'kills': return Number(v).toFixed(1);
    case 'deaths': return Number(v).toFixed(1);
    case 'damage': return Math.round(Number(v)).toLocaleString('en-US');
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
  if (key === 'damage') return `${sign}${Math.round(abs).toLocaleString('en-US')}`;
  if (key === 'kills' || key === 'deaths' || key === 'placement') return `${sign}${abs.toFixed(1)}`;
  return `${sign}${abs.toFixed(2)}`;
}

export async function renderCompare(root, ctx) {
  let overview = null;
  let result = null;
  let game = 'all';
  let sideA = { type: 'period', sessionId: '', preset: '30d' };
  let sideB = { type: 'period', sessionId: '', preset: 'prev' };
  let busy = false;
  let disposed = false;

  try {
    overview = await invoke('compare:overview');
  } catch (err) {
    root.innerHTML = `<div class="notice-bar warn">${icon('info', 16)}<span>${esc(err.message)}</span></div>`;
    return;
  }

  const sessions = (overview?.sessions || []).filter((s) => s.trackedCount > 0);
  if (sessions.length >= 2) {
    sideA = { type: 'session', sessionId: sessions[0].id, preset: '30d' };
    sideB = { type: 'session', sessionId: sessions[1].id, preset: '30d' };
  } else if (sessions.length === 1) {
    sideA = { type: 'session', sessionId: sessions[0].id, preset: '30d' };
    sideB = { type: 'period', sessionId: '', preset: '30d' };
  }

  const presetLabel = (p) => (PERIODS.find(([k]) => k === p) || [null, 'Previous period'])[1];

  const sidePayload = (side, isB) => {
    if (side.type === 'session') return { type: 'session', sessionId: side.sessionId, preset: '30d', label: sessions.find((s) => s.id === side.sessionId)?.name || 'Session' };
    let preset = side.preset;
    if (isB && preset === 'prev') {
      const valid = sideA.type === 'period' && ['7d', '30d', '90d'].includes(sideA.preset);
      if (!valid) preset = '30d';
    }
    return { type: 'period', preset };
  };

  const runCompare = async () => {
    if (busy) return;
    busy = true;
    try {
      if (sideA.type === 'session' && !sideA.sessionId) sideA.sessionId = sessions[0]?.id || '';
      if (sideB.type === 'session' && !sideB.sessionId) sideB.sessionId = sessions[1]?.id || sessions[0]?.id || '';
      const a = sidePayload(sideA, false);
      const b = sidePayload(sideB, true);
      result = await invoke('compare:run', { a, b, game: game === 'all' ? null : game });
    } catch (err) {
      toast(err.message, 'error');
    } finally {
      busy = false;
    }
    if (!disposed) paintResults();
  };

  const sidePickerHtml = (side, which) => {
    const isA = which === 'a';
    const other = isA ? sideB : sideA;
    const prevAllowed = isA || (other.type === 'period' && ['7d', '30d', '90d'].includes(other.preset));
    return `
      <div class="cmp-pick" data-pick="${which}">
        <div class="cmp-pick-head">
          <span class="cmp-tag ${which}">${which.toUpperCase()}</span>
          <div class="segmented cmp-seg">
            <button type="button" data-side="${which}" data-type="session" class="${side.type === 'session' ? 'active' : ''}" ${sessions.length === 0 ? 'disabled' : ''}>Session</button>
            <button type="button" data-side="${which}" data-type="period" class="${side.type === 'period' ? 'active' : ''}">Time period</button>
          </div>
        </div>
        ${side.type === 'session'
          ? `<select class="select cmp-select" data-side="${which}" data-role="session">
              ${sessions.map((s) => `<option value="${esc(s.id)}" ${s.id === side.sessionId ? 'selected' : ''}>${esc(s.name)} · ${s.trackedCount} match${s.trackedCount === 1 ? '' : 'es'}</option>`).join('')}
            </select>`
          : `<select class="select cmp-select" data-side="${which}" data-role="period">
              ${PERIODS.map(([k, label]) => `<option value="${k}" ${side.preset === k ? 'selected' : ''} ${k === 'prev' && !prevAllowed ? 'disabled' : ''}>${esc(label)}${k === 'prev' && !prevAllowed ? ' (pick a period for A first)' : ''}</option>`).join('')}
            </select>`}
      </div>`;
  };

  const controlsHtml = () => `
    <section class="card cmp-controls">
      <div class="cmp-pickers">
        ${sidePickerHtml(sideA, 'a')}
        <button class="icon-btn cmp-swap" type="button" id="cmp-swap" title="Swap sides" aria-label="Swap sides">${icon('compare', 16)}</button>
        ${sidePickerHtml(sideB, 'b')}
      </div>
      <div class="cmp-filter">
        <span class="eyebrow">Game</span>
        <div class="row-wrap" style="gap:6px">
          <button type="button" class="tracker-tab ${game === 'all' ? 'active' : ''}" data-game="all">All games</button>
          ${Object.entries(GAME_META).map(([id, m]) => `<button type="button" class="tracker-tab ${game === id ? 'active' : ''}" data-game="${id}">${esc(m.name)}</button>`).join('')}
        </div>
      </div>
    </section>`;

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
          <span class="cmp-metric-hint">${esc(m.better)}</span>
        </div>
        <div class="cmp-val a ${aTxt === 'N/A' ? 'na' : ''}">${esc(aTxt)}</div>
        <div class="cmp-delta">
          <span class="cmp-delta-num">${esc(fmtDelta(m.key, d.delta))}</span>
          <span class="cmp-verdict ${verdict}">${verdict === 'na' ? '' : arrow}<span>${esc(verdictText)}</span></span>
        </div>
        <div class="cmp-val b ${bTxt === 'N/A' ? 'na' : ''}">${esc(bTxt)}</div>
      </div>`;
  };

  const gameHtml = (g, idx) => {
    const meta = GAME_META[g.game] || { name: g.game, icon: 'target' };
    const deltas = g.deltas || [];
    const byKey = Object.fromEntries(deltas.map((d) => [d.key, d]));
    const aWins = deltas.filter((d) => d.better === 'a').length;
    const bWins = deltas.filter((d) => d.better === 'b').length;
    const rows = METRICS.map((m) => metricRowHtml(m, byKey[m.key] || { key: m.key, a: null, b: null, delta: null, better: 'na' })).join('');
    const trend = g.trend || { labels: [], a: [], b: [] };
    const hasTrend = [...(trend.a || []), ...(trend.b || [])].some((v) => v !== null && v !== undefined);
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
        <div class="cmp-table">
          <div class="cmp-row cmp-row-head">
            <div class="cmp-metric">Metric</div>
            <div class="cmp-val a">A</div>
            <div class="cmp-delta">Difference</div>
            <div class="cmp-val b">B</div>
          </div>
          ${rows}
        </div>
        ${hasTrend ? `
          <div class="cmp-chart">
            <div class="cmp-chart-title">
              <span>Kills per match · last 12</span>
              <span class="cmp-legend"><i class="dot a"></i>A <i class="dot b"></i>B</span>
            </div>
            <canvas class="cmp-trend" data-trend="${idx}"></canvas>
          </div>` : ''}
      </section>`;
  };

  const resultsHtml = () => {
    if (!result) return `<div class="card"><div class="tracker-empty">${icon('refresh', 18)}<div class="tracker-empty-title">Comparing…</div></div></div>`;
    const games = result.games || [];
    if (games.length === 0) {
      return `<div class="card">${emptyState({
        iconName: 'compare',
        title: 'No tracked matches in these two selections',
        desc: 'Pick other sessions, a wider time period or another game. Auto Tracking saves one match record for every finished match.',
        actionHtml: `<button class="btn btn-sm btn-primary" id="cmp-empty-tracker" type="button">${icon('radar', 14)}<span>Open Auto Tracking</span></button>`
      })}</div>`;
    }
    let aLead = 0, bLead = 0, even = 0, na = 0;
    for (const g of games) for (const d of g.deltas) {
      if (d.better === 'a') aLead++;
      else if (d.better === 'b') bLead++;
      else if (d.better === 'even') even++;
      else na++;
    }
    const leader = aLead > bLead ? 'a' : bLead > aLead ? 'b' : 'even';
    const headline = leader === 'a' ? 'Side A has the better numbers' : leader === 'b' ? 'Side B has the better numbers' : 'Both sides are close';
    return `
      <section class="card cmp-summary">
        <div class="cmp-summary-main">
          <span class="cmp-summary-tag ${leader}">${leader === 'even' ? 'EVEN' : `${leader.toUpperCase()} AHEAD`}</span>
          <div class="cmp-summary-title">${esc(headline)}</div>
          <div class="cmp-summary-sides">
            <span class="cmp-side-label a"><i class="dot a"></i><strong>A</strong> ${esc(result.labelA || 'A')}${result.aAvailable ? '' : ' (not available)'}</span>
            <span class="cmp-side-label b"><i class="dot b"></i><strong>B</strong> ${esc(result.labelB || 'B')}${result.bAvailable ? '' : ' (not available)'}</span>
          </div>
        </div>
        <div class="cmp-score">
          <div class="cmp-score-item a" title="Metrics where side A is better"><strong>${aLead}</strong><span>A better</span></div>
          <div class="cmp-score-item b" title="Metrics where side B is better"><strong>${bLead}</strong><span>B better</span></div>
          <div class="cmp-score-item"><strong>${even}</strong><span>Even</span></div>
          ${na > 0 ? `<div class="cmp-score-item muted" title="Metrics without data on both sides"><strong>${na}</strong><span>N/A</span></div>` : ''}
        </div>
      </section>
      ${games.map(gameHtml).join('')}`;
  };

  const paintResults = () => {
    const holder = root.querySelector('#cmp-results');
    if (!holder) return;
    holder.innerHTML = resultsHtml();
    holder.querySelector('#cmp-empty-tracker')?.addEventListener('click', () => ctx.navigate('tracker'));
    holder.querySelectorAll('.cmp-trend').forEach((canvas) => {
      const idx = Number(canvas.dataset.trend);
      const g = result?.games?.[idx];
      if (!g) return;
      const trend = g.trend || {};
      const toNums = (arr) => (arr || []).map((v) => (v === null || v === undefined ? NaN : Number(v)));
      const css = getComputedStyle(document.documentElement);
      const accent = css.getPropertyValue('--accent').trim() || '#C8F135';
      const accent2 = css.getPropertyValue('--accent-2').trim() || '#22D3EE';
      const raw = [...(trend.a || []), ...(trend.b || [])].filter((v) => v !== null && v !== undefined).map(Number);
      const maxY = raw.length ? Math.max(1, ...raw) * 1.2 : 10;
      drawLineChart(canvas, [
        { color: accent, fill: true, dots: true, values: toNums(trend.a) },
        { color: accent2, fill: false, dots: true, values: toNums(trend.b) }
      ], { labels: trend.labels || [], maxY });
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
    holder.querySelectorAll('[data-side][data-type]').forEach((btn) => {
      btn.addEventListener('click', () => {
        const which = btn.dataset.side;
        const side = which === 'a' ? sideA : sideB;
        side.type = btn.dataset.type;
        if (side.type === 'session' && !side.sessionId) side.sessionId = sessions[0]?.id || '';
        paintControls();
        runCompare();
      });
    });
    holder.querySelectorAll('select[data-side]').forEach((sel) => {
      sel.addEventListener('change', () => {
        const which = sel.dataset.side;
        const side = which === 'a' ? sideA : sideB;
        if (sel.dataset.role === 'session') side.sessionId = sel.value;
        else side.preset = sel.value;
        paintControls();
        runCompare();
      });
    });
    holder.querySelectorAll('[data-game]').forEach((btn) => {
      btn.addEventListener('click', () => {
        game = btn.dataset.game;
        paintControls();
        runCompare();
      });
    });
    holder.querySelector('#cmp-swap')?.addEventListener('click', () => {
      const tmp = sideA;
      sideA = sideB;
      sideB = tmp;
      if (sideB.type === 'period' && sideB.preset === 'prev' && !(sideA.type === 'period' && ['7d', '30d', '90d'].includes(sideA.preset))) {
        sideB.preset = '30d';
      }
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
            desc: 'Auto Tracking saves one record for every finished match. Play a tracked game, then compare sessions or time periods here — K/D, kills, deaths, damage, placement and win rate are matched per game.',
            actionHtml: `<div class="row-wrap" style="justify-content:center">
              <button class="btn btn-primary btn-sm" id="cmp-go-tracker" type="button">${icon('radar', 14)}<span>Open Auto Tracking</span></button>
              <button class="btn btn-sm" id="cmp-go-customize" type="button">${icon('palette', 14)}<span>Customize</span></button>
            </div>`
          })}
        </div>
      </div>`;
    root.querySelector('#cmp-go-tracker')?.addEventListener('click', () => ctx.navigate('tracker'));
    root.querySelector('#cmp-go-customize')?.addEventListener('click', () => ctx.navigate('customization'));
    return;
  }

  paintControls();
  await runCompare();

  const onResize = () => paintResults();
  window.addEventListener('resize', onResize);
  return () => {
    disposed = true;
    window.removeEventListener('resize', onResize);
  };
}
