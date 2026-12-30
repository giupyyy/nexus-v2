import { invoke, on } from './bridge.js';
import { icon } from './icons.js';
import { esc, toast, openModal, closeModal, fmtElapsed } from './ui.js';
import { applyCustomization, sanitizeCustomization, DEFAULT_CUSTOMIZATION } from './customization.js';
import { renderDashboard } from './views/dashboard.js';
import { renderSessions } from './views/sessions.js';
import { renderTournaments } from './views/tournaments.js';
import { renderMatches, openEditMatchModal } from './views/matches.js';
import { renderClips, openClipPlayerModal } from './views/clips.js';
import { renderMonitor } from './views/monitor.js';
import { renderCustomization } from './views/customization.js';
import { renderSettings } from './views/settings.js';
import { renderInfo } from './views/info.js';

export const NAV_ITEMS = [
  { id: 'dashboard', label: 'Dashboard', icon: 'dashboard', subtitle: 'Personalized overview & replay command deck' },
  { id: 'sessions', label: 'Sessions', icon: 'sessions', subtitle: 'Auto-archive Fortnite replays as Game 1, 2…' },
  { id: 'tournaments', label: 'Tournaments', icon: 'trophy', subtitle: 'Configurable scoring & event tracking' },
  { id: 'matches', label: 'Matches & Stats', icon: 'matches', subtitle: 'Replay archive, manual stats & charts' },
  { id: 'clips', label: 'Clips', icon: 'clips', subtitle: 'Optional read-only Rewind clip library' },
  { id: 'monitor', label: 'System Monitor', icon: 'monitor', subtitle: 'Real-time Windows hardware telemetry' },
  { id: 'customization', label: 'Customization', icon: 'palette', subtitle: 'Themes, colors, layout & widget studio' },
  { id: 'info', label: 'Info & Profile', icon: 'user', subtitle: 'Your identity, Discord, GitHub & links' },
  { id: 'settings', label: 'Settings', icon: 'settings', subtitle: 'Paths, optional clips, backups & preferences', locked: true }
];

const PAGE_MAP = Object.fromEntries(NAV_ITEMS.map((p) => [p.id, p]));

export const appState = {
  route: 'dashboard',
  activeSession: null,
  clipsEnabled: false,
  customization: sanitizeCustomization(DEFAULT_CUSTOMIZATION),
  profile: null,
  latestSys: null,
  sysHistory: [],
  cleanupFn: null,
  dashboardCounts: { matches: 0, clips: 0 }
};

let saveTimer = null;

export function isNavVisible(id) {
  if (id === 'settings') return true;
  if (id === 'clips' && !appState.clipsEnabled) return false;
  return !appState.customization.hiddenNav.includes(id);
}

export function getVisibleNavItems() {
  return appState.customization.sidebarOrder
    .filter(isNavVisible)
    .map((id) => PAGE_MAP[id])
    .filter(Boolean);
}

async function emitCustomizationStatus(text, state = 'ok') {
  document.dispatchEvent(new CustomEvent('nexus:customization-status', { detail: { text, state } }));
}

export async function saveCustomization(next, options = {}) {
  appState.customization = sanitizeCustomization(next);
  applyCustomization(appState.customization);
  buildSidebar();
  if (appState.route === 'dashboard' && !options.skipDashboardRefresh) {
    navigate('dashboard');
  }
  if (typeof options.onApplied === 'function') options.onApplied(appState.customization);

  clearTimeout(saveTimer);
  await emitCustomizationStatus('Saving…', 'saving');
  saveTimer = setTimeout(async () => {
    try {
      const saved = await invoke('customization:save', appState.customization);
      appState.customization = sanitizeCustomization(saved);
      applyCustomization(appState.customization);
      buildSidebar();
      await emitCustomizationStatus('Saved automatically', 'ok');
      if (typeof options.onSaved === 'function') options.onSaved(appState.customization);
    } catch (err) {
      await emitCustomizationStatus(`Save failed: ${err.message}`, 'error');
    }
  }, 350);
}

export function navigate(route, options = {}) {
  let page = PAGE_MAP[route] || PAGE_MAP.dashboard;
  if (!isNavVisible(page.id)) page = PAGE_MAP.dashboard;
  appState.route = page.id;

  document.getElementById('page-title').textContent = page.label;
  document.getElementById('page-subtitle').textContent = page.subtitle;

  document.querySelectorAll('.nav-item').forEach((btn) => {
    btn.classList.toggle('active', btn.dataset.nav === page.id);
  });

  if (typeof appState.cleanupFn === 'function') {
    try { appState.cleanupFn(); } catch { }
    appState.cleanupFn = null;
  }

  const root = document.getElementById('view-root');
  root.classList.remove('view-enter');
  void root.offsetWidth;
  root.classList.add('view-enter');
  root.scrollTop = 0;

  const ctx = {
    navigate,
    appState,
    refreshShellStatus,
    saveCustomization,
    openStartSessionModal,
    openEditMatchModal: (match, tournaments, onSaved) => openEditMatchModal(match, tournaments, async () => {
      await refreshShellStatus();
      if (onSaved) onSaved();
    }),
    openClipPlayerModal
  };

  const rendererMap = {
    dashboard: renderDashboard,
    sessions: renderSessions,
    tournaments: renderTournaments,
    matches: renderMatches,
    clips: renderClips,
    monitor: renderMonitor,
    customization: renderCustomization,
    settings: renderSettings,
    info: renderInfo
  };

  const fn = rendererMap[page.id] || renderDashboard;
  Promise.resolve(fn(root, ctx, options)).then((cleanup) => {
    if (appState.route === page.id && typeof cleanup === 'function') {
      appState.cleanupFn = cleanup;
    }
  }).catch((err) => {
    root.innerHTML = `<div class="notice-bar warn">${icon('info', 16)}<span>Failed to load view: ${esc(err.message)}</span></div>`;
  });
}

export function buildSidebar() {
  const nav = document.getElementById('sidebar-nav');
  nav.innerHTML = getVisibleNavItems().map((item) => `
    <button class="nav-item" type="button" data-nav="${item.id}" title="${esc(item.label)}">
      ${icon(item.icon, 16)}
      <span>${esc(item.label)}</span>
      ${item.id === 'sessions' ? '<span class="nav-badge hidden" id="nav-badge-session"></span>' : ''}
      ${item.id === 'matches' ? '<span class="nav-badge hidden" id="nav-badge-matches"></span>' : ''}
      ${item.id === 'clips' ? '<span class="nav-badge hidden" id="nav-badge-clips"></span>' : ''}
    </button>
  `).join('');

  nav.querySelectorAll('.nav-item').forEach((btn) => {
    btn.classList.toggle('active', btn.dataset.nav === appState.route);
    btn.addEventListener('click', () => navigate(btn.dataset.nav));
  });

  const collapseBtn = document.getElementById('sidebar-collapse-btn');
  if (collapseBtn) {
    const collapsed = appState.customization.sidebarCollapsed;
    collapseBtn.innerHTML = icon(collapsed ? 'expand' : 'collapse', 15);
    collapseBtn.title = collapsed ? 'Expand sidebar' : 'Collapse sidebar';
    collapseBtn.onclick = () => saveCustomization({
      ...appState.customization,
      sidebarCollapsed: !appState.customization.sidebarCollapsed
    });
  }

  document.getElementById('cmd-trigger-label').innerHTML = `${icon('search', 13)}<span>Quick jump…</span>`;
  document.getElementById('cmd-palette-trigger').onclick = openCommandPalette;

  document.querySelectorAll('#topbar-telemetry [data-nav]').forEach((el) => {
    el.onclick = () => navigate(el.dataset.nav);
  });

  document.getElementById('topbar-session-btn').onclick = async () => {
    if (appState.activeSession) {
      await stopActiveSessionWithFeedback();
    } else {
      await openStartSessionModal();
    }
  };
}

export async function refreshShellStatus() {
  try {
    const dash = await invoke('dashboard:get');
    const clipsChanged = appState.clipsEnabled !== Boolean(dash.clipsEnabled);
    appState.clipsEnabled = Boolean(dash.clipsEnabled);
    appState.activeSession = dash.activeSession || null;
    appState.dashboardCounts = { matches: dash.totalMatches ?? 0, clips: dash.totalClips ?? 0 };
    updateSessionChrome();
    updateNavBadges(dash);
    if (clipsChanged) buildSidebar();
  } catch { }
}

function updateNavBadges(dash) {
  const sBadge = document.getElementById('nav-badge-session');
  if (sBadge) {
    if (dash.activeSession) {
      sBadge.textContent = 'LIVE';
      sBadge.className = 'nav-badge live';
    } else {
      sBadge.className = 'nav-badge hidden';
    }
  }
  const mBadge = document.getElementById('nav-badge-matches');
  if (mBadge) {
    if (dash.totalMatches > 0) {
      mBadge.textContent = String(dash.totalMatches);
      mBadge.className = 'nav-badge';
    } else mBadge.className = 'nav-badge hidden';
  }
  const cBadge = document.getElementById('nav-badge-clips');
  if (cBadge) {
    if (dash.clipsEnabled && dash.totalClips > 0) {
      cBadge.textContent = String(dash.totalClips);
      cBadge.className = 'nav-badge';
    } else cBadge.className = 'nav-badge hidden';
  }
}

function updateSessionChrome() {
  const dot = document.getElementById('sb-session-dot');
  const lbl = document.getElementById('sb-session-label');
  const meta = document.getElementById('sb-session-meta');
  const btn = document.getElementById('topbar-session-btn');

  if (appState.activeSession) {
    dot.className = 'status-dot live';
    lbl.textContent = appState.activeSession.name;
    meta.textContent = `${appState.activeSession.matchCount} game(s) · ${fmtElapsed(appState.activeSession.startedAtUtc)}`;
    btn.className = 'btn btn-danger btn-sm';
    btn.innerHTML = `${icon('stop', 13)}<span>Stop Session</span>`;
  } else {
    dot.className = 'status-dot idle';
    lbl.textContent = 'No Active Session';
    meta.textContent = 'Ready to archive replays';
    btn.className = 'btn btn-primary btn-sm';
    btn.innerHTML = `${icon('play', 13)}<span>Start Session</span>`;
  }
}

function updateTelemetryChrome(snap) {
  if (!snap) return;
  const cpuEl = document.getElementById('tb-cpu');
  const ramEl = document.getElementById('tb-ram');
  if (cpuEl) cpuEl.textContent = snap.cpuPercent !== null && snap.cpuPercent !== undefined ? `${Math.round(snap.cpuPercent)}%` : 'N/A';
  if (ramEl) ramEl.textContent = `${Math.round(snap.ramPercent)}%`;
}

export async function openStartSessionModal(onStarted) {
  let tournaments = [];
  let defaultMode = 'Ranked Solo';
  try {
    const [tList, cfg] = await Promise.all([invoke('tournaments:list'), invoke('settings:get')]);
    tournaments = tList || [];
    defaultMode = cfg?.settings?.defaultGameMode || defaultMode;
  } catch { }

  const nowLabel = new Date().toLocaleDateString(undefined, { month: 'short', day: 'numeric' });
  const nowTime = new Date().toLocaleTimeString(undefined, { hour: '2-digit', minute: '2-digit' });

  openModal({
    title: 'Start New Session',
    bodyHtml: `
      <div class="notice-bar">
        ${icon('shield', 16)}
        <span>NEXUS watches your Fortnite Demos folder read-only and copies each finished replay as <strong>Game 1, Game 2, …</strong> Originals are never modified or deleted.</span>
      </div>
      <div class="field">
        <label class="field-label" for="ss-name">Session Name</label>
        <input class="input" id="ss-name" value="Grind · ${esc(nowLabel)} ${esc(nowTime)}" placeholder="e.g. Solo Cash Cup Open" />
      </div>
      <div class="form-grid-2">
        <div class="field">
          <label class="field-label" for="ss-mode">Mode</label>
          <select class="select" id="ss-mode">
            ${['Ranked Solo', 'Ranked Duo', 'Tournament Solo', 'Tournament Duo', 'Tournament Trio', 'Reload', 'Scrims', 'Creative / 1v1']
              .map((m) => `<option ${defaultMode === m ? 'selected' : ''}>${m}</option>`).join('')}
          </select>
        </div>
        <div class="field">
          <label class="field-label" for="ss-tourney">Link Tournament (optional)</label>
          <select class="select" id="ss-tourney">
            <option value="">None</option>
            ${tournaments.map((t) => `<option value="${esc(t.id)}">${esc(t.name)}</option>`).join('')}
          </select>
        </div>
      </div>
      <div class="field">
        <label class="field-label" for="ss-notes">Notes (optional)</label>
        <textarea class="textarea" id="ss-notes" placeholder="Warmup routine, drop spot focus, duo partner…"></textarea>
      </div>
    `,
    footerHtml: `
      <button class="btn btn-ghost" type="button" id="ss-cancel">Cancel</button>
      <button class="btn btn-primary" type="button" id="ss-start">${icon('play', 14)}<span>Start Watching &amp; Archiving</span></button>
    `,
    onMount: (el, close) => {
      el.querySelector('#ss-cancel').addEventListener('click', close);
      el.querySelector('#ss-start').addEventListener('click', async () => {
        const name = el.querySelector('#ss-name').value.trim();
        const mode = el.querySelector('#ss-mode').value;
        const tournamentId = el.querySelector('#ss-tourney').value || null;
        const notes = el.querySelector('#ss-notes').value.trim();
        try {
          const s = await invoke('sessions:start', { name, mode, tournamentId, notes });
          appState.activeSession = s;
          close();
          toast(`Session "${s.name}" started. Watching for new replays.`, 'ok');
          await refreshShellStatus();
          if (typeof onStarted === 'function') onStarted(s);
          else if (appState.route === 'dashboard' || appState.route === 'sessions') navigate(appState.route);
        } catch (err) {
          toast(err.message, 'error');
        }
      });
      setTimeout(() => el.querySelector('#ss-name')?.focus(), 40);
    }
  });
}

export async function stopActiveSessionWithFeedback() {
  try {
    const stopped = await invoke('sessions:stop');
    appState.activeSession = null;
    if (stopped) {
      toast(`Stopped "${stopped.name}" (${stopped.matchCount} game(s) archived).`, 'ok');
    }
    await refreshShellStatus();
    if (appState.route === 'dashboard' || appState.route === 'sessions') navigate(appState.route);
  } catch (err) {
    toast(err.message, 'error');
  }
}

function openCommandPalette() {
  const actions = [
    ...getVisibleNavItems().map((p) => ({ label: `Go to ${p.label}`, hint: 'Navigate', icon: p.icon, run: () => navigate(p.id) })),
    {
      label: appState.activeSession ? 'Stop Active Session' : 'Start New Session',
      hint: 'Session',
      icon: appState.activeSession ? 'stop' : 'play',
      run: () => appState.activeSession ? stopActiveSessionWithFeedback() : openStartSessionModal()
    },
    { label: 'Customize Appearance', hint: 'Personalize', icon: 'palette', run: () => navigate('customization') },
    ...(appState.clipsEnabled ? [{
      label: 'Rescan Clips', hint: 'Clips', icon: 'refresh',
      run: async () => {
        await invoke('clips:scan');
        toast('Clips refreshed.', 'ok');
        await refreshShellStatus();
        if (appState.route === 'clips' || appState.route === 'dashboard') navigate(appState.route);
      }
    }] : [])
  ];

  openModal({
    title: 'Command Palette',
    bodyHtml: `
      <input class="cmd-input" id="cmd-search" placeholder="Type a view or action…" autocomplete="off" />
      <div class="cmd-list" id="cmd-list"></div>
    `,
    onMount: (el, close) => {
      const input = el.querySelector('#cmd-search');
      const list = el.querySelector('#cmd-list');
      const render = (q) => {
        const needle = (q || '').trim().toLowerCase();
        const filtered = actions.filter((a) => !needle || a.label.toLowerCase().includes(needle) || a.hint.toLowerCase().includes(needle));
        list.innerHTML = filtered.length === 0
          ? `<div style="padding:18px;text-align:center;color:var(--text-muted)">No matching commands</div>`
          : filtered.map((a, idx) => `
            <button class="cmd-item" type="button" data-idx="${idx}">
              <span class="cmd-item-left">${icon(a.icon, 15)}<span>${esc(a.label)}</span></span>
              <span class="badge">${esc(a.hint)}</span>
            </button>
          `).join('');
        list.querySelectorAll('.cmd-item').forEach((btn) => {
          btn.addEventListener('click', () => {
            const act = filtered[Number(btn.dataset.idx)];
            close();
            if (act) act.run();
          });
        });
      };
      render('');
      input.addEventListener('input', () => render(input.value));
      setTimeout(() => input.focus(), 30);
    }
  });
}

async function init() {
  try {
    const [history, cust, profile] = await Promise.all([
      invoke('system:history'),
      invoke('customization:get'),
      invoke('profile:get')
    ]);
    appState.sysHistory = Array.isArray(history) ? history : [];
    appState.latestSys = appState.sysHistory[appState.sysHistory.length - 1] || null;
    appState.customization = sanitizeCustomization(cust);
    appState.profile = profile;
  } catch { }

  applyCustomization(appState.customization);
  buildSidebar();
  updateTelemetryChrome(appState.latestSys);

  window.addEventListener('keydown', (e) => {
    if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k') {
      e.preventDefault();
      openCommandPalette();
    } else if (e.key === 'Escape') {
      closeModal();
    }
  });

  on('system:snapshot', (snap) => {
    appState.latestSys = snap;
    appState.sysHistory.push(snap);
    if (appState.sysHistory.length > 120) appState.sysHistory.shift();
    updateTelemetryChrome(snap);
  });

  on('replay:archived', (match) => {
    toast(`Archived ${match.label} (${match.originalFileName})`, 'ok');
    refreshShellStatus();
  });

  on('watcher:status', () => refreshShellStatus());

  setInterval(() => {
    if (appState.activeSession) updateSessionChrome();
  }, 1000);

  await refreshShellStatus();
  navigate('dashboard');
}

init();
