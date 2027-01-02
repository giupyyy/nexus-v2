// First-run guided tour. Shows around the interface and explains each area.
// Forced the first time (no skip), and can be restarted from Settings / command palette.
import { icon } from './icons.js';
import { esc } from './ui.js';

const STEPS = [
  {
    target: null,
    icon: 'sparkles',
    title: 'Welcome to NEXUS',
    text: 'NEXUS tracks your games, archives your sessions and shows your progress — mostly automatic. This short tour takes about 30 seconds.'
  },
  {
    target: '.nav-item[data-nav="dashboard"]',
    icon: 'dashboard',
    title: 'Dashboard',
    text: 'Your overview: the live session, Your Games, Career with records, streaks and achievements, recent matches, clips and system telemetry. Every card links to its full view.'
  },
  {
    target: '.nav-item[data-nav="tracker"]',
    icon: 'radar',
    title: 'Auto Tracking',
    text: 'Switch on a game once. NEXUS detects it, records every finished match and ends the session by itself — also while NEXUS runs in the tray. History & stats shows the results per game.'
  },
  {
    target: '.nav-item[data-nav="sessions"]',
    icon: 'sessions',
    title: 'Sessions',
    text: 'Each session stores your replays as read-only copies named after the session (Game 01, Game 02…). Open a session to share it as a PNG, import existing replays, edit match stats, or organize old replay file names.'
  },
  {
    target: '.nav-item[data-nav="compare"]',
    icon: 'compare',
    title: 'Compare',
    text: 'Put two sessions or two matches side by side. See K/D, kills, damage, score, win rate and placement — and save the comparison as an image.'
  },
  {
    target: '.nav-item[data-nav="matches"]',
    icon: 'matches',
    title: 'Matches & Stats',
    text: 'Your replay archive with manual stats, charts, search, sorting and CSV export. Encrypted replays can be completed here by hand.'
  },
  {
    target: '.nav-item[data-nav="tournaments"]',
    icon: 'trophy',
    title: 'Tournaments',
    text: 'Create an event and store sessions from any game in it. Pick a scoring preset or set your own rules; tracked matches and archived replays both count for points.'
  },
  {
    target: '.nav-item[data-nav="clips"]',
    icon: 'clips',
    title: 'Clips',
    text: 'A read-only library of your clip folders. Clips are auto-linked to matching teammates in your sessions and play in the built-in player.'
  },
  {
    target: '.nav-item[data-nav="customization"]',
    icon: 'palette',
    title: 'Customization',
    text: 'Choose a dark preset or the Daylight theme, pick a wallpaper from the gallery or your own image, and control each animation effect separately.'
  },
  {
    target: '.nav-item[data-nav="settings"]',
    icon: 'settings',
    title: 'Settings & Data',
    text: 'Settings holds your paths, tray behaviour, backups, updates and this tour. Data & Repair (just above) gives you undo, restore, database repair and the crash log.'
  },
  {
    target: '#cmd-palette-trigger',
    icon: 'search',
    title: 'Find anything fast',
    text: 'Press Ctrl+K to search views, actions, sessions, tournaments, tracked matches and clips. Press ? for all shortcuts: L toggles the theme, Alt+1…9 jumps to the first nine views.'
  },
  {
    target: null,
    icon: 'check',
    title: 'You are ready',
    text: 'Open Settings any time to replay this tour, choose a clips folder, or check for updates. Updates install by themselves and NEXUS reopens when done.'
  }
];

export function isTourOpen() {
  return Boolean(document.getElementById('tour-layer'));
}

export function startTour({ force = false, onDone = null } = {}) {
  document.getElementById('tour-layer')?.remove();

  const layer = document.createElement('div');
  layer.id = 'tour-layer';
  layer.className = 'tour-layer';
  layer.innerHTML = `
    <div class="tour-shade" id="tour-shade"></div>
    <div class="tour-spot" id="tour-spot" hidden></div>
    <div class="tour-card" id="tour-card" role="dialog" aria-modal="true" aria-label="NEXUS tour" tabindex="-1"></div>
  `;
  document.body.appendChild(layer);

  const shade = layer.querySelector('#tour-shade');
  const spot = layer.querySelector('#tour-spot');
  const card = layer.querySelector('#tour-card');

  const usable = (step) => {
    if (!step.target) return true;
    const el = document.querySelector(step.target);
    if (!el) return false;
    const r = el.getBoundingClientRect();
    return r.width > 0 && r.height > 0;
  };

  // Count only steps that can be shown, so "Step X of N" is always accurate.
  const steps = STEPS.filter(usable);
  let index = 0;
  let finished = false;

  const finish = () => {
    if (finished) return;
    finished = true;
    layer.remove();
    window.removeEventListener('resize', position);
    document.removeEventListener('keydown', onKey, true);
    if (typeof onDone === 'function') onDone();
  };

  const position = () => {
    const step = steps[index];
    const el = step.target ? document.querySelector(step.target) : null;
    let rect = null;
    if (el) {
      const r = el.getBoundingClientRect();
      if (r.width > 0 && r.height > 0) rect = r;
    }
    if (rect) {
      const pad = 6;
      spot.hidden = false;
      shade.hidden = true;
      spot.style.left = `${Math.max(2, rect.left - pad)}px`;
      spot.style.top = `${Math.max(2, rect.top - pad)}px`;
      spot.style.width = `${Math.min(window.innerWidth - 4, rect.width + pad * 2)}px`;
      spot.style.height = `${Math.min(window.innerHeight - 4, rect.height + pad * 2)}px`;
    } else {
      spot.hidden = true;
      shade.hidden = false;
    }
    const cw = Math.min(380, window.innerWidth - 24);
    const ch = card.offsetHeight || 230;
    const vw = window.innerWidth, vh = window.innerHeight;
    let left = (vw - cw) / 2, top = (vh - ch) / 2;
    if (rect) {
      const inSidebar = rect.left < 260 && rect.width < 300;
      if (inSidebar) {
        left = rect.right + 18;
        top = Math.min(vh - ch - 16, Math.max(16, rect.top + rect.height / 2 - ch / 2));
      } else if (rect.right + cw + 28 < vw && rect.width < vw * 0.45) {
        left = rect.right + 18;
        top = Math.min(vh - ch - 16, Math.max(16, rect.top - 12));
      } else {
        left = Math.min(vw - cw - 16, Math.max(16, rect.left + rect.width / 2 - cw / 2));
        top = rect.bottom + 16 + ch <= vh - 12
          ? rect.bottom + 16
          : Math.max(16, rect.top - ch - 16);
      }
    }
    card.style.left = `${Math.max(12, Math.min(vw - cw - 12, left))}px`;
    card.style.top = `${Math.max(12, Math.min(vh - ch - 12, top))}px`;
  };

  const draw = () => {
    const step = steps[index];
    const last = index >= steps.length - 1;
    const first = index === 0;
    card.innerHTML = `
      <div class="tour-head">
        <div class="tour-icon">${icon(step.icon || 'sparkles', 18)}</div>
        <div class="tour-title">${esc(step.title)}</div>
        <div class="tour-step">${index + 1} / ${steps.length}</div>
      </div>
      <div class="tour-text" aria-live="polite">${esc(step.text)}</div>
      <div class="tour-actions">
        <div class="tour-dots">${steps.map((_, i) => `<span class="tour-dot ${i === index ? 'active' : ''}"></span>`).join('')}</div>
        <div class="row" style="gap:8px">
          ${first && !force ? `<button class="btn btn-sm btn-ghost" id="tour-skip" type="button">Skip</button>` : ''}
          ${!first ? `<button class="btn btn-sm" id="tour-prev" type="button">Back</button>` : ''}
          ${last
            ? `<button class="btn btn-sm btn-primary" id="tour-next" type="button">${icon('check', 13)}<span>Start using NEXUS</span></button>`
            : `<button class="btn btn-sm btn-primary" id="tour-next" type="button"><span>Next</span>${icon('arrowRight', 13)}</button>`}
        </div>
      </div>
    `;
    card.querySelector('#tour-skip')?.addEventListener('click', finish);
    card.querySelector('#tour-prev')?.addEventListener('click', () => {
      if (index > 0) { index--; draw(); }
    });
    card.querySelector('#tour-next')?.addEventListener('click', () => {
      if (last) finish(); else { index++; draw(); }
    });
    position();
    // Focus the primary button so Enter/Space work without a mouse.
    try { card.querySelector('#tour-next')?.focus({ preventScroll: true }); } catch { }
  };

  const onKey = (e) => {
    if (e.key === 'Escape') {
      e.preventDefault();
      e.stopPropagation();
      if (!force) finish();
      return;
    }
    if (e.key === 'Tab') {
      e.preventDefault();
      e.stopPropagation();
      const buttons = Array.from(card.querySelectorAll('button:not([disabled])'));
      if (!buttons.length) { card.focus(); return; }
      const idx = buttons.indexOf(document.activeElement);
      const next = e.shiftKey ? (idx <= 0 ? buttons.length - 1 : idx - 1) : (idx + 1) % buttons.length;
      buttons[next]?.focus();
      return;
    }
    if (e.key === 'ArrowRight' || e.key === 'Enter') {
      if (document.activeElement && document.activeElement.tagName === 'BUTTON') return;
      e.preventDefault();
      e.stopPropagation();
      if (index >= steps.length - 1) finish(); else { index++; draw(); }
    } else if (e.key === 'ArrowLeft') {
      e.preventDefault();
      e.stopPropagation();
      if (index > 0) { index--; draw(); }
    }
  };

  document.addEventListener('keydown', onKey, true);
  window.addEventListener('resize', position);

  // Make sure the first highlighted item is on screen before the tour starts.
  if (steps[0]?.target) {
    try { document.querySelector(steps[0].target)?.scrollIntoView({ block: 'nearest', inline: 'nearest' }); } catch { }
  }
  draw();
}
