// Session recap shown right after a session stops: totals, best match, replay names and sharing.
import { invoke } from './bridge.js';
import { icon } from './icons.js';
import { esc, fmtDateTime, fmtDuration, fmtRelative, toast, openModal } from './ui.js';
import { openSessionShareModal } from './share.js';
import { openClipPlayerModal } from './views/clips.js';

const GAME_NAMES = {
  fortnite: 'Fortnite', valorant: 'Valorant', cs2: 'Counter-Strike 2', lol: 'League of Legends',
  dota2: 'Dota 2', pubg: 'PUBG: Battlegrounds', rocketleague: 'Rocket League', general: 'Any game'
};
const gameLabel = (id) => GAME_NAMES[id] || (id ? String(id) : 'Game');
const fmtOffset = (sec) => {
  const total = Math.max(0, Math.round(Number(sec) || 0));
  const h = Math.floor(total / 3600);
  const m = Math.floor((total % 3600) / 60);
  const s = total % 60;
  const mm = String(m).padStart(2, '0');
  const ss = String(s).padStart(2, '0');
  return h > 0 ? `${h}:${mm}:${ss}` : `${mm}:${ss}`;
};

export async function showSessionRecap(sessionId, ctx) {
  if (!sessionId) return;
  let recap = null;
  try {
    recap = await invoke('sessions:recap', { id: sessionId });
  } catch (err) {
    toast(err.message || 'Could not load the session recap.', 'warn');
    return;
  }
  if (!recap?.session) return;
  const s = recap.session;
  const t = recap.totals || {};
  const replays = Array.isArray(recap.replays) ? recap.replays : [];
  const clips = Array.isArray(recap.clips) ? recap.clips : [];
  const best = recap.bestMatch;
  let notes = [];
  try {
    const notesRes = await invoke('notes:list', { sessionId });
    notes = Array.isArray(notesRes?.notes) ? notesRes.notes : [];
  } catch { }

  openModal({
    title: 'Session Recap',
    size: 'wide',
    bodyHtml: `
      <div class="stack-12" id="recap-modal">
        <div class="row-between" style="flex-wrap:wrap;gap:10px">
          <div>
            <div class="eyebrow">Session complete</div>
            <h3 style="font-family:var(--font-display);font-size:22px;font-weight:700;margin:4px 0 2px">${esc(s.name)}</h3>
            <div class="card-sub">${fmtDateTime(s.startedAtUtc)} · ${esc(s.mode || 'No mode')} · ${esc(gameLabel(s.game))}</div>
          </div>
          <span class="badge badge-volt">${icon('check', 11)} SAVED</span>
        </div>
        <div class="row-wrap">
          <span class="stat-chip">Games <strong>${t.games ?? 0}</strong></span>
          <span class="stat-chip">Wins <strong>${t.wins ?? 0}</strong></span>
          <span class="stat-chip">Losses <strong>${t.losses ?? 0}</strong></span>
          <span class="stat-chip">Kills <strong>${t.kills ?? 0}</strong></span>
          <span class="stat-chip">Deaths <strong>${t.deaths ?? 0}</strong></span>
          <span class="stat-chip">Assists <strong>${t.assists ?? 0}</strong></span>
          <span class="stat-chip">K/D <strong>${t.kd !== null && t.kd !== undefined ? Number(t.kd).toFixed(2) : '—'}</strong></span>
          ${t.playedSeconds ? `<span class="stat-chip">Play time <strong>${esc(fmtDuration(t.playedSeconds))}</strong></span>` : ''}
          ${clips.length ? `<span class="stat-chip">Clips <strong>${clips.length}</strong></span>` : ''}
        </div>
        ${best ? `
          <div class="notice-bar">
            ${icon('star', 16)}
            <span><strong>Best match:</strong> ${esc(best.title)} · ${esc(best.result)} · ${esc(best.line)}</span>
          </div>` : ''}
        <div>
          <div class="card-title" style="margin-bottom:6px">${icon('info', 14)}<span>Session notes (${notes.length})</span></div>
          ${notes.length === 0
            ? `<div class="mini-empty">${icon('info', 15)}<span>No notes were added during this session.</span></div>`
            : `<div class="data-list" style="max-height:170px;overflow:auto" id="recap-notes">
                ${notes.map((n) => `
                  <div class="data-row" style="padding:8px 10px">
                    <div class="data-row-main">
                      <div class="data-row-title" style="font-size:12px">
                        <span class="mono" style="color:var(--accent-cyan);margin-right:8px">+${esc(fmtOffset(n.offsetSeconds))}</span>${esc(n.text || '')}
                      </div>
                      ${(n.nearestMatchLabel || n.nearestClipLabel) ? `<div class="card-sub" style="font-size:11px">Near ${esc(n.nearestMatchLabel || n.nearestClipLabel)}</div>` : ''}
                    </div>
                  </div>`).join('')}
              </div>`}
        </div>
        <div>
          <div class="card-title" style="margin-bottom:6px">${icon('clips', 14)}<span>Linked clips (${clips.length})</span></div>
          ${clips.length === 0
            ? `<div class="mini-empty">${icon('info', 15)}<span>No clips linked to this session yet. Clips link here automatically when their time overlaps a replay or session time.</span></div>`
            : `<div class="data-list" style="max-height:190px;overflow:auto" id="recap-clips">
                ${clips.map((c) => {
                  const when = c.recordedAtUtc || c.modifiedAtUtc || c.createdAtUtc || '';
                  const length = Number(c.durationSeconds) > 0 ? fmtDuration(c.durationSeconds) : '';
                  return `
                  <div class="data-row" style="padding:8px 10px">
                    <div class="data-row-main">
                      <div class="data-row-title" style="font-size:12px">${esc(c.fileName)}</div>
                      <div class="data-row-sub">${esc(fmtDateTime(when))}${length ? ` · ${esc(length)}` : ''}${c.matchLabel || c.trackedMatchLabel ? ` · ${esc(c.matchLabel || c.trackedMatchLabel)}` : when ? ` · ${esc(fmtRelative(when))}` : ''}</div>
                    </div>
                    <button class="btn btn-sm recap-play-clip" type="button" data-id="${esc(c.id)}">${icon('play', 13)}<span>Play</span></button>
                  </div>`;
                }).join('')}
              </div>`}
        </div>
        <div>
          <div class="card-title" style="margin-bottom:6px">${icon('folder', 14)}<span>Replay files (${replays.length})</span></div>
          ${replays.length === 0
            ? `<div class="mini-empty">${icon('info', 15)}<span>No archived replay files in this session.</span></div>`
            : `<div class="data-list" style="max-height:210px;overflow:auto" id="recap-replays">
                ${replays.map((r) => `
                  <div class="data-row" style="padding:8px 10px">
                    <div class="data-row-main">
                      <div class="data-row-title" style="font-size:12px">${esc(r.label)} ${r.exists ? '' : '<span class="badge badge-warn">Missing file</span>'}</div>
                      <div class="mono" style="font-size:11px;color:var(--text-muted);white-space:nowrap;overflow:hidden;text-overflow:ellipsis" title="${esc(r.fileName || '')}">${esc(r.fileName || '')}</div>
                    </div>
                    ${r.exists ? `<button class="btn btn-sm recap-open-replay" type="button" data-path="${esc(r.path || '')}" title="Open this replay in its Windows app">${icon('play', 13)}<span>Open</span></button>` : ''}
                  </div>`).join('')}
              </div>`}
        </div>
        <div class="mono" style="font-size:11px;color:var(--text-muted);white-space:nowrap;overflow:hidden;text-overflow:ellipsis" title="${esc(recap.archiveFolder || '')}">Folder: ${esc(recap.archiveFolder || '—')}</div>
      </div>
    `,
    footerHtml: `
      <button class="btn btn-ghost" id="recap-close" type="button">Close</button>
      <button class="btn" id="recap-open-folder" type="button">${icon('folder', 14)}<span>Open Folder</span></button>
      <button class="btn btn-primary" id="recap-share" type="button">${icon('share', 14)}<span>Share Image</span></button>
    `,
    onMount: (el, close) => {
      el.querySelector('#recap-close').addEventListener('click', close);
      el.querySelectorAll('.recap-open-replay').forEach((btn) => {
        btn.addEventListener('click', async () => {
          const path = btn.dataset.path || '';
          if (!path) return;
          try { await invoke('replays:open', { path }); }
          catch (err) { toast(err.message || 'Could not open the replay file.', 'warn'); }
        });
      });
      el.querySelectorAll('.recap-play-clip').forEach((btn) => {
        btn.addEventListener('click', () => {
          const clip = clips.find((c) => c.id === btn.dataset.id);
          if (clip) openClipPlayerModal(clip, [], async () => {});
        });
      });
      el.querySelector('#recap-open-folder')?.addEventListener('click', async () => {
        try {
          await invoke('sessions:openArchive', { id: s.id });
        } catch (err) {
          toast(err.message || 'The session archive folder was not found.', 'warn');
        }
      });
      el.querySelector('#recap-share')?.addEventListener('click', async () => {
        try {
          const [profile, detail] = await Promise.all([
            invoke('profile:get'),
            invoke('sessions:get', { id: s.id })
          ]);
          close();
          openSessionShareModal({
            profile,
            session: detail?.session || s,
            matches: detail?.matches || [],
            tracked: detail?.tracked || []
          });
        } catch (err) {
          toast(err.message || 'Could not open the share card.', 'error');
        }
      });
    }
  });
}
