// Session notes: a small modal shared by the Sessions page and the quick-note shortcut.
import { invoke } from './bridge.js';
import { icon } from './icons.js';
import { openModal, toast } from './ui.js';

export function openAddNoteModal(sessionId, onSaved = null, ctx = null) {
  if (!sessionId) {
    toast('Select a session first.', 'warn');
    return;
  }
  let isLive = false;
  try { isLive = Boolean(ctx?.appState?.activeSession && String(ctx.appState.activeSession.id) === String(sessionId)); } catch { }

  openModal({
    title: 'Add Session Note',
    bodyHtml: `
      <div class="notice-bar">
        ${icon('info', 16)}
        <span>The note is saved with the current time and shown in this session's details and recap.${isLive ? '' : ' It is timed from the session start.'}</span>
      </div>
      <div class="field">
        <label class="field-label" for="note-text">Note</label>
        <textarea class="textarea" id="note-text" maxlength="500" rows="4" placeholder="For example: bad rotation on Game 2, hit my first 20-kill game…"></textarea>
        <div class="field-hint" style="margin-top:5px;display:flex;justify-content:space-between;gap:10px">
          <span>Up to 500 characters</span>
          <span id="note-count">0 / 500</span>
        </div>
      </div>
    `,
    footerHtml: `
      <button class="btn btn-ghost" id="note-cancel" type="button">Cancel</button>
      <button class="btn btn-primary" id="note-save" type="button">${icon('check', 14)}<span>Save Note</span></button>
    `,
    onMount: (el, close) => {
      const input = el.querySelector('#note-text');
      const count = el.querySelector('#note-count');
      const saveBtn = el.querySelector('#note-save');
      const paintCount = () => { if (count) count.textContent = `${input.value.length} / 500`; };
      input.addEventListener('input', paintCount);
      paintCount();
      el.querySelector('#note-cancel').addEventListener('click', close);

      const save = async () => {
        if (saveBtn.disabled) return;
        const text = input.value.trim();
        if (!text) {
          toast('Write a note first.', 'warn');
          input.focus();
          return;
        }
        saveBtn.disabled = true;
        try {
          const res = await invoke('notes:add', { sessionId, text });
          close();
          toast('Note saved.', 'ok');
          if (typeof onSaved === 'function') await onSaved(res?.note || null);
        } catch (err) {
          toast(err.message || 'Could not save the note.', 'error');
          saveBtn.disabled = false;
        }
      };
      saveBtn.addEventListener('click', save);
      input.addEventListener('keydown', (e) => {
        if ((e.ctrlKey || e.metaKey) && e.key === 'Enter') {
          e.preventDefault();
          save();
        }
      });
      setTimeout(() => input.focus(), 40);
    }
  });
}

export async function openQuickNoteModal(ctx) {
  let active = null;
  try { active = ctx?.appState?.activeSession || null; } catch { active = null; }
  if (!active?.id) {
    try {
      const dash = await invoke('dashboard:get');
      active = dash?.activeSession || null;
      if (active && ctx?.appState) ctx.appState.activeSession = active;
    } catch { }
  }
  if (!active?.id) {
    toast('Start or open a session before adding a note.', 'warn');
    return;
  }
  openAddNoteModal(active.id, async () => {
    try { await ctx?.refreshShellStatus?.(); } catch { }
    try {
      if (typeof ctx?.navigate === 'function') {
        const route = ctx?.appState?.route || 'sessions';
        ctx.navigate(route, route === 'sessions' ? { selectedId: active.id } : {});
      }
    } catch { }
  }, ctx);
}
