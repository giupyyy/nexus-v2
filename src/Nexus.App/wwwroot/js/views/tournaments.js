import { invoke } from '../bridge.js';
import { icon } from '../icons.js';
import { esc, emptyState, openModal, toast } from '../ui.js';

const PRESETS = {
  'Solo Cash Cup': {
    format: 'Solo',
    pointsPerElimination: 2,
    maxGames: 10,
    placementThresholds: [
      { placement: 25, points: 2 }, { placement: 20, points: 2 }, { placement: 15, points: 3 },
      { placement: 10, points: 3 }, { placement: 5, points: 4 }, { placement: 3, points: 4 },
      { placement: 2, points: 4 }, { placement: 1, points: 8 }
    ]
  },
  'Duo Cup': {
    format: 'Duo',
    pointsPerElimination: 2,
    maxGames: 10,
    placementThresholds: [
      { placement: 17, points: 2 }, { placement: 14, points: 2 }, { placement: 10, points: 3 },
      { placement: 7, points: 3 }, { placement: 4, points: 4 }, { placement: 2, points: 5 },
      { placement: 1, points: 10 }
    ]
  },
  'FNCS Finals': {
    format: 'Duo',
    pointsPerElimination: 4,
    maxGames: 12,
    placementThresholds: [
      { placement: 25, points: 2 }, { placement: 20, points: 2 }, { placement: 15, points: 3 },
      { placement: 10, points: 3 }, { placement: 5, points: 5 }, { placement: 3, points: 5 },
      { placement: 2, points: 5 }, { placement: 1, points: 10 }
    ]
  },
  'Custom Blank': {
    format: 'Solo',
    pointsPerElimination: 1,
    maxGames: 10,
    placementThresholds: [{ placement: 1, points: 10 }]
  }
};

export async function renderTournaments(root, ctx, options = {}) {
  const tournaments = await invoke('tournaments:list');
  let selectedId = options.selectedId || tournaments[0]?.id || null;
  let matches = selectedId ? await invoke('matches:list', { tournamentId: selectedId }) : [];

  const selected = tournaments.find((t) => t.id === selectedId) || null;

  root.innerHTML = `
    <div class="stack-16">
      <div class="row-between">
        <div>
          <div style="font-size:13px;color:var(--text-secondary)">Define custom elimination &amp; cumulative placement thresholds to score your linked matches automatically.</div>
        </div>
        <button class="btn btn-primary" id="t-new-btn" type="button">${icon('plus', 15)}<span>New Tournament</span></button>
      </div>

      ${tournaments.length === 0
        ? emptyState({
            iconName: 'trophy',
            title: 'No tournaments yet',
            desc: 'Create a tournament using a preset (Solo Cash Cup, Duo Cup, FNCS Finals) or define your own point ladder.',
            actionHtml: `<button class="btn btn-primary btn-sm" id="t-empty-new" type="button">${icon('plus', 14)}<span>Create First Tournament</span></button>`
          })
        : `<section class="grid-12">
            <div class="card col-span-4">
              <div class="card-header">
                <div class="card-title">${icon('trophy', 15)}<span>Events (${tournaments.length})</span></div>
              </div>
              <div class="stack-8">
                ${tournaments.map((t) => `
                  <button class="inline-list-row t-pick" type="button" data-id="${esc(t.id)}"
                    style="width:100%;text-align:left;cursor:pointer;${t.id === selectedId ? 'border-color:var(--accent-cyan-border);background:var(--bg-surface-2)' : ''}">
                    <div style="min-width:0">
                      <div style="font-weight:600;white-space:nowrap;overflow:hidden;text-overflow:ellipsis">${esc(t.name)}</div>
                      <div style="font-size:11px;color:var(--text-muted)">${esc(t.format)} · ${esc(t.region)} · ${esc(t.eventDate)}</div>
                    </div>
                    <span class="mono" style="color:var(--accent-volt);font-weight:700;font-size:13px">${t.totalPoints}</span>
                  </button>
                `).join('')}
              </div>
            </div>

            <div class="card col-span-8">
              ${selected ? `
                <div class="card-header" style="align-items:flex-start">
                  <div>
                    <div class="row" style="gap:8px">
                      <h3 style="font-family:var(--font-display);font-size:19px;font-weight:700">${esc(selected.name)}</h3>
                      <span class="badge ${selected.status === 'active' ? 'badge-volt' : selected.status === 'completed' ? 'badge-ok' : 'badge-cyan'}">${esc(selected.status)}</span>
                    </div>
                    <div class="card-sub">${esc(selected.format)} · ${esc(selected.region)} · ${esc(selected.eventDate)} · Max ${selected.scoring.maxGames} games</div>
                  </div>
                  <div class="row-wrap">
                    <button class="btn btn-sm" id="t-edit-btn" type="button">${icon('edit', 14)}<span>Edit Scoring</span></button>
                    <button class="btn btn-sm btn-danger" id="t-del-btn" type="button" title="Delete tournament">${icon('trash', 14)}</button>
                  </div>
                </div>

                <div class="form-grid-4" style="margin-bottom:16px">
                  <div class="inline-list-row" style="flex-direction:column;align-items:flex-start">
                    <span style="font-size:10.5px;color:var(--text-muted);text-transform:uppercase">Total Points</span>
                    <span class="mono" style="font-size:22px;font-weight:700;color:var(--accent-volt)">${selected.totalPoints}</span>
                  </div>
                  <div class="inline-list-row" style="flex-direction:column;align-items:flex-start">
                    <span style="font-size:10.5px;color:var(--text-muted);text-transform:uppercase">Avg Pts / Game</span>
                    <span class="mono" style="font-size:22px;font-weight:700">${selected.avgPoints ?? '—'}</span>
                  </div>
                  <div class="inline-list-row" style="flex-direction:column;align-items:flex-start">
                    <span style="font-size:10.5px;color:var(--text-muted);text-transform:uppercase">Avg Placement</span>
                    <span class="mono" style="font-size:22px;font-weight:700">${selected.avgPlacement ? `#${selected.avgPlacement}` : '—'}</span>
                  </div>
                  <div class="inline-list-row" style="flex-direction:column;align-items:flex-start">
                    <span style="font-size:10.5px;color:var(--text-muted);text-transform:uppercase">Elims / Wins</span>
                    <span class="mono" style="font-size:22px;font-weight:700">${selected.totalElims} <span style="font-size:13px;color:var(--text-muted)">/ ${selected.wins}W</span></span>
                  </div>
                </div>

                <div style="margin-bottom:16px">
                  <div style="font-size:11px;font-weight:600;color:var(--text-muted);text-transform:uppercase;letter-spacing:0.06em;margin-bottom:8px">Scoring Rules</div>
                  <div class="row-wrap">
                    <span class="badge badge-cyan">+${selected.scoring.pointsPerElimination} pt / elim</span>
                    ${(selected.scoring.placementThresholds || []).slice().sort((a, b) => b.placement - a.placement).map((r) =>
                      `<span class="badge">Top ${r.placement}: +${r.points}</span>`
                    ).join('')}
                  </div>
                </div>

                <div class="card-header" style="margin-bottom:8px">
                  <div class="card-title">${icon('matches', 14)}<span>Linked Matches (${matches.length})</span></div>
                  <button class="btn btn-xs" id="t-go-matches" type="button">Manage in Matches</button>
                </div>

                ${matches.length === 0
                  ? emptyState({
                      iconName: 'matches',
                      title: 'No matches linked to this tournament',
                      desc: 'Start a session linked to this tournament, or edit any existing match in Matches & Stats to assign it here.'
                    })
                  : `<div class="table-wrap">
                      <table class="data-table">
                        <thead><tr><th>Game</th><th>Placement</th><th>Elims</th><th>Points</th><th></th></tr></thead>
                        <tbody>
                          ${matches.map((m) => `
                            <tr>
                              <td style="font-weight:600">${esc(m.label)} <span style="font-size:11px;color:var(--text-muted)">· ${esc(m.sessionName || '')}</span></td>
                              <td class="mono">${m.placement ? `#${m.placement}` : `<span class="badge badge-warn">Missing</span>`}</td>
                              <td class="mono">${m.eliminations ?? '—'}</td>
                              <td class="mono" style="color:var(--accent-volt);font-weight:700">${m.computedPoints}</td>
                              <td style="text-align:right">
                                <button class="icon-btn t-edit-match" data-id="${esc(m.id)}" title="Edit stats">${icon('edit', 14)}</button>
                              </td>
                            </tr>
                          `).join('')}
                        </tbody>
                      </table>
                    </div>`}
              ` : ''}
            </div>
          </section>`}
    </div>
  `;

  const openEditor = (existing = null) => openTournamentModal(existing, (saved) => {
    ctx.navigate('tournaments', { selectedId: saved.id });
  });

  root.querySelector('#t-new-btn')?.addEventListener('click', () => openEditor(null));
  root.querySelector('#t-empty-new')?.addEventListener('click', () => openEditor(null));
  root.querySelector('#t-edit-btn')?.addEventListener('click', () => openEditor(selected));
  root.querySelector('#t-go-matches')?.addEventListener('click', () => ctx.navigate('matches', { tournamentId: selectedId }));

  root.querySelectorAll('.t-pick').forEach((btn) => {
    btn.addEventListener('click', () => ctx.navigate('tournaments', { selectedId: btn.dataset.id }));
  });

  root.querySelectorAll('.t-edit-match').forEach((btn) => {
    btn.addEventListener('click', () => {
      const m = matches.find((x) => x.id === btn.dataset.id);
      if (m) ctx.openEditMatchModal(m, tournaments, () => ctx.navigate('tournaments', { selectedId }));
    });
  });

  root.querySelector('#t-del-btn')?.addEventListener('click', () => {
    if (!selected) return;
    openModal({
      title: 'Delete Tournament?',
      bodyHtml: `<p style="color:var(--text-secondary)">Delete <strong>${esc(selected.name)}</strong>? Linked matches will remain intact in your library.</p>`,
      footerHtml: `<button class="btn btn-ghost" id="td-no">Cancel</button><button class="btn btn-danger" id="td-yes">Delete</button>`,
      onMount: (el, close) => {
        el.querySelector('#td-no').addEventListener('click', close);
        el.querySelector('#td-yes').addEventListener('click', async () => {
          const btn = el.querySelector('#td-yes');
          if (btn.disabled) return;
          btn.disabled = true;
          let res;
          try {
            res = await invoke('tournaments:delete', { id: selected.id });
          } catch (err) {
            toast(err.message || 'Could not delete the tournament.', 'error');
            btn.disabled = false;
            return;
          }
          close();
          toast('Tournament deleted.', 'ok', res?.undoId ? {
            label: 'Undo',
            onClick: async () => {
              const r = await invoke('data:restoreDeleted', { id: res.undoId });
              toast(r?.message || (r?.ok ? 'Tournament restored.' : 'Could not restore tournament.'), r?.ok ? 'ok' : 'error');
              ctx.navigate('tournaments', r?.ok ? { selectedId: selected.id } : {});
            }
          } : null);
          ctx.navigate('tournaments');
        });
      }
    });
  });

  if (options.openNew) openEditor(null);
}

function openTournamentModal(existing, onSaved) {
  const draft = existing ? JSON.parse(JSON.stringify(existing)) : {
    id: '',
    name: '',
    format: 'Solo',
    region: 'EU',
    eventDate: new Date().toISOString().slice(0, 10),
    status: 'active',
    notes: '',
    scoring: JSON.parse(JSON.stringify(PRESETS['Solo Cash Cup']))
  };

  let rules = (draft.scoring?.placementThresholds || []).slice();

  openModal({
    title: existing ? 'Edit Tournament & Scoring' : 'New Tournament',
    size: 'wide',
    bodyHtml: `
      ${!existing ? `
        <div class="t-preset-bar">
          <span class="field-label">Start from a preset</span>
          <div class="row-wrap">
            ${Object.keys(PRESETS).map((pName) => `<button class="t-preset-chip" type="button" data-preset="${esc(pName)}">${esc(pName)}</button>`).join('')}
          </div>
        </div>
      ` : ''}
      <div class="t-form-section">
        <div class="t-form-section-title">Event</div>
        <div class="form-grid-2">
          <div class="field"><label class="field-label" for="tm-name">Tournament Name</label><input class="input" id="tm-name" value="${esc(draft.name)}" placeholder="e.g. Solo Cash Cup · Week 4" /></div>
          <div class="field"><label class="field-label" for="tm-status">Status</label>
            <select class="select" id="tm-status">
              <option value="upcoming" ${draft.status === 'upcoming' ? 'selected' : ''}>Upcoming</option>
              <option value="active" ${draft.status === 'active' ? 'selected' : ''}>Active</option>
              <option value="completed" ${draft.status === 'completed' ? 'selected' : ''}>Completed</option>
            </select>
          </div>
        </div>
        <div class="form-grid-3">
          <div class="field"><label class="field-label" for="tm-format">Format</label><input class="input" id="tm-format" value="${esc(draft.format)}" /></div>
          <div class="field"><label class="field-label" for="tm-region">Region</label><input class="input" id="tm-region" value="${esc(draft.region)}" /></div>
          <div class="field"><label class="field-label" for="tm-date">Date</label><input class="input" type="date" id="tm-date" value="${esc(draft.eventDate)}" /></div>
        </div>
      </div>
      <div class="t-form-section">
        <div class="t-form-section-title">Scoring</div>
        <div class="form-grid-3">
          <div class="field"><label class="field-label" for="tm-elim-pts">Points per elimination</label><input class="input mono" type="number" step="0.5" min="0" id="tm-elim-pts" value="${draft.scoring?.pointsPerElimination ?? 2}" /></div>
          <div class="field"><label class="field-label" for="tm-elim-cap">Max elim points</label><input class="input mono" type="number" step="1" min="0" id="tm-elim-cap" value="${draft.scoring?.maxEliminationPoints ?? ''}" placeholder="Unlimited" /></div>
          <div class="field"><label class="field-label" for="tm-max-games">Max games</label><input class="input mono" type="number" min="1" max="50" id="tm-max-games" value="${draft.scoring?.maxGames ?? 10}" /></div>
        </div>
        <div class="t-rules-panel">
          <div class="t-rules-head">
            <div>
              <div class="t-rules-title">Placement points</div>
              <div class="field-hint">Each row adds points when your placement is equal to or better than the listed top N.</div>
            </div>
            <button class="btn btn-xs" id="tm-add-rule" type="button">${icon('plus', 12)}<span>Add row</span></button>
          </div>
          <div class="t-rules-headrow"><span>Placement</span><span>Points</span><span></span></div>
          <div id="tm-rules" class="t-rules-list"></div>
        </div>
      </div>
      <div class="field"><label class="field-label" for="tm-notes">Notes</label><textarea class="textarea" id="tm-notes" placeholder="Optional notes for this event…" style="min-height:60px">${esc(draft.notes || '')}</textarea></div>
    `,
    footerHtml: `<button class="btn btn-ghost" id="tm-cancel" type="button">Cancel</button><button class="btn btn-primary" id="tm-save" type="button">${icon('check', 14)}<span>Save Tournament</span></button>`,
    onMount: (el, close) => {
      const rulesContainer = el.querySelector('#tm-rules');
      const renderRules = () => {
        rulesContainer.innerHTML = rules.length === 0
          ? `<div class="t-rules-empty">No placement points. Add a row to reward top placements.</div>`
          : rules.map((r, i) => `
          <div class="t-rule-row">
            <div class="t-rule-pill">
              <span class="t-rule-prefix">Top</span>
              <input class="input mono rule-place" type="number" min="1" max="100" inputmode="numeric" data-i="${i}" value="${r.placement}" />
              <span class="t-rule-suffix">place</span>
            </div>
            <div class="t-rule-pill">
              <input class="input mono rule-pts" type="number" step="0.5" min="0" inputmode="decimal" data-i="${i}" value="${r.points}" />
              <span class="t-rule-suffix">pts</span>
            </div>
            <button class="icon-btn rule-del" data-i="${i}" type="button" title="Remove row">${icon('trash', 13)}</button>
          </div>
        `).join('');
        rulesContainer.querySelectorAll('.rule-place').forEach((inp) => {
          inp.addEventListener('change', () => { rules[Number(inp.dataset.i)].placement = Number(inp.value) || 1; });
        });
        rulesContainer.querySelectorAll('.rule-pts').forEach((inp) => {
          inp.addEventListener('change', () => { rules[Number(inp.dataset.i)].points = Number(inp.value) || 0; });
        });
        rulesContainer.querySelectorAll('.rule-del').forEach((btn) => {
          btn.addEventListener('click', () => { rules.splice(Number(btn.dataset.i), 1); renderRules(); });
        });
      };
      renderRules();

      el.querySelectorAll('.t-preset-chip').forEach((btn) => {
        btn.addEventListener('click', () => {
          const p = PRESETS[btn.dataset.preset];
          if (!p) return;
          el.querySelectorAll('.t-preset-chip').forEach((b) => b.classList.toggle('active', b === btn));
          const formatSelect = el.querySelector('#tm-format');
          formatSelect.value = p.format;
          formatSelect.dispatchEvent(new Event('change', { bubbles: true }));
          el.querySelector('#tm-elim-pts').value = p.pointsPerElimination;
          el.querySelector('#tm-elim-cap').value = p.maxEliminationPoints ?? '';
          el.querySelector('#tm-max-games').value = p.maxGames;
          rules = JSON.parse(JSON.stringify(p.placementThresholds));
          renderRules();
        });
      });

      el.querySelector('#tm-add-rule').addEventListener('click', () => {
        rules.push({ placement: 10, points: 2 });
        renderRules();
      });

      el.querySelector('#tm-cancel').addEventListener('click', close);
      el.querySelector('#tm-save').addEventListener('click', async () => {
        const name = el.querySelector('#tm-name').value.trim();
        if (!name) { toast('Enter a tournament name.', 'warn'); return; }
        const capRaw = el.querySelector('#tm-elim-cap').value;
        const payload = {
          id: draft.id || '',
          name,
          format: el.querySelector('#tm-format').value.trim() || 'Solo',
          region: el.querySelector('#tm-region').value.trim() || 'EU',
          eventDate: el.querySelector('#tm-date').value,
          status: el.querySelector('#tm-status').value,
          notes: el.querySelector('#tm-notes').value.trim(),
          createdAtUtc: draft.createdAtUtc || '',
          scoring: {
            pointsPerElimination: Number(el.querySelector('#tm-elim-pts').value) || 0,
            maxEliminationPoints: capRaw === '' ? null : Number(capRaw),
            maxGames: Number(el.querySelector('#tm-max-games').value) || 10,
            placementThresholds: rules
          }
        };
        try {
          const saved = await invoke('tournaments:save', payload);
          close();
          toast(`Saved "${saved.name}".`, 'ok');
          if (onSaved) onSaved(saved);
        } catch (err) {
          toast(err.message, 'error');
        }
      });
    }
  });
}
