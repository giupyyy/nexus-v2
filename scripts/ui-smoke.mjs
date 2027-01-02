// NEXUS UI smoke test. Drives the published app through the WebView2 DevTools protocol.
// It runs with a temporary data folder (NEXUS_DATA_DIR), so real user data is never touched.
// Usage: bun scripts/ui-smoke.mjs [path-to-NEXUS.exe]
import { Database } from 'bun:sqlite';
import { mkdtempSync, rmSync, existsSync, copyFileSync, mkdirSync, writeFileSync, readFileSync, readdirSync, utimesSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, resolve } from 'node:path';

const exe = resolve(process.argv[2] || 'publish/NEXUS/NEXUS.exe');
if (!existsSync(exe)) { console.error(`NEXUS.exe not found at ${exe}. Publish first.`); process.exit(2); }
if (process.platform !== 'win32') { console.error('This smoke test runs on Windows only.'); process.exit(2); }

const port = 9300 + Math.floor(Math.random() * 300);
const dataDir = mkdtempSync(join(tmpdir(), 'nexus-ui-smoke-'));
// Test assets: a custom background image copy and a tiny playable clip.
const customBgPath = join(dataDir, 'custom-bg.png');
copyFileSync(resolve('src/Nexus.App/wwwroot/assets/nexus-icon.png'), customBgPath);
const clipsDir = join(dataDir, 'clips');
mkdirSync(join(clipsDir, 'Smoke Game'), { recursive: true });
const clipFile = join(clipsDir, 'Smoke Game', 'smoke-clip.mp4');
try {
  const ff = Bun.spawnSync(['ffmpeg', '-y', '-loglevel', 'error', '-f', 'lavfi', '-i', 'color=c=0x7c3aed:s=320x180:d=2', '-f', 'lavfi', '-i', 'anullsrc=r=44100:cl=stereo', '-shortest', '-c:v', 'libx264', '-pix_fmt', 'yuv420p', '-preset', 'ultrafast', '-c:a', 'aac', clipFile]);
  if (ff.exitCode !== 0) console.error('ffmpeg clip setup failed:', ff.stderr?.toString?.().slice(0, 200));
} catch (err) { console.error('ffmpeg setup error:', err?.message); }
const readSetting = (key) => {
  try {
    const d = new Database(join(dataDir, 'nexus.db'), { readonly: true });
    d.exec('PRAGMA busy_timeout = 4000;');
    const row = d.query(`SELECT value FROM settings WHERE key = ?`).get(key);
    d.close();
    return row ? JSON.parse(row.value) : null;
  } catch { return null; }
};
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
const bgResponses = [];
const bgPending = new Map();
const waitBgResponse = async (url, sinceCount, timeoutMs = 6000) => {
  const start = Date.now();
  while (Date.now() - start < timeoutMs) {
    const after = bgResponses.slice(sinceCount).filter((r) => r.url === url);
    if (after.length) return after[after.length - 1];
    await sleep(100);
  }
  return null;
};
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
      } else if (m.method === 'Network.responseReceived') {
        const r = m.params?.response;
        if (r?.url && r.url.includes('/bg?v=')) bgPending.set(m.params.requestId, { url: r.url, status: r.status, mime: r.mimeType || '' });
      } else if (m.method === 'Network.loadingFinished') {
        const reqId = m.params?.requestId;
        if (bgPending.has(reqId)) {
          const entry = bgPending.get(reqId);
          bgPending.delete(reqId);
          send('Network.getResponseBody', { requestId: reqId }).then((r) => {
            const body = r.base64Encoded ? Buffer.from(r.body, 'base64').toString('utf8') : r.body;
            bgResponses.push({ ...entry, body });
          }).catch(() => { });
        }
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
const navParents = { tracker: 'sessions', matches: 'sessions', compare: 'sessions', tournaments: 'sessions', search: 'insights', customization: 'settings', data: 'settings', info: 'settings' };
const nav = async (route) => {
  const direct = await evaluate(`(() => { const el = document.querySelector('.nav-item[data-nav="${route}"]'); if (!el) return false; el.click(); return true; })()`);
  if (direct) { await sleep(650); return; }
  const parent = navParents[route];
  if (!parent) { await sleep(200); return; }
  await evaluate(`document.querySelector('.nav-item[data-nav="${parent}"]')?.click()`);
  await sleep(450);
  await waitFor(`!!document.querySelector('#page-tabs .page-tab[data-tab-route="${route}"]')`, 4000);
  await click(`#page-tabs .page-tab[data-tab-route="${route}"]`);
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
  await send('Network.enable');
  await waitFor(`document.readyState === 'complete' && !!document.getElementById('view-root')`, 8000);
  await sleep(700);

  // 1. First-run tour is shown automatically and can be completed.
  const tourShown = await waitFor(`!!document.getElementById('tour-layer')`, 5000);
  check('First-run tour appears automatically', tourShown);
  await sleep(300);
  const tourMeta = await evaluate(`({ counter: document.querySelector('.tour-step')?.textContent.trim() || '', focused: document.activeElement?.id || '', skip: !!document.getElementById('tour-skip') })`);
  check('Tour shows an accurate step counter, a focused Next button and no Skip on the first run', /^1 \/ \d+$/.test(tourMeta.counter) && Number(tourMeta.counter.split('/')[1]) >= 10 && tourMeta.focused === 'tour-next' && !tourMeta.skip, JSON.stringify(tourMeta));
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

  // 2b. Dashboard is multi-game first and includes the Career widget (no weekly goals).
  const dashState = await evaluate(`(() => {
    const root = document.getElementById('view-root');
    const career = root.querySelector('[data-widget="career"]');
    return {
      widgets: [...root.querySelectorAll('[data-widget]')].map((e) => e.dataset.widget),
      hasCareer: !!career,
      careerCells: career?.querySelectorAll('.career-heat-cell').length || 0,
      careerAch: career?.querySelectorAll('.career-ach').length || 0,
      hasGoalsUi: !!document.getElementById('dash-career-goals') || /Weekly Goals|Set Goals/i.test(root.innerText || ''),
      hasAchievements: /Achievements/i.test(career?.innerText || ''),
      heroHasFortnite: (root.querySelector('.hero-card')?.innerText || '').includes('Fortnite'),
      hasTrackerBtn: !!document.getElementById('dash-open-tracker')
    };
  })()`);
  check('Dashboard defaults to multi-game widgets with Career and no weekly goals or achievements',
    JSON.stringify(dashState.widgets) === JSON.stringify(['hero', 'games', 'career', 'recentMatches', 'telemetry', 'trackingStatus']) && dashState.hasCareer && !dashState.hasGoalsUi && !dashState.hasAchievements && dashState.careerAch === 0 && dashState.heroHasFortnite === false && dashState.hasTrackerBtn,
    JSON.stringify(dashState));
  const digestUi = await evaluate(`({ exists: !!document.getElementById('dash-weekly-digest'), title: document.querySelector('#dash-weekly-digest .card-title')?.textContent?.trim() || '', stats: document.querySelectorAll('#dash-weekly-digest .dash-digest-stat').length, openBtn: !!document.getElementById('dash-digest-open') })`);
  check('Dashboard shows a weekly clip digest with stats and a folder link', digestUi.exists && /This week in clips/i.test(digestUi.title) && digestUi.stats === 4 && digestUi.openBtn, JSON.stringify(digestUi));

  // 2b-2. Short sidebar with grouped page tabs for secondary views.
  const sidebarOrder = await evaluate(`(() => {
    const items = [...document.querySelectorAll('#sidebar-nav .nav-item')].map(e => e.dataset.nav);
    return {
      items,
      pinned: !!document.getElementById('sidebar-info-btn'),
      infoInSidebar: !!document.querySelector('#sidebar-nav .nav-item[data-nav="info"]'),
      matchesInSidebar: !!document.querySelector('#sidebar-nav .nav-item[data-nav="matches"]'),
      dataInSidebar: !!document.querySelector('#sidebar-nav .nav-item[data-nav="data"]')
    };
  })()`);
  check('Sidebar shows only seven primary sections',
    JSON.stringify(sidebarOrder.items) === JSON.stringify(['dashboard', 'sessions', 'clips', 'replays', 'insights', 'monitor', 'settings']) && !sidebarOrder.pinned && !sidebarOrder.infoInSidebar && !sidebarOrder.matchesInSidebar && !sidebarOrder.dataInSidebar,
    JSON.stringify(sidebarOrder));

  await nav('sessions');
  const sessionsTabs = await evaluate(`({ routes: [...document.querySelectorAll('#page-tabs .page-tab')].map(b => b.dataset.tabRoute), active: document.querySelector('#page-tabs .page-tab.active')?.dataset.tabRoute || '', sidebarActive: document.querySelector('#sidebar-nav .nav-item.active')?.dataset.nav || '' })`);
  check('Sessions tabs group Matches & Stats, Auto Tracking, Compare and Tournaments',
    JSON.stringify(sessionsTabs.routes) === JSON.stringify(['sessions', 'matches', 'tracker', 'compare', 'tournaments']) && sessionsTabs.active === 'sessions' && sessionsTabs.sidebarActive === 'sessions',
    JSON.stringify(sessionsTabs));

  await nav('settings');
  const settingsTabs = await evaluate(`({ routes: [...document.querySelectorAll('#page-tabs .page-tab')].map(b => b.dataset.tabRoute), active: document.querySelector('#page-tabs .page-tab.active')?.dataset.tabRoute || '', sidebarActive: document.querySelector('#sidebar-nav .nav-item.active')?.dataset.nav || '' })`);
  check('Settings tabs group Customization, Data & Repair and Info',
    JSON.stringify(settingsTabs.routes) === JSON.stringify(['settings', 'customization', 'data', 'info']) && settingsTabs.active === 'settings' && settingsTabs.sidebarActive === 'settings',
    JSON.stringify(settingsTabs));
  await nav('dashboard');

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
    noGoals: !/Weekly Goals|Career & Goals|Set Goals/i.test(document.querySelector('.np-app')?.innerText || ''),
    previewGames: (document.querySelector('.np-app')?.innerText || '').includes('Your Games'),
    ranges: document.querySelectorAll('.cust-range').length,
    rangeHeight: Math.round(parseFloat(getComputedStyle(document.querySelector('.cust-range') || document.body).height))
  })`);
  check('Customization preview is game-neutral and sliders are styled', !custAppearance.sidebarTab && custAppearance.noGoals && custAppearance.previewGames && custAppearance.ranges === 5 && custAppearance.rangeHeight >= 20, JSON.stringify(custAppearance));

  await click('[data-tab="layout"]');
  await sleep(500);
  const studio = await evaluate(`({
    cards: document.querySelectorAll('.widget-card').length,
    mockWidgets: document.querySelectorAll('.dash-mock-w').length,
    hasGoalCard: !!document.querySelector('[data-widget-row="goals"]'),
    hasCareerCard: !!document.querySelector('[data-widget-row="career"]'),
    mock: !!document.querySelector('.dash-mock'),
    sidebarTab: !!document.querySelector('[data-tab="sidebar"]'),
    arrows: document.querySelectorAll('[data-w-up], [data-w-down], .widget-move').length,
    hideBtns: document.querySelectorAll('.dash-mock-w [data-w-hide]').length,
    addBtn: !!document.getElementById('cust-add-widget')
  })`);
  check('Layout studio has draggable preview widgets, minus buttons and Add widget (no arrows)',
    studio.cards === 10 && studio.mockWidgets === 6 && studio.hideBtns === 6 && studio.addBtn && studio.arrows === 0 && !studio.hasGoalCard && studio.hasCareerCard && studio.mock && !studio.sidebarTab,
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
  check('Layout studio visibility updates the live preview', hiddenMock === 5 && shownMock === 6, `${hiddenMock} -> ${shownMock}`);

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
    hiddenByMinus.mock === 5 && hiddenByMinus.rowHidden && hiddenByMinus.heroSwitch === false && addModal.open && addModal.rows === 5 && addModal.heroRow && addedBack.mock === 6 && addedBack.hiddenRows === 4 && addedBack.heroShown === true,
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
    dragResult.before.join(',') === 'hero,games,career,recentMatches,telemetry,trackingStatus' && dragResult.after.join(',') === 'games,career,hero,recentMatches,telemetry,trackingStatus' && afterDrag.preview.join(',') === 'games,career,hero,recentMatches,telemetry,trackingStatus' && afterDrag.ghost === 0,
    JSON.stringify({ dragResult, afterDrag }));

  await click('#cust-open-dashboard');
  const dashboardFollowed = await waitFor(`document.querySelectorAll('#view-root [data-widget]').length === 6`, 5000);
  const dashOrder = await evaluate(`[...document.querySelectorAll('#view-root [data-widget]')].map((n) => n.dataset.widget)`);
  check('Dashboard uses the new widget order', dashboardFollowed && dashOrder.join(',') === 'games,career,hero,recentMatches,telemetry,trackingStatus', dashOrder.join(','));

  await nav('customization');
  await sleep(500);
  await click('[data-tab="layout"]');
  await sleep(500);
  await click('#cust-reset-layout');
  await sleep(700);
  const resetOrder = await evaluate(`[...document.querySelectorAll('.dash-mock-w')].map((n) => n.dataset.widgetId)`);
  check('Reset layout restores the default widget order', resetOrder.join(',') === 'hero,games,career,recentMatches,telemetry,trackingStatus', resetOrder.join(','));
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

  // 5b. Images: custom background image, wallpaper switching, adaptive colors, Shuffle, Remove.
  {
    const cdb = new Database(join(dataDir, 'nexus.db'));
    cdb.exec('PRAGMA busy_timeout = 4000;');
    const row = cdb.query(`SELECT value FROM settings WHERE key = 'app_customization_v1'`).get();
    const cust = row ? JSON.parse(row.value) : {};
    cust.backgroundImagePath = customBgPath;
    cust.backgroundDim = 40;
    cust.adaptiveBackground = true;
    cdb.prepare(`INSERT OR REPLACE INTO settings (key, value) VALUES ('app_customization_v1', ?)`).run(JSON.stringify(cust));
    cdb.close();
  }
  await evaluate(`(() => { location.reload(); return true; })()`);
  await sleep(1400);
  await waitFor(`document.readyState === 'complete' && document.querySelectorAll('#sidebar-nav .nav-item').length >= 10`, 10000);
  await sleep(500);
  await nav('customization');
  await waitFor(`document.querySelectorAll('#cust-wallpapers .wallpaper-card').length >= 6`, 5000);
  await evaluate(`document.querySelector('#cust-wallpapers')?.scrollIntoView({ block: 'center' }); true`);
  await sleep(700);

  const bgSnapshot = () => evaluate(`(async () => {
    const bg = document.getElementById('ambient-bg');
    const css = bg ? bg.style.backgroundImage : '';
    const url = (css.match(/url\\("?([^")]+)"?\\)/) || [])[1] || '';
    const load = (u) => new Promise((res) => { const i = new Image(); i.onload = () => res({ ok: true, w: i.naturalWidth, h: i.naturalHeight }); i.onerror = () => res({ ok: false }); i.src = u; });
    const loaded = url ? await load(url) : { ok: false };
    let fetched = { ok: false };
    if (url) {
      try {
        const r = await fetch(url, { cache: 'no-store' });
        const text = await r.text();
        fetched = { ok: r.ok, status: r.status, type: r.headers.get('content-type') || '', len: text.length, svg: text.slice(0, 200).includes('<svg') };
      } catch (err) { fetched = { ok: false, error: String(err) }; }
    }
    return {
      hasBg: document.body.classList.contains('has-bg-image'),
      url, loaded, fetched,
      path: (document.querySelector('.set-path')?.textContent || '').trim(),
      active: document.querySelector('.wallpaper-card.active')?.title || '',
      accent: getComputedStyle(document.documentElement).getPropertyValue('--accent').trim()
    };
  })()`);

  const firstBg = await bgSnapshot();
  check('Saved custom background image is served and shown',
    firstBg.hasBg && firstBg.url.includes('/bg?v=') && firstBg.loaded.ok && firstBg.fetched.ok && firstBg.fetched.type.includes('image/png') && firstBg.path === customBgPath,
    JSON.stringify({ hasBg: firstBg.hasBg, url: firstBg.url, loaded: firstBg.loaded, fetched: firstBg.fetched, path: firstBg.path }));

  const dimSlider = await evaluate(`(() => { const s = document.querySelector('[data-slider="backgroundDim"]'); return s ? { max: Number(s.max), value: Number(s.value), hint: !!document.querySelector('.range-field .field-hint') } : null; })()`);
  check('Adaptive colors cap Image Dim at 55% and keep the slider usable', dimSlider !== null && dimSlider.max === 55 && dimSlider.value >= 0 && dimSlider.hint, JSON.stringify(dimSlider));

  const previewState = await evaluate(`(async () => {
    const imgs = [...document.querySelectorAll('#cust-wallpapers .wallpaper-card img')];
    await Promise.all(imgs.map((img) => img.complete ? null : new Promise((r) => { img.onload = r; img.onerror = r; setTimeout(r, 2500); })));
    return { count: imgs.length, loaded: imgs.filter((i) => i.complete && i.naturalWidth > 0).length };
  })()`);
  check('All bundled wallpaper previews load', previewState.count >= 6 && previewState.loaded === previewState.count, JSON.stringify(previewState));

  const beforeDusk = bgResponses.length;
  await evaluate(`document.querySelector('#cust-wallpapers [data-wallpaper$="dusk.svg"]')?.click()`);
  await sleep(1200);
  const duskBg = await bgSnapshot();
  check('Choosing a gallery wallpaper loads the new image (no stale background)',
    duskBg.hasBg && duskBg.url !== firstBg.url && duskBg.url.includes('/bg?v=') && duskBg.loaded.ok && duskBg.fetched.ok && duskBg.fetched.type.includes('image/svg+xml') && duskBg.fetched.svg && duskBg.active === 'Dusk' && duskBg.path.endsWith('dusk.svg'),
    JSON.stringify({ urlChanged: duskBg.url !== firstBg.url, active: duskBg.active, type: duskBg.fetched.type, path: duskBg.path }));
  const duskNet = await waitBgResponse(duskBg.url, beforeDusk);
  check('First wallpaper switch receives Dusk from /bg (not the previous image)',
    !!duskNet && duskNet.status === 200 && /image\/svg\+xml/.test(duskNet.mime) && duskNet.body.includes('#D97736') && !duskNet.body.includes('#38BDF8'),
    JSON.stringify(duskNet ? { status: duskNet.status, mime: duskNet.mime, hasDusk: duskNet.body.includes('#D97736'), hasOcean: duskNet.body.includes('#38BDF8') } : null));

  await sleep(1200);
  const duskAccent = (await bgSnapshot()).accent;
  const beforeMint = bgResponses.length;
  await evaluate(`document.querySelector('#cust-wallpapers [data-wallpaper$="mint.svg"]')?.click()`);
  await sleep(500);
  await waitFor(`(() => { const a = getComputedStyle(document.documentElement).getPropertyValue('--accent').trim(); return a && a !== ${JSON.stringify(duskAccent)}; })()`, 6000, 200);
  const mintBg = await bgSnapshot();
  const savedMint = readSetting('app_customization_v1')?.backgroundImagePath || '';
  check('Second wallpaper reloads and adaptive colors follow the image',
    mintBg.url !== duskBg.url && mintBg.loaded.ok && mintBg.fetched.ok && mintBg.fetched.svg && mintBg.active === 'Mint Core' && mintBg.accent !== duskAccent && /^#[0-9A-F]{6}$/i.test(mintBg.accent) && savedMint.endsWith('mint.svg'),
    JSON.stringify({ active: mintBg.active, duskAccent, mintAccent: mintBg.accent, savedMint }));
  const mintNet = await waitBgResponse(mintBg.url, beforeMint);
  check('Wallpaper switch to Mint receives Mint from /bg',
    !!mintNet && mintNet.status === 200 && mintNet.body.includes('#10B981') && !mintNet.body.includes('#D97736'),
    JSON.stringify(mintNet ? { status: mintNet.status, hasMint: mintNet.body.includes('#10B981'), hasDusk: mintNet.body.includes('#D97736') } : null));

  await click('#cust-shuffle-wallpaper');
  await sleep(1200);
  const shuffleBg = await bgSnapshot();
  const savedShuffle = readSetting('app_customization_v1')?.backgroundImagePath || '';
  check('Shuffle applies a different bundled wallpaper',
    shuffleBg.hasBg && shuffleBg.url !== mintBg.url && shuffleBg.loaded.ok && shuffleBg.active && shuffleBg.path.endsWith('.svg') && savedShuffle === shuffleBg.path && savedShuffle.endsWith('.svg') && !savedShuffle.endsWith('mint.svg'),
    JSON.stringify({ active: shuffleBg.active, path: shuffleBg.path, savedShuffle }));

  await click('#cust-clear-image');
  await sleep(1000);
  const removedBg = await bgSnapshot();
  const savedRemoved = readSetting('app_customization_v1')?.backgroundImagePath || '';
  check('Remove clears the background image',
    !removedBg.hasBg && removedBg.url === '' && removedBg.path === '' && savedRemoved === '',
    JSON.stringify({ hasBg: removedBg.hasBg, url: removedBg.url, path: removedBg.path, savedRemoved }));

  const beforeReapply = bgResponses.length;
  await evaluate(`document.querySelector('#cust-wallpapers [data-wallpaper$="dusk.svg"]')?.click()`);
  await sleep(1000);
  const reapplied = await bgSnapshot();
  check('Wallpaper applies again after removal',
    reapplied.hasBg && reapplied.url !== mintBg.url && reapplied.loaded.ok && reapplied.fetched.ok && reapplied.fetched.svg && reapplied.active === 'Dusk' && reapplied.path.endsWith('dusk.svg'),
    JSON.stringify({ active: reapplied.active, path: reapplied.path, loaded: reapplied.loaded }));
  const reapplyNet = await waitBgResponse(reapplied.url, beforeReapply);
  check('Re-applied Dusk is served from /bg after removal',
    !!reapplyNet && reapplyNet.status === 200 && reapplyNet.body.includes('#D97736'),
    JSON.stringify(reapplyNet ? { status: reapplyNet.status, hasDusk: reapplyNet.body.includes('#D97736') } : null));

  await evaluate(`(() => { const el = document.querySelector('#cust-wallpapers [data-wallpaper$="dusk.svg"]'); if (!el) return false; el.click(); el.click(); el.click(); return true; })()`);
  await sleep(800);
  const toastCount = await evaluate(`[...document.querySelectorAll('.toast')].filter(t => (t.textContent || '').includes('Wallpaper applied.')).length`);
  check('Repeated wallpaper clicks show only one "Wallpaper applied." toast', toastCount === 1, `${toastCount} matching toast(s)`);

  // 5c. Clips: folder scan, thumbnail frame, video streaming and metadata edit.
  await evaluate(`(async () => {
    const inv = window.__nexusInvoke;
    const cfg = await inv('settings:get');
    await inv('settings:save', { ...cfg.settings, clipFolders: [${JSON.stringify(clipsDir)}], clipsEnabled: true });
    await inv('clips:scan');
    return true;
  })()`);
  await nav('clips');
  await waitFor(`document.querySelectorAll('.clip-folder-card').length >= 1`, 8000);
  const folderLibrary = await evaluate(`(() => {
    const card = document.querySelector('.clip-folder-card');
    return {
      folders: document.querySelectorAll('.clip-folder-card').length,
      name: card?.querySelector('.clip-folder-name')?.textContent?.trim() || '',
      count: card?.querySelector('.clip-folder-count')?.textContent?.trim() || '',
      cover: !!card?.querySelector('.clip-folder-cover.clip-thumb[data-clip-id]'),
      cards: document.querySelectorAll('.clip-card').length,
      noFolderSelect: !document.getElementById('cl-folder'),
      noSearch: !document.getElementById('cl-search')
    };
  })()`);
  check('Clips opens as a folder library with cover cards', folderLibrary.folders === 1 && folderLibrary.name === 'Smoke Game' && folderLibrary.count === '1' && folderLibrary.cover && folderLibrary.cards === 0 && folderLibrary.noFolderSelect && folderLibrary.noSearch, JSON.stringify(folderLibrary));
  const folderRich = await evaluate(`({ meta: [...document.querySelectorAll('.clip-folder-card .clip-folder-meta span')].map(s => s.textContent.trim()), size: document.querySelector('.clip-folder-card .clip-folder-sub')?.innerText.trim() || '', preview: !!document.querySelector('.clip-folder-preview[data-preview-src]') })`);
  check('Folder cards show date range, total size, unlinked count and a hover preview', folderRich.meta.some(t => /unlinked/i.test(t)) && folderRich.size.length > 0 && folderRich.preview, JSON.stringify(folderRich));
  const folderCoverOk = await waitFor(`(() => { const img = document.querySelector('.clip-folder-cover .clip-thumb-img'); return !!(img && img.complete && img.naturalWidth > 0); })()`, 22000, 250);
  check('Clip folder cards show a cover frame', folderCoverOk, JSON.stringify({ folderCoverOk }));
  await click('[data-clip-folder-open="Smoke Game"]');
  const galleryReady = await waitFor(`document.querySelectorAll('.clip-card').length >= 1`, 5000);
  const clipListState = await evaluate(`({ cards: document.querySelectorAll('.clip-card').length, name: document.querySelector('.clip-name')?.textContent?.trim() || '', folder: document.querySelector('.clip-gallery-title')?.textContent?.trim() || '', gallery: !!document.querySelector('.clip-folder-gallery[data-active-folder="Smoke Game"]'), backBtn: !!document.getElementById('cl-back-folders'), folderCards: document.querySelectorAll('.clip-folder-card').length, noFolderSelect: !document.getElementById('cl-folder'), timeTag: !!document.querySelector('.clip-time-tag'), reviewBtn: !!document.getElementById('cl-review'), recheckBtn: !!document.getElementById('cl-recheck-links'), progress: !!document.getElementById('cl-scan-progress') })`);
  check('Clips folder opens a full gallery with its clips', galleryReady && clipListState.cards === 1 && clipListState.name === 'smoke-clip.mp4' && clipListState.folder === 'Smoke Game' && clipListState.gallery && clipListState.backBtn && clipListState.folderCards === 0 && clipListState.noFolderSelect, JSON.stringify(clipListState));
  check('Clips gallery shows time source, needs-review, recheck and scan-progress controls', clipListState.timeTag && clipListState.reviewBtn && clipListState.recheckBtn && clipListState.progress, JSON.stringify(clipListState));
  const toolsClosed = await evaluate(`(() => { const m = document.getElementById('cl-more-menu'); const p = m?.querySelector('.clip-tools-pop'); return !!m && !!p && getComputedStyle(p).display === 'none'; })()`);
  await click('#cl-more-menu summary');
  await sleep(180);
  const toolsOpen = await evaluate(`(() => { const m = document.getElementById('cl-more-menu'); return !!m?.open && getComputedStyle(m.querySelector('.clip-tools-pop')).display !== 'none'; })()`);
  await click('#cl-more-menu summary');
  await sleep(120);
  const toolsClosedAgain = await evaluate(`(() => { const p = document.querySelector('#cl-more-menu .clip-tools-pop'); return !!p && getComputedStyle(p).display === 'none'; })()`);
  check('Clips Tools menu stays compact until opened', toolsClosed && toolsOpen && toolsClosedAgain, JSON.stringify({ toolsClosed, toolsOpen, toolsClosedAgain }));
  await click('#cl-back-folders');
  const backOk = await waitFor(`document.querySelectorAll('.clip-folder-card').length === 1 && document.querySelectorAll('.clip-card').length === 0`, 3000);
  await click('[data-clip-folder-open="Smoke Game"]');
  const reopenOk = await waitFor(`document.querySelectorAll('.clip-card').length === 1 && !!document.querySelector('.clip-folder-gallery')`, 3000);
  check('Clips back button returns to the folder library and reopens the gallery', backOk && reopenOk, JSON.stringify({ backOk, reopenOk }));

  const studioButtons = await evaluate(`({ select: !!document.getElementById('cl-select-toggle'), playAll: !!document.getElementById('cl-play-all'), montage: !!document.getElementById('cl-montage'), highlights: !!document.getElementById('cl-highlights'), share: !!document.querySelector('.cl-share'), trim: !!document.querySelector('.cl-trim'), cover: !!document.querySelector('.cl-cover-btn') })`);
  check('Clips gallery shows studio tools: select, playlist, montage, highlights, share, trim and cover', Object.values(studioButtons).every(Boolean), JSON.stringify(studioButtons));

  await click('#cl-select-toggle');
  await waitFor(`!!document.getElementById('cl-bulk-bar')`, 3000);
  await click('#cl-select-all');
  const bulkUi = await evaluate(`({ bar: !!document.getElementById('cl-bulk-bar'), checked: document.querySelectorAll('[data-clip-select]:checked').length, fav: !document.getElementById('cl-bulk-fav')?.disabled, tag: !document.getElementById('cl-bulk-tag')?.disabled, trim: !document.getElementById('cl-bulk-trim')?.disabled, remove: !document.getElementById('cl-bulk-remove')?.disabled })`);
  await click('#cl-bulk-clear');
  await click('#cl-select-toggle');
  const bulkOff = await waitFor(`!document.getElementById('cl-bulk-bar')`, 3000);
  check('Bulk select offers favorite, tag, montage, trim and remove-from-index actions', bulkUi.bar && bulkUi.checked === 1 && bulkUi.fav && bulkUi.tag && bulkUi.trim && bulkUi.remove && bulkOff, JSON.stringify({ bulkUi, bulkOff }));

  await click('#cl-montage');
  await waitFor(`!!document.getElementById('montage-modal') && document.querySelectorAll('#montage-list .montage-row').length >= 1`, 4000);
  const montageUi = await evaluate(`({ title: !!document.getElementById('montage-title'), rows: document.querySelectorAll('#montage-list .montage-row').length, build: !!document.getElementById('montage-build'), titleCard: !!document.getElementById('montage-title-card') })`);
  await click('#montage-close');
  const montageClosed = await waitFor(`!document.getElementById('montage-modal')`, 3000);
  check('Montage Builder lists clips with title, title card and build controls', montageUi.title && montageUi.rows === 1 && montageUi.build && montageUi.titleCard && montageClosed, JSON.stringify({ montageUi, montageClosed }));

  await click('.cl-trim');
  await waitFor(`!!document.getElementById('trim-modal')`, 4000);
  const trimUi = await evaluate(`({ start: !!document.getElementById('trim-start'), end: !!document.getElementById('trim-end'), exportBtn: !!document.getElementById('trim-export'), presets: document.querySelectorAll('[data-trim-preset]').length, video: !!document.getElementById('trim-video') })`);
  await click('#trim-close');
  const trimClosed = await waitFor(`!document.getElementById('trim-modal')`, 3000);
  check('Quick trim dialog shows preview, start/end fields, presets and export', trimUi.start && trimUi.end && trimUi.exportBtn && trimUi.presets >= 3 && trimUi.video && trimClosed, JSON.stringify({ trimUi, trimClosed }));

  await click('.cl-share');
  await waitFor(`!!document.getElementById('clip-share-modal')`, 4000);
  const shareUi = await evaluate(`({ canvas: document.getElementById('clip-share-canvas')?.width === 1080, save: !!document.getElementById('share-save'), copy: !!document.getElementById('share-copy-summary'), hint: document.getElementById('clip-share-hint')?.textContent || '' })`);
  await click('#share-close');
  const shareClosed = await waitFor(`!document.getElementById('clip-share-modal')`, 3000);
  check('Clip share card draws a 1080 square preview with Save PNG and Copy Summary', shareUi.canvas && shareUi.save && shareUi.copy && shareClosed, JSON.stringify({ shareUi, shareClosed }));

  await click('#cl-highlights');
  await waitFor(`!!document.getElementById('highlights-modal') && document.querySelectorAll('#highlights-modal .hl-row').length >= 1`, 4000);
  const highlightsUi = await evaluate(`({ rows: document.querySelectorAll('#highlights-modal .hl-row').length, reasons: document.querySelectorAll('#highlights-modal .hl-reasons .badge').length, fallback: [...document.querySelectorAll('#highlights-modal .hl-reasons .badge')].some(b => b.textContent.trim() === 'Clip'), picked: document.querySelectorAll('#highlights-modal input[data-hl-pick]:checked').length, meta: document.querySelector('#highlights-modal .hl-meta')?.textContent?.trim() || '', build: !!document.getElementById('hl-build') })`);
  await click('#hl-close');
  const highlightsClosed = await waitFor(`!document.getElementById('highlights-modal')`, 3000);
  check('Auto Highlights ranks clips, shows only real reasons and offers a montage action', highlightsUi.rows === 1 && highlightsUi.reasons === 0 && !highlightsUi.fallback && highlightsUi.picked === 1 && /No linked match/.test(highlightsUi.meta) && highlightsUi.build && highlightsClosed, JSON.stringify({ highlightsUi, highlightsClosed }));

  await click('#cl-play-all');
  await waitFor(`!!document.getElementById('pl-modal')`, 4000);
  const playlistUi = await evaluate(`({ video: !!document.getElementById('pl-video'), counter: document.getElementById('pl-counter')?.textContent?.trim() || '', next: !!document.getElementById('pl-next'), prev: !!document.getElementById('pl-prev'), shuffle: !!document.getElementById('pl-shuffle'), autoplay: !!document.getElementById('pl-autoplay'), speed: document.querySelectorAll('#pl-speed option').length })`);
  await click('#pl-close');
  const playlistClosed = await waitFor(`!document.getElementById('pl-modal')`, 3000);
  check('Playlist mode plays clips in a row with next/prev, shuffle, autoplay and speed', playlistUi.video && playlistUi.counter === '1 / 1' && playlistUi.next && playlistUi.prev && playlistUi.shuffle && playlistUi.autoplay && playlistUi.speed === 4 && playlistClosed, JSON.stringify({ playlistUi, playlistClosed }));

  const coverRoute = await evaluate(`(async () => {
    const list = await window.__nexusInvoke('clips:list');
    const clip = list[0] || {};
    const setRes = await window.__nexusInvoke('clips:setFolderCover', { folder: 'Smoke Game', clipId: clip.id });
    const got = await window.__nexusInvoke('clips:folderCovers');
    return { setOk: !!setRes?.ok, covers: got?.covers || got || {}, clipId: clip.id };
  })()`);
  check('Folder cover picker persists the chosen clip through the bridge', coverRoute.setOk && String(coverRoute.covers['Smoke Game'] || '') === String(coverRoute.clipId), JSON.stringify(coverRoute));

  const thumbOk = await waitFor(`(() => { const img = document.querySelector('.clip-thumb-img'); return !!(img && img.complete && img.naturalWidth > 0); })()`, 22000, 250);
  const thumbInfo = await evaluate(`(() => { const img = document.querySelector('.clip-thumb-img'); return img ? { w: img.naturalWidth, h: img.naturalHeight, hasClass: img.closest('.clip-thumb')?.classList.contains('has-thumb') } : null; })()`);
  check('Clip thumbnail frame is captured and shown', thumbOk && thumbInfo && thumbInfo.w >= 300 && thumbInfo.hasClass, JSON.stringify(thumbInfo));

  await click('.cl-play');
  const j = await evaluate(`new Promise((res) => {
    const t0 = Date.now();
    const tick = () => {
      const v = document.querySelector('#modal-container video');
      if (v && v.readyState >= 1 && v.videoWidth > 0) return res({ ok: true, w: v.videoWidth, h: v.videoHeight, duration: v.duration, src: v.getAttribute('src') || '' });
      if (Date.now() - t0 > 8000) return res({ ok: false, ready: v?.readyState ?? -1, src: v?.getAttribute('src') || '' });
      setTimeout(tick, 150);
    };
    tick();
  })`);
  check('Clip player streams the local video', j.ok && j.src.includes('nexus-media.local/clip?id=') && j.w === 320 && j.h === 180, JSON.stringify(j));

  const candidateOk = await waitFor(`!!document.getElementById('cp-time') && document.querySelectorAll('#cp-candidates .cp-pick').length >= 1`, 6000);
  const clipModal = await evaluate(`({ timeInput: !!document.getElementById('cp-time'), timeSave: !!document.getElementById('cp-time-save'), timeReset: !!document.getElementById('cp-time-reset'), candidates: document.querySelectorAll('#cp-candidates .cp-candidate').length, picks: document.querySelectorAll('#cp-candidates .cp-pick').length, copy: !!document.getElementById('cp-copy') })`);
  check('Clip modal shows manual time controls and a replay time picker', candidateOk && clipModal.timeInput && clipModal.timeSave && clipModal.timeReset && clipModal.copy && clipModal.candidates >= 1 && clipModal.picks >= 1, JSON.stringify(clipModal));

  await evaluate(`(() => {
    const sel = document.querySelector('#cp-match');
    if (sel) { sel.value = 'smoke-arch-fn-1'; sel.dispatchEvent(new Event('change', { bubbles: true })); }
    const tags = document.querySelector('#cp-tags'); if (tags) tags.value = 'smoke, clutch';
    const fav = document.querySelector('#cp-fav'); if (fav) { fav.checked = true; fav.dispatchEvent(new Event('change', { bubbles: true })); }
    const notes = document.querySelector('#cp-notes'); if (notes) notes.value = 'tested clip';
    return true;
  })()`);
  await click('#cp-save');
  await sleep(900);
  const clipAfter = await evaluate(`(async () => {
    const list = await window.__nexusInvoke('clips:list');
    const c = list[0] || {};
    return { count: list.length, fav: c.isFavorite, tags: c.tags, notes: c.notes, matchId: c.matchId, durationSeconds: c.durationSeconds, cardFav: !!document.querySelector('.clip-card .badge-volt'), cardBadge: document.querySelector('.clip-card .badge-cyan')?.textContent?.trim() || '' };
  })()`);
  check('Clip metadata save, favorite badge, real clip length and match link work',
    clipAfter.count === 1 && clipAfter.fav === true && clipAfter.tags === 'smoke, clutch' && clipAfter.notes === 'tested clip' && clipAfter.matchId === 'smoke-arch-fn-1' && clipAfter.durationSeconds >= 1 && clipAfter.durationSeconds <= 3 && clipAfter.cardFav && clipAfter.cardBadge.includes('Game 1'),
    JSON.stringify(clipAfter));

  const studioExportDir = join(dataDir, 'studio-exports');
  mkdirSync(studioExportDir, { recursive: true });
  const studioPaths = {
    montage: join(studioExportDir, 'smoke-montage.mp4'),
    trim: join(studioExportDir, 'smoke-trim.mp4'),
    recap: join(studioExportDir, 'smoke-recap.mp4')
  };
  const studioApi = await evaluate(`(async () => {
    const inv = window.__nexusInvoke;
    const status = await inv('clips:studioStatus');
    const list = await inv('clips:list');
    const clip = list[0];
    const montage = await inv('clips:exportMontage', { clipIds: [clip.id], title: 'Smoke Montage', addTitleCard: true, outputPath: ${JSON.stringify(studioPaths.montage)} });
    const trim = await inv('clips:exportTrim', { id: clip.id, startSeconds: 0, endSeconds: 1, outputPath: ${JSON.stringify(studioPaths.trim)} });
    const recap = await inv('clips:exportRecap', { sessionId: 'smoke-sess-fn', outputPath: ${JSON.stringify(studioPaths.recap)} });
    return { ffmpeg: !!status?.ffmpegAvailable, montage, trim, recap };
  })()`);
  const exportFileOk = (p) => existsSync(p) && readFileSync(p).length > 1000;
  check('Clip studio exports a montage, a trimmed copy and a session recap video',
    studioApi.ffmpeg && studioApi.montage?.ok && studioApi.trim?.ok && studioApi.recap?.ok && exportFileOk(studioPaths.montage) && exportFileOk(studioPaths.trim) && exportFileOk(studioPaths.recap),
    JSON.stringify({ ffmpeg: studioApi.ffmpeg, montage: studioApi.montage, trim: studioApi.trim, recap: studioApi.recap }));

  // 5c-2. Background scan progress and duplicate grouping by content hash.
  const dupDir = join(clipsDir, 'Smoke Copy');
  mkdirSync(dupDir, { recursive: true });
  copyFileSync(clipFile, join(dupDir, 'smoke-clip-copy.mp4'));
  await click('#cl-rescan');
  const dupUiOk = await waitFor(`document.querySelectorAll('.clip-card').length === 1 && !!document.querySelector('.clip-dup-badge')`, 12000, 200);
  const scanState = await evaluate(`(async () => {
    const inv = window.__nexusInvoke;
    let p = await inv('clips:scanStart');
    const t0 = Date.now();
    while (p && p.running && Date.now() - t0 < 10000) {
      await new Promise((r) => setTimeout(r, 100));
      p = await inv('clips:scanProgress');
    }
    const list = await inv('clips:list');
    const c = list[0] || {};
    return { state: p?.state, running: p?.running, total: p?.total, done: p?.done, changed: p?.changed, skipped: p?.skipped, failed: p?.failed, listCount: list.length, dupCount: c.duplicateCount, dupOf: c.duplicateOfClipId || '', cards: document.querySelectorAll('.clip-card').length, badge: document.querySelector('.clip-dup-badge')?.textContent?.trim() || '' };
  })()`);
  check('Background clip scan reports progress and groups duplicate clips',
    dupUiOk && scanState.state === 'done' && scanState.running === false && scanState.total === 2 && scanState.done === 2 && scanState.changed === 0 && scanState.skipped === 2 && scanState.failed === 0 &&
    scanState.listCount === 1 && scanState.dupCount === 1 && scanState.cards === 1 && /2 copies/.test(scanState.badge),
    JSON.stringify({ dupUiOk, scanState }));

  await click('#cl-duplicates');
  await waitFor(`!!document.getElementById('dup-modal') && document.querySelectorAll('#dup-body .dup-group').length >= 1`, 6000);
  const dupUi = await evaluate(`({ groups: document.querySelectorAll('#dup-body .dup-group').length, copies: document.querySelectorAll('#dup-body .dup-copy').length, keep: document.querySelectorAll('#dup-body .dup-keep').length, restore: !!document.getElementById('dup-restore') })`);
  await click('#dup-close');
  const dupClosed = await waitFor(`!document.getElementById('dup-modal')`, 3000);
  check('Duplicate Cleaner lists duplicate copies and offers keep-this-copy', dupUi.groups === 1 && dupUi.copies === 2 && dupUi.keep === 2 && dupClosed, JSON.stringify({ dupUi, dupClosed }));

  await click('#cl-fav');
  await sleep(350);
  const favCount = await evaluate(`document.querySelectorAll('.clip-card').length`);
  await evaluate(`(() => { const el = document.getElementById('cl-search'); if (el) { el.value = 'zzzz-no-match'; el.dispatchEvent(new Event('input', { bubbles: true })); } return true; })()`);
  await sleep(500);
  const noMatch = await evaluate(`({ cards: document.querySelectorAll('.clip-card').length, empty: !!document.querySelector('.empty-title') })`);
  await evaluate(`(() => { const el = document.getElementById('cl-search'); if (el) { el.value = 'smoke'; el.dispatchEvent(new Event('input', { bubbles: true })); } return true; })()`);
  await sleep(500);
  const searchCount = await evaluate(`document.querySelectorAll('.clip-card').length`);
  check('Clip favorites filter and search work', favCount === 1 && noMatch.cards === 0 && noMatch.empty && searchCount === 1, JSON.stringify({ favCount, noMatch, searchCount }));

  // 5c-3. Smart titles, local intelligence, clip text search and background export queue.
  const smartTitle = await evaluate(`(async () => {
    const inv = window.__nexusInvoke;
    const list = await inv('clips:list');
    const c = list[0] || {};
    const sr = await inv('search:query', { query: 'Fortnite' });
    const hits = Array.isArray(sr?.clips) ? sr.clips : [];
    return {
      title: c.title || '',
      suggested: c.suggestedTitle || '',
      cardName: document.querySelector('.clip-name')?.textContent?.trim() || '',
      searchFound: hits.some((x) => String(x.id) === String(c.id)),
      searchedTitle: (hits.find((x) => String(x.id) === String(c.id)) || {}).title || ''
    };
  })()`);
  check('Smart titles from linked matches appear on cards and in search',
    /Fortnite/.test(smartTitle.title) && /5 elims/.test(smartTitle.title) && /Fortnite/.test(smartTitle.cardName) && smartTitle.searchFound && /5 elims/.test(smartTitle.searchedTitle),
    JSON.stringify(smartTitle));

  const intel = await evaluate(`(async () => {
    const inv = window.__nexusInvoke;
    const list = await inv('clips:list');
    const clip = list[0];
    const analyzed = await inv('clips:analyzeAll', {});
    const after = await inv('clips:list');
    const c2 = (after[0] || {});
    const setRes = await inv('clips:setTranscript', { id: clip.id, text: 'clutch smoke test words' });
    const got = await inv('clips:getTranscript', { id: clip.id });
    const found = await inv('search:query', { query: 'clutch', searchClipText: true });
    const matches = Array.isArray(found?.clipTextMatches) ? found.clipTextMatches : [];
    await inv('clips:setTranscript', { id: clip.id, text: '' });
    const cleared = await inv('clips:getTranscript', { id: clip.id });
    return {
      clipId: clip.id,
      analyzed,
      setOk: !!setRes?.ok,
      score: c2.highlightScore,
      peak: c2.highlightPeakSeconds,
      gotText: got?.text || '',
      matches: matches.map((m) => ({ clipId: m.clipId, snippet: m.snippet || '' })),
      clearedText: cleared?.text || ''
    };
  })()`);
  check('Local highlight analysis and opt-in search inside clip text work',
    intel.analyzed?.ok && intel.analyzed.analyzed >= 1 && intel.analyzed.failed === 0 && typeof intel.score === 'number' && intel.setOk && /clutch/i.test(intel.gotText) && intel.matches.some((m) => String(m.clipId) === String(intel.clipId) && /clutch/i.test(m.snippet)) && !intel.clearedText,
    JSON.stringify(intel));

  const watchState = await evaluate(`window.__nexusInvoke('clips:watchStatus')`);
  check('Clip folder watcher is active for configured clip folders',
    !!watchState?.enabled && !!watchState?.watching && Array.isArray(watchState?.folders) && watchState.folders.length >= 1,
    JSON.stringify(watchState));

  const queuePath = join(studioExportDir, 'smoke-social-portrait.mp4');
  const queueJob = await evaluate(`(async () => {
    const inv = window.__nexusInvoke;
    const list = await inv('clips:list');
    const clip = list[0];
    const enq = await inv('clips:queueExport', {
      type: 'trim', clipId: clip.id, startSeconds: 0, endSeconds: 1,
      title: 'Smoke Social Clip', aspect: 'portrait', resolution: '720p',
      targetSizeMb: 0, burnTitle: true, outputPath: ${JSON.stringify(queuePath)}
    });
    if (!enq?.ok || !enq.job?.id) return { enq };
    let job = null;
    const t0 = Date.now();
    while (Date.now() - t0 < 30000) {
      const q = await inv('clips:exportQueue');
      const jobs = Array.isArray(q?.jobs) ? q.jobs : [];
      job = jobs.find((j) => j.id === enq.job.id) || null;
      if (job && ['done', 'failed', 'cancelled'].includes(job.status)) break;
      await new Promise((r) => setTimeout(r, 250));
    }
    return { enqOk: !!enq.ok, job };
  })()`);
  check('Background export queue builds a vertical social trim with burned title',
    queueJob.enqOk && queueJob.job?.status === 'done' && Number(queueJob.job?.progress) === 100 && exportFileOk(queuePath),
    JSON.stringify(queueJob));

  await click('#cl-exports-btn');
  await waitFor(`!!document.getElementById('export-queue-modal') && document.querySelectorAll('#export-queue-list .queue-row').length >= 1`, 5000);
  const queueUi = await evaluate(`({ modal: !!document.getElementById('export-queue-modal'), rows: document.querySelectorAll('#export-queue-list .queue-row').length, done: document.querySelectorAll('#export-queue-list .queue-status.is-done').length, folder: !!document.getElementById('export-queue-open-folder'), refresh: !!document.getElementById('export-queue-refresh') })`);
  await click('#export-queue-close');
  const queueClosed = await waitFor(`!document.getElementById('export-queue-modal')`, 3000);
  check('Export Queue window lists finished jobs with progress and folder controls', queueUi.modal && queueUi.rows >= 1 && queueUi.done >= 1 && queueUi.folder && queueUi.refresh && queueClosed, JSON.stringify({ queueUi, queueClosed }));

  await click('#cl-montage');
  await waitFor(`!!document.getElementById('montage-modal') && document.querySelectorAll('#montage-list .montage-row').length >= 1`, 4000);
  const montageSocialUi = await evaluate(`({ aspect: document.getElementById('montage-aspect')?.options?.length || 0, resolution: document.getElementById('montage-resolution')?.options?.length || 0, size: document.getElementById('montage-size')?.options?.length || 0, burn: !!document.getElementById('montage-burn-title'), privacy: !!document.getElementById('montage-privacy'), cutStart: document.querySelectorAll('#montage-list .montage-row .m-start').length, cutEnd: document.querySelectorAll('#montage-list .montage-row .m-end').length, best: document.querySelectorAll('#montage-list .montage-row .m-best').length })`);
  await click('#montage-close');
  const montageSocialClosed = await waitFor(`!document.getElementById('montage-modal')`, 3000);
  check('Montage Builder offers social shapes, target size, burned title, privacy and per-clip best cuts', montageSocialUi.aspect === 3 && montageSocialUi.resolution >= 2 && montageSocialUi.size >= 3 && montageSocialUi.burn && montageSocialUi.privacy && montageSocialUi.cutStart >= 1 && montageSocialUi.cutEnd >= 1 && montageSocialUi.best >= 1 && montageSocialClosed, JSON.stringify({ montageSocialUi, montageSocialClosed }));

  await click('.cl-share');
  await waitFor(`!!document.getElementById('clip-share-modal')`, 4000);
  const sharePrivacyUi = await evaluate(`({ title: !!document.getElementById('share-title-input'), hideName: !!document.getElementById('share-hide-name'), hideFolder: !!document.getElementById('share-hide-folder'), hideDate: !!document.getElementById('share-hide-date'), hideSize: !!document.getElementById('share-hide-size'), copyImg: !!document.getElementById('share-copy') })`);
  await click('#share-close');
  const sharePrivacyClosed = await waitFor(`!document.getElementById('clip-share-modal')`, 3000);
  check('Share card offers title and privacy controls for name, date, size and folder', Object.values(sharePrivacyUi).every(Boolean) && sharePrivacyClosed, JSON.stringify({ sharePrivacyUi, sharePrivacyClosed }));

  await click('#cl-duplicates');
  await waitFor(`!!document.getElementById('dup-modal') && document.querySelectorAll('#dup-body .dup-group').length >= 1`, 6000);
  await evaluate(`document.querySelector('#dup-body .dup-compare')?.click()`);
  await waitFor(`document.querySelectorAll('#dup-body .dup-compare-panel video').length >= 1`, 4000);
  const dupCompareUi = await evaluate(`({ compare: document.querySelectorAll('#dup-body .dup-compare').length, panel: document.querySelectorAll('#dup-body .dup-compare-panel').length, videos: document.querySelectorAll('#dup-body .dup-compare-panel video').length, recycle: document.querySelectorAll('#dup-body .dup-recycle').length })`);
  await click('#dup-close');
  const dupCompareClosed = await waitFor(`!document.getElementById('dup-modal')`, 3000);
  check('Duplicate Cleaner shows side-by-side video preview and a Recycle Bin action', dupCompareUi.compare >= 1 && dupCompareUi.panel >= 1 && dupCompareUi.videos >= 1 && dupCompareUi.recycle >= 1 && dupCompareClosed, JSON.stringify({ dupCompareUi, dupCompareClosed }));

  await click('#cl-review-queue');
  await waitFor(`!!document.getElementById('review-queue-modal')`, 4000);
  const reviewUi = await evaluate(`({ close: !!document.getElementById('rq-close'), hasQueue: !!document.getElementById('rq-progress'), empty: !!document.querySelector('#review-queue-modal .rq-empty') })`);
  await click('#rq-close');
  const reviewClosed = await waitFor(`!document.getElementById('review-queue-modal')`, 3000);
  check('Review Queue window opens with batch controls or an empty state', reviewUi.close && (reviewUi.hasQueue || reviewUi.empty) && reviewClosed, JSON.stringify({ reviewUi, reviewClosed }));

  // Dashboard stats button opens the tracker History & stats pane directly.
  await nav('dashboard');
  await sleep(700);
  await click('#dash-all-tracker');
  await waitFor(`!!document.querySelector('.tracker-tab.active[data-pane="stats"]')`, 5000);
  const dashStatsRoute = await evaluate(`({ active: document.querySelector('.tracker-tab.active')?.dataset.pane || '', statsVisible: !document.getElementById('tracker-pane-stats')?.classList.contains('hidden') })`);
  check('Dashboard "All stats" opens the tracker History & stats pane directly', dashStatsRoute.active === 'stats' && dashStatsRoute.statsVisible, JSON.stringify(dashStatsRoute));

  // 6. Tracker stats table + sorting.
  await nav('tracker');
  await waitFor(`!!document.querySelector('.tracker-hero')`, 4000);
  const trackerShell = await evaluate(`({
    tabs: [...document.querySelectorAll('.tracker-pane-tabs [data-pane]')].map((b) => b.dataset.pane),
    hero: !!document.querySelector('.tracker-hero'),
    heroText: document.querySelector('.tracker-hero')?.innerText || '',
    statusPane: !!document.getElementById('tracker-pane-status'),
    testBtns: document.querySelectorAll('[data-test]').length
  })`);
  check('Tracker has no Status tab or dead test buttons', JSON.stringify(trackerShell.tabs) === JSON.stringify(['games', 'stats']) && trackerShell.hero && !trackerShell.statusPane && trackerShell.testBtns === 0, JSON.stringify(trackerShell));
  check('Tracker explains session mode when record-all-games is off', /SESSION MODE/i.test(trackerShell.heroText) && /start a session/i.test(trackerShell.heroText) && !/Sessions start and end by themselves/i.test(trackerShell.heroText), trackerShell.heroText.replace(/\s+/g, ' ').slice(0, 180));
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

  // 6a. Tracker tools: favorite, favorites filter, search and CSV export button.
  const favTargetId = await evaluate(`document.querySelector('#tracker-stats-table tbody tr[data-match-row]')?.dataset.matchRow || ''`);
  await evaluate(`document.querySelector('#tracker-stats-table [data-fav-match]')?.click()`);
  await sleep(800);
  const favState = await evaluate(`({ active: document.querySelectorAll('.tr-fav-btn.is-fav').length, rows: document.querySelectorAll('#tracker-stats-table tbody tr[data-match-row]').length })`);
  const favDb = (() => {
    try {
      const d = new Database(join(dataDir, 'nexus.db'), { readonly: true });
      const row = d.query('SELECT is_favorite, corrected FROM tracked_matches WHERE id = ?').get(favTargetId);
      d.close();
      return { fav: row?.is_favorite, corrected: row?.corrected };
    } catch { return {}; }
  })();
  await click('#tracker-fav-toggle');
  await sleep(450);
  const favFilterRows = await evaluate(`document.querySelectorAll('#tracker-stats-table tbody tr[data-match-row]').length`);
  await click('#tracker-fav-toggle');
  await sleep(450);
  await evaluate(`(() => { const el = document.getElementById('tracker-stat-search'); if (el) { el.value = 'zzzz-no-match'; el.dispatchEvent(new Event('input', { bubbles: true })); } return true; })()`);
  await sleep(450);
  const searchNone = await evaluate(`({ rows: document.querySelectorAll('#tracker-stats-table tbody tr[data-match-row]').length, empty: document.querySelector('#tracker-stats-table .tr-empty')?.textContent || '' })`);
  await evaluate(`(() => { const el = document.getElementById('tracker-stat-search'); if (el) { el.value = 'Ascent'; el.dispatchEvent(new Event('input', { bubbles: true })); } return true; })()`);
  await sleep(450);
  const searchOne = await evaluate(`({ rows: [...document.querySelectorAll('#tracker-stats-table tbody tr[data-match-row]')].map(r => r.innerText), hasInput: !!document.getElementById('tracker-stat-search'), exportBtn: !!document.getElementById('tracker-export-csv'), count: document.querySelector('.tracker-stat-count')?.textContent?.trim() || '' })`);
  check('Tracker favorites, favorites filter and search work',
    favState.active === 1 && favState.rows === statRows && favDb.fav === 1 && favDb.corrected === 0 && favFilterRows === 1 && searchNone.rows === 0 && /No matches/i.test(searchNone.empty) && searchOne.rows.length === 1 && /Ascent/.test(searchOne.rows[0]) && searchOne.hasInput && searchOne.exportBtn,
    JSON.stringify({ favState, favDb, favFilterRows, searchNone, searchOne: { rows: searchOne.rows.length, hasInput: searchOne.hasInput, exportBtn: searchOne.exportBtn, count: searchOne.count } }));
  await evaluate(`(() => { const el = document.getElementById('tracker-stat-search'); if (el) { el.value = ''; el.dispatchEvent(new Event('input', { bubbles: true })); } return true; })()`);
  await sleep(450);

  // 6a-2. Command palette finds tracked matches and clips; opening a tracked match highlights it.
  await evaluate(`window.dispatchEvent(new KeyboardEvent('keydown', { key: 'k', ctrlKey: true }))`);
  await waitFor(`!!document.getElementById('cmd-search')`, 3000);
  await sleep(600);
  await evaluate(`(() => { const el = document.getElementById('cmd-search'); el.value = 'smoke-clip'; el.dispatchEvent(new Event('input', { bubbles: true })); return true; })()`);
  await sleep(350);
  const palClip = await evaluate(`[...document.querySelectorAll('.cmd-item')].some(el => /Clip/.test(el.innerText) && /smoke-clip/.test(el.innerText))`);
  await evaluate(`(() => { const el = document.getElementById('cmd-search'); el.value = 'Ascent'; el.dispatchEvent(new Event('input', { bubbles: true })); return true; })()`);
  await sleep(350);
  const palTrackedItems = await evaluate(`[...document.querySelectorAll('.cmd-item')].filter(el => /Tracked/.test(el.innerText) && /Ascent/.test(el.innerText)).length`);
  await evaluate(`(() => { const el = [...document.querySelectorAll('.cmd-item')].find(x => /Tracked/.test(x.innerText) && /Ascent/.test(x.innerText)); el?.click(); return !!el; })()`);
  const palOpened = await waitFor(`!!document.querySelector('.tracker-table tr.tr-highlight')`, 5000);
  const palResult = await evaluate(`({ row: document.querySelector('.tracker-table tr.tr-highlight')?.innerText || '', pane: document.querySelector('.tracker-tab.active[data-pane]')?.dataset.pane || '', tab: document.querySelector('.tracker-tab.active[data-tab]')?.dataset.tab || '' })`);
  check('Command palette finds tracked matches and clips and opens the match',
    palClip && palTrackedItems >= 1 && palOpened && /Ascent/.test(palResult.row) && palResult.pane === 'stats' && palResult.tab === 'valorant',
    JSON.stringify({ palClip, palTrackedItems, palOpened, palResult: { ...palResult, row: palResult.row.slice(0, 80) } }));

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
  const digestWithClip = await evaluate(`({ stats: [...document.querySelectorAll('#dash-weekly-digest .dash-digest-stat strong')].map(n => n.textContent.trim()), top: !!document.getElementById('dash-digest-play'), thumb: !!document.querySelector('#dash-weekly-digest .dash-digest-thumb[data-clip-id]'), name: document.querySelector('#dash-weekly-digest .dash-digest-top-name')?.textContent?.trim() || '' })`);
  check('Dashboard weekly digest counts this week clips and shows the top clip', digestWithClip.stats.join(',') === '1,1,1,1' && digestWithClip.top && digestWithClip.thumb && digestWithClip.name === 'smoke-clip.mp4', JSON.stringify(digestWithClip));
  check('Dashboard game tile shows deaths and assists without disclaimer text', /AVG DEATHS/i.test(dashData.fnTile) && /AVG ASSISTS/i.test(dashData.fnTile) && !/real values only/i.test(dashData.tileText) && !/missing stats/i.test(dashData.tileText), dashData.fnTile.replace(/\s+/g, ' ').slice(0, 160));
  const dashGames = await evaluate(`(() => {
    const tiles = [...document.querySelectorAll('.dash-game-tile')];
    const widths = tiles.map(t => Math.round(t.getBoundingClientRect().width));
    const grid = document.querySelector('.dash-games-grid')?.getBoundingClientRect();
    const segs = [...document.querySelectorAll('.game-share-seg')].map(s => Math.round(s.getBoundingClientRect().width));
    const legend = [...document.querySelectorAll('.game-share-legend span')].map(s => s.textContent.trim());
    const widgetText = document.querySelector('[data-widget="games"]')?.innerText || '';
    const supportedVisible = document.querySelectorAll('.dash-supported-tile').length;
    return { games: tiles.map(t => t.dataset.gameTile), widths, gridW: grid ? Math.round(grid.width) : 0, segs, legend, supportedVisible, hasUnplayed: /League of Legends|Dota 2|Rocket League|PUBG/i.test(widgetText) };
  })()`);
  const dashEqual = dashGames.widths.length === 3 && Math.max(...dashGames.widths) - Math.min(...dashGames.widths) <= 1;
  check('Dashboard Your Games shows only played games in equal categories (3 games = 33% each)',
    JSON.stringify(dashGames.games) === JSON.stringify(['valorant', 'cs2', 'fortnite']) && dashEqual &&
    Math.abs((dashGames.widths.reduce((a, b) => a + b, 0) + 20) - dashGames.gridW) <= 4 &&
    dashGames.segs.length === 3 && dashGames.legend.length === 3 && dashGames.legend.every(t => /33%/.test(t)) &&
    !dashGames.hasUnplayed && dashGames.supportedVisible === 0,
    JSON.stringify(dashGames));

  await waitFor(`document.querySelectorAll('[data-widget="career"] .career-heat-cell').length === 112`, 5000);
  const careerState = await evaluate(`(() => {
    const w = document.querySelector('[data-widget="career"]');
    if (!w) return null;
    return {
      title: w.querySelector('.card-title')?.innerText?.trim() || '',
      kpis: [...w.querySelectorAll('.career-kpi')].map(k => [k.querySelector('span')?.textContent?.trim(), k.querySelector('strong')?.textContent?.trim()]),
      records: w.querySelector('.career-records')?.innerText?.replace(/\\s+/g, ' ') || '',
      heatCells: w.querySelectorAll('.career-heat-cell').length,
      heatFilled: w.querySelectorAll('.career-heat-cell:not(.lvl-0)').length,
      ach: w.querySelectorAll('.career-ach').length,
      hasAchievements: /Achievements/i.test(w.innerText || ''),
      hasGoalsUi: !!document.getElementById('dash-career-goals') || /Weekly Goals|Set Goals|This week/i.test(w.innerText || ''),
      favStar: !!w.parentElement?.parentElement?.querySelector('.dash-fav-star') || !!document.querySelector('.dash-fav-star')
    };
  })()`);
  check('Career shows records and activity heatmap without goals or achievements',
    !!careerState && careerState.title === 'Career' && careerState.kpis.length === 4 && /Most eliminations/i.test(careerState.records) && /22/.test(careerState.records) && /Best K\/D/i.test(careerState.records) && /Most played game/i.test(careerState.records) && /Valorant/i.test(careerState.records) && careerState.heatCells === 112 && careerState.heatFilled >= 1 && careerState.ach === 0 && !careerState.hasAchievements && !careerState.hasGoalsUi,
    JSON.stringify(careerState).slice(0, 500));

  const careerApi = await evaluate(`(async () => {
    const c = await window.__nexusInvoke('stats:career');
    let goalsRoute = 'ok';
    try { await window.__nexusInvoke('goals:save', { weeklyMatchGoal: 1, weeklyWinGoal: 1 }); } catch (e) { goalsRoute = 'rejected'; }
    return { goalsFields: ['weeklyMatchGoal', 'weeklyWinGoal', 'weekMatches', 'weekWins'].filter(k => k in c), achievementsField: 'achievements' in c, goalsRoute };
  })()`);
  check('Career API has no weekly goals or achievements', careerApi.goalsFields.length === 0 && !careerApi.achievementsField && careerApi.goalsRoute === 'rejected', JSON.stringify(careerApi));

  // 6c-2. CSV export writes real files for tracked matches and the archived match table.
  const trackedCsvPath = join(dataDir, 'smoke-tracked.csv');
  const matchesCsvPath = join(dataDir, 'smoke-matches.csv');
  const trackedCsvRes = await evaluate(`window.__nexusInvoke('tracking:exportCsv', { path: ${JSON.stringify(trackedCsvPath)} })`);
  const trackedCsvLines = readFileSync(trackedCsvPath, 'utf8').trim().split(/\r?\n/);
  const matchesCsvRes = await evaluate(`window.__nexusInvoke('matches:exportCsv', { path: ${JSON.stringify(matchesCsvPath)} })`);
  const matchesCsvLines = readFileSync(matchesCsvPath, 'utf8').trim().split(/\r?\n/);
  check('Tracked and archived CSV exports write headers, rows and favorite flags',
    trackedCsvRes.ok && trackedCsvRes.count >= 6 && /^DateUTC,Game,Session/.test(trackedCsvLines[0]) && trackedCsvLines.length === trackedCsvRes.count + 1 &&
    trackedCsvLines.some(l => /,Yes,/.test(l)) && trackedCsvLines.some(l => /Ascent/.test(l)) && trackedCsvLines.some(l => /ranked session/.test(l)) &&
    matchesCsvRes.ok && matchesCsvRes.count >= 2 && /^Label,Session,Tournament/.test(matchesCsvLines[0]) && matchesCsvLines.length === matchesCsvRes.count + 1 && matchesCsvLines.some(l => /replay\.replay/.test(l)),
    JSON.stringify({ tracked: { res: trackedCsvRes, lines: trackedCsvLines.length }, matches: { res: matchesCsvRes, lines: matchesCsvLines.length } }));

  // 6c-3. Dashboard Recent Matches star toggles a favorite without marking the match corrected.
  const favRowBefore = await evaluate(`(() => { const b = [...document.querySelectorAll('[data-dash-fav]')].find(x => !x.classList.contains('is-fav')); return b ? { id: b.dataset.dashFav, next: b.dataset.favNext } : null; })()`);
  const favRowDbBefore = (() => {
    try { const d = new Database(join(dataDir, 'nexus.db'), { readonly: true }); const r = d.query('SELECT is_favorite, corrected FROM tracked_matches WHERE id = ?').get(favRowBefore?.id || ''); d.close(); return r || {}; } catch { return {}; }
  })();
  if (favRowBefore) {
    await evaluate(`document.querySelector('[data-dash-fav="${favRowBefore.id}"]')?.click()`);
    await waitFor(`document.querySelector('[data-dash-fav="${favRowBefore.id}"]')?.classList.contains('is-fav')`, 5000);
  }
  const favRowDbOn = (() => {
    try { const d = new Database(join(dataDir, 'nexus.db'), { readonly: true }); const r = d.query('SELECT is_favorite, corrected FROM tracked_matches WHERE id = ?').get(favRowBefore?.id || ''); d.close(); return r || {}; } catch { return {}; }
  })();
  if (favRowBefore) {
    await evaluate(`document.querySelector('[data-dash-fav="${favRowBefore.id}"]')?.click()`);
    await waitFor(`!document.querySelector('[data-dash-fav="${favRowBefore.id}"]')?.classList.contains('is-fav')`, 5000);
  }
  const favRowDbOff = (() => {
    try { const d = new Database(join(dataDir, 'nexus.db'), { readonly: true }); const r = d.query('SELECT is_favorite, corrected FROM tracked_matches WHERE id = ?').get(favRowBefore?.id || ''); d.close(); return r || {}; } catch { return {}; }
  })();
  check('Dashboard Recent Matches star toggles favorite without marking the match corrected',
    !!favRowBefore && favRowDbBefore.is_favorite === 0 && favRowDbBefore.corrected === 0 && favRowDbOn.is_favorite === 1 && favRowDbOn.corrected === 0 && favRowDbOff.is_favorite === 0 && favRowDbOff.corrected === 0,
    JSON.stringify({ favRowBefore, favRowDbBefore, favRowDbOn, favRowDbOff }));

  // 6c-4. Dashboard Recent Matches: bigger star, Edit/Open actions and Favorites filter.
  const dashFav2 = await evaluate(`(() => { const b = [...document.querySelectorAll('[data-dash-fav]')].find(x => !x.classList.contains('is-fav')); return b ? { id: b.dataset.dashFav, starW: Math.round(b.getBoundingClientRect().width), starH: Math.round(b.getBoundingClientRect().height), edit: !!document.querySelector('[data-dash-edit]'), open: !!document.querySelector('[data-dash-open]'), filter: !!document.getElementById('dash-fav-filter') } : null; })()`);
  if (dashFav2) {
    await evaluate(`document.querySelector('[data-dash-fav="${dashFav2.id}"]')?.click()`);
    await waitFor(`document.querySelector('[data-dash-fav="${dashFav2.id}"]')?.classList.contains('is-fav')`, 5000);
  }
  await click('#dash-fav-filter');
  await waitFor(`document.getElementById('dash-fav-filter')?.getAttribute('aria-pressed') === 'true'`, 5000);
  await sleep(400);
  const dashFilterOn = await evaluate(`(() => { const rows = [...document.querySelectorAll('[data-widget="recentMatches"] tbody tr')]; return { pressed: document.getElementById('dash-fav-filter')?.getAttribute('aria-pressed'), rows: rows.length, allFav: rows.length > 0 && rows.every(r => !!r.querySelector('.dash-fav-btn.is-fav')) }; })()`);
  await click('#dash-fav-filter');
  await waitFor(`document.getElementById('dash-fav-filter')?.getAttribute('aria-pressed') === 'false'`, 5000);
  await sleep(300);
  await evaluate(`document.querySelector('[data-dash-fav="${dashFav2?.id}"]')?.click()`);
  await waitFor(`document.querySelector('[data-dash-fav="${dashFav2?.id}"]') && !document.querySelector('[data-dash-fav="${dashFav2?.id}"]')?.classList.contains('is-fav')`, 5000);
  await click('[data-dash-edit]');
  await waitFor(`!!document.getElementById('em-save')`, 5000);
  const dashEditOpen = await evaluate(`({ title: document.querySelector('#modal-container .modal-title')?.textContent || '', tracker: document.getElementById('page-title')?.textContent === 'Auto Tracking', statsPane: !!document.querySelector('.tracker-tab.active[data-pane="stats"]') });`);
  await click('#em-cancel');
  await sleep(300);
  await nav('dashboard');
  await waitFor(`!!document.querySelector('[data-dash-open]')`, 4000);
  await click('[data-dash-open]');
  const dashOpenOk = await waitFor(`!!document.querySelector('.tracker-table tr.tr-highlight')`, 5000);
  check('Dashboard Recent Matches has a bigger star, Edit/Open actions and a Favorites filter',
    !!dashFav2 && dashFav2.starW >= 22 && dashFav2.starH >= 22 && dashFav2.edit && dashFav2.open && dashFav2.filter &&
    dashFilterOn.pressed === 'true' && dashFilterOn.rows >= 1 && dashFilterOn.allFav &&
    /Details & Correction|^Edit /.test(dashEditOpen.title) && dashEditOpen.tracker && dashEditOpen.statsPane && dashOpenOk,
    JSON.stringify({ dashFav2, dashFilterOn, dashEditOpen, dashOpenOk }));
  await nav('dashboard');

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
  const cmpSimple = await evaluate(`({
    modes: [...document.querySelectorAll('#cmp-controls [data-mode]')].map(b => b.textContent.trim()),
    quickBtn: !!document.getElementById('cmp-quick-last10') || !!document.getElementById('cmp-quick-all30'),
    periodPicker: !!document.querySelector('#cmp-controls select[data-role="period"]'),
    trendChart: !!document.querySelector('.cmp-trend') || !!document.querySelector('[data-trend-metric]')
  })`);
  check('Compare has only two sessions and two matches (no time ranges, quick presets or trend chart)',
    cmpSimple.modes.join(',') === 'Two sessions,Two matches' && !cmpSimple.quickBtn && !cmpSimple.periodPicker && !cmpSimple.trendChart,
    JSON.stringify(cmpSimple));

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
  const presetEffect = await evaluate(`(() => { const chip = document.querySelectorAll('.t-preset-chip')[1]; if (!chip) return null; const before = document.getElementById('tm-elim-pts').value + '|' + document.querySelectorAll('#tm-rules .t-rule-row').length; chip.click(); return { active: chip.classList.contains('active'), before, after: document.getElementById('tm-elim-pts').value + '|' + document.querySelectorAll('#tm-rules .t-rule-row').length, fmt: document.getElementById('tm-format')?.value || '' }; })()`);
  check('Tournament preset chip applies its scoring rules', !!presetEffect && presetEffect.active, JSON.stringify(presetEffect));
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

  const trackAllDefault = await evaluate(`({ exists: !!document.getElementById('set-track-all'), checked: document.getElementById('set-track-all')?.checked, text: document.getElementById('set-track-all')?.closest('.set-row')?.innerText || '' })`);
  check('Settings has the record-all-games switch off by default',
    trackAllDefault.exists && trackAllDefault.checked === false && /Track all games when Auto Tracking is enabled/i.test(trackAllDefault.text),
    JSON.stringify(trackAllDefault).slice(0, 200));
  await evaluate(`(() => { const el = document.getElementById('set-track-all'); el.checked = true; el.dispatchEvent(new Event('change', { bubbles: true })); return true; })()`);
  await sleep(1100);
  const trackAllSavedOn = readSetting('app_settings_v1')?.trackAllGamesWhenEnabled === true;
  await evaluate(`(() => { const el = document.getElementById('set-track-all'); el.checked = false; el.dispatchEvent(new Event('change', { bubbles: true })); return true; })()`);
  await sleep(1100);
  const trackAllSavedOff = readSetting('app_settings_v1')?.trackAllGamesWhenEnabled === false;
  check('Track all games setting saves on and off', trackAllSavedOn && trackAllSavedOff, `on=${trackAllSavedOn} off=${trackAllSavedOff}`);
  const settingsCopy = await evaluate(`({ replayTitle: /Replay Archive/.test(document.getElementById('view-root')?.innerText || ''), fortniteArchive: /Fortnite Replay Archive|Demos folder/.test(document.getElementById('view-root')?.innerText || '') })`);
  check('Settings replay archive wording is multi-game', settingsCopy.replayTitle && !settingsCopy.fortniteArchive, JSON.stringify(settingsCopy));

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

  // 14b. Tournaments: create and delete with Undo.
  await nav('tournaments');
  await sleep(600);
  await click('#t-new-btn');
  await waitFor(`!!document.getElementById('tm-name')`, 3000);
  await evaluate(`(() => { document.getElementById('tm-name').value = 'Smoke Cup'; document.getElementById('tm-region').value = 'NA'; return true; })()`);
  await click('#tm-save');
  await waitFor(`(document.getElementById('view-root')?.innerText || '').includes('Smoke Cup')`, 5000);
  const tourCreated = await evaluate(`({ title: document.querySelector('.card h3')?.textContent?.trim() || '', pick: [...document.querySelectorAll('.t-pick')].some(e => e.innerText.includes('Smoke Cup')) })`);
  check('Tournament create saves and selects the event', tourCreated.pick && tourCreated.title === 'Smoke Cup', JSON.stringify(tourCreated));

  const tourSessionsStart = await evaluate(`({ addBtn: !!document.getElementById('t-add-sessions-btn') || !!document.getElementById('t-empty-add'), startBtn: !!document.getElementById('t-start-session-btn'), noShare: !document.getElementById('t-share-btn') })`);
  await click('#t-add-sessions-btn');
  await waitFor(`!!document.querySelector('.tour-add-cb')`, 3000);
  await evaluate(`(() => { ['smoke-sess-val', 'smoke-sess-fn'].forEach(id => { const cb = document.querySelector('.tour-add-cb[data-id="' + id + '"]'); if (cb) cb.checked = true; }); return true; })()`);
  await click('#ta-save');
  await waitFor(`document.querySelectorAll('.tour-session-row').length === 2`, 5000);
  const tourLinked = await evaluate(`({
    rows: [...document.querySelectorAll('.tour-session-row')].map(r => (r.querySelector('.tour-session-name')?.textContent || '').trim()),
    stats: Object.fromEntries([...document.querySelectorAll('.tour-stat')].map(s => [(s.querySelector('span')?.textContent || '').trim(), (s.querySelector('strong')?.textContent || '').trim()])),
    pickCount: document.querySelector('.t-pick.active .tour-pick-count')?.textContent?.trim() || '',
    presetChips: document.querySelectorAll('.t-preset-chip').length
  })`);
  check('Tournament stores linked sessions with multi-game totals and tracked scoring',
    tourSessionsStart.addBtn && tourSessionsStart.startBtn && tourSessionsStart.noShare &&
    tourLinked.rows.length === 2 && tourLinked.rows.some(r => /Valorant/.test(r)) && tourLinked.rows.some(r => /Fortnite/.test(r)) &&
    tourLinked.stats.Sessions === '2' && tourLinked.stats.Matches === '4' && tourLinked.stats.Wins === '2' && tourLinked.stats.Eliminations === '59' &&
    tourLinked.stats.Points === '188' && /^2\s*sessions$/i.test(tourLinked.pickCount) && tourLinked.presetChips === 0,
    JSON.stringify({ tourSessionsStart, tourLinked }));

  await click('#t-del-btn');
  await waitFor(`!!document.getElementById('td-yes')`, 3000);
  await click('#td-yes');
  await sleep(1000);
  const tourDeleted = await evaluate(`({ gone: ![...document.querySelectorAll('.t-pick')].some(e => e.innerText.includes('Smoke Cup')), undo: [...document.querySelectorAll('.toast-action')].pop()?.textContent?.trim() || '' })`);
  await evaluate(`[...document.querySelectorAll('.toast-action')].pop()?.click()`);
  await waitFor(`[...document.querySelectorAll('.t-pick')].some(e => e.innerText.includes('Smoke Cup'))`, 6000);
  const tourRestored = await evaluate(`[...document.querySelectorAll('.t-pick')].some(e => e.innerText.includes('Smoke Cup'))`);
  check('Tournament delete can be undone', tourDeleted.gone && tourDeleted.undo === 'Undo' && tourRestored, JSON.stringify({ tourDeleted, tourRestored }));

  // 14c. Matches & Stats: edit stats, search, delete with Undo, charts.
  await nav('matches');
  await sleep(800);
  const matchRowsBefore = await evaluate(`document.querySelectorAll('#matches-table tbody tr').length`);
  check('Matches library lists archived matches', matchRowsBefore >= 2, `${matchRowsBefore} rows`);
  await click('.m-edit[data-id="smoke-arch-fn-1"]');
  await waitFor(`!!document.getElementById('em-place')`, 3000);
  await evaluate(`(() => { document.getElementById('em-place').value = '2'; document.getElementById('em-elims').value = '9'; document.getElementById('em-drop').value = 'Seaport City'; return true; })()`);
  await click('#em-save');
  await sleep(1000);
  const editedText = await evaluate(`(() => { const rows = [...document.querySelectorAll('#matches-table tbody tr')]; const r = rows.find(x => x.innerText.includes('Seaport City')); return r ? r.innerText.replace(/\\s+/g, ' ') : ''; })()`);
  const editedDb = (() => {
    try {
      const d = new Database(join(dataDir, 'nexus.db'), { readonly: true });
      const row = d.query(`SELECT placement, eliminations, drop_spot FROM matches WHERE id = 'smoke-arch-fn-1'`).get();
      d.close();
      return row || {};
    } catch { return {}; }
  })();
  check('Match stats edit saves placement, eliminations and drop spot', editedText.includes('#2') && editedText.includes('Seaport City') && editedDb.placement === 2 && editedDb.eliminations === 9 && editedDb.drop_spot === 'Seaport City', JSON.stringify({ editedText: editedText.slice(0, 120), editedDb }));

  await evaluate(`(() => { const el = document.getElementById('m-search'); if (el) { el.value = 'Seaport'; el.dispatchEvent(new Event('input', { bubbles: true })); } return true; })()`);
  await sleep(500);
  const searchRows = await evaluate(`document.querySelectorAll('#matches-table tbody tr').length`);
  await evaluate(`(() => { const el = document.getElementById('m-search'); if (el) { el.value = ''; el.dispatchEvent(new Event('input', { bubbles: true })); } return true; })()`);
  await sleep(500);
  check('Matches search filters the archive', searchRows === 1, `${searchRows} row(s)`);

  await click('.m-del[data-id="smoke-arch-fn-2"]');
  await waitFor(`!!document.getElementById('md-yes')`, 3000);
  await click('#md-yes');
  await sleep(1000);
  const afterDel = await evaluate(`({ rows: document.querySelectorAll('#matches-table tbody tr').length, hasUndo: !!document.querySelector('.toast-action') })`);
  await evaluate(`[...document.querySelectorAll('.toast-action')].pop()?.click()`);
  await waitFor(`document.querySelectorAll('#matches-table tbody tr').length === ${matchRowsBefore}`, 6000);
  const afterUndo = await evaluate(`document.querySelectorAll('#matches-table tbody tr').length`);
  check('Archived match delete removes the row and Undo restores it', afterDel.rows === matchRowsBefore - 1 && afterDel.hasUndo && afterUndo === matchRowsBefore, JSON.stringify({ afterDel, afterUndo }));

  await click('.tab-btn[data-tab="analytics"]');
  await sleep(900);
  const charts = await evaluate(`({ canvases: [...document.querySelectorAll('.chart-canvas')].map(c => ({ id: c.id, w: c.width, h: c.height })), tabActive: document.querySelector('.tab-btn.active')?.dataset.tab || '' })`);
  check('Matches analytics tab draws charts', charts.tabActive === 'analytics' && charts.canvases.length >= 2 && charts.canvases.every(c => c.w > 0 && c.h > 0), JSON.stringify(charts));
  await click('.tab-btn[data-tab="library"]');
  await sleep(500);

  // 14d. Tracker correction, tracked match delete, Data & Repair restore, backup and repair.
  await nav('tracker');
  await sleep(800);
  await click('[data-pane="stats"]');
  await sleep(800);
  const trackRowsBefore = await evaluate(`document.querySelectorAll('#tracker-stats-table tbody tr[data-match-row]').length`);
  const editRowId = await evaluate(`document.querySelector('#tracker-stats-table tbody tr[data-match-row]')?.dataset.matchRow || ''`);
  await evaluate(`document.querySelector('#tracker-stats-table [data-edit-match]')?.click()`);
  await waitFor(`!!document.getElementById('em-k')`, 3000);
  const editModalTools = await evaluate(`({ sessionSelect: !!document.getElementById('em-session'), sessionOptions: document.getElementById('em-session')?.options.length || 0 })`);
  await evaluate(`(() => { document.getElementById('em-k').value = '99'; const s = document.getElementById('em-session'); if (s) { s.value = 'smoke-sess-cs2'; s.dispatchEvent(new Event('change', { bubbles: true })); } return true; })()`);
  await click('#em-save');
  await sleep(1000);
  const trackedEdited = await evaluate(`(() => { const rows = [...document.querySelectorAll('#tracker-stats-table tbody tr[data-match-row]')]; const r = rows.find(x => x.innerText.includes('CORRECTED')); return { text: r?.innerText?.replace(/\\s+/g, ' ') || '', rows: rows.length } })()`);
  const movedDb = (() => {
    try {
      const d = new Database(join(dataDir, 'nexus.db'), { readonly: true });
      const row = d.query('SELECT session_id, corrected FROM tracked_matches WHERE id = ?').get(editRowId);
      d.close();
      return { session: row?.session_id, corrected: row?.corrected };
    } catch { return {}; }
  })();
  check('Tracked match correction saves, marks the row and can move it to another session',
    editModalTools.sessionSelect && editModalTools.sessionOptions >= 5 && trackedEdited.rows === trackRowsBefore && trackedEdited.text.includes('99') && trackedEdited.text.includes('CORRECTED') && movedDb.session === 'smoke-sess-cs2' && movedDb.corrected === 1,
    JSON.stringify({ editModalTools, trackedEdited, movedDb }));

  await evaluate(`document.querySelector('#tracker-stats-table [data-delete-match]')?.click()`);
  await waitFor(`!!document.getElementById('dm-yes')`, 3000);
  await click('#dm-yes');
  await sleep(1000);
  const afterTrackDelete = await evaluate(`document.querySelectorAll('#tracker-stats-table tbody tr[data-match-row]').length`);
  check('Tracked match delete removes the row', afterTrackDelete === trackRowsBefore - 1, `${trackRowsBefore} -> ${afterTrackDelete}`);

  await nav('data');
  await waitFor(`!!document.getElementById('data-backup-now')`, 5000);
  const dataViewBefore = await evaluate(`({ tiles: document.querySelectorAll('.stat-tile').length, integrity: [...document.querySelectorAll('.data-page .badge')].some(b => (b.textContent || '').trim() === 'Integrity OK'), deleted: document.querySelectorAll('.data-restore-deleted').length, backups: document.querySelectorAll('.data-restore-backup').length })`);
  await evaluate(`document.querySelector('.data-restore-deleted')?.click()`);
  await sleep(1100);
  const dataAfterRestore = await evaluate(`({ deleted: document.querySelectorAll('.data-restore-deleted').length })`);
  await nav('tracker');
  await sleep(700);
  await click('[data-pane="stats"]');
  await sleep(800);
  const rowsAfterRestore = await evaluate(`document.querySelectorAll('#tracker-stats-table tbody tr[data-match-row]').length`);
  check('Data view lists deleted items and restores a deleted tracked match', dataViewBefore.tiles >= 6 && dataViewBefore.integrity === true && dataViewBefore.deleted >= 1 && dataAfterRestore.deleted === dataViewBefore.deleted - 1 && rowsAfterRestore === trackRowsBefore, JSON.stringify({ dataViewBefore, dataAfterRestore, rowsAfterRestore }));

  await nav('data');
  await waitFor(`!!document.getElementById('data-backup-now')`, 5000);
  await click('#data-backup-now');
  await sleep(1400);
  const backupsAfter = await evaluate(`document.querySelectorAll('.data-restore-backup').length`);
  await click('#data-repair');
  await sleep(1800);
  const repairState = await evaluate(`({ notices: document.querySelectorAll('.data-page .notice-bar').length, integrity: [...document.querySelectorAll('.data-page .badge')].some(b => (b.textContent || '').trim() === 'Integrity OK'), errors: [...document.querySelectorAll('.toast.error')].map(t => t.innerText) })`);
  check('Data view backup now adds a backup and repair finishes cleanly', backupsAfter === dataViewBefore.backups + 1 && repairState.integrity === true && repairState.notices >= 2 && repairState.errors.length === 0, JSON.stringify({ backupsAfter, repairState }));

  // 13b. Archive health: missing file, duplicate entry and orphan file, then relink and remove with Undo.
  const movedReplayDir = join(dataDir, 'Replays', 'Moved');
  mkdirSync(movedReplayDir, { recursive: true });
  const movedReplayPath = join(movedReplayDir, 'smoke-moved.replay');
  writeFileSync(movedReplayPath, Buffer.alloc(48, 5));
  mkdirSync(join(dataDir, 'Replays'), { recursive: true });
  const orphanReplayPath = join(dataDir, 'Replays', 'orphan-smoke.replay');
  writeFileSync(orphanReplayPath, Buffer.alloc(32, 3));
  {
    const d = new Database(join(dataDir, 'nexus.db'));
    d.exec('PRAGMA busy_timeout = 4000;');
    const existingFnFile = d.query("SELECT archived_file_path FROM matches WHERE id = 'smoke-arch-fn-1'").get()?.archived_file_path || '';
    const insIssue = d.prepare(`INSERT OR REPLACE INTO matches (id, session_id, tournament_id, game_number, label, original_file_name, original_file_path, archived_file_path, file_hash, file_size_bytes, recorded_at_utc, duration_seconds, changelist, is_encrypted, mode, placement, eliminations, deaths, assists, damage_dealt, damage_taken, drop_spot, tags, notes, created_at_utc) VALUES (?, 'smoke-sess-fn', NULL, ?, ?, ?, ?, ?, ?, ?, ?, 600, NULL, 0, 'Solo', 4, ?, ?, ?, ?, NULL, 'Tilted', '', '', ?)`);
    insIssue.run('smoke-arch-missing', 2, 'Missing Game', 'missing.replay', '', join(dataDir, 'Replays', 'Gone', 'missing.replay'), 'arch-smoke-missing-hash', 20, new Date(now).toISOString(), 2, 1, 0, 500, archivedCreated);
    insIssue.run('smoke-arch-dup', 3, 'Duplicate Game', 'dup.replay', '', existingFnFile, 'arch-smoke-fn-1', 0, new Date(now).toISOString(), 1, 1, 0, 100, new Date(now + 5000).toISOString());
    d.close();
  }
  await nav('data');
  await waitFor(`document.querySelectorAll('#archive-issue-list .archive-issue-row').length >= 3`, 6000);
  await waitFor(`!!document.querySelector('.health-check-row[data-check="archive"] .health-open-route')`, 6000);
  const archiveOpenBefore = await evaluate(`(() => { const t = document.getElementById('archive-health-card'); const v = document.getElementById('view-root'); return { top: t.getBoundingClientRect().top - v.getBoundingClientRect().top, scrollTop: v.scrollTop }; })()`);
  await click('.health-check-row[data-check="archive"] .health-open-route');
  const archiveJumped = await waitFor(`(() => { const t = document.getElementById('archive-health-card'); const v = document.getElementById('view-root'); const r = t.getBoundingClientRect(); const vr = v.getBoundingClientRect(); return r.top >= vr.top - 4 && r.top <= vr.top + 120; })()`, 3000, 150);
  const archiveOpenAfter = await evaluate(`(() => { const t = document.getElementById('archive-health-card'); const v = document.getElementById('view-root'); return { top: t.getBoundingClientRect().top - v.getBoundingClientRect().top, scrollTop: v.scrollTop, flash: t.classList.contains('data-focus') }; })()`);
  check('Full health check Open jumps to the Archive Health card on the same Data page',
    archiveOpenBefore.top > 120 && archiveJumped && archiveOpenAfter.scrollTop > archiveOpenBefore.scrollTop && archiveOpenAfter.top <= archiveOpenBefore.top - 60,
    JSON.stringify({ archiveOpenBefore, archiveJumped, archiveOpenAfter }));
  const healthBefore = await evaluate(`(async () => {
    const kinds = [...document.querySelectorAll('#archive-issue-list .archive-issue-row')].map(r => r.dataset.kind);
    const api = await window.__nexusInvoke('archive:health');
    return {
      badge: document.getElementById('archive-health-badge')?.textContent?.trim() || '',
      kinds,
      chips: [...document.querySelectorAll('#archive-health-card .stat-chip')].length,
      relinkBtn: !!document.querySelector('.archive-relink'),
      removeBtn: !!document.querySelector('.archive-remove'),
      copyBtn: !!document.querySelector('.archive-copy-path'),
      copyText: /Not linked to any match/i.test(document.querySelector('#archive-issue-list')?.innerText || ''),
      api: { ok: api.ok, existingFiles: api.existingFiles, missingFiles: api.missingFiles, duplicateEntries: api.duplicateEntries, orphanFiles: api.orphanFiles, totalMatches: api.totalMatches }
    };
  })()`);
  const relinkRes = await evaluate(`window.__nexusInvoke('archive:relink', { matchId: 'smoke-arch-missing', path: ${JSON.stringify(movedReplayPath)} })`);
  await click('#archive-scan');
  await waitFor(`!document.querySelector('.archive-issue-row[data-kind="missing_file"]') && !!document.querySelector('.archive-remove[data-id="smoke-arch-dup"]')`, 6000);
  const relinkDb = (() => {
    const d = new Database(join(dataDir, 'nexus.db'), { readonly: true });
    const m = d.query("SELECT archived_file_path, file_size_bytes, file_hash FROM matches WHERE id = 'smoke-arch-missing'").get();
    d.close();
    return { path: m?.archived_file_path || '', size: m?.file_size_bytes || 0, hash: m?.file_hash || '' };
  })();
  await click('.archive-remove[data-id="smoke-arch-dup"]');
  await waitFor(`!!document.getElementById('ar-confirm')`, 3000);
  const removeConfirm = await evaluate(`(document.getElementById('modal-container')?.innerText || '')`);
  await click('#ar-confirm');
  let dupGone = false;
  for (let i = 0; i < 25 && !dupGone; i++) {
    try { const d = new Database(join(dataDir, 'nexus.db'), { readonly: true }); dupGone = !d.query("SELECT id FROM matches WHERE id = 'smoke-arch-dup'").get(); d.close(); } catch { }
    if (!dupGone) await sleep(150);
  }
  const removeUndo = await evaluate(`({ undo: [...document.querySelectorAll('.toast-action')].pop()?.textContent?.trim() || '', rowGone: !document.querySelector('.archive-remove[data-id="smoke-arch-dup"]') })`);
  await evaluate(`[...document.querySelectorAll('.toast-action')].pop()?.click()`);
  let dupBack = false;
  for (let i = 0; i < 25 && !dupBack; i++) {
    try { const d = new Database(join(dataDir, 'nexus.db'), { readonly: true }); dupBack = !!d.query("SELECT id FROM matches WHERE id = 'smoke-arch-dup'").get(); d.close(); } catch { }
    if (!dupBack) await sleep(150);
  }
  await waitFor(`!!document.querySelector('.archive-remove[data-id="smoke-arch-dup"]')`, 5000);
  const healthAfter = await evaluate(`window.__nexusInvoke('archive:health')`);
  check('Archive Health finds missing files, duplicates and orphan files; relink and remove with Undo work',
    healthBefore.badge === 'Needs attention' && healthBefore.chips >= 6 && healthBefore.kinds.includes('missing_file') && healthBefore.kinds.includes('duplicate_entry') && healthBefore.kinds.includes('orphan_file') && healthBefore.relinkBtn && healthBefore.removeBtn && healthBefore.copyBtn && healthBefore.copyText &&
    relinkRes?.ok === true && relinkDb.path === movedReplayPath && relinkDb.size === 48 && relinkDb.hash.length === 64 &&
    /No replay files on disk are deleted/i.test(removeConfirm) && dupGone && removeUndo.undo === 'Undo' && removeUndo.rowGone && dupBack &&
    !!healthAfter && healthAfter.existingFiles === healthBefore.api.existingFiles + 1 && healthAfter.missingFiles === healthBefore.api.missingFiles - 1 && healthAfter.orphanFiles === healthBefore.api.orphanFiles - 1 && healthAfter.duplicateEntries === healthBefore.api.duplicateEntries && healthAfter.totalMatches === healthBefore.api.totalMatches,
    JSON.stringify({ healthBefore, relinkRes, relinkDb, removeUndo, dupGone, dupBack, healthAfter: healthAfter ? { ok: healthAfter.ok, missingFiles: healthAfter.missingFiles, duplicateEntries: healthAfter.duplicateEntries, orphanFiles: healthAfter.orphanFiles, existingFiles: healthAfter.existingFiles, totalMatches: healthAfter.totalMatches } : null }));

  // 13c. Settings: custom backup folder, auto-import and clip auto-link toggles; Data shows restore preview.
  const customBackupDir = join(dataDir, 'CustomBackups');
  await nav('settings');
  await waitFor(`!!document.getElementById('set-backup-folder')`, 4000);
  const settingsNew = await evaluate(`(async () => {
    const inv = window.__nexusInvoke;
    const before = await inv('settings:get');
    const input = document.getElementById('set-backup-folder');
    input.value = ${JSON.stringify(customBackupDir)};
    input.dispatchEvent(new Event('input', { bubbles: true }));
    input.dispatchEvent(new Event('change', { bubbles: true }));
    return {
      autoImport: !!document.getElementById('set-auto-import'),
      clipAutoLink: !!document.getElementById('set-clip-autolink'),
      clipChecked: document.getElementById('set-clip-autolink')?.checked,
      autoChecked: document.getElementById('set-auto-import')?.checked,
      pickBtn: !!document.getElementById('pick-backup-folder'),
      windowInput: !!document.getElementById('set-window'),
      timingTitle: document.querySelector('.clip-timing-info .field-label')?.textContent?.trim() || '',
      timingHint: document.querySelector('.clip-timing-info .clip-window-hint')?.textContent?.trim() || '',
      backupCard: !!document.querySelector('.folder-card[data-folder-card="set-backup-folder"]'),
      backupCardPath: document.querySelector('.folder-card[data-folder-card="set-backup-folder"] #set-backup-folder-fpath')?.textContent?.trim() || '',
      hiddenInputs: !!document.querySelector('input.sr-only#set-backup-folder'),
      rollback: before.rollback || null,
      rollbackRow: !!document.getElementById('set-rollback-row')
    };
  })()`);
  await sleep(1400);
  const savedBackupFolder = readSetting('app_settings_v1')?.backupFolder || '';
  const autoToggleOn = await evaluate(`(() => { const el = document.getElementById('set-auto-import'); if (!el) return null; const before = el.checked; el.click(); return { before, after: el.checked }; })()`);
  await sleep(1300);
  const savedAutoOn = readSetting('app_settings_v1')?.autoImportReplays;
  await evaluate(`document.getElementById('set-auto-import')?.click()`);
  await sleep(1300);
  const savedAutoOff = readSetting('app_settings_v1')?.autoImportReplays;
  const clipToggleOff = await evaluate(`(() => { const el = document.getElementById('set-clip-autolink'); if (!el) return null; const before = el.checked; el.click(); return { before, after: el.checked }; })()`);
  await sleep(1400);
  const savedClipOff = readSetting('app_settings_v1')?.clipAutoLink;
  await evaluate(`document.getElementById('set-clip-autolink')?.click()`);
  await sleep(1400);
  const savedClipOn = readSetting('app_settings_v1')?.clipAutoLink;
  await nav('data');
  await waitFor(`!!document.getElementById('data-backup-now')`, 5000);
  await sleep(400);
  const dataCustom = await evaluate(`({ folderShown: (document.getElementById('view-root')?.innerText || '').includes(${JSON.stringify(customBackupDir)}), openBackups: !!document.getElementById('data-open-backups'), changeBtn: !!document.getElementById('data-backup-settings'), restoreCount: document.querySelectorAll('.data-restore-backup').length })`);
  await click('#data-backup-now');
  let customBackupFiles = [];
  for (let i = 0; i < 30; i++) {
    try { customBackupFiles = readdirSync(customBackupDir).filter(f => f.endsWith('.db')); } catch { customBackupFiles = []; }
    if (customBackupFiles.length >= 1) break;
    await sleep(200);
  }
  await sleep(500);
  await waitFor(`document.querySelectorAll('.data-restore-backup').length >= 1`, 4000);
  await click('.data-restore-backup');
  await waitFor(`!!document.getElementById('dr-cancel')`, 4000);
  const restorePreview = await evaluate(`(() => {
    const text = document.getElementById('modal-container')?.innerText || '';
    const chips = [...document.querySelectorAll('#modal-container .stat-chip')].map(el => (el.textContent || '').replace(/\\s+/g, ' ').trim());
    return { title: document.querySelector('#modal-container .modal-title')?.textContent || '', chips, profileLine: /Profile:/i.test(text) || /Latest activity:/i.test(text), notice: /safety backup/i.test(text) };
  })()`);
  await click('#dr-cancel');
  await sleep(300);
  check('Custom backup folder, auto-import/clip-auto-link toggles and restore preview work',
    settingsNew.autoImport && settingsNew.clipAutoLink && settingsNew.clipChecked === true && settingsNew.autoChecked === false && settingsNew.pickBtn &&
    !settingsNew.windowInput && /Exact replay timing/i.test(settingsNew.timingTitle) && /real start time and length/i.test(settingsNew.timingHint) && /No minute window/i.test(settingsNew.timingHint) &&
    settingsNew.backupCard && settingsNew.backupCardPath === customBackupDir && settingsNew.hiddenInputs &&
    !!settingsNew.rollback && typeof settingsNew.rollback.available === 'boolean' && (settingsNew.rollback.available ? settingsNew.rollbackRow : !settingsNew.rollbackRow) &&
    savedBackupFolder === customBackupDir && autoToggleOn?.after === true && savedAutoOn === true && savedAutoOff === false &&
    clipToggleOff?.before === true && clipToggleOff?.after === false && savedClipOff === false && savedClipOn === true &&
    dataCustom.folderShown && dataCustom.openBackups && dataCustom.changeBtn && customBackupFiles.length >= 1 && customBackupFiles.some(f => /nexus-manual-/.test(f)) &&
    /Restore this backup/i.test(restorePreview.title) && ['Sessions', 'Matches', 'Tracked', 'Tournaments', 'Clips'].every(k => restorePreview.chips.some(c => c.startsWith(k))) && restorePreview.profileLine && restorePreview.notice,
    JSON.stringify({ settingsNew, savedBackupFolder, autoToggleOn, savedAutoOn, savedAutoOff, clipToggleOff, savedClipOff, savedClipOn, dataCustom, customBackupFiles, restorePreview }));

  const timingCard = await evaluate(`({ card: !!document.getElementById('replay-timing-card'), badge: document.getElementById('replay-timing-badge')?.textContent?.trim() || '', chips: document.querySelectorAll('#replay-timing-card .stat-chip').length, issues: document.querySelectorAll('#replay-timing-card .timing-issue').length, mismatchIssues: document.querySelectorAll('#replay-timing-card .timing-issue[data-kind="time_mismatch"]').length, apply: document.querySelectorAll('#replay-timing-card .timing-apply').length, dismiss: document.querySelectorAll('#replay-timing-card .timing-dismiss').length, rows: document.querySelectorAll('#replay-timing-table tbody tr').length, recheck: !!document.getElementById('timing-recheck'), links: !!document.getElementById('timing-recheck-links') })`);
  check('Data & Repair shows the replay timing check card with issues and controls',
    timingCard.card && timingCard.badge.length > 0 && timingCard.chips >= 4 && timingCard.recheck && timingCard.links && timingCard.rows >= 1 && (timingCard.mismatchIssues === 0 || (timingCard.apply > 0 && timingCard.dismiss > 0)),
    JSON.stringify(timingCard));
  await click('#timing-recheck-links');
  await sleep(600);
  const timingToast = await evaluate(`[...document.querySelectorAll('.toast')].some(t => /manual links skipped/i.test(t.textContent || ''))`);
  check('Data & Repair Recheck Clip Links runs from the timing card', timingToast);

  // 14e. Sessions: share PNG, start, edit, stop, delete with Undo.
  await nav('sessions');
  await sleep(800);
  await click('.ses-pick[data-id="smoke-sess-val"]');
  await sleep(800);
  await click('#ses-share-btn');
  await sleep(1200);
  const sesShare = await evaluate(`(() => {
    const c = document.getElementById('share-preview');
    if (!c) return { open: false };
    const data = c.toDataURL('image/png');
    return { open: true, title: document.querySelector('#modal-container .modal-title')?.textContent || '', w: c.width, h: c.height, bytes: data.length, copy: !!document.getElementById('share-copy'), save: !!document.getElementById('share-save'), privateOpt: !!document.querySelector('[data-opt="private"]'), statsOpt: !!document.querySelector('[data-opt="stats"]') };
  })()`);
  check('Session share image renders a PNG with Save and Copy', sesShare.open && sesShare.title.includes('Share Session Image') && sesShare.w === 1200 && sesShare.h > 500 && sesShare.bytes > 20000 && sesShare.copy && sesShare.save && sesShare.privateOpt && sesShare.statsOpt, JSON.stringify(sesShare));

  // 14e-share: Private mode hides name and avatar, stat tiles can be toggled, choices are remembered.
  const shareNormalH = await evaluate(`document.getElementById('share-preview')?.height || 0`);
  await evaluate(`document.querySelector('[data-opt="private"]')?.click()`);
  await sleep(650);
  const sharePrivate = await evaluate(`(() => {
    const player = document.querySelector('[data-opt="player"]');
    const avatar = document.querySelector('[data-opt="avatar"]');
    const priv = document.querySelector('[data-opt="private"]');
    return { checked: priv?.checked, playerDisabled: player?.disabled, playerChecked: player?.checked, avatarDisabled: avatar?.disabled, avatarChecked: avatar?.checked, h: document.getElementById('share-preview')?.height || 0 };
  })()`);
  await evaluate(`document.querySelector('[data-opt="stats"]')?.click()`);
  await sleep(650);
  const shareStatsOff = await evaluate(`({ statsChecked: document.querySelector('[data-opt="stats"]')?.checked, h: document.getElementById('share-preview')?.height || 0 })`);
  await click('#share-close');
  await sleep(350);
  await click('#ses-share-btn');
  await waitFor(`!!document.getElementById('share-preview') && !!document.querySelector('[data-opt="private"]')`, 4000);
  await sleep(600);
  const shareRemembered = await evaluate(`({ privateChecked: document.querySelector('[data-opt="private"]')?.checked, statsChecked: document.querySelector('[data-opt="stats"]')?.checked, playerDisabled: document.querySelector('[data-opt="player"]')?.disabled })`);
  const shareBgBefore = await evaluate(`(() => { const cv = document.getElementById('share-preview'); return cv ? cv.getContext('2d').getImageData(5, 5, 1, 1).data.join(',') : ''; })()`);
  await evaluate(`(() => { const p = document.querySelector('[data-opt="private"]'); if (p?.checked) p.click(); const st = document.querySelector('[data-opt="stats"]'); if (st && !st.checked) st.click(); return true; })()`);
  await sleep(500);
  const shareRestored = await evaluate(`({ privateChecked: document.querySelector('[data-opt="private"]')?.checked, statsChecked: document.querySelector('[data-opt="stats"]')?.checked, playerDisabled: document.querySelector('[data-opt="player"]')?.disabled, playerChecked: document.querySelector('[data-opt="player"]')?.checked, hasBg: ${JSON.stringify(Boolean(shareBgBefore))} })`);
  check('Share private mode hides name and avatar, stat tile toggle works and choices are remembered',
    !!sharePrivate.checked && sharePrivate.playerDisabled && !sharePrivate.playerChecked && sharePrivate.avatarDisabled && !sharePrivate.avatarChecked && sharePrivate.h < shareNormalH &&
    shareStatsOff.statsChecked === false && shareStatsOff.h < sharePrivate.h &&
    shareRemembered.privateChecked === true && shareRemembered.statsChecked === false && shareRemembered.playerDisabled === true &&
    shareRestored.privateChecked === false && shareRestored.statsChecked === true && !shareRestored.playerDisabled && shareRestored.playerChecked,
    JSON.stringify({ shareNormalH, sharePrivate, shareStatsOff, shareRemembered, shareRestored }));
  await click('#share-close');
  await sleep(350);

  // 14e-1. Renaming a session renames its archived folder and replay files.
  const fnArchiveDir = join(dataDir, 'Replays', 'Fortnite', '2026-12-31_20-00-00_Smoke Archive');
  mkdirSync(fnArchiveDir, { recursive: true });
  const fnArchiveOldFile = join(fnArchiveDir, 'Game 01 - demo.replay');
  writeFileSync(fnArchiveOldFile, 'demo-replay');
  {
    const adb = new Database(join(dataDir, 'nexus.db'));
    adb.exec('PRAGMA busy_timeout = 4000;');
    adb.prepare("UPDATE sessions SET archive_path = ? WHERE id = 'smoke-sess-fn'").run(fnArchiveDir);
    adb.prepare("UPDATE matches SET archived_file_path = ? WHERE id = 'smoke-arch-fn-1'").run(fnArchiveOldFile);
    adb.close();
  }
  await click('.ses-pick[data-id="smoke-sess-fn"]');
  await sleep(700);
  await waitFor(`document.querySelectorAll('.ses-clip-card').length >= 1`, 5000);
  const sessionClipsUi = await evaluate(`({ section: !!document.getElementById('ses-clips-section'), grid: !!document.getElementById('ses-clips-grid'), cards: document.querySelectorAll('.ses-clip-card').length, count: document.getElementById('ses-clips-count')?.textContent?.trim() || '', play: document.querySelectorAll('.ses-clip-play').length, reveal: document.querySelectorAll('.ses-clip-reveal').length, link: (document.querySelector('.ses-clip-link')?.textContent || '').trim(), clipChip: [...document.querySelectorAll('.stat-chip')].some(c => /Clips/.test(c.textContent || '') && /[1-9]/.test(c.textContent || '')), name: document.querySelector('.ses-clip-name')?.textContent?.trim() || '' })`);
  check('Session detail lists clips linked to its matches with Play and folder actions',
    sessionClipsUi.section && sessionClipsUi.grid && sessionClipsUi.cards >= 1 && Number(sessionClipsUi.count) >= 1 && sessionClipsUi.play >= 1 && sessionClipsUi.reveal >= 1 && sessionClipsUi.link.includes('Game 1') && sessionClipsUi.clipChip && sessionClipsUi.name === 'smoke-clip.mp4',
    JSON.stringify(sessionClipsUi));
  const recapBtnOk = await evaluate(`!!document.getElementById('ses-recap-video-btn')`);
  check('Session detail has a Recap Video button', recapBtnOk, JSON.stringify({ recapBtnOk }));
  const sessionTimelineUi = await evaluate(`({ timeline: !!document.getElementById('ses-timeline'), rows: document.querySelectorAll('#ses-timeline .ses-timeline-row').length, replayBars: document.querySelectorAll('#ses-timeline .ses-timeline-replay').length, clipBars: document.querySelectorAll('#ses-timeline .ses-timeline-clip').length, legend: document.querySelectorAll('#ses-timeline .ses-timeline-dot').length, timeSource: document.querySelector('.ses-clip-time-source')?.textContent?.trim() || '' })`);
  check('Session detail shows a timeline and clip time-source badge',
    sessionTimelineUi.timeline && sessionTimelineUi.rows >= 2 && sessionTimelineUi.replayBars >= 1 && sessionTimelineUi.clipBars >= 1 && sessionTimelineUi.legend === 3 && sessionTimelineUi.timeSource.length > 0,
    JSON.stringify(sessionTimelineUi));
  const beforeRenameUi = await evaluate(`(document.querySelector('#ses-archive-table')?.innerText || '').includes('Game 01 - demo.replay')`);
  await click('#ses-edit-btn');
  await waitFor(`!!document.getElementById('es-name')`, 3000);
  const editSessionHint = await evaluate(`(document.getElementById('modal-container')?.innerText || '').includes('named after the session')`);
  await evaluate(`(() => { document.getElementById('es-name').value = 'Smoke Archive Renamed'; return true; })()`);
  await click('#es-save');
  const renameSynced = await waitFor(`(document.querySelector('#ses-archive-table')?.innerText || '').includes('Smoke Archive Renamed - Game 01.replay')`, 5000);
  await sleep(250);
  const archiveRenameUi = await evaluate(`({ detail: (document.querySelector('#view-root')?.innerText || '').includes('Smoke Archive Renamed'), file: (document.querySelector('#ses-archive-table')?.innerText || '').includes('Smoke Archive Renamed - Game 01.replay'), toast: [...document.querySelectorAll('.toast.ok')].some(t => /replay file.*renamed/i.test(t.textContent || '')) })`);
  const archiveRenameDb = (() => {
    const d = new Database(join(dataDir, 'nexus.db'), { readonly: true });
    const s = d.query("SELECT name, archive_path FROM sessions WHERE id = 'smoke-sess-fn'").get();
    const m = d.query("SELECT archived_file_path FROM matches WHERE id = 'smoke-arch-fn-1'").get();
    d.close();
    const expected = s ? join(s.archive_path, 'Smoke Archive Renamed - Game 01.replay') : '';
    return {
      name: s?.name || '', folder: s?.archive_path || '', path: m?.archived_file_path || '',
      expected: (m?.archived_file_path || '') === expected, exists: !!m && existsSync(m.archived_file_path),
      oldExists: existsSync(fnArchiveOldFile), folderRenamed: (s?.archive_path || '').endsWith('2026-12-31_20-00-00_Smoke Archive Renamed')
    };
  })();
  check('Renaming a session renames its archive folder and replay files',
    beforeRenameUi && editSessionHint && renameSynced && archiveRenameUi.detail && archiveRenameUi.file && archiveRenameUi.toast && archiveRenameDb.name === 'Smoke Archive Renamed' && archiveRenameDb.folderRenamed && archiveRenameDb.expected && archiveRenameDb.exists && !archiveRenameDb.oldExists,
    JSON.stringify({ beforeRenameUi, editSessionHint, renameSynced, archiveRenameUi, archiveRenameDb }));

  // 14e-2. Organize Files renames old archived replays and folders for finished sessions.
  const duoOldDir = join(dataDir, 'Replays', 'General', '2026-12-29_19-00-00_Old Duo Archive');
  mkdirSync(duoOldDir, { recursive: true });
  const duoOldFile = join(duoOldDir, 'Game 01 - duo.replay');
  writeFileSync(duoOldFile, 'duo-replay');
  {
    const odb = new Database(join(dataDir, 'nexus.db'));
    odb.exec('PRAGMA busy_timeout = 4000;');
    odb.prepare("UPDATE sessions SET archive_path = ? WHERE id = 'smoke-sess-fn2'").run(duoOldDir);
    odb.prepare("UPDATE matches SET archived_file_path = ? WHERE id = 'smoke-arch-fn-2'").run(duoOldFile);
    odb.close();
  }
  const organizeBtnExists = await evaluate(`!!document.getElementById('ses-organize-btn')`);
  await click('#ses-organize-btn');
  await waitFor(`[...document.querySelectorAll('.toast.ok')].some(t => /Renamed .*replay file/i.test(t.textContent || ''))`, 6000);
  await sleep(900);
  const organizeUi = await evaluate(`({ toast: [...document.querySelectorAll('.toast.ok')].some(t => /Renamed .*replay file/i.test(t.textContent || '')), detail: (document.getElementById('view-root')?.innerText || '').length > 50 })`);
  const organizeDb = (() => {
    const d = new Database(join(dataDir, 'nexus.db'), { readonly: true });
    const s = d.query("SELECT name, archive_path FROM sessions WHERE id = 'smoke-sess-fn2'").get();
    const m = d.query("SELECT archived_file_path FROM matches WHERE id = 'smoke-arch-fn-2'").get();
    d.close();
    const expected = s ? join(s.archive_path, `${s.name} - Game 01.replay`) : '';
    return {
      folder: s?.archive_path || '', path: m?.archived_file_path || '', expectedOk: (m?.archived_file_path || '') === expected,
      exists: !!m && existsSync(m.archived_file_path), oldExists: existsSync(duoOldFile),
      movedToGame: (s?.archive_path || '').includes(join('Replays', 'Fortnite')),
      folderNamed: (s?.archive_path || '').endsWith('2026-12-29_19-00-00_' + (s?.name || ''))
    };
  })();
  check('Organize Files renames old archived replays and folders to match their session',
    organizeBtnExists && organizeUi.toast && organizeUi.detail && organizeDb.expectedOk && organizeDb.exists && !organizeDb.oldExists && organizeDb.movedToGame && organizeDb.folderNamed,
    JSON.stringify({ organizeBtnExists, organizeUi, organizeDb }));

  // 14e-3. Scan and import a replay file read-only into a new imported session.
  const importDir = join(dataDir, 'SmokeReplays');
  mkdirSync(importDir, { recursive: true });
  const importSource = join(importDir, 'smoke-import.replay');
  writeFileSync(importSource, Buffer.alloc(80, 9));
  await evaluate(`(async () => { const inv = window.__nexusInvoke; const cfg = await inv('settings:get'); await inv('settings:save', { ...cfg.settings, replaySourceFolder: ${JSON.stringify(importDir)} }); return true; })()`);
  await click('#ses-import-btn');
  await waitFor(`!!document.getElementById('imp-submit')`, 6000);
  const importModal = await evaluate(`({ copy: /name their replay files after the session/i.test(document.getElementById('modal-container')?.innerText || ''), available: document.querySelectorAll('.imp-cb:not(:disabled)').length, defaultTarget: document.getElementById('imp-session')?.value ?? null, nameField: !!document.getElementById('imp-new-name'), nameVisible: !!document.getElementById('imp-new-name') && getComputedStyle(document.getElementById('imp-new-name-wrap')).display !== 'none', preselectedExisting: [...(document.getElementById('imp-session')?.options || [])].some(o => o.value && o.selected), chooseLabel: (document.querySelector('label[for="imp-session"]')?.textContent || '').trim() })`);
  const importExistingToggle = await evaluate(`(() => { const sel = document.getElementById('imp-session'); const existing = [...sel.options].find(o => o.value); if (!existing) return null; sel.value = existing.value; sel.dispatchEvent(new Event('change', { bubbles: true })); const hidden = getComputedStyle(document.getElementById('imp-new-name-wrap')).display === 'none' && document.getElementById('imp-new-name').disabled === true; sel.value = ''; sel.dispatchEvent(new Event('change', { bubbles: true })); return { hidden, backVisible: getComputedStyle(document.getElementById('imp-new-name-wrap')).display !== 'none' && !document.getElementById('imp-new-name').disabled }; })()`);
  await evaluate(`(() => { const el = document.getElementById('imp-new-name'); el.value = 'Smoke Import Session'; el.dispatchEvent(new Event('input', { bubbles: true })); return true; })()`);
  await evaluate(`document.getElementById('imp-select-new')?.click()`);
  await sleep(150);
  const importSelected = await evaluate(`document.querySelectorAll('.imp-cb:checked').length`);
  await click('#imp-submit');
  await waitFor(`[...document.querySelectorAll('.toast.ok')].some(t => /Copied 1 replay/i.test(t.textContent || ''))`, 6000);
  await sleep(500);
  const importToast = await evaluate(`[...document.querySelectorAll('.toast.ok')].some(t => /Copied 1 replay/i.test(t.textContent || ''))`);
  let importCheck = null;
  for (let i = 0; i < 25 && !importCheck; i++) {
    try {
      const d = new Database(join(dataDir, 'nexus.db'), { readonly: true });
      const s = d.query("SELECT id, name, archive_path, source, game FROM sessions WHERE source = 'import' ORDER BY started_at_utc DESC LIMIT 1").get();
      const m = s ? d.query('SELECT archived_file_path, original_file_path, game_number FROM matches WHERE session_id = ? ORDER BY game_number DESC LIMIT 1').get(s.id) : null;
      d.close();
      if (s && m && existsSync(m.archived_file_path)) {
        const fileName = m.archived_file_path.split(/[\\/]/).pop();
        importCheck = {
          id: s.id, name: s.name, source: s.source, folder: s.archive_path, file: m.archived_file_path, fileName,
          origPath: m.original_file_path, origExists: existsSync(importSource),
          fileNamedAfterSession: fileName.startsWith('Smoke Import Session - Game 01.replay'),
          inSessionFolder: m.archived_file_path.startsWith(s.archive_path)
        };
      }
    } catch { }
    if (!importCheck) await sleep(200);
  }
  const importRescan = await evaluate(`(async () => { const list = await window.__nexusInvoke('sessions:scanCandidates', { limit: 10 }); const c = list.find(x => x.fileName === 'smoke-import.replay'); return c ? { found: true, archived: c.alreadyArchived } : { found: false }; })()`);
  check('Scan & Import defaults to a new session, uses the typed name and copies replays read-only',
    importModal.copy && importModal.available === 1 && importModal.defaultTarget === '' && importModal.nameField && importModal.nameVisible && !importModal.preselectedExisting && importModal.chooseLabel === 'Target Session' && !!importExistingToggle && importExistingToggle.hidden && importExistingToggle.backVisible && importSelected === 1 && importToast && !!importCheck && importCheck.source === 'import' && importCheck.name === 'Smoke Import Session' && importCheck.origExists && importCheck.origPath === importSource && importCheck.fileNamedAfterSession && importCheck.inSessionFolder && importRescan.found && importRescan.archived,
    JSON.stringify({ importModal, importExistingToggle, importSelected, importToast, importCheck, importRescan }));

  // 14e-4. Auto-import new finished replays from the replay folder into one new imported session.
  const autoReplay = join(importDir, 'smoke-auto.replay');
  writeFileSync(autoReplay, Buffer.alloc(96, 7));
  const autoOld = new Date(Date.now() - 60000);
  utimesSync(autoReplay, autoOld, autoOld);
  const autoRes = await evaluate(`(async () => {
    const inv = window.__nexusInvoke;
    const cfg = await inv('settings:get');
    await inv('settings:save', { ...cfg.settings, replaySourceFolder: ${JSON.stringify(importDir)}, autoImportReplays: true });
    return await inv('sessions:autoImport');
  })()`);
  let autoCheck = null;
  for (let i = 0; i < 20 && !autoCheck; i++) {
    try {
      const d = new Database(join(dataDir, 'nexus.db'), { readonly: true });
      const s = autoRes?.sessionId ? d.query("SELECT id, name, archive_path, source FROM sessions WHERE id = ?").get(autoRes.sessionId) : null;
      const m = s ? d.query('SELECT archived_file_path, original_file_path FROM matches WHERE session_id = ?').get(s.id) : null;
      d.close();
      if (s && m && existsSync(m.archived_file_path)) {
        autoCheck = { id: s.id, name: s.name, source: s.source, file: m.archived_file_path, origPath: m.original_file_path, origExists: existsSync(autoReplay), copiedOut: m.archived_file_path !== autoReplay && m.archived_file_path.startsWith(s.archive_path), nameMatches: s.name === autoRes.sessionName };
      }
    } catch { }
    if (!autoCheck) await sleep(200);
  }
  await evaluate(`(async () => { const inv = window.__nexusInvoke; const cfg = await inv('settings:get'); await inv('settings:save', { ...cfg.settings, autoImportReplays: false }); return true; })()`);
  const autoAgain = await evaluate(`window.__nexusInvoke('sessions:autoImport')`);
  check('Auto-import copies new finished replays into one new imported session and skips archived ones',
    autoRes?.imported === 1 && /^Imported /.test(autoRes.sessionName || '') && !!autoCheck && autoCheck.source === 'import' && autoCheck.nameMatches && /^Imported /.test(autoCheck.name) && autoCheck.origPath === autoReplay && autoCheck.origExists && autoCheck.copiedOut && autoAgain?.imported === 0,
    JSON.stringify({ autoRes, autoCheck, autoAgain }));

  await click('#ses-start-btn');
  await waitFor(`!!document.getElementById('ss-name')`, 4000);
  const startPicker = await evaluate(`({
    gameOptions: document.getElementById('ss-game')?.options.length || 0,
    defaultGame: document.getElementById('ss-game')?.value ?? null,
    hasAny: [...(document.getElementById('ss-game')?.options || [])].some(o => /Any game/i.test(o.textContent)),
    modeOptions: document.getElementById('ss-mode')?.options.length || 0,
    modalText: document.getElementById('modal-container')?.innerText || ''
  })`);
  check('Start Session modal has a game picker (Any game default) and no Fortnite-only copy',
    startPicker.gameOptions >= 8 && startPicker.defaultGame === '' && startPicker.hasAny && startPicker.modeOptions >= 8 &&
    !/Fortnite Demos|Ranked Solo|Tournament Trio|Reload|Creative/i.test(startPicker.modalText), JSON.stringify(startPicker).slice(0, 240));
  await evaluate(`(() => { document.getElementById('ss-name').value = 'Smoke Live Session'; const g = document.getElementById('ss-game'); if (g) { g.value = 'valorant'; g.dispatchEvent(new Event('change', { bubbles: true })); } return true; })()`);
  await click('#ss-start');
  await waitFor(`!!document.getElementById('ses-stop-btn') && !!document.getElementById('ses-edit-btn')`, 6000);
  const liveState = await evaluate(`({ stopBtn: !!document.getElementById('ses-stop-btn'), badge: document.getElementById('nav-badge-session')?.className || '', stopLabel: (document.getElementById('topbar-session-btn')?.innerText || '').trim(), gameBadge: (document.querySelector('.ses-game-badge')?.textContent || '').trim() })`);
  await click('#ses-edit-btn');
  await waitFor(`!!document.getElementById('es-name')`, 3000);
  await evaluate(`(() => { document.getElementById('es-name').value = '   '; return true; })()`);
  await click('#es-save');
  await sleep(500);
  const emptyNameBlocked = await evaluate(`({ modalOpen: !!document.getElementById('es-name'), errorToast: [...document.querySelectorAll('.toast.error')].some(t => (t.textContent || '').includes('empty')) })`);
  check('Session edit rejects an empty name', emptyNameBlocked.modalOpen && emptyNameBlocked.errorToast, JSON.stringify(emptyNameBlocked));
  await evaluate(`(() => { document.getElementById('es-name').value = 'Smoke Live Edited'; document.getElementById('es-notes').value = 'edited in smoke'; return true; })()`);
  await click('#es-save');
  await sleep(1000);
  const editedSes = await evaluate(`({ picked: [...document.querySelectorAll('.ses-pick')].some(e => e.innerText.includes('Smoke Live Edited')), detail: (document.getElementById('view-root')?.innerText || '').includes('Smoke Live Edited') })`);

  // Put an archived replay into the live session folder so stopping the session renames it.
  const liveArchive = (() => {
    const d = new Database(join(dataDir, 'nexus.db'));
    d.exec('PRAGMA busy_timeout = 4000;');
    const s = d.query("SELECT id, archive_path FROM sessions WHERE status = 'active' AND name = 'Smoke Live Edited'").get();
    if (!s) { d.close(); return null; }
    mkdirSync(s.archive_path, { recursive: true });
    const oldPath = join(s.archive_path, 'Game 01 - live-replay.replay');
    writeFileSync(oldPath, 'live-demo');
    const nowIso = new Date().toISOString();
    d.prepare(`INSERT OR REPLACE INTO matches (id, session_id, tournament_id, game_number, label, original_file_name, original_file_path, archived_file_path, file_hash, file_size_bytes, recorded_at_utc, duration_seconds, changelist, is_encrypted, mode, placement, eliminations, deaths, assists, damage_dealt, damage_taken, drop_spot, tags, notes, created_at_utc) VALUES ('smoke-live-arch', ?, NULL, 1, 'Game 1', 'live-replay.replay', '', ?, 'smoke-live-arch-hash', 9, ?, 600, NULL, 0, 'Competitive', 1, 5, 2, 1, 1200, NULL, '', '', '', ?)`).run(s.id, oldPath, nowIso, nowIso);
    d.close();
    return { id: s.id, folder: s.archive_path, oldPath };
  })();
  if (liveArchive) {
    await evaluate(`window.__nexusInvoke('notes:add', { sessionId: ${JSON.stringify(liveArchive.id)}, text: 'Smoke recap note' })`);
  }

  await click('#ses-stop-btn');
  await waitFor(`!!document.getElementById('stop-confirm')`, 3000);
  const stopModal = await evaluate(`!!document.getElementById('stop-keep')`);
  await click('#stop-confirm');
  let liveRenamedOnDisk = false;
  for (let i = 0; i < 30 && liveArchive; i++) {
    if (existsSync(join(liveArchive.folder, 'Smoke Live Edited - Game 01.replay'))) { liveRenamedOnDisk = true; break; }
    await sleep(150);
  }
  const recapOpen = await waitFor(`!!document.getElementById('recap-close')`, 6000);
  const recapState = await evaluate(`(() => {
    const m = document.getElementById('recap-modal');
    const text = m?.innerText || '';
    const chips = [...(m?.querySelectorAll('.stat-chip') || [])].map(el => (el.textContent || '').replace(/\\s+/g, ' ').trim());
    const wanted = ['Games 1', 'Wins 1', 'Kills 5', 'Deaths 2', 'Assists 1'];
    return {
      open: !!m && /Session Recap/i.test(document.querySelector('#modal-container .modal-title')?.textContent || ''),
      name: text.includes('Smoke Live Edited'),
      totals: wanted.every(w => chips.includes(w)),
      chips,
      best: /Best match:/i.test(text),
      replay: text.includes('Smoke Live Edited - Game 01.replay'),
      notesTitle: /Session notes/i.test(text),
      note: text.includes('Smoke recap note'),
      openReplayBtn: !!m?.querySelector('.recap-open-replay'),
      openFolder: !!document.getElementById('recap-open-folder'),
      shareBtn: !!document.getElementById('recap-share')
    };
  })()`);
  await click('#recap-share');
  const recapShareOpen = await waitFor(`!!document.getElementById('share-preview') && /Share Session Image/i.test(document.querySelector('#modal-container .modal-title')?.textContent || '')`, 6000);
  await click('#share-close');
  await sleep(400);
  check('Session recap after stop shows totals, best match, notes, replay Open buttons and Share Image',
    recapOpen && recapState.open && recapState.name && recapState.totals && recapState.best && recapState.replay && recapState.notesTitle && recapState.note && recapState.openReplayBtn && recapState.openFolder && recapState.shareBtn && recapShareOpen,
    JSON.stringify({ recapOpen, recapState, recapShareOpen }));
  const stopped = await evaluate(`({ badge: document.getElementById('nav-badge-session')?.className || '', hasStop: !!document.getElementById('ses-stop-btn'), hasStart: !!document.getElementById('ses-start-btn'), keptEdit: [...document.querySelectorAll('.ses-pick')].some(e => e.innerText.includes('Smoke Live Edited')), toast: [...document.querySelectorAll('.toast.ok')].some(t => /replay file.*renamed/i.test(t.textContent || '')) })`);
  check('Session start, edit and stop work', liveState.stopBtn && liveState.badge.includes('live') && liveState.stopLabel === 'Stop Session' && /Valorant/.test(liveState.gameBadge) && editedSes.picked && editedSes.detail && stopModal && stopped.hasStart && !stopped.hasStop && stopped.badge.includes('hidden') && stopped.keptEdit, JSON.stringify({ liveState, editedSes, stopModal, stopped }));

  const liveRename = (() => {
    const d = new Database(join(dataDir, 'nexus.db'), { readonly: true });
    const m = d.query("SELECT archived_file_path FROM matches WHERE id = 'smoke-live-arch'").get();
    const s = liveArchive ? d.query('SELECT archive_path, name, status FROM sessions WHERE id = ?').get(liveArchive.id) : null;
    d.close();
    const expected = liveArchive ? join(liveArchive.folder, 'Smoke Live Edited - Game 01.replay') : '';
    return {
      path: m?.archived_file_path || '', expected,
      expectedOk: !!m && m.archived_file_path === expected, exists: !!m && existsSync(m.archived_file_path),
      oldExists: !!liveArchive && existsSync(liveArchive.oldPath), name: s?.name || '', status: s?.status || '',
      folderSame: !!liveArchive && s?.archive_path === liveArchive.folder
    };
  })();
  check('Stopping a session renames its archived replay after the session',
    !!liveArchive && liveRenamedOnDisk && liveRename.expectedOk && liveRename.exists && !liveRename.oldExists && liveRename.name === 'Smoke Live Edited' && liveRename.status === 'completed' && liveRename.folderSame && stopped.toast,
    JSON.stringify({ liveArchive, liveRenamedOnDisk, liveRename, stoppedToast: stopped.toast }));

  await evaluate(`(() => { const b = [...document.querySelectorAll('.ses-pick')].find(e => e.innerText.includes('Smoke Live Edited')); b?.click(); return !!b; })()`);
  await waitFor(`!!document.getElementById('ses-delete-btn')`, 4000);
  await click('#ses-delete-btn');
  await waitFor(`!!document.getElementById('ds-confirm')`, 3000);
  await click('#ds-confirm');
  await sleep(1100);
  const sessionDeleted = await evaluate(`({ gone: ![...document.querySelectorAll('.ses-pick')].some(e => e.innerText.includes('Smoke Live Edited')), undo: [...document.querySelectorAll('.toast-action')].pop()?.textContent?.trim() || '' })`);
  await evaluate(`[...document.querySelectorAll('.toast-action')].pop()?.click()`);
  await waitFor(`[...document.querySelectorAll('.ses-pick')].some(e => e.innerText.includes('Smoke Live Edited'))`, 6000);
  const sessionRestored = await evaluate(`[...document.querySelectorAll('.ses-pick')].some(e => e.innerText.includes('Smoke Live Edited'))`);
  check('Session delete removes the session and Undo restores it', sessionDeleted.gone && sessionDeleted.undo === 'Undo' && sessionRestored, JSON.stringify({ sessionDeleted, sessionRestored }));

  // 14f. Settings: profile name, avatar image pipeline, forced updates note, clips folder.
  await nav('settings');
  await waitFor(`!!document.getElementById('set-profile-name')`, 3000);
  await evaluate(`(() => { const el = document.getElementById('set-profile-name'); el.value = 'SmokeTester'; el.dispatchEvent(new Event('input', { bubbles: true })); return true; })()`);
  await sleep(1100);
  const savedProfileName = readSetting('app_profile_v1')?.displayName || '';
  const avatarPipeline = await evaluate(`(async () => {
    const inv = window.__nexusInvoke;
    const dataUrl = await inv('files:readImage', { path: ${JSON.stringify(customBgPath)} });
    const mod = await import('./js/share.js');
    const small = await mod.shrinkImage(dataUrl, 256);
    await inv('profile:save', { displayName: 'SmokeTester', avatarDataUrl: small });
    return { srcMime: dataUrl.slice(0, 22), smallMime: small.slice(0, 22), smallLen: small.length, fits: small.length < 700000 };
  })()`);
  await nav('settings');
  await sleep(900);
  const avatarShown = await evaluate(`(async () => {
    const img = document.querySelector('#set-avatar img');
    if (!img) return { ok: false };
    if (!img.complete) await new Promise((r) => { img.onload = r; img.onerror = r; setTimeout(r, 2500); });
    return { ok: img.complete && img.naturalWidth > 0, w: img.naturalWidth, removeEnabled: !document.getElementById('set-avatar-remove')?.disabled };
  })()`);
  const avatarShare = await evaluate(`(async () => {
    const inv = window.__nexusInvoke;
    const prof = await inv('profile:get');
    const mod = await import('./js/share.js');
    const model = mod.buildSessionShareModel(prof, { name: 'Avatar Check', startedAtUtc: new Date().toISOString() }, [], [{ game: 'valorant', kills: 10, deaths: 5, assists: 2, win: true }]);
    const canvas = await mod.renderShareCanvas(model, { player: true, avatar: true, games: true, branding: true });
    return { hasAvatar: model.avatar.startsWith('data:image/png;base64,'), w: canvas.width, h: canvas.height, bytes: canvas.toDataURL('image/png').length };
  })()`);
  check('Profile name saves, avatar image is processed and loads in Settings',
    savedProfileName === 'SmokeTester' && avatarPipeline.srcMime === 'data:image/png;base64,' && avatarPipeline.smallMime === 'data:image/png;base64,' && avatarPipeline.fits && avatarShown.ok && avatarShown.w === 256 && avatarShown.removeEnabled,
    JSON.stringify({ savedProfileName, avatarPipeline, avatarShown }));
  check('Share image includes the saved avatar picture', avatarShare.hasAvatar && avatarShare.w === 1200 && avatarShare.bytes > 10000, JSON.stringify(avatarShare));

  const clipFolderUi = await evaluate(`({ shown: (document.getElementById('clip-folders-list')?.innerText || '').includes('clips'), cards: document.querySelectorAll('#clip-folders-list .folder-card').length, removeBtns: document.querySelectorAll('#clip-folders-list .rm-clip-folder').length, hint: !!document.querySelector('.clip-timing-info'), windowInput: !!document.getElementById('set-window') })`);
  const clipFolderShown = clipFolderUi.shown;
  const updateSettings = await evaluate(`({ autoToggle: !!document.getElementById('set-auto-update'), hasCheck: !!document.getElementById('btn-check-updates'), versionText: document.querySelector('.set-update-row')?.innerText || '' })`);
  check('Settings has forced updates (no opt-out), version and clip folder cards with an exact timing note', clipFolderUi.shown && clipFolderUi.cards >= 1 && clipFolderUi.removeBtns >= 1 && clipFolderUi.hint && !clipFolderUi.windowInput && !updateSettings.autoToggle && updateSettings.hasCheck && /NEXUS \d+\.\d+\.\d+/.test(updateSettings.versionText), JSON.stringify({ clipFolderUi, clipFolderShown, updateSettings }));
  const clipIntelToggles = await evaluate(`({ watch: !!document.getElementById('set-clip-watch'), watchOn: document.getElementById('set-clip-watch')?.checked, analysis: !!document.getElementById('set-clip-analysis'), analysisOn: document.getElementById('set-clip-analysis')?.checked, text: !!document.getElementById('set-clip-text-search'), textOn: document.getElementById('set-clip-text-search')?.checked })`);
  check('Settings has clip folder watch, local highlight analysis and clip text search toggles', clipIntelToggles.watch && clipIntelToggles.watchOn && clipIntelToggles.analysis && clipIntelToggles.text && clipIntelToggles.textOn === false, JSON.stringify(clipIntelToggles));

  await click('#set-avatar-remove');
  await sleep(1000);
  const avatarRemoved = await evaluate(`({ img: !!document.querySelector('#set-avatar img'), disabled: document.getElementById('set-avatar-remove')?.disabled, icon: !!document.querySelector('#set-avatar svg') })`);
  const avatarDb = readSetting('app_profile_v1')?.avatarDataUrl || '';
  check('Avatar can be removed', !avatarRemoved.img && avatarRemoved.disabled && avatarRemoved.icon && avatarDb === '', JSON.stringify(avatarRemoved));

  // 14g. Customization: presets, saved themes, hex color and slider.
  await nav('customization');
  await sleep(700);
  await evaluate(`(() => { const el = document.getElementById('cust-adaptive'); if (el && el.checked) el.click(); return true; })()`);
  await sleep(700);
  await evaluate(`document.querySelector('[data-preset="crimson"]')?.click()`);
  await sleep(800);
  const presetState = await evaluate(`({ active: document.querySelector('.preset-card.active .preset-name')?.textContent?.trim() || '', accent: getComputedStyle(document.documentElement).getPropertyValue('--accent').trim(), radius: getComputedStyle(document.documentElement).getPropertyValue('--corner-radius').trim() })`);
  check('Theme preset applies colors and corner radius', presetState.active === 'Crimson Ops' && presetState.accent === '#FB7185' && presetState.radius === '10px', JSON.stringify(presetState));

  await click('#cust-save-theme');
  await waitFor(`!!document.getElementById('theme-name')`, 3000);
  await evaluate(`(() => { document.getElementById('theme-name').value = 'Smoke Look'; return true; })()`);
  await click('#theme-save');
  await sleep(700);
  const savedThemeShown = await evaluate(`[...document.querySelectorAll('[data-my-theme]')].some(e => e.innerText.includes('Smoke Look'))`);
  await evaluate(`document.querySelector('[data-preset="arctic"]')?.click()`);
  await sleep(700);
  const arcticAccent = await evaluate(`getComputedStyle(document.documentElement).getPropertyValue('--accent').trim()`);
  await evaluate(`[...document.querySelectorAll('[data-my-theme]')].find(e => e.innerText.includes('Smoke Look'))?.click()`);
  await sleep(800);
  const appliedTheme = await evaluate(`({ accent: getComputedStyle(document.documentElement).getPropertyValue('--accent').trim(), custom: (document.getElementById('view-root')?.innerText || '').includes('CUSTOM'), radius: getComputedStyle(document.documentElement).getPropertyValue('--corner-radius').trim() })`);
  check('Saved theme can be saved, applied and restores its look', savedThemeShown && arcticAccent === '#38BDF8' && appliedTheme.accent === '#FB7185' && appliedTheme.custom && appliedTheme.radius === '10px', JSON.stringify({ savedThemeShown, arcticAccent, appliedTheme }));

  await evaluate(`document.querySelector('.my-theme-del')?.click()`);
  await sleep(600);
  const themeDeleted = await evaluate(`![...document.querySelectorAll('[data-my-theme]')].some(e => e.innerText.includes('Smoke Look'))`);
  await evaluate(`(() => { const el = document.querySelector('[data-color-hex="accentColor"]'); if (el) { el.value = '#00FF88'; el.dispatchEvent(new Event('change', { bubbles: true })); } return true; })()`);
  await sleep(800);
  const hexAccent = await evaluate(`getComputedStyle(document.documentElement).getPropertyValue('--accent').trim()`);
  await evaluate(`(() => { const el = document.querySelector('[data-slider="cornerRadius"]'); if (el) { el.value = '18'; el.dispatchEvent(new Event('input', { bubbles: true })); } return true; })()`);
  await sleep(800);
  const sliderState = await evaluate(`({ radius: getComputedStyle(document.documentElement).getPropertyValue('--corner-radius').trim(), label: document.getElementById('lbl-cornerRadius')?.textContent?.trim() || '' })`);
  check('Saved theme deletes, custom hex color and radius slider apply', themeDeleted && hexAccent === '#00FF88' && sliderState.radius === '18px' && sliderState.label === '18px', JSON.stringify({ themeDeleted, hexAccent, sliderState }));

  // 14h. Info view, command palette navigation and keyboard shortcut.
  await nav('info');
  await sleep(400);
  const info = await evaluate(`({ discord: [...document.querySelectorAll('a')].some(a => (a.getAttribute('href') || '') === 'https://discord.gg/2AgcfFnRRq'), github: [...document.querySelectorAll('a')].some(a => (a.getAttribute('href') || '') === 'https://github.com/giupyyy'), about: (document.getElementById('view-root')?.innerText || '').includes('About NEXUS') })`);
  check('Info view shows Discord, GitHub and About', info.discord && info.github && info.about, JSON.stringify(info));
  await evaluate(`window.dispatchEvent(new KeyboardEvent('keydown', { key: 'k', ctrlKey: true }))`);
  await sleep(400);
  const paletteCommands = await evaluate(`[...document.querySelectorAll('#cmd-list .cmd-item')].map(e => e.innerText)`);
  const wantedCommands = ['Back Up Now', 'Organize Replay Files', 'Open Backups Folder', 'Check Archive Health'];
  const paletteExtraOk = wantedCommands.every(label => paletteCommands.some(t => t.includes(label)));
  await evaluate(`(() => { const el = document.getElementById('cmd-search'); if (el) { el.value = 'Info'; el.dispatchEvent(new Event('input', { bubbles: true })); } return true; })()`);
  await sleep(450);
  const paletteHits = await evaluate(`[...document.querySelectorAll('#cmd-list .cmd-item')].filter(e => e.innerText.includes('Go to Info')).length`);
  await evaluate(`[...document.querySelectorAll('#cmd-list .cmd-item')].find(e => e.innerText.includes('Go to Info'))?.click()`);
  await sleep(600);
  const paletteNav = await evaluate(`document.getElementById('page-title')?.textContent === 'Info' && document.querySelector('.nav-item.active')?.dataset.nav === 'settings' && document.querySelector('#page-tabs .page-tab.active')?.dataset.tabRoute === 'info'`);
  check('Command palette finds and opens Info', paletteHits === 1 && paletteNav, JSON.stringify({ paletteHits, paletteNav }));
  check('Command palette has Back Up Now, Organize Replay Files, Open Backups Folder and Check Archive Health', paletteExtraOk, JSON.stringify(paletteCommands.slice(0, 30)));
  const darkBefore = await evaluate(`({ accent: getComputedStyle(document.documentElement).getPropertyValue('--accent').trim(), radius: getComputedStyle(document.documentElement).getPropertyValue('--corner-radius').trim(), pattern: document.documentElement.dataset.pattern || '' })`);
  await evaluate(`window.dispatchEvent(new KeyboardEvent('keydown', { key: 'l', bubbles: true }))`);
  await sleep(600);
  const lightOnL = await evaluate(`document.documentElement.dataset.themeLight === '1'`);
  await evaluate(`window.dispatchEvent(new KeyboardEvent('keydown', { key: 'l', bubbles: true }))`);
  await sleep(600);
  const lightOffL = await evaluate(`document.documentElement.dataset.themeLight === '0'`);
  const darkAfter = await evaluate(`({ accent: getComputedStyle(document.documentElement).getPropertyValue('--accent').trim(), radius: getComputedStyle(document.documentElement).getPropertyValue('--corner-radius').trim(), pattern: document.documentElement.dataset.pattern || '' })`);
  check('L shortcut toggles light and dark theme', lightOnL && lightOffL, `on=${lightOnL} off=${lightOffL}`);
  check('Light/dark toggle restores the full dark customization', darkBefore.accent === '#00FF88' && darkAfter.accent === darkBefore.accent && darkAfter.radius === darkBefore.radius && darkAfter.pattern === darkBefore.pattern, JSON.stringify({ darkBefore, darkAfter }));

  // 14i. Settings save automatically after a change, even when leaving the page before the Save button.
  await nav('settings');
  await sleep(600);
  const autoBefore = await evaluate(`document.getElementById('set-notify')?.checked`);
  await evaluate(`(() => { const el = document.getElementById('set-notify'); if (!el) return false; el.checked = !el.checked; el.dispatchEvent(new Event('input', { bubbles: true })); el.dispatchEvent(new Event('change', { bubbles: true })); return true; })()`);
  await nav('info');
  await sleep(1400);
  await nav('settings');
  await sleep(700);
  const autoAfter = await evaluate(`document.getElementById('set-notify')?.checked`);
  check('Settings auto-save changes when you leave the page', typeof autoBefore === 'boolean' && autoAfter === !autoBefore, `before=${autoBefore} after=${autoAfter}`);
  await evaluate(`(() => { const el = document.getElementById('set-notify'); if (!el) return false; el.checked = ${autoBefore}; el.dispatchEvent(new Event('input', { bubbles: true })); el.dispatchEvent(new Event('change', { bubbles: true })); return true; })()`);
  await sleep(900);

  // 14g-3. v0.15.2: replay copies under Nexus Replays with game folders only (no clips).
  const mirrorRoot = join(dataDir, 'Nexus Replays');
  const legacyMirrorSession = '2026-12-31_20-00-00_Migrated Copy';
  const legacyMirrorDir = join(dataDir, 'Replays Nexus', 'Fortnite', legacyMirrorSession);
  mkdirSync(legacyMirrorDir, { recursive: true });
  writeFileSync(join(legacyMirrorDir, 'Legacy Copy - Game 01.replay'), Buffer.from('legacy replay copy'));
  const mirrorState = await evaluate(`(async () => {
    const inv = window.__nexusInvoke;
    const before = await inv('mirror:status');
    const cfg = await inv('mirror:configure', { folder: ${JSON.stringify(mirrorRoot)}, autoSync: true });
    const synced = await inv('mirror:sync');
    const verified = await inv('mirror:verify');
    const restore = await inv('mirror:testRestore');
    const list = await inv('mirror:list');
    return { before, cfg, synced, verified, restore, list };
  })()`);
  const mirrorDisk = (() => {
    const groups = mirrorState.list?.sessions || [];
    const first = groups[0]?.replays?.[0];
    const allFiles = readdirSync(mirrorRoot, { recursive: true }).map(String);
    return {
      folderExists: existsSync(mirrorRoot),
      sessionFolders: groups.filter((g) => g.folderPath && existsSync(g.folderPath)).length,
      copyExists: !!first && existsSync(first.path),
      sameBytes: !!first && existsSync(first.path) && existsSync(first.sourcePath) && readFileSync(first.path, 'utf8') === readFileSync(first.sourcePath, 'utf8'),
      clipsFolder: existsSync(join(mirrorRoot, '_Clips')),
      clipFiles: allFiles.filter((f) => /\.(mp4|m4v|mkv|mov|webm)$/i.test(f)).length,
      nonReplayFiles: allFiles.filter((f) => /\.[a-z0-9]+$/i.test(f) && !/\.replay$/i.test(f) && !/\.json$/i.test(f)).length,
      gameFolders: ['Fortnite', 'Valorant'].filter((g) => existsSync(join(mirrorRoot, g))).length,
      nestedGameFolder: groups.length > 0 && groups.every((g) => /^(Fortnite|Valorant|Counter-Strike 2|League of Legends|Dota 2|PUBG|Rocket League|General)[\\/]/.test(g.folderName || '')),
      legacyMoved: existsSync(join(mirrorRoot, 'Fortnite', legacyMirrorSession, 'Legacy Copy - Game 01.replay')) &&
        !existsSync(join(legacyMirrorDir, 'Legacy Copy - Game 01.replay'))
    };
  })();
  const defaultMirrorLeaf = String(mirrorState.before?.defaultFolder || '').replace(/\\/g, '/').split('/').pop();
  check('Replay copies use Nexus Replays with game and session folders, no clips, verify, restore and migrate old copies',
    defaultMirrorLeaf === 'Nexus Replays' &&
    mirrorState.cfg?.folder === mirrorRoot && mirrorState.synced?.ok && mirrorState.synced?.totalReplays >= 1 &&
    mirrorState.synced?.totalClips === undefined && mirrorState.verified?.ok && mirrorState.verified?.checked >= 1 &&
    mirrorState.restore?.ok && mirrorState.restore?.tested >= 1 && mirrorDisk.folderExists && mirrorDisk.sessionFolders >= 1 &&
    mirrorDisk.copyExists && mirrorDisk.sameBytes && !mirrorDisk.clipsFolder && mirrorDisk.clipFiles === 0 && mirrorDisk.nonReplayFiles === 0 &&
    mirrorDisk.gameFolders >= 2 && mirrorDisk.nestedGameFolder && mirrorDisk.legacyMoved && mirrorState.list?.clips === undefined,
    JSON.stringify({ before: mirrorState.before?.defaultFolder, cfg: mirrorState.cfg?.folder, synced: mirrorState.synced && { ok: mirrorState.synced.ok, replays: mirrorState.synced.totalReplays, totalClips: mirrorState.synced.totalClips }, verified: mirrorState.verified && { ok: mirrorState.verified.ok, checked: mirrorState.verified.checked }, restore: mirrorState.restore && { ok: mirrorState.restore.ok, tested: mirrorState.restore.tested }, mirrorDisk }));

  const orphanMirrorDir = join(mirrorRoot, 'Fortnite', 'Unused Smoke Session');
  mkdirSync(orphanMirrorDir, { recursive: true });
  const orphanMirrorFile = join(orphanMirrorDir, 'unused-copy.replay');
  writeFileSync(orphanMirrorFile, Buffer.from('unused replay copy'));
  await nav('replays');
  await waitFor(`!!document.getElementById('mirror-sessions-card')`, 6000);
  const mirrorUi = await evaluate(`({ title: document.querySelector('#view-root')?.innerText || '', folder: document.getElementById('mirror-folder')?.value || '', folderCard: !!document.querySelector('.folder-card[data-folder-card="mirror-folder"]'), folderPathShown: (document.querySelector('#mirror-folder-fpath')?.textContent || '').includes('Nexus Replays'), openBtn: document.querySelectorAll('.mirror-open-replay').length, syncBtn: !!document.getElementById('mirror-sync'), verifyBtn: !!document.getElementById('mirror-verify'), restoreBtn: !!document.getElementById('mirror-test-restore'), clipsToggle: !!document.getElementById('mirror-clips'), clipsCard: !!document.getElementById('mirror-clips-card'), gameHeaders: document.querySelectorAll('.mirror-game-head').length, orphanRows: document.querySelectorAll('.mirror-orphan-row').length, orphanCard: !!document.getElementById('mirror-orphans-card') })`);
  check('Replay Copies view groups games, shows unused copies and has no clips options',
    mirrorUi.folder === mirrorRoot && mirrorUi.folderCard && mirrorUi.folderPathShown && mirrorUi.openBtn >= 1 && mirrorUi.syncBtn && mirrorUi.verifyBtn && mirrorUi.restoreBtn && !mirrorUi.clipsToggle && !mirrorUi.clipsCard && /Nexus Replays/.test(mirrorUi.title) && /Game name/.test(mirrorUi.title) && /only for replays/.test(mirrorUi.title) && mirrorUi.gameHeaders >= 2 && mirrorUi.orphanRows >= 1 && mirrorUi.orphanCard,
    JSON.stringify({ folder: mirrorUi.folder, openBtn: mirrorUi.openBtn, syncBtn: mirrorUi.syncBtn, clipsToggle: mirrorUi.clipsToggle, gameHeaders: mirrorUi.gameHeaders, orphanRows: mirrorUi.orphanRows }));
  const activeMirrorCopy = mirrorState.list?.sessions?.[0]?.replays?.[0]?.path || '';
  const orphanApi = await evaluate(`(async () => {
    const inv = window.__nexusInvoke;
    const ls = await inv('mirror:list');
    const paths = (ls.orphans || []).map((o) => o.path);
    const rm = await inv('mirror:removeOrphans', { paths });
    const after = await inv('mirror:list');
    const vf = await inv('mirror:verify');
    return { before: paths.length, removed: rm.removed, failed: rm.failed, after: after.orphanCount, verifyOk: vf.ok };
  })()`);
  check('Unused replay copies can be reviewed and removed without touching active copies',
    orphanApi.before >= 1 && orphanApi.removed === orphanApi.before && orphanApi.failed === 0 && orphanApi.after === 0 && orphanApi.verifyOk && !existsSync(orphanMirrorFile) && !!activeMirrorCopy && existsSync(activeMirrorCopy),
    JSON.stringify({ orphanApi, orphanGone: !existsSync(orphanMirrorFile), activeStill: !!activeMirrorCopy && existsSync(activeMirrorCopy) }));

  await nav('sessions');
  await waitFor(`!!document.querySelector('.ses-pick[data-id="smoke-sess-val"]')`, 6000);
  await click('.ses-pick[data-id="smoke-sess-val"]');
  await waitFor(`!!document.getElementById('ses-add-note-btn')`, 6000);
  await click('#ses-add-note-btn');
  await waitFor(`!!document.getElementById('note-text')`, 3000);
  await evaluate(`(() => { const el = document.getElementById('note-text'); el.value = 'Smoke note: clutch round'; el.dispatchEvent(new Event('input', { bubbles: true })); return true; })()`);
  await click('#note-save');
  const noteVisible = await waitFor(`[...document.querySelectorAll('.ses-note-row')].some((r) => r.innerText.includes('Smoke note: clutch round'))`, 6000);
  const notesApi = await evaluate(`window.__nexusInvoke('notes:list', { sessionId: 'smoke-sess-val' })`);
  const note = (notesApi?.notes || []).find((n) => (n.text || '').includes('Smoke note: clutch round'));
  check('Session notes save with a time offset and show in the session timeline',
    noteVisible && !!note && typeof note.offsetSeconds === 'number' && note.offsetSeconds >= 0,
    JSON.stringify({ noteVisible, note: note && { offset: note.offsetSeconds, near: note.nearestMatchLabel || note.nearestClipLabel || '' } }));

  const organizerUi = await evaluate(`({ merge: !!document.getElementById('ses-merge-btn'), move: !!document.getElementById('ses-move-btn'), split: !!document.getElementById('ses-split-btn'), trackedCb: document.querySelectorAll('.ses-tracked-cb').length, archiveCb: document.querySelectorAll('.ses-archive-cb').length })`);
  const splitState = await evaluate(`(async () => {
    const inv = window.__nexusInvoke;
    const r = await inv('sessions:split', { sessionId: 'smoke-sess-fn2', newName: 'Smoke Split Session', matchIds: ['smoke-arch-fn-2'] });
    const split = await inv('sessions:get', { id: r.newSessionId });
    const undo = await inv('sessions:undoOrganize', { undoId: r.undoId });
    const after = await inv('sessions:get', { id: 'smoke-sess-fn2' });
    return { ok: r.ok, splitHas: (split.matches || []).some((m) => m.id === 'smoke-arch-fn-2'), undoOk: undo.ok, afterHas: (after.matches || []).some((m) => m.id === 'smoke-arch-fn-2') };
  })()`);
  await click('.ses-pick[data-id="smoke-sess-fn2"]');
  const replayBtnShown = await waitFor(`!!document.querySelector('.ses-open-replay:not([disabled])')`, 5000);
  check('Session organizer UI, split with Undo and Open replay button work',
    organizerUi.merge && organizerUi.move && organizerUi.split && (organizerUi.trackedCb + organizerUi.archiveCb) >= 1 &&
    splitState.ok && splitState.splitHas && splitState.undoOk && splitState.afterHas && replayBtnShown,
    JSON.stringify({ organizerUi, splitState, replayBtnShown }));

  await nav('search');
  await waitFor(`!!document.getElementById('search-input')`, 6000);
  await evaluate(`(() => { const el = document.getElementById('search-input'); el.value = 'Ascent'; el.dispatchEvent(new Event('input', { bubbles: true })); return true; })()`);
  await click('#search-run');
  const searchUi = await waitFor(`document.querySelectorAll('#search-results .search-result').length >= 1`, 6000);
  const searchState = await evaluate(`({ rows: document.querySelectorAll('#search-results .search-result').length, groups: [...document.querySelectorAll('#search-results .search-group')].map((g) => g.dataset.group || ''), text: document.getElementById('search-results')?.innerText || '' })`);
  await click('#search-save-view');
  await waitFor(`!!document.getElementById('sv-name')`, 3000);
  await evaluate(`(() => { document.getElementById('sv-name').value = 'Smoke Search View'; return true; })()`);
  await click('#sv-save');
  await sleep(700);
  const viewsSaved = await evaluate(`window.__nexusInvoke('search:savedViews')`);
  const savedView = (Array.isArray(viewsSaved) ? viewsSaved : []).find((v) => v.name === 'Smoke Search View');
  let viewDeleteOk = false;
  if (savedView) {
    const del = await evaluate(`window.__nexusInvoke('search:deleteView', { id: ${JSON.stringify(savedView.id)} })`);
    viewDeleteOk = !!del?.ok;
  }
  check('Unified search finds results, groups them and saves and deletes a view',
    searchUi && searchState.rows >= 1 && /Ascent/i.test(searchState.text) && searchState.groups.length >= 1 && !!savedView && viewDeleteOk,
    JSON.stringify({ rows: searchState.rows, groups: searchState.groups, savedView: savedView?.name || '', viewDeleteOk }));
  const exampleOk = await evaluate(`!!document.querySelector('.search-example[data-query="Clips this month"]')`);
  await click('.search-example[data-query="Clips this month"]');
  const naturalOk = await waitFor(`document.querySelectorAll('#search-summary .search-interpreted-chip').length >= 1 && /Clips/i.test(document.getElementById('search-summary')?.innerText || '')`, 6000);
  const naturalSearch = await evaluate(`({ query: document.getElementById('search-input')?.value || '', chips: [...document.querySelectorAll('#search-summary .search-interpreted-chip')].map(x => x.textContent.trim()), examples: document.querySelectorAll('.search-example').length, total: document.getElementById('search-summary')?.innerText || '' })`);
  check('Natural language search understands clips and time range and shows example chips',
    exampleOk && naturalOk && naturalSearch.query === 'Clips this month' && naturalSearch.examples >= 3 && naturalSearch.chips.some(t => /Clips/i.test(t)) && naturalSearch.chips.some(t => /month/i.test(t)),
    JSON.stringify(naturalSearch));

  const clipTextToggle = await evaluate(`(async () => {
    const cb = document.getElementById('search-clip-text');
    if (!cb) return { ok: false };
    const before = cb.checked;
    cb.click();
    await new Promise((r) => setTimeout(r, 500));
    const cfg = await window.__nexusInvoke('settings:get');
    const after = cb.checked;
    cb.click();
    await new Promise((r) => setTimeout(r, 500));
    return { ok: true, before, after, saved: !!cfg?.settings?.clipTextSearchEnabled, hint: document.querySelector('.search-clip-text-text')?.innerText || '' };
  })()`);
  check('Search page has an opt-in Search inside clip text toggle saved in settings',
    clipTextToggle.ok && clipTextToggle.after === true && clipTextToggle.saved && /local/i.test(clipTextToggle.hint),
    JSON.stringify(clipTextToggle));

  await nav('tracker');
  await waitFor(`!!document.getElementById('tracker-health-card') || !!document.querySelector('.tracker-tab[data-pane="games"]')`, 6000);
  if (!(await evaluate(`!!document.getElementById('tracker-health-card')`))) {
    await click('.tracker-tab[data-pane="games"]');
    await sleep(500);
  }
  await waitFor(`!!document.getElementById('tracker-health-card')`, 5000);
  const healthState = await evaluate(`(async () => { const api = await window.__nexusInvoke('tracking:health'); return { card: !!document.getElementById('tracker-health-card'), overall: document.getElementById('tracker-health-overall')?.textContent?.trim() || '', rows: document.querySelectorAll('#tracker-health-card .health-game-row').length, apiOverall: api.overall || '', apiGames: (api.games || []).length, totals: !!api.totals }; })()`);
  check('Tracking Health Center shows per-game status, last sync and pending counts',
    healthState.card && healthState.rows >= 1 && healthState.apiGames >= 1 && healthState.apiOverall.length > 0 && healthState.totals && healthState.overall.length > 0,
    JSON.stringify(healthState));

  await nav('insights');
  await waitFor(`!!document.getElementById('ins-period') && document.querySelectorAll('.ins-metric').length >= 1`, 6000);
  const insWeek = await evaluate(`({ metrics: document.querySelectorAll('.ins-metric').length, title: document.querySelector('.ins-head')?.innerText || '', csvBtn: !!document.getElementById('ins-export-csv'), shareBtn: !!document.getElementById('ins-share') })`);
  await evaluate(`(() => { const el = document.getElementById('ins-period'); el.value = 'month'; el.dispatchEvent(new Event('change', { bubbles: true })); return true; })()`);
  await sleep(900);
  const insMonth = await evaluate(`({ value: document.getElementById('ins-period')?.value || '', head: document.querySelector('.ins-head')?.innerText || '' })`);
  const csvPath = join(dataDir, 'insights-smoke.csv');
  const csvRes = await evaluate(`window.__nexusInvoke('insights:exportCsv', { period: 'week', path: ${JSON.stringify(csvPath)} })`);
  const csvOk = !!csvRes?.ok && existsSync(csvPath) && readFileSync(csvPath, 'utf8').replace(/^\uFEFF/, '').startsWith('Section,Metric,Current,Previous,Delta');
  await click('#ins-share');
  const insShareOpen = await waitFor(`!!document.querySelector('#ins-share-preview') && document.getElementById('ins-share-preview').width > 0`, 5000);
  await click('#ins-share-close');
  check('Insights report compares week/month, exports CSV and builds a share card',
    insWeek.metrics >= 6 && insWeek.csvBtn && insWeek.shareBtn && /This week/i.test(insWeek.title) && insMonth.value === 'month' && /This month/i.test(insMonth.head) && csvOk && insShareOpen,
    JSON.stringify({ metrics: insWeek.metrics, month: insMonth.value, csvOk, insShareOpen }));

  await nav('data');
  await waitFor(`!!document.getElementById('storage-card') && document.querySelectorAll('.storage-session-row').length >= 1`, 8000);
  const storageUi = await evaluate(`({ title: document.getElementById('storage-card')?.innerText || '', rows: document.querySelectorAll('.storage-session-row').length, moveBtn: !!document.getElementById('storage-move-btn'), chips: document.querySelectorAll('#storage-card .stat-chip').length })`);
  const beforeStorage = await evaluate(`(async () => { const d = await window.__nexusInvoke('sessions:get', { id: 'smoke-sess-fn2' }); const m = (d.matches || []).find((x) => x.id === 'smoke-arch-fn-2'); return { folder: d.session?.archivePath || '', file: m?.archivedFilePath || '' }; })()`);
  const targetMove = join(dataDir, 'MovedReplays');
  const storageMove = await evaluate(`(async () => {
    const inv = window.__nexusInvoke;
    const ov = await inv('storage:overview');
    const pv = await inv('storage:previewMove', { sessionIds: ['smoke-sess-fn2'] });
    const mv = await inv('storage:moveSessions', { sessionIds: ['smoke-sess-fn2'], targetFolder: ${JSON.stringify(targetMove)} });
    const mid = await inv('sessions:get', { id: 'smoke-sess-fn2' });
    const und = await inv('storage:undoMove', { undoId: mv.undoId });
    return { ovOk: !!ov && Array.isArray(ov.sessions) && typeof ov.archiveBytes === 'number' && typeof ov.mirrorBytes === 'number', pvOk: !!pv && pv.totalFiles >= 1, mvOk: mv.ok, movedFiles: mv.movedFiles, undoOk: und.ok, midFolder: mid.session?.archivePath || '' };
  })()`);
  const afterStorage = await evaluate(`(async () => { const d = await window.__nexusInvoke('sessions:get', { id: 'smoke-sess-fn2' }); const m = (d.matches || []).find((x) => x.id === 'smoke-arch-fn-2'); return { folder: d.session?.archivePath || '', file: m?.archivedFilePath || '' }; })()`);
  const storageDiskOk = existsSync(beforeStorage.file) && afterStorage.file === beforeStorage.file && afterStorage.folder === beforeStorage.folder && storageMove.midFolder !== beforeStorage.folder;
  check('Storage planner shows sizes, previews moves, moves session files and Undo restores them',
    storageUi.moveBtn && storageUi.rows >= 1 && /Archive/i.test(storageUi.title) && /Mirror/i.test(storageUi.title) && storageUi.chips >= 4 &&
    storageMove.ovOk && storageMove.pvOk && storageMove.mvOk && storageMove.movedFiles >= 1 && storageMove.undoOk && storageDiskOk,
    JSON.stringify({ rows: storageUi.rows, chips: storageUi.chips, storageMove, storageDiskOk }));
  await waitFor(`!!document.getElementById('storage-cleanup-card')`, 6000);
  const cleanupUi = await evaluate(`(async () => {
    const r = await window.__nexusInvoke('studio:storageReport');
    return {
      card: !!document.getElementById('storage-cleanup-card'),
      cleanBtn: !!document.getElementById('storage-clean-temp'),
      backups: !!document.getElementById('storage-open-backups'),
      exports: !!document.getElementById('storage-open-exports'),
      apiOk: r?.ok !== false && typeof r?.backupBytes === 'number' && typeof r?.tempBytes === 'number' && typeof r?.reclaimableBytes === 'number'
    };
  })()`);
  check('Data view shows reclaimable space for temp exports, backups and exports',
    cleanupUi.card && cleanupUi.cleanBtn && cleanupUi.backups && cleanupUi.exports && cleanupUi.apiOk,
    JSON.stringify(cleanupUi));

  const guard = await evaluate(`window.__nexusInvoke('archive:guardCheck')`);
  check('Archive guard returns a quiet background status without repeating alerts',
    !!guard && guard.enabled === true && typeof guard.shouldAlert === 'boolean' && typeof guard.summary === 'string' && guard.summary.length > 0 && guard.totalMissingFiles >= 0,
    JSON.stringify({ enabled: guard?.enabled, shouldAlert: guard?.shouldAlert, total: guard?.totalIssues, summary: guard?.summary }));

  const tpApi = await evaluate(`(async () => {
    const inv = window.__nexusInvoke;
    const scopes = await inv('topPlays:scopes');
    const s = (scopes.sessions || []).find((x) => x.clipCount >= 1);
    const plays = s ? await inv('topPlays:get', { scope: 'session', id: s.id }) : null;
    return { scopeCount: (scopes.sessions || []).length, clipCount: s?.clipCount || 0, plays: plays?.plays || [], title: plays?.title || '' };
  })()`);
  await nav('clips');
  await waitFor(`!!document.getElementById('clips-top-plays')`, 6000);
  await click('#clips-top-plays');
  await waitFor(`!!document.getElementById('tp-modal')`, 5000);
  await sleep(500);
  const tpUi = await evaluate(`(async () => {
    const sel = document.getElementById('tp-scope-id');
    const opt = [...(sel?.options || [])].find((o) => o.value);
    if (opt) { sel.value = opt.value; sel.dispatchEvent(new Event('change', { bubbles: true })); }
    document.getElementById('tp-load')?.click();
    await new Promise((r) => setTimeout(r, 800));
    const listText = document.getElementById('tp-list')?.innerText || '';
    const shareBtn = document.getElementById('tp-share');
    return { hasOption: !!opt, text: listText, playButtons: document.querySelectorAll('#tp-list .tp-play').length, shareEnabled: !!shareBtn && !shareBtn.disabled };
  })()`);
  let tpShareOpen = false;
  if (tpUi.shareEnabled) {
    await click('#tp-share');
    tpShareOpen = await waitFor(`!!document.querySelector('#tp-share-preview') && document.getElementById('tp-share-preview').width > 0`, 5000);
    await click('#tp-share-close');
  }
  check('Top Plays ranks linked session clips and opens a share card',
    tpApi.clipCount >= 1 && tpApi.plays.length >= 1 && tpApi.plays.some((p) => /smoke-clip/i.test(p.fileName || '')) && tpUi.hasOption && tpUi.playButtons >= 1 && /smoke-clip/i.test(tpUi.text) && tpUi.shareEnabled && tpShareOpen,
    JSON.stringify({ clipCount: tpApi.clipCount, plays: tpApi.plays.length, ui: { hasOption: tpUi.hasOption, plays: tpUi.playButtons, shareEnabled: tpUi.shareEnabled }, tpShareOpen }));

  const bundlePath = join(dataDir, 'smoke-migration.nexusbundle.zip');
  const mig = await evaluate(`(async () => {
    const inv = window.__nexusInvoke;
    const ex = await inv('migration:export', { path: ${JSON.stringify(bundlePath)}, includeReplays: true });
    const pv = await inv('migration:preview', { path: ${JSON.stringify(bundlePath)} });
    const bad = await inv('migration:preview', { path: ${JSON.stringify(join(dataDir, 'missing.nexusbundle.zip'))} });
    return { ex, pv, bad };
  })()`);
  await nav('settings');
  await waitFor(`!!document.getElementById('mig-export') && !!document.getElementById('mig-import')`, 6000);
  await click('#mig-export');
  const migModal = await waitFor(`!!document.getElementById('mig-include-replays')`, 6000);
  const migCopy = await evaluate(`/replay/i.test(document.getElementById('modal-container')?.innerText || '')`);
  await click('#mig-export-cancel');
  await sleep(300);
  check('Migration bundle exports with checksums, previews counts and shows Settings controls',
    mig.ex?.ok && existsSync(bundlePath) && mig.pv?.valid && mig.pv?.includeReplays && mig.pv?.replayFileCount >= 1 && (mig.pv?.counts?.sessions || 0) >= 4 && mig.bad?.valid === false && migModal && migCopy,
    JSON.stringify({ exOk: mig.ex?.ok, bytes: mig.ex?.bytes || 0, replayFiles: mig.pv?.replayFileCount || 0, counts: mig.pv?.counts, badValid: mig.bad?.valid, migModal }));
  const migWizard = await evaluate(`({ steps: document.querySelectorAll('.mig-step').length, folderCheck: !!document.getElementById('mig-folder-check'), title: /Move NEXUS to a New PC/i.test(document.body.innerText || '') })`);
  check('Settings shows the Move NEXUS to a New PC wizard with three steps and folder check',
    migWizard.title && migWizard.steps === 3 && migWizard.folderCheck, JSON.stringify(migWizard));

  // 14g-4. v0.16.0: full health check, off-PC backup, manual tracking, OBS clip saving and session bundles.
  const offPcFolder = mkdtempSync(join(tmpdir(), 'nexus-offpc-smoke-'));
  const healthBackup = await evaluate(`(async () => {
    const inv = window.__nexusInvoke;
    const h = await inv('health:check');
    const fix = await inv('health:fix', { id: 'sync_mirror' });
    const ex = await inv('backup:exportOffPc', { folder: ${JSON.stringify(offPcFolder)} });
    const test = await inv('backup:testOffPc', { folder: ${JSON.stringify(offPcFolder)} });
    const bad = await inv('backup:exportOffPc', { folder: '' });
    return { h, fix, ex, test, bad };
  })()`);
  check('Full health check covers every core system and off-PC backup exports and verifies a copy',
    Array.isArray(healthBackup.h?.checks) && healthBackup.h.checks.length >= 8 && ['ok', 'warn', 'fail'].includes(healthBackup.h.overall) && healthBackup.fix?.ok &&
    healthBackup.ex?.ok && healthBackup.ex.verified && existsSync(healthBackup.ex.path) && healthBackup.test?.ok && healthBackup.test.copyVerified && healthBackup.test.integrityOk && healthBackup.bad?.ok === false,
    JSON.stringify({ overall: healthBackup.h?.overall, ok: healthBackup.h?.okCount, warn: healthBackup.h?.warnCount, fail: healthBackup.h?.failCount, fix: healthBackup.fix?.ok, exportOk: healthBackup.ex?.ok, testOk: healthBackup.test?.ok }));

  await nav('data');
  await waitFor(`!!document.getElementById('health-check-card') && !!document.getElementById('offpc-backup-card')`, 7000);
  const healthUi = await evaluate(`({ healthCard: !!document.getElementById('health-check-card'), healthRows: document.querySelectorAll('.health-check-row').length, overall: document.getElementById('health-overall-badge')?.textContent?.trim() || '', offpcCard: !!document.getElementById('offpc-backup-card'), offpcFolder: !!document.getElementById('offpc-folder'), offpcFolderCard: !!document.querySelector('.folder-card[data-folder-card="offpc-folder"]'), offpcExport: !!document.getElementById('offpc-export'), offpcTest: !!document.getElementById('offpc-test') })`);
  check('Data view shows the full health check and off-PC backup folder card',
    healthUi.healthCard && healthUi.healthRows >= 8 && healthUi.overall.length > 0 && healthUi.offpcCard && healthUi.offpcFolder && healthUi.offpcFolderCard && healthUi.offpcExport && healthUi.offpcTest,
    JSON.stringify(healthUi));
  rmSync(offPcFolder, { recursive: true, force: true });

  const manualState = await evaluate(`(async () => {
    const inv = window.__nexusInvoke;
    const games = await inv('manual:games');
    const res = await inv('manual:create', { game: 'apex', sessionName: 'Smoke Manual Session', label: 'Manual Apex Win', map: "World's Edge", agent: 'Wraith', placement: 1, eliminations: 7, deaths: 2, assists: 3, damageDealt: 1500, durationMinutes: 18, win: true, tags: 'manual, apex', notes: 'Smoke manual' });
    const list = await inv('matches:list', { sessionId: res.sessionId });
    const detail = await inv('sessions:get', { id: res.sessionId });
    return { gameCount: (games.games || []).length, resOk: res.ok, sessionId: res.sessionId, game: detail.session?.game || '', matchCount: (list || []).length, label: list?.[0]?.label || '', elims: list?.[0]?.eliminations, placement: list?.[0]?.placement };
  })()`);
  await nav('matches');
  await waitFor(`!!document.getElementById('m-add-manual')`, 6000);
  await click('#m-add-manual');
  const manualModal = await waitFor(`!!document.getElementById('mm-game') && !!document.getElementById('mm-session') && !!document.getElementById('mm-place')`, 4000);
  const manualUi = await evaluate(`({ gameOptions: document.getElementById('mm-game')?.options.length || 0, custom: !!document.getElementById('mm-game-custom'), win: !!document.getElementById('mm-win'), hint: !!document.getElementById('m-manual-hint') })`);
  await click('#mm-cancel');
  await sleep(250);
  check('Manual tracking creates a session and match for an unsupported game and shows the form',
    manualState.gameCount >= 3 && manualState.resOk && manualState.game === 'apex' && manualState.matchCount === 1 && manualState.label === 'Manual Apex Win' && manualState.elims === 7 && manualState.placement === 1 && manualModal && manualUi.gameOptions >= 4 && manualUi.custom && manualUi.win && manualUi.hint,
    JSON.stringify({ manualState, manualModal, manualUi }));

  const obsState = await evaluate(`(async () => {
    const inv = window.__nexusInvoke;
    const before = await inv('obs:status');
    const cfg = await inv('obs:configure', { enabled: true, host: '127.0.0.1', port: 4455 });
    const off = await inv('obs:configure', { enabled: false });
    return { before, cfg, off };
  })()`);
  await nav('clips');
  await waitFor(`!!document.getElementById('clips-obs-save') && !!document.getElementById('clips-obs-settings')`, 6000);
  await click('#clips-obs-settings');
  const obsModal = await waitFor(`!!document.getElementById('obs-host') && !!document.getElementById('obs-port')`, 4000);
  const obsUi = await evaluate(`({ host: document.getElementById('obs-host')?.value || '', port: document.getElementById('obs-port')?.value || '', password: !!document.getElementById('obs-password'), testBtn: !!document.getElementById('obs-test'), saveBtn: !!document.getElementById('obs-save') })`);
  await click('#obs-cancel');
  await sleep(250);
  check('OBS Studio clip saving has local settings, test controls and clips page buttons',
    obsState.before?.enabled === false && obsState.before?.host === '127.0.0.1' && obsState.before?.port === 4455 && obsState.before?.hasPassword === false && obsState.cfg?.enabled === true && obsState.cfg?.configured === true && obsState.off?.enabled === false && obsModal && obsUi.host.length > 0 && obsUi.password && obsUi.testBtn && obsUi.saveBtn,
    JSON.stringify({ before: obsState.before, cfgEnabled: obsState.cfg?.enabled, offEnabled: obsState.off?.enabled, obsModal, obsUi }));

  const sessionBundlePath = join(dataDir, 'smoke-session.nexus-session.zip');
  const sb = await evaluate(`(async () => {
    const inv = window.__nexusInvoke;
    const ex = await inv('sessionBundle:export', { sessionId: 'smoke-sess-fn', path: ${JSON.stringify(sessionBundlePath)}, includeReplays: true, includeClips: false });
    const pv = await inv('sessionBundle:preview', { path: ${JSON.stringify(sessionBundlePath)} });
    const im = await inv('sessionBundle:import', { path: ${JSON.stringify(sessionBundlePath)}, includeReplays: false, includeClips: false });
    const detail = im.sessionId ? await inv('sessions:get', { id: im.sessionId }) : null;
    const bad = await inv('sessionBundle:preview', { path: ${JSON.stringify(join(dataDir, 'missing.nexus-session.zip'))} });
    return { ex, pv, im, importedName: detail?.session?.name || '', importedMatches: (detail?.matches || []).length, bad };
  })()`);
  await nav('sessions');
  await waitFor(`!!document.getElementById('ses-bundle-import-btn')`, 6000);
  await waitFor(`!!document.querySelector('.ses-pick[data-id="smoke-sess-fn"]')`, 6000);
  await click('.ses-pick[data-id="smoke-sess-fn"]');
  await waitFor(`!!document.getElementById('ses-bundle-export-btn')`, 6000);
  const bundleUi = await evaluate(`({ importBtn: !!document.getElementById('ses-bundle-import-btn'), exportBtn: !!document.getElementById('ses-bundle-export-btn') })`);
  check('Session review bundle exports, previews and imports a single session; sessions view shows both controls',
    sb.ex?.ok && existsSync(sessionBundlePath) && sb.pv?.valid && sb.pv?.includedReplayFiles >= 1 && sb.im?.ok && !!sb.im.sessionId && sb.im.sessionId !== 'smoke-sess-fn' && sb.importedName.length > 0 && sb.importedMatches >= 1 && sb.bad?.valid === false && bundleUi.importBtn && bundleUi.exportBtn,
    JSON.stringify({ exOk: sb.ex?.ok, preview: { valid: sb.pv?.valid, replays: sb.pv?.includedReplayFiles, matches: sb.pv?.matches }, importOk: sb.im?.ok, newId: sb.im?.sessionId, importedMatches: sb.importedMatches, badValid: sb.bad?.valid, bundleUi }));

  // 14h. Your Games categories: two played games share the width 50/50, one game takes 100%.
  {
    const gdb = new Database(join(dataDir, 'nexus.db'));
    gdb.exec('PRAGMA busy_timeout = 4000;');
    gdb.run("DELETE FROM tracked_matches WHERE game NOT IN ('fortnite', 'valorant')");
    gdb.close();
  }
  await nav('info');
  await sleep(250);
  await nav('dashboard');
  await waitFor(`document.querySelectorAll('.dash-game-tile').length === 2`, 4000);
  const dashTwo = await evaluate(`(() => {
    const tiles = [...document.querySelectorAll('.dash-game-tile')];
    const widths = tiles.map(t => Math.round(t.getBoundingClientRect().width));
    const grid = document.querySelector('.dash-games-grid')?.getBoundingClientRect();
    const segs = [...document.querySelectorAll('.game-share-seg')].map(s => Math.round(s.getBoundingClientRect().width));
    const legend = [...document.querySelectorAll('.game-share-legend span')].map(s => s.textContent.trim());
    return { games: tiles.map(t => t.dataset.gameTile), widths, gridW: grid ? Math.round(grid.width) : 0, segs, legend };
  })()`);
  check('Dashboard Your Games shows 2 played games at 50/50 width',
    JSON.stringify(dashTwo.games) === JSON.stringify(['valorant', 'fortnite']) && dashTwo.widths.length === 2 &&
    Math.abs(dashTwo.widths[0] - dashTwo.widths[1]) <= 1 &&
    Math.abs((dashTwo.widths[0] + dashTwo.widths[1] + 10) - dashTwo.gridW) <= 4 &&
    dashTwo.segs.length === 2 && Math.abs(dashTwo.segs[0] - dashTwo.segs[1]) <= 2 &&
    dashTwo.legend.length === 2 && dashTwo.legend.every(t => /50%/.test(t)), JSON.stringify(dashTwo));
  {
    const gdb = new Database(join(dataDir, 'nexus.db'));
    gdb.exec('PRAGMA busy_timeout = 4000;');
    gdb.run("DELETE FROM tracked_matches WHERE game != 'fortnite'");
    gdb.close();
  }
  await nav('info');
  await sleep(250);
  await nav('dashboard');
  await waitFor(`document.querySelectorAll('.dash-game-tile').length === 1`, 4000);
  const dashOne = await evaluate(`(() => {
    const tiles = [...document.querySelectorAll('.dash-game-tile')];
    const widths = tiles.map(t => Math.round(t.getBoundingClientRect().width));
    const grid = document.querySelector('.dash-games-grid')?.getBoundingClientRect();
    const segs = [...document.querySelectorAll('.game-share-seg')].map(s => Math.round(s.getBoundingClientRect().width));
    const legend = [...document.querySelectorAll('.game-share-legend span')].map(s => s.textContent.trim());
    return { games: tiles.map(t => t.dataset.gameTile), widths, gridW: grid ? Math.round(grid.width) : 0, segs, legend };
  })()`);
  check('Dashboard Your Games shows 1 played game at 100% width',
    JSON.stringify(dashOne.games) === JSON.stringify(['fortnite']) && dashOne.widths.length === 1 &&
    Math.abs(dashOne.widths[0] - dashOne.gridW) <= 2 && dashOne.segs.length === 1 &&
    dashOne.legend.length === 1 && /100%/.test(dashOne.legend[0]), JSON.stringify(dashOne));
  await nav('settings');
  await sleep(700);

  // 15. Update window is optional, and the X button quits NEXUS completely.
  await sleep(300);
  const settingsNoClose = await evaluate(`({ closePrompt: !!document.getElementById('set-close-prompt'), closeTray: !!document.getElementById('set-close-tray') })`);
  check('Settings no longer shows obsolete close-prompt and close-to-tray toggles', !settingsNoClose.closePrompt && !settingsNoClose.closeTray, JSON.stringify(settingsNoClose));
  const updateOptional = await evaluate(`(async () => {
    const mod = await import('./js/update.js');
    mod.showUpdateModal({ latestVersion: '99.9.9', currentVersion: '0.0.1', installMode: 'portable', notes: '- Smoke note', releaseUrl: 'https://example.com' });
    await new Promise((r) => setTimeout(r, 250));
    const hasLater = !!document.getElementById('upd-later');
    const hasSkip = !!document.getElementById('upd-skip');
    const hasX = !!document.getElementById('modal-close-x');
    document.getElementById('upd-later')?.click();
    await new Promise((r) => setTimeout(r, 150));
    return { hasLater, hasSkip, hasX, closed: !document.getElementById('upd-install') };
  })()`);
  check('Update window is optional with Later, Skip this version and a close button', updateOptional.hasLater && updateOptional.hasSkip && updateOptional.hasX && updateOptional.closed, JSON.stringify(updateOptional));
  const closeClicked = await evaluate(`(() => { const el = document.getElementById('win-close'); if (!el) return false; el.click(); return true; })()`);
  let closeState = 'alive';
  for (let i = 0; i < 12; i++) {
    await sleep(350);
    const ps = Bun.spawnSync(['powershell.exe', '-NoProfile', '-Command', `$p = Get-Process -Id ${app.pid} -ErrorAction SilentlyContinue; if ($p) { 'alive' } else { 'gone' }`]);
    closeState = String(ps.stdout?.toString?.() || '').trim();
    if (closeState === 'gone') break;
  }
  check('Close button quits NEXUS completely on the first click', closeClicked && closeState === 'gone', `clicked=${closeClicked} state=${closeState}`);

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
