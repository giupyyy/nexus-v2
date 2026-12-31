// Live customization engine: presets, color math, readability guards, CSS variable application.

export const PRESETS = {
  obsidian: {
    name: 'Obsidian Volt', desc: 'Tactical dark · acid volt',
    accent: '#C8F135', accent2: '#22D3EE', background: '#090B0E', card: '#12171F',
    radius: 11, density: 'comfortable', transparency: 0, pattern: 'aurora', font: 'modern', glow: false
  },
  arctic: {
    name: 'Arctic Frost', desc: 'Deep navy · ice blue',
    accent: '#38BDF8', accent2: '#818CF8', background: '#0A1220', card: '#132136',
    radius: 12, density: 'comfortable', transparency: 6, pattern: 'aurora', font: 'modern', glow: true
  },
  crimson: {
    name: 'Crimson Ops', desc: 'Charcoal · tactical red',
    accent: '#FB7185', accent2: '#F59E0B', background: '#110A0D', card: '#1E1318',
    radius: 10, density: 'comfortable', transparency: 4, pattern: 'diagonal', font: 'tactical', glow: false
  },
  violet: {
    name: 'Nightfall', desc: 'Indigo · ultraviolet',
    accent: '#A78BFA', accent2: '#22D3EE', background: '#0C0A16', card: '#191426',
    radius: 14, density: 'comfortable', transparency: 8, pattern: 'dots', font: 'modern', glow: true
  },
  emerald: {
    name: 'Emerald Core', desc: 'Forest black · mint',
    accent: '#34D399', accent2: '#22D3EE', background: '#07120F', card: '#10241C',
    radius: 10, density: 'comfortable', transparency: 4, pattern: 'grid', font: 'modern', glow: false
  },
  daylight: {
    name: 'Daylight Pro', desc: 'Clean light · cobalt',
    accent: '#2563EB', accent2: '#0EA5E9', background: '#E8EDF5', card: '#FFFFFF',
    radius: 12, density: 'comfortable', transparency: 0, pattern: 'none', font: 'modern', glow: false
  },
  amber: {
    name: 'Solar Flare', desc: 'Ember dark · molten amber',
    accent: '#F59E0B', accent2: '#FB7185', background: '#120D07', card: '#1F1710',
    radius: 10, density: 'comfortable', transparency: 3, pattern: 'diagonal', font: 'tactical', glow: true
  },
  rose: {
    name: 'Neon Rose', desc: 'Midnight plum · hot pink',
    accent: '#F472B6', accent2: '#A78BFA', background: '#100A13', card: '#1C1322',
    radius: 14, density: 'comfortable', transparency: 6, pattern: 'dots', font: 'modern', glow: true
  },
  ocean: {
    name: 'Deep Ocean', desc: 'Abyss blue · teal current',
    accent: '#2DD4BF', accent2: '#60A5FA', background: '#06121A', card: '#0E1F2B',
    radius: 12, density: 'comfortable', transparency: 4, pattern: 'grid', font: 'technical', glow: false
  },
  mono: {
    name: 'Graphite', desc: 'Minimal mono · slate',
    accent: '#E2E8F0', accent2: '#94A3B8', background: '#0B0C0E', card: '#16181C',
    radius: 6, density: 'compact', transparency: 0, pattern: 'none', font: 'technical', glow: false
  }
};

export const FONT_PAIRINGS = {
  modern: {
    label: 'Modern', desc: 'Segoe UI Variable',
    sans: '"Segoe UI Variable Text", "Segoe UI", system-ui, -apple-system, sans-serif',
    display: '"Segoe UI Variable Display", "Segoe UI", system-ui, sans-serif'
  },
  tactical: {
    label: 'Tactical', desc: 'Bahnschrift condensed headers',
    sans: '"Bahnschrift", "Segoe UI Variable Text", "Segoe UI", system-ui, sans-serif',
    display: '"Bahnschrift", "Segoe UI Variable Display", "Segoe UI", sans-serif'
  },
  technical: {
    label: 'Technical', desc: 'Cascadia Mono headers',
    sans: '"Segoe UI Variable Text", "Cascadia Mono", "Segoe UI", system-ui, sans-serif',
    display: '"Cascadia Mono", "Cascadia Code", Consolas, ui-monospace, monospace'
  }
};

export const PATTERNS = {
  aurora: { label: 'Aurora', desc: 'Soft accent glow' },
  grid: { label: 'Grid', desc: 'Tactical grid lines' },
  dots: { label: 'Dots', desc: 'Dot matrix' },
  diagonal: { label: 'Stripes', desc: 'Diagonal hazard lines' },
  none: { label: 'Flat', desc: 'Solid background' }
};

export const DEFAULT_CUSTOMIZATION = {
  preset: 'obsidian',
  accentColor: '#C8F135',
  accent2Color: '#22D3EE',
  backgroundColor: '#090B0E',
  cardColor: '#12171F',
  fontPairing: 'modern',
  backgroundPattern: 'aurora',
  glow: false,
  fontScale: 1,
  density: 'comfortable',
  cornerRadius: 11,
  transparency: 0,
  animations: true,
  dashboardVersion: 2,
  backgroundImagePath: '',
  backgroundImageUrl: '',
  backgroundDim: 55,
  backgroundBlur: 0,
  adaptiveBackground: true,
  sidebarCollapsed: false,
  sidebarOrder: ['dashboard', 'tracker', 'sessions', 'compare', 'tournaments', 'matches', 'customization', 'monitor', 'clips', 'data', 'settings'],
  hiddenNav: [],
  dashboardWidgets: [
    { id: 'hero', visible: true, span: 2, order: 0 },
    { id: 'games', visible: true, span: 2, order: 1 },
    { id: 'recentMatches', visible: true, span: 2, order: 2 },
    { id: 'telemetry', visible: true, span: 1, order: 3 },
    { id: 'trackingStatus', visible: true, span: 1, order: 4 },
    { id: 'recentSessions', visible: false, span: 1, order: 5 },
    { id: 'tournaments', visible: false, span: 1, order: 6 },
    { id: 'insights', visible: false, span: 2, order: 7 },
    { id: 'recentClips', visible: false, span: 1, order: 8 }
  ]
};

export const WIDGET_META = {
  hero: { label: 'Overview Hero', desc: 'Greeting, live tracking status and quick actions', icon: 'dashboard' },
  games: { label: 'Your Games', desc: 'Per-game matches, win rate and K/D across all tracked games', icon: 'radar' },
  recentMatches: { label: 'Recent Matches', desc: 'Latest tracked matches from every game', icon: 'matches' },
  telemetry: { label: 'System Monitor', desc: 'Compact CPU, RAM, network & GPU widget', icon: 'monitor' },
  trackingStatus: { label: 'Tracking Status', desc: 'Which games are armed, off or recording', icon: 'shield' },
  recentSessions: { label: 'Fortnite Sessions', desc: 'Archived Fortnite replay sessions (optional)', icon: 'sessions' },
  tournaments: { label: 'Tournament Snapshot', desc: 'Fortnite event points, elims and games (optional)', icon: 'trophy' },
  insights: { label: 'Fortnite Match Insights', desc: 'Placement, eliminations and drop spots from archived Fortnite matches (optional)', icon: 'sparkles' },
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
  const target = lightTheme ? '#000000' : '#FFFFFF';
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

  // Legacy orders (from before Info moved to the pinned footer and Compare existed) are
  // replaced by the new default order so every view sits in a sensible place.
  const legacyOrder = !Array.isArray(input.sidebarOrder) || input.sidebarOrder.includes('info') || !input.sidebarOrder.includes('compare');
  const order = [];
  for (const id of legacyOrder ? d.sidebarOrder : input.sidebarOrder) {
    if (knownIds.has(id) && !order.includes(id)) order.push(id);
  }
  // Any missing entry slots into its natural place instead of the end.
  d.sidebarOrder.forEach((id, idx) => {
    if (order.includes(id)) return;
    let insertAt = order.length;
    for (let j = idx + 1; j < d.sidebarOrder.length; j++) {
      const pos = order.indexOf(d.sidebarOrder[j]);
      if (pos !== -1) { insertAt = pos; break; }
    }
    order.splice(insertAt, 0, id);
  });

  const hidden = (Array.isArray(input.hiddenNav) ? input.hiddenNav : [])
    .filter((id) => knownIds.has(id) && id !== 'settings');

  // Layouts saved before dashboard version 2 reset once to the new multi-game defaults.
  const useSavedLayout = (Number(input.dashboardVersion) || 0) >= 2;
  const incomingWidgets = new Map(
    (useSavedLayout && Array.isArray(input.dashboardWidgets) ? input.dashboardWidgets : [])
      .filter((w) => w && WIDGET_META[w.id])
      .map((w) => [w.id, w])
  );
  const widgets = d.dashboardWidgets.map((def, idx) => {
    const w = incomingWidgets.get(def.id) || {};
    return {
      id: def.id,
      visible: typeof w.visible === 'boolean' ? w.visible : def.visible !== false,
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
    accent2Color: hex(input.accent2Color, d.accent2Color),
    backgroundColor: hex(input.backgroundColor, d.backgroundColor),
    cardColor: hex(input.cardColor, d.cardColor),
    fontPairing: Object.keys(FONT_PAIRINGS).includes(input.fontPairing) ? input.fontPairing : d.fontPairing,
    backgroundPattern: Object.keys(PATTERNS).includes(input.backgroundPattern) ? input.backgroundPattern : d.backgroundPattern,
    glow: input.glow === undefined ? d.glow : Boolean(input.glow),
    fontScale: clamp(input.fontScale, 0.85, 1.30, 1),
    density: ['compact', 'comfortable', 'spacious'].includes(input.density) ? input.density : 'comfortable',
    cornerRadius: clamp(input.cornerRadius, 0, 22, 11),
    transparency: clamp(input.transparency, 0, 35, 0),
    animations: input.animations !== false,
    animTransitions: input.animTransitions !== false,
    animHover: input.animHover !== false,
    animPulse: input.animPulse !== false,
    animBackground: input.animBackground !== false,
    pauseWhenUnfocused: input.pauseWhenUnfocused !== false,
    backgroundImagePath: bgPath,
    backgroundImageUrl: bgUrl,
    backgroundDim: hasImage ? Math.max(25, dim) : dim,
    backgroundBlur: clamp(input.backgroundBlur, 0, 24, 0),
    adaptiveBackground: input.adaptiveBackground !== false,
    sidebarCollapsed: Boolean(input.sidebarCollapsed),
    sidebarOrder: order,
    hiddenNav: [...new Set(hidden)],
    dashboardVersion: 2,
    dashboardWidgets: widgets
  };
}

export function cssVar(name, fallback) {
  return getComputedStyle(document.documentElement).getPropertyValue(name).trim() || fallback;
}

export function accentColor() { return cssVar('--accent', '#C8F135'); }
export function accent2Color() { return cssVar('--accent-2', '#22D3EE'); }

// ---------- Adaptive background palette ----------
// Reads the chosen background image once and takes its main hues for accents and surfaces.
const paletteCache = new Map();
let paletteInFlight = null;
let lastRawCustomization = null;

function rgbToHsl(r, g, b) {
  r /= 255; g /= 255; b /= 255;
  const max = Math.max(r, g, b), min = Math.min(r, g, b);
  let h = 0, s = 0;
  const l = (max + min) / 2;
  if (max !== min) {
    const d = max - min;
    s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
    if (max === r) h = ((g - b) / d + (g < b ? 6 : 0));
    else if (max === g) h = ((b - r) / d + 2);
    else h = ((r - g) / d + 4);
    h *= 60;
  }
  return { h, s, l };
}

function hslToHex(h, s, l) {
  h = ((h % 360) + 360) % 360;
  const c = (1 - Math.abs(2 * l - 1)) * s;
  const x = c * (1 - Math.abs(((h / 60) % 2) - 1));
  const m = l - c / 2;
  let r = 0, g = 0, b = 0;
  if (h < 60) [r, g, b] = [c, x, 0];
  else if (h < 120) [r, g, b] = [x, c, 0];
  else if (h < 180) [r, g, b] = [0, c, x];
  else if (h < 240) [r, g, b] = [0, x, c];
  else if (h < 300) [r, g, b] = [x, 0, c];
  else [r, g, b] = [c, 0, x];
  return rgbToHex((r + m) * 255, (g + m) * 255, (b + m) * 255);
}

function extractPaletteFromImage(img) {
  try {
    const canvas = document.createElement('canvas');
    const size = 56;
    canvas.width = size;
    canvas.height = size;
    const ctx = canvas.getContext('2d', { willReadFrequently: true });
    ctx.drawImage(img, 0, 0, size, size);
    const data = ctx.getImageData(0, 0, size, size).data;
    const bins = new Array(24).fill(0);
    let wSum = 0, rSum = 0, gSum = 0, bSum = 0, lightSum = 0;
    for (let i = 0; i < data.length; i += 4) {
      const r = data[i], g = data[i + 1], b = data[i + 2];
      const hsl = rgbToHsl(r, g, b);
      if (hsl.l < 0.05 || hsl.l > 0.96) continue;
      const weight = 0.25 + hsl.s * (1 - Math.abs(hsl.l - 0.5) * 1.2);
      wSum += weight; rSum += r * weight; gSum += g * weight; bSum += b * weight; lightSum += hsl.l * weight;
      if (hsl.s >= 0.16 && hsl.l > 0.08 && hsl.l < 0.92) {
        const bin = Math.min(23, Math.floor(hsl.h / 15));
        bins[bin] += weight * hsl.s;
      }
    }
    if (wSum === 0) return null;
    const avg = rgbToHsl(rSum / wSum, gSum / wSum, bSum / wSum);
    const avgL = lightSum / wSum;
    const ranked = bins.map((v, i) => ({ v, hue: i * 15 + 7.5 })).filter((x) => x.v > 0).sort((a, b) => b.v - a.v);
    let hueA = avg.h, hueB = (avg.h + 150) % 360;
    if (ranked.length > 0) {
      hueA = ranked[0].hue;
      const second = ranked.find((x) => {
        const d = Math.abs(x.hue - hueA);
        return Math.min(d, 360 - d) >= 45;
      });
      hueB = second ? second.hue : (hueA + 150) % 360;
    }
    const vibrant = ranked.length > 0;
    const lightImage = avgL > 0.6;
    const neutral = !vibrant && avg.s < 0.1;
    return {
      // Accents are only replaced when the image has real color clusters; monochrome
      // wallpapers keep the user's own accent colors and only tint the surfaces.
      vibrant,
      accent: vibrant ? hslToHex(hueA, 0.72, lightImage ? 0.55 : 0.62) : null,
      accent2: vibrant ? hslToHex(hueB, 0.68, lightImage ? 0.54 : 0.63) : null,
      bg: neutral ? hslToHex(avg.h, 0.14, lightImage ? 0.08 : 0.062) : hslToHex(hueA, 0.30, lightImage ? 0.075 : 0.062),
      card: neutral ? hslToHex(avg.h, 0.12, lightImage ? 0.13 : 0.105) : hslToHex(hueA, 0.26, lightImage ? 0.13 : 0.112)
    };
  } catch { return null; }
}

function loadAdaptivePalette(url) {
  if (paletteCache.has(url)) return Promise.resolve(paletteCache.get(url));
  if (paletteInFlight && paletteInFlight.url === url) return paletteInFlight.promise;
  const promise = new Promise((resolve) => {
    const img = new Image();
    img.crossOrigin = 'anonymous';
    img.onload = () => {
      const palette = extractPaletteFromImage(img);
      paletteCache.set(url, palette);
      paletteInFlight = null;
      resolve(palette);
    };
    img.onerror = () => {
      paletteCache.set(url, null);
      paletteInFlight = null;
      resolve(null);
    };
    img.src = url;
  });
  paletteInFlight = { url, promise };
  return promise;
}

export function applyCustomization(raw) {
  const c = sanitizeCustomization(raw);
  lastRawCustomization = raw;
  const root = document.documentElement;
  const body = document.body;
  const hasImage = Boolean(c.backgroundImageUrl);

  // Adaptive mode: take accents + surfaces from the background image and keep the image clearly visible.
  let palette = null;
  if (hasImage && c.adaptiveBackground) {
    if (paletteCache.has(c.backgroundImageUrl)) {
      palette = paletteCache.get(c.backgroundImageUrl);
    } else {
      loadAdaptivePalette(c.backgroundImageUrl).then((p) => {
        if (p && lastRawCustomization) applyCustomization(lastRawCustomization);
      });
    }
  }
  const adaptiveOn = hasImage && c.adaptiveBackground;
  if (palette) {
    if (palette.vibrant && palette.accent && palette.accent2) {
      c.accentColor = palette.accent;
      c.accent2Color = palette.accent2;
    }
    c.backgroundColor = palette.bg;
    c.cardColor = palette.card;
  }

  // Judge light/dark from the theme colors only. A dark background image must not
  // flip a light card theme back to white text.
  const effectiveTransparency = adaptiveOn ? Math.max(c.transparency, 30) : c.transparency;
  const effectiveDim = adaptiveOn ? Math.min(c.backgroundDim, 24) : c.backgroundDim;
  const cardAlpha = 1 - effectiveTransparency / 100;
  const themeSurface = mix(c.backgroundColor, c.cardColor, 1 - c.transparency / 100);
  const lightTheme = adaptiveOn ? false : luminance(themeSurface) > 0.38;
  const baseSurface = lightTheme || !hasImage
    ? themeSurface
    : mix('#000000', c.cardColor, 1 - effectiveDim / 100);
  const accent = ensureAccentContrast(c.accentColor, baseSurface, lightTheme);
  const accent2 = ensureAccentContrast(c.accent2Color, baseSurface, lightTheme);
  const accentText = luminance(accent) > 0.36 ? '#090B0E' : '#FFFFFF';
  const accentHover = mix(accent, lightTheme ? '#000000' : '#FFFFFF', 0.14);

  const r = c.cornerRadius;
  const densityPad = c.density === 'compact' ? 12 : c.density === 'spacious' ? 22 : 16;
  const densityGap = c.density === 'compact' ? 10 : c.density === 'spacious' ? 22 : 16;
  const navPad = c.density === 'compact' ? 6 : c.density === 'spacious' ? 11 : 8.5;

  const font = FONT_PAIRINGS[c.fontPairing] || FONT_PAIRINGS.modern;
  root.style.setProperty('--font-sans', font.sans);
  root.style.setProperty('--font-display', font.display);

  root.style.setProperty('--accent', accent);
  root.style.setProperty('--accent-contrast', accentText);
  root.style.setProperty('--accent-hover', accentHover);
  root.style.setProperty('--accent-glow', rgba(accent, lightTheme ? 0.18 : 0.36));
  root.style.setProperty('--hero-bg', `linear-gradient(155deg, ${mix(c.cardColor, c.backgroundColor, 0.30)}, ${c.backgroundColor})`);
  root.style.setProperty('--accent-dim', rgba(accent, lightTheme ? 0.11 : 0.13));
  root.style.setProperty('--accent-border', rgba(accent, lightTheme ? 0.30 : 0.34));
  root.style.setProperty('--accent-2', accent2);
  root.style.setProperty('--accent-cyan-dim', rgba(accent2, 0.12));
  root.style.setProperty('--accent-cyan-border', rgba(accent2, 0.30));

  root.style.setProperty('--bg-base', c.backgroundColor);
  root.style.setProperty('--bg-elevated', rgba(mix(c.backgroundColor, c.cardColor, 0.35), adaptiveOn ? 0.66 : hasImage ? 0.82 : 0.96));
  root.style.setProperty('--bg-surface', rgba(c.cardColor, cardAlpha));
  root.style.setProperty('--bg-surface-2', rgba(mix(c.cardColor, lightTheme ? '#000000' : '#FFFFFF', 0.06), cardAlpha));
  root.style.setProperty('--bg-hover', rgba(mix(c.cardColor, lightTheme ? '#000000' : '#FFFFFF', 0.11), Math.min(1, cardAlpha + 0.05)));
  root.style.setProperty('--bg-active', rgba(mix(c.cardColor, accent, 0.10), Math.min(1, cardAlpha + 0.05)));
  const lightImage = lightTheme && hasImage;
  root.style.setProperty('--topbar-bg', rgba(mix(c.backgroundColor, c.cardColor, 0.45), lightImage ? 0.97 : adaptiveOn ? 0.58 : hasImage ? 0.76 : 0.90));
  root.style.setProperty('--sidebar-bg', rgba(mix(c.backgroundColor, c.cardColor, 0.35), lightImage ? 0.98 : adaptiveOn ? 0.62 : hasImage ? 0.84 : 0.96));
  root.style.setProperty('--shell-scrim', lightImage ? rgba(c.backgroundColor, 0.86) : 'transparent');

  root.style.setProperty('--border-subtle', lightTheme ? 'rgba(15,23,42,0.08)' : 'rgba(255,255,255,0.07)');
  root.style.setProperty('--border-default', lightTheme ? 'rgba(15,23,42,0.13)' : 'rgba(255,255,255,0.10)');
  root.style.setProperty('--border-strong', lightTheme ? '#B8C4D6' : '#2C394C');
  root.style.setProperty('--grid-line', lightTheme ? 'rgba(15,23,42,0.055)' : 'rgba(255,255,255,0.05)');

  if (lightTheme) {
    root.style.setProperty('--text-primary', '#0F172A');
    root.style.setProperty('--text-secondary', '#334155');
    root.style.setProperty('--text-muted', '#5B6B80');
    root.style.setProperty('--text-dim', '#7B8AA0');
    root.style.setProperty('--shadow-card', '0 1px 2px rgba(15,23,42,0.06), 0 8px 24px rgba(15,23,42,0.06)');
    root.style.setProperty('--shadow-tab', 'rgba(15,23,42,0.12)');
  } else {
    root.style.setProperty('--text-primary', '#F1F5F9');
    root.style.setProperty('--text-secondary', '#B6C2D2');
    root.style.setProperty('--text-muted', '#8190A4');
    root.style.setProperty('--text-dim', '#647085');
    root.style.setProperty('--shadow-card', '0 1px 0 rgba(255,255,255,0.03) inset, 0 8px 24px rgba(0,0,0,0.28)');
    root.style.setProperty('--shadow-tab', 'rgba(0,0,0,0.35)');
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
  root.style.setProperty('--anim', c.animations && c.animTransitions ? '0.14s' : '0.001s');
  root.style.setProperty('--sidebar-w', c.sidebarCollapsed ? '68px' : '232px');

  root.dataset.themeLight = lightTheme ? '1' : '0';
  root.dataset.pattern = c.backgroundPattern;
  body.classList.toggle('no-anim', !c.animations);
  body.classList.toggle('fx-no-transitions', !c.animTransitions || !c.animations);
  body.classList.toggle('fx-no-hover', !c.animHover || !c.animations);
  body.classList.toggle('fx-no-pulse', !c.animPulse || !c.animations);
  body.classList.toggle('fx-no-bg', !c.animBackground || !c.animations);
  body.classList.toggle('fx-unfocused', Boolean(c.pauseWhenUnfocused && typeof document.hasFocus === 'function' && !document.hasFocus()));
  body.classList.toggle('sidebar-collapsed', c.sidebarCollapsed);
  body.classList.toggle('has-bg-image', hasImage);
  body.classList.toggle('adaptive-bg', adaptiveOn);
  body.classList.toggle('glow-on', c.glow);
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
    dimEl.style.background = `rgba(0,0,0,${(effectiveDim / 100).toFixed(2)})`;
  }

  return c;
}

// ---------- User-saved themes (stored locally on this PC) ----------
const MY_THEMES_KEY = 'nexus.customThemes.v1';

export function loadMyThemes() {
  try {
    const raw = JSON.parse(localStorage.getItem(MY_THEMES_KEY) || '[]');
    if (!Array.isArray(raw)) return [];
    return raw
      .filter((t) => t && typeof t.id === 'string' && t.data)
      .map((t) => ({ id: t.id, name: String(t.name || 'Untitled').slice(0, 40), data: sanitizeCustomization(t.data) }));
  } catch {
    return [];
  }
}

function persistMyThemes(list) {
  try { localStorage.setItem(MY_THEMES_KEY, JSON.stringify(list)); } catch { }
  return list;
}

export function saveMyTheme(name, settings) {
  const list = loadMyThemes();
  const cleanName = String(name || 'My Theme').trim().slice(0, 40) || 'My Theme';
  const data = { ...sanitizeCustomization(settings), backgroundImagePath: '', backgroundImageUrl: '' };
  const existing = list.find((t) => t.name.toLowerCase() === cleanName.toLowerCase());
  if (existing) {
    existing.data = data;
  } else {
    list.push({ id: `theme_${Date.now()}_${Math.random().toString(36).slice(2, 7)}`, name: cleanName, data });
  }
  return persistMyThemes(list);
}

export function deleteMyTheme(id) {
  return persistMyThemes(loadMyThemes().filter((t) => t.id !== id));
}
