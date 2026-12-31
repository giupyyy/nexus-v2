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
  const el = document.createElement('div');
  el.className = `toast ${level}`;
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

export function openModal({ title, bodyHtml, footerHtml = '', size = '', onMount }) {
  const backdrop = document.getElementById('modal-backdrop');
  const container = document.getElementById('modal-container');
  container.className = `modal-card ${size}`;
  container.innerHTML = `
    <div class="modal-header">
      <div class="modal-title">${esc(title)}</div>
      <button class="icon-btn" id="modal-close-x" type="button" aria-label="Close">${icon('close', 16)}</button>
    </div>
    <div class="modal-body">${bodyHtml}</div>
    ${footerHtml ? `<div class="modal-footer">${footerHtml}</div>` : ''}
  `;
  backdrop.classList.remove('hidden');

  const close = () => closeModal();
  container.querySelector('#modal-close-x')?.addEventListener('click', close);
  backdrop.onclick = (e) => { if (e.target === backdrop) close(); };

  if (typeof onMount === 'function') onMount(container, close);
  return { container, close };
}

export function closeModal() {
  const backdrop = document.getElementById('modal-backdrop');
  const container = document.getElementById('modal-container');
  // Stop any playing video cleanly
  container.querySelectorAll('video').forEach((v) => { v.pause(); v.src = ''; });
  backdrop.classList.add('hidden');
  container.innerHTML = '';
}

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
