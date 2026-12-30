// Live customization engine: presets, color math, readability guards, CSS variable application.

export const PRESETS = {
  obsidian: {
    name: 'Obsidian Volt', desc: 'Tactical dark · acid volt',
    accent: '#C8F135', background: '#090B0E', card: '#12171F',
    radius: 11, density: 'comfortable', transparency: 0
  },
  arctic: {
    name: 'Arctic Frost', desc: 'Deep navy · ice blue',
    accent: '#38BDF8', background: '#0A1220', card: '#132136',
    radius: 12, density: 'comfortable', transparency: 6
  },
  crimson: {
    name: 'Crimson Ops', desc: 'Charcoal · tactical red',
    accent: '#FB7185', background: '#110A0D', card: '#1E1318',
    radius: 10, density: 'comfortable', transparency: 4
  },
  violet: {
    name: 'Nightfall', desc: 'Indigo · ultraviolet',
    accent: '#A78BFA', background: '#0C0A16', card: '#191426',
    radius: 14, density: 'comfortable', transparency: 8
  },
  emerald: {
    name: 'Emerald Core', desc: 'Forest black · mint',
    accent: '#34D399', background: '#07120F', card: '#10241C',
    radius: 10, density: 'comfortable', transparency: 4
  },
  daylight: {
    name: 'Daylight Pro', desc: 'Clean light · cobalt',
    accent: '#2563EB', background: '#E8EDF5', card: '#FFFFFF',
    radius: 12, density: 'comfortable', transparency: 0
  }
};

export const DEFAULT_CUSTOMIZATION = {
  preset: 'obsidian',
  accentColor: '#C8F135',
  backgroundColor: '#090B0E',
  cardColor: '#12171F',
  fontScale: 1,
  density: 'comfortable',
  cornerRadius: 11,
  transparency: 0,
  animations: true,
  backgroundImagePath: '',
  backgroundImageUrl: '',
  backgroundDim: 55,
  backgroundBlur: 0,
  sidebarCollapsed: false,
  sidebarOrder: ['dashboard', 'sessions', 'tournaments', 'matches', 'customization', 'monitor', 'clips', 'info', 'settings'],
  hiddenNav: [],
  dashboardWidgets: [
    { id: 'hero', visible: true, span: 2, order: 0 },
    { id: 'telemetry', visible: true, span: 1, order: 1 },
    { id: 'tournaments', visible: true, span: 1, order: 2 },
    { id: 'recentMatches', visible: true, span: 2, order: 3 },
    { id: 'recentSessions', visible: true, span: 1, order: 4 },
    { id: 'recentClips', visible: true, span: 1, order: 5 }
  ]
};

export const WIDGET_META = {
  hero: { label: 'Session Command Hero', desc: 'Active session, watcher & quick controls', icon: 'play' },
  telemetry: { label: 'Live Telemetry', desc: 'CPU, RAM, network & GPU sparklines', icon: 'monitor' },
  tournaments: { label: 'Tournament Snapshot', desc: 'Active event points, elims & games', icon: 'trophy' },
  recentMatches: { label: 'Recent Matches', desc: 'Latest archived games & quick stat edit', icon: 'matches' },
  recentSessions: { label: 'Recent Sessions', desc: 'Session history with game counts', icon: 'sessions' },
  recentClips: { label: 'Recent Clips', desc: 'Opt-in Rewind clip cards', icon: 'clips' }
};

export function hexToRgb(hex) {
  const clean = /^#[0-9a-fA-F]{6}$/.test(hex || '') ? hex : '#12171F';
  return {
    r: parseInt(clean.slice(1, 3), 16),
    g: parseInt(clean.slice(3, 5), 16),
    b: parseInt(clean.slice(5, 7), 16)
  };
}

export function rgbToHex(r, g, b) {
  const c = (v) => Math.max(0, Math.min(255, Math.round(v))).toString(16).padStart(2, '0');
  return `#${c(r)}${c(g)}${c(b)}`.toUpperCase();
}

export function rgba(hex, alpha) {
  const { r, g, b } = hexToRgb(hex);
  return `rgba(${r}, ${g}, ${b}, ${alpha})`;
}

export function mix(hexA, hexB, t) {
  const a = hexToRgb(hexA);
  const b = hexToRgb(hexB);
  return rgbToHex(a.r + (b.r - a.r) * t, a.g + (b.g - a.g) * t, a.b + (b.b - a.b) * t);
}

export function luminance(hex) {
  const { r, g, b } = hexToRgb(hex);
  const lin = (v) => {
    const s = v / 255;
    return s <= 0.03928 ? s / 12.92 : Math.pow((s + 0.055) / 1.055, 2.4);
  };
  return 0.2126 * lin(r) + 0.7152 * lin(g) + 0.0722 * lin(b);
}

function contrastRatio(a, b) {
  const l1 = luminance(a);
  const l2 = luminance(b);
  return (Math.max(l1, l2) + 0.05) / (Math.min(l1, l2) + 0.05);
}

function ensureAccentContrast(accent, backdrop, lightTheme) {
  let c = accent;
  const target = lightTheme ? '#FFFFFF' : '#000000';
  for (let i = 0; i < 20 && contrastRatio(c, backdrop) < 4.2; i++) {
    c = mix(c, target, 0.08);
  }
  return c;
}

export function sanitizeCustomization(input = {}) {
  const d = DEFAULT_CUSTOMIZATION;
  const knownIds = new Set(d.sidebarOrder);
  const clamp = (v, lo, hi, fallback) => {
    const n = Number(v);
    return Number.isFinite(n) ? Math.max(lo, Math.min(hi, n)) : fallback;
  };
  const hex = (v, fb) => (/^#[0-9a-fA-F]{6}$/.test(v || '') ? v.toUpperCase() : fb);

  const order = [];
  for (const id of Array.isArray(input.sidebarOrder) ? input.sidebarOrder : d.sidebarOrder) {
    if (knownIds.has(id) && !order.includes(id)) order.push(id);
  }
  for (const id of d.sidebarOrder) if (!order.includes(id)) order.push(id);

  const hidden = (Array.isArray(input.hiddenNav) ? input.hiddenNav : [])
    .filter((id) => knownIds.has(id) && id !== 'settings');

  const incomingWidgets = new Map(
    (Array.isArray(input.dashboardWidgets) ? input.dashboardWidgets : [])
      .filter((w) => w && WIDGET_META[w.id])
      .map((w) => [w.id, w])
  );
  const widgets = d.dashboardWidgets.map((def, idx) => {
    const w = incomingWidgets.get(def.id) || {};
    return {
      id: def.id,
      visible: typeof w.visible === 'boolean' ? w.visible : true,
      span: clamp(w.span, 1, 2, def.span),
      order: clamp(w.order, 0, 99, idx)
    };
  }).sort((a, b) => a.order - b.order);

  const bgPath = input.backgroundImagePath || '';
  const bgUrl = bgPath ? 'https://nexus-media.local/bg' : '';
  const hasImage = Boolean(bgUrl);
  const dim = clamp(input.backgroundDim, 0, 90, d.backgroundDim);

  return {
    preset: Object.keys(PRESETS).includes(input.preset) || input.preset === 'custom' ? input.preset : 'obsidian',
    accentColor: hex(input.accentColor, d.accentColor),
    backgroundColor: hex(input.backgroundColor, d.backgroundColor),
    cardColor: hex(input.cardColor, d.cardColor),
    fontScale: clamp(input.fontScale, 0.85, 1.30, 1),
    density: ['compact', 'comfortable', 'spacious'].includes(input.density) ? input.density : 'comfortable',
    cornerRadius: clamp(input.cornerRadius, 0, 22, 11),
    transparency: clamp(input.transparency, 0, 35, 0),
    animations: input.animations !== false,
    backgroundImagePath: bgPath,
    backgroundImageUrl: bgUrl,
    backgroundDim: hasImage ? Math.max(25, dim) : dim,
    backgroundBlur: clamp(input.backgroundBlur, 0, 24, 0),
    sidebarCollapsed: Boolean(input.sidebarCollapsed),
    sidebarOrder: order,
    hiddenNav: [...new Set(hidden)],
    dashboardWidgets: widgets
  };
}

export function cssVar(name, fallback) {
  return getComputedStyle(document.documentElement).getPropertyValue(name).trim() || fallback;
}

export function accentColor() { return cssVar('--accent', '#C8F135'); }
export function accent2Color() { return cssVar('--accent-2', '#22D3EE'); }

export function applyCustomization(raw) {
  const c = sanitizeCustomization(raw);
  const root = document.documentElement;
  const body = document.body;
  const hasImage = Boolean(c.backgroundImageUrl);

  // Effective surface color used to judge readability.
  const cardAlpha = 1 - c.transparency / 100;
  const baseSurface = hasImage
    ? mix('#000000', c.cardColor, 1 - c.backgroundDim / 100)
    : mix(c.backgroundColor, c.cardColor, 1 - c.transparency / 100);
  const lightTheme = luminance(baseSurface) > 0.38;
  const accent = ensureAccentContrast(c.accentColor, baseSurface, lightTheme);
  const accent2 = ensureAccentContrast(PRESETS.arctic.accent, baseSurface, lightTheme);
  const accentText = luminance(accent) > 0.36 ? '#090B0E' : '#FFFFFF';
  const accentHover = mix(accent, lightTheme ? '#000000' : '#FFFFFF', 0.14);

  const r = c.cornerRadius;
  const densityPad = c.density === 'compact' ? 12 : c.density === 'spacious' ? 22 : 16;
  const densityGap = c.density === 'compact' ? 10 : c.density === 'spacious' ? 22 : 16;
  const navPad = c.density === 'compact' ? 6 : c.density === 'spacious' ? 11 : 8.5;

  root.style.setProperty('--accent', accent);
  root.style.setProperty('--accent-contrast', accentText);
  root.style.setProperty('--accent-hover', accentHover);
  root.style.setProperty('--hero-bg', `linear-gradient(155deg, ${mix(c.cardColor, c.backgroundColor, 0.30)}, ${c.backgroundColor})`);
  root.style.setProperty('--accent-dim', rgba(accent, lightTheme ? 0.11 : 0.13));
  root.style.setProperty('--accent-border', rgba(accent, lightTheme ? 0.30 : 0.34));
  root.style.setProperty('--accent-2', accent2);
  root.style.setProperty('--accent-cyan-dim', rgba(accent2, 0.12));
  root.style.setProperty('--accent-cyan-border', rgba(accent2, 0.30));

  root.style.setProperty('--bg-base', c.backgroundColor);
  root.style.setProperty('--bg-elevated', rgba(mix(c.backgroundColor, c.cardColor, 0.35), hasImage ? 0.82 : 0.96));
  root.style.setProperty('--bg-surface', rgba(c.cardColor, cardAlpha));
  root.style.setProperty('--bg-surface-2', rgba(mix(c.cardColor, lightTheme ? '#000000' : '#FFFFFF', 0.06), cardAlpha));
  root.style.setProperty('--bg-hover', rgba(mix(c.cardColor, lightTheme ? '#000000' : '#FFFFFF', 0.11), Math.min(1, cardAlpha + 0.05)));
  root.style.setProperty('--bg-active', rgba(mix(c.cardColor, accent, 0.10), Math.min(1, cardAlpha + 0.05)));
  root.style.setProperty('--topbar-bg', rgba(mix(c.backgroundColor, c.cardColor, 0.45), hasImage ? 0.76 : 0.90));
  root.style.setProperty('--sidebar-bg', rgba(mix(c.backgroundColor, c.cardColor, 0.35), hasImage ? 0.84 : 0.96));

  root.style.setProperty('--border-subtle', lightTheme ? 'rgba(15,23,42,0.08)' : 'rgba(255,255,255,0.07)');
  root.style.setProperty('--border-default', lightTheme ? 'rgba(15,23,42,0.13)' : 'rgba(255,255,255,0.10)');
  root.style.setProperty('--border-strong', lightTheme ? '#B8C4D6' : '#2C394C');

  if (lightTheme) {
    root.style.setProperty('--text-primary', '#0F172A');
    root.style.setProperty('--text-secondary', '#334155');
    root.style.setProperty('--text-muted', '#5B6B80');
    root.style.setProperty('--text-dim', '#7B8AA0');
    root.style.setProperty('--shadow-card', '0 1px 2px rgba(15,23,42,0.06), 0 8px 24px rgba(15,23,42,0.06)');
  } else {
    root.style.setProperty('--text-primary', '#F1F5F9');
    root.style.setProperty('--text-secondary', '#B6C2D2');
    root.style.setProperty('--text-muted', '#8190A4');
    root.style.setProperty('--text-dim', '#647085');
    root.style.setProperty('--shadow-card', '0 1px 0 rgba(255,255,255,0.03) inset, 0 8px 24px rgba(0,0,0,0.28)');
  }

  root.style.setProperty('--font-scale', String(c.fontScale));
  root.style.setProperty('--corner-radius', `${r}px`);
  root.style.setProperty('--radius-xs', `${Math.round(r * 0.45)}px`);
  root.style.setProperty('--radius-sm', `${Math.round(r * 0.73)}px`);
  root.style.setProperty('--radius-md', `${r}px`);
  root.style.setProperty('--radius-lg', `${r + 3}px`);
  root.style.setProperty('--radius-xl', `${r + 7}px`);
  root.style.setProperty('--density-pad', `${densityPad}px`);
  root.style.setProperty('--density-gap', `${densityGap}px`);
  root.style.setProperty('--nav-pad', `${navPad}px`);
  root.style.setProperty('--anim', c.animations ? '0.14s' : '0.001s');
  root.style.setProperty('--sidebar-w', c.sidebarCollapsed ? '68px' : '232px');

  root.dataset.themeLight = lightTheme ? '1' : '0';
  body.classList.toggle('no-anim', !c.animations);
  body.classList.toggle('sidebar-collapsed', c.sidebarCollapsed);
  body.classList.toggle('has-bg-image', hasImage);
  const shell = document.getElementById('app');
  if (shell) shell.classList.toggle('has-bg-image', hasImage);

  const bgEl = document.getElementById('ambient-bg');
  const dimEl = document.getElementById('ambient-dim');
  if (bgEl) {
    bgEl.style.backgroundImage = hasImage ? `url("${c.backgroundImageUrl}")` : '';
    bgEl.style.filter = c.backgroundBlur > 0 ? `blur(${c.backgroundBlur}px)` : '';
    bgEl.style.transform = c.backgroundBlur > 0 ? `scale(${(100 + c.backgroundBlur * 2) / 100})` : '';
  }
  if (dimEl) {
    dimEl.style.background = `rgba(0,0,0,${(c.backgroundDim / 100).toFixed(2)})`;
  }

  return c;
}
