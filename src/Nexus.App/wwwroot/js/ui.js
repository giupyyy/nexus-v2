import { icon } from './icons.js';

export function esc(str) {
  return String(str ?? '')
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;')
    .replace(/'/g, '&#39;');
}

export function fmtBytes(bytes) {
  if (!bytes || bytes <= 0) return '0 B';
  const units = ['B', 'KB', 'MB', 'GB', 'TB'];
  let val = bytes;
  let i = 0;
  while (val >= 1024 && i < units.length - 1) {
    val /= 1024;
    i++;
  }
  return `${val.toFixed(i === 0 ? 0 : val >= 100 ? 0 : 1)} ${units[i]}`;
}

export function fmtKbps(kbps) {
  if (!kbps || kbps < 0) return '0 KB/s';
  if (kbps >= 1024) return `${(kbps / 1024).toFixed(1)} MB/s`;
  return `${Math.round(kbps)} KB/s`;
}

export function fmtDuration(sec) {
  if (sec === null || sec === undefined || Number.isNaN(sec) || sec <= 0) return '—';
  const s = Math.floor(sec);
  const h = Math.floor(s / 3600);
  const m = Math.floor((s % 3600) / 60);
  const r = s % 60;
  if (h > 0) return `${h}h ${String(m).padStart(2, '0')}m`;
  return `${m}m ${String(r).padStart(2, '0')}s`;
}

export function fmtElapsed(startedUtc) {
  if (!startedUtc) return '00:00:00';
  const ms = Math.max(0, Date.now() - new Date(startedUtc).getTime());
  const total = Math.floor(ms / 1000);
  const h = Math.floor(total / 3600);
  const m = Math.floor((total % 3600) / 60);
  const s = total % 60;
  return `${String(h).padStart(2, '0')}:${String(m).padStart(2, '0')}:${String(s).padStart(2, '0')}`;
}

export function fmtDate(iso) {
  if (!iso) return '—';
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return '—';
  return d.toLocaleDateString(undefined, { month: 'short', day: 'numeric', year: 'numeric' });
}

export function fmtDateTime(iso) {
  if (!iso) return '—';
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return '—';
  return d.toLocaleString(undefined, { month: 'short', day: 'numeric', hour: '2-digit', minute: '2-digit' });
}

export function fmtRelative(iso) {
  if (!iso) return '—';
  const diffSec = Math.floor((Date.now() - new Date(iso).getTime()) / 1000);
  if (diffSec < 45) return 'just now';
  if (diffSec < 3600) return `${Math.floor(diffSec / 60)}m ago`;
  if (diffSec < 86400) return `${Math.floor(diffSec / 3600)}h ago`;
  if (diffSec < 604800) return `${Math.floor(diffSec / 86400)}d ago`;
  return fmtDate(iso);
}

export function toast(message, level = 'info', action = null) {
  const root = document.getElementById('toast-root');
  if (!root) return;
  // A repeated message replaces the visible copy instead of stacking duplicates.
  for (const old of [...root.querySelectorAll('.toast')]) {
    if (old.dataset.message === String(message) && !old.querySelector('.toast-action')) old.remove();
  }
  const el = document.createElement('div');
  el.className = `toast ${level}`;
  el.dataset.message = String(message);
  const iconName = level === 'ok' ? 'check' : level === 'error' ? 'close' : 'info';
  const iconColor = level === 'ok' ? 'var(--ok)' : level === 'warn' ? 'var(--warn)' : level === 'error' ? 'var(--danger)' : 'var(--accent-cyan)';
  el.innerHTML = `<span style="color:${iconColor};display:flex;margin-top:1px">${icon(iconName, 15)}</span><span>${esc(message)}</span>`;
  if (action && typeof action.onClick === 'function') {
    const btn = document.createElement('button');
    btn.type = 'button';
    btn.className = 'toast-action';
    btn.textContent = action.label || 'Undo';
    btn.addEventListener('click', async () => {
      btn.disabled = true;
      try { await action.onClick(); } catch (err) { toast(err.message || 'Action failed.', 'error'); }
      el.remove();
    });
    el.appendChild(btn);
  }
  root.appendChild(el);
  setTimeout(() => {
    el.style.opacity = '0';
    el.style.transform = 'translateX(14px)';
    el.style.transition = 'opacity 0.2s, transform 0.2s';
    setTimeout(() => el.remove(), 220);
  }, action ? (action.durationMs || 12000) : 3400);
}

let modalLocked = false;
let lastModalFocus = null;

export function isModalLocked() { return modalLocked; }

export function openModal({ title, bodyHtml, footerHtml = '', size = '', onMount, dismissible = true }) {
  closeSelectMenu();
  try { if (document.activeElement instanceof HTMLElement) lastModalFocus = document.activeElement; } catch { lastModalFocus = null; }
  modalLocked = !dismissible;
  const backdrop = document.getElementById('modal-backdrop');
  const container = document.getElementById('modal-container');
  container.className = `modal-card ${size}`;
  container.innerHTML = `
    <div class="modal-header">
      <div class="modal-title">${esc(title)}</div>
      ${dismissible ? `<button class="icon-btn" id="modal-close-x" type="button" aria-label="Close">${icon('close', 16)}</button>` : ''}
    </div>
    <div class="modal-body">${bodyHtml}</div>
    ${footerHtml ? `<div class="modal-footer">${footerHtml}</div>` : ''}
  `;
  backdrop.classList.remove('hidden');
  container.setAttribute('tabindex', '-1');

  const close = () => { if (dismissible) closeModal(); };
  container.querySelector('#modal-close-x')?.addEventListener('click', close);
  backdrop.onclick = dismissible ? (e) => { if (e.target === backdrop) close(); } : null;

  if (typeof onMount === 'function') onMount(container, close);
  // Put keyboard focus inside the dialog: first text field, or the dialog itself.
  setTimeout(() => {
    if (!container.isConnected || document.getElementById('modal-backdrop')?.classList.contains('hidden')) return;
    const field = container.querySelector('.modal-body input:not([type="hidden"]):not([disabled]), .modal-body select:not([disabled]), .modal-body textarea:not([disabled])');
    if (field instanceof HTMLElement) { try { field.focus({ preventScroll: true }); } catch { } }
    else { try { container.focus({ preventScroll: true }); } catch { } }
  }, 30);
  return { container, close };
}

export function closeModal(force = false) {
  if (modalLocked && !force) return;
  modalLocked = false;
  closeSelectMenu();
  const backdrop = document.getElementById('modal-backdrop');
  const container = document.getElementById('modal-container');
  // Stop any playing video cleanly
  container.querySelectorAll('video').forEach((v) => { v.pause(); v.src = ''; });
  backdrop.classList.add('hidden');
  container.innerHTML = '';
  try {
    if (lastModalFocus && lastModalFocus.isConnected) lastModalFocus.focus({ preventScroll: true });
  } catch { }
  lastModalFocus = null;
}

// ---------- Custom dropdown for every <select> ----------
// Native select popups cannot be styled in WebView2 and show a raw grey menu.
// Each select stays in the DOM (same id, value and change event) behind a themed button + menu.

let selectMenuEl = null;
let selectMenuOwner = null;

export function closeSelectMenu() {
  if (selectMenuEl) { try { selectMenuEl.remove(); } catch { } }
  selectMenuEl = null;
  selectMenuOwner = null;
  document.querySelectorAll('.nx-select-btn[aria-expanded="true"]').forEach((b) => b.setAttribute('aria-expanded', 'false'));
}

function syncSelectButton(select) {
  const wrap = select.closest('.nx-select');
  if (!wrap) return;
  const btn = wrap.querySelector('.nx-select-btn');
  const label = wrap.querySelector('.nx-select-label');
  if (!btn || !label) return;
  const option = select.options[select.selectedIndex];
  label.textContent = option ? option.textContent : '';
  btn.disabled = select.disabled;
  btn.title = option ? option.textContent : '';
}

function placeSelectMenu(btn, menu) {
  const r = btn.getBoundingClientRect();
  const width = Math.max(r.width, 168);
  menu.style.width = `${width}px`;
  menu.style.left = `${Math.max(8, Math.min(r.left, window.innerWidth - width - 8))}px`;
  const menuH = Math.min(menu.scrollHeight, 300);
  const below = window.innerHeight - r.bottom - 10;
  const above = r.top - 10;
  let top;
  if (below >= menuH || below >= above) top = Math.min(r.bottom + 6, window.innerHeight - menuH - 8);
  else top = Math.max(8, r.top - menuH - 6);
  menu.style.top = `${top}px`;
}

function openSelectMenu(select, btn) {
  if (selectMenuOwner === select) { closeSelectMenu(); return; }
  closeSelectMenu();
  selectMenuOwner = select;
  const menu = document.createElement('div');
  menu.className = 'nx-menu';
  menu.setAttribute('role', 'listbox');
  const opts = Array.from(select.options);
  menu.innerHTML = opts.map((o, i) => `
    <button type="button" role="option" class="nx-option ${i === select.selectedIndex ? 'is-selected' : ''} ${o.disabled ? 'is-disabled' : ''}" data-index="${i}" ${o.disabled ? 'disabled' : ''}>
      <span class="nx-option-label">${esc(o.textContent)}</span>
      ${i === select.selectedIndex ? `<span class="nx-option-check">${icon('check', 13)}</span>` : ''}
    </button>`).join('');
  document.body.appendChild(menu);
  selectMenuEl = menu;
  placeSelectMenu(btn, menu);
  btn.setAttribute('aria-expanded', 'true');
  menu.querySelectorAll('.nx-option').forEach((optBtn) => {
    optBtn.addEventListener('click', () => {
      const idx = Number(optBtn.dataset.index);
      if (!Number.isFinite(idx) || idx === select.selectedIndex) { closeSelectMenu(); btn.focus(); return; }
      select.selectedIndex = idx;
      syncSelectButton(select);
      select.dispatchEvent(new Event('change', { bubbles: true }));
      closeSelectMenu();
      btn.focus();
    });
  });
  menu.addEventListener('keydown', (e) => {
    const options = Array.from(menu.querySelectorAll('.nx-option:not([disabled])'));
    const idx = options.indexOf(document.activeElement);
    if (e.key === 'ArrowDown') { e.preventDefault(); e.stopPropagation(); options[(idx + 1) % options.length]?.focus(); }
    else if (e.key === 'ArrowUp') { e.preventDefault(); e.stopPropagation(); options[(idx - 1 + options.length) % options.length]?.focus(); }
    else if (e.key === 'Home') { e.preventDefault(); e.stopPropagation(); options[0]?.focus(); }
    else if (e.key === 'End') { e.preventDefault(); e.stopPropagation(); options[options.length - 1]?.focus(); }
    else if (e.key === 'Tab') { e.preventDefault(); closeSelectMenu(); btn.focus(); }
  });
  const selected = menu.querySelector('.nx-option.is-selected') || menu.querySelector('.nx-option');
  if (selected) selected.focus({ preventScroll: true });
}

function enhanceSelect(select) {
  if (!(select instanceof HTMLSelectElement) || select.dataset.nxSelect === '1') return;
  select.dataset.nxSelect = '1';
  const wrap = document.createElement('div');
  wrap.className = 'nx-select';
  if (select.style.width) wrap.style.width = select.style.width;
  select.parentNode?.insertBefore(wrap, select);
  wrap.appendChild(select);
  select.classList.add('nx-native');
  select.setAttribute('tabindex', '-1');
  const btn = document.createElement('button');
  btn.type = 'button';
  btn.className = 'nx-select-btn';
  btn.setAttribute('aria-haspopup', 'listbox');
  btn.setAttribute('aria-expanded', 'false');
  btn.innerHTML = `<span class="nx-select-label"></span><span class="nx-select-chev">${icon('arrowDown', 13)}</span>`;
  wrap.appendChild(btn);
  btn.addEventListener('click', (e) => { e.stopPropagation(); openSelectMenu(select, btn); });
  btn.addEventListener('keydown', (e) => {
    if (e.key === 'ArrowDown' || e.key === 'ArrowUp' || e.key === 'Enter' || e.key === ' ') {
      e.preventDefault();
      openSelectMenu(select, btn);
    }
  });
  select.addEventListener('change', () => syncSelectButton(select));
  syncSelectButton(select);
}

export function enhanceSelects(rootNode = document) {
  if (rootNode instanceof HTMLSelectElement) enhanceSelect(rootNode);
  rootNode.querySelectorAll?.('select:not([data-nx-select])').forEach(enhanceSelect);
}

function startSelectObserver() {
  if (!document.body) return;
  enhanceSelects(document);
  const observer = new MutationObserver((mutations) => {
    for (const mutation of mutations) {
      for (const node of mutation.addedNodes) {
        if (!(node instanceof Element)) continue;
        if (node.matches('select')) enhanceSelect(node);
        node.querySelectorAll?.('select:not([data-nx-select])').forEach(enhanceSelect);
      }
    }
  });
  observer.observe(document.body, { childList: true, subtree: true });
  document.addEventListener('mousedown', (e) => {
    if (!selectMenuEl) return;
    if (selectMenuEl.contains(e.target)) return;
    if (e.target instanceof Element && e.target.closest('.nx-select-btn')) return;
    closeSelectMenu();
  });
  window.addEventListener('resize', closeSelectMenu);
  window.addEventListener('scroll', (e) => {
    if (selectMenuEl && e.target instanceof Node && selectMenuEl.contains(e.target)) return;
    closeSelectMenu();
  }, true);
  window.addEventListener('keydown', (e) => {
    if (e.key === 'Escape') {
      if (selectMenuEl) { closeSelectMenu(); e.preventDefault(); e.stopPropagation(); }
      return;
    }
    if (e.key === 'Tab') {
      // Keep keyboard focus inside an open modal.
      const backdrop = document.getElementById('modal-backdrop');
      const container = document.getElementById('modal-container');
      if (!backdrop || backdrop.classList.contains('hidden') || !container || selectMenuEl) return;
      const items = Array.from(container.querySelectorAll('button:not([disabled]), [href], input:not([disabled]), select:not([disabled]), textarea:not([disabled]), [tabindex]:not([tabindex="-1"])'))
        .filter((el) => el.offsetParent !== null);
      if (items.length === 0) { e.preventDefault(); container.focus(); return; }
      const first = items[0];
      const last = items[items.length - 1];
      const active = document.activeElement;
      if (e.shiftKey && (active === first || !container.contains(active))) { e.preventDefault(); last.focus(); }
      else if (!e.shiftKey && (active === last || !container.contains(active))) { e.preventDefault(); first.focus(); }
    }
  }, true);
}

if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', startSelectObserver);
else startSelectObserver();

// Adds click-to-sort on table headers that have a data-sort attribute.
// Use data-sort-type="num" for numeric columns (missing values stay last) and
// data-sort-value on a cell when its visible text is not sortable (dates, formatted numbers).
export function makeTableSortable(table) {
  if (!table || table.dataset.sortReady === '1') return;
  table.dataset.sortReady = '1';
  const ths = [...table.querySelectorAll('thead th')];
  const toNum = (v) => {
    if (v === null || v === undefined || v === '' || v === '—' || v === 'N/A') return null;
    const n = Number(String(v).replace(/[%,#\s]/g, ''));
    return Number.isFinite(n) ? n : null;
  };
  const cellVal = (tr, idx) => {
    const td = tr.children[idx];
    if (!td) return '';
    return td.dataset.sortValue !== undefined ? td.dataset.sortValue : td.textContent.trim();
  };
  let sortIdx = -1;
  let dir = 1;
  ths.forEach((th, idx) => {
    if (!th.dataset.sort) return;
    th.classList.add('sortable');
    th.title = 'Click to sort';
    th.addEventListener('click', () => {
      if (sortIdx === idx) dir = -dir; else { sortIdx = idx; dir = 1; }
      ths.forEach((x) => x.classList.remove('sort-asc', 'sort-desc'));
      th.classList.add(dir === 1 ? 'sort-asc' : 'sort-desc');
      const tbody = table.querySelector('tbody');
      if (!tbody) return;
      const rows = [...tbody.querySelectorAll('tr')].filter((r) => r.children.length > 1);
      const numeric = th.dataset.sortType === 'num';
      rows.sort((a, b) => {
        const va = cellVal(a, idx), vb = cellVal(b, idx);
        if (numeric) {
          const na = toNum(va), nb = toNum(vb);
          if (na === null && nb === null) return 0;
          if (na === null) return 1;
          if (nb === null) return -1;
          return (na - nb) * dir;
        }
        return String(va).localeCompare(String(vb), undefined, { numeric: true, sensitivity: 'base' }) * dir;
      });
      rows.forEach((r) => tbody.appendChild(r));
    });
  });
}

export function emptyState({ iconName, title, desc, actionHtml = '' }) {
  return `
    <div class="empty-state">
      <div class="empty-icon">${icon(iconName, 20)}</div>
      <div class="empty-title">${esc(title)}</div>
      <div class="empty-desc">${esc(desc)}</div>
      ${actionHtml ? `<div style="margin-top:6px">${actionHtml}</div>` : ''}
    </div>
  `;
}
