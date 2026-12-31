// Share cards as PNG / HTML: sessions and tournament results, real stats only.
// Never includes local file paths or private data: only name, avatar and match stats.
import { invoke } from './bridge.js';
import { icon } from './icons.js';
import { esc, toast, openModal } from './ui.js';
import { accentColor, accent2Color } from './customization.js';

export const OWNER = {
  name: 'giupyyy',
  discord: 'https://discord.gg/y7Up9gkAuK',
  github: 'https://github.com/giupyyy'
};

const GAME_NAMES = {
  fortnite: 'Fortnite', valorant: 'Valorant', cs2: 'Counter-Strike 2',
  lol: 'League of Legends', dota2: 'Dota 2', pubg: 'PUBG: Battlegrounds'
};

export function gameLabel(id) { return GAME_NAMES[id] || (id ? String(id) : 'Game'); }

export function computeTournamentRows(tournaments, matches) {
  const list = Array.isArray(tournaments) ? tournaments : [];
  const matchList = Array.isArray(matches) ? matches : [];
  return list
    .filter((t) => t && Number(t.matchCount) > 0)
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
    model = {
      games: archived.length,
      wins,
      losses: decided.length - wins,
      decided: decided.length,
      winRate: decided.length ? (wins / decided.length) * 100 : null,
      kd: null,
      kills: avg(archived, (m) => m.eliminations),
      deaths: null,
      damage: avg(archived, (m) => m.damageDealt),
      placement: avg(decided, (m) => m.placement),
      gameNames: 'Fortnite',
      rows: archived.slice(0, 6).map((m) => ({
        title: m.label || 'Game',
        game: 'Fortnite',
        meta: [m.dropSpot, m.mode].filter(Boolean).join(' · '),
        result: has(m.placement) ? `#${m.placement}` : 'N/A',
        line: [has(m.eliminations) ? `${m.eliminations} elims` : 'elims N/A', has(m.assists) ? `${m.assists} assists` : ''].filter(Boolean).join(' · ')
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
    statsNote: 'Stats come from matches saved by NEXUS Auto Tracking. Missing values show N/A.',
    generatedAt: new Date()
  };
}

export function buildTournamentShareModel(profile, tournamentRow) {
  const p = profile || {};
  return {
    kind: 'tournament',
    title: (p.displayName || '').trim() || 'NEXUS Player',
    avatar: p.avatarDataUrl || '',
    tournament: tournamentRow,
    statsNote: 'Points are calculated by NEXUS from your tournament scoring rules and the placement and elimination values entered by hand.',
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

export async function renderShareCanvas(model, options = {}) {
  const opts = { player: true, avatar: true, games: true, branding: true, ...options };
  const accent = safeAccent();
  const accent2 = safeAccent2();
  const avatarImg = opts.avatar && model.avatar ? await loadImage(model.avatar) : null;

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
    blocks.push({ type: 'player', h: 78 });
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
    blocks.push({ type: 'tiles', tiles, h: 36 + rows * 124 + (rows - 1) * 14 });
    if (opts.games && s.rows.length) {
      blocks.push({ type: 'rows', title: 'MATCHES', rows: s.rows, h: 42 + s.rows.length * 64 + 10 });
    }
  } else {
    nameLines = wrapText(ctx, t.name || 'Tournament', innerW, 2);
    blocks.push({ type: 'player', h: 78 });
    blocks.push({ type: 'sessionTitle', nameLines, h: nameLines.length * 60 + 44, meta: [t.format, t.region, t.eventDate, t.status ? String(t.status).toUpperCase() : ''].filter(Boolean).join('  ·  ') });
    const tiles = [
      ['Points', Number(t.points || 0).toLocaleString('en-US')],
      ['Games', String(t.games || 0)],
      ['Eliminations', String(t.elims || 0)],
      ['Wins', String(t.wins || 0)],
      ['Avg Placement', t.avgPlacement === null || t.avgPlacement === undefined ? 'N/A' : `#${Number(t.avgPlacement).toFixed(1)}`]
    ];
    const rows = Math.ceil(tiles.length / 4);
    blocks.push({ type: 'tiles', tiles, h: 36 + rows * 124 + (rows - 1) * 14 });
    if (opts.games && t.topGames && t.topGames.length) {
      blocks.push({
        type: 'rows', title: 'TOP GAMES',
        rows: t.topGames.map((g) => ({
          title: g.label,
          game: 'Fortnite',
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

// ---------- Standalone HTML writer ----------
export function buildShareHtml(model, options = {}) {
  const opts = { player: true, avatar: true, games: true, branding: true, ...options };
  const accent = safeAccent();
  const accent2 = safeAccent2();
  const isSession = model.kind === 'session';
  const s = model.session || {};
  const t = model.tournament || {};
  const heading = isSession ? (s.name || 'Session') : (t.name || 'Tournament');
  const meta = isSession
    ? [s.mode, s.dateLabel, s.gameNames].filter(Boolean).join(' · ')
    : [t.format, t.region, t.eventDate, t.status ? String(t.status).toUpperCase() : ''].filter(Boolean).join(' · ');
  const tiles = isSession
    ? [
        ['Games', String(s.games ?? 0)], ['Record', s.decided > 0 ? `${s.wins}W – ${s.losses}L` : 'N/A'],
        ['K/D', s.kd === null ? 'N/A' : Number(s.kd).toFixed(2)], ['Avg Kills', fmtNum(s.kills, 1)],
        ['Avg Deaths', fmtNum(s.deaths, 1)], ['Avg Damage', fmtNum(s.damage, 0)],
        ['Win Rate', s.winRate === null ? 'N/A' : `${Math.round(s.winRate)}%`],
        ['Avg Placement', s.placement === null ? 'N/A' : `#${Number(s.placement).toFixed(1)}`]
      ]
    : [
        ['Points', Number(t.points || 0).toLocaleString('en-US')], ['Games', String(t.games || 0)],
        ['Eliminations', String(t.elims || 0)], ['Wins', String(t.wins || 0)],
        ['Avg Placement', t.avgPlacement === null || t.avgPlacement === undefined ? 'N/A' : `#${Number(t.avgPlacement).toFixed(1)}`]
      ];
  const rows = isSession ? (s.rows || []) : (t.topGames || []).map((g) => ({
    title: g.label, game: 'Fortnite', meta: '',
    result: g.placement !== null ? `#${g.placement}` : 'N/A',
    line: g.eliminations !== null ? `${g.eliminations} elims` : 'elims N/A',
    points: g.points
  }));
  const avatarHtml = opts.avatar && model.avatar && /^data:image\/(png|jpeg|jpg|webp);base64,/i.test(model.avatar)
    ? `<img class="avatar" src="${esc(model.avatar)}" alt="" />`
    : `<div class="avatar avatar-fallback">${esc(initials(model.title))}</div>`;

  return `<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8" />
<meta name="viewport" content="width=device-width, initial-scale=1" />
<title>${esc(heading)} · NEXUS</title>
<style>
  :root { --accent: ${accent}; --accent2: ${accent2}; }
  * { box-sizing: border-box; }
  html, body { margin: 0; padding: 0; }
  body { min-height: 100vh; display: grid; place-items: center; padding: 32px 16px; background: #07090D; color: #F1F5F9; font-family: "Segoe UI Variable Text", "Segoe UI", system-ui, -apple-system, sans-serif; line-height: 1.5; }
  .card { width: 100%; max-width: 860px; padding: 44px; border-radius: 28px; border: 1px solid rgba(255,255,255,0.10); background: radial-gradient(620px 300px at 88% -8%, color-mix(in srgb, var(--accent) 22%, transparent), transparent 70%), radial-gradient(520px 280px at 4% 108%, color-mix(in srgb, var(--accent2) 16%, transparent), transparent 70%), #0B0E14; box-shadow: 0 30px 80px rgba(0,0,0,0.55); }
  .brand { display: flex; align-items: center; justify-content: space-between; gap: 12px; padding-bottom: 18px; margin-bottom: 28px; border-bottom: 1px solid rgba(255,255,255,0.08); font-size: 12px; letter-spacing: 0.14em; text-transform: uppercase; }
  .brand strong { font-family: "Segoe UI Variable Display", "Bahnschrift", "Segoe UI", sans-serif; font-size: 20px; letter-spacing: 0.12em; color: #F6F8FB; }
  .brand span { color: var(--accent); font-weight: 600; }
  .player { display: flex; align-items: center; gap: 18px; margin-bottom: 16px; }
  .avatar { width: 68px; height: 68px; border-radius: 50%; object-fit: cover; border: 3px solid var(--accent); flex-shrink: 0; background: #151B24; }
  .avatar-fallback { display: grid; place-items: center; font-family: "Segoe UI Variable Display", "Bahnschrift", "Segoe UI", sans-serif; font-size: 24px; font-weight: 800; color: #F4F7FA; background: linear-gradient(135deg, color-mix(in srgb, var(--accent) 35%, #111), color-mix(in srgb, var(--accent2) 30%, #111)); }
  .player-name { font-weight: 600; font-size: 19px; color: #E7EEF6; }
  h1 { margin: 0; font-family: "Segoe UI Variable Display", "Bahnschrift", "Segoe UI", sans-serif; font-size: clamp(28px, 5vw, 42px); line-height: 1.1; letter-spacing: -0.01em; color: #F6F8FB; }
  .meta { margin-top: 8px; color: var(--accent); font-weight: 600; font-size: 16px; }
  h2 { margin: 30px 0 12px; font-size: 11.5px; letter-spacing: 0.12em; text-transform: uppercase; color: rgba(200,212,228,0.65); font-weight: 700; }
  .tiles { display: grid; grid-template-columns: repeat(auto-fit, minmax(150px, 1fr)); gap: 12px; margin-top: 24px; }
  .tile { padding: 16px 18px; border-radius: 16px; border: 1px solid rgba(255,255,255,0.08); background: rgba(255,255,255,0.045); }
  .tile-label { font-size: 11px; letter-spacing: 0.08em; text-transform: uppercase; color: rgba(200,212,228,0.65); font-weight: 600; }
  .tile-value { margin-top: 6px; font-family: "Segoe UI Variable Display", "Bahnschrift", "Segoe UI", sans-serif; font-size: 28px; font-weight: 700; color: var(--accent); }
  .tile:nth-child(2n) .tile-value { color: var(--accent2); }
  .rows { display: flex; flex-direction: column; gap: 10px; }
  .row { display: flex; align-items: center; justify-content: space-between; gap: 16px; padding: 14px 18px; border-radius: 14px; border: 1px solid rgba(255,255,255,0.08); background: rgba(255,255,255,0.045); }
  .row-title { font-weight: 700; font-size: 16px; color: #F1F5F9; }
  .row-meta { margin-top: 2px; font-size: 12.5px; color: rgba(200,212,228,0.7); }
  .row-side { text-align: right; font-size: 13px; color: rgba(200,212,228,0.8); white-space: nowrap; }
  .row-side strong { display: block; font-family: "Segoe UI Variable Display", "Bahnschrift", "Segoe UI", sans-serif; font-size: 20px; color: var(--accent); }
  footer { margin-top: 30px; padding-top: 16px; border-top: 1px solid rgba(255,255,255,0.08); display: flex; justify-content: space-between; gap: 16px; flex-wrap: wrap; font-size: 12px; color: rgba(180,194,212,0.72); }
  footer strong { color: var(--accent); font-family: "Segoe UI Variable Display", "Bahnschrift", "Segoe UI", sans-serif; letter-spacing: 0.04em; }
</style>
</head>
<body>
  <main class="card">
    <div class="brand"><strong>NEXUS</strong>${opts.branding ? `<span>${isSession ? 'Session result' : 'Tournament result'}</span>` : ''}</div>
    ${opts.player ? `<div class="player">${avatarHtml}<div class="player-name">${esc(model.title)}</div></div>` : ''}
    <h1>${esc(heading)}</h1>
    <div class="meta">${esc(meta)}</div>
    <div class="tiles">${tiles.map(([label, value]) => `<div class="tile"><div class="tile-label">${esc(label)}</div><div class="tile-value">${esc(value)}</div></div>`).join('')}</div>
    ${opts.games && rows.length ? `<h2>${isSession ? 'Matches' : 'Top games'}</h2><div class="rows">${rows.map((r) => `<div class="row"><div><div class="row-title">${esc([r.game, r.title].filter(Boolean).join(' · '))}</div><div class="row-meta">${esc([r.meta, r.line].filter(Boolean).join(' · '))}</div></div><div class="row-side"><strong>${esc(r.points !== undefined ? `${r.points} pts` : r.result)}</strong></div></div>`).join('')}</div>` : ''}
    <footer>
      <span>${esc(model.statsNote || '')}</span>
      ${opts.branding ? `<strong>NEXUS · ${esc(fmtDate(model.generatedAt || new Date()))}</strong>` : ''}
    </footer>
  </main>
</body>
</html>
`;
}

// ---------- Shared share modal ----------
function openCardModal({ model, title, kindsMeta, optionsList, defaultName }) {
  const defaults = (Array.isArray(optionsList) && optionsList.find((x) => x && typeof x === 'object' && !Array.isArray(x))) || {};
  const opts = { ...defaults };
  const slug = (v) => String(v || 'nexus').toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-+|-+$/g, '').slice(0, 32) || 'nexus';

  openModal({
    title,
    size: 'xwide',
    bodyHtml: `
      <div class="share-layout">
        <div class="share-preview-col">
          <div class="share-preview-wrap"><canvas id="share-preview" class="share-canvas"></canvas></div>
          <div class="share-preview-note">${icon('shield', 14)}<span>Only your name, picture and real stats are included. Local file paths and private data are never added.</span></div>
        </div>
        <div class="share-controls stack-12">
          <div>
            <div class="eyebrow" style="margin-bottom:8px">Include</div>
            <div class="share-checks" id="share-opts"></div>
          </div>
          <div class="field-hint">PNG images are 1200 px wide. The HTML file works on its own — put it online or send it as one file.</div>
        </div>
      </div>
    `,
    footerHtml: `
      <button class="btn btn-ghost" id="share-close" type="button">Close</button>
      <button class="btn" id="share-html" type="button">${icon('download', 14)}<span>Save HTML</span></button>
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

      optsEl.innerHTML = kindsMeta.options.map(([key, label]) => `
        <label class="share-check"><input type="checkbox" data-opt="${key}" ${opts[key] ? 'checked' : ''} /><span>${esc(label)}</span></label>
      `).join('');
      optsEl.querySelectorAll('[data-opt]').forEach((cb) => {
        cb.addEventListener('change', async () => {
          opts[cb.dataset.opt] = cb.checked;
          await refreshPreview();
        });
      });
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
      el.querySelector('#share-html').addEventListener('click', async () => {
        try {
          const html = buildShareHtml(model, opts);
          const res = await invoke('dialog:saveHtml', { html, defaultName: defaultName().replace(/\.png$/i, '.html') });
          if (res?.ok) toast(`HTML page saved to ${res.path}`, 'ok');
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
    kindsMeta: { options: [['player', 'Player name'], ['avatar', 'Avatar picture'], ['games', 'Match list'], ['branding', 'NEXUS branding']] },
    optionsList: [null, null, { player: true, avatar: true, games: true, branding: true }],
    defaultName: () => `NEXUS-session-${slug}.png`
  });
}

export function openTournamentShareModal({ profile, matches, tournaments, tournamentId = null }) {
  const rows = computeTournamentRows(tournaments, matches);
  if (rows.length === 0) {
    toast('Link matches with stats to a tournament first.', 'warn');
    return;
  }
  const row = rows.find((r) => r.id === tournamentId) || rows[0];
  const model = buildTournamentShareModel(profile, row);
  const slug = String(row.name || 'tournament').toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-+|-+$/g, '').slice(0, 32) || 'tournament';
  openCardModal({
    model,
    title: 'Share Tournament Image',
    kindsMeta: { options: [['player', 'Player name'], ['avatar', 'Avatar picture'], ['games', 'Top games'], ['branding', 'NEXUS branding']] },
    optionsList: [null, null, { player: true, avatar: true, games: true, branding: true }],
    defaultName: () => `NEXUS-tournament-${slug}.png`
  });
}
