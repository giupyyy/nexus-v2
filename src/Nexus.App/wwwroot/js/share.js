// Share cards as PNG / HTML: sessions and tournament results, real stats only.
// Never includes local file paths or private data: only name, avatar and match stats.
import { invoke } from './bridge.js';
import { icon } from './icons.js';
import { esc, toast, openModal } from './ui.js';
import { accentColor, accent2Color } from './customization.js';

export const OWNER = {
  name: 'giupyyy',
  discord: 'https://discord.gg/2AgcfFnRRq',
  github: 'https://github.com/giupyyy'
};

const GAME_NAMES = {
  fortnite: 'Fortnite', valorant: 'Valorant', cs2: 'Counter-Strike 2',
  lol: 'League of Legends', dota2: 'Dota 2', pubg: 'PUBG: Battlegrounds',
  rocketleague: 'Rocket League', general: 'Any game'
};

export function gameLabel(id) { return GAME_NAMES[id] || (id ? String(id) : 'Game'); }

export function computeTournamentRows(tournaments, matches) {
  const list = Array.isArray(tournaments) ? tournaments : [];
  const matchList = Array.isArray(matches) ? matches : [];
  return list
    .filter((t) => t && (Number(t.matchCount) > 0 || Number(t.sessionCount) > 0))
    .map((t) => ({
      id: t.id,
      name: t.name,
      format: t.format || '',
      region: t.region || '',
      eventDate: t.eventDate || '',
      status: t.status || '',
      games: Number(t.matchCount) || 0,
      points: Number(t.totalPoints) || 0,
      elims: Number(t.totalElims) || 0,
      wins: Number(t.wins) || 0,
      avgPlacement: t.avgPlacement === null || t.avgPlacement === undefined ? null : Number(t.avgPlacement),
      topGames: matchList
        .filter((m) => m.tournamentId === t.id)
        .slice()
        .sort((a, b) => (b.computedPoints || 0) - (a.computedPoints || 0))
        .slice(0, 5)
        .map((m) => ({
          label: m.label || 'Game',
          placement: m.placement ?? null,
          eliminations: m.eliminations ?? null,
          points: Number(m.computedPoints) || 0
        }))
    }))
    .sort((a, b) => b.points - a.points || b.games - a.games);
}

function initials(name) {
  const parts = String(name || '').trim().split(/\s+/).filter(Boolean);
  if (parts.length === 0) return 'N';
  return (parts[0][0] + (parts.length > 1 ? parts[parts.length - 1][0] : '')).toUpperCase();
}

function hexToRgb(hex) {
  const m = /^#([0-9a-f]{6})$/i.exec(String(hex || '').trim());
  if (!m) return { r: 34, g: 211, b: 238 };
  const n = parseInt(m[1], 16);
  return { r: (n >> 16) & 255, g: (n >> 8) & 255, b: n & 255 };
}
function rgba(hex, a) {
  const { r, g, b } = hexToRgb(hex);
  return `rgba(${r},${g},${b},${a})`;
}
function safeAccent() {
  const a = accentColor();
  return /^#[0-9a-f]{6}$/i.test(a) ? a : '#C8F135';
}
function safeAccent2() {
  const a = accent2Color();
  return /^#[0-9a-f]{6}$/i.test(a) ? a : '#22D3EE';
}
function fmtDate(d) {
  try { return d.toLocaleDateString('en-US', { month: 'short', day: 'numeric', year: 'numeric' }); }
  catch { return ''; }
}
function roundRect(ctx, x, y, w, h, r) {
  const rad = Math.max(0, Math.min(r, w / 2, h / 2));
  ctx.beginPath();
  ctx.moveTo(x + rad, y);
  ctx.lineTo(x + w - rad, y);
  ctx.quadraticCurveTo(x + w, y, x + w, y + rad);
  ctx.lineTo(x + w, y + h - rad);
  ctx.quadraticCurveTo(x + w, y + h, x + w - rad, y + h);
  ctx.lineTo(x + rad, y + h);
  ctx.quadraticCurveTo(x, y + h, x, y + h - rad);
  ctx.lineTo(x, y + rad);
  ctx.quadraticCurveTo(x, y, x + rad, y);
  ctx.closePath();
}
function wrapText(ctx, text, maxWidth, maxLines = 0) {
  const source = String(text || '').replace(/\s+/g, ' ').trim();
  if (!source) return [];
  const lines = [];
  let line = '';
  const push = (value) => { lines.push(value); line = ''; };
  for (const word of source.split(' ')) {
    const test = line ? `${line} ${word}` : word;
    if (ctx.measureText(test).width <= maxWidth) { line = test; continue; }
    if (line) push(line);
    if (ctx.measureText(word).width <= maxWidth) { line = word; continue; }
    let chunk = '';
    for (const ch of word) {
      if (ctx.measureText(chunk + ch).width > maxWidth) { push(chunk); chunk = ch; }
      else chunk += ch;
    }
    line = chunk;
  }
  if (line) lines.push(line);
  if (maxLines > 0 && lines.length > maxLines) {
    const cut = lines.slice(0, maxLines);
    let last = cut[maxLines - 1];
    while (last.length > 1 && ctx.measureText(`${last}…`).width > maxWidth) last = last.slice(0, -1);
    cut[maxLines - 1] = `${last.trimEnd()}…`;
    return cut;
  }
  return lines;
}
function loadImage(src) {
  return new Promise((resolve) => {
    if (!src || !/^data:image\/(png|jpeg|jpg|webp);base64,/i.test(src)) { resolve(null); return; }
    const img = new Image();
    img.onload = () => resolve(img);
    img.onerror = () => resolve(null);
    img.src = src;
  });
}

export async function shrinkImage(dataUrl, size = 256) {
  const img = await loadImage(dataUrl);
  if (!img) throw new Error('Could not read that picture.');
  const canvas = document.createElement('canvas');
  const side = Math.min(img.naturalWidth || img.width, img.naturalHeight || img.height);
  canvas.width = size;
  canvas.height = size;
  const ctx = canvas.getContext('2d');
  ctx.imageSmoothingQuality = 'high';
  const sx = ((img.naturalWidth || img.width) - side) / 2;
  const sy = ((img.naturalHeight || img.height) - side) / 2;
  ctx.drawImage(img, sx, sy, side, side, 0, 0, size, size);
  return canvas.toDataURL('image/png');
}

// ---------- Session share model ----------
export function buildSessionShareModel(profile, session, matches, tracked) {
  const p = profile || {};
  const t = Array.isArray(tracked) ? tracked : [];
  const archived = Array.isArray(matches) ? matches : [];
  const num = (v) => (v === null || v === undefined ? null : Number(v));
  const has = (v) => v !== null && v !== undefined && Number.isFinite(Number(v));

  const avg = (list, pick) => {
    const vals = list.map(pick).filter(has);
    return vals.length ? vals.reduce((a, b) => a + b, 0) / vals.length : null;
  };

  let model;
  if (t.length > 0) {
    const kills = t.filter((m) => has(m.kills));
    const deaths = t.filter((m) => has(m.deaths));
    const dmg = t.filter((m) => has(m.damage));
    const place = t.filter((m) => has(m.placement));
    const decided = t.filter((m) => m.win === true || m.win === false || has(m.placement));
    const wins = decided.filter((m) => m.win === true || (m.win !== true && m.win !== false && Number(m.placement) === 1)).length;
    const kdPairs = t.filter((m) => has(m.kills) && has(m.deaths));
    const sumK = kdPairs.reduce((a, m) => a + Number(m.kills), 0);
    const sumD = kdPairs.reduce((a, m) => a + Number(m.deaths), 0);
    const games = [...new Set(t.map((m) => m.game))];
    model = {
      games: t.length,
      wins,
      losses: decided.length - wins,
      decided: decided.length,
      winRate: decided.length ? (wins / decided.length) * 100 : null,
      kd: kdPairs.length && sumD > 0 ? sumK / sumD : null,
      kills: avg(kills, (m) => m.kills),
      deaths: avg(deaths, (m) => m.deaths),
      damage: avg(dmg, (m) => m.damage),
      placement: avg(place, (m) => m.placement),
      gameNames: games.map(gameLabel).join(', '),
      rows: t.slice(0, 6).map((m) => ({
        title: m.map || m.agent || m.mode || gameLabel(m.game),
        game: gameLabel(m.game),
        meta: [m.mode, m.durationSeconds ? `${Math.round(m.durationSeconds / 60)} min` : ''].filter(Boolean).join(' · '),
        result: m.win === true || (m.win !== true && m.win !== false && Number(m.placement) === 1) ? 'Win'
          : m.win === false ? 'Loss'
            : has(m.placement) ? `#${m.placement}` : 'N/A',
        line: [has(m.kills) ? `${m.kills} K` : 'K N/A', has(m.deaths) ? `${m.deaths} D` : 'D N/A', has(m.assists) ? `${m.assists} A` : 'A N/A'].join(' · ')
      }))
    };
  } else {
    const decided = archived.filter((m) => has(m.placement));
    const wins = decided.filter((m) => Number(m.placement) === 1).length;
    const deathOf = (m) => has(m.deaths) ? Number(m.deaths) : (has(m.placement) ? (Number(m.placement) === 1 ? 0 : 1) : null);
    const kdPairs = archived.filter((m) => has(m.eliminations) && deathOf(m) !== null);
    const sumKills = kdPairs.reduce((a, m) => a + Number(m.eliminations), 0);
    const sumDeaths = kdPairs.reduce((a, m) => a + deathOf(m), 0);
    model = {
      games: archived.length,
      wins,
      losses: decided.length - wins,
      decided: decided.length,
      winRate: decided.length ? (wins / decided.length) * 100 : null,
      kd: kdPairs.length && sumDeaths > 0 ? sumKills / sumDeaths : null,
      kills: avg(archived, (m) => m.eliminations),
      deaths: avg(archived, (m) => deathOf(m)),
      damage: avg(archived, (m) => m.damageDealt),
      placement: avg(decided, (m) => m.placement),
      gameNames: gameLabel(session?.game || 'general'),
      rows: archived.slice(0, 6).map((m) => ({
        title: m.label || 'Game',
        game: gameLabel(session?.game || 'general'),
        meta: [m.dropSpot, m.mode].filter(Boolean).join(' · '),
        result: has(m.placement) ? `#${m.placement}` : 'N/A',
        line: [has(m.eliminations) ? `${m.eliminations} K` : '', deathOf(m) !== null ? `${deathOf(m)} D` : '', has(m.assists) ? `${m.assists} A` : ''].filter(Boolean).join(' · ')
      }))
    };
  }

  const started = session?.startedAtUtc ? new Date(session.startedAtUtc) : null;
  return {
    kind: 'session',
    title: (p.displayName || '').trim() || 'NEXUS Player',
    avatar: p.avatarDataUrl || '',
    session: {
      name: session?.name || 'Session',
      mode: session?.mode || '',
      dateLabel: started && !Number.isNaN(started.getTime()) ? fmtDate(started) : '',
      ...model
    },
    statsNote: 'Saved by NEXUS Auto Tracking.',
    generatedAt: new Date()
  };
}

// ---------- Comparison share model (whole-session, match and period comparisons) ----------
export function buildComparisonShareModel(profile, result) {
  const p = profile || {};
  const games = (result?.games || []).map((g) => ({
    game: gameLabel(g.game),
    a: g.a || {},
    b: g.b || {},
    extras: (g.extras || [])
      .filter((e) => e && ((e.a !== null && e.a !== undefined) || (e.b !== null && e.b !== undefined)))
      .map((e) => ({ label: e.label || '', unit: e.unit || 'num1', a: e.a, b: e.b, better: e.better || 'na' }))
  }));
  return {
    kind: 'comparison',
    title: (p.displayName || '').trim() || 'NEXUS Player',
    avatar: p.avatarDataUrl || '',
    labelA: result?.labelA || 'Side A',
    labelB: result?.labelB || 'Side B',
    games,
    statsNote: 'Saved by NEXUS Auto Tracking.',
    generatedAt: new Date()
  };
}

// ---------- PNG card renderer ----------
const CARD_W = 1200;
const PAD = 64;
const DISPLAY_FONT = '"Segoe UI Variable Display", "Bahnschrift", "Segoe UI", Arial, sans-serif';
const SANS_FONT = '"Segoe UI Variable Text", "Segoe UI", Arial, sans-serif';

function fmtNum(v, digits = 1) {
  if (v === null || v === undefined || !Number.isFinite(Number(v))) return 'N/A';
  return Number(v).toLocaleString('en-US', { maximumFractionDigits: digits, minimumFractionDigits: 0 });
}

function fmtExtraDuration(v) {
  const total = Math.max(0, Math.floor(Number(v) || 0));
  const h = Math.floor(total / 3600), m = Math.floor((total % 3600) / 60), s = total % 60;
  return h > 0 ? `${h}h ${String(m).padStart(2, '0')}m` : `${m}m ${String(s).padStart(2, '0')}s`;
}

function fmtExtraValue(unit, v) {
  if (v === null || v === undefined || !Number.isFinite(Number(v))) return 'N/A';
  const n = Number(v);
  switch (unit) {
    case 'int': return Math.round(n).toLocaleString('en-US');
    case 'num2': return n.toFixed(2);
    case 'pct': return `${n.toFixed(1)}%`;
    case 'm1': return `${n.toFixed(1)} m`;
    case 'meters': return `${Math.round(n).toLocaleString('en-US')} m`;
    case 'duration': return fmtExtraDuration(n);
    case 'num1':
    default: return n.toFixed(1);
  }
}

async function renderComparisonCanvas(model, options = {}) {
  const opts = { player: true, avatar: true, branding: true, private: false, ...options };
  const accent = safeAccent();
  const accent2 = safeAccent2();
  let avatarImg = null;
  if (!opts.private && opts.avatar && model.avatar) { try { avatarImg = await loadImage(model.avatar); } catch { avatarImg = null; } }
  const rowsDef = [
    ['Matches', (s) => String(s.matches ?? 0), null],
    ['Record', (s) => Number(s.decided) > 0 ? `${s.wins}W–${s.losses}L` : 'N/A', null],
    ['Win rate', (s) => s.winRate === null || s.winRate === undefined ? 'N/A' : `${Number(s.winRate).toFixed(1)}%`, 'winRate'],
    ['K/D', (s) => s.kd === null || s.kd === undefined ? 'N/A' : Number(s.kd).toFixed(2), 'kd'],
    ['K/D/A', (s) => s.kda === null || s.kda === undefined ? 'N/A' : Number(s.kda).toFixed(2), 'kda'],
    ['Kills / match', (s) => s.kills === null || s.kills === undefined ? 'N/A' : Number(s.kills).toFixed(1), 'kills'],
    ['Deaths / match', (s) => s.deaths === null || s.deaths === undefined ? 'N/A' : Number(s.deaths).toFixed(1), 'deaths'],
    ['Assists / match', (s) => s.assists === null || s.assists === undefined ? 'N/A' : Number(s.assists).toFixed(1), 'assists'],
    ['Damage / match', (s) => s.damage === null || s.damage === undefined ? 'N/A' : Math.round(Number(s.damage)).toLocaleString('en-US'), 'damage'],
    ['Score / match', (s) => s.score === null || s.score === undefined ? 'N/A' : Math.round(Number(s.score)).toLocaleString('en-US'), 'score'],
    ['Avg placement', (s) => s.placement === null || s.placement === undefined ? 'N/A' : `#${Number(s.placement).toFixed(1)}`, 'placement']
  ];
  const games = model.games || [];
  const W = 1200, PADX = 64, ROW_H = 34, GAME_HEAD = 60, GAME_FOOT = 18, FOOTER_H = 76;
  const TOP_H = 250;
  const rowCountFor = (g) => rowsDef.length + (Array.isArray(g.extras) ? g.extras.length : 0);
  const totalGameH = games.length > 0
    ? games.reduce((sum, g) => sum + GAME_HEAD + rowCountFor(g) * ROW_H + GAME_FOOT + 18, 0)
    : GAME_HEAD + rowsDef.length * ROW_H + GAME_FOOT + 18;
  const height = Math.max(620, TOP_H + totalGameH + FOOTER_H);
  const canvas = document.createElement('canvas');
  canvas.width = W; canvas.height = height;
  const ctx = canvas.getContext('2d');
  const innerW = W - PADX * 2;

  const bg = ctx.createLinearGradient(0, 0, W, height);
  bg.addColorStop(0, '#0B0F16'); bg.addColorStop(1, '#07090D');
  ctx.fillStyle = bg; ctx.fillRect(0, 0, W, height);
  const glowA = ctx.createRadialGradient(W * 0.88, 0, 10, W * 0.88, 0, 560);
  glowA.addColorStop(0, rgba(accent, 0.22)); glowA.addColorStop(1, 'rgba(0,0,0,0)');
  ctx.fillStyle = glowA; ctx.fillRect(0, 0, W, height);
  const glowB = ctx.createRadialGradient(W * 0.06, height, 10, W * 0.06, height, 560);
  glowB.addColorStop(0, rgba(accent2, 0.16)); glowB.addColorStop(1, 'rgba(0,0,0,0)');
  ctx.fillStyle = glowB; ctx.fillRect(0, 0, W, height);

  let y = 54;
  ctx.textAlign = 'left';
  ctx.font = `700 22px ${DISPLAY_FONT}`; ctx.fillStyle = '#F6F8FB'; ctx.fillText('NEXUS', PADX, y + 10);
  if (opts.branding) {
    ctx.textAlign = 'right'; ctx.font = `600 12px ${SANS_FONT}`; ctx.fillStyle = accent;
    ctx.fillText('COMPARISON', W - PADX, y + 6); ctx.textAlign = 'left';
  }
  y += 40;
  if (opts.private) {
    // Private mode: hide the player name and picture; show a neutral label instead.
    ctx.font = `600 19px ${SANS_FONT}`; ctx.fillStyle = '#E7EEF6'; ctx.fillText('NEXUS Player', PADX, y + 25);
    y += 56;
  } else if (opts.player) {
    let x = PADX;
    if (avatarImg) {
      ctx.save(); ctx.beginPath(); ctx.arc(x + 22, y + 18, 22, 0, Math.PI * 2); ctx.closePath(); ctx.clip();
      ctx.drawImage(avatarImg, x, y - 4, 44, 44); ctx.restore();
      ctx.strokeStyle = accent; ctx.lineWidth = 2; ctx.beginPath(); ctx.arc(x + 22, y + 18, 22, 0, Math.PI * 2); ctx.stroke();
      x += 58;
    }
    ctx.font = `600 19px ${SANS_FONT}`; ctx.fillStyle = '#E7EEF6'; ctx.fillText(model.title || 'NEXUS Player', x, y + 25);
    y += 56;
  } else { y += 10; }

  ctx.font = `700 42px ${DISPLAY_FONT}`; ctx.fillStyle = '#F6F8FB';
  ctx.fillText('A', PADX, y + 38);
  const aW = ctx.measureText('A').width;
  ctx.font = `600 24px ${SANS_FONT}`; ctx.fillStyle = '#94A3B8';
  ctx.fillText('vs', PADX + aW + 16, y + 36);
  const vsW = ctx.measureText('vs').width;
  ctx.font = `700 42px ${DISPLAY_FONT}`; ctx.fillStyle = accent2;
  ctx.fillText('B', PADX + aW + vsW + 32, y + 38);
  y += 52;
  ctx.font = `600 15px ${SANS_FONT}`;
  ctx.fillStyle = accent; ctx.fillText(`A · ${model.labelA || 'A'}`, PADX, y + 14);
  ctx.fillStyle = accent2; ctx.textAlign = 'right'; ctx.fillText(`B · ${model.labelB || 'B'}`, W - PADX, y + 14); ctx.textAlign = 'left';
  y += 32;

  if (games.length === 0) {
    ctx.font = `17px ${SANS_FONT}`; ctx.fillStyle = '#94A3B8';
    ctx.fillText('No tracked matches in these selections.', PADX, y + 26);
    y += 52;
  }

  for (const g of games) {
    const extras = Array.isArray(g.extras) ? g.extras : [];
    const blockH = GAME_HEAD + (rowsDef.length + extras.length) * ROW_H + GAME_FOOT;
    roundRect(ctx, PADX, y, innerW, blockH, 18);
    ctx.fillStyle = 'rgba(255,255,255,0.04)'; ctx.fill();
    ctx.strokeStyle = 'rgba(255,255,255,0.08)'; ctx.lineWidth = 1; ctx.stroke();
    ctx.font = `700 21px ${DISPLAY_FONT}`; ctx.fillStyle = '#F6F8FB';
    ctx.fillText(g.game, PADX + 24, y + 38);
    const colA = W / 2 - 175, colB = W / 2 + 175;
    let ry = y + GAME_HEAD + 14;
    for (const [label, fmt, field] of rowsDef) {
      const aTxt = fmt(g.a), bTxt = fmt(g.b);
      let winA = false, winB = false;
      if (field && aTxt !== 'N/A' && bTxt !== 'N/A') {
        const an = Number(g.a[field]), bn = Number(g.b[field]);
        if (Number.isFinite(an) && Number.isFinite(bn) && an !== bn) {
          const lowerBetter = field === 'deaths' || field === 'placement';
          winA = lowerBetter ? an < bn : an > bn;
          winB = !winA;
        }
      }
      ctx.font = `600 15.5px ${SANS_FONT}`; ctx.fillStyle = 'rgba(182,194,210,0.75)'; ctx.textAlign = 'center';
      ctx.fillText(label, W / 2, ry + 4);
      ctx.font = `700 18px ${DISPLAY_FONT}`;
      ctx.textAlign = 'right'; ctx.fillStyle = aTxt === 'N/A' ? 'rgba(148,163,184,0.55)' : (winA ? accent : '#F1F5F9');
      ctx.fillText(aTxt, colA, ry + 4);
      ctx.textAlign = 'left'; ctx.fillStyle = bTxt === 'N/A' ? 'rgba(148,163,184,0.55)' : (winB ? accent2 : '#F1F5F9');
      ctx.fillText(bTxt, colB, ry + 4);
      ctx.textAlign = 'left';
      ry += ROW_H;
    }
    for (const e of extras) {
      const aTxt = fmtExtraValue(e.unit, e.a);
      const bTxt = fmtExtraValue(e.unit, e.b);
      const winA = e.better === 'a', winB = e.better === 'b';
      ctx.font = `600 15.5px ${SANS_FONT}`; ctx.fillStyle = 'rgba(182,194,210,0.75)'; ctx.textAlign = 'center';
      ctx.fillText(e.label || '', W / 2, ry + 4);
      ctx.font = `700 18px ${DISPLAY_FONT}`;
      ctx.textAlign = 'right'; ctx.fillStyle = aTxt === 'N/A' ? 'rgba(148,163,184,0.55)' : (winA ? accent : '#F1F5F9');
      ctx.fillText(aTxt, colA, ry + 4);
      ctx.textAlign = 'left'; ctx.fillStyle = bTxt === 'N/A' ? 'rgba(148,163,184,0.55)' : (winB ? accent2 : '#F1F5F9');
      ctx.fillText(bTxt, colB, ry + 4);
      ctx.textAlign = 'left';
      ry += ROW_H;
    }
    y += blockH + 18;
  }

  ctx.strokeStyle = 'rgba(255,255,255,0.08)'; ctx.lineWidth = 1.5;
  ctx.beginPath(); ctx.moveTo(PADX, y + 8); ctx.lineTo(W - PADX, y + 8); ctx.stroke();
  ctx.font = `14px ${SANS_FONT}`; ctx.fillStyle = 'rgba(160,175,195,0.7)';
  ctx.fillText(model.statsNote || '', PADX, y + 36);
  if (opts.branding) {
    ctx.textAlign = 'right'; ctx.font = `600 15px ${SANS_FONT}`; ctx.fillStyle = rgba(accent, 0.9);
    ctx.fillText(`Made with NEXUS  ·  ${fmtDate(model.generatedAt || new Date())}`, W - PADX, y + 36);
    ctx.textAlign = 'left';
  }
  return canvas;
}

export async function renderShareCanvas(model, options = {}) {
  if (model && model.kind === 'comparison') return renderComparisonCanvas(model, options);
  const opts = { player: true, avatar: true, stats: true, games: true, branding: true, private: false, ...options };
  const accent = safeAccent();
  const accent2 = safeAccent2();
  const avatarImg = !opts.private && opts.avatar && model.avatar ? await loadImage(model.avatar) : null;

  const canvas = document.createElement('canvas');
  const ctx = canvas.getContext('2d');
  const innerW = CARD_W - PAD * 2;

  // ---- Layout measurement ----
  let height = 106 + 44; // header + top padding
  const blocks = [];
  const isSession = model.kind === 'session';
  const t = model.tournament || {};
  const s = model.session || {};

  let nameLines = [];
  ctx.font = `700 52px ${DISPLAY_FONT}`;
  if (isSession) {
    nameLines = wrapText(ctx, s.name || 'Session', innerW, 2);
    if (!opts.private) blocks.push({ type: 'player', h: 78 });
    blocks.push({ type: 'sessionTitle', nameLines, h: nameLines.length * 60 + 44 });
    const tiles = [
      ['Games', String(s.games ?? 0)],
      ['Record', s.decided > 0 ? `${s.wins}W – ${s.losses}L` : 'N/A'],
      ['K/D', s.kd === null ? 'N/A' : Number(s.kd).toFixed(2)],
      ['Avg Kills', fmtNum(s.kills, 1)],
      ['Avg Deaths', fmtNum(s.deaths, 1)],
      ['Avg Damage', fmtNum(s.damage, 0)],
      ['Win Rate', s.winRate === null ? 'N/A' : `${Math.round(s.winRate)}%`],
      ['Avg Placement', s.placement === null ? 'N/A' : `#${Number(s.placement).toFixed(1)}`]
    ];
    const rows = Math.ceil(tiles.length / 4);
    if (opts.stats) blocks.push({ type: 'tiles', tiles, h: 36 + rows * 124 + (rows - 1) * 14 });
    if (opts.games && s.rows.length) {
      blocks.push({ type: 'rows', title: 'MATCHES', rows: s.rows, h: 42 + s.rows.length * 64 + 10 });
    }
  } else {
    nameLines = wrapText(ctx, t.name || 'Tournament', innerW, 2);
    if (!opts.private) blocks.push({ type: 'player', h: 78 });
    blocks.push({ type: 'sessionTitle', nameLines, h: nameLines.length * 60 + 44, meta: [t.format, t.region, t.eventDate, t.status ? String(t.status).toUpperCase() : ''].filter(Boolean).join('  ·  ') });
    const tiles = [
      ['Points', Number(t.points || 0).toLocaleString('en-US')],
      ['Games', String(t.games || 0)],
      ['Eliminations', String(t.elims || 0)],
      ['Wins', String(t.wins || 0)],
      ['Avg Placement', t.avgPlacement === null || t.avgPlacement === undefined ? 'N/A' : `#${Number(t.avgPlacement).toFixed(1)}`]
    ];
    const rows = Math.ceil(tiles.length / 4);
    if (opts.stats) blocks.push({ type: 'tiles', tiles, h: 36 + rows * 124 + (rows - 1) * 14 });
    if (opts.games && t.topGames && t.topGames.length) {
      blocks.push({
        type: 'rows', title: 'TOP GAMES',
        rows: t.topGames.map((g) => ({
          title: g.label,
          game: gameLabel(g.game || 'general'),
          meta: '',
          result: g.placement !== null ? `#${g.placement}` : 'N/A',
          line: g.eliminations !== null ? `${g.eliminations} elims` : 'elims N/A',
          points: g.points
        })),
        h: 42 + t.topGames.length * 64 + 10
      });
    }
  }

  ctx.font = `17px ${SANS_FONT}`;
  const noteLines = wrapText(ctx, model.statsNote || '', innerW, 3);
  blocks.push({ type: 'note', h: 44 + noteLines.length * 26 + (opts.branding ? 40 : 0) + 14 });

  height = 106 + 40;
  for (const b of blocks) height += b.h;
  height += 30;

  canvas.width = CARD_W;
  canvas.height = Math.max(560, Math.round(height));
  const H = canvas.height;

  // ---- Backdrop ----
  const bg = ctx.createLinearGradient(0, 0, CARD_W, H);
  bg.addColorStop(0, '#0A0D12');
  bg.addColorStop(1, '#07090D');
  ctx.fillStyle = bg;
  ctx.fillRect(0, 0, CARD_W, H);
  const g1 = ctx.createRadialGradient(CARD_W * 0.86, -40, 10, CARD_W * 0.86, -40, 520);
  g1.addColorStop(0, rgba(accent, 0.22));
  g1.addColorStop(1, rgba(accent, 0));
  ctx.fillStyle = g1;
  ctx.fillRect(0, 0, CARD_W, 560);
  const g2 = ctx.createRadialGradient(60, H - 40, 10, 60, H - 40, 480);
  g2.addColorStop(0, rgba(accent2, 0.16));
  g2.addColorStop(1, rgba(accent2, 0));
  ctx.fillStyle = g2;
  ctx.fillRect(0, H - 540, CARD_W, 540);
  ctx.fillStyle = 'rgba(255,255,255,0.045)';
  for (let gx = 28; gx < CARD_W; gx += 32) {
    for (let gy = 28; gy < H; gy += 32) ctx.fillRect(gx, gy, 1.5, 1.5);
  }
  ctx.strokeStyle = 'rgba(255,255,255,0.09)';
  ctx.lineWidth = 2;
  roundRect(ctx, 20, 20, CARD_W - 40, H - 40, 30);
  ctx.stroke();

  // ---- Header: brand only "NEXUS" ----
  const hx = PAD, hy = 58;
  ctx.save();
  ctx.translate(hx + 18, hy + 20);
  ctx.rotate(Math.PI / 4);
  roundRect(ctx, -15, -15, 30, 30, 6);
  ctx.fillStyle = rgba(accent, 0.16);
  ctx.fill();
  ctx.strokeStyle = accent;
  ctx.lineWidth = 2.5;
  ctx.stroke();
  roundRect(ctx, -7, -7, 14, 14, 2);
  ctx.fillStyle = accent;
  ctx.fill();
  ctx.restore();
  ctx.textBaseline = 'middle';
  ctx.textAlign = 'left';
  ctx.font = `800 26px ${DISPLAY_FONT}`;
  ctx.fillStyle = '#F4F7FA';
  ctx.fillText('NEXUS', hx + 50, hy + 14);
  ctx.textAlign = 'right';
  ctx.font = `600 15px ${SANS_FONT}`;
  ctx.fillStyle = rgba(accent, 0.9);
  ctx.fillText(isSession ? 'SESSION RESULT' : 'TOURNAMENT RESULT', CARD_W - PAD, hy + 14);
  ctx.strokeStyle = 'rgba(255,255,255,0.08)';
  ctx.lineWidth = 1.5;
  ctx.beginPath();
  ctx.moveTo(PAD, 106);
  ctx.lineTo(CARD_W - PAD, 106);
  ctx.stroke();
  ctx.textBaseline = 'alphabetic';
  ctx.textAlign = 'left';

  let y = 106 + 34;
  for (const b of blocks) {
    const top = y;
    if (b.type === 'player') {
      const x = PAD;
      ctx.save();
      ctx.beginPath();
      ctx.arc(x + 34, top + 34, 34, 0, Math.PI * 2);
      ctx.closePath();
      ctx.clip();
      if (avatarImg) {
        const side = Math.min(avatarImg.naturalWidth, avatarImg.naturalHeight);
        ctx.drawImage(avatarImg, (avatarImg.naturalWidth - side) / 2, (avatarImg.naturalHeight - side) / 2, side, side, x, top, 68, 68);
      } else {
        const ag = ctx.createLinearGradient(x, top, x + 68, top + 68);
        ag.addColorStop(0, rgba(accent, 0.32));
        ag.addColorStop(1, rgba(accent2, 0.26));
        ctx.fillStyle = ag;
        ctx.fillRect(x, top, 68, 68);
        ctx.font = `800 26px ${DISPLAY_FONT}`;
        ctx.fillStyle = '#F4F7FA';
        ctx.textAlign = 'center';
        ctx.textBaseline = 'middle';
        ctx.fillText(initials(model.title), x + 34, top + 36);
        ctx.textAlign = 'left';
        ctx.textBaseline = 'alphabetic';
      }
      ctx.restore();
      ctx.strokeStyle = rgba(accent, 0.7);
      ctx.lineWidth = 2.5;
      ctx.beginPath();
      ctx.arc(x + 34, top + 34, 35, 0, Math.PI * 2);
      ctx.stroke();
      if (opts.player) {
        ctx.font = `600 24px ${SANS_FONT}`;
        ctx.fillStyle = '#E7EEF6';
        ctx.fillText(model.title, x + 90, top + 43);
      }
      y += 78;
      continue;
    }

    if (b.type === 'sessionTitle') {
      ctx.font = `700 52px ${DISPLAY_FONT}`;
      ctx.fillStyle = '#F6F8FB';
      let ty = top + 44;
      for (const line of b.nameLines) { ctx.fillText(line, PAD, ty); ty += 58; }
      ctx.font = `600 22px ${SANS_FONT}`;
      ctx.fillStyle = accent;
      const meta = isSession
        ? [s.mode, s.dateLabel, s.gameNames].filter(Boolean).join('  ·  ')
        : (b.meta || '');
      ctx.fillText(meta, PAD, ty + 8);
      y += b.h;
      continue;
    }

    if (b.type === 'tiles') {
      const gap = 14;
      const cols = 4;
      const tileW = (innerW - gap * (cols - 1)) / cols;
      b.tiles.forEach(([label, value], i) => {
        const col = i % cols;
        const row = Math.floor(i / cols);
        const tx = PAD + col * (tileW + gap);
        const tyy = top + 12 + row * 138;
        roundRect(ctx, tx, tyy, tileW, 124, 18);
        ctx.fillStyle = 'rgba(255,255,255,0.045)';
        ctx.fill();
        ctx.strokeStyle = 'rgba(255,255,255,0.08)';
        ctx.lineWidth = 1.5;
        ctx.stroke();
        ctx.font = `600 14px ${SANS_FONT}`;
        ctx.fillStyle = 'rgba(200,212,228,0.7)';
        ctx.fillText(String(label).toUpperCase(), tx + 20, tyy + 38);
        ctx.font = `700 ${String(value).length > 8 ? 32 : 40}px ${DISPLAY_FONT}`;
        ctx.fillStyle = value === 'N/A' ? 'rgba(200,212,228,0.45)' : (col % 2 === 1 ? accent2 : accent);
        ctx.fillText(String(value), tx + 20, tyy + 94);
      });
      y += b.h;
      continue;
    }

    if (b.type === 'rows') {
      ctx.font = `700 15px ${SANS_FONT}`;
      ctx.fillStyle = 'rgba(200,212,228,0.62)';
      ctx.textBaseline = 'middle';
      ctx.fillText(b.title, PAD, top + 14);
      ctx.textBaseline = 'alphabetic';
      b.rows.forEach((r, i) => {
        const gy = top + 34 + i * 64;
        roundRect(ctx, PAD, gy, innerW, 54, 14);
        ctx.fillStyle = i % 2 ? 'rgba(255,255,255,0.03)' : 'rgba(255,255,255,0.05)';
        ctx.fill();
        ctx.font = `600 20px ${SANS_FONT}`;
        ctx.fillStyle = '#E7EEF6';
        const title = wrapText(ctx, r.title, 360, 1)[0] || r.title;
        ctx.fillText(title, PAD + 20, gy + 24);
        ctx.font = `15px ${SANS_FONT}`;
        ctx.fillStyle = 'rgba(200,212,228,0.62)';
        ctx.fillText([r.game, r.meta].filter(Boolean).join(' · '), PAD + 20, gy + 43);
        ctx.font = `600 18px ${SANS_FONT}`;
        ctx.fillStyle = 'rgba(200,212,228,0.85)';
        ctx.fillText(r.line, PAD + 420, gy + 34);
        ctx.textAlign = 'right';
        if (r.points !== undefined) {
          ctx.font = `700 22px ${DISPLAY_FONT}`;
          ctx.fillStyle = accent;
          ctx.fillText(`${r.points} pts`, CARD_W - PAD - 22, gy + 34);
        } else {
          ctx.font = `700 22px ${DISPLAY_FONT}`;
          ctx.fillStyle = r.result === 'Win' ? accent : r.result === 'Loss' ? '#F27386' : '#E7EEF6';
          ctx.fillText(r.result, CARD_W - PAD - 22, gy + 34);
        }
        ctx.textAlign = 'left';
      });
      y += b.h;
      continue;
    }

    if (b.type === 'note') {
      ctx.strokeStyle = 'rgba(255,255,255,0.08)';
      ctx.lineWidth = 1.5;
      ctx.beginPath();
      ctx.moveTo(PAD, top + 12);
      ctx.lineTo(CARD_W - PAD, top + 12);
      ctx.stroke();
      ctx.font = `17px ${SANS_FONT}`;
      ctx.fillStyle = 'rgba(180,194,212,0.72)';
      let ny = top + 44;
      for (const line of noteLines) { ctx.fillText(line, PAD, ny); ny += 26; }
      if (opts.branding) {
        ctx.textAlign = 'right';
        ctx.font = `600 16px ${SANS_FONT}`;
        ctx.fillStyle = rgba(accent, 0.9);
        ctx.fillText(`Made with NEXUS  ·  ${fmtDate(model.generatedAt || new Date())}`, CARD_W - PAD, ny + 14);
        ctx.textAlign = 'left';
      }
      y += b.h;
      continue;
    }
    y += b.h || 0;
  }
  return canvas;
}

// ---------- Shared share modal ----------
const SHARE_OPTS_KEY = 'nexus_share_opts_v1';

function loadShareOptions() {
  const saved = {};
  try {
    const raw = JSON.parse(localStorage.getItem(SHARE_OPTS_KEY) || '{}');
    if (raw && typeof raw === 'object' && !Array.isArray(raw)) {
      for (const [key, value] of Object.entries(raw)) {
        if (typeof value === 'boolean') saved[key] = value;
      }
    }
  } catch { }
  return saved;
}

function saveShareOptions(opts) {
  try {
    const saved = loadShareOptions();
    for (const [key, value] of Object.entries(opts || {})) {
      if (typeof value !== 'boolean') continue;
      // Do not remember the temporary player/avatar off state that Private mode applies.
      if (opts.private === true && (key === 'player' || key === 'avatar')) continue;
      saved[key] = value;
    }
    localStorage.setItem(SHARE_OPTS_KEY, JSON.stringify(saved));
  } catch { }
}

function openCardModal({ model, title, kindsMeta, optionsList, defaultName }) {
  const defaults = (Array.isArray(optionsList) && optionsList.find((x) => x && typeof x === 'object' && !Array.isArray(x))) || {};
  const opts = { ...defaults };
  const optionDefs = Array.isArray(kindsMeta?.options) ? kindsMeta.options : [];
  const saved = loadShareOptions();
  for (const [key] of optionDefs) {
    if (typeof saved[key] === 'boolean') opts[key] = saved[key];
  }
  const slug = (v) => String(v || 'nexus').toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-+|-+$/g, '').slice(0, 32) || 'nexus';

  openModal({
    title,
    size: 'xwide',
    bodyHtml: `
      <div class="share-layout">
        <div class="share-preview-col">
          <div class="share-preview-wrap"><canvas id="share-preview" class="share-canvas"></canvas></div>
          <div class="share-preview-note">${icon('shield', 14)}<span>Only your name, picture and stats are included. Turn on Private mode to hide your name and picture. Local file paths and private data are never added.</span></div>
        </div>
        <div class="share-controls stack-12">
          <div>
            <div class="eyebrow" style="margin-bottom:8px">Include</div>
            <div class="share-checks" id="share-opts"></div>
          </div>
          <div class="field-hint">PNG images are 1200 px wide. Save the file or copy it and paste it anywhere.</div>
        </div>
      </div>
    `,
    footerHtml: `
      <button class="btn btn-ghost" id="share-close" type="button">Close</button>
      <button class="btn" id="share-copy" type="button">${icon('copy', 14)}<span>Copy PNG</span></button>
      <button class="btn btn-primary" id="share-save" type="button">${icon('download', 14)}<span>Save PNG</span></button>
    `,
    onMount: (el, close) => {
      const canvas = el.querySelector('#share-preview');
      const optsEl = el.querySelector('#share-opts');
      let token = 0;

      const refreshPreview = async () => {
        const my = ++token;
        try {
          const rendered = await renderShareCanvas(model, opts);
          if (my !== token) return;
          canvas.width = rendered.width;
          canvas.height = rendered.height;
          canvas.getContext('2d').drawImage(rendered, 0, 0);
        } catch (err) {
          toast(`Preview failed: ${err.message}`, 'error');
        }
      };

      optsEl.innerHTML = optionDefs.map(([key, label]) => `
        <label class="share-check" data-opt-row="${key}"><input type="checkbox" data-opt="${key}" ${opts[key] ? 'checked' : ''} /><span>${esc(label)}</span></label>
      `).join('');

      const playerCb = optsEl.querySelector('[data-opt="player"]');
      const avatarCb = optsEl.querySelector('[data-opt="avatar"]');
      const privateCb = optsEl.querySelector('[data-opt="private"]');
      let beforePrivate = {
        player: opts.player !== false,
        avatar: opts.avatar !== false
      };

      const setDisabled = (cb, disabled) => {
        if (!cb) return;
        cb.disabled = disabled;
        cb.closest('.share-check')?.classList.toggle('is-disabled', disabled);
      };

      const applyPrivateState = () => {
        const isPrivate = Boolean(opts.private);
        if (isPrivate) {
          opts.player = false;
          opts.avatar = false;
          if (playerCb) playerCb.checked = false;
          if (avatarCb) avatarCb.checked = false;
        } else if (playerCb || avatarCb) {
          opts.player = beforePrivate.player;
          opts.avatar = beforePrivate.avatar;
          if (playerCb) playerCb.checked = beforePrivate.player;
          if (avatarCb) avatarCb.checked = beforePrivate.avatar;
        }
        setDisabled(playerCb, isPrivate);
        setDisabled(avatarCb, isPrivate);
      };
      applyPrivateState();

      optsEl.querySelectorAll('[data-opt]').forEach((cb) => {
        cb.addEventListener('change', async () => {
          const key = cb.dataset.opt;
          if (key === 'private') {
            if (cb.checked) {
              // Remember the player/avatar choices so unchecking Private restores them.
              beforePrivate = {
                player: playerCb ? playerCb.checked : opts.player !== false,
                avatar: avatarCb ? avatarCb.checked : opts.avatar !== false
              };
            }
            opts.private = cb.checked;
            applyPrivateState();
            saveShareOptions(opts);
            await refreshPreview();
            return;
          }
          opts[key] = cb.checked;
          saveShareOptions(opts);
          await refreshPreview();
        });
      });
      if (privateCb) privateCb.checked = Boolean(opts.private);
      refreshPreview();

      const pngData = () => canvas.toDataURL('image/png');
      el.querySelector('#share-close').addEventListener('click', close);
      el.querySelector('#share-save').addEventListener('click', async () => {
        try {
          const res = await invoke('dialog:savePng', { data: pngData(), defaultName: defaultName() });
          if (res?.ok) toast(`PNG saved to ${res.path}`, 'ok');
        } catch (err) { toast(err.message, 'error'); }
      });
      el.querySelector('#share-copy').addEventListener('click', async () => {
        try {
          const res = await invoke('clipboard:copyPng', { data: pngData() });
          if (res?.ok) toast('PNG copied to clipboard. Paste it in Discord, X or anywhere.', 'ok');
          else toast(res?.message || 'Could not copy the image.', 'error');
        } catch (err) { toast(err.message, 'error'); }
      });
    }
  });
}

export function openSessionShareModal({ profile, session, matches, tracked }) {
  const model = buildSessionShareModel(profile, session, matches, tracked);
  const slug = String(model.session?.name || 'session').toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-+|-+$/g, '').slice(0, 32) || 'session';
  openCardModal({
    model,
    title: 'Share Session Image',
    kindsMeta: { options: [['player', 'Player name'], ['avatar', 'Avatar picture'], ['stats', 'Session stat tiles'], ['games', 'Match list'], ['branding', 'NEXUS branding'], ['private', 'Private mode (hide name and avatar)']] },
    optionsList: [null, null, { player: true, avatar: true, stats: true, games: true, branding: true, private: false }],
    defaultName: () => `NEXUS-session-${slug}.png`
  });
}

export function openComparisonShareModal({ profile, result }) {
  const model = buildComparisonShareModel(profile, result);
  const slug = `${model.labelA || 'a'}-vs-${model.labelB || 'b'}`
    .toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-+|-+$/g, '').slice(0, 32) || 'comparison';
  openCardModal({
    model,
    title: 'Share Comparison Image',
    kindsMeta: { options: [['player', 'Player name'], ['avatar', 'Avatar picture'], ['branding', 'NEXUS branding'], ['private', 'Private mode (hide name and avatar)']] },
    optionsList: [null, null, { player: true, avatar: true, branding: true, private: false }],
    defaultName: () => `NEXUS-comparison-${slug}.png`
  });
}
