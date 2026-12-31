// First-run guided tour. Shows around the interface and explains each area.
// Forced the first time (no skip), and can be restarted from Settings / command palette.
import { icon } from './icons.js';
import { esc } from './ui.js';

const STEPS = [
  {
    target: null,
    title: 'Welcome to NEXUS',
    text: 'This quick tour shows you around. NEXUS tracks your games, archives sessions and compares performance — mostly automatic, so you do not have to do anything manually.'
  },
  {
    target: '#sidebar-nav',
    title: 'Everything in one sidebar',
    text: 'Dashboard is your overview. Auto Tracking runs your games. Sessions archives replays. Compare shows progress. Tournaments, Matches & Stats, Customization, System Monitor and Data & Repair are one click away.'
  },
  {
    target: '.nav-item[data-nav="tracker"]',
    title: 'Auto Tracking works on its own',
    text: 'Turn on a game once. NEXUS detects it, records each finished match and ends the session by itself — also while the window is closed in the tray or during a game. Missing values stay N/A; nothing is invented.'
  },
  {
    target: '.nav-item[data-nav="sessions"]',
    title: 'Sessions & sharing',
    text: 'Session replays are copied read-only as Game 1, 2… and never changed. Open a session and use Share Image to save or copy a whole-session PNG. Only whole sessions and comparisons can be shared as images.'
  },
  {
    target: '.nav-item[data-nav="compare"]',
    title: 'Compare',
    text: 'Compare two sessions side by side (the main view), two matches, or two time ranges. See K/D, K/D/A, kills, deaths, assists, damage, score, win rate, placement, totals, match lists, trend lines and map or agent breakdown per game. Share Image exports the comparison as PNG.'
  },
  {
    target: '#cmd-palette-trigger',
    title: 'Search and jump fast',
    text: 'Press Ctrl+K to search views, actions, sessions, matches and tournaments. Press ? for all keyboard shortcuts, L to toggle light/dark theme, Alt+1…9 to jump between views.'
  },
  {
    target: '.nav-item[data-nav="customization"]',
    title: 'Make it yours',
    text: 'Pick the Daylight light theme or a dark preset, add a wallpaper from the gallery or your own image, and control each animation effect separately. Animations pause automatically when NEXUS is not focused.'
  },
  {
    target: '.nav-item[data-nav="settings"]',
    title: 'Settings & this tour',
    text: 'Settings holds your paths, tray behavior, updates and this tour. Choose "Take the Tour" there any time you want to see this again. That is it — happy tracking!'
  }
];

export function isTourOpen() {
  return Boolean(document.getElementById('tour-layer'));
}

export function startTour({ force = false, onDone = null } = {}) {
  document.getElementById('tour-layer')?.remove();
  const steps = STEPS.slice();
  let index = 0;

  const layer = document.createElement('div');
  layer.id = 'tour-layer';
  layer.className = 'tour-layer';
  layer.innerHTML = `
    <div class="tour-shade" id="tour-shade"></div>
    <div class="tour-spot" id="tour-spot" hidden></div>
    <div class="tour-card" id="tour-card" role="dialog" aria-modal="true" aria-label="NEXUS tour"></div>
  `;
  document.body.appendChild(layer);

  const spot = layer.querySelector('#tour-spot');
  const card = layer.querySelector('#tour-card');
  let finished = false;

  const finish = () => {
    if (finished) return;
    finished = true;
    layer.remove();
    window.removeEventListener('resize', position);
    document.removeEventListener('keydown', onKey, true);
    if (typeof onDone === 'function') onDone();
  };

  const usableStep = (step) => {
    if (!step.target) return true;
    const el = document.querySelector(step.target);
    if (!el) return false;
    const r = el.getBoundingClientRect();
    return r.width > 0 && r.height > 0;
  };

  const nextIndex = (from, dir) => {
    let i = from + dir;
    while (i >= 0 && i < steps.length) {
      if (usableStep(steps[i])) return i;
      i += dir;
    }
    return -1;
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
      spot.style.left = `${Math.max(2, rect.left - pad)}px`;
      spot.style.top = `${Math.max(2, rect.top - pad)}px`;
      spot.style.width = `${Math.min(window.innerWidth - 4, rect.width + pad * 2)}px`;
      spot.style.height = `${Math.min(window.innerHeight - 4, rect.height + pad * 2)}px`;
    } else {
      spot.hidden = true;
    }
    // Place the card next to the target, staying inside the window.
    const cw = 360;
    const ch = card.offsetHeight || 220;
    const vw = window.innerWidth, vh = window.innerHeight;
    let left = (vw - cw) / 2, top = (vh - ch) / 2;
    if (rect) {
      const isSidebar = rect.left < 260 && rect.width < 300;
      if (isSidebar) {
        left = rect.right + 20;
        top = Math.min(vh - ch - 16, Math.max(16, rect.top - 24));
      } else if (rect.top > vh * 0.55) {
        left = Math.min(vw - cw - 16, Math.max(16, rect.left + rect.width / 2 - cw / 2));
        top = rect.top - ch - 16;
      } else {
        left = Math.min(vw - cw - 16, Math.max(16, rect.left + rect.width / 2 - cw / 2));
        top = Math.min(vh - ch - 16, rect.bottom + 16);
      }
    }
    card.style.left = `${Math.max(12, left)}px`;
    card.style.top = `${Math.max(12, top)}px`;
  };

  const draw = () => {
    const step = steps[index];
    const last = nextIndex(index, 1) === -1;
    const first = nextIndex(index, -1) === -1;
    card.innerHTML = `
      <div class="tour-step">Step ${index + 1} of ${steps.length}</div>
      <div class="tour-title">${esc(step.title)}</div>
      <div class="tour-text">${esc(step.text)}</div>
      <div class="tour-actions">
        <div class="tour-dots">${steps.map((_, i) => `<span class="tour-dot ${i === index ? 'active' : ''}"></span>`).join('')}</div>
        <div class="row" style="gap:8px">
          ${first && !force ? `<button class="btn btn-sm btn-ghost" id="tour-skip" type="button">Skip</button>` : ''}
          ${!first ? `<button class="btn btn-sm" id="tour-prev" type="button">Back</button>` : ''}
          ${last
            ? `<button class="btn btn-sm btn-primary" id="tour-next" type="button">${icon('check', 13)}<span>Finish</span></button>`
            : `<button class="btn btn-sm btn-primary" id="tour-next" type="button"><span>Next</span></button>`}
        </div>
      </div>
    `;
    card.querySelector('#tour-skip')?.addEventListener('click', finish);
    card.querySelector('#tour-prev')?.addEventListener('click', () => {
      const i = nextIndex(index, -1);
      if (i >= 0) { index = i; draw(); }
    });
    card.querySelector('#tour-next')?.addEventListener('click', () => {
      const i = nextIndex(index, 1);
      if (i === -1) finish(); else { index = i; draw(); }
    });
    position();
  };

  const onKey = (e) => {
    if (e.key === 'Escape') {
      e.preventDefault();
      e.stopPropagation();
      if (!force) finish();
    } else if (e.key === 'ArrowRight' || e.key === 'Enter') {
      if (document.activeElement && document.activeElement.tagName === 'BUTTON') return;
      e.preventDefault();
      e.stopPropagation();
      const i = nextIndex(index, 1);
      if (i === -1) finish(); else { index = i; draw(); }
    } else if (e.key === 'ArrowLeft') {
      e.preventDefault();
      e.stopPropagation();
      const i = nextIndex(index, -1);
      if (i >= 0) { index = i; draw(); }
    } else if (e.key === 'Tab') {
      e.preventDefault();
    }
  };

  document.addEventListener('keydown', onKey, true);
  window.addEventListener('resize', position);
  // Skip steps whose targets are hidden (for example a hidden sidebar entry).
  while (index < steps.length - 1 && !usableStep(steps[index])) index++;
  draw();
}
