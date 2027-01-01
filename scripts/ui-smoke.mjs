// NEXUS UI smoke test. Drives the published app through the WebView2 DevTools protocol.
// It runs with a temporary data folder (NEXUS_DATA_DIR), so real user data is never touched.
// Usage: bun scripts/ui-smoke.mjs [path-to-NEXUS.exe]
import { Database } from 'bun:sqlite';
import { mkdtempSync, rmSync, existsSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, resolve } from 'node:path';

const exe = resolve(process.argv[2] || 'publish/NEXUS/NEXUS.exe');
if (!existsSync(exe)) { console.error(`NEXUS.exe not found at ${exe}. Publish first.`); process.exit(2); }
if (process.platform !== 'win32') { console.error('This smoke test runs on Windows only.'); process.exit(2); }

const port = 9300 + Math.floor(Math.random() * 300);
const dataDir = mkdtempSync(join(tmpdir(), 'nexus-ui-smoke-'));
const checks = [];
const errors = [];
let app = null;
let ws = null;

const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const check = (name, ok, detail = '') => {
  checks.push({ name, ok: Boolean(ok), detail: String(detail).slice(0, 220) });
  console.log(`${ok ? 'PASS' : 'FAIL'}  ${name}${detail ? `  — ${detail}` : ''}`);
};

let msgId = 1;
const pending = new Map();
function connect(url) {
  return new Promise((res, rej) => {
    const sock = new WebSocket(url);
    sock.onopen = () => res(sock);
    sock.onerror = (e) => rej(new Error('CDP WebSocket error'));
    sock.onmessage = (ev) => {
      let m;
      try { m = JSON.parse(ev.data); } catch { return; }
      if (m.id && pending.has(m.id)) {
        const { resolve, reject } = pending.get(m.id);
        pending.delete(m.id);
        if (m.error) reject(new Error(m.error.message)); else resolve(m.result);
      } else if (m.method === 'Runtime.exceptionThrown') {
        const d = m.params?.exceptionDetails;
        errors.push(d?.exception?.description || d?.text || 'JS exception');
      } else if (m.method === 'Runtime.consoleAPICalled' && m.params?.type === 'error') {
        errors.push((m.params.args || []).map((a) => a.value ?? a.description ?? '').join(' '));
      }
    };
  });
}
function send(method, params = {}) {
  return new Promise((resolve, reject) => {
    const id = msgId++;
    pending.set(id, { resolve, reject });
    ws.send(JSON.stringify({ id, method, params }));
  });
}
async function evaluate(expression) {
  const r = await send('Runtime.evaluate', { expression, returnByValue: true, awaitPromise: true });
  if (r.exceptionDetails) throw new Error(`eval failed: ${r.exceptionDetails.text} :: ${expression.slice(0, 120)}`);
  return r.result?.value;
}
async function waitFor(expr, timeoutMs = 6000, stepMs = 120) {
  const start = Date.now();
  while (Date.now() - start < timeoutMs) {
    try { if (await evaluate(expr)) return true; } catch { }
    await sleep(stepMs);
  }
  return false;
}
const click = (sel) => evaluate(`(() => { const el = document.querySelector(${JSON.stringify(sel)}); if (!el) return false; el.click(); return true; })()`);
const nav = async (route) => {
  await click(`.nav-item[data-nav="${route}"]`);
  await sleep(650);
};

async function main() {
  app = Bun.spawn([exe], {
    env: {
      ...process.env,
      NEXUS_DATA_DIR: dataDir,
      WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS: `--remote-debugging-port=${port}`
    },
    stdout: 'ignore', stderr: 'ignore'
  });

  // Wait for WebView2 debugging endpoint and app page.
  let targetUrl = null;
  for (let i = 0; i < 160 && !targetUrl; i++) {
    try {
      const list = await (await fetch(`http://127.0.0.1:${port}/json`)).json();
      const page = list.find((t) => t.type === 'page' && /index\.html|nexus\.local/.test(t.url || ''));
      if (page?.webSocketDebuggerUrl) targetUrl = page.webSocketDebuggerUrl;
    } catch { }
    if (!targetUrl) await sleep(150);
  }
  if (!targetUrl) throw new Error('WebView2 debugging endpoint did not appear. Is the WebView2 runtime installed?');

  ws = await connect(targetUrl);
  await send('Runtime.enable');
  await waitFor(`document.readyState === 'complete' && !!document.getElementById('view-root')`, 8000);
  await sleep(700);

  // 1. First-run tour is shown automatically and can be completed.
  const tourShown = await waitFor(`!!document.getElementById('tour-layer')`, 5000);
  check('First-run tour appears automatically', tourShown);
  let steps = 0;
  while ((await evaluate(`!!document.getElementById('tour-next')`)) && steps < 15) {
    await click('#tour-next');
    steps++;
    await sleep(160);
  }
  await sleep(500);
  check('Tour walks through all steps and closes', steps >= 5 && !(await evaluate(`!!document.getElementById('tour-layer')`)), `${steps} steps`);

  // 2. Tour completion is saved.
  await sleep(500);
  try {
    const db = new Database(join(dataDir, 'nexus.db'), { readonly: true });
    const row = db.query(`SELECT value FROM settings WHERE key = 'app_settings_v1'`).get();
    db.close();
    const saved = row ? JSON.parse(row.value) : {};
    check('Tour completion is saved in settings', saved.tourCompleted === true);
  } catch (err) {
    check('Tour completion is saved in settings', false, err.message);
  }

  // 2b. Dashboard is multi-game first and has no Weekly Goals.
  const dashState = await evaluate(`(() => {
    const root = document.getElementById('view-root');
    return {
      widgets: [...root.querySelectorAll('[data-widget]')].map((e) => e.dataset.widget),
      hasGoals: root.innerText.includes('Weekly Goals'),
      heroHasFortnite: (root.querySelector('.hero-card')?.innerText || '').includes('Fortnite'),
      hasTrackerBtn: !!document.getElementById('dash-open-tracker')
    };
  })()`);
  check('Dashboard defaults to multi-game widgets (no Weekly Goals)',
    JSON.stringify(dashState.widgets) === JSON.stringify(['hero', 'games', 'recentMatches', 'telemetry', 'trackingStatus']) && !dashState.hasGoals && !dashState.heroHasFortnite && dashState.hasTrackerBtn,
    JSON.stringify(dashState));

  // 2b-2. Sidebar order: Info sits directly below Settings, with no pinned bottom button.
  const sidebarOrder = await evaluate(`(() => {
    const items = [...document.querySelectorAll('#sidebar-nav .nav-item')].map(e => e.dataset.nav);
    return {
      items,
      settingsIdx: items.indexOf('settings'),
      infoIdx: items.indexOf('info'),
      pinned: !!document.getElementById('sidebar-info-btn'),
      infoInNav: !!document.querySelector('#sidebar-nav .nav-item[data-nav="info"]')
    };
  })()`);
  check('Info nav item sits directly below Settings',
    sidebarOrder.settingsIdx >= 0 && sidebarOrder.infoIdx === sidebarOrder.settingsIdx + 1 && sidebarOrder.infoIdx === sidebarOrder.items.length - 1 && !sidebarOrder.pinned && sidebarOrder.infoInNav,
    JSON.stringify(sidebarOrder));

  // 2c. Maximized window stays inside the desktop work area (taskbar not covered).
  await click('#win-max');
  await sleep(800);
  const maxState = await evaluate(`({ outer: window.outerHeight, inner: window.innerHeight, avail: screen.availHeight, screenH: screen.height })`);
  check('Maximized window fits inside the desktop work area', maxState.outer > 0 && maxState.outer <= maxState.avail + 2, JSON.stringify(maxState));
  await click('#win-max');
  await sleep(700);

  // 3. Light theme quick toggle.
  await click('#topbar-theme-btn');
  await sleep(500);
  const lightOn = await evaluate(`document.documentElement.dataset.themeLight === '1'`);
  await click('#topbar-theme-btn');
  await sleep(500);
  const lightOff = await evaluate(`document.documentElement.dataset.themeLight === '0'`);
  check('Light theme toggles on and back off', lightOn && lightOff, `on=${lightOn} off=${lightOff}`);

  // 4. Customization: per-effect animation controls + wallpaper gallery.
  await nav('customization');
  await sleep(400);
  const animCount = await evaluate(`document.querySelectorAll('[data-anim]').length`);
  check('Per-animation effect controls exist', animCount === 5, `${animCount} controls`);
  await evaluate(`(() => { const cb = document.querySelector('[data-anim="animPulse"]'); if (cb) cb.click(); })()`);
  await sleep(350);
  const pulseOff = await evaluate(`document.body.classList.contains('fx-no-pulse')`);
  await evaluate(`(() => { const cb = document.querySelector('[data-anim="animPulse"]'); if (cb) cb.click(); })()`);
  await sleep(350);
  const pulseOn = await evaluate(`!document.body.classList.contains('fx-no-pulse')`);
  check('Animation effect switch works and persists live', pulseOff && pulseOn);
  await waitFor(`document.querySelectorAll('#cust-wallpapers .wallpaper-card').length >= 6`, 4000);
  const wallCount = await evaluate(`document.querySelectorAll('#cust-wallpapers .wallpaper-card').length`);
  check('Wallpaper gallery lists bundled wallpapers', wallCount >= 6, `${wallCount} wallpapers`);
  await click('#cust-wallpapers .wallpaper-card');
  await sleep(700);
  const bgApplied = await evaluate(`document.body.classList.contains('has-bg-image') && (document.getElementById('ambient-bg')?.style.backgroundImage || '').includes('nexus-media.local/bg')`);
  check('Clicking a gallery wallpaper applies as background', bgApplied);
  const wallPreview = await evaluate(`(() => { const img = document.querySelector('#cust-wallpapers .wallpaper-card img'); return img ? img.complete && img.naturalWidth > 0 : false; })()`);
  check('Wallpaper previews load', wallPreview);

  const custAppearance = await evaluate(`({
    sidebarTab: !!document.querySelector('[data-tab="sidebar"]'),
    goals: (document.querySelector('.np-app')?.innerText || '').includes('Weekly Goals'),
    previewGames: (document.querySelector('.np-app')?.innerText || '').includes('Your Games'),
    ranges: document.querySelectorAll('.cust-range').length,
    rangeHeight: Math.round(parseFloat(getComputedStyle(document.querySelector('.cust-range') || document.body).height))
  })`);
  check('Customization preview is game-neutral and sliders are styled', !custAppearance.sidebarTab && !custAppearance.goals && custAppearance.previewGames && custAppearance.ranges === 5 && custAppearance.rangeHeight >= 20, JSON.stringify(custAppearance));

  await click('[data-tab="layout"]');
  await sleep(500);
  const studio = await evaluate(`({
    cards: document.querySelectorAll('.widget-card').length,
    mockWidgets: document.querySelectorAll('.dash-mock-w').length,
    hasGoalCard: !!document.querySelector('[data-widget-row="goals"]'),
    mock: !!document.querySelector('.dash-mock'),
    sidebarTab: !!document.querySelector('[data-tab="sidebar"]'),
    arrows: document.querySelectorAll('[data-w-up], [data-w-down], .widget-move').length,
    hideBtns: document.querySelectorAll('.dash-mock-w [data-w-hide]').length,
    addBtn: !!document.getElementById('cust-add-widget')
  })`);
  check('Layout studio has draggable preview widgets, minus buttons and Add widget (no arrows)',
    studio.cards === 9 && studio.mockWidgets === 5 && studio.hideBtns === 5 && studio.addBtn && studio.arrows === 0 && !studio.hasGoalCard && studio.mock && !studio.sidebarTab,
    JSON.stringify(studio));
  const studioCols = await evaluate(`(() => {
    const ed = document.querySelector('.layout-editor-card')?.getBoundingClientRect();
    const pv = document.querySelector('.layout-preview-col')?.getBoundingClientRect();
    return { editor: Math.round(ed?.width || 0), preview: Math.round(pv?.width || 0) };
  })()`);
  check('Layout editor column is much smaller than the live preview', studioCols.editor > 0 && studioCols.preview >= studioCols.editor * 1.8, JSON.stringify(studioCols));

  await evaluate(`document.querySelector('[data-w-vis="hero"]')?.click()`);
  await sleep(600);
  const hiddenMock = await evaluate(`document.querySelectorAll('.dash-mock-w').length`);
  await evaluate(`document.querySelector('[data-w-vis="hero"]')?.click()`);
  await sleep(600);
  const shownMock = await evaluate(`document.querySelectorAll('.dash-mock-w').length`);
  check('Layout studio visibility updates the live preview', hiddenMock === 4 && shownMock === 5, `${hiddenMock} -> ${shownMock}`);

  // Minus button on a preview widget hides it; Add widget adds it back.
  await evaluate(`document.querySelector('[data-w-hide="hero"]')?.click()`);
  await sleep(600);
  const hiddenByMinus = await evaluate(`({ mock: document.querySelectorAll('.dash-mock-w').length, rowHidden: document.querySelector('[data-widget-row="hero"]')?.classList.contains('is-hidden'), heroSwitch: document.querySelector('[data-w-vis="hero"]')?.checked })`);
  await click('#cust-add-widget');
  await sleep(350);
  const addModal = await evaluate(`({ open: /Add Widget/i.test(document.querySelector('#modal-container .modal-title')?.textContent || ''), rows: document.querySelectorAll('#add-widget-list [data-w-add]').length, heroRow: !!document.querySelector('#add-widget-list [data-w-add="hero"]') })`);
  await click('#add-widget-list [data-w-add="hero"]');
  await sleep(600);
  const addedBack = await evaluate(`({ mock: document.querySelectorAll('.dash-mock-w').length, hiddenRows: document.querySelectorAll('#add-widget-list [data-w-add]').length, heroShown: document.querySelector('[data-w-vis="hero"]')?.checked })`);
  await click('#add-widget-close');
  await sleep(300);
  check('Minus hides a preview widget and Add widget adds it back',
    hiddenByMinus.mock === 4 && hiddenByMinus.rowHidden && hiddenByMinus.heroSwitch === false && addModal.open && addModal.rows === 5 && addModal.heroRow && addedBack.mock === 5 && addedBack.hiddenRows === 4 && addedBack.heroShown === true,
    JSON.stringify({ hiddenByMinus, addModal, addedBack }));

  // Drag a preview widget onto another to reorder; the dashboard follows the new order.
  const dragResult = await evaluate(`(() => {
    const grid = document.querySelector('.dash-mock-grid');
    const items = [...grid.querySelectorAll('.dash-mock-w')];
    const before = items.map((n) => n.dataset.widgetId);
    const src = items[0];
    const dst = items[2];
    const sr = src.getBoundingClientRect();
    const dr = dst.getBoundingClientRect();
    const sx = sr.left + 20, sy = sr.top + 10;
    const ex = dr.right - 4, ey = dr.bottom - 4;
    const fire = (target, type, x, y) => target.dispatchEvent(new PointerEvent(type, { bubbles: true, cancelable: true, clientX: x, clientY: y, button: 0, buttons: 1, pointerId: 1, pointerType: 'mouse', isPrimary: true }));
    fire(src, 'pointerdown', sx, sy);
    fire(window, 'pointermove', sx + 12, sy + 12);
    fire(window, 'pointermove', ex, ey);
    fire(window, 'pointerup', ex, ey);
    return { before, after: [...grid.querySelectorAll('.dash-mock-w')].map((n) => n.dataset.widgetId) };
  })()`);
  await sleep(800);
  const afterDrag = await evaluate(`({ preview: [...document.querySelectorAll('.dash-mock-w')].map((n) => n.dataset.widgetId), ghost: document.querySelectorAll('.mock-drag-ghost').length })`);
  check('Dragging a preview widget moves it',
    dragResult.before.join(',') === 'hero,games,recentMatches,telemetry,trackingStatus' && dragResult.after.join(',') === 'games,recentMatches,hero,telemetry,trackingStatus' && afterDrag.preview.join(',') === 'games,recentMatches,hero,telemetry,trackingStatus' && afterDrag.ghost === 0,
    JSON.stringify({ dragResult, afterDrag }));

  await click('#cust-open-dashboard');
  const dashboardFollowed = await waitFor(`document.querySelectorAll('#view-root [data-widget]').length === 5`, 5000);
  const dashOrder = await evaluate(`[...document.querySelectorAll('#view-root [data-widget]')].map((n) => n.dataset.widget)`);
  check('Dashboard uses the new widget order', dashboardFollowed && dashOrder.join(',') === 'games,recentMatches,hero,telemetry,trackingStatus', dashOrder.join(','));

  await nav('customization');
  await sleep(500);
  await click('[data-tab="layout"]');
  await sleep(500);
  await click('#cust-reset-layout');
  await sleep(700);
  const resetOrder = await evaluate(`[...document.querySelectorAll('.dash-mock-w')].map((n) => n.dataset.widgetId)`);
  check('Reset layout restores the default widget order', resetOrder.join(',') === 'hero,games,recentMatches,telemetry,trackingStatus', resetOrder.join(','));
  await click('[data-tab="appearance"]');
  await sleep(400);

  // 5. Seed temp DB with tracked matches (never the real DB).
  const db = new Database(join(dataDir, 'nexus.db'));
  db.exec('PRAGMA busy_timeout = 4000;');
  const now = Date.now();
  const games = [
    ['valorant', 'Ascent', 'Jett', 18, 12, 4, 2100, null, 1, 1900],
    ['valorant', 'Bind', 'Raze', 22, 10, 6, 2600, null, 1, 2100],
    ['valorant', 'Haven', 'Jett', 14, 14, 3, 1500, null, 0, 1800],
    ['cs2', 'Mirage', '', 20, 11, 5, 1700, null, 1, 2400],
    ['cs2', 'Inferno', '', 16, 15, 4, 1400, null, 0, 2300],
    ['fortnite', '', '', 5, 0, 0, 1300, 8, null, 1500]
  ];
  const H = 3600 * 1000;
  const insSes = db.prepare(`INSERT OR REPLACE INTO sessions
    (id, name, mode, started_at_utc, ended_at_utc, status, archive_path, notes, game, source)
    VALUES (?, ?, ?, ?, ?, 'completed', '', '', ?, ?)`);
  insSes.run('smoke-sess-val', 'Valorant · ranked session', 'Competitive', new Date(now - 3.5 * H).toISOString(), new Date(now - 0.5 * H).toISOString(), 'valorant', 'auto');
  insSes.run('smoke-sess-cs2', 'CS2 · premier session', 'Premier', new Date(now - 5.5 * H).toISOString(), new Date(now - 3.6 * H).toISOString(), 'cs2', 'auto');
  insSes.run('smoke-sess-fn', 'Fortnite · replay archive', 'Solo', new Date(now - 9 * H).toISOString(), new Date(now - 8.5 * H).toISOString(), 'fortnite', 'manual');
  insSes.run('smoke-sess-fn2', 'Fortnite · archived duo games', 'Duo', new Date(now - 11 * H).toISOString(), new Date(now - 10.5 * H).toISOString(), 'fortnite', 'manual');
  const ins = db.prepare(`INSERT OR REPLACE INTO tracked_matches
    (id, game, external_id, session_id, mode, map, agent, kills, deaths, assists, damage, placement, score, win, duration_seconds, started_at_utc, ended_at_utc, source, label, notes, corrected, created_at_utc, extra_json)
    VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, 'auto', ?, '', 0, ?, ?)`);
  const sessionFor = (i) => (i <= 2 ? 'smoke-sess-val' : i <= 4 ? 'smoke-sess-cs2' : null);
  games.forEach((g, i) => {
    const started = new Date(now - (i + 1) * H).toISOString();
    const extra = g[0] === 'valorant'
      ? { headshots: 6 + i, bodyshots: 28, legshots: 4, damageTaken: 1700 + i * 100, roundsWon: 13, roundsLost: 7 + i }
      : g[0] === 'cs2'
        ? { mvps: 3 + (i % 2), rounds: 22 + (i - 3) }
        : { accuracy: 31.5, players: 100 };
    ins.run(`smoke-${i}`, g[0], `ext-${i}`, sessionFor(i), 'Competitive', g[1], g[2], g[3], g[4], g[5], g[6], g[7], g[0] === 'valorant' ? 250 + i * 15 : null, g[8], g[9], started, started, `${g[1] || g[0]} game ${i + 1}`, new Date(now).toISOString(), JSON.stringify(extra));
  });
  // Manual replay-archive sessions (no tracked rows): Compare and Sessions must still include them.
  const insArch = db.prepare(`INSERT OR REPLACE INTO matches
    (id, session_id, tournament_id, game_number, label, original_file_name, original_file_path, archived_file_path, file_hash, file_size_bytes, recorded_at_utc, duration_seconds, changelist, is_encrypted, mode, placement, eliminations, deaths, assists, damage_dealt, damage_taken, drop_spot, tags, notes, created_at_utc)
    VALUES (?, ?, NULL, 1, 'Game 1', ?, '', '', ?, 0, ?, 600, NULL, 0, 'Solo', ?, ?, ?, ?, ?, NULL, 'Tilted', '', '', ?)`);
  const archivedCreated = new Date(now).toISOString();
  insArch.run('smoke-arch-fn-1', 'smoke-sess-fn', 'replay.replay', 'arch-smoke-fn-1', new Date(now - 8.7 * H).toISOString(), 8, 5, 1, 1, 1300, archivedCreated);
  insArch.run('smoke-arch-fn-2', 'smoke-sess-fn2', 'replay2.replay', 'arch-smoke-fn-2', new Date(now - 10.7 * H).toISOString(), 3, 7, 1, 2, 2100, archivedCreated);
  db.close();

  // 6. Tracker stats table + sorting.
  await nav('tracker');
  await waitFor(`!!document.querySelector('.tracker-hero')`, 4000);
  const trackerShell = await evaluate(`({
    tabs: [...document.querySelectorAll('.tracker-pane-tabs [data-pane]')].map((b) => b.dataset.pane),
    hero: !!document.querySelector('.tracker-hero'),
    statusPane: !!document.getElementById('tracker-pane-status'),
    testBtns: document.querySelectorAll('[data-test]').length
  })`);
  check('Tracker has no Status tab or dead test buttons', JSON.stringify(trackerShell.tabs) === JSON.stringify(['games', 'stats']) && trackerShell.hero && !trackerShell.statusPane && trackerShell.testBtns === 0, JSON.stringify(trackerShell));
  await click('[data-pane="stats"]');
  await sleep(800);
  const statRows = await evaluate(`document.querySelectorAll('#tracker-stats-table tbody tr[data-match-row]').length`);
  check('Tracker stats table renders seeded matches', statRows >= 6, `${statRows} rows`);
  if (statRows > 0) {
    await click('#tracker-stats-table th[data-sort="k"]');
    await sleep(250);
    const asc = await evaluate(`[...document.querySelectorAll('#tracker-stats-table tbody tr[data-match-row]')].map(r => Number(r.children[4].dataset.sortValue)).filter(Number.isFinite)`);
    await click('#tracker-stats-table th[data-sort="k"]');
    await sleep(250);
    const desc = await evaluate(`[...document.querySelectorAll('#tracker-stats-table tbody tr[data-match-row]')].map(r => Number(r.children[4].dataset.sortValue)).filter(Number.isFinite)`);
    const ascOk = asc.every((v, i) => i === 0 || asc[i - 1] <= v);
    const descOk = desc.every((v, i) => i === 0 || desc[i - 1] >= v);
    check('Tracker table sorts ascending and descending', ascOk && descOk, `asc=${asc.join(',')} desc=${desc.join(',')}`);
  } else {
    check('Tracker table sorts ascending and descending', false, 'no rows');
  }
  await evaluate(`document.querySelector('#tracker-stats-table [data-edit-match]')?.click()`);
  await sleep(400);
  const editDetails = await evaluate(`document.querySelector('#modal-container')?.innerText || ''`);
  await evaluate(`document.getElementById('modal-close-x')?.click()`);
  await sleep(250);
  check('Match details show extra stats from the game source', /Stats from the game source/.test(editDetails) && /Headshot %/.test(editDetails) && /ADR/.test(editDetails) && /ACS/.test(editDetails), editDetails.replace(/\s+/g, ' ').slice(0, 180));

  // 6b. Wizard uses styled switches instead of plain checkboxes.
  await click('[data-setup="valorant"]');
  await sleep(550);
  const wzSwitch = await evaluate(`(() => {
    const cb = document.getElementById('wz-enabled');
    return { exists: !!cb, inSwitch: !!cb?.closest('.switch'), styled: getComputedStyle(document.querySelector('.switch-track') || document.body).borderRadius };
  })()`);
  check('Tracker setup uses styled switches (no plain checkbox)', wzSwitch.exists && wzSwitch.inSwitch, JSON.stringify(wzSwitch));
  await click('#wz-cancel');
  await sleep(300);

  // 6c. Dashboard shows per-game tiles, recent tracked matches and tracking status.
  await nav('dashboard');
  await waitFor(`document.querySelectorAll('.dash-game-tile').length >= 3`, 4000);
  const dashData = await evaluate(`({
    tiles: document.querySelectorAll('.dash-game-tile').length,
    rows: document.querySelectorAll('[data-widget="recentMatches"] tbody tr').length,
    statuses: document.querySelectorAll('.dash-status-row').length,
    fnTile: document.querySelector('[data-game-tile="fortnite"]')?.innerText || '',
    tileText: document.querySelector('[data-widget="games"]')?.innerText || ''
  })`);
  check('Dashboard shows game tiles, recent tracked matches and tracking status', dashData.tiles >= 3 && dashData.rows >= 5 && dashData.statuses >= 5, JSON.stringify({ tiles: dashData.tiles, rows: dashData.rows, statuses: dashData.statuses }));
  check('Dashboard game tile shows deaths and assists without disclaimer text', /AVG DEATHS/i.test(dashData.fnTile) && /AVG ASSISTS/i.test(dashData.fnTile) && !/real values only/i.test(dashData.tileText) && !/missing stats/i.test(dashData.tileText), dashData.fnTile.replace(/\s+/g, ' ').slice(0, 160));

  // 6d. Clips page is always available and free of Rewind branding.
  await nav('clips');
  await sleep(500);
  const clipsState = await evaluate(`({
    visible: !!document.querySelector('.nav-item[data-nav="clips"]'),
    rewind: /Rewind/i.test(document.getElementById('view-root')?.innerText || '') || /Rewind/i.test(document.getElementById('page-subtitle')?.textContent || '')
  })`);
  check('Clips page is always visible and has no Rewind branding', clipsState.visible && !clipsState.rewind, JSON.stringify(clipsState));

  // 7. Compare one game only: defaults, even pickers, same-game options, share image modal.
  await nav('compare');
  await waitFor(`!!document.querySelector('#cmp-results .cmp-summary')`, 5000);
  const cmp = await evaluate(`(() => {
    const root = document.getElementById('view-root');
    const text = root?.innerText || '';
    const pickA = document.querySelector('#cmp-controls select[data-side="a"]');
    const pickB = document.querySelector('#cmp-controls select[data-side="b"]');
    const rects = [...document.querySelectorAll('.cmp-pick')].map(e => e.getBoundingClientRect());
    return {
      mode: document.querySelector('#cmp-controls [data-mode].active')?.textContent.trim() || '',
      sessions: [...document.querySelectorAll('#cmp-controls select[data-role="session"]')].map(s => s.value),
      sessionOptions: pickA?.options.length || 0,
      bDisabledInA: pickA && pickB ? [...pickA.options].find(o => o.value === pickB.value)?.disabled === true : false,
      allGamesText: /all games/i.test(document.querySelector('#cmp-controls')?.innerText || ''),
      allGameOption: [...document.querySelectorAll('#cmp-controls option')].some(o => o.value === 'all'),
      gameSelectOptions: document.querySelectorAll('#cmp-game-select option').length,
      gamePill: (document.querySelector('.cmp-game-pill')?.textContent || '').trim(),
      picks: rects.length,
      pickHeights: rects.map(r => Math.round(r.height)),
      pickTitles: [...document.querySelectorAll('.cmp-pick-title')].map(e => e.textContent.trim()),
      rows: [...document.querySelectorAll('.cmp-row:not(.cmp-row-head) .cmp-metric-label')].map(e => e.textContent.trim()),
      sideCards: document.querySelectorAll('.cmp-side-card').length,
      sideStats: [...document.querySelectorAll('.cmp-side-card')].map(c => Object.fromEntries([...c.querySelectorAll('.cmp-side-stat')].map(s => [s.querySelector('span')?.textContent.trim(), s.querySelector('strong')?.textContent.trim()]))),
      matchLogRows: document.querySelectorAll('.cmp-matchlog-row').length,
      totals: document.querySelectorAll('.cmp-total-box').length,
      sessionInfo: document.querySelectorAll('.cmp-pick-info').length,
      hasGoals: /Goals/i.test(text),
      names: [...document.querySelectorAll('.cmp-side-name')].map(e => e.textContent.trim())
    };
  })()`);
  const wantedRows = ['K/D', 'K/D/A ratio', 'Kills / match', 'Deaths / match', 'Assists / match', 'Damage / match', 'Win rate', 'Avg placement'];
  const kdValues = cmp.sideStats.map((s) => s['K/D']).sort();
  const evenPickers = cmp.picks === 2 && Math.abs(cmp.pickHeights[0] - cmp.pickHeights[1]) <= 1;
  check('Compare defaults to two sessions of one game with even pickers',
    cmp.mode === 'Two sessions' && cmp.sessions.length === 2 && new Set(cmp.sessions).size === 2 &&
    cmp.sessions.every((id) => id === 'smoke-sess-fn' || id === 'smoke-sess-fn2') && cmp.sessionOptions === 2 &&
    cmp.bDisabledInA && !cmp.allGamesText && !cmp.allGameOption && cmp.gameSelectOptions === 0 && /Fortnite/.test(cmp.gamePill) &&
    evenPickers && cmp.pickTitles.join(',') === 'Session A,Session B' && cmp.sessionInfo === 2 &&
    cmp.sideCards === 2 && cmp.matchLogRows === 2 && cmp.totals === 2 && !cmp.hasGoals &&
    cmp.names.length === 2 && cmp.names.every((n) => /Fortnite/.test(n)) &&
    wantedRows.every((k) => cmp.rows.includes(k)) &&
    JSON.stringify(kdValues) === JSON.stringify(['5.00', '7.00']) &&
    cmp.sideStats.every((s) => s['Deaths / match'] === '1.0' && s['Assists / match'] !== 'N/A'),
    JSON.stringify({ ...cmp, kdValues, evenPickers }));

  await click('#cmp-controls [data-mode="matches"]');
  await sleep(1000);
  const cmpMatches = await evaluate(`(() => {
    const sel = document.getElementById('cmp-game-select');
    const pickA = document.querySelector('#cmp-controls select[data-side="a"]');
    const pickB = document.querySelector('#cmp-controls select[data-side="b"]');
    const rects = [...document.querySelectorAll('.cmp-pick')].map(e => e.getBoundingClientRect());
    return {
      mode: document.querySelector('#cmp-controls [data-mode].active')?.textContent.trim() || '',
      games: sel ? [...sel.options].map(o => o.value) : [],
      pickedGame: sel?.value || '',
      pickCount: rects.length,
      pickHeights: rects.map(r => Math.round(r.height)),
      sameSideDisabled: pickA && pickB ? [...pickA.options].find(o => o.value === pickB.value)?.disabled === true : false,
      labels: [...document.querySelectorAll('.cmp-side-name')].map(e => e.textContent.trim())
    };
  })()`);
  await evaluate(`(() => { const sel = document.getElementById('cmp-game-select'); if (!sel) return; sel.value = 'cs2'; sel.dispatchEvent(new Event('change', { bubbles: true })); })()`);
  await sleep(1000);
  const cmpCs2 = await evaluate(`({
    pickedGame: document.getElementById('cmp-game-select')?.value || '',
    labels: [...document.querySelectorAll('.cmp-side-name')].map(e => e.textContent.trim()),
    rows: [...document.querySelectorAll('.cmp-row:not(.cmp-row-head) .cmp-metric-label')].map(e => e.textContent.trim()),
    cards: document.querySelectorAll('.cmp-game').length
  })`);
  check('Compare game selector keeps both sides in the same game',
    cmpMatches.mode === 'Two matches' && cmpMatches.games.join(',') === 'valorant,cs2,fortnite' && cmpMatches.pickedGame === 'fortnite' &&
    cmpMatches.pickCount === 2 && Math.abs(cmpMatches.pickHeights[0] - cmpMatches.pickHeights[1]) <= 1 &&
    cmpMatches.sameSideDisabled && cmpMatches.labels.join('|') === 'fortnite game 6|Game 1' &&
    cmpCs2.pickedGame === 'cs2' && cmpCs2.cards === 1 &&
    cmpCs2.labels.includes('Mirage game 4') && cmpCs2.labels.includes('Inferno game 5') && cmpCs2.rows.includes('K/D'),
    JSON.stringify({ cmpMatches, cmpCs2 }));

  await evaluate(`(() => { const sel = document.getElementById('cmp-game-select'); if (!sel) return; sel.value = 'valorant'; sel.dispatchEvent(new Event('change', { bubbles: true })); })()`);
  await sleep(1000);
  const cmpVal = await evaluate(`({
    labels: [...document.querySelectorAll('.cmp-side-name')].map(e => e.textContent.trim()),
    rows: [...document.querySelectorAll('.cmp-row:not(.cmp-row-head) .cmp-metric-label')].map(e => e.textContent.trim())
  })`);
  check('Compare shows Valorant extra stats for two matches',
    cmpVal.labels.every((n) => /Ascent|Bind|Haven/.test(n)) && ['Headshot %', 'ADR', 'Kills / round'].every((k) => cmpVal.rows.includes(k)),
    JSON.stringify(cmpVal));

  const compareReady = await evaluate(`!!document.querySelector('#cmp-share-btn')`);
  check('Compare results load with Share Image button', compareReady);
  await click('#cmp-share-btn');
  await sleep(900);
  const shareModal = await evaluate(`(() => {
    const title = document.querySelector('#modal-container .modal-title')?.textContent || '';
    const canvas = document.getElementById('share-preview');
    return { title, w: canvas?.width || 0, h: canvas?.height || 0, htmlBtn: !!document.getElementById('share-html'), copy: !!document.getElementById('share-copy'), save: !!document.getElementById('share-save') };
  })()`);
  check('Comparison share modal renders a PNG preview with extra stat rows', shareModal.title.includes('Share Comparison Image') && shareModal.w > 600 && shareModal.h > 800, JSON.stringify(shareModal));
  check('Sharing has only Save PNG and Copy PNG (no HTML)', shareModal.copy && shareModal.save && !shareModal.htmlBtn);
  await click('#share-close');
  await sleep(300);
  await click('#cmp-quick-last10');
  await sleep(1000);
  const quickState = await evaluate(`({
    active: document.querySelector('#cmp-controls [data-mode="periods"]')?.classList.contains('active') || false,
    labels: [...document.querySelectorAll('.cmp-side-name')].map(e => e.textContent.trim()),
    games: [...document.querySelectorAll('#cmp-game-select option')].map(o => o.value),
    picks: [...document.querySelectorAll('.cmp-pick')].map(e => Math.round(e.getBoundingClientRect().height))
  })`);
  check('Quick compare switches to time ranges for one game',
    quickState.active && quickState.labels.includes('Last 10 matches') && quickState.labels.includes('Previous 10 matches') &&
    quickState.games.join(',') === 'valorant,cs2,fortnite' && !quickState.games.includes('all') &&
    quickState.picks.length === 2 && Math.abs(quickState.picks[0] - quickState.picks[1]) <= 1, JSON.stringify(quickState));

  // A quick game change while the previous comparison is still loading must not paint stale results.
  await evaluate(`(() => {
    document.querySelector('#cmp-controls [data-mode="matches"]')?.click();
    const sel = document.getElementById('cmp-game-select');
    if (sel) { sel.value = 'cs2'; sel.dispatchEvent(new Event('change', { bubbles: true })); }
  })()`);
  await sleep(1300);
  const cmpRace = await evaluate(`({
    game: document.getElementById('cmp-game-select')?.value || '',
    labels: [...document.querySelectorAll('.cmp-side-name')].map(e => e.textContent.trim()),
    cardGame: document.querySelector('.cmp-game')?.dataset.gameCard || ''
  })`);
  check('Compare keeps pickers and results in sync on a quick game switch',
    cmpRace.game === 'cs2' && cmpRace.cardGame === 'cs2' &&
    cmpRace.labels.includes('Mirage game 4') && cmpRace.labels.includes('Inferno game 5'), JSON.stringify(cmpRace));

  // 8. Tournaments page has no share button anymore.
  await nav('tournaments');
  const tournShare = await evaluate(`!!document.getElementById('t-share-btn') || document.body.innerHTML.includes('Share Result')`);
  check('Tournament sharing is removed', !tournShare);

  // 9. Sessions are grouped by game folder, collapse, and show archived + tracked tables.
  await nav('sessions');
  const sessionsText = await evaluate(`document.getElementById('view-root')?.innerText?.trim()?.length || 0`);
  check('Sessions view renders', sessionsText > 20, `${sessionsText} chars`);
  await sleep(400);
  const folders = await evaluate(`(() => ({
    order: [...document.querySelectorAll('.ses-folder')].map(f => f.dataset.folder),
    names: [...document.querySelectorAll('.ses-folder .ses-folder-name')].map(e => e.textContent.trim()),
    counts: [...document.querySelectorAll('.ses-folder .ses-folder-count')].map(e => e.textContent.trim())
  }))()`);
  check('Sessions are grouped into game folders',
    folders.order.join(',') === 'fortnite,valorant,cs2' &&
    folders.names.join(',') === 'Fortnite,Valorant,Counter-Strike 2' &&
    folders.counts.join(',') === '2,1,1', JSON.stringify(folders));

  await evaluate(`document.querySelector('[data-folder-toggle="valorant"]')?.click()`);
  await sleep(200);
  const folderClosed = await evaluate(`(() => {
    const f = document.querySelector('.ses-folder[data-folder="valorant"]');
    const body = f?.querySelector('.ses-folder-body');
    return { collapsed: !!f?.classList.contains('collapsed'), hidden: !body || getComputedStyle(body).display === 'none', expanded: f?.querySelector('.ses-folder-head')?.getAttribute('aria-expanded') };
  })()`);
  await evaluate(`document.querySelector('[data-folder-toggle="valorant"]')?.click()`);
  await sleep(200);
  const folderOpen = await evaluate(`(() => {
    const f = document.querySelector('.ses-folder[data-folder="valorant"]');
    const body = f?.querySelector('.ses-folder-body');
    return { collapsed: !!f?.classList.contains('collapsed'), hidden: !body || getComputedStyle(body).display === 'none', expanded: f?.querySelector('.ses-folder-head')?.getAttribute('aria-expanded') };
  })()`);
  check('Session game folders collapse and expand',
    folderClosed.collapsed && folderClosed.hidden && folderClosed.expanded === 'false' &&
    !folderOpen.collapsed && !folderOpen.hidden && folderOpen.expanded === 'true',
    JSON.stringify({ folderClosed, folderOpen }));

  await click('.ses-pick[data-id="smoke-sess-fn"]');
  await sleep(700);
  const sesFn = await evaluate(`(() => {
    const table = document.getElementById('ses-archive-table');
    const headers = table ? [...table.querySelectorAll('thead th')].map(th => (th.textContent || '').trim()) : [];
    const row = table?.querySelector('tbody tr');
    const cells = row ? [...row.querySelectorAll('td')].map(td => td.innerText.trim()) : [];
    const chips = [...document.querySelectorAll('#view-root .stat-chip')].map(e => (e.textContent || '').trim());
    return { archived: !!table, tracked: !!document.getElementById('ses-tracked-table'), badge: (document.querySelector('.ses-game-badge')?.textContent || '').trim(), headers, cells, chips };
  })()`);
  const cellIdx = (h) => sesFn.headers.indexOf(h);
  check('Archived replay sessions use the archive table with deaths, assists and totals',
    sesFn.archived && !sesFn.tracked && /Fortnite/.test(sesFn.badge) &&
    cellIdx('Deaths') >= 0 && cellIdx('Assists') >= 0 &&
    sesFn.cells[cellIdx('Deaths')] === '1' && sesFn.cells[cellIdx('Assists')] === '1' && sesFn.cells[cellIdx('Elims')] === '5' &&
    ['Games 1', 'Elims 5', 'Deaths 1', 'Assists 1', 'K/D 5.00'].every((c) => sesFn.chips.includes(c)),
    JSON.stringify(sesFn));

  await click('.ses-pick[data-id="smoke-sess-val"]');
  await sleep(700);
  const sesVal = await evaluate(`(() => {
    const table = document.getElementById('ses-tracked-table');
    const headers = table ? [...table.querySelectorAll('thead th')].map(th => (th.textContent || '').trim()) : [];
    const rows = table ? [...table.querySelectorAll('tbody tr')].map(r => [...r.querySelectorAll('td')].map(td => td.innerText.trim())) : [];
    const chips = [...document.querySelectorAll('#view-root .stat-chip')].map(e => (e.textContent || '').trim());
    return { tracked: !!table, archived: !!document.getElementById('ses-archive-table'), badge: (document.querySelector('.ses-game-badge')?.textContent || '').trim(), headers, rows, chips };
  })()`);
  check('Tracked sessions use the tracked table and combined totals',
    sesVal.tracked && !sesVal.archived && /Valorant/.test(sesVal.badge) && sesVal.rows.length === 3 &&
    JSON.stringify(sesVal.headers) === JSON.stringify(['Match', 'Result', 'K', 'D', 'A', 'K/D', 'Dmg', 'Duration']) &&
    sesVal.rows.filter((r) => r[1] === 'Win').length === 2 && sesVal.rows.filter((r) => r[1] === 'Loss').length === 1 &&
    ['Games 3', 'Elims 54', 'Deaths 36', 'Assists 13', 'K/D 1.50', 'Wins 2'].every((c) => sesVal.chips.includes(c)),
    JSON.stringify(sesVal));

  // 10. NEXUS memory shown in topbar and System Monitor.
  await nav('monitor');
  await sleep(1200);
  const mem = await evaluate(`({ top: document.getElementById('tb-nexus')?.textContent || '', total: document.getElementById('mon-nexus-total')?.textContent || '', app: document.getElementById('mon-nexus-app')?.textContent || '', wv: document.getElementById('mon-nexus-wv')?.textContent || '', wvCount: document.getElementById('mon-nexus-wv-count')?.textContent || '' })`);
  const memOk = /MB|KB|GB/.test(mem.total) && mem.top !== '—' && mem.top !== '' && /process/.test(mem.wvCount);
  check('NEXUS own RAM (app + WebView2) is displayed', memOk, JSON.stringify(mem));

  // 11. Matches empty state is useful.
  await nav('matches');
  const matchState = await evaluate(`({ title: document.querySelector('.empty-title')?.textContent || '', hasImport: !!document.getElementById('m-empty-import'), table: !!document.getElementById('matches-table') })`);
  check('Matches view shows a useful empty state (or table)', matchState.hasImport || matchState.table, JSON.stringify(matchState));

  // 11b. Tournament editor uses clean scoring rows and custom dropdowns.
  await nav('tournaments');
  await sleep(600);
  await click('#t-new-btn');
  await waitFor(`!!document.getElementById('tm-name')`, 3000);
  await sleep(350);
  const tModal = await evaluate(`({
    rows: document.querySelectorAll('#tm-rules .t-rule-row').length,
    select: !!document.querySelector('#modal-container .nx-select-btn'),
    rulesPanel: !!document.querySelector('.t-rules-panel'),
    presetChips: document.querySelectorAll('.t-preset-chip').length
  })`);
  check('Tournament editor uses clean scoring rows and custom dropdown', tModal.rows >= 8 && tModal.select && tModal.rulesPanel && tModal.presetChips >= 4, JSON.stringify(tModal));
  await click('#tm-cancel');
  await sleep(300);

  // 12. Settings: clean layout, switches, tour redo, shortcuts, update check.
  await nav('settings');
  await waitFor(`!!document.getElementById('btn-tour')`, 3000);
  const setState = await evaluate(`({
    cards: document.querySelectorAll('.set-card').length,
    switches: document.querySelectorAll('.set-row-toggle .switch').length,
    themeBtn: !!document.getElementById('btn-theme-quick'),
    save: !!document.getElementById('save-settings')
  })`);
  check('Settings uses compact card layout with switches', setState.cards >= 5 && setState.switches >= 5 && setState.themeBtn && setState.save, JSON.stringify(setState));

  const setClean = await evaluate(`({
    startHidden: !!document.getElementById('set-start-hidden'),
    clipsToggle: !!document.getElementById('set-clips-enabled'),
    clipOptional: /Optional/.test(document.getElementById('view-root')?.innerText || ''),
    collapseBtn: !!document.getElementById('sidebar-collapse-btn'),
    statusCard: !!document.getElementById('sidebar-status-card'),
    rewind: /Rewind/i.test(document.getElementById('view-root')?.innerText || '')
  })`);
  check('Removed tray-start, optional Clips and sidebar hiding controls', !setClean.startHidden && !setClean.clipsToggle && !setClean.clipOptional && !setClean.collapseBtn && !setClean.statusCard && !setClean.rewind, JSON.stringify(setClean));

  const modeBefore = await evaluate(`document.getElementById('set-mode').value`);
  await evaluate(`document.getElementById('set-mode').closest('.nx-select').querySelector('.nx-select-btn').click()`);
  await sleep(300);
  const menuState = await evaluate(`({ open: !!document.querySelector('.nx-menu'), opts: document.querySelectorAll('.nx-menu .nx-option').length, pos: document.querySelector('.nx-menu') ? getComputedStyle(document.querySelector('.nx-menu')).position : '' })`);
  await evaluate(`document.querySelectorAll('.nx-menu .nx-option')[1]?.click()`);
  await sleep(300);
  const modeAfter = await evaluate(`document.getElementById('set-mode').value`);
  const labelAfter = await evaluate(`document.getElementById('set-mode').closest('.nx-select').querySelector('.nx-select-label').textContent`);
  check('Custom dropdown replaces native select and updates value', menuState.open && menuState.opts >= 8 && modeAfter !== modeBefore && labelAfter.length > 0, JSON.stringify({ ...menuState, modeBefore, modeAfter }));
  await click('#btn-tour');
  await sleep(400);
  const redoOpen = await evaluate(`!!document.getElementById('tour-layer')`);
  await click('#tour-skip');
  await sleep(300);
  check('Tour can be restarted from Settings and closed', redoOpen && !(await evaluate(`!!document.getElementById('tour-layer')`)));

  await click('#btn-check-updates');
  const updateDone = await waitFor(`(document.getElementById('set-update-result')?.innerText || '').trim().length > 0`, 9000, 250);
  await sleep(300);
  const updateText = await evaluate(`document.getElementById('set-update-result')?.innerText || ''`);
  check('Update check returns a result from GitHub', updateDone && !/Failed|Could not/i.test(updateText), updateText.slice(0, 120));

  // 13. Shortcuts modal lists the new shortcut.
  await evaluate(`window.dispatchEvent(new KeyboardEvent('keydown', { key: '?' }))`);
  await sleep(300);
  const shortcuts = await evaluate(`document.querySelector('#modal-container')?.innerText || ''`);
  await evaluate(`document.getElementById('modal-close-x')?.click()`);
  check('Shortcuts modal lists Ctrl+K and L (light theme)', shortcuts.includes('Ctrl + K') && shortcuts.includes('Toggle light / dark theme'));

  // 14. Command palette opens and searches actions.
  await evaluate(`window.dispatchEvent(new KeyboardEvent('keydown', { key: 'k', ctrlKey: true }))`);
  await sleep(350);
  const palette = await evaluate(`document.querySelector('#modal-container')?.innerText || ''`);
  await evaluate(`document.getElementById('modal-close-x')?.click()`);
  check('Command palette opens with search actions', palette.includes('Command Palette') && palette.includes('Take the Tour'));

  // 15. The X button hides the window on the first click (prompt off, close to tray).
  await nav('settings');
  await sleep(500);
  const closeSetup = await evaluate(`(() => {
    const el = document.querySelector('#set-close-prompt');
    if (!el) return false;
    el.checked = false;
    el.dispatchEvent(new Event('input', { bubbles: true }));
    el.dispatchEvent(new Event('change', { bubbles: true }));
    return true;
  })()`);
  await click('#save-settings');
  await sleep(900);
  await evaluate(`(() => { const el = document.querySelector('#win-close'); if (!el) return false; el.click(); return true; })()`);
  let closeHandle = '';
  for (let i = 0; i < 10; i++) {
    await sleep(400);
    const ps = Bun.spawnSync(['powershell.exe', '-NoProfile', '-Command', `$p = Get-Process -Id ${app.pid} -ErrorAction SilentlyContinue; if ($p) { $p.MainWindowHandle } else { 'gone' }`]);
    closeHandle = String(ps.stdout?.toString?.() || '').trim();
    if (closeHandle === '0' || closeHandle === 'gone') break;
  }
  check('Close button hides the window on the first click', closeSetup && (closeHandle === '0' || closeHandle === 'gone'), `setup=${closeSetup} handle=${closeHandle}`);

  // 16. No uncaught JS errors.
  check('No JavaScript exceptions during the run', errors.length === 0, errors.slice(0, 3).join(' | '));
}

let exitCode = 1;
try {
  await main();
  const failed = checks.filter((c) => !c.ok);
  exitCode = failed.length === 0 && errors.length === 0 ? 0 : 1;
  console.log(`\n${checks.length - failed.length}/${checks.length} checks passed${errors.length ? `, ${errors.length} JS errors` : ''}.`);
} catch (err) {
  console.error('SMOKE TEST ERROR:', err?.stack || err);
  exitCode = 1;
} finally {
  try { ws?.close(); } catch { }
  try { app?.kill(); } catch { }
  await sleep(900);
  try { rmSync(dataDir, { recursive: true, force: true }); } catch { }
  process.exit(exitCode);
}
