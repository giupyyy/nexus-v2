import { invoke, on } from './bridge.js';
import { icon } from './icons.js';
import { esc, toast, openModal, closeModal, isModalLocked, fmtElapsed } from './ui.js';
import { applyCustomization, sanitizeCustomization, DEFAULT_CUSTOMIZATION, PRESETS } from './customization.js';
import { startTour, isTourOpen } from './tour.js';
import { renderDashboard } from './views/dashboard.js';
import { renderTracker } from './views/tracker.js';
import { renderSessions } from './views/sessions.js';
import { renderCompare } from './views/compare.js';
import { renderTournaments } from './views/tournaments.js';
import { renderMatches, openEditMatchModal } from './views/matches.js';
import { renderClips, openClipPlayerModal } from './views/clips.js';
import { renderSearch } from './views/search.js';
import { renderInsights } from './views/insights.js';
import { renderReplays } from './views/replays.js';
import { renderMonitor } from './views/monitor.js';
import { renderCustomization } from './views/customization.js';
import { renderSettings } from './views/settings.js';
import { renderData } from './views/data.js';
import { renderInfo } from './views/info.js';
import { checkUpdatesOnStartup, showUpdateModal } from './update.js';
import { showSessionRecap } from './session-recap.js';
import { openQuickNoteModal } from './session-notes.js';

export const NAV_ITEMS = [
  { id: 'dashboard', label: 'Dashboard', icon: 'dashboard', subtitle: 'Your overview, live session and system status' },
  { id: 'tracker', label: 'Auto Tracking', icon: 'radar', subtitle: 'Automatic game detection, sessions and per-game stats' },
  { id: 'sessions', label: 'Sessions', icon: 'sessions', subtitle: 'Sessions grouped by game with replays and tracked matches' },
  { id: 'compare', label: 'Compare', icon: 'compare', subtitle: 'Compare two sessions or two matches for one game' },
  { id: 'tournaments', label: 'Tournaments', icon: 'trophy', subtitle: 'Configurable scoring and event tracking' },
  { id: 'matches', label: 'Matches & Stats', icon: 'matches', subtitle: 'Replay archive, manual stats and charts' },
  { id: 'clips', label: 'Clips', icon: 'clips', subtitle: 'Read-only clip library' },
  { id: 'replays', label: 'Replay Copies', icon: 'folder', subtitle: 'Replay copies under Nexus Replays, with one folder per game and session' },
  { id: 'search', label: 'Search', icon: 'search', subtitle: 'Find sessions, matches, tracked matches, clips, tournaments and notes' },
  { id: 'insights', label: 'Insights', icon: 'trendUp', subtitle: 'Weekly and monthly report compared with the previous period' },
  { id: 'monitor', label: 'System Monitor', icon: 'monitor', subtitle: 'Real-time Windows hardware telemetry' },
  { id: 'customization', label: 'Customization', icon: 'palette', subtitle: 'Themes, colors, layout and widget studio' },
  { id: 'data', label: 'Data & Repair', icon: 'shield', subtitle: 'Backups, import/export, undo delete, repair and crash log' },
  { id: 'settings', label: 'Settings', icon: 'settings', subtitle: 'Profile, paths, clips, backups and preferences', locked: true },
  { id: 'info', label: 'Info', icon: 'info', subtitle: 'About NEXUS and its creator' }
];

const PAGE_MAP = Object.fromEntries(NAV_ITEMS.map((p) => [p.id, p]));

// Page groups keep the sidebar short. Related views share tabs on their parent page.
export const NAV_GROUPS = [
  { id: 'sessions', items: ['sessions', 'matches', 'tracker', 'compare', 'tournaments'] },
  { id: 'insights', items: ['insights', 'search'] },
  { id: 'settings', items: ['settings', 'customization', 'data', 'info'] }
];

export const SIDEBAR_NAV_ITEMS = [
  { id: 'dashboard', label: 'Dashboard', icon: 'dashboard' },
  { id: 'sessions', label: 'Sessions', icon: 'sessions' },
  { id: 'clips', label: 'Clips', icon: 'clips' },
  { id: 'replays', label: 'Replay Copies', icon: 'folder' },
  { id: 'insights', label: 'Insights', icon: 'trendUp' },
  { id: 'monitor', label: 'System Monitor', icon: 'monitor' },
  { id: 'settings', label: 'Settings', icon: 'settings' }
];

function groupForPage(pageId) {
  return NAV_GROUPS.find((g) => g.items.includes(pageId)) || null;
}

function sidebarIdFor(pageId) {
  const group = groupForPage(pageId);
  return group ? group.id : pageId;
}

function renderPageTabs(activeId) {
  const host = document.getElementById('page-tabs');
  if (!host) return;
  const group = groupForPage(activeId);
  if (!group) {
    host.classList.add('hidden');
    host.innerHTML = '';
    return;
  }
  host.classList.remove('hidden');
  host.innerHTML = `<div class="page-tabs-inner">${group.items.map((id) => {
    const item = PAGE_MAP[id];
    if (!item) return '';
    return `<button class="page-tab${id === activeId ? ' active' : ''}" type="button" role="tab" aria-selected="${id === activeId}" data-tab-route="${id}">${icon(item.icon, 14)}<span>${esc(item.label)}</span></button>`;
  }).join('')}</div>`;
  host.querySelectorAll('.page-tab').forEach((btn) => {
    btn.addEventListener('click', () => navigate(btn.dataset.tabRoute));
  });
}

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
let saveSeq = 0;
let navSeq = 0;
let lastSessionChrome = null;
let lastGuardSignature = '';
const shellNoteCtx = { appState, refreshShellStatus, navigate };

export function isNavVisible() {
  return true;
}

export function getVisibleNavItems() {
  // Short fixed sidebar. Secondary views sit in page tabs on grouped pages.
  return [...SIDEBAR_NAV_ITEMS];
}

async function emitCustomizationStatus(text, state = 'ok') {
  document.dispatchEvent(new CustomEvent('nexus:customization-status', { detail: { text, state } }));
}

const applyShellCustomization = (c, options = {}) => {
  applyCustomization(c);
  document.body.classList.toggle('fx-unfocused', Boolean(c.pauseWhenUnfocused !== false && !document.hasFocus()));
  syncThemeButton();
  if (appState.route === 'dashboard' && !options.skipDashboardRefresh) {
    navigate('dashboard');
  }
  if (typeof options.onApplied === 'function') options.onApplied(c);
};

// The host reads the saved image path when the WebView asks for /bg. Track the last
// path the host has persisted so an image URL is only requested after it is saved.
let imageReadyPath = '';
let lastConfirmedCustomization = null;

export async function saveCustomization(next, options = {}) {
  const candidate = sanitizeCustomization(next);
  const needsImageSave = candidate.backgroundImagePath !== imageReadyPath;
  appState.customization = candidate;

  if (needsImageSave) {
    // Save the new image path first. Only then change the background URL, so /bg returns
    // the newly chosen picture (never the previous one or a 404 under the new URL).
    clearTimeout(saveTimer);
    const seq = ++saveSeq;
    await emitCustomizationStatus('Saving…', 'saving');
    try {
      const saved = await invoke('customization:save', candidate);
      if (seq !== saveSeq) return;
      const clean = sanitizeCustomization(saved);
      imageReadyPath = clean.backgroundImagePath;
      lastConfirmedCustomization = clean;
      appState.customization = clean;
      applyShellCustomization(clean, options);
      await emitCustomizationStatus('Saved automatically', 'ok');
      if (typeof options.onSaved === 'function') options.onSaved(clean);
    } catch (err) {
      if (seq !== saveSeq) return;
      const fallback = lastConfirmedCustomization || candidate;
      appState.customization = fallback;
      applyShellCustomization(fallback, options);
      await emitCustomizationStatus(`Save failed: ${err.message}`, 'error');
    }
    return;
  }

  applyShellCustomization(candidate, options);

  clearTimeout(saveTimer);
  const seq = ++saveSeq;
  await emitCustomizationStatus('Saving…', 'saving');
  saveTimer = setTimeout(async () => {
    try {
      const payload = appState.customization;
      const saved = await invoke('customization:save', payload);
      // Ignore an older save response when a newer change was made while it was in flight.
      if (seq !== saveSeq) return;
      const clean = sanitizeCustomization(saved);
      imageReadyPath = clean.backgroundImagePath;
      lastConfirmedCustomization = clean;
      appState.customization = clean;
      applyCustomization(clean);
      syncThemeButton();
      await emitCustomizationStatus('Saved automatically', 'ok');
      if (typeof options.onSaved === 'function') options.onSaved(clean);
    } catch (err) {
      if (seq !== saveSeq) return;
      await emitCustomizationStatus(`Save failed: ${err.message}`, 'error');
    }
  }, 350);
}

// Re-read the saved look and profile from the host, for example after restoring a backup.
export async function refreshAppearanceFromHost() {
  try {
    const [cust, profile] = await Promise.all([invoke('customization:get'), invoke('profile:get')]);
    const clean = sanitizeCustomization(cust);
    imageReadyPath = clean.backgroundImagePath;
    lastConfirmedCustomization = clean;
    appState.customization = clean;
    if (profile) appState.profile = profile;
    applyShellCustomization(clean, { skipDashboardRefresh: true });
  } catch { /* keep the current look if the host cannot be read */ }
}

export function navigate(route, options = {}) {
  const page = PAGE_MAP[route] || PAGE_MAP.dashboard;
  appState.route = page.id;

  document.getElementById('page-title').textContent = page.label;
  document.getElementById('page-subtitle').textContent = page.subtitle;

  const sidebarId = sidebarIdFor(page.id);
  document.querySelectorAll('.nav-item').forEach((btn) => {
    btn.classList.toggle('active', btn.dataset.nav === sidebarId);
  });
  renderPageTabs(page.id);

  if (typeof appState.cleanupFn === 'function') {
    try { appState.cleanupFn(); } catch { }
    appState.cleanupFn = null;
  }

  // A fresh root element for every navigation. A slow view from an earlier click can
  // only write into its old, detached root and never replace the current page.
  const oldRoot = document.getElementById('view-root');
  const root = oldRoot ? oldRoot.cloneNode(false) : document.createElement('div');
  root.id = 'view-root';
  if (oldRoot) oldRoot.replaceWith(root);
  else document.body.appendChild(root);
  root.innerHTML = '';
  root.classList.remove('view-enter');
  void root.offsetWidth;
  root.classList.add('view-enter');
  root.scrollTop = 0;
  const navId = ++navSeq;

  const ctx = {
    navigate,
    appState,
    refreshShellStatus,
    saveCustomization,
    reloadCustomization: refreshAppearanceFromHost,
    stopActiveSession: stopActiveSessionWithFeedback,
    openStartSessionModal,
    openEditMatchModal: (match, tournaments, onSaved) => openEditMatchModal(match, tournaments, async () => {
      await refreshShellStatus();
      if (onSaved) onSaved();
    }),
    openClipPlayerModal,
    openQuickNoteModal: () => openQuickNoteModal(ctx),
    startTour: () => startTourWithDone({ force: false }),
    openShortcuts: openShortcutsModal,
    toggleLightTheme
  };

  const rendererMap = {
    dashboard: renderDashboard,
    tracker: renderTracker,
    sessions: renderSessions,
    compare: renderCompare,
    tournaments: renderTournaments,
    matches: renderMatches,
    clips: renderClips,
    replays: renderReplays,
    search: renderSearch,
    insights: renderInsights,
    monitor: renderMonitor,
    customization: renderCustomization,
    settings: renderSettings,
    data: renderData,
    info: renderInfo
  };

  const fn = rendererMap[page.id] || renderDashboard;
  Promise.resolve(fn(root, ctx, options)).then((cleanup) => {
    if (navId === navSeq && typeof cleanup === 'function') {
      try {
        if (typeof appState.cleanupFn === 'function') appState.cleanupFn();
      } catch { }
      appState.cleanupFn = cleanup;
    }
  }).catch((err) => {
    if (navId === navSeq) root.innerHTML = `<div class="notice-bar warn">${icon('info', 16)}<span>Failed to load view: ${esc(err.message)}</span></div>`;
  });
}

function syncThemeButton() {
  const themeBtn = document.getElementById('topbar-theme-btn');
  if (!themeBtn) return;
  const light = document.documentElement.dataset.themeLight === '1';
  themeBtn.title = light ? 'Switch to dark theme (L)' : 'Switch to light theme (L)';
  themeBtn.setAttribute('aria-label', themeBtn.title);
  themeBtn.onclick = toggleLightTheme;
}

export function buildSidebar() {
  const nav = document.getElementById('sidebar-nav');
  nav.innerHTML = getVisibleNavItems().map((item) => `
    <button class="nav-item${item.id === 'monitor' || item.id === 'settings' ? ' nav-separated' : ''}" type="button" data-nav="${item.id}" title="${esc(item.label)}">
      ${icon(item.icon, 16)}
      <span>${esc(item.label)}</span>
      ${item.id === 'sessions' ? '<span class="nav-badge hidden" id="nav-badge-session"></span>' : ''}
      ${item.id === 'clips' ? '<span class="nav-badge hidden" id="nav-badge-clips"></span>' : ''}
    </button>
  `).join('');

  nav.querySelectorAll('.nav-item').forEach((btn) => {
    btn.classList.toggle('active', btn.dataset.nav === appState.route);
    btn.addEventListener('click', () => navigate(btn.dataset.nav));
  });

  document.getElementById('cmd-trigger-label').innerHTML = `${icon('search', 13)}<span>Quick jump…</span>`;
  document.getElementById('cmd-palette-trigger').onclick = openCommandPalette;
  syncThemeButton();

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
  const noteBtn = document.getElementById('topbar-note-btn');
  if (noteBtn) noteBtn.onclick = () => openQuickNoteModal(shellNoteCtx);
}

export async function refreshShellStatus() {
  try {
    const dash = await invoke('dashboard:get');
    appState.clipsEnabled = Boolean(dash.clipsEnabled);
    appState.activeSession = dash.activeSession || null;
    appState.dashboardCounts = { matches: dash.totalMatches ?? 0, clips: dash.totalClips ?? 0 };
    updateSessionChrome();
    updateNavBadges(dash);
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
  const btn = document.getElementById('topbar-session-btn');
  if (!btn) return;
  const active = Boolean(appState.activeSession);
  const noteBtn = document.getElementById('topbar-note-btn');
  if (noteBtn) noteBtn.classList.toggle('hidden', !active);
  // Only rewrite the button when its state changes, so keyboard focus is never lost.
  if (btn.dataset.sessionState === String(active)) return;
  btn.dataset.sessionState = String(active);

  if (active) {
    btn.className = 'btn btn-danger btn-sm';
    btn.innerHTML = `${icon('stop', 13)}<span>Stop Session</span>`;
  } else {
    btn.className = 'btn btn-primary btn-sm';
    btn.innerHTML = `${icon('play', 13)}<span>Start Session</span>`;
  }
}

function updateTelemetryChrome(snap) {
  if (!snap) return;
  const cpuEl = document.getElementById('tb-cpu');
  const ramEl = document.getElementById('tb-ram');
  const nexusEl = document.getElementById('tb-nexus');
  if (cpuEl) cpuEl.textContent = snap.cpuPercent !== null && snap.cpuPercent !== undefined ? `${Math.round(snap.cpuPercent)}%` : 'N/A';
  if (ramEl) ramEl.textContent = `${Math.round(snap.ramPercent)}%`;
  if (nexusEl) {
    const bytes = Number(snap.nexusTotalBytes || 0);
    nexusEl.textContent = bytes > 0 ? `${Math.round(bytes / 1048576)} MB` : 'N/A';
  }
}

function markTourDone() {
  invoke('settings:completeTour').then((res) => {
    if (res?.settings) appState.settings = res.settings;
  }).catch(() => { });
}

function startTourWithDone({ force = false } = {}) {
  // Close any open modal so the tour is visible.
  closeModal();
  startTour({ force, onDone: markTourDone });
}

function toggleLightTheme() {
  const c = appState.customization;
  const isLight = document.documentElement.dataset.themeLight === '1';
  const darkKeys = ['obsidian', 'arctic', 'crimson', 'violet', 'emerald', 'amber'];
  let next;
  if (isLight) {
    // Restore the exact dark look that was active before switching to light.
    let saved = null;
    try { saved = JSON.parse(localStorage.getItem('nexus.darkThemeSnapshot') || 'null'); } catch { saved = null; }
    if (saved && typeof saved === 'object' && saved.backgroundColor && saved.accentColor) {
      next = {
        ...c,
        preset: saved.preset || 'obsidian', accentColor: saved.accentColor, accent2Color: saved.accent2Color || c.accent2Color,
        backgroundColor: saved.backgroundColor, cardColor: saved.cardColor || c.cardColor,
        cornerRadius: saved.cornerRadius ?? c.cornerRadius, density: saved.density || c.density,
        transparency: saved.transparency ?? c.transparency, backgroundPattern: saved.backgroundPattern || 'aurora',
        fontPairing: saved.fontPairing || 'modern', glow: Boolean(saved.glow),
        adaptiveBackground: saved.adaptiveBackground !== false
      };
    } else {
      let last = 'obsidian';
      try { last = localStorage.getItem('nexus.lastDarkPreset') || 'obsidian'; } catch { }
      if (!darkKeys.includes(last) || !PRESETS[last]) last = 'obsidian';
      const p = PRESETS[last];
      next = {
        ...c, preset: last, accentColor: p.accent, accent2Color: p.accent2 || c.accent2Color,
        backgroundColor: p.background, cardColor: p.card, cornerRadius: p.radius, density: p.density,
        transparency: p.transparency, backgroundPattern: p.pattern || 'aurora', fontPairing: p.font || 'modern', glow: Boolean(p.glow)
      };
    }
  } else {
    try {
      localStorage.setItem('nexus.darkThemeSnapshot', JSON.stringify(c));
      localStorage.setItem('nexus.lastDarkPreset', darkKeys.includes(c.preset) ? c.preset : 'obsidian');
    } catch { }
    const p = PRESETS.daylight;
    next = {
      ...c, preset: 'daylight', accentColor: p.accent, accent2Color: p.accent2, backgroundColor: p.background,
      cardColor: p.card, cornerRadius: p.radius, density: p.density, transparency: p.transparency,
      backgroundPattern: p.pattern || 'none', fontPairing: p.font || 'modern', glow: false, adaptiveBackground: false
    };
  }
  saveCustomization(next);
  toast(isLight ? 'Dark theme on.' : 'Light theme on.', 'ok');
}

export async function openStartSessionModal(onStarted, opts = {}) {
  const GAME_CHOICES = [
    ['', 'Any game'],
    ['valorant', 'Valorant'],
    ['cs2', 'Counter-Strike 2'],
    ['lol', 'League of Legends'],
    ['dota2', 'Dota 2'],
    ['pubg', 'PUBG: Battlegrounds'],
    ['rocketleague', 'Rocket League'],
    ['fortnite', 'Fortnite']
  ];
  const MODE_CHOICES = ['Standard', 'Ranked', 'Competitive', 'Casual', 'Scrims', 'Tournament', 'Training', 'Custom'];
  const presetTournamentId = opts?.tournamentId || '';
  let tournaments = [];
  let defaultMode = 'Standard';
  try {
    const [tList, cfg] = await Promise.all([invoke('tournaments:list'), invoke('settings:get')]);
    tournaments = tList || [];
    defaultMode = cfg?.settings?.defaultGameMode || defaultMode;
  } catch { }
  const modes = MODE_CHOICES.includes(defaultMode) ? MODE_CHOICES : [defaultMode, ...MODE_CHOICES];

  const nowLabel = new Date().toLocaleDateString(undefined, { month: 'short', day: 'numeric' });
  const nowTime = new Date().toLocaleTimeString(undefined, { hour: '2-digit', minute: '2-digit' });

  openModal({
    title: 'Start New Session',
    bodyHtml: `
      <div class="notice-bar">
        ${icon('shield', 16)}
        <span>Pick a game, or <strong>Any game</strong>. While this session is open, NEXUS records matches from enabled games into it. Finished .replay files in your replay folder (optional) are copied as <strong>Game 1, Game 2, …</strong> Originals are never changed.</span>
      </div>
      <div class="field">
        <label class="field-label" for="ss-name">Session Name</label>
        <input class="input" id="ss-name" value="Session · ${esc(nowLabel)} ${esc(nowTime)}" placeholder="e.g. Ranked grind, scrim block, tournament day" />
      </div>
      <div class="form-grid-2">
        <div class="field">
          <label class="field-label" for="ss-game">Game</label>
          <select class="select" id="ss-game">
            ${GAME_CHOICES.map(([id, name]) => `<option value="${id}" ${(!presetTournamentId && id === '') ? 'selected' : (presetTournamentId && id === '') ? 'selected' : ''}>${esc(name)}</option>`).join('')}
          </select>
        </div>
        <div class="field">
          <label class="field-label" for="ss-mode">Mode</label>
          <select class="select" id="ss-mode">
            ${modes.map((m) => `<option ${defaultMode === m ? 'selected' : ''}>${esc(m)}</option>`).join('')}
          </select>
        </div>
      </div>
      <div class="field">
        <label class="field-label" for="ss-tourney">Link Tournament (optional)</label>
        <select class="select" id="ss-tourney">
          <option value="">None</option>
          ${tournaments.map((t) => `<option value="${esc(t.id)}" ${t.id === presetTournamentId ? 'selected' : ''}>${esc(t.name)}</option>`).join('')}
        </select>
      </div>
      <div class="field">
        <label class="field-label" for="ss-notes">Notes (optional)</label>
        <textarea class="textarea" id="ss-notes" placeholder="Goals, duo partner, scrim block…"></textarea>
      </div>
    `,
    footerHtml: `
      <button class="btn btn-ghost" type="button" id="ss-cancel">Cancel</button>
      <button class="btn btn-primary" type="button" id="ss-start">${icon('play', 14)}<span>Start Session</span></button>
    `,
    onMount: (el, close) => {
      el.querySelector('#ss-cancel').addEventListener('click', close);
      el.querySelector('#ss-start').addEventListener('click', async () => {
        const name = el.querySelector('#ss-name').value.trim();
        const mode = el.querySelector('#ss-mode').value;
        const game = el.querySelector('#ss-game').value;
        const tournamentId = el.querySelector('#ss-tourney').value || null;
        const notes = el.querySelector('#ss-notes').value.trim();
        try {
          const s = await invoke('sessions:start', { name, mode, tournamentId, notes, game });
          appState.activeSession = s;
          close();
          toast(`Session "${s.name}" started.`, 'ok');
          await refreshShellStatus();
          if (typeof onStarted === 'function') onStarted(s);
          else if (appState.route === 'dashboard' || appState.route === 'sessions' || appState.route === 'tracker') navigate(appState.route);
        } catch (err) {
          toast(err.message, 'error');
        }
      });
      setTimeout(() => el.querySelector('#ss-name')?.focus(), 40);
    }
  });
}

async function completeStopActiveSession() {
  try {
    const stopped = await invoke('sessions:stop');
    appState.activeSession = null;
    if (stopped) {
      const renamed = Number(stopped.renamedReplayCount) || 0;
      toast(`Stopped "${stopped.name}" (${stopped.matchCount} match(es)).${renamed > 0 ? ` ${renamed} replay file${renamed === 1 ? '' : 's'} renamed.` : ''}`, 'ok');
    }
    await refreshShellStatus();
    if (appState.route === 'dashboard' || appState.route === 'sessions' || appState.route === 'tracker') navigate(appState.route);
    if (stopped?.id) setTimeout(() => { showSessionRecap(stopped.id); }, 100);
  } catch (err) {
    toast(err.message, 'error');
  }
}

export async function stopActiveSessionWithFeedback() {
  if (!appState.activeSession) return;
  let confirmStop = true;
  try {
    const cfg = await invoke('settings:get');
    confirmStop = cfg?.settings?.confirmStopSession !== false;
  } catch { }

  if (!confirmStop) {
    await completeStopActiveSession();
    return;
  }

  openModal({
    title: 'Stop Active Session?',
    bodyHtml: `<p style="color:var(--text-secondary)">NEXUS will stop recording for this session. Tracked matches and archived copies stay in your library, and original files are untouched.</p>`,
    footerHtml: `<button class="btn btn-ghost" id="stop-keep" type="button">Keep Running</button><button class="btn btn-danger" id="stop-confirm" type="button">${icon('stop', 14)}<span>Stop Session</span></button>`,
    onMount: (el, close) => {
      el.querySelector('#stop-keep').addEventListener('click', close);
      el.querySelector('#stop-confirm').addEventListener('click', async () => {
        close();
        await completeStopActiveSession();
      });
    }
  });
}

function isTypingTarget(target) {
  if (!target) return false;
  const tag = target.tagName;
  return tag === 'INPUT' || tag === 'TEXTAREA' || tag === 'SELECT' || target.isContentEditable;
}

function openShortcutsModal() {
  const rows = [
    ['Ctrl + K', 'Open the command palette'],
    ['Alt + 1…9', 'Jump to a sidebar section'],
    ['N', 'Start or stop a session'],
    ['B', 'Add a timed note during a session'],
    ['L', 'Toggle light / dark theme'],
    ['/', 'Focus the search box on Matches or Clips'],
    ['?', 'Show this shortcut list'],
    ['Esc', 'Close a modal or the palette']
  ];
  openModal({
    title: 'Keyboard Shortcuts',
    bodyHtml: `
      <div class="stack-8">
        ${rows.map(([keys, desc]) => `
          <div class="inline-list-row">
            <span style="font-size:12.5px;color:var(--text-secondary)">${esc(desc)}</span>
            <kbd>${esc(keys)}</kbd>
          </div>
        `).join('')}
      </div>
      <div class="notice-bar">${icon('shield', 16)}<span>Shortcuts are ignored while you type in a text field.</span></div>
    `
  });
}

async function loadPaletteData() {
  try {
    const [matches, sessions, tournaments, trackedStats, clips] = await Promise.all([
      invoke('matches:list'),
      invoke('sessions:list'),
      invoke('tournaments:list'),
      invoke('tracking:stats', {}).catch(() => ({ recent: [] })),
      invoke('clips:list').catch(() => [])
    ]);
    return {
      matches: matches || [],
      sessions: sessions || [],
      tournaments: tournaments || [],
      tracked: Array.isArray(trackedStats?.recent) ? trackedStats.recent : [],
      clips: clips || []
    };
  } catch {
    return { matches: [], sessions: [], tournaments: [], tracked: [], clips: [] };
  }
}

const PALETTE_GAME_NAMES = {
  fortnite: 'Fortnite', valorant: 'Valorant', cs2: 'Counter-Strike 2', lol: 'League of Legends',
  dota2: 'Dota 2', pubg: 'PUBG: Battlegrounds', rocketleague: 'Rocket League'
};

function openCommandPalette() {
  const actions = [
    ...NAV_ITEMS.map((p) => ({ label: `Go to ${p.label}`, hint: 'Navigate', icon: p.icon, run: () => navigate(p.id) })),
    {
      label: 'Add Session Note', hint: 'Session', icon: 'info',
      run: () => openQuickNoteModal(shellNoteCtx)
    },
    {
      label: appState.activeSession ? 'Stop Active Session' : 'Start New Session',
      hint: 'Session',
      icon: appState.activeSession ? 'stop' : 'play',
      run: () => appState.activeSession ? stopActiveSessionWithFeedback() : openStartSessionModal()
    },
    { label: 'Toggle Light / Dark Theme', hint: 'Appearance', icon: 'palette', run: toggleLightTheme },
    {
      label: 'Check for Updates', hint: 'Updates', icon: 'refresh',
      run: async () => {
        try {
          const r = await invoke('update:check');
          if (r?.hasUpdate) showUpdateModal(r);
          else if (r?.ok) toast(r.message || 'You are up to date.', 'ok');
          else toast(r?.message || 'Update check failed.', 'warn');
        } catch (err) {
          toast(err.message || 'Update check failed.', 'error');
        }
      }
    },
    {
      label: 'Back Up Now', hint: 'Data', icon: 'download',
      run: async () => {
        try {
          const r = await invoke('data:createBackup');
          toast(r?.message || 'Backup created.', 'ok');
          if (appState.route === 'data') navigate('data');
        } catch (err) {
          toast(err.message || 'Could not create a backup.', 'error');
        }
      }
    },
    {
      label: 'Organize Replay Files', hint: 'Sessions', icon: 'folder',
      run: async () => {
        try {
          const r = await invoke('sessions:organizeArchive');
          toast(r?.message || 'Replay folders organized.', 'ok');
          await refreshShellStatus();
          if (appState.route === 'sessions') navigate('sessions');
        } catch (err) {
          toast(err.message || 'Could not organize replay files.', 'error');
        }
      }
    },
    {
      label: 'Open Backups Folder', hint: 'Data', icon: 'folder',
      run: async () => {
        try { await invoke('data:openFolder', { which: 'backups' }); }
        catch (err) { toast(err.message || 'Could not open the backups folder.', 'error'); }
      }
    },
    {
      label: 'Check Archive Health', hint: 'Data', icon: 'shield',
      run: async () => {
        try {
          const h = await invoke('archive:health');
          navigate('data');
          toast(h?.ok ? 'Archive health: everything is healthy.' : `Archive health: ${h?.issues?.length || 0} item(s) need attention.`, h?.ok ? 'ok' : 'warn');
        } catch (err) {
          toast(err.message || 'Could not check the archive.', 'error');
        }
      }
    },
    { label: 'Take the Tour', hint: 'Help', icon: 'sparkles', run: () => startTourWithDone({ force: false }) },
    { label: 'Keyboard Shortcuts', hint: 'Help', icon: 'keyboard', run: openShortcutsModal },
    ...(appState.clipsEnabled ? [{
      label: 'Rescan Clips', hint: 'Clips', icon: 'refresh',
      run: async () => {
        try {
          await invoke('clips:scan');
          toast('Clips refreshed.', 'ok');
          await refreshShellStatus();
          if (appState.route === 'clips' || appState.route === 'dashboard') navigate(appState.route);
        } catch (err) {
          toast(err.message || 'Could not scan clips.', 'error');
        }
      }
    }] : [])
  ];

  openModal({
    title: 'Command Palette',
    bodyHtml: `
      <input class="cmd-input" id="cmd-search" placeholder="Search views, actions, matches, sessions…" autocomplete="off" spellcheck="false" />
      <div class="cmd-list" id="cmd-list"></div>
      <div class="cmd-foot"><span><kbd>↑</kbd> <kbd>↓</kbd> move</span><span><kbd>Enter</kbd> open</span><span><kbd>Esc</kbd> close</span></div>
    `,
    onMount: (el, close) => {
      const input = el.querySelector('#cmd-search');
      const list = el.querySelector('#cmd-list');
      let results = [];
      let selected = 0;
      let data = { matches: [], sessions: [], tournaments: [], tracked: [], clips: [] };
      let dataLoaded = false;

      const matchesNeedle = (text, needle) => String(text || '').toLowerCase().includes(needle);

      const runItem = (item) => {
        close();
        if (item) item.run();
      };

      const draw = (q) => {
        const needle = (q || '').trim().toLowerCase();
        const items = actions.filter((a) => !needle || matchesNeedle(a.label, needle) || matchesNeedle(a.hint, needle));
        if (needle.length >= 2 && dataLoaded) {
          const hits = [];
          for (const m of data.matches) {
            if (matchesNeedle(`${m.label} ${m.sessionName || ''} ${m.dropSpot || ''} ${m.tags || ''} ${m.originalFileName || ''}`, needle)) {
              hits.push({
                label: `${m.label}${m.sessionName ? ` · ${m.sessionName}` : ''}${m.placement ? ` · #${m.placement}` : ''}`,
                hint: 'Match', icon: 'matches',
                run: () => navigate('matches', { search: (q || '').trim() })
              });
              if (hits.filter((h) => h.hint === 'Match').length >= 5) break;
            }
          }
          for (const s of data.sessions) {
            if (matchesNeedle(`${s.name} ${s.mode || ''} ${s.notes || ''}`, needle)) {
              hits.push({
                label: s.name, hint: 'Session', icon: 'sessions',
                run: () => navigate('sessions', { selectedId: s.id })
              });
              if (hits.filter((h) => h.hint === 'Session').length >= 4) break;
            }
          }
          for (const t of data.tournaments) {
            if (matchesNeedle(`${t.name} ${t.format || ''} ${t.region || ''}`, needle)) {
              hits.push({
                label: t.name, hint: 'Tournament', icon: 'trophy',
                run: () => navigate('tournaments', { selectedId: t.id })
              });
              if (hits.filter((h) => h.hint === 'Tournament').length >= 4) break;
            }
          }
          for (const m of data.tracked) {
            const gname = PALETTE_GAME_NAMES[m.game] || m.game || 'Game';
            const result = m.win === true ? 'Win' : m.win === false ? 'Loss' : m.placement ? `#${m.placement}` : '';
            const hay = `${gname} ${m.map || ''} ${m.agent || ''} ${m.mode || ''} ${m.label || ''} ${m.notes || ''} ${result}`;
            if (matchesNeedle(hay, needle)) {
              const bits = [m.map, m.agent, m.mode].filter(Boolean).join(' · ') || 'Match';
              hits.push({
                label: `${gname} · ${bits}${m.kills !== null && m.kills !== undefined ? ` · ${m.kills}K` : ''}${result ? ` · ${result}` : ''}`,
                hint: 'Tracked', icon: 'radar',
                run: () => navigate('tracker', { pane: 'stats', game: m.game, matchId: m.id })
              });
              if (hits.filter((h) => h.hint === 'Tracked').length >= 5) break;
            }
          }
          for (const c of data.clips) {
            const hay = `${c.fileName} ${c.folderGroup || ''} ${c.tags || ''} ${c.notes || ''} ${c.matchLabel || ''}`;
            if (matchesNeedle(hay, needle)) {
              hits.push({
                label: c.fileName, hint: 'Clip', icon: 'clips',
                run: () => navigate('clips', { search: (q || '').trim() })
              });
              if (hits.filter((h) => h.hint === 'Clip').length >= 4) break;
            }
          }
          items.push(...hits);
        }

        results = items;
        if (selected >= results.length) selected = 0;
        list.innerHTML = results.length === 0
          ? `<div style="padding:18px;text-align:center;color:var(--text-muted)">No matching commands or records</div>`
          : results.map((a, idx) => `
            <button class="cmd-item ${idx === selected ? 'selected' : ''}" type="button" data-idx="${idx}">
              <span class="cmd-item-left">${icon(a.icon, 15)}<span>${esc(a.label)}</span></span>
              <span class="badge">${esc(a.hint)}</span>
            </button>
          `).join('');
        list.querySelectorAll('.cmd-item').forEach((btn) => {
          btn.addEventListener('mousemove', () => {
            const idx = Number(btn.dataset.idx);
            if (idx !== selected) { selected = idx; highlight(); }
          });
          btn.addEventListener('click', () => runItem(results[Number(btn.dataset.idx)]));
        });
      };

      const highlight = () => {
        list.querySelectorAll('.cmd-item').forEach((btn, idx) => {
          btn.classList.toggle('selected', idx === selected);
          if (idx === selected) btn.scrollIntoView({ block: 'nearest' });
        });
      };

      draw('');
      loadPaletteData().then((d) => {
        data = d;
        dataLoaded = true;
        if (input.value.trim().length >= 2) draw(input.value);
      });

      input.addEventListener('input', () => { selected = 0; draw(input.value); });
      input.addEventListener('keydown', (e) => {
        if (e.key === 'ArrowDown') {
          e.preventDefault();
          if (results.length) { selected = (selected + 1) % results.length; highlight(); }
        } else if (e.key === 'ArrowUp') {
          e.preventDefault();
          if (results.length) { selected = (selected - 1 + results.length) % results.length; highlight(); }
        } else if (e.key === 'Enter') {
          e.preventDefault();
          runItem(results[selected]);
        }
      });
      setTimeout(() => input.focus(), 30);
    }
  });
}

function initWindowChrome() {
  const minBtn = document.getElementById('win-min');
  const maxBtn = document.getElementById('win-max');
  const closeBtn = document.getElementById('win-close');
  minBtn?.addEventListener('click', () => invoke('window:minimize').catch(() => { }));
  maxBtn?.addEventListener('click', () => invoke('window:maximize').catch(() => { }));
  closeBtn?.addEventListener('click', () => invoke('window:close').catch(() => { }));

  let windowMaximized = false;
  const paintMax = (isMax) => {
    windowMaximized = Boolean(isMax);
    if (!maxBtn) return;
    maxBtn.innerHTML = icon(isMax ? 'winRestore' : 'winMax', 14);
    maxBtn.title = isMax ? 'Restore' : 'Maximize';
    maxBtn.setAttribute('aria-label', isMax ? 'Restore' : 'Maximize');
  };
  invoke('window:isMaximized').then(paintMax).catch(() => { });
  on('window:state', (st) => paintMax(Boolean(st?.isMaximized)));

  // Edge resize: the WebView content owns every pixel, so the edges are detected here
  // and the native resize loop (snapping and minimum size included) is started from JS.
  const edgeAt = (e) => {
    if (windowMaximized) return '';
    const w = window.innerWidth, h = window.innerHeight;
    const x = e.clientX, y = e.clientY;
    const t = 6;
    const left = x <= t, right = x >= w - t, top = y <= t, bottom = y >= h - t;
    if (top && left) return 'nw';
    if (top && right) return 'ne';
    if (bottom && left) return 'sw';
    if (bottom && right) return 'se';
    if (left) return 'w';
    if (right) return 'e';
    if (top) return 'n';
    if (bottom) return 's';
    return '';
  };
  const paintEdge = (edge) => {
    if (edge) document.body.dataset.resizeEdge = edge;
    else delete document.body.dataset.resizeEdge;
  };
  document.addEventListener('mousemove', (e) => {
    if (document.body.classList.contains('fx-paused')) return;
    paintEdge(edgeAt(e));
  });
  document.addEventListener('mouseleave', () => paintEdge(''));
  window.addEventListener('blur', () => paintEdge(''));
  window.addEventListener('mousedown', (e) => {
    if (e.button !== 0) return;
    const edge = edgeAt(e);
    if (!edge) return;
    e.preventDefault();
    e.stopPropagation();
    paintEdge('');
    invoke('window:resize', { edge }).catch(() => { });
  }, true);

  // Frameless window: drag from any empty header/brand area; double-click maximizes.
  const isDragTarget = (target) => {
    if (!(target instanceof Element)) return false;
    if (target.closest('button, a, input, select, textarea, label, [data-no-drag]')) return false;
    return Boolean(target.closest('.drag-region, .topbar, .sidebar-brand'));
  };
  document.addEventListener('mousedown', (e) => {
    if (e.button !== 0 || !isDragTarget(e.target)) return;
    e.preventDefault();
    invoke('window:drag').catch(() => { });
  });
  document.addEventListener('dblclick', (e) => {
    if (!isDragTarget(e.target)) return;
    invoke('window:maximize').catch(() => { });
  });
}

async function runArchiveGuardCheck() {
  try {
    const r = await invoke('archive:guardCheck');
    if (!r?.shouldAlert) return;
    const sig = (r.newIssues || []).map((i) => `${i.kind}|${i.matchId || ''}|${i.path || ''}`).join('\n');
    if (sig && sig === lastGuardSignature) return;
    lastGuardSignature = sig;
    toast(r.summary || 'Some archived replay files were moved or are missing.', 'warn', {
      label: 'Open Archive Health',
      durationMs: 15000,
      onClick: () => navigate('data', { focus: 'archive-health-card' })
    });
  } catch { }
}

async function init() {
  let initialSettings = null;
  try {
    const [history, cust, profile, bundle] = await Promise.all([
      invoke('system:history'),
      invoke('customization:get'),
      invoke('profile:get'),
      invoke('settings:get').catch(() => null)
    ]);
    appState.sysHistory = Array.isArray(history) ? history : [];
    appState.latestSys = appState.sysHistory[appState.sysHistory.length - 1] || null;
    appState.customization = sanitizeCustomization(cust);
    imageReadyPath = appState.customization.backgroundImagePath;
    lastConfirmedCustomization = appState.customization;
    appState.profile = profile;
    initialSettings = bundle?.settings || null;
    appState.settings = initialSettings;
  } catch { }

  applyCustomization(appState.customization);
  buildSidebar();
  initWindowChrome();
  updateTelemetryChrome(appState.latestSys);

  // Pause animations while the window is not focused.
  const syncFocusAnimations = () => {
    const pause = appState.customization.pauseWhenUnfocused !== false;
    document.body.classList.toggle('fx-unfocused', Boolean(pause && !document.hasFocus()));
  };
  window.addEventListener('blur', syncFocusAnimations);
  window.addEventListener('focus', syncFocusAnimations);
  document.addEventListener('visibilitychange', syncFocusAnimations);
  syncFocusAnimations();

  window.addEventListener('keydown', (e) => {
    const typing = isTypingTarget(e.target);
    if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k') {
      e.preventDefault();
      const anyModalOpen = !document.getElementById('modal-backdrop')?.classList.contains('hidden');
      if (!isModalLocked() && !isTourOpen() && !anyModalOpen) openCommandPalette();
      return;
    }
    if (e.key === 'Escape') {
      if (!isTourOpen()) closeModal();
      return;
    }
    if (typing || e.ctrlKey || e.metaKey || e.altKey) return;
    const modalOpen = !document.getElementById('modal-backdrop')?.classList.contains('hidden');
    if (modalOpen) return;

    if (isTourOpen()) return;

    if (e.key === '?') {
      e.preventDefault();
      openShortcutsModal();
    } else if (e.key.toLowerCase() === 'l') {
      e.preventDefault();
      toggleLightTheme();
    } else if (e.key.toLowerCase() === 'n') {
      e.preventDefault();
      if (appState.activeSession) stopActiveSessionWithFeedback();
      else openStartSessionModal();
    } else if (e.key.toLowerCase() === 'b') {
      e.preventDefault();
      if (appState.activeSession) openQuickNoteModal(shellNoteCtx);
      else toast('Start a session first to add a note.', 'warn');
    } else if (e.key === '/') {
      const searchEl = document.querySelector('#view-root #m-search, #view-root #cl-search');
      if (searchEl) {
        e.preventDefault();
        searchEl.focus();
        if (typeof searchEl.select === 'function') searchEl.select();
      }
    }
  });

  window.addEventListener('keydown', (e) => {
    if (!e.altKey || e.ctrlKey || e.metaKey) return;
    if (isTourOpen()) return;
    if (!document.getElementById('modal-backdrop')?.classList.contains('hidden')) return;
    const digit = Number(e.key);
    if (!Number.isInteger(digit) || digit < 1 || digit > 9) return;
    const page = getVisibleNavItems()[digit - 1];
    if (page) {
      e.preventDefault();
      navigate(page.id);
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

  on('tracking:match', (match) => {
    const name = (match?.game || 'game').charAt(0).toUpperCase() + (match?.game || 'game').slice(1);
    toast(`Match saved · ${name}`, 'ok');
    refreshShellStatus();
  });

  setInterval(() => {
    if (appState.activeSession) updateSessionChrome();
  }, 1000);

  await refreshShellStatus();
  navigate('dashboard');
  setTimeout(() => { runArchiveGuardCheck(); }, 9000);
  setInterval(() => { runArchiveGuardCheck(); }, 5 * 60 * 1000);

  // First-run tour: forced once until it is finished. Redo it any time from Settings.
  const tourWillStart = Boolean(initialSettings && initialSettings.tourCompleted === false);
  if (tourWillStart) {
    setTimeout(() => {
      if (!isTourOpen()) startTourWithDone({ force: true });
    }, 650);
  }

  // Update window: check GitHub as soon as the interface opens. On first run the
  // update window waits until the tour is finished (see update.js).
  setTimeout(() => { checkUpdatesOnStartup(); }, tourWillStart ? 1300 : 600);
}

init();
