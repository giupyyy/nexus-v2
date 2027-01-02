import { invoke } from '../bridge.js';
import { icon } from '../icons.js';
import { esc, toast, openModal, fmtDuration, fmtDateTime } from '../ui.js';

const GAME_NAMES = {
  fortnite: 'Fortnite', valorant: 'Valorant', cs2: 'Counter-Strike 2', lol: 'League of Legends',
  dota2: 'Dota 2', pubg: 'PUBG: Battlegrounds', rocketleague: 'Rocket League', general: 'Any game'
};
const gameLabel = (id) => GAME_NAMES[id] || (id ? String(id) : 'Any game');

const fmtRate = (v) => (v === null || v === undefined ? '—' : `${Number(v).toFixed(1)}%`);
const fmtKd = (v) => (v === null || v === undefined ? '—' : Number(v).toFixed(2));
const fmtSigned = (v, digits = 0, suffix = '') => {
  if (v === null || v === undefined) return '—';
  const n = Number(v);
  const sign = n > 0 ? '+' : '';
  return `${sign}${digits ? n.toFixed(digits) : Math.round(n)}${suffix}`;
};

function deltaClass(v) {
  if (v === null || v === undefined) return 'even';
  return v > 0 ? 'pos' : v < 0 ? 'neg' : 'even';
}

function deltaHtml(v, digits = 0, suffix = '') {
  if (v === null || v === undefined) return '<span class="ins-delta even">—</span>';
  const n = Number(v);
  const arrow = n > 0 ? '▲' : n < 0 ? '▼' : '■';
  return `<span class="ins-delta ${deltaClass(n)}">${arrow} ${esc(fmtSigned(n, digits, suffix))}</span>`;
}

export async function renderInsights(root, ctx) {
  let period = 'week';
  let report = null;
  let loading = false;

  const load = async () => {
    loading = true;
    try {
      report = await invoke('insights:report', { period });
    } catch (err) {
      root.innerHTML = `<div class="notice-bar warn">${icon('info', 16)}<span>Could not load the insights report: ${esc(err.message)}</span></div>`;
      return;
    } finally {
      loading = false;
    }
    render();
  };

  const metricCard = (label, cur, prev, delta, formatter) => `
    <div class="ins-metric">
      <div class="ins-metric-label">${esc(label)}</div>
      <div class="ins-metric-value">${esc(formatter(cur))}</div>
      <div class="ins-metric-foot">
        <span class="ins-prev">Prev ${esc(formatter(prev))}</span>
        ${deltaHtml(delta)}
      </div>
    </div>`;

  const render = () => {
    if (!report) return;
    const c = report.current || {};
    const p = report.previous || {};
    const d = report.delta || {};
    const best = report.bestSession;
    const improved = report.mostImprovedGame;
    const clips = report.topClips || [];

    root.innerHTML = `
      <div class="stack-16 ins-page">
        <section class="card ins-head">
          <div class="row-between" style="flex-wrap:wrap;gap:12px">
            <div>
              <div class="eyebrow">Local report</div>
              <div class="card-title" style="font-size:18px;margin-top:4px">${icon('trendUp', 16)}<span>${esc(report.label || 'This week')} vs previous period</span></div>
              <div class="card-sub">${esc(fmtDateTime(report.periodStartUtc))} – ${esc(fmtDateTime(report.periodEndUtc))} · compared with ${esc(fmtDateTime(report.previousStartUtc))} – ${esc(fmtDateTime(report.previousEndUtc))}</div>
            </div>
            <div class="row-wrap" style="gap:8px;align-items:center">
              <select class="select" id="ins-period" aria-label="Report period">
                <option value="week" ${period === 'week' ? 'selected' : ''}>This week</option>
                <option value="month" ${period === 'month' ? 'selected' : ''}>This month</option>
              </select>
              <button class="btn btn-sm" id="ins-refresh" type="button">${icon('refresh', 14)}<span>Refresh</span></button>
              <button class="btn btn-sm" id="ins-export-csv" type="button">${icon('download', 14)}<span>Export CSV</span></button>
              <button class="btn btn-sm btn-primary" id="ins-share" type="button">${icon('share', 14)}<span>Share Card</span></button>
            </div>
          </div>
        </section>

        ${!report.hasData ? `
          <div class="notice-bar">
            ${icon('info', 16)}
            <span>No games in this period yet. Play a tracked game or import a replay, then open this report again.</span>
          </div>` : ''}

        <section class="ins-metrics" id="ins-metrics">
          ${metricCard('Games', c.games ?? 0, p.games ?? 0, d.games, (v) => String(v ?? 0))}
          ${metricCard('Wins', c.wins ?? 0, p.wins ?? 0, d.wins, (v) => String(v ?? 0))}
          ${metricCard('Win rate', c.winRate, p.winRate, d.winRate, fmtRate)}
          ${metricCard('K/D', c.kd, p.kd, d.kd, fmtKd)}
          ${metricCard('Kills', c.kills ?? 0, p.kills ?? 0, d.kills, (v) => String(v ?? 0))}
          ${metricCard('Deaths', c.deaths ?? 0, p.deaths ?? 0, d.deaths, (v) => String(v ?? 0))}
          ${metricCard('Assists', c.assists ?? 0, p.assists ?? 0, d.assists, (v) => String(v ?? 0))}
          ${metricCard('Play time', c.playSeconds ?? 0, p.playSeconds ?? 0, d.playSeconds, (v) => fmtDuration(Number(v || 0)))}
        </section>

        <div class="grid-12">
          <section class="card stack-12 col-span-6" id="ins-best-session">
            <div class="card-title">${icon('star', 15)}<span>Best session</span></div>
            ${best ? `
              <div class="ins-highlight">
                <div>
                  <div class="ins-highlight-name">${esc(best.name)}</div>
                  <div class="card-sub">${esc(gameLabel(best.game))} · ${best.games} game${best.games === 1 ? '' : 's'} · ${best.wins} win${best.wins === 1 ? '' : 's'} · ${best.eliminations} elims</div>
                </div>
                <div class="ins-highlight-kd">${esc(fmtKd(best.kd))}<span>K/D</span></div>
              </div>
              <div><button class="btn btn-sm" id="ins-open-session" type="button">${icon('sessions', 13)}<span>Open Session</span></button></div>
            ` : `<div class="mini-empty">${icon('info', 15)}<span>No session games in this period.</span></div>`}
          </section>

          <section class="card stack-12 col-span-6" id="ins-improved-game">
            <div class="card-title">${icon('trendUp', 15)}<span>Most improved game</span></div>
            ${improved ? `
              <div class="ins-highlight">
                <div>
                  <div class="ins-highlight-name">${esc(gameLabel(improved.game))}</div>
                  <div class="card-sub">Win rate ${esc(fmtRate(improved.previousWinRate))} → ${esc(fmtRate(improved.currentWinRate))} (${improved.previousGames} → ${improved.currentGames} games)</div>
                </div>
                <div class="ins-highlight-kd ${deltaClass(improved.delta)}">${esc(fmtSigned(improved.delta, 1, '%'))}<span>Change</span></div>
              </div>
              <div><button class="btn btn-sm" id="ins-open-game" type="button">${icon('radar', 13)}<span>Open Game Stats</span></button></div>
            ` : `<div class="mini-empty">${icon('info', 15)}<span>Play the same game in both periods to compare improvement.</span></div>`}
          </section>
        </div>

        <section class="card stack-12" id="ins-top-clips">
          <div class="card-header" style="margin-bottom:2px">
            <div>
              <div class="card-title">${icon('clips', 15)}<span>Top clips this period</span></div>
              <div class="card-sub">Favorite clips first, then clips linked to matches.</div>
            </div>
            <span class="badge">${clips.length}</span>
          </div>
          ${clips.length === 0
            ? `<div class="mini-empty">${icon('info', 15)}<span>No links or clips added in this period.</span></div>`
            : `<div class="data-list">
                ${clips.map((cl) => `
                  <div class="data-row">
                    <div class="data-row-main">
                      <div class="data-row-title">${esc(cl.fileName)} ${cl.isFavorite ? '<span class="badge badge-volt">FAVORITE</span>' : ''}</div>
                      <div class="data-row-sub">${esc(cl.matchLabel || 'No linked match')}${cl.createdAtUtc ? ` · ${esc(fmtDateTime(cl.createdAtUtc))}` : ''}</div>
                    </div>
                    <button class="btn btn-sm" data-ins-clip="${esc(cl.fileName)}" type="button">${icon('play', 13)}<span>Open in Clips</span></button>
                  </div>`).join('')}
              </div>`}
        </section>
      </div>
    `;

    root.querySelector('#ins-period')?.addEventListener('change', (e) => {
      period = e.target.value === 'month' ? 'month' : 'week';
      load();
    });
    root.querySelector('#ins-refresh')?.addEventListener('click', () => { if (!loading) load(); });
    root.querySelector('#ins-export-csv')?.addEventListener('click', async (e) => {
      const btn = e.currentTarget;
      if (btn.disabled) return;
      btn.disabled = true;
      try {
        const r = await invoke('insights:exportCsv', { period });
        if (r?.ok) toast(r.message || 'Insights exported.', 'ok');
      } catch (err) {
        toast(err.message || 'Could not export the report.', 'error');
      } finally {
        btn.disabled = false;
      }
    });
    root.querySelector('#ins-share')?.addEventListener('click', () => openShareCard(report));
    root.querySelector('#ins-open-session')?.addEventListener('click', () => { if (best) ctx.navigate('sessions', { selectedId: best.sessionId }); });
    root.querySelector('#ins-open-game')?.addEventListener('click', () => { if (improved) ctx.navigate('tracker', { pane: 'stats', game: improved.game }); });
    root.querySelectorAll('[data-ins-clip]').forEach((btn) => {
      btn.addEventListener('click', () => ctx.navigate('clips', { search: btn.dataset.insClip || '' }));
    });
  };

  await load();
}

function roundRect(ctx, x, y, w, h, r) {
  const rr = Math.min(r, w / 2, h / 2);
  ctx.beginPath();
  ctx.moveTo(x + rr, y);
  ctx.arcTo(x + w, y, x + w, y + h, rr);
  ctx.arcTo(x + w, y + h, x, y + h, rr);
  ctx.arcTo(x, y + h, x, y, rr);
  ctx.arcTo(x, y, x + w, y, rr);
  ctx.closePath();
}

function drawShareCard(canvas, report) {
  const W = 1000;
  const H = 760;
  canvas.width = W;
  canvas.height = H;
  const ctx = canvas.getContext('2d');
  const accent = (getComputedStyle(document.documentElement).getPropertyValue('--accent').trim() || '#C8F135');
  const accent2 = (getComputedStyle(document.documentElement).getPropertyValue('--accent2').trim() || '#22D3EE');
  const c = report.current || {};
  const p = report.previous || {};
  const d = report.delta || {};

  const bg = ctx.createLinearGradient(0, 0, W, H);
  bg.addColorStop(0, '#0A0D12');
  bg.addColorStop(1, '#07090D');
  ctx.fillStyle = bg;
  ctx.fillRect(0, 0, W, H);
  const glow = ctx.createRadialGradient(W * 0.85, -40, 10, W * 0.85, -40, 520);
  glow.addColorStop(0, 'rgba(200,241,53,0.20)');
  glow.addColorStop(1, 'rgba(200,241,53,0)');
  ctx.fillStyle = glow;
  ctx.fillRect(0, 0, W, 620);
  ctx.strokeStyle = 'rgba(255,255,255,0.10)';
  ctx.lineWidth = 2;
  roundRect(ctx, 20, 20, W - 40, H - 40, 28);
  ctx.stroke();

  const PAD = 58;
  ctx.fillStyle = accent;
  ctx.font = '700 18px Segoe UI, sans-serif';
  ctx.fillText('NEXUS INSIGHTS', PAD, 82);
  ctx.fillStyle = '#F6F8FB';
  ctx.font = '700 46px Segoe UI, sans-serif';
  ctx.fillText(report.label || 'This week', PAD, 142);
  ctx.fillStyle = 'rgba(200,212,228,0.65)';
  ctx.font = '17px Segoe UI, sans-serif';
  ctx.fillText(`vs previous period  ·  ${fmtDateTime(report.periodStartUtc).split(',')[0]} – ${fmtDateTime(report.periodEndUtc).split(',')[0]}`, PAD, 176);

  const tiles = [
    ['Games', String(c.games ?? 0), fmtSigned(d.games)],
    ['Wins', String(c.wins ?? 0), fmtSigned(d.wins)],
    ['Win rate', fmtRate(c.winRate), fmtSigned(d.winRate, 1, '%')],
    ['K/D', fmtKd(c.kd), fmtSigned(d.kd, 2)],
    ['Kills', String(c.kills ?? 0), fmtSigned(d.kills)],
    ['Play time', fmtDuration(Number(c.playSeconds || 0)), fmtSigned(d.playSeconds ? Math.round(d.playSeconds / 60) : 0, 0, 'm')]
  ];
  const cols = 3;
  const gap = 16;
  const tileW = (W - PAD * 2 - gap * (cols - 1)) / cols;
  tiles.forEach(([label, value, delta], i) => {
    const x = PAD + (i % cols) * (tileW + gap);
    const y = 220 + Math.floor(i / cols) * 132;
    roundRect(ctx, x, y, tileW, 116, 16);
    ctx.fillStyle = 'rgba(255,255,255,0.05)';
    ctx.fill();
    ctx.strokeStyle = 'rgba(255,255,255,0.08)';
    ctx.stroke();
    ctx.fillStyle = 'rgba(200,212,228,0.65)';
    ctx.font = '600 14px Segoe UI, sans-serif';
    ctx.fillText(label.toUpperCase(), x + 20, y + 34);
    ctx.fillStyle = i % 2 ? accent2 : accent;
    ctx.font = '700 36px Segoe UI, sans-serif';
    ctx.fillText(value, x + 20, y + 80);
    ctx.fillStyle = 'rgba(200,212,228,0.72)';
    ctx.font = '600 15px Segoe UI, sans-serif';
    ctx.fillText(`Prev ${i === 2 ? fmtRate(p.winRate) : i === 3 ? fmtKd(p.kd) : i === 5 ? fmtDuration(Number(p.playSeconds || 0)) : String([p.games, p.wins, p.kills][i] ?? 0)}  ·  ${delta}`, x + 20, y + 103);
  });

  let y = 520;
  const best = report.bestSession;
  ctx.fillStyle = 'rgba(200,212,228,0.65)';
  ctx.font = '600 14px Segoe UI, sans-serif';
  ctx.fillText('BEST SESSION', PAD, y);
  ctx.fillStyle = '#F6F8FB';
  ctx.font = '700 24px Segoe UI, sans-serif';
  const bestText = best ? `${best.name}  ·  ${best.games} games · ${best.wins} wins · ${best.eliminations} elims` : 'No session games yet';
  ctx.fillText(bestText.length > 68 ? bestText.slice(0, 66) + '…' : bestText, PAD, y + 34);
  y += 82;
  ctx.fillStyle = 'rgba(200,212,228,0.65)';
  ctx.font = '600 14px Segoe UI, sans-serif';
  ctx.fillText('MOST IMPROVED GAME', PAD, y);
  ctx.fillStyle = '#F6F8FB';
  ctx.font = '700 24px Segoe UI, sans-serif';
  const imp = report.mostImprovedGame;
  const impText = imp
    ? `${gameLabel(imp.game)}  ·  ${fmtRate(imp.previousWinRate)} → ${fmtRate(imp.currentWinRate)} (${fmtSigned(imp.delta, 1, '%')})`
    : 'Not enough data in both periods yet';
  ctx.fillText(impText, PAD, y + 34);

  ctx.fillStyle = 'rgba(200,212,228,0.55)';
  ctx.font = '600 15px Segoe UI, sans-serif';
  ctx.fillText(`Made with NEXUS  ·  ${fmtDateTime(report.generatedAtUtc).split(',')[0]}`, PAD, H - 48);
}

function openShareCard(report) {
  const dataUrl = () => document.getElementById('ins-share-preview')?.toDataURL('image/png') || '';
  openModal({
    title: 'Share Insights Card',
    size: 'wide',
    bodyHtml: `
      <div class="ins-share-wrap">
        <canvas id="ins-share-preview" class="ins-share-canvas"></canvas>
      </div>
      <div class="field-hint">PNG images are 1000 px wide. Save the file or copy it and paste it anywhere.</div>
    `,
    footerHtml: `
      <button class="btn btn-ghost" id="ins-share-close" type="button">Close</button>
      <button class="btn" id="ins-share-copy" type="button">${icon('copy', 14)}<span>Copy PNG</span></button>
      <button class="btn btn-primary" id="ins-share-save" type="button">${icon('download', 14)}<span>Save PNG</span></button>
    `,
    onMount: (el, close) => {
      const canvas = el.querySelector('#ins-share-preview');
      drawShareCard(canvas, report);
      el.querySelector('#ins-share-close').addEventListener('click', close);
      el.querySelector('#ins-share-save').addEventListener('click', async () => {
        try {
          const res = await invoke('dialog:savePng', { data: canvas.toDataURL('image/png'), defaultName: `NEXUS-insights-${report.period}.png` });
          if (res?.ok) toast(`PNG saved to ${res.path}`, 'ok');
        } catch (err) { toast(err.message || 'Could not save the image.', 'error'); }
      });
      el.querySelector('#ins-share-copy').addEventListener('click', async () => {
        try {
          const res = await invoke('clipboard:copyPng', { data: canvas.toDataURL('image/png') });
          if (res?.ok) toast('PNG copied to clipboard. Paste it in Discord, X or anywhere.', 'ok');
          else toast(res?.message || 'Could not copy the image.', 'error');
        } catch (err) { toast(err.message || 'Could not copy the image.', 'error'); }
      });
    }
  });
}
