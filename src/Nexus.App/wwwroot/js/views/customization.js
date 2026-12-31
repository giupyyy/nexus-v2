import { invoke } from '../bridge.js';
import { icon } from '../icons.js';
import { esc, toast, openModal } from '../ui.js';
import { appState, saveCustomization, NAV_ITEMS } from '../app.js';
import { PRESETS, FONT_PAIRINGS, PATTERNS, WIDGET_META, sanitizeCustomization, loadMyThemes, saveMyTheme, deleteMyTheme } from '../customization.js';

let activeTab = 'appearance';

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
            <div class="card-sub">Accent, secondary accent, background and card colors — text contrast and accent readability are adjusted automatically.</div>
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
          <div class="slider-field">
            <div class="slider-head"><span>Font Size</span><span class="mono" id="lbl-fontScale">${Math.round(c.fontScale * 100)}%</span></div>
            <input class="cust-range" type="range" min="85" max="130" step="1" data-slider="fontScale" value="${Math.round(c.fontScale * 100)}" />
          </div>
          <div class="slider-field">
            <div class="slider-head"><span>Corner Radius</span><span class="mono" id="lbl-cornerRadius">${c.cornerRadius}px</span></div>
            <input class="cust-range" type="range" min="0" max="22" step="1" data-slider="cornerRadius" value="${c.cornerRadius}" />
          </div>
          <div class="slider-field">
            <div class="slider-head"><span>Card Transparency</span><span class="mono" id="lbl-transparency">${c.transparency}%</span></div>
            <input class="cust-range" type="range" min="0" max="35" step="1" data-slider="transparency" value="${c.transparency}" />
          </div>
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
        <div class="toggle-row">
          <div>
            <div style="font-weight:600">Accent Glow</div>
            <div style="font-size:11.5px;color:var(--text-muted)">Adds a soft glow to primary buttons, active nav items and cards.</div>
          </div>
          <label class="switch"><input type="checkbox" id="cust-glow" ${c.glow ? 'checked' : ''} /><span class="switch-track"></span></label>
        </div>
        <div class="toggle-row">
          <div>
            <div style="font-weight:600">Animations</div>
            <div style="font-size:11.5px;color:var(--text-muted)">Smooth view transitions, pulsing live indicators and hover motion.</div>
          </div>
          <label class="switch"><input type="checkbox" id="cust-animations" ${c.animations ? 'checked' : ''} /><span class="switch-track"></span></label>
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
            <div class="card-sub">Sample interface using your current colors, fonts, radius and pattern.</div>
          </div>
        </div>
        <div class="theme-preview">
          <div class="tp-side">
            <div class="tp-brand"><img src="assets/nexus-icon-64.png" alt="" width="18" height="18" /><span>NEXUS</span></div>
            <div class="tp-nav active"></div>
            <div class="tp-nav"></div>
            <div class="tp-nav"></div>
          </div>
          <div class="tp-main">
            <div class="row-between" style="margin-bottom:10px">
              <strong style="font-family:var(--font-display);font-size:15px">Dashboard</strong>
              <span class="badge badge-volt">LIVE</span>
            </div>
            <div class="tp-card">
              <div class="tp-label">Weekly Goals</div>
              <div class="row-between" style="margin-bottom:6px"><span style="font-size:11px;color:var(--text-secondary)">Eliminations</span><span class="mono" style="font-size:11px;color:var(--accent)">38 / 50</span></div>
              <div class="bar-track"><div class="bar-fill volt" style="width:76%"></div></div>
            </div>
            <div class="row-wrap" style="margin-top:10px">
              <button class="btn btn-primary btn-sm tp-preview-btn" type="button" tabindex="-1">Primary Action</button>
              <button class="btn btn-sm tp-preview-btn" type="button" tabindex="-1">Secondary</button>
              <span class="badge badge-cyan">Cyan</span>
            </div>
          </div>
        </div>
      </section>

      <section class="card stack-12">
        <div class="card-header" style="margin-bottom:2px">
          <div>
            <div class="card-title">${icon('image', 15)}<span>Background Image</span></div>
            <div class="card-sub">Your image is read-only — NEXUS never modifies or deletes it. A minimum 25% dim is enforced when an image is active so text stays legible.</div>
          </div>
          <div class="row-wrap">
            <button class="btn btn-sm" id="cust-pick-image" type="button">${icon('upload', 14)}<span>${c.backgroundImagePath ? 'Change Image' : 'Choose Image'}</span></button>
            ${c.backgroundImagePath ? `<button class="btn btn-sm btn-danger" id="cust-clear-image" type="button">${icon('trash', 14)}<span>Remove</span></button>` : ''}
          </div>
        </div>
        <div>
          <div class="field-label" style="margin-bottom:6px">Wallpaper Gallery</div>
          <div class="wallpaper-grid" id="cust-wallpapers"><div class="field-hint">Loading wallpapers…</div></div>
        </div>
        ${c.backgroundImagePath
          ? `<div class="mono" style="font-size:11.5px;color:var(--text-muted);white-space:nowrap;overflow:hidden;text-overflow:ellipsis">${esc(c.backgroundImagePath)}</div>`
          : `<div style="font-size:12px;color:var(--text-muted)">No background image selected.</div>`}
        <div class="form-grid-2">
          <div class="slider-field">
            <div class="slider-head"><span>Image Dim</span><span class="mono" id="lbl-backgroundDim">${c.backgroundDim}%</span></div>
            <input class="cust-range" type="range" min="0" max="90" step="1" data-slider="backgroundDim" value="${c.backgroundDim}" />
          </div>
          <div class="slider-field">
            <div class="slider-head"><span>Image Blur</span><span class="mono" id="lbl-backgroundBlur">${c.backgroundBlur}px</span></div>
            <input class="cust-range" type="range" min="0" max="24" step="1" data-slider="backgroundBlur" value="${c.backgroundBlur}" />
          </div>
        </div>
        <div class="toggle-row">
          <div>
            <div style="font-weight:600">Match colors to background image</div>
            <div style="font-size:11.5px;color:var(--text-muted)">Picks the main colors of your image for accents and glass surfaces, and keeps the image clear (at most 24% dim) so it stays visible behind the interface.</div>
          </div>
          <label class="switch" title="Match colors to background image"><input type="checkbox" id="cust-adaptive" ${c.adaptiveBackground ? 'checked' : ''} ${c.backgroundImagePath ? '' : 'disabled'} /><span class="switch-track"></span></label>
        </div>
        ${!c.backgroundImagePath ? '<div class="field-hint">Choose a background image first to turn on adaptive colors.</div>' : ''}
      </section>
    </div>`;
  };

  const renderLayout = (c) => {
    const widgets = c.dashboardWidgets.slice().sort((a, b) => a.order - b.order);
    return `
      <div class="stack-16">
        <section class="card stack-12">
          <div class="card-header" style="margin-bottom:2px">
            <div>
              <div class="card-title">${icon('layout', 15)}<span>Dashboard Widgets</span></div>
              <div class="card-sub">Drag to reorder, toggle full/half width, or hide widgets you don't need. Changes apply live on your Dashboard.</div>
            </div>
            <button class="btn btn-sm btn-ghost" type="button" id="cust-open-dashboard">${icon('dashboard', 14)}<span>View Dashboard</span></button>
          </div>
          <div class="stack-8" id="widget-list">
            ${widgets.map((w, i) => {
              const meta = WIDGET_META[w.id] || { label: w.id, desc: '' };
              const disabledClips = w.id === 'recentClips' && !appState.clipsEnabled;
              return `
                <div class="layout-row" draggable="true" data-widget-row="${w.id}" data-idx="${i}">
                  <span class="drag-handle" title="Drag to reorder">${icon('grip', 15)}</span>
                  <div style="min-width:0;flex:1">
                    <div class="layout-name">${esc(meta.label)} ${disabledClips ? '<span class="badge" style="margin-left:6px">Clips off</span>' : ''}</div>
                    <div class="layout-hint">${esc(meta.desc)}</div>
                  </div>
                  <div class="layout-actions">
                    <button class="icon-btn" data-w-up="${i}" type="button" title="Move up" ${i === 0 ? 'disabled' : ''}>${icon('arrowUp', 14)}</button>
                    <button class="icon-btn" data-w-down="${i}" type="button" title="Move down" ${i === widgets.length - 1 ? 'disabled' : ''}>${icon('arrowDown', 14)}</button>
                    <button class="btn btn-xs" data-w-span="${w.id}" type="button" title="Toggle widget width">${w.span === 2 ? 'Full' : 'Half'}</button>
                    <button class="btn btn-xs ${w.visible ? '' : 'btn-ghost'}" data-w-vis="${w.id}" type="button" title="Show / hide widget">${icon(w.visible ? 'eye' : 'eyeOff', 13)}</button>
                  </div>
                </div>`;
            }).join('')}
          </div>
        </section>

        <section class="card stack-12">
          <div class="card-title">${icon('sparkles', 15)}<span>Live Layout Preview</span></div>
          <div class="mini-preview">
            ${widgets.filter((w) => w.visible).map((w) => `
              <div class="mini-widget span-${w.span}" style="opacity:${w.id === 'recentClips' && !appState.clipsEnabled ? 0.45 : 1}">
                ${icon((WIDGET_META[w.id] && WIDGET_META[w.id].icon) || 'layout', 13)}
                <span>${esc((WIDGET_META[w.id] || {}).label || w.id)}</span>
              </div>
            `).join('')}
          </div>
        </section>
      </div>`;
  };

  const renderSidebar = (c) => {
    const items = c.sidebarOrder.filter((id) => id !== 'info').map((id) => NAV_ITEMS.find((n) => n.id === id)).filter(Boolean);
    return `
      <div class="stack-16">
        <section class="card stack-12">
          <div class="card-header" style="margin-bottom:2px">
            <div>
              <div class="card-title">${icon('layout', 15)}<span>Sidebar Order &amp; Visibility</span></div>
              <div class="card-sub">Reorder or hide navigation entries. Settings is always visible, and Info is pinned at the very bottom of the sidebar.</div>
            </div>
          </div>
          <div class="stack-8">
            ${items.map((item, i) => {
              const hidden = c.hiddenNav.includes(item.id);
              const clipsOff = item.id === 'clips' && !appState.clipsEnabled;
              return `
                <div class="layout-row" draggable="true" data-nav-row="${item.id}" data-idx="${i}">
                  <span class="drag-handle" title="Drag to reorder">${icon('grip', 15)}</span>
                  <span style="color:var(--text-secondary)">${icon(item.icon, 15)}</span>
                  <div style="min-width:0;flex:1">
                    <div class="layout-name">${esc(item.label)}
                      ${item.locked ? '<span class="badge badge-ok" style="margin-left:6px">Always visible</span>' : ''}
                      ${clipsOff ? '<span class="badge" style="margin-left:6px">Enable clips in Settings</span>' : ''}
                    </div>
                    <div class="layout-hint">${esc(item.subtitle)}</div>
                  </div>
                  <div class="layout-actions">
                    <button class="icon-btn" data-n-up="${i}" type="button" title="Move up" ${i === 0 ? 'disabled' : ''}>${icon('arrowUp', 14)}</button>
                    <button class="icon-btn" data-n-down="${i}" type="button" title="Move down" ${i === items.length - 1 ? 'disabled' : ''}>${icon('arrowDown', 14)}</button>
                    ${item.locked
                      ? `<span class="icon-btn" style="opacity:0.4;cursor:not-allowed" title="Settings cannot be hidden">${icon('lock', 14)}</span>`
                      : `<button class="btn btn-xs ${hidden ? '' : 'btn-ghost'}" data-n-vis="${item.id}" type="button" title="Show / hide">${icon(hidden ? 'eyeOff' : 'eye', 13)}</button>`}
                  </div>
                </div>`;
            }).join('')}
          </div>
        </section>

        <section class="card stack-12">
          <div class="toggle-row">
            <div>
              <div style="font-weight:600">Collapse sidebar by default</div>
              <div style="font-size:11.5px;color:var(--text-muted)">Compact icon rail with tooltips. You can also toggle this from the sidebar header at any time.</div>
            </div>
            <label class="switch"><input type="checkbox" id="cust-collapse" ${c.sidebarCollapsed ? 'checked' : ''} /><span class="switch-track"></span></label>
          </div>
        </section>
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

  const paintWallpapers = async () => {
    const holder = root.querySelector('#cust-wallpapers');
    if (!holder) return;
    try {
      const res = await invoke('wallpapers:list');
      const list = res?.wallpapers || [];
      const currentPath = root.querySelector('#cust-wallpapers') ? current().backgroundImagePath : '';
      if (list.length === 0) { holder.innerHTML = '<div class="field-hint">No bundled wallpapers found.</div>'; return; }
      holder.innerHTML = list.map((w) => `
        <button class="wallpaper-card ${currentPath && currentPath === w.path ? 'active' : ''}" type="button" data-wallpaper="${esc(w.path)}" title="${esc(w.name)}">
          <img src="${esc(w.previewUrl)}" alt="" loading="lazy" />
          <span>${esc(w.name)}</span>
        </button>`).join('');
      holder.querySelectorAll('[data-wallpaper]').forEach((btn) => {
        btn.addEventListener('click', () => {
          commit((d) => {
            d.backgroundImagePath = btn.dataset.wallpaper;
            d.backgroundImageUrl = 'https://nexus-media.local/bg';
            d.backgroundDim = Math.max(25, d.backgroundDim);
          });
          toast('Wallpaper applied.', 'ok');
        });
      });
    } catch {
      holder.innerHTML = '';
    }
  };

  const render = () => {
    const c = current();
    root.innerHTML = `
      <div class="stack-16">
        <div class="cust-header">
          <div>
            <h2 style="font-family:var(--font-display);font-size:20px;font-weight:700">Customization Studio</h2>
            <div style="font-size:12.5px;color:var(--text-muted)">Make NEXUS yours — every change previews live and saves automatically.</div>
          </div>
          ${statusHtml()}
        </div>

        <div class="cust-tabs">
          ${[
            ['appearance', 'palette', 'Appearance'],
            ['layout', 'layout', 'Dashboard Layout'],
            ['sidebar', 'sessions', 'Sidebar'],
            ['data', 'download', 'Export & Reset']
          ].map(([id, ic, label]) => `
            <button class="cust-tab ${activeTab === id ? 'active' : ''}" type="button" data-tab="${id}">${icon(ic, 15)}<span>${label}</span></button>
          `).join('')}
        </div>

        ${activeTab === 'appearance' ? renderAppearance(c) : ''}
        ${activeTab === 'layout' ? renderLayout(c) : ''}
        ${activeTab === 'sidebar' ? renderSidebar(c) : ''}
        ${activeTab === 'data' ? renderData() : ''}
      </div>`;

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
    root.querySelector('#cust-save-theme')?.addEventListener('click', () => {
      openSaveThemeModal();
    });
    root.querySelectorAll('[data-my-theme]').forEach((card) => {
      card.addEventListener('click', (e) => {
        if (e.target.closest('[data-del-theme]')) return;
        const theme = loadMyThemes().find((t) => t.id === card.dataset.myTheme);
        if (!theme) return;
        commit((d) => {
          Object.assign(d, JSON.parse(JSON.stringify(theme.data)));
          d.preset = 'custom';
          d.backgroundImagePath = current().backgroundImagePath;
          d.backgroundImageUrl = current().backgroundImageUrl;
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
          <div class="field-hint">Saves colors, fonts, pattern, glow, radius, density, transparency and sidebar layout on this PC. Saving with an existing name replaces it.</div>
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
        live((d) => { d[field] = field === 'fontScale' ? val / 100 : val; }, (applied) => {
          if (label) label.textContent = `${field === 'fontScale' ? Math.round(applied.fontScale * 100) : applied[field]}${suffix}`;
          if (field === 'backgroundDim') {
            const slider = root.querySelector('[data-slider="backgroundDim"]');
            if (slider && Number(slider.value) !== applied.backgroundDim) slider.value = String(applied.backgroundDim);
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

    root.querySelector('#cust-pick-image')?.addEventListener('click', async () => {
      const p = await invoke('dialog:pickImage');
      if (p) {
        commit((d) => {
          d.backgroundImagePath = p;
          d.backgroundImageUrl = 'https://nexus-media.local/bg';
          d.backgroundDim = Math.max(25, d.backgroundDim);
          d.preset = d.preset === 'custom' ? 'custom' : d.preset;
        });
        toast('Background image applied.', 'ok');
      }
    });

    root.querySelector('#cust-clear-image')?.addEventListener('click', () => {
      commit((d) => { d.backgroundImagePath = ''; d.backgroundImageUrl = ''; });
      toast('Background image removed.', 'ok');
    });

    // --- Dashboard layout events ---
    const moveWidget = (idx, delta) => commit((d) => {
      const list = d.dashboardWidgets.slice().sort((a, b) => a.order - b.order);
      const target = idx + delta;
      if (target < 0 || target >= list.length) return;
      [list[idx], list[target]] = [list[target], list[idx]];
      list.forEach((w, i) => { w.order = i; });
      d.dashboardWidgets = list;
    });

    root.querySelectorAll('[data-w-up]').forEach((b) => b.addEventListener('click', () => moveWidget(Number(b.dataset.wUp), -1)));
    root.querySelectorAll('[data-w-down]').forEach((b) => b.addEventListener('click', () => moveWidget(Number(b.dataset.wDown), 1)));
    root.querySelectorAll('[data-w-span]').forEach((b) => b.addEventListener('click', () => {
      commit((d) => {
        const w = d.dashboardWidgets.find((x) => x.id === b.dataset.wSpan);
        if (w) w.span = w.span === 2 ? 1 : 2;
      });
    }));
    root.querySelectorAll('[data-w-vis]').forEach((b) => b.addEventListener('click', () => {
      commit((d) => {
        const w = d.dashboardWidgets.find((x) => x.id === b.dataset.wVis);
        if (w) w.visible = !w.visible;
      });
    }));
    root.querySelector('#cust-open-dashboard')?.addEventListener('click', () => ctx.navigate('dashboard'));

    // --- Sidebar events ---
    const moveNav = (idx, delta) => commit((d) => {
      const target = idx + delta;
      if (target < 0 || target >= d.sidebarOrder.length) return;
      [d.sidebarOrder[idx], d.sidebarOrder[target]] = [d.sidebarOrder[target], d.sidebarOrder[idx]];
    });

    root.querySelectorAll('[data-n-up]').forEach((b) => b.addEventListener('click', () => moveNav(Number(b.dataset.nUp), -1)));
    root.querySelectorAll('[data-n-down]').forEach((b) => b.addEventListener('click', () => moveNav(Number(b.dataset.nDown), 1)));
    root.querySelectorAll('[data-n-vis]').forEach((b) => b.addEventListener('click', () => {
      const id = b.dataset.nVis;
      if (id === 'settings') return;
      commit((d) => {
        d.hiddenNav = d.hiddenNav.includes(id) ? d.hiddenNav.filter((x) => x !== id) : [...d.hiddenNav, id];
      });
    }));
    root.querySelector('#cust-collapse')?.addEventListener('change', (e) => {
      commit((d) => { d.sidebarCollapsed = e.target.checked; });
    });

    // --- Drag & drop (widgets + sidebar) ---
    let dragSource = null;
    root.querySelectorAll('[draggable="true"]').forEach((row) => {
      row.addEventListener('dragstart', (e) => {
        dragSource = row;
        row.classList.add('dragging');
        e.dataTransfer.effectAllowed = 'move';
        e.dataTransfer.setData('text/plain', row.dataset.idx || '');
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
        const from = Number(dragSource.dataset.idx);
        const to = Number(row.dataset.idx);
        if (row.dataset.widgetRow) {
          commit((d) => {
            const list = d.dashboardWidgets.slice().sort((a, b) => a.order - b.order);
            const [moved] = list.splice(from, 1);
            list.splice(to, 0, moved);
            list.forEach((w, i) => { w.order = i; });
            d.dashboardWidgets = list;
          });
        } else if (row.dataset.navRow) {
          commit((d) => {
            const [moved] = d.sidebarOrder.splice(from, 1);
            d.sidebarOrder.splice(to, 0, moved);
          });
        }
      });
    });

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
