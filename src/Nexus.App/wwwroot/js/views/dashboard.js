import { invoke, on } from '../bridge.js';
import { icon } from '../icons.js';
import { drawSparkline } from '../charts.js';
import { esc, fmtBytes, fmtKbps, fmtDuration, fmtElapsed, fmtRelative, emptyState, toast } from '../ui.js';

const WIDGET_LABELS = {
  hero: 'Session Command',
  telemetry: 'Live Telemetry',
  tournaments: 'Tournament Snapshot',
  recentMatches: 'Recent Matches',
  recentSessions: 'Recent Sessions',
  recentClips: 'Recent Clips'
};

export async function renderDashboard(root, ctx) {
  const [dash, tournaments, settingsBundle, cust] = await Promise.all([
    invoke('dashboard:get'),
    invoke('tournaments:list'),
    invoke('settings:get'),
    invoke('customization:get')
  ]);

  const s = settingsBundle.settings;
  const active = dash.activeSession;
  const watcher = dash.watcher;

  const widgets = {
    hero: () => `
      <section class="hero-card ${active ? 'session-active' : ''}">
        <div class="row-between" style="flex-wrap:wrap;gap:18px">
          <div class="stack-8" style="min-width:260px">
            <div class="row" style="gap:8px;flex-wrap:wrap">
              ${active
                ? `<span class="badge badge-volt"><span class="status-dot live" style="width:6px;height:6px"></span> SESSION ACTIVE</span>`
                : `<span class="badge">${icon('shield', 12)} READ-ONLY WATCHER</span>`}
              ${watcher.sourceFolderExists
                ? `<span class="badge badge-ok">${watcher.sourceReplayCount} replays in Demos</span>`
                : `<span class="badge badge-warn">Demos folder not found</span>`}
            </div>
            <h2 style="font-family:var(--font-display);font-size:26px;font-weight:700;letter-spacing:-0.01em">
              ${active ? esc(active.name) : 'Ready for your next session'}
            </h2>
            <p style="color:var(--text-secondary);max-width:620px;font-size:13px">
              ${active
                ? `Watching your Fortnite Demos folder and copying finished replays as <strong style="color:var(--text-primary)">Game ${active.matchCount + 1}</strong>…`
                : 'Start a session to automatically archive new Fortnite replays as Game 1, Game 2, … without ever modifying or deleting original files.'}
            </p>
            <div class="row-wrap" style="margin-top:4px">
              ${active
                ? `<span class="stat-chip mono">⏱ <strong id="dash-session-timer">${fmtElapsed(active.startedAtUtc)}</strong></span>
                   <span class="stat-chip">Archived <strong>${active.matchCount}</strong></span>
                   <span class="stat-chip">Mode <strong>${esc(active.mode || '—')}</strong></span>
                   ${active.tournamentName ? `<span class="stat-chip">Event <strong>${esc(active.tournamentName)}</strong></span>` : ''}`
                : `<span class="stat-chip">Sessions <strong>${dash.totalSessions}</strong></span>
                   <span class="stat-chip">Matches <strong>${dash.totalMatches}</strong></span>
                   ${dash.clipsEnabled ? `<span class="stat-chip">Clips <strong>${dash.totalClips}</strong></span>` : ''}
                   ${dash.matchesMissingStats > 0 ? `<span class="stat-chip" style="color:var(--warn)">Missing stats <strong>${dash.matchesMissingStats}</strong></span>` : ''}`}
            </div>
          </div>

          <div class="row-wrap" style="gap:10px">
            ${active
              ? `<button class="btn btn-danger" id="dash-stop-session" type="button">${icon('stop', 15)}<span>Stop Session</span></button>
                 <button class="btn" id="dash-view-sessions" type="button">${icon('sessions', 15)}<span>Open Session</span></button>`
              : `<button class="btn btn-primary" id="dash-start-session" type="button">${icon('play', 15)}<span>Start Session</span></button>
                 <button class="btn" id="dash-copy-demos" type="button">${icon('copy', 15)}<span>Copy Demos Path</span></button>`}
          </div>
        </div>
      </section>`,

    telemetry: () => `
      <div class="grid-12">
        <div class="kpi-card col-span-3">
          <div class="kpi-top"><span>CPU Load</span><span class="mono" style="color:var(--accent-2)" id="d-cpu-val">—</span></div>
          <canvas class="kpi-spark" id="spark-cpu"></canvas>
          <div class="kpi-foot" id="d-cpu-sub">Reading processor telemetry…</div>
        </div>
        <div class="kpi-card col-span-3">
          <div class="kpi-top"><span>Memory</span><span class="mono" style="color:var(--accent)" id="d-ram-val">—</span></div>
          <canvas class="kpi-spark" id="spark-ram"></canvas>
          <div class="kpi-foot" id="d-ram-sub">—</div>
        </div>
        <div class="kpi-card col-span-3">
          <div class="kpi-top"><span>Network Down</span><span class="mono" style="color:#60a5fa" id="d-net-val">—</span></div>
          <canvas class="kpi-spark" id="spark-net"></canvas>
          <div class="kpi-foot" id="d-net-sub">Upload: —</div>
        </div>
        <div class="kpi-card col-span-3">
          <div class="kpi-top"><span>GPU 3D Engine</span><span class="mono" style="color:#a78bfa" id="d-gpu-val">—</span></div>
          <canvas class="kpi-spark" id="spark-gpu"></canvas>
          <div class="kpi-foot" id="d-gpu-sub">Checking GPU counters…</div>
        </div>
      </div>`,

    tournaments: () => `
      <div class="card">
        <div class="card-header">
          <div class="card-title">${icon('trophy', 15)}<span>Tournament Snapshot</span></div>
          <button class="btn btn-sm btn-ghost" id="dash-all-tournaments" type="button">Manage</button>
        </div>
        ${dash.activeTournament
          ? `<div class="stack-12">
              <div class="row-between">
                <div>
                  <div style="font-weight:700;font-size:15px">${esc(dash.activeTournament.name)}</div>
                  <div style="font-size:11.5px;color:var(--text-muted)">${esc(dash.activeTournament.format)} · ${esc(dash.activeTournament.region)} · ${esc(dash.activeTournament.eventDate)}</div>
                </div>
                <span class="badge badge-cyan">${esc(dash.activeTournament.status)}</span>
              </div>
              <div class="form-grid-3">
                <div class="inline-list-row" style="flex-direction:column;align-items:flex-start;gap:2px">
                  <span style="font-size:10.5px;color:var(--text-muted);text-transform:uppercase">Points</span>
                  <span class="mono" style="font-size:18px;font-weight:700;color:var(--accent)">${dash.activeTournament.totalPoints}</span>
                </div>
                <div class="inline-list-row" style="flex-direction:column;align-items:flex-start;gap:2px">
                  <span style="font-size:10.5px;color:var(--text-muted);text-transform:uppercase">Elims</span>
                  <span class="mono" style="font-size:18px;font-weight:700">${dash.activeTournament.totalElims}</span>
                </div>
                <div class="inline-list-row" style="flex-direction:column;align-items:flex-start;gap:2px">
                  <span style="font-size:10.5px;color:var(--text-muted);text-transform:uppercase">Games</span>
                  <span class="mono" style="font-size:18px;font-weight:700">${dash.activeTournament.matchCount}/${dash.activeTournament.scoring?.maxGames || '∞'}</span>
                </div>
              </div>
            </div>`
          : emptyState({
              iconName: 'trophy',
              title: 'No tournament configured',
              desc: 'Create a tournament with custom elimination & placement scoring rules.',
              actionHtml: `<button class="btn btn-sm btn-cyan" id="dash-create-tourney" type="button">${icon('plus', 14)}<span>Create Tournament</span></button>`
            })}
      </div>`,

    recentMatches: () => `
      <div class="card">
        <div class="card-header">
          <div>
            <div class="card-title">${icon('matches', 15)}<span>Recent Matches</span></div>
            <div class="card-sub">Archived replays · Click edit to fill encrypted stats by hand</div>
          </div>
          <button class="btn btn-sm btn-ghost" id="dash-all-matches" type="button">View All</button>
        </div>
        ${dash.recentMatches.length === 0
          ? emptyState({
              iconName: 'sessions',
              title: 'No archived matches yet',
              desc: 'Start a live session to auto-archive new Fortnite replays, or import existing replays from your Demos folder.',
              actionHtml: `<div class="row-wrap" style="justify-content:center">
                <button class="btn btn-primary btn-sm" id="dash-empty-start" type="button">${icon('play', 14)}<span>Start Session</span></button>
                <button class="btn btn-sm" id="dash-empty-import" type="button">${icon('download', 14)}<span>Scan Existing Replays</span></button>
              </div>`
            })
          : `<div class="table-wrap">
              <table class="data-table">
                <thead>
                  <tr>
                    <th>Game</th>
                    <th>Session</th>
                    <th>Place</th>
                    <th>Elims</th>
                    <th>Duration</th>
                    <th>Pts</th>
                    <th></th>
                  </tr>
                </thead>
                <tbody>
                  ${dash.recentMatches.map((m) => `
                    <tr>
                      <td>
                        <div style="font-weight:600">${esc(m.label)}</div>
                        <div style="font-size:11px;color:var(--text-muted)">${fmtRelative(m.recordedAtUtc)}</div>
                      </td>
                      <td style="color:var(--text-secondary)">${esc(m.sessionName || '—')}</td>
                      <td class="mono">${m.placement ? `#${m.placement}` : `<span class="badge badge-warn">Edit</span>`}</td>
                      <td class="mono">${m.eliminations !== null && m.eliminations !== undefined ? m.eliminations : '—'}</td>
                      <td class="mono" style="color:var(--text-secondary)">${fmtDuration(m.durationSeconds)}</td>
                      <td class="mono" style="color:var(--accent);font-weight:600">${m.tournamentId ? m.computedPoints : '—'}</td>
                      <td style="text-align:right">
                        <button class="icon-btn dash-edit-match" data-id="${esc(m.id)}" title="Edit match stats">${icon('edit', 14)}</button>
                      </td>
                    </tr>
                  `).join('')}
                </tbody>
              </table>
            </div>`}
      </div>`,

    recentSessions: () => `
      <div class="card">
        <div class="card-header">
          <div class="card-title">${icon('sessions', 15)}<span>Recent Sessions</span></div>
          <button class="btn btn-sm btn-ghost" id="dash-sessions-link" type="button">All Sessions</button>
        </div>
        ${dash.recentSessions.length === 0
          ? emptyState({
              iconName: 'sessions',
              title: 'No sessions yet',
              desc: 'Each session tracks your games sequentially and backs up replays into its own folder.'
            })
          : `<div class="stack-8">
              ${dash.recentSessions.map((ses) => `
                <div class="inline-list-row">
                  <div style="min-width:0">
                    <div class="row" style="gap:7px">
                      <span style="font-weight:600;white-space:nowrap;overflow:hidden;text-overflow:ellipsis">${esc(ses.name)}</span>
                      ${ses.status === 'active' ? `<span class="badge badge-volt">LIVE</span>` : ''}
                    </div>
                    <div style="font-size:11.5px;color:var(--text-muted)">${esc(ses.mode || '—')} · ${fmtRelative(ses.startedAtUtc)}</div>
                  </div>
                  <div class="row" style="gap:10px;flex-shrink:0">
                    <span class="badge">${ses.matchCount} games</span>
                    ${ses.totalPoints > 0 ? `<span class="mono" style="color:var(--accent);font-size:12px;font-weight:600">${ses.totalPoints} pts</span>` : ''}
                  </div>
                </div>
              `).join('')}
            </div>`}
      </div>`,

    recentClips: () => `
      <div class="card">
        <div class="card-header">
          <div class="card-title">${icon('clips', 15)}<span>Recent Clips</span></div>
          <button class="btn btn-sm btn-ghost" id="dash-all-clips" type="button">Browse Library</button>
        </div>
        ${dash.recentClips.length === 0
          ? emptyState({
              iconName: 'clips',
              title: 'No clips indexed yet',
              desc: 'Clips are optional. Enable them in Settings by choosing your clips folder, then scan here.',
              actionHtml: `<button class="btn btn-sm" id="dash-scan-clips" type="button">${icon('refresh', 14)}<span>Scan Clips</span></button>`
            })
          : `<div class="clips-grid" style="grid-template-columns:repeat(2,minmax(0,1fr))">
              ${dash.recentClips.map((c) => `
                <div class="clip-card">
                  <div class="clip-thumb dash-play-clip" data-id="${esc(c.id)}" style="height:106px">
                    <div class="clip-thumb-top">
                      <span class="badge">${esc(c.folderGroup)}</span>
                      ${c.matchLabel ? `<span class="badge badge-cyan">${esc(c.matchLabel)}</span>` : ''}
                    </div>
                    <div class="clip-play-btn">${icon('play', 16)}</div>
                    <div class="clip-thumb-bottom">${fmtBytes(c.fileSizeBytes)}</div>
                  </div>
                  <div class="clip-body">
                    <div class="clip-name" title="${esc(c.fileName)}">${esc(c.fileName)}</div>
                    <div style="font-size:11px;color:var(--text-muted)">${fmtRelative(c.modifiedAtUtc)}</div>
                  </div>
                </div>
              `).join('')}
            </div>`}
      </div>`
  };

  const ordered = (cust.dashboardWidgets || [])
    .slice()
    .sort((a, b) => a.order - b.order)
    .filter((w) => widgets[w.id] && w.visible !== false && (w.id !== 'recentClips' || dash.clipsEnabled));

  root.innerHTML = ordered.length === 0
    ? `<div class="card">${emptyState({
        iconName: 'layout',
        title: 'All dashboard widgets are hidden',
        desc: 'Turn widgets back on in Customization → Dashboard Layout.'
      })}<div class="row" style="justify-content:center;margin-top:12px"><button class="btn btn-sm btn-primary" id="dash-open-cust" type="button">${icon('palette', 14)}<span>Open Customization</span></button></div></div>`
    : `<div class="widget-grid">
        ${ordered.map((w) => `<section class="widget-slot span-${w.span === 2 ? 2 : 1}" data-widget="${w.id}" aria-label="${esc(WIDGET_LABELS[w.id] || w.id)}">${widgets[w.id]()}</section>`).join('')}
      </div>`;

  // Wire buttons (all optional — widgets can be hidden by the user)
  root.querySelector('#dash-open-cust')?.addEventListener('click', () => ctx.navigate('customization'));
  root.querySelector('#dash-start-session')?.addEventListener('click', () => ctx.openStartSessionModal());
  root.querySelector('#dash-empty-start')?.addEventListener('click', () => ctx.openStartSessionModal());
  root.querySelector('#dash-empty-import')?.addEventListener('click', () => ctx.navigate('sessions', { openImport: true }));
  root.querySelector('#dash-copy-demos')?.addEventListener('click', async () => {
    await invoke('clipboard:copy', { text: s.replaySourceFolder || '' });
    toast('Demos folder path copied to clipboard.', 'ok');
  });
  root.querySelector('#dash-stop-session')?.addEventListener('click', async () => {
    await invoke('sessions:stop');
    toast('Session stopped.', 'ok');
    await ctx.refreshShellStatus();
    ctx.navigate('dashboard');
  });
  root.querySelector('#dash-view-sessions')?.addEventListener('click', () => ctx.navigate('sessions'));
  root.querySelector('#dash-sessions-link')?.addEventListener('click', () => ctx.navigate('sessions'));
  root.querySelector('#dash-all-matches')?.addEventListener('click', () => ctx.navigate('matches'));
  root.querySelector('#dash-all-clips')?.addEventListener('click', () => ctx.navigate('clips'));
  root.querySelector('#dash-all-tournaments')?.addEventListener('click', () => ctx.navigate('tournaments'));
  root.querySelector('#dash-create-tourney')?.addEventListener('click', () => ctx.navigate('tournaments', { openNew: true }));
  root.querySelector('#dash-scan-clips')?.addEventListener('click', async () => {
    const list = await invoke('clips:scan');
    toast(`Indexed ${list.length} clip(s).`, 'ok');
    await ctx.refreshShellStatus();
    ctx.navigate('dashboard');
  });

  root.querySelectorAll('.dash-edit-match').forEach((btn) => {
    btn.addEventListener('click', () => {
      const m = dash.recentMatches.find((x) => x.id === btn.dataset.id);
      if (m) ctx.openEditMatchModal(m, tournaments, () => ctx.navigate('dashboard'));
    });
  });

  root.querySelectorAll('.dash-play-clip').forEach((el) => {
    el.addEventListener('click', () => {
      const c = dash.recentClips.find((x) => x.id === el.dataset.id);
      if (c) ctx.openClipPlayerModal(c, dash.recentMatches, () => ctx.navigate('dashboard'));
    });
  });

  const renderTelemetry = () => {
    const hist = ctx.appState.sysHistory || [];
    const latest = hist[hist.length - 1];
    if (!latest) return;

    const setText = (id, val) => { const el = root.querySelector(id); if (el) el.textContent = val; };
    setText('#d-cpu-val', latest.cpuPercent !== null && latest.cpuPercent !== undefined ? `${latest.cpuPercent.toFixed(1)}%` : 'N/A');
    setText('#d-cpu-sub', latest.hardware?.cpuName ? `${latest.hardware.cpuCores}C/${latest.hardware.cpuThreads}T · Temp: N/A` : 'Hardware info unavailable');
    if (root.querySelector('#spark-cpu')) drawSparkline(root.querySelector('#spark-cpu'), hist.map((x) => x.cpuPercent), getComputedStyle(document.documentElement).getPropertyValue('--accent-2').trim() || '#22D3EE', 100);

    setText('#d-ram-val', `${latest.ramPercent.toFixed(1)}%`);
    setText('#d-ram-sub', `${fmtBytes(latest.ramUsedBytes)} / ${fmtBytes(latest.ramTotalBytes)}`);
    if (root.querySelector('#spark-ram')) drawSparkline(root.querySelector('#spark-ram'), hist.map((x) => x.ramPercent), getComputedStyle(document.documentElement).getPropertyValue('--accent').trim() || '#C8F135', 100);

    setText('#d-net-val', fmtKbps(latest.netDownKbps));
    setText('#d-net-sub', `Upload: ${fmtKbps(latest.netUpKbps)}`);
    if (root.querySelector('#spark-net')) drawSparkline(root.querySelector('#spark-net'), hist.map((x) => x.netDownKbps), '#60A5FA', 'auto');

    setText('#d-gpu-val', latest.gpuPercent !== null && latest.gpuPercent !== undefined ? `${latest.gpuPercent.toFixed(1)}%` : 'N/A');
    setText('#d-gpu-sub', latest.hardware?.gpuName || 'No GPU counter exposed');
    if (root.querySelector('#spark-gpu')) drawSparkline(root.querySelector('#spark-gpu'), hist.map((x) => x.gpuPercent), '#A78BFA', 100);
  };

  renderTelemetry();
  const unsubSys = on('system:snapshot', renderTelemetry);
  const unsubArchived = on('replay:archived', () => ctx.navigate('dashboard'));
  const timer = setInterval(() => {
    const tEl = root.querySelector('#dash-session-timer');
    if (tEl && active) tEl.textContent = fmtElapsed(active.startedAtUtc);
  }, 1000);

  return () => {
    unsubSys();
    unsubArchived();
    clearInterval(timer);
  };
}
