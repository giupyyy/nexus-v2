import { invoke } from '../bridge.js';
import { icon } from '../icons.js';
import { esc, emptyState, openModal, toast, fmtDateTime } from '../ui.js';

const GAME_META = {
  fortnite: { name: 'Fortnite', icon: 'target', accent: '#C8F135' },
  valorant: { name: 'Valorant', icon: 'flame', accent: '#FF4655' },
  cs2: { name: 'Counter-Strike 2', icon: 'zap', accent: '#F59E0B' },
  lol: { name: 'League of Legends', icon: 'star', accent: '#818CF8' },
  dota2: { name: 'Dota 2', icon: 'shield', accent: '#EF4444' },
  pubg: { name: 'PUBG: Battlegrounds', icon: 'radar', accent: '#FACC15' },
  rocketleague: { name: 'Rocket League', icon: 'trendUp', accent: '#38BDF8' },
  general: { name: 'Any game', icon: 'sessions', accent: '#94A3B8' }
};
const gameMeta = (id) => GAME_META[id] || { name: id ? String(id).replace(/^\w/, (c) => c.toUpperCase()) : 'Any game', icon: 'sessions', accent: '#94A3B8' };

const PRESETS = {
  'Placement Ladder': {
    format: 'Battle Royale',
    pointsPerElimination: 2,
    maxGames: 10,
    placementThresholds: [
      { placement: 25, points: 2 }, { placement: 20, points: 2 }, { placement: 15, points: 3 },
      { placement: 10, points: 3 }, { placement: 5, points: 4 }, { placement: 3, points: 4 },
      { placement: 2, points: 4 }, { placement: 1, points: 8 }
    ]
  },
  'Win Focus': {
    format: 'Ranked',
    pointsPerElimination: 0,
    maxGames: 10,
    placementThresholds: [{ placement: 3, points: 1 }, { placement: 2, points: 2 }, { placement: 1, points: 5 }]
  },
  'Kills Only': {
    format: 'Arena',
    pointsPerElimination: 1,
    maxGames: 10,
    placementThresholds: []
  },
  'Win / Loss': {
    format: 'Scrims',
    pointsPerElimination: 0,
    maxGames: 10,
    placementThresholds: [{ placement: 1, points: 3 }]
  },
  'No Scoring': {
    format: 'Custom',
    pointsPerElimination: 0,
    maxGames: 10,
    placementThresholds: []
  }
};

const hasScoring = (t) => {
  const sc = t?.scoring || {};
  return Number(sc.pointsPerElimination || 0) > 0 || (sc.placementThresholds || []).length > 0;
};

export async function renderTournaments(root, ctx, options = {}) {
  const [tournaments, sessions] = await Promise.all([
    invoke('tournaments:list'),
    invoke('sessions:list').catch(() => [])
  ]);
  const selectedId = options.selectedId || tournaments[0]?.id || null;
  const selected = tournaments.find((t) => t.id === selectedId) || null;

  const linkedSessions = selected
    ? sessions.filter((s) => s.tournamentId === selected.id)
    : [];
  const totals = linkedSessions.reduce((acc, s) => {
    acc.matches += Number(s.matchCount || 0);
    acc.wins += Number(s.wins || 0);
    acc.elims += Number(s.totalElims || 0);
    return acc;
  }, { matches: 0, wins: 0, elims: 0 });
  const winRate = totals.matches > 0 ? Math.round((totals.wins / totals.matches) * 100) : null;

  root.innerHTML = `
    <div class="stack-16 tour-page">
      <section class="card tour-head-card">
        <div class="row-between" style="flex-wrap:wrap;gap:12px">
          <div>
            <div class="card-title">${icon('trophy', 15)}<span>Tournaments</span></div>
            <div style="font-size:12.5px;color:var(--text-secondary);margin-top:2px">Group sessions into tournaments. See every game, match and result from your events in one place.</div>
          </div>
          <button class="btn btn-primary" id="t-new-btn" type="button">${icon('plus', 15)}<span>New Tournament</span></button>
        </div>
      </section>

      ${tournaments.length === 0
        ? emptyState({
            iconName: 'trophy',
            title: 'No tournaments yet',
            desc: 'A tournament is a folder for your sessions. Create one, then add sessions to it — any game, any mix. Scoring rules are optional.',
            actionHtml: `<button class="btn btn-primary btn-sm" id="t-empty-new" type="button">${icon('plus', 14)}<span>Create Your First Tournament</span></button>`
          })
        : `<section class="grid-12">
            <div class="card col-span-4 tour-list-card">
              <div class="card-header">
                <div class="card-title">${icon('trophy', 15)}<span>Events (${tournaments.length})</span></div>
              </div>
              <div class="stack-8">
                ${tournaments.map((t) => `
                  <button class="inline-list-row t-pick ${t.id === selectedId ? 'active' : ''}" type="button" data-id="${esc(t.id)}">
                    <div style="min-width:0">
                      <div class="tour-pick-name">${esc(t.name)}</div>
                      <div class="tour-pick-sub">${esc(t.status)}${t.eventDate ? ` · ${esc(t.eventDate)}` : ''}${t.region ? ` · ${esc(t.region)}` : ''}</div>
                    </div>
                    <div class="tour-pick-side">
                      <span class="tour-pick-count">${t.sessionCount ?? 0} <small>sessions</small></span>
                    </div>
                  </button>
                `).join('')}
              </div>
            </div>

            <div class="card col-span-8">
              ${selected ? `
                <div class="card-header" style="align-items:flex-start;flex-wrap:wrap;gap:12px">
                  <div style="min-width:0">
                    <div class="row" style="gap:8px;flex-wrap:wrap">
                      <h3 class="tour-title">${esc(selected.name)}</h3>
                      <span class="badge ${selected.status === 'active' ? 'badge-volt' : selected.status === 'completed' ? 'badge-ok' : 'badge-cyan'}">${esc(selected.status)}</span>
                    </div>
                    <div class="card-sub">${[selected.format, selected.region, selected.eventDate].filter(Boolean).map((x) => esc(x)).join(' · ') || 'Tournament'}</div>
                  </div>
                  <div class="row-wrap">
                    <button class="btn btn-sm btn-primary" id="t-add-sessions-btn" type="button">${icon('plus', 14)}<span>Add Sessions</span></button>
                    <button class="btn btn-sm" id="t-start-session-btn" type="button">${icon('play', 14)}<span>Start Session</span></button>
                    <button class="btn btn-sm" id="t-edit-btn" type="button">${icon('edit', 14)}<span>Edit</span></button>
                    <button class="btn btn-sm btn-danger" id="t-del-btn" type="button" title="Delete tournament">${icon('trash', 14)}</button>
                  </div>
                </div>

                <div class="tour-stats">
                  <div class="tour-stat">
                    <span>Sessions</span>
                    <strong>${linkedSessions.length}</strong>
                    <small>${linkedSessions.length === 1 ? 'linked session' : 'linked sessions'}</small>
                  </div>
                  <div class="tour-stat">
                    <span>Matches</span>
                    <strong>${totals.matches}</strong>
                    <small>across all games</small>
                  </div>
                  <div class="tour-stat accent-ok">
                    <span>Wins</span>
                    <strong>${totals.wins}</strong>
                    <small>${winRate === null ? 'no decided games yet' : `${winRate}% win rate`}</small>
                  </div>
                  <div class="tour-stat accent-cyan">
                    <span>Eliminations</span>
                    <strong>${totals.elims}</strong>
                    <small>total kills / elims</small>
                  </div>
                  ${hasScoring(selected) ? `
                    <div class="tour-stat accent-volt">
                      <span>Points</span>
                      <strong>${selected.totalPoints}</strong>
                      <small>from scoring rules</small>
                    </div>` : ''}
                </div>

                <div class="tour-section">
                  <div class="tour-section-head">
                    <div class="card-title">${icon('sessions', 14)}<span>Sessions (${linkedSessions.length})</span></div>
                    <span class="tour-muted">Every session you add brings its games and stats.</span>
                  </div>
                  ${linkedSessions.length === 0
                    ? `<div class="tour-empty-sessions">
                        ${icon('sessions', 20)}
                        <div>
                          <strong>No sessions linked yet</strong>
                          <span>Add existing sessions below, or start a new session for this tournament.</span>
                        </div>
                        <button class="btn btn-sm btn-primary" id="t-empty-add" type="button">${icon('plus', 14)}<span>Add Sessions</span></button>
                      </div>`
                    : `<div class="tour-sessions">
                        ${linkedSessions.map((s) => {
                          const gid = String(s.game || 'general').toLowerCase();
                          const gm = gameMeta(gid);
                          return `
                            <div class="tour-session-row" data-session-id="${esc(s.id)}" style="--game-color:${gm.accent}">
                              <span class="tour-session-glyph">${icon(gm.icon, 14)}</span>
                              <div class="tour-session-main">
                                <div class="tour-session-name">${esc(s.name)} ${s.status === 'active' ? '<span class="badge badge-volt">LIVE</span>' : ''}</div>
                                <div class="tour-session-sub">${esc(gm.name)} · ${esc(fmtDateTime(s.startedAtUtc))}${s.mode ? ` · ${esc(s.mode)}` : ''} · ${s.matchCount} match${s.matchCount === 1 ? '' : 'es'}${s.wins ? ` · ${s.wins}W` : ''}${s.totalElims ? ` · ${s.totalElims} elims` : ''}</div>
                              </div>
                              <div class="tour-session-actions">
                                <button class="btn btn-xs" data-open-session="${esc(s.id)}" type="button">Open</button>
                                <button class="btn btn-xs btn-ghost" data-detach-session="${esc(s.id)}" type="button" title="Remove from tournament">Remove</button>
                              </div>
                            </div>`;
                        }).join('')}
                      </div>`}
                </div>

                <div class="tour-section">
                  <div class="tour-section-head">
                    <div class="card-title">${icon('star', 14)}<span>Scoring</span></div>
                    <span class="tour-muted">${hasScoring(selected) ? `Top ${selected.scoring.maxGames || '∞'} matches count · archived + tracked` : 'Optional'}</span>
                  </div>
                  ${hasScoring(selected)
                    ? `<div class="row-wrap">
                        ${Number(selected.scoring.pointsPerElimination || 0) > 0 ? `<span class="badge badge-cyan">+${selected.scoring.pointsPerElimination} pt / elim</span>` : ''}
                        ${selected.scoring.maxEliminationPoints ? `<span class="badge">Elim cap ${selected.scoring.maxEliminationPoints}</span>` : ''}
                        ${(selected.scoring.placementThresholds || []).slice().sort((a, b) => b.placement - a.placement).map((r) =>
                          `<span class="badge">Top ${r.placement}: +${r.points}</span>`
                        ).join('')}
                      </div>
                      ${selected.avgPlacement || selected.avgPoints ? `<div class="tour-muted" style="margin-top:8px">Avg placement ${selected.avgPlacement ? `#${selected.avgPlacement}` : '—'} · Avg points ${selected.avgPoints ?? '—'} (archived replays + tracked matches)</div>` : ''}`
                    : `<div class="tour-muted">No points rules. Sessions and matches count without points — add rules in Edit if you want a points table.</div>`}
                </div>

                ${selected.notes ? `<div class="notice-bar" style="margin-top:12px">${icon('info', 15)}<span>${esc(selected.notes)}</span></div>` : ''}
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

  root.querySelectorAll('.t-pick').forEach((btn) => {
    btn.addEventListener('click', () => ctx.navigate('tournaments', { selectedId: btn.dataset.id }));
  });

  const openAddSessions = () => {
    if (!selected) return;
    openAddSessionsModal(selected, sessions, () => {
      if (ctx.refreshShellStatus) ctx.refreshShellStatus();
      ctx.navigate('tournaments', { selectedId: selected.id });
    });
  };
  root.querySelector('#t-add-sessions-btn')?.addEventListener('click', openAddSessions);
  root.querySelector('#t-empty-add')?.addEventListener('click', openAddSessions);

  root.querySelector('#t-start-session-btn')?.addEventListener('click', () => {
    if (!selected) return;
    ctx.openStartSessionModal(() => {
      if (ctx.refreshShellStatus) ctx.refreshShellStatus();
      ctx.navigate('tournaments', { selectedId: selected.id });
    }, { tournamentId: selected.id });
  });

  root.querySelectorAll('[data-open-session]').forEach((btn) => {
    btn.addEventListener('click', () => ctx.navigate('sessions', { selectedId: btn.dataset.openSession }));
  });

  root.querySelectorAll('[data-detach-session]').forEach((btn) => {
    btn.addEventListener('click', async () => {
      if (!selected) return;
      btn.disabled = true;
      try {
        await invoke('sessions:update', { id: btn.dataset.detachSession, tournamentId: null });
        toast('Session removed from tournament.', 'ok');
        if (ctx.refreshShellStatus) ctx.refreshShellStatus();
        ctx.navigate('tournaments', { selectedId: selected.id });
      } catch (err) {
        toast(err.message || 'Could not update the session.', 'error');
        btn.disabled = false;
      }
    });
  });

  root.querySelector('#t-del-btn')?.addEventListener('click', () => {
    if (!selected) return;
    openModal({
      title: 'Delete Tournament?',
      bodyHtml: `<p style="color:var(--text-secondary)">Delete <strong>${esc(selected.name)}</strong>? Its sessions and matches stay in your library and are only unlinked from this tournament.</p>`,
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

function openAddSessionsModal(tournament, allSessions, onDone) {
  const unlinked = allSessions.filter((s) => s.tournamentId !== tournament.id);
  openModal({
    title: `Add Sessions to ${tournament.name}`,
    size: 'wide',
    bodyHtml: `
      ${unlinked.length === 0
        ? `<div class="tour-empty-sessions">
            ${icon('sessions', 20)}
            <div><strong>Every session is already in this tournament</strong><span>Start a new session for this tournament to add more games.</span></div>
          </div>`
        : `<div class="field-hint" style="margin-bottom:8px">Pick the sessions to store in this tournament. Sessions can belong to one tournament at a time.</div>
          <div class="tour-pick-list">
            ${unlinked.map((s) => {
              const gid = String(s.game || 'general').toLowerCase();
              const gm = gameMeta(gid);
              return `
                <label class="tour-pick-row" style="--game-color:${gm.accent}">
                  <input type="checkbox" class="tour-add-cb" data-id="${esc(s.id)}" />
                  <span class="tour-session-glyph">${icon(gm.icon, 14)}</span>
                  <span class="tour-pick-main">
                    <span class="tour-session-name">${esc(s.name)}</span>
                    <span class="tour-session-sub">${esc(gm.name)} · ${esc(fmtDateTime(s.startedAtUtc))} · ${s.matchCount} match${s.matchCount === 1 ? '' : 'es'}${s.tournamentName ? ` · now in ${esc(s.tournamentName)}` : ''}</span>
                  </span>
                </label>`;
            }).join('')}
          </div>`}
    `,
    footerHtml: `
      <button class="btn btn-ghost" id="ta-cancel" type="button">Cancel</button>
      <button class="btn btn-primary" id="ta-save" type="button" ${unlinked.length === 0 ? 'disabled' : ''}>${icon('check', 14)}<span>Add Selected</span></button>
    `,
    onMount: (el, close) => {
      el.querySelector('#ta-cancel').addEventListener('click', close);
      const saveBtn = el.querySelector('#ta-save');
      saveBtn?.addEventListener('click', async () => {
        if (saveBtn.disabled) return;
        const picked = [...el.querySelectorAll('.tour-add-cb:checked')].map((cb) => cb.dataset.id);
        if (picked.length === 0) { toast('Select at least one session to add.', 'warn'); return; }
        saveBtn.disabled = true;
        try {
          for (const id of picked) {
            await invoke('sessions:update', { id, tournamentId: tournament.id });
          }
          close();
          toast(`Added ${picked.length} session${picked.length === 1 ? '' : 's'} to ${tournament.name}.`, 'ok');
          if (onDone) onDone();
        } catch (err) {
          toast(err.message || 'Could not add the sessions.', 'error');
          saveBtn.disabled = false;
        }
      });
    }
  });
}

function openTournamentModal(existing, onSaved) {
  const draft = existing ? JSON.parse(JSON.stringify(existing)) : {
    id: '',
    name: '',
    format: PRESETS['Placement Ladder'].format,
    region: '',
    eventDate: new Date().toISOString().slice(0, 10),
    status: 'active',
    notes: '',
    scoring: JSON.parse(JSON.stringify(PRESETS['Placement Ladder']))
  };

  let rules = (draft.scoring?.placementThresholds || []).slice();

  openModal({
    title: existing ? 'Edit Tournament' : 'New Tournament',
    size: 'wide',
    bodyHtml: `
      ${!existing ? `
        <div class="t-preset-bar">
          <span class="field-label">Start from a preset (optional)</span>
          <div class="row-wrap">
            ${Object.keys(PRESETS).map((pName) => `<button class="t-preset-chip" type="button" data-preset="${esc(pName)}">${esc(pName)}</button>`).join('')}
          </div>
        </div>
      ` : ''}
      <div class="t-form-section">
        <div class="t-form-section-title">Event</div>
        <div class="form-grid-2">
          <div class="field"><label class="field-label" for="tm-name">Tournament Name</label><input class="input" id="tm-name" value="${esc(draft.name)}" placeholder="e.g. Winter Clash · Week 3" /></div>
          <div class="field"><label class="field-label" for="tm-status">Status</label>
            <select class="select" id="tm-status">
              <option value="upcoming" ${draft.status === 'upcoming' ? 'selected' : ''}>Upcoming</option>
              <option value="active" ${draft.status === 'active' ? 'selected' : ''}>Active</option>
              <option value="completed" ${draft.status === 'completed' ? 'selected' : ''}>Completed</option>
            </select>
          </div>
        </div>
        <div class="form-grid-3">
          <div class="field"><label class="field-label" for="tm-format">Type</label><input class="input" id="tm-format" value="${esc(draft.format || '')}" placeholder="Online, LAN, Scrims…" /></div>
          <div class="field"><label class="field-label" for="tm-region">Region (optional)</label><input class="input" id="tm-region" value="${esc(draft.region || '')}" placeholder="e.g. EU, NA, Global" /></div>
          <div class="field"><label class="field-label" for="tm-date">Date</label><input class="input" type="date" id="tm-date" value="${esc(draft.eventDate)}" /></div>
        </div>
      </div>
      <div class="t-form-section">
        <div class="t-form-section-title">Scoring (optional)</div>
        <div class="field-hint" style="margin-top:-4px">Sessions and matches are grouped either way. Add rules only if you want points. Points count archived replays and tracked matches from linked sessions.</div>
        <div class="form-grid-3">
          <div class="field"><label class="field-label" for="tm-elim-pts">Points per elimination</label><input class="input mono" type="number" step="0.5" min="0" id="tm-elim-pts" value="${draft.scoring?.pointsPerElimination ?? 0}" /></div>
          <div class="field"><label class="field-label" for="tm-elim-cap">Max elim points</label><input class="input mono" type="number" step="1" min="0" id="tm-elim-cap" value="${draft.scoring?.maxEliminationPoints ?? ''}" placeholder="Unlimited" /></div>
          <div class="field"><label class="field-label" for="tm-max-games">Max games counted</label><input class="input mono" type="number" min="1" max="50" id="tm-max-games" value="${draft.scoring?.maxGames ?? 10}" /></div>
        </div>
        <div class="t-rules-panel">
          <div class="t-rules-head">
            <div>
              <div class="t-rules-title">Placement points</div>
              <div class="field-hint">Each row adds points when placement is equal to or better than the listed top N.</div>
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
          ? `<div class="t-rules-empty">No placement points. Add a row to reward top placements, or leave it empty for no scoring.</div>`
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
          const formatInput = el.querySelector('#tm-format');
          formatInput.value = p.format;
          formatInput.dispatchEvent(new Event('change', { bubbles: true }));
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
          format: el.querySelector('#tm-format').value.trim() || 'Custom',
          region: el.querySelector('#tm-region').value.trim(),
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
