import { invoke } from '../bridge.js';
import { icon } from '../icons.js';
import { esc, toast, openModal } from '../ui.js';
import { appState, saveCustomization } from '../app.js';
import { PRESETS, FONT_PAIRINGS, PATTERNS, WIDGET_META, DEFAULT_CUSTOMIZATION, sanitizeCustomization, loadMyThemes, saveMyTheme, deleteMyTheme } from '../customization.js';

let activeTab = 'appearance';
let wallpapersCache = null;

const rangePct = (value, min, max) => {
  const n = Number(value);
  if (!Number.isFinite(n) || max === min) return '50%';
  return `${Math.max(0, Math.min(100, ((n - min) / (max - min)) * 100))}%`;
};

export async function renderCustomization(root, ctx) {
  let statusText = 'Saved automatically';
  let statusState = 'ok';

  const listener = (e) => {
    statusText = e.detail.text;
    statusState = e.detail.state;
    const el = root.querySelector('#cust-save-status');
    if (el) {
      el.innerHTML = `<span class="status-dot" style="${statusState === 'error' ? 'background:var(--danger)' : statusState === 'saving' ? 'background:var(--warn)' : ''}"></span><span>${esc(statusText)}</span>`;
    }
  };
  document.addEventListener('nexus:customization-status', listener);

  const current = () => sanitizeCustomization(appState.customization);

  const commit = (mutator, rerender = true) => {
    const draft = current();
    mutator(draft);
    saveCustomization(draft);
    if (rerender) render();
  };

  const live = (mutator, labelUpdater) => {
    const draft = current();
    mutator(draft);
    saveCustomization(draft, { onApplied: labelUpdater });
  };

  const statusHtml = () => `
    <span class="save-status" id="cust-save-status">
      <span class="status-dot" style="${statusState === 'error' ? 'background:var(--danger)' : statusState === 'saving' ? 'background:var(--warn)' : ''}"></span>
      <span>${esc(statusText)}</span>
    </span>`;

  const rangeField = ({ field, label, min, max, value, unit = '', hint = '' }) => `
    <div class="range-field">
      <div class="range-head">
        <span class="range-label">${esc(label)}</span>
        <span class="range-value mono" id="lbl-${field}">${value}${unit}</span>
      </div>
      <input class="cust-range" type="range" min="${min}" max="${max}" step="1" data-slider="${field}" value="${value}" style="--pct:${rangePct(value, min, max)}" />
      <div class="range-ends"><span>${min}${unit}</span><span>${max}${unit}</span></div>
      ${hint ? `<div class="field-hint" style="margin-top:6px">${esc(hint)}</div>` : ''}
    </div>`;

  const wallpaperCardsHtml = (currentPath) => (wallpapersCache || []).map((w) => `
    <button class="wallpaper-card ${currentPath && currentPath === w.path ? 'active' : ''}" type="button" data-wallpaper="${esc(w.path)}" title="${esc(w.name)}">
      <img src="${esc(w.previewUrl)}" alt="" loading="lazy" />
      <span>${esc(w.name)}</span>
    </button>`).join('');

  const previewHtml = () => `
    <div class="np-app">
      <div class="np-side">
        <div class="np-brand"><span class="np-logo"></span><span>NEXUS</span></div>
        <div class="np-nav active"><span class="np-nav-dot"></span><span class="np-nav-bar"></span></div>
        <div class="np-nav"><span class="np-nav-dot"></span><span class="np-nav-bar"></span></div>
        <div class="np-nav"><span class="np-nav-dot"></span><span class="np-nav-bar"></span></div>
        <div class="np-nav"><span class="np-nav-dot"></span><span class="np-nav-bar"></span></div>
        <div class="np-side-foot"></div>
      </div>
      <div class="np-main">
        <div class="np-top">
          <div class="np-top-text"><strong>Dashboard</strong><span>Your games at a glance</span></div>
          <span class="badge badge-volt">LIVE</span>
        </div>
        <div class="np-hero">
          <div>
            <div class="np-hero-title">Good evening</div>
            <div class="np-hero-sub">NEXUS tracks your games automatically. Set up a game once, then just play.</div>
          </div>
          <span class="np-btn np-btn-primary">Set up Auto Tracking</span>
        </div>
        <div class="np-grid">
          <div class="np-widget np-span-2">
            <div class="np-w-head"><span>Your Games</span><span class="np-chip">3 tracked</span></div>
            <div class="np-games">
              <div class="np-game"><span class="np-game-ic"></span><div><strong>Valorant</strong><small>67% win rate · 1.50 K/D</small></div></div>
              <div class="np-game"><span class="np-game-ic cyan"></span><div><strong>Counter-Strike 2</strong><small>50% win rate · 1.38 K/D</small></div></div>
              <div class="np-game"><span class="np-game-ic soft"></span><div><strong>Rocket League</strong><small>100% win rate · 2 goals</small></div></div>
            </div>
          </div>
          <div class="np-widget">
            <div class="np-w-head"><span>Recent Matches</span><span class="np-chip">Live</span></div>
            <div class="np-rows">
              <div class="np-row"><span class="np-dot ok"></span><span class="np-bar wide"></span><span class="np-tag win">Win</span></div>
              <div class="np-row"><span class="np-dot ok"></span><span class="np-bar"></span><span class="np-tag win">Win</span></div>
              <div class="np-row"><span class="np-dot bad"></span><span class="np-bar wide"></span><span class="np-tag loss">Loss</span></div>
              <div class="np-row"><span class="np-dot ok"></span><span class="np-bar"></span><span class="np-tag win">Win</span></div>
            </div>
          </div>
          <div class="np-widget">
            <div class="np-w-head"><span>Tracking Status</span></div>
            <div class="np-rows">
              <div class="np-row"><span class="np-dot ok"></span><span class="np-bar"></span><span class="np-tag">Armed</span></div>
              <div class="np-row"><span class="np-dot"></span><span class="np-bar wide"></span><span class="np-tag">Off</span></div>
              <div class="np-row"><span class="np-dot ok"></span><span class="np-bar"></span><span class="np-tag">Armed</span></div>
            </div>
          </div>
        </div>
        <div class="np-actions">
          <span class="np-btn np-btn-primary">Open Auto Tracking</span>
          <span class="np-btn">Compare</span>
          <span class="np-tag cyan">Cyan accent</span>
        </div>
      </div>
    </div>`;

  const renderAppearance = (c) => {
    const myThemes = loadMyThemes();
    return `
    <div class="stack-16">
      <section class="card stack-12">
        <div class="card-header" style="margin-bottom:2px">
          <div>
            <div class="card-title">${icon('sparkles', 15)}<span>Theme Presets</span></div>
            <div class="card-sub">Start from a curated look, then fine-tune every control below. ${c.preset === 'custom' ? '<span class="badge badge-volt" style="margin-left:6px">CUSTOM</span>' : ''}</div>
          </div>
          <button class="btn btn-sm" id="cust-save-theme" type="button">${icon('plus', 14)}<span>Save Current as Theme</span></button>
        </div>
        <div class="preset-grid">
          ${Object.entries(PRESETS).map(([key, p]) => `
            <button class="preset-card ${c.preset === key ? 'active' : ''}" type="button" data-preset="${key}">
              <div class="preset-swatches">
                <span class="preset-swatch" style="background:${p.background}"></span>
                <span class="preset-swatch" style="background:${p.card}"></span>
                <span class="preset-swatch" style="background:${p.accent}"></span>
                <span class="preset-swatch" style="background:${p.accent2}"></span>
              </div>
              <span class="preset-name">${esc(p.name)}</span>
              <span class="preset-desc">${esc(p.desc)}</span>
            </button>
          `).join('')}
        </div>
      </section>

      ${myThemes.length > 0 ? `
      <section class="card stack-12">
        <div class="card-header" style="margin-bottom:2px">
          <div>
            <div class="card-title">${icon('star', 15)}<span>My Saved Themes</span></div>
            <div class="card-sub">Your own looks saved on this PC. Background image is not saved with a theme.</div>
          </div>
        </div>
        <div class="preset-grid">
          ${myThemes.map((t) => `
            <div class="preset-card my-theme" data-my-theme="${esc(t.id)}" role="button" tabindex="0">
              <div class="row-between">
                <div class="preset-swatches">
                  <span class="preset-swatch" style="background:${t.data.backgroundColor}"></span>
                  <span class="preset-swatch" style="background:${t.data.cardColor}"></span>
                  <span class="preset-swatch" style="background:${t.data.accentColor}"></span>
                </div>
                <button class="icon-btn my-theme-del" data-del-theme="${esc(t.id)}" type="button" title="Delete theme">${icon('trash', 13)}</button>
              </div>
              <span class="preset-name">${esc(t.name)}</span>
              <span class="preset-desc">${esc((FONT_PAIRINGS[t.data.fontPairing] || {}).label || 'Modern')} · ${esc((PATTERNS[t.data.backgroundPattern] || {}).label || 'Aurora')}</span>
            </div>
          `).join('')}
        </div>
      </section>` : ''}

      <section class="card stack-12">
        <div class="card-header" style="margin-bottom:2px">
          <div>
            <div class="card-title">${icon('palette', 15)}<span>Custom Colors</span></div>
            <div class="card-sub">Accent, secondary accent, background and card colors — contrast is adjusted automatically.</div>
          </div>
          ${c.backgroundImagePath && c.adaptiveBackground ? `<span class="badge badge-cyan" title="Turn off Match colors to background image to use your own colors">ADAPTIVE FROM IMAGE</span>` : ''}
        </div>
        <div class="color-row">
          ${[
            ['accentColor', 'Accent Color'],
            ['accent2Color', 'Secondary Accent'],
            ['backgroundColor', 'Background Color'],
            ['cardColor', 'Card Color']
          ].map(([field, label]) => `
            <div class="color-field">
              <label class="field-label">${label}</label>
              <div class="color-input-wrap">
                <input type="color" data-color="${field}" value="${esc(c[field])}" />
                <input class="mono" type="text" data-color-hex="${field}" value="${esc(c[field])}" maxlength="7" spellcheck="false" />
              </div>
            </div>
          `).join('')}
        </div>
      </section>

      <section class="card stack-12">
        <div class="card-header" style="margin-bottom:2px">
          <div>
            <div class="card-title">${icon('settings', 15)}<span>Typography, Shape &amp; Motion</span></div>
            <div class="card-sub">Every change previews instantly and saves automatically.</div>
          </div>
        </div>
        <div class="form-grid-2">
          ${rangeField({ field: 'fontScale', label: 'Font Size', min: 85, max: 130, value: Math.round(c.fontScale * 100), unit: '%' })}
          ${rangeField({ field: 'cornerRadius', label: 'Corner Radius', min: 0, max: 22, value: c.cornerRadius, unit: 'px' })}
          ${rangeField({ field: 'transparency', label: 'Card Transparency', min: 0, max: 35, value: c.transparency, unit: '%' })}
          <div class="field">
            <label class="field-label">Interface Density</label>
            <div class="segmented">
              ${['compact', 'comfortable', 'spacious'].map((d) => `
                <button type="button" data-density="${d}" class="${c.density === d ? 'active' : ''}">${d[0].toUpperCase() + d.slice(1)}</button>
              `).join('')}
            </div>
          </div>
        </div>
        <div class="form-grid-2">
          <div class="field">
            <label class="field-label">Font Style</label>
            <div class="segmented">
              ${Object.entries(FONT_PAIRINGS).map(([id, f]) => `
                <button type="button" data-font="${id}" class="${c.fontPairing === id ? 'active' : ''}" title="${esc(f.desc)}">${esc(f.label)}</button>
              `).join('')}
            </div>
            <div class="field-hint">${esc((FONT_PAIRINGS[c.fontPairing] || FONT_PAIRINGS.modern).desc)}</div>
          </div>
          <div class="field">
            <label class="field-label">Background Pattern</label>
            <div class="segmented">
              ${Object.entries(PATTERNS).map(([id, p]) => `
                <button type="button" data-pattern="${id}" class="${c.backgroundPattern === id ? 'active' : ''}" title="${esc(p.desc)}">${esc(p.label)}</button>
              `).join('')}
            </div>
            <div class="field-hint">${esc((PATTERNS[c.backgroundPattern] || PATTERNS.aurora).desc)}</div>
          </div>
        </div>
        <div class="set-rows">
          <label class="set-row set-row-toggle">
            <span class="set-row-text">
              <span class="set-row-title">Accent Glow</span>
              <span class="set-row-desc">Adds a soft glow to primary buttons, active nav items and cards.</span>
            </span>
            <span class="switch"><input type="checkbox" id="cust-glow" ${c.glow ? 'checked' : ''} /><span class="switch-track"></span></span>
          </label>
          <label class="set-row set-row-toggle">
            <span class="set-row-text">
              <span class="set-row-title">Animations</span>
              <span class="set-row-desc">Smooth view transitions, pulsing live indicators and hover motion.</span>
            </span>
            <span class="switch"><input type="checkbox" id="cust-animations" ${c.animations ? 'checked' : ''} /><span class="switch-track"></span></span>
          </label>
        </div>
        <div class="anim-options ${c.animations ? '' : 'anim-options-off'}">
          <label class="anim-opt"><input type="checkbox" data-anim="animTransitions" ${c.animTransitions ? 'checked' : ''} /><span>View &amp; panel transitions</span></label>
          <label class="anim-opt"><input type="checkbox" data-anim="animHover" ${c.animHover ? 'checked' : ''} /><span>Hover motion</span></label>
          <label class="anim-opt"><input type="checkbox" data-anim="animPulse" ${c.animPulse ? 'checked' : ''} /><span>Live pulse indicators</span></label>
          <label class="anim-opt"><input type="checkbox" data-anim="animBackground" ${c.animBackground ? 'checked' : ''} /><span>Ambient background motion</span></label>
          <label class="anim-opt"><input type="checkbox" data-anim="pauseWhenUnfocused" ${c.pauseWhenUnfocused ? 'checked' : ''} /><span>Pause animations when NEXUS is not focused</span></label>
        </div>
      </section>

      <section class="card stack-12">
        <div class="card-header" style="margin-bottom:2px">
          <div>
            <div class="card-title">${icon('eye', 15)}<span>Live Preview</span></div>
            <div class="card-sub">Sample dashboard using your current colors, fonts, radius and pattern.</div>
          </div>
        </div>
        ${previewHtml()}
      </section>

      <section class="card stack-12">
        <div class="card-header" style="margin-bottom:2px">
          <div>
            <div class="card-title">${icon('image', 15)}<span>Background Image</span></div>
            <div class="card-sub">Your image is read-only — NEXUS never modifies or deletes it. A minimum 25% dim is enforced when an image is active so text stays legible.</div>
          </div>
          <div class="row-wrap">
            <button class="btn btn-sm" id="cust-shuffle-wallpaper" type="button" title="Apply a random bundled wallpaper">${icon('refresh', 14)}<span>Shuffle</span></button>
            <button class="btn btn-sm" id="cust-pick-image" type="button">${icon('upload', 14)}<span>${c.backgroundImagePath ? 'Change Image' : 'Choose Image'}</span></button>
            ${c.backgroundImagePath ? `<button class="btn btn-sm btn-danger" id="cust-clear-image" type="button">${icon('trash', 14)}<span>Remove</span></button>` : ''}
          </div>
        </div>
        <div>
          <div class="field-label" style="margin-bottom:6px">Wallpaper Gallery</div>
          <div class="wallpaper-grid" id="cust-wallpapers">${Array.isArray(wallpapersCache) ? wallpaperCardsHtml(c.backgroundImagePath) : '<div class="field-hint">Loading wallpapers…</div>'}</div>
        </div>
        ${c.backgroundImagePath
          ? `<div class="set-path mono" title="${esc(c.backgroundImagePath)}">${esc(c.backgroundImagePath)}</div>`
          : `<div class="set-hint">No background image selected.</div>`}
        <div class="form-grid-2">
          ${rangeField({ field: 'backgroundDim', label: 'Image Dim', min: 0, max: c.backgroundImagePath && c.adaptiveBackground ? 55 : 90, value: c.backgroundImagePath && c.adaptiveBackground ? Math.min(c.backgroundDim, 55) : c.backgroundDim, unit: '%', hint: c.backgroundImagePath && c.adaptiveBackground ? 'Adaptive colors keep the image clear, so dim is capped at 55% here. Turn off adaptive colors to dim up to 90%.' : '' })}
          ${rangeField({ field: 'backgroundBlur', label: 'Image Blur', min: 0, max: 24, value: c.backgroundBlur, unit: 'px' })}
        </div>
        <div class="set-rows">
          <label class="set-row set-row-toggle">
            <span class="set-row-text">
              <span class="set-row-title">Match colors to background image</span>
              <span class="set-row-desc">Picks the main colors of your image for accents and glass surfaces, and keeps the image visible (dim is capped at 55%).</span>
            </span>
            <span class="switch" title="Match colors to background image"><input type="checkbox" id="cust-adaptive" ${c.adaptiveBackground ? 'checked' : ''} ${c.backgroundImagePath ? '' : 'disabled'} /><span class="switch-track"></span></span>
          </label>
        </div>
        ${!c.backgroundImagePath ? '<div class="set-hint">Choose a background image first to turn on adaptive colors.</div>' : ''}
      </section>
    </div>`;
  };

  const mockWidget = (w) => {
    switch (w.id) {
      case 'hero':
        return `<div class="dw-hero"><div><div class="dw-hero-title">Good evening</div><div class="dw-hero-sub">NEXUS tracks your games automatically.</div></div><span class="dw-btn-primary">Auto Tracking</span></div>`;
      case 'games':
        return `<div class="dw-widget">
          <div class="dw-w-head"><span>Your Games</span><span class="dw-chip">3 tracked</span></div>
          <div class="dw-games">
            <div class="dw-game"><span class="dw-game-dot"></span><div><strong>Valorant</strong><small>67% WR · 1.50 K/D</small></div></div>
            <div class="dw-game"><span class="dw-game-dot cyan"></span><div><strong>Counter-Strike 2</strong><small>50% WR · 1.38 K/D</small></div></div>
            <div class="dw-game"><span class="dw-game-dot soft"></span><div><strong>Rocket League</strong><small>100% WR · 2 goals</small></div></div>
          </div>
        </div>`;
      case 'career':
        return `<div class="dw-widget">
          <div class="dw-w-head"><span>Career &amp; Goals</span><span class="dw-chip">5 / 12</span></div>
          <div class="dw-telemetry three">
            <div class="dw-stat"><small>Streak</small><strong>W3</strong><span class="dw-track"><span style="width:72%"></span></span></div>
            <div class="dw-stat"><small>Best</small><strong>5W</strong><span class="dw-track accent"><span style="width:90%"></span></span></div>
            <div class="dw-stat"><small>Play time</small><strong>12h</strong><span class="dw-track cyan"><span style="width:46%"></span></span></div>
          </div>
        </div>`;
      case 'recentMatches':
        return `<div class="dw-widget">
          <div class="dw-w-head"><span>Recent Matches</span><span class="dw-chip">All games</span></div>
          <div class="dw-rows">
            <div class="dw-row"><span class="dw-dot ok"></span><span class="dw-row-main">Valorant · Ascent</span><span class="dw-badge win">Win</span></div>
            <div class="dw-row"><span class="dw-dot ok"></span><span class="dw-row-main">CS2 · Mirage</span><span class="dw-badge win">Win</span></div>
            <div class="dw-row"><span class="dw-dot bad"></span><span class="dw-row-main">Valorant · Haven</span><span class="dw-badge loss">Loss</span></div>
          </div>
        </div>`;
      case 'telemetry':
        return `<div class="dw-widget">
          <div class="dw-w-head"><span>System</span><span class="dw-chip">Live</span></div>
          <div class="dw-telemetry">
            <div class="dw-stat"><small>CPU</small><strong>12%</strong><span class="dw-track"><span style="width:34%"></span></span></div>
            <div class="dw-stat"><small>RAM</small><strong>43%</strong><span class="dw-track accent"><span style="width:43%"></span></span></div>
            <div class="dw-stat"><small>NET</small><strong>3 KB/s</strong><span class="dw-track cyan"><span style="width:22%"></span></span></div>
            <div class="dw-stat"><small>GPU</small><strong>4%</strong><span class="dw-track violet"><span style="width:12%"></span></span></div>
          </div>
        </div>`;
      case 'trackingStatus':
        return `<div class="dw-widget">
          <div class="dw-w-head"><span>Tracking Status</span></div>
          <div class="dw-rows">
            <div class="dw-row"><span class="dw-dot ok"></span><span class="dw-row-main">Valorant</span><span class="dw-badge win">Armed</span></div>
            <div class="dw-row"><span class="dw-dot"></span><span class="dw-row-main">Counter-Strike 2</span><span class="dw-badge">Off</span></div>
            <div class="dw-row"><span class="dw-dot"></span><span class="dw-row-main">Rocket League</span><span class="dw-badge">Off</span></div>
          </div>
        </div>`;
      case 'tournaments':
        return `<div class="dw-widget">
          <div class="dw-w-head"><span>Tournament Snapshot</span></div>
          <div class="dw-tourney"><div><strong>Winter Clash</strong><small>4 sessions · 18 matches</small></div><span class="dw-points">128</span></div>
        </div>`;
      case 'insights':
        return `<div class="dw-widget">
          <div class="dw-w-head"><span>Match Insights</span></div>
          <div class="dw-telemetry three">
            <div class="dw-stat"><small>Win rate</small><strong>62%</strong></div>
            <div class="dw-stat"><small>Avg kills</small><strong>7.4</strong></div>
            <div class="dw-stat"><small>Avg place</small><strong>#6.2</strong></div>
          </div>
        </div>`;
      case 'recentSessions':
        return `<div class="dw-widget">
          <div class="dw-w-head"><span>Sessions</span></div>
          <div class="dw-rows">
            <div class="dw-row"><span class="dw-dot ok"></span><span class="dw-row-main">Evening grind</span><span class="dw-chip">6 matches</span></div>
            <div class="dw-row"><span class="dw-dot ok"></span><span class="dw-row-main">Weekend scrims</span><span class="dw-chip">4 matches</span></div>
          </div>
        </div>`;
      case 'recentClips':
        return `<div class="dw-widget">
          <div class="dw-w-head"><span>Recent Clips</span></div>
          <div class="dw-clips"><span class="dw-clip"></span><span class="dw-clip b"></span></div>
        </div>`;
      default:
        return `<div class="dw-widget"><div class="dw-w-head"><span>${esc((WIDGET_META[w.id] || {}).label || w.id)}</span></div></div>`;
    }
  };

  const renderLayout = (c) => {
    const widgets = c.dashboardWidgets.slice().sort((a, b) => a.order - b.order);
    const visible = widgets.filter((w) => w.visible);
    return `
      <div class="layout-studio">
        <section class="card layout-editor-card">
          <div class="layout-editor-head">
            <div>
              <div class="card-title">${icon('layout', 15)}<span>Dashboard widgets</span></div>
              <div class="card-sub">Drag cards or widgets in the live preview to move them. Press − on a preview widget to hide it. Changes save and apply live.</div>
            </div>
            <div class="row-wrap">
              <span class="layout-count"><strong>${visible.length}</strong> shown · ${widgets.length - visible.length} hidden</span>
              <button class="btn btn-sm btn-primary" id="cust-add-widget" type="button">${icon('plus', 14)}<span>Add widget</span></button>
              <button class="btn btn-xs btn-ghost" id="cust-reset-layout" type="button">${icon('rotate', 12)}<span>Reset layout</span></button>
              <button class="btn btn-xs btn-ghost" id="cust-open-dashboard" type="button">${icon('dashboard', 13)}<span>View Dashboard</span></button>
            </div>
          </div>
          <div class="widget-cards" id="widget-list">
            ${widgets.map((w, i) => {
              const meta = WIDGET_META[w.id] || { label: w.id, desc: '', icon: 'layout' };
              const optional = ['recentSessions', 'tournaments', 'insights'].includes(w.id);
              return `
                <div class="widget-card ${w.visible ? '' : 'is-hidden'}" draggable="true" data-widget-row="${w.id}" data-idx="${i}">
                  <span class="widget-drag" title="Drag to reorder">${icon('grip', 15)}</span>
                  <div class="widget-main">
                    <div class="widget-top">
                      <span class="widget-ic">${icon(meta.icon || 'layout', 16)}</span>
                      <div class="widget-title"><span class="widget-title-text">${esc(meta.label)}</span>${optional ? '<span class="widget-tag">Optional</span>' : ''}</div>
                      <label class="switch widget-switch" title="${w.visible ? 'Hide widget' : 'Show widget'}">
                        <input type="checkbox" data-w-vis="${w.id}" ${w.visible ? 'checked' : ''} />
                        <span class="switch-track"></span>
                      </label>
                    </div>
                    <div class="widget-bottom">
                      <div class="widget-desc" title="${esc(meta.desc)}">${esc(meta.desc)}</div>
                      <div class="widget-controls">
                        <div class="segmented seg-sm" role="group" aria-label="Widget width">
                          <button type="button" class="${w.span === 1 ? 'active' : ''}" data-w-span="${w.id}" data-span="1" title="Half width">Half</button>
                          <button type="button" class="${w.span === 2 ? 'active' : ''}" data-w-span="${w.id}" data-span="2" title="Full width">Full</button>
                        </div>
                      </div>
                    </div>
                  </div>
                </div>`;
            }).join('')}
          </div>
        </section>

        <aside class="layout-preview-col">
          <div class="layout-preview-head">
            <div class="card-title">${icon('eye', 15)}<span>Live preview</span></div>
            <span class="badge badge-volt">LIVE</span>
          </div>
          <div class="dash-mock">
            <div class="dash-mock-side">
              <div class="dash-mock-brand"><span class="dash-mock-logo"></span><span>NEXUS</span></div>
              <div class="dash-mock-nav active"></div>
              <div class="dash-mock-nav"></div>
              <div class="dash-mock-nav"></div>
              <div class="dash-mock-nav short"></div>
              <div class="dash-mock-side-foot"></div>
            </div>
            <div class="dash-mock-main">
              <div class="dash-mock-top">
                <span class="dash-mock-title">Dashboard</span>
                <span class="dash-mock-pill"></span>
                <span class="dash-mock-pill accent"></span>
              </div>
              <div class="dash-mock-grid">
                ${visible.length
                  ? visible.map((w) => {
                      const label = (WIDGET_META[w.id] || {}).label || w.id;
                      return `<div class="dash-mock-w span-${w.span === 2 ? 2 : 1}" data-widget-id="${w.id}" title="Drag to move">
                        ${mockWidget(w)}
                        <button class="mock-hide-btn" type="button" data-w-hide="${w.id}" title="Hide ${esc(label)}" aria-label="Hide ${esc(label)}">${icon('minus', 12)}</button>
                      </div>`;
                    }).join('')
                  : `<div class="dash-mock-empty">${icon('layout', 16)}<span>No widgets visible — add one with Add widget</span></div>`}
              </div>
            </div>
          </div>
          <div class="layout-preview-hint">${icon('info', 12)}<span>Drag preview widgets to move them. Press − on a widget to hide it. Hidden widgets stay saved and do not appear on the Dashboard.</span></div>
        </aside>
      </div>`;
  };

  const renderData = () => `
    <div class="stack-16">
      <section class="card stack-12">
        <div class="card-header" style="margin-bottom:2px">
          <div>
            <div class="card-title">${icon('download', 15)}<span>Export, Import &amp; Reset</span></div>
            <div class="card-sub">Back up your look as a JSON file, load a saved theme file, or return to the default NEXUS design.</div>
          </div>
        </div>
        <div class="row-wrap">
          <button class="btn btn-sm" id="cust-export" type="button">${icon('download', 14)}<span>Export Theme (.json)</span></button>
          <button class="btn btn-sm" id="cust-import" type="button">${icon('upload', 14)}<span>Import Theme</span></button>
          <button class="btn btn-sm btn-danger" id="cust-reset" type="button">${icon('rotate', 14)}<span>Reset to Default</span></button>
        </div>
        <div class="notice-bar">
          ${icon('shield', 16)}
          <span>Background image paths are local file references. If you import a theme on another PC, re-select your background image there.</span>
        </div>
      </section>
    </div>`;

  const loadWallpapers = async () => {
    if (Array.isArray(wallpapersCache)) return wallpapersCache;
    try {
      const res = await invoke('wallpapers:list');
      wallpapersCache = Array.isArray(res?.wallpapers) ? res.wallpapers : [];
    } catch {
      return [];
    }
    return wallpapersCache;
  };

  const paintWallpapers = async () => {
    const holder = root.querySelector('#cust-wallpapers');
    if (!holder) return;
    try {
      if (!Array.isArray(wallpapersCache)) {
        const list = await loadWallpapers();
        if (!holder.isConnected) return;
        if (list.length === 0) { holder.innerHTML = '<div class="field-hint">No bundled wallpapers found.</div>'; return; }
        holder.innerHTML = wallpaperCardsHtml(current().backgroundImagePath);
      }
      holder.querySelectorAll('[data-wallpaper]').forEach((btn) => {
        btn.addEventListener('click', () => {
          commit((d) => {
            d.backgroundImagePath = btn.dataset.wallpaper;
            d.backgroundDim = Math.max(25, d.backgroundDim);
          });
          toast('Wallpaper applied.', 'ok');
        });
      });
    } catch {
      holder.innerHTML = '';
    }
  };

  const openAddWidgetModal = () => {
    openModal({
      title: 'Add Widget',
      bodyHtml: `
        <div class="add-widget-list" id="add-widget-list"></div>
        <div class="field-hint" style="margin-top:10px">Hidden widgets stay saved. You can hide any widget again with the − button in the live preview.</div>
      `,
      footerHtml: `<button class="btn btn-ghost" id="add-widget-close" type="button">Close</button>`,
      onMount: (el, close) => {
        const listEl = el.querySelector('#add-widget-list');
        const paint = () => {
          const hidden = current().dashboardWidgets
            .slice()
            .sort((a, b) => a.order - b.order)
            .filter((w) => !w.visible);
          if (hidden.length === 0) {
            listEl.innerHTML = `<div class="add-widget-empty">${icon('check', 15)}<span>All widgets are on your dashboard.</span></div>`;
            return;
          }
          listEl.innerHTML = hidden.map((w) => {
            const meta = WIDGET_META[w.id] || { label: w.id, desc: '', icon: 'layout' };
            return `
              <div class="add-widget-row" data-add-row="${w.id}">
                <span class="widget-ic">${icon(meta.icon || 'layout', 16)}</span>
                <div class="widget-info">
                  <div class="widget-title">${esc(meta.label)}</div>
                  <div class="widget-desc">${esc(meta.desc)}</div>
                </div>
                <button class="btn btn-sm btn-primary" type="button" data-w-add="${w.id}">${icon('plus', 14)}<span>Add</span></button>
              </div>`;
          }).join('');
          listEl.querySelectorAll('[data-w-add]').forEach((btn) => {
            btn.addEventListener('click', () => {
              const id = btn.dataset.wAdd;
              commit((d) => {
                const w = d.dashboardWidgets.find((x) => x.id === id);
                if (w) w.visible = true;
              });
              toast(`${(WIDGET_META[id] || {}).label || id} added to the dashboard.`, 'ok');
              paint();
            });
          });
        };
        paint();
        el.querySelector('#add-widget-close')?.addEventListener('click', close);
      }
    });
  };

  const render = () => {
    const c = current();
    const keepScroll = root.dataset.custTab === activeTab ? root.scrollTop : 0;
    root.dataset.custTab = activeTab;
    root.innerHTML = `
      <div class="stack-16">
        <div class="cust-toolbar">
          <div class="cust-tabs">
            ${[
              ['appearance', 'palette', 'Appearance'],
              ['layout', 'layout', 'Dashboard Layout'],
              ['data', 'download', 'Export & Reset']
            ].map(([id, ic, label]) => `
              <button class="cust-tab ${activeTab === id ? 'active' : ''}" type="button" data-tab="${id}">${icon(ic, 15)}<span>${label}</span></button>
            `).join('')}
          </div>
          ${statusHtml()}
        </div>

        ${activeTab === 'appearance' ? renderAppearance(c) : ''}
        ${activeTab === 'layout' ? renderLayout(c) : ''}
        ${activeTab === 'data' ? renderData() : ''}
      </div>`;

    root.scrollTop = keepScroll;

    root.querySelectorAll('[data-tab]').forEach((btn) => {
      btn.addEventListener('click', () => { activeTab = btn.dataset.tab; render(); });
    });
    paintWallpapers();

    // --- Appearance events ---
    root.querySelectorAll('[data-preset]').forEach((btn) => {
      btn.addEventListener('click', () => {
        const p = PRESETS[btn.dataset.preset];
        commit((d) => {
          d.preset = btn.dataset.preset;
          d.accentColor = p.accent;
          d.accent2Color = p.accent2 || d.accent2Color;
          d.backgroundColor = p.background;
          d.cardColor = p.card;
          d.cornerRadius = p.radius;
          d.density = p.density;
          d.transparency = p.transparency;
          d.backgroundPattern = p.pattern || 'aurora';
          d.fontPairing = p.font || 'modern';
          d.glow = Boolean(p.glow);
        });
      });
    });

    // --- My saved themes ---
    root.querySelector('#cust-save-theme')?.addEventListener('click', () => openSaveThemeModal());
    root.querySelectorAll('[data-my-theme]').forEach((card) => {
      card.addEventListener('click', (e) => {
        if (e.target.closest('[data-del-theme]')) return;
        const theme = loadMyThemes().find((t) => t.id === card.dataset.myTheme);
        if (!theme) return;
        commit((d) => {
          Object.assign(d, JSON.parse(JSON.stringify(theme.data)));
          d.preset = 'custom';
          d.backgroundImagePath = current().backgroundImagePath;
        });
        toast(`Applied theme "${theme.name}".`, 'ok');
      });
    });
    root.querySelectorAll('[data-del-theme]').forEach((btn) => {
      btn.addEventListener('click', (e) => {
        e.stopPropagation();
        deleteMyTheme(btn.dataset.delTheme);
        render();
        toast('Saved theme deleted.', 'ok');
      });
    });

    const openSaveThemeModal = () => {
      openModal({
        title: 'Save Current Look as Theme',
        bodyHtml: `
          <div class="field">
            <label class="field-label" for="theme-name">Theme Name</label>
            <input class="input" id="theme-name" maxlength="40" placeholder="e.g. My Tournament Look" value="" />
          </div>
          <div class="field-hint">Saves colors, fonts, pattern, glow, radius, density and transparency on this PC. Saving with an existing name replaces it.</div>
        `,
        footerHtml: `<button class="btn btn-ghost" id="theme-cancel" type="button">Cancel</button><button class="btn btn-primary" id="theme-save" type="button">${icon('check', 14)}<span>Save Theme</span></button>`,
        onMount: (el, close) => {
          const input = el.querySelector('#theme-name');
          const save = () => {
            const name = input.value.trim();
            if (!name) { toast('Enter a theme name.', 'warn'); return; }
            saveMyTheme(name, current());
            close();
            toast(`Theme "${name}" saved.`, 'ok');
            render();
          };
          el.querySelector('#theme-cancel').addEventListener('click', close);
          el.querySelector('#theme-save').addEventListener('click', save);
          input.addEventListener('keydown', (e) => { if (e.key === 'Enter') save(); });
          setTimeout(() => input.focus(), 30);
        }
      });
    };

    root.querySelectorAll('[data-color]').forEach((el) => {
      el.addEventListener('input', () => {
        const field = el.dataset.color;
        live((d) => { d[field] = el.value.toUpperCase(); d.preset = 'custom'; }, () => {
          const hexInput = root.querySelector(`[data-color-hex="${field}"]`);
          if (hexInput) hexInput.value = el.value.toUpperCase();
        });
      });
      el.addEventListener('change', render);
    });

    root.querySelectorAll('[data-color-hex]').forEach((el) => {
      el.addEventListener('change', () => {
        if (!/^#[0-9a-fA-F]{6}$/.test(el.value.trim())) {
          toast('Enter a hex color like #C8F135.', 'error');
          render();
          return;
        }
        commit((d) => { d[el.dataset.colorHex] = el.value.trim().toUpperCase(); d.preset = 'custom'; });
      });
    });

    root.querySelectorAll('[data-slider]').forEach((el) => {
      el.addEventListener('input', () => {
        const field = el.dataset.slider;
        const val = Number(el.value);
        const label = root.querySelector(`#lbl-${field}`);
        const suffix = field === 'fontScale' ? '%' : field === 'cornerRadius' || field === 'backgroundBlur' ? 'px' : '%';
        if (label) label.textContent = `${val}${suffix}`;
        el.style.setProperty('--pct', rangePct(val, Number(el.min), Number(el.max)));
        live((d) => { d[field] = field === 'fontScale' ? val / 100 : val; }, (applied) => {
          if (label) label.textContent = `${field === 'fontScale' ? Math.round(applied.fontScale * 100) : applied[field]}${suffix}`;
          if (field === 'backgroundDim') {
            const slider = root.querySelector('[data-slider="backgroundDim"]');
            if (slider) {
              const lo = Number(slider.min);
              const hi = Number(slider.max);
              const v = Math.max(lo, Math.min(hi, applied.backgroundDim));
              if (Number(slider.value) !== v) {
                slider.value = String(v);
                slider.style.setProperty('--pct', rangePct(v, lo, hi));
              }
              if (label) label.textContent = `${v}${suffix}`;
            }
          }
        });
      });
    });

    root.querySelectorAll('[data-density]').forEach((btn) => {
      btn.addEventListener('click', () => commit((d) => { d.density = btn.dataset.density; }));
    });
    root.querySelectorAll('[data-font]').forEach((btn) => {
      btn.addEventListener('click', () => commit((d) => { d.fontPairing = btn.dataset.font; d.preset = 'custom'; }));
    });
    root.querySelectorAll('[data-pattern]').forEach((btn) => {
      btn.addEventListener('click', () => commit((d) => { d.backgroundPattern = btn.dataset.pattern; d.preset = 'custom'; }));
    });

    root.querySelector('#cust-glow')?.addEventListener('change', (e) => {
      commit((d) => { d.glow = e.target.checked; });
    });
    root.querySelector('#cust-animations')?.addEventListener('change', (e) => {
      commit((d) => { d.animations = e.target.checked; });
    });
    root.querySelectorAll('[data-anim]').forEach((cb) => {
      cb.addEventListener('change', () => {
        commit((d) => { d[cb.dataset.anim] = cb.checked; });
        if (cb.dataset.anim === 'pauseWhenUnfocused') {
          document.body.classList.toggle('fx-unfocused', Boolean(cb.checked && !document.hasFocus()));
        }
      });
    });
    root.querySelector('#cust-adaptive')?.addEventListener('change', (e) => {
      commit((d) => { d.adaptiveBackground = e.target.checked; });
      toast(e.target.checked ? 'Colors now follow your background image.' : 'Colors use your own theme again.', 'ok');
    });

    root.querySelector('#cust-shuffle-wallpaper')?.addEventListener('click', async () => {
      const list = await loadWallpapers();
      const usable = list.filter((w) => w && w.path);
      if (usable.length === 0) { toast('No bundled wallpapers found.', 'warn'); return; }
      const cur = current().backgroundImagePath;
      const others = usable.filter((w) => w.path !== cur);
      const pool = others.length ? others : usable;
      const pick = pool[Math.floor(Math.random() * pool.length)];
      commit((d) => {
        d.backgroundImagePath = pick.path;
        d.backgroundDim = Math.max(25, d.backgroundDim);
      });
      toast(`${pick.name} wallpaper applied.`, 'ok');
    });

    root.querySelector('#cust-pick-image')?.addEventListener('click', async () => {
      const p = await invoke('dialog:pickImage');
      if (p) {
        commit((d) => {
          d.backgroundImagePath = p;
          d.backgroundDim = Math.max(25, d.backgroundDim);
        });
        toast('Background image applied.', 'ok');
      }
    });

    root.querySelector('#cust-clear-image')?.addEventListener('click', () => {
      commit((d) => { d.backgroundImagePath = ''; d.backgroundImageUrl = ''; });
      toast('Background image removed.', 'ok');
    });

    // --- Dashboard layout events ---
    const applyOrder = (d, orderedIds) => {
      const list = d.dashboardWidgets.slice().sort((a, b) => a.order - b.order);
      const byId = new Map(list.map((w) => [w.id, w]));
      const seen = new Set();
      const ordered = [];
      orderedIds.forEach((id) => {
        const w = byId.get(id);
        if (w && !seen.has(id)) { ordered.push(w); seen.add(id); }
      });
      list.forEach((w) => { if (!seen.has(w.id)) ordered.push(w); });
      ordered.forEach((w, i) => { w.order = i; });
      d.dashboardWidgets = ordered;
    };

    root.querySelectorAll('[data-w-span]').forEach((b) => b.addEventListener('click', () => {
      commit((d) => {
        const w = d.dashboardWidgets.find((x) => x.id === b.dataset.wSpan);
        if (w) w.span = Number(b.dataset.span) === 2 ? 2 : 1;
      });
    }));
    root.querySelectorAll('[data-w-vis]').forEach((cb) => cb.addEventListener('change', () => {
      commit((d) => {
        const w = d.dashboardWidgets.find((x) => x.id === cb.dataset.wVis);
        if (w) w.visible = cb.checked;
      });
    }));
    root.querySelectorAll('[data-w-hide]').forEach((b) => b.addEventListener('click', (e) => {
      e.stopPropagation();
      const label = (WIDGET_META[b.dataset.wHide] || {}).label || 'Widget';
      commit((d) => {
        const w = d.dashboardWidgets.find((x) => x.id === b.dataset.wHide);
        if (w) w.visible = false;
      });
      toast(`${label} hidden. Add it again with Add widget.`, 'info');
    }));
    root.querySelector('#cust-add-widget')?.addEventListener('click', () => openAddWidgetModal());
    root.querySelector('#cust-reset-layout')?.addEventListener('click', () => {
      commit((d) => {
        d.dashboardWidgets = DEFAULT_CUSTOMIZATION.dashboardWidgets.map((w) => ({ ...w }));
      });
      toast('Dashboard layout reset.', 'ok');
    });
    root.querySelector('#cust-open-dashboard')?.addEventListener('click', () => ctx.navigate('dashboard'));

    // --- Drag & drop (widget cards in the editor list) ---
    let dragSource = null;
    root.querySelectorAll('.widget-card[draggable="true"]').forEach((row) => {
      row.addEventListener('dragstart', (e) => {
        dragSource = row;
        row.classList.add('dragging');
        e.dataTransfer.effectAllowed = 'move';
        e.dataTransfer.setData('text/plain', row.dataset.widgetRow || '');
      });
      row.addEventListener('dragend', () => {
        row.classList.remove('dragging');
        root.querySelectorAll('.drag-over').forEach((el) => el.classList.remove('drag-over'));
        dragSource = null;
      });
      row.addEventListener('dragover', (e) => {
        if (!dragSource || dragSource.parentElement !== row.parentElement) return;
        e.preventDefault();
        row.classList.add('drag-over');
      });
      row.addEventListener('dragleave', () => row.classList.remove('drag-over'));
      row.addEventListener('drop', (e) => {
        e.preventDefault();
        row.classList.remove('drag-over');
        if (!dragSource || dragSource === row || dragSource.parentElement !== row.parentElement) return;
        const fromId = dragSource.dataset.widgetRow;
        const toId = row.dataset.widgetRow;
        dragSource = null;
        root.querySelectorAll('.widget-card').forEach((el) => el.classList.remove('dragging', 'drag-over'));
        if (!fromId || !toId || fromId === toId) return;
        commit((d) => {
          const ids = d.dashboardWidgets.slice().sort((a, b) => a.order - b.order).map((w) => w.id);
          const from = ids.indexOf(fromId);
          const to = ids.indexOf(toId);
          if (from < 0 || to < 0) return;
          ids.splice(from, 1);
          ids.splice(to, 0, fromId);
          applyOrder(d, ids);
        });
      });
    });

    // --- Drag & drop (widgets in the live preview, window-style) ---
    const previewGrid = root.querySelector('.dash-mock-grid');
    if (previewGrid) {
      let drag = null;
      const stopDrag = () => {
        if (!drag) return;
        window.removeEventListener('pointermove', onDragMove);
        window.removeEventListener('pointerup', onDragEnd);
        window.removeEventListener('pointercancel', onDragEnd);
        if (drag.ghost) drag.ghost.remove();
        drag.el.classList.remove('mock-drag-source');
        document.body.classList.remove('mock-dragging');
        const active = drag.active;
        const el = drag.el;
        const initial = drag.initialIds;
        drag = null;
        if (!active || !el.isConnected) return;
        const ids = [...previewGrid.querySelectorAll('.dash-mock-w')].map((n) => n.dataset.widgetId);
        if (ids.join('|') === initial.join('|')) return;
        const hiddenIds = current().dashboardWidgets
          .slice()
          .sort((a, b) => a.order - b.order)
          .filter((w) => !w.visible)
          .map((w) => w.id);
        commit((d) => applyOrder(d, [...ids, ...hiddenIds]));
      };
      const onDragMove = (e) => {
        if (!drag) return;
        if (!drag.el.isConnected) { stopDrag(); return; }
        if (!drag.active) {
          if (Math.hypot(e.clientX - drag.startX, e.clientY - drag.startY) < 6) return;
          drag.active = true;
          const rect = drag.el.getBoundingClientRect();
          const ghost = drag.el.cloneNode(true);
          ghost.classList.add('mock-drag-ghost');
          ghost.removeAttribute('data-widget-id');
          ghost.querySelector('.mock-hide-btn')?.remove();
          ghost.style.width = `${rect.width}px`;
          ghost.style.height = `${rect.height}px`;
          ghost.style.left = `${rect.left}px`;
          ghost.style.top = `${rect.top}px`;
          document.body.appendChild(ghost);
          drag.ghost = ghost;
          drag.offsetX = drag.startX - rect.left;
          drag.offsetY = drag.startY - rect.top;
          drag.el.classList.add('mock-drag-source');
          document.body.classList.add('mock-dragging');
        }
        e.preventDefault();
        drag.ghost.style.left = `${e.clientX - drag.offsetX}px`;
        drag.ghost.style.top = `${e.clientY - drag.offsetY}px`;
        const under = document.elementsFromPoint(e.clientX, e.clientY)
          .find((n) => n instanceof Element && n.classList.contains('dash-mock-w') && n !== drag.el);
        if (under && under.parentElement === previewGrid) {
          const r = under.getBoundingClientRect();
          const dStart = (e.clientX - r.left) ** 2 + (e.clientY - r.top) ** 2;
          const dEnd = (e.clientX - r.right) ** 2 + (e.clientY - r.bottom) ** 2;
          if (dStart < dEnd) previewGrid.insertBefore(drag.el, under);
          else previewGrid.insertBefore(drag.el, under.nextSibling);
        }
      };
      const onDragEnd = () => stopDrag();
      root.querySelectorAll('.dash-mock-w').forEach((el) => {
        el.addEventListener('pointerdown', (e) => {
          if (e.button !== 0 || e.target.closest('.mock-hide-btn')) return;
          const initialIds = [...previewGrid.querySelectorAll('.dash-mock-w')].map((n) => n.dataset.widgetId);
          drag = { el, startX: e.clientX, startY: e.clientY, active: false, ghost: null, offsetX: 0, offsetY: 0, initialIds };
          try { el.setPointerCapture(e.pointerId); } catch { }
          window.addEventListener('pointermove', onDragMove, { passive: false });
          window.addEventListener('pointerup', onDragEnd);
          window.addEventListener('pointercancel', onDragEnd);
        });
      });
    }

    // --- Export / Import / Reset ---
    root.querySelector('#cust-export')?.addEventListener('click', async () => {
      const r = await invoke('customization:export');
      if (r.ok) toast(`Theme exported to ${r.path}`, 'ok');
    });
    root.querySelector('#cust-import')?.addEventListener('click', async () => {
      try {
        const r = await invoke('customization:import');
        if (!r.ok) return;
        saveCustomization(r.customization);
        render();
        toast('Theme imported and applied.', 'ok');
      } catch (err) {
        toast(err.message, 'error');
      }
    });
    root.querySelector('#cust-reset')?.addEventListener('click', async () => {
      const defaults = await invoke('customization:reset');
      saveCustomization(defaults);
      render();
      toast('Customization reset to default.', 'ok');
    });
  };

  render();
  return () => document.removeEventListener('nexus:customization-status', listener);
}
