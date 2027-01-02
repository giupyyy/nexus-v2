import { invoke } from '../bridge.js';
import { icon } from '../icons.js';
import { esc, toast, openModal, fmtDateTime, fmtRelative, fmtBytes, fmtDuration } from '../ui.js';

const KIND_LABELS = { session: 'Session', match: 'Match', tournament: 'Tournament', tracked_match: 'Tracked match' };
const BACKUP_KIND_LABELS = { auto: 'Automatic', manual: 'Manual', safety: 'Safety (before restore)', 'pre-update': 'Before update', backup: 'Backup' };
const ARCHIVE_KIND_LABELS = { missing_file: 'Missing file', missing_folder: 'Missing folder', duplicate_entry: 'Duplicate entry', orphan_file: 'Orphan file' };

export async function renderData(root, ctx, options = {}) {
  let data = null;
  let health = null;
  let storage = null;
  let fullHealth = null;
  let timing = null;
  let repairResult = null;
  let offPcResult = null;
  let storageReport = null;
  let storageReportError = '';
  let offPcFolder = '';
  let pendingFocus = options?.focus || '';
  try { offPcFolder = localStorage.getItem('nexus-offpc-folder') || ''; } catch { }

  const saveOffPcFolder = () => {
    try { if (offPcFolder) localStorage.setItem('nexus-offpc-folder', offPcFolder); else localStorage.removeItem('nexus-offpc-folder'); } catch { }
  };

  const folderLeaf = (p) => {
    const parts = String(p || '').trim().split(/[\\/]+/).filter(Boolean);
    return parts.length ? parts[parts.length - 1] : '';
  };

  const paintOffPcFolder = () => {
    const input = root.querySelector('#offpc-folder');
    const value = String(input?.value ?? offPcFolder ?? '').trim();
    const card = root.querySelector('[data-folder-card="offpc-folder"]');
    const nameEl = root.querySelector('#offpc-folder-fname');
    const pathEl = root.querySelector('#offpc-folder-fpath');
    if (card) card.classList.toggle('is-empty', !value);
    if (nameEl) nameEl.textContent = value ? folderLeaf(value) : 'No folder selected';
    if (pathEl) {
      pathEl.textContent = value || 'Choose a USB drive, OneDrive folder or another folder';
      pathEl.title = value;
    }
  };

  const focusCard = (id) => {
    const target = id ? root.querySelector('#' + id) : null;
    if (!target) return false;
    target.scrollIntoView({ behavior: 'smooth', block: 'start' });
    target.classList.remove('data-focus');
    void target.offsetWidth;
    target.classList.add('data-focus');
    setTimeout(() => target.classList.remove('data-focus'), 1600);
    return true;
  };

  const refreshStorageReport = async () => {
    try {
      const res = await invoke('studio:storageReport');
      if (res && res.ok !== false) {
        storageReport = res;
        storageReportError = '';
      } else {
        storageReport = null;
        storageReportError = res?.message || 'Storage report unavailable.';
      }
    } catch (err) {
      storageReport = null;
      storageReportError = err?.message || 'Storage report unavailable.';
    }
  };

  const load = async () => {
    try {
      const [diag, scan, store, full, timingRes] = await Promise.all([
        invoke('data:diagnostics'),
        invoke('archive:health').catch(() => null),
        invoke('storage:overview').catch(() => null),
        invoke('health:check').catch(() => null),
        invoke('replayTiming:check').catch(() => null),
        refreshStorageReport()
      ]);
      data = diag;
      health = scan;
      storage = store;
      fullHealth = full;
      timing = timingRes;
    } catch (err) {
      root.innerHTML = `<div class="notice-bar warn">${icon('info', 16)}<span>Could not load data diagnostics: ${esc(err.message)}</span></div>`;
      return;
    }
    render();
  };

  const confirmRestore = async (backup, knownPreview) => {
    let preview = knownPreview || null;
    if (!preview) {
      try {
        const info = await invoke('data:inspectBackup', { path: backup.path });
        if (info && info.valid === false) { toast(`Cannot restore this file: ${info.message || 'invalid backup'}`, 'error'); return; }
        preview = info?.preview || null;
        if (info?.backup) backup = { ...backup, ...info.backup };
      } catch { }
    }
    const previewHtml = preview ? `
      <div class="row-wrap" style="margin:10px 0">
        <span class="stat-chip">Sessions <strong>${preview.sessions ?? 0}</strong></span>
        <span class="stat-chip">Matches <strong>${preview.matches ?? 0}</strong></span>
        <span class="stat-chip">Tracked <strong>${preview.trackedMatches ?? 0}</strong></span>
        <span class="stat-chip">Tournaments <strong>${preview.tournaments ?? 0}</strong></span>
        <span class="stat-chip">Clips <strong>${preview.clips ?? 0}</strong></span>
      </div>
      <div class="data-row-sub">${preview.profileName ? `Profile: ${esc(preview.profileName)} · ` : ''}${preview.latestActivityUtc ? `Latest activity: ${esc(fmtDateTime(preview.latestActivityUtc))}` : 'No activity recorded yet'}</div>` : '';
    openModal({
      title: 'Restore this backup?',
      bodyHtml: `
        <div class="notice-bar warn">
          ${icon('shield', 16)}
          <span>This replaces all current NEXUS data with the chosen backup. Your current database is saved first as a safety backup, so nothing is lost.</span>
        </div>
        <div class="data-row">
          <div>
            <div class="data-row-title">${esc(backup.name)}</div>
            <div class="data-row-sub">${esc(backup.createdAtUtc ? fmtDateTime(backup.createdAtUtc) : 'Imported file')}${backup.sizeBytes ? ` · ${fmtBytes(backup.sizeBytes)}` : ''}</div>
          </div>
        </div>
        ${previewHtml}`,
      footerHtml: `<button class="btn btn-ghost" id="dr-cancel" type="button">Cancel</button><button class="btn btn-danger" id="dr-confirm" type="button">${icon('rotate', 14)}<span>Restore Backup</span></button>`,
      onMount: (el, close) => {
        el.querySelector('#dr-cancel').addEventListener('click', close);
        el.querySelector('#dr-confirm').addEventListener('click', async () => {
          try {
            const r = await invoke('data:restoreBackup', { path: backup.path });
            close();
            toast(r?.message || 'Database restored.', 'ok');
            repairResult = null;
            await ctx.reloadCustomization?.();
            await ctx.refreshShellStatus();
            await load();
          } catch (err) {
            toast(err.message, 'error');
          }
        });
      }
    });
  };

  const render = () => {
    if (!data) return;
    const d = data.database || {};
    const backups = data.backups || [];
    const deleted = data.deleted || [];
    const crash = data.crashLog || {};
    const autoCount = backups.filter((b) => b.kind === 'auto').length;
    const hc = fullHealth;
    const hcChecks = hc?.checks || [];
    const sr = storageReport;
    const srSafe = sr ? Number(sr.reclaimableBytes ?? sr.staleTempBytes ?? 0) : 0;
    const srTempBytes = sr ? Number(sr.tempBytes ?? 0) : 0;
    const srTempDirs = sr ? Number(sr.staleTempDirs ?? sr.tempDirs ?? 0) : 0;

    root.innerHTML = `
      <div class="stack-16 data-page">
        <div class="notice-bar">
          ${icon('shield', 16)}
          <span>Your data stays on this PC. NEXUS keeps automatic backups, lets you undo deletes and can repair its own database. Your original replay files are never touched.</span>
        </div>

        <div class="stat-grid-6">
          <div class="stat-tile"><b>${d.sessions ?? 0}</b><span>Sessions</span></div>
          <div class="stat-tile"><b>${d.matches ?? 0}</b><span>Matches</span></div>
          <div class="stat-tile"><b>${d.trackedMatches ?? 0}</b><span>Tracked matches</span></div>
          <div class="stat-tile"><b>${d.tournaments ?? 0}</b><span>Tournaments</span></div>
          <div class="stat-tile"><b>${fmtBytes((d.databaseBytes ?? 0) + (d.walBytes ?? 0))}</b><span>Database size</span></div>
          <div class="stat-tile"><b>${backups.length}/${data.maxBackups ?? 10}</b><span>Backups kept</span></div>
        </div>

        <!-- Full health check -->
        <section class="card stack-12" id="health-check-card">
          <div class="card-header" style="margin-bottom:4px">
            <div>
              <div class="card-title">${icon('shield', 15)}<span>Full Health Check</span></div>
              <div class="card-sub">${hc ? `Checked ${esc(fmtRelative(hc.checkedAtUtc))} · ${esc(hc.summary || '')}` : 'One check over the database, replay archive, replay copies, tracking, clips, backups, disk space and app data.'}</div>
            </div>
            <span class="badge ${hc?.overall === 'ok' ? 'badge-ok' : hc?.overall === 'fail' ? 'badge-danger' : hc ? 'badge-warn' : ''}" id="health-overall-badge">${!hc ? 'Not checked' : hc.overall === 'ok' ? 'All healthy' : hc.overall === 'fail' ? 'Needs repair' : 'Warnings'}</span>
          </div>
          ${!hc
            ? `<div class="mini-empty">${icon('shield', 15)}<span>Press “Run Health Check” to check everything.</span></div>`
            : `<div class="notice-bar ${hc.overall === 'ok' ? '' : 'warn'}" id="health-overall-bar">${icon(hc.overall === 'ok' ? 'check' : 'info', 15)}<span>${esc(hc.summary || '')}${hc.overall === 'ok' ? '' : ' Review the flagged checks below and use Fix or open the related page.'}</span></div>
              <div class="data-list" id="health-check-list">
                ${hcChecks.map((c) => `
                  <div class="data-row health-check-row" data-check="${esc(c.id)}" data-status="${esc(c.status)}">
                    <div class="data-row-main">
                      <div class="data-row-title">${esc(c.title || c.id)} <span class="badge ${c.status === 'ok' ? 'badge-ok' : c.status === 'fail' ? 'badge-danger' : 'badge-warn'}">${c.status === 'ok' ? 'OK' : c.status === 'warn' ? 'Warning' : 'Failed'}</span></div>
                      <div class="data-row-sub">${esc(c.summary || '')}${c.detail ? ` · ${esc(c.detail)}` : ''}</div>
                    </div>
                    <div class="row-wrap" style="gap:6px;justify-content:flex-end">
                      ${c.fixable ? `<button class="btn btn-sm btn-primary health-fix-btn" data-id="${esc(c.fixId || c.id)}" type="button">${icon('refresh', 13)}<span>${esc(c.fixLabel || 'Fix')}</span></button>` : ''}
                      ${c.route && c.status !== 'ok' ? `<button class="btn btn-sm health-open-route" data-route="${esc(c.route)}" type="button">${icon('external', 13)}<span>Open</span></button>` : ''}
                    </div>
                  </div>`).join('')}
              </div>`}
          <div class="row-wrap">
            <button class="btn btn-sm btn-primary" id="health-recheck" type="button">${icon('refresh', 14)}<span>Run Health Check</span></button>
          </div>
        </section>

        <div class="grid-12 settings-grid">
          <div class="col-span-7 stack-16">
            <!-- Off-PC backup -->
            <section class="card stack-12" id="offpc-backup-card">
              <div class="card-header" style="margin-bottom:4px">
                <div>
                  <div class="card-title">${icon('hardDrive', 15)}<span>Off-PC Backup</span></div>
                  <div class="card-sub">Save a verified copy of your NEXUS database to a USB drive, OneDrive or another folder. Older copies are never deleted.</div>
                </div>
                <span class="badge">Verified copy</span>
              </div>
              <div class="field">
                <label class="field-label" for="offpc-folder">Off-PC folder</label>
                <input class="sr-only" id="offpc-folder" value="${esc(offPcFolder)}" placeholder="USB drive, OneDrive or another folder" spellcheck="false" tabindex="-1" aria-hidden="true" />
                <div class="folder-card ${offPcFolder ? '' : 'is-empty'}" data-folder-card="offpc-folder" data-empty-title="No folder selected" data-empty-sub="Choose a USB drive, OneDrive folder or another folder">
                  <span class="folder-card-ic" aria-hidden="true">${icon('folder', 16)}</span>
                  <div class="folder-card-info">
                    <span class="folder-card-name" id="offpc-folder-fname">${esc(offPcFolder ? folderLeaf(offPcFolder) : 'No folder selected')}</span>
                    <span class="folder-card-path mono" id="offpc-folder-fpath" title="${esc(offPcFolder)}">${esc(offPcFolder || 'Choose a USB drive, OneDrive folder or another folder')}</span>
                  </div>
                  <div class="folder-card-actions">
                    <button class="btn btn-sm" id="offpc-browse" type="button">${icon('folder', 13)}<span>Change Folder…</span></button>
                  </div>
                </div>
                <div class="field-hint" style="margin-top:5px">Choose a USB drive, OneDrive folder or another folder outside NEXUS data. NEXUS checks the new backup and records its SHA-256 checksum.</div>
              </div>
              <div class="row-wrap">
                <button class="btn btn-sm btn-primary" id="offpc-export" type="button">${icon('download', 14)}<span>Export Backup</span></button>
                <button class="btn btn-sm" id="offpc-test" type="button">${icon('check', 14)}<span>Test Restore</span></button>
              </div>
              ${offPcResult
                ? `<div class="notice-bar ${offPcResult.ok ? '' : 'warn'}" id="offpc-result">${icon(offPcResult.ok ? 'check' : 'info', 15)}<span>${esc(offPcResult.message || '')}${offPcResult.path ? ` · <span class="mono">${esc(offPcResult.path)}</span>` : ''}${offPcResult.sizeBytes ? ` · ${fmtBytes(offPcResult.sizeBytes)}` : ''}</span></div>`
                : `<div class="data-row-sub" id="offpc-result">Export a backup to a USB drive or OneDrive, then use Test Restore to check the copy.</div>`}
            </section>

            <!-- Automatic backups -->
            <section class="card stack-12" id="backups-card">
              <div class="card-header" style="margin-bottom:4px">
                <div>
                  <div class="card-title">${icon('hardDrive', 15)}<span>Automatic &amp; Manual Backups</span></div>
                  <div class="card-sub">One automatic backup is made per day on first start. NEXUS keeps the newest ${data.maxBackups ?? 10} backups in total and deletes the oldest when a new one is created.</div>
                </div>
                <span class="badge ${autoCount > 0 ? 'badge-ok' : ''}">${autoCount} automatic</span>
              </div>
              <div class="mono" style="font-size:11px;color:var(--text-muted)">Backup folder: ${esc(data.backupDirectory || '')}</div>
              <div class="row-wrap">
                <button class="btn btn-sm btn-primary" id="data-backup-now" type="button">${icon('download', 14)}<span>Back Up Now</span></button>
                <button class="btn btn-sm" id="data-export" type="button">${icon('external', 14)}<span>Export Backup (.db)…</span></button>
                <button class="btn btn-sm" id="data-import" type="button">${icon('upload', 14)}<span>Import Backup (.db)…</span></button>
                <button class="btn btn-sm" id="data-open-backups" type="button">${icon('folder', 14)}<span>Open Backup Folder</span></button>
                <button class="btn btn-sm btn-ghost" id="data-backup-settings" type="button">${icon('settings', 14)}<span>Change Folder</span></button>
              </div>
              ${backups.length === 0
                ? `<div class="mini-empty">${icon('hardDrive', 15)}<span>No backups yet. NEXUS creates the first automatic backup on the next start, or press “Back Up Now”.</span></div>`
                : `<div class="data-list">
                    ${backups.map((b) => `
                      <div class="data-row">
                        <div class="data-row-main">
                          <div class="data-row-title">${esc(b.name)} <span class="badge ${b.kind === 'auto' ? 'badge-ok' : b.kind === 'safety' ? 'badge-warn' : ''}">${esc(BACKUP_KIND_LABELS[b.kind] || 'Backup')}</span></div>
                          <div class="data-row-sub">${esc(fmtDateTime(b.createdAtUtc))} · ${fmtBytes(b.sizeBytes)}</div>
                        </div>
                        <button class="btn btn-sm data-restore-backup" data-path="${esc(b.path)}" type="button">${icon('rotate', 13)}<span>Restore</span></button>
                      </div>`).join('')}
                  </div>`}
            </section>

            <!-- Undo delete -->
            <section class="card stack-12">
              <div class="card-header" style="margin-bottom:4px">
                <div>
                  <div class="card-title">${icon('rotate', 15)}<span>Recently Deleted — Undo</span></div>
                  <div class="card-sub">Deleting a session, match, tournament or tracked match keeps a copy here. Restore it at any time. Original replay files are never deleted.</div>
                </div>
                <span class="badge">${deleted.length}</span>
              </div>
              ${deleted.length === 0
                ? `<div class="mini-empty">${icon('trash', 15)}<span>Nothing deleted recently. Deleted items appear here so you can undo a delete even after restarting NEXUS.</span></div>`
                : `<div class="data-list">
                    ${deleted.map((it) => `
                      <div class="data-row">
                        <div class="data-row-main">
                          <div class="data-row-title">${esc(it.label || 'Deleted item')} <span class="badge">${esc(KIND_LABELS[it.kind] || it.kind)}</span></div>
                          <div class="data-row-sub">Deleted ${esc(fmtRelative(it.deletedAtUtc))} · ${esc(fmtDateTime(it.deletedAtUtc))}</div>
                        </div>
                        <button class="btn btn-sm data-restore-deleted" data-id="${esc(it.id)}" type="button">${icon('rotate', 13)}<span>Restore</span></button>
                      </div>`).join('')}
                  </div>`}
            </section>
          </div>

          <div class="col-span-5 stack-16">
            <!-- Storage usage & cleanup planner -->
            <section class="card stack-12" id="storage-card">
              <div class="card-header" style="margin-bottom:4px">
                <div>
                  <div class="card-title">${icon('hardDrive', 15)}<span>Storage Usage</span></div>
                  <div class="card-sub">Shows disk use for replays, clips, backups, the mirror folder and the database. Moving old replays never deletes files.</div>
                </div>
                <span class="badge" id="storage-total-badge">${storage ? fmtBytes(storage.totalBytes ?? 0) : '—'}</span>
              </div>
              ${!storage ? `<div class="mini-empty">${icon('info', 15)}<span>Storage sizes are not available yet.</span></div>` : `
                <div class="row-wrap">
                  <span class="stat-chip">Archive <strong>${fmtBytes(storage.archiveBytes ?? 0)}</strong></span>
                  <span class="stat-chip">Clips <strong>${fmtBytes(storage.clipsBytes ?? 0)}</strong></span>
                  <span class="stat-chip">Backups <strong>${fmtBytes(storage.backupsBytes ?? 0)}</strong></span>
                  <span class="stat-chip">Mirror <strong>${fmtBytes(storage.mirrorBytes ?? 0)}</strong></span>
                  <span class="stat-chip">Database <strong>${fmtBytes(storage.databaseBytes ?? 0)}</strong></span>
                </div>
                <div class="data-row-sub">Replay files: ${storage.replayFileCount ?? 0} · ${fmtBytes(storage.replayBytes ?? 0)}. Mirror folder: <span class="mono">${esc(storage.mirrorPath || '')}</span></div>
                ${(storage.sessions || []).length === 0
                  ? `<div class="mini-empty">${icon('folder', 15)}<span>No session replay files yet.</span></div>`
                  : `<div class="data-list" id="storage-session-list">
                      ${storage.sessions.map((s) => `
                        <label class="data-row storage-session-row" style="cursor:pointer">
                          <input type="checkbox" class="storage-session-cb" data-id="${esc(s.id)}" />
                          <div class="data-row-main" style="margin-left:8px;min-width:0;flex:1">
                            <div class="data-row-title">${esc(s.name)} ${s.missingFiles ? '<span class="badge badge-warn">Missing file</span>' : ''}</div>
                            <div class="data-row-sub">${esc(s.game || 'Any game')} · ${s.fileCount ?? 0} file${(s.fileCount ?? 0) === 1 ? '' : 's'} · ${fmtBytes(s.replayBytes ?? 0)}</div>
                          </div>
                        </label>`).join('')}
                    </div>`}
              `}
              <div class="row-wrap">
                <button class="btn btn-sm" id="storage-move-btn" type="button" ${storage ? '' : 'disabled'}>${icon('folder', 14)}<span>Move Selected…</span></button>
              </div>
            </section>

            <!-- Reclaimable space: temp exports, backups, old exports -->
            <section class="card stack-12 storage-cleanup-card" id="storage-cleanup-card">
              <div class="card-header" style="margin-bottom:4px">
                <div>
                  <div class="card-title">${icon('trash', 15)}<span>Reclaimable space</span></div>
                  <div class="card-sub">Clean only NEXUS temporary work folders. Your clips, replays and exports are never deleted here.</div>
                </div>
                <span class="badge ${sr && srSafe > 0 ? 'badge-warn' : sr ? 'badge-ok' : ''}">${sr ? fmtBytes(srSafe) : '—'}</span>
              </div>
              ${!sr
                ? `<div class="mini-empty">${icon('info', 15)}<span>${esc(storageReportError || 'Storage report unavailable.')}</span></div>`
                : `
                <div class="storage-cleanup-list">
                  <div class="storage-cleanup-row" data-cleanup="temp">
                    <div class="storage-cleanup-main">
                      <div class="data-row-title">Temporary export files <span class="badge ${srSafe > 0 ? 'badge-warn' : 'badge-ok'}">${fmtBytes(srSafe)}</span></div>
                      <div class="data-row-sub">${srTempDirs} old work folder${srTempDirs === 1 ? '' : 's'} · failed or closed exports are cleaned here. Temp total: ${fmtBytes(srTempBytes)}.</div>
                      <div class="mono storage-cleanup-path" title="${esc(sr.tempPath || '')}">${esc(sr.tempPath || '')}</div>
                    </div>
                    <button class="btn btn-sm" id="storage-clean-temp" type="button" ${srSafe > 0 ? '' : 'disabled'}>${icon('trash', 13)}<span>Clean temporary export files</span></button>
                  </div>
                  <div class="storage-cleanup-row" data-cleanup="backups">
                    <div class="storage-cleanup-main">
                      <div class="data-row-title">Backups <span class="badge">${sr.backupCount ?? 0} file${(sr.backupCount ?? 0) === 1 ? '' : 's'}</span></div>
                      <div class="data-row-sub">${fmtBytes(sr.backupBytes ?? 0)} in the backup folder. Old backups are kept by rotation.</div>
                      <div class="mono storage-cleanup-path" title="${esc(sr.backupPath || '')}">${esc(sr.backupPath || '')}</div>
                    </div>
                    <button class="btn btn-sm" id="storage-open-backups" type="button">${icon('folder', 13)}<span>Open backup folder</span></button>
                  </div>
                  <div class="storage-cleanup-row" data-cleanup="exports">
                    <div class="storage-cleanup-main">
                      <div class="data-row-title">Exports folder <span class="badge">${sr.exportCount ?? 0} video${(sr.exportCount ?? 0) === 1 ? '' : 's'}</span></div>
                      <div class="data-row-sub">${fmtBytes(sr.exportBytes ?? 0)} · ${sr.staleExportCount ?? 0} older than 30 days (${fmtBytes(sr.staleExportBytes ?? 0)}). Old exports are not deleted automatically.</div>
                      <div class="mono storage-cleanup-path" title="${esc(sr.exportPath || '')}">${esc(sr.exportPath || '')}</div>
                    </div>
                    <button class="btn btn-sm" id="storage-open-exports" type="button">${icon('folder', 13)}<span>Open exports folder</span></button>
                  </div>
                </div>
                <div class="storage-cleanup-note">
                  <strong>Safe to clean now: ${fmtBytes(srSafe)}.</strong>
                  Only NEXUS temporary work folders are removed. Your clips, replays and exports are never deleted here.
                </div>`}
              <div class="row-wrap">
                <button class="btn btn-sm btn-ghost" id="storage-refresh-report" type="button">${icon('refresh', 13)}<span>Refresh report</span></button>
              </div>
            </section>

            <!-- Archive health -->
            <section class="card stack-12" id="archive-health-card">
              <div class="card-header" style="margin-bottom:4px">
                <div>
                  <div class="card-title">${icon('folder', 15)}<span>Archive Health</span></div>
                  <div class="card-sub">Checks archived replay files, session folders and duplicate entries. Repairs never delete files from disk.</div>
                </div>
                <span class="badge ${health?.ok ? 'badge-ok' : 'badge-warn'}" id="archive-health-badge">${!health ? 'Not checked' : health.ok ? 'Healthy' : 'Needs attention'}</span>
              </div>
              ${!health ? `<div class="mini-empty">${icon('info', 15)}<span>Archive health has not been checked yet.</span></div>` : `
                <div class="row-wrap">
                  <span class="stat-chip">Files <strong>${health.existingFiles}/${health.totalMatches}</strong></span>
                  <span class="stat-chip">Missing <strong>${health.missingFiles}</strong></span>
                  <span class="stat-chip">Folders <strong>${health.missingFolders}</strong></span>
                  <span class="stat-chip">Duplicates <strong>${health.duplicateEntries}</strong></span>
                  <span class="stat-chip">Orphans <strong>${health.orphanFiles}</strong></span>
                  <span class="stat-chip">Size <strong>${fmtBytes(health.archiveBytes ?? 0)}</strong></span>
                </div>
                ${health.issues?.length
                  ? `<div class="data-list" id="archive-issue-list">
                      ${health.issues.slice(0, 40).map((it) => `
                        <div class="data-row archive-issue-row" data-kind="${esc(it.kind)}">
                          <div class="data-row-main">
                            <div class="data-row-title">${esc(it.label || it.fileName || 'Archive item')} <span class="badge ${it.kind === 'orphan_file' ? '' : 'badge-warn'}">${esc(ARCHIVE_KIND_LABELS[it.kind] || it.kind)}</span></div>
                            <div class="data-row-sub">${esc([it.sessionName, it.detail].filter(Boolean).join(' · '))}</div>
                            ${it.path ? `<div class="mono" style="font-size:11px;color:var(--text-muted);white-space:nowrap;overflow:hidden;text-overflow:ellipsis" title="${esc(it.path)}">${esc(it.path)}</div>` : ''}
                          </div>
                          <div class="row-wrap" style="gap:6px;justify-content:flex-end">
                            ${it.canRelink ? `<button class="btn btn-sm archive-relink" data-id="${esc(it.matchId)}" data-label="${esc(it.label || it.fileName || '')}" type="button">${icon('search', 13)}<span>Find File…</span></button>` : ''}
                            ${it.canRemove ? `<button class="btn btn-sm btn-ghost archive-remove" data-id="${esc(it.matchId)}" data-label="${esc(it.label || it.fileName || '')}" type="button">${icon('trash', 13)}<span>Remove Entry</span></button>` : ''}
                            ${it.kind === 'orphan_file' ? `<button class="btn btn-sm btn-ghost archive-copy-path" data-path="${esc(it.path)}" type="button">${icon('copy', 13)}<span>Copy Path</span></button>` : ''}
                          </div>
                        </div>`).join('')}
                    </div>
                    ${(health.issues.length > 40) ? `<div class="data-row-sub">Showing 40 of ${health.issues.length} items. The first 100 orphan files are listed.</div>` : ''}`
                  : `<div class="mini-empty">${icon('check', 15)}<span>All archived replay files are present and linked correctly.</span></div>`}
              `}
              <div class="row-wrap">
                <button class="btn btn-sm btn-primary" id="archive-scan" type="button">${icon('refresh', 14)}<span>Check Archive</span></button>
                <button class="btn btn-sm" id="data-open-archive" type="button">${icon('folder', 14)}<span>Open Archive Folder</span></button>
              </div>
            </section>

            <!-- Replay timing checks -->
            <section class="card stack-12" id="replay-timing-card">
              <div class="card-header" style="margin-bottom:4px">
                <div>
                  <div class="card-title">${icon('refresh', 15)}<span>Replay Timing Checks</span></div>
                  <div class="card-sub">Checks replay header start time and length against stored matches and session times.</div>
                </div>
                <span class="badge ${!timing ? '' : (timing.issues || []).length ? 'badge-warn' : 'badge-ok'}" id="replay-timing-badge">${!timing ? 'Not checked' : (timing.issues || []).length ? 'Needs attention' : 'Healthy'}</span>
              </div>
              ${!timing ? `<div class="mini-empty">${icon('info', 15)}<span>Timing check is not available yet.</span></div>` : `
                <div class="row-wrap">
                  <span class="stat-chip">Replays <strong>${timing.totalReplays ?? 0}</strong></span>
                  <span class="stat-chip">Missing start <strong>${timing.missingStarts ?? 0}</strong></span>
                  <span class="stat-chip">Missing length <strong>${timing.missingLengths ?? 0}</strong></span>
                  <span class="stat-chip">Unreadable <strong>${timing.unreadableHeaders ?? 0}</strong></span>
                  <span class="stat-chip">Encrypted <strong>${timing.encryptedHeaders ?? 0}</strong></span>
                  <span class="stat-chip">Time changed <strong>${timing.timeMismatches ?? 0}</strong></span>
                  <span class="stat-chip">Far from session <strong>${timing.farFromSessions ?? 0}</strong></span>
                </div>
                ${(timing.issues || []).length
                  ? `<div class="data-list" id="replay-timing-issues">
                      ${timing.issues.map((it) => `
                        <div class="data-row timing-issue" data-kind="${esc(it.kind || '')}">
                          <div class="data-row-main">
                            <div class="data-row-title">${esc(it.label || it.fileName || 'Replay')} <span class="badge ${it.severity === 'error' ? 'badge-danger' : 'badge-warn'}">${esc(it.kind === 'missing_length' ? 'Missing length' : it.kind === 'missing_start' ? 'Missing start' : it.kind === 'unreadable_header' ? 'Unreadable header' : it.kind === 'encrypted_header' ? 'Encrypted' : it.kind === 'time_mismatch' ? 'Time changed' : it.kind === 'far_from_session' ? 'Far from session' : it.kind === 'missing_replay' ? 'Missing replay' : it.kind || 'Timing issue')}</span></div>
                            <div class="data-row-sub">${esc([it.sessionName, it.detail].filter(Boolean).join(' · '))}</div>
                            <div class="data-row-sub">
                              ${it.headerStartUtc ? `Header: ${esc(fmtDateTime(it.headerStartUtc))}` : 'Header start: —'}
                              ${it.headerDurationSeconds != null ? ` · Length ${esc(fmtDuration(it.headerDurationSeconds))}` : ' · Length —'}
                              ${it.storedStartUtc ? ` · Stored: ${esc(fmtDateTime(it.storedStartUtc))}` : ''}
                              ${it.storedDurationSeconds != null ? ` · ${esc(fmtDuration(it.storedDurationSeconds))}` : ''}
                            </div>
                            ${it.path ? `<div class="mono" style="font-size:11px;color:var(--text-muted);white-space:nowrap;overflow:hidden;text-overflow:ellipsis" title="${esc(it.path)}">${esc(it.path)}</div>` : ''}
                          </div>
                          <div class="row-wrap" style="gap:6px;justify-content:flex-end">
                            ${it.canApplyHeader && it.matchId ? `<button class="btn btn-sm timing-apply" data-id="${esc(it.matchId)}" type="button">${icon('check', 13)}<span>Use Header Time</span></button>` : ''}
                            ${it.canDismiss && it.matchId ? `<button class="btn btn-sm btn-ghost timing-dismiss" data-id="${esc(it.matchId)}" type="button">${icon('close', 13)}<span>Dismiss</span></button>` : ''}
                          </div>
                        </div>`).join('')}
                    </div>`
                  : `<div class="mini-empty">${icon('check', 15)}<span>All replay headers have a start time and length, and no timing changes were detected.</span></div>`}
                ${(timing.replays || []).length
                  ? `<div class="table-wrap" style="max-height:320px;overflow:auto">
                      <table class="data-table" id="replay-timing-table">
                        <thead>
                          <tr>
                            <th>Replay</th>
                            <th>Session</th>
                            <th>File</th>
                            <th>Header start</th>
                            <th>Header length</th>
                            <th>Stored start</th>
                            <th>Stored length</th>
                            <th>Status</th>
                          </tr>
                        </thead>
                        <tbody>
                          ${(timing.replays || []).slice(0, 50).map((r) => `
                            <tr title="${esc(r.detail || '')}">
                              <td><strong>${esc(r.label || 'Match')}</strong>${r.headerEncrypted ? ` <span class="badge" title="Encrypted replay internals">${icon('lock', 10)} Enc</span>` : ''}<div class="data-row-sub">${esc(r.detail || '')}</div></td>
                              <td>${esc(r.sessionName || '—')}</td>
                              <td class="mono" style="font-size:11px" title="${esc(r.path || '')}">${esc(r.fileName || '—')}</td>
                              <td style="font-size:11.5px">${r.headerStartUtc ? esc(fmtDateTime(r.headerStartUtc)) : '—'}</td>
                              <td class="mono">${r.headerDurationSeconds != null ? esc(fmtDuration(r.headerDurationSeconds)) : '—'}</td>
                              <td style="font-size:11.5px">${r.storedStartUtc ? esc(fmtDateTime(r.storedStartUtc)) : '—'}</td>
                              <td class="mono">${r.storedDurationSeconds != null ? esc(fmtDuration(r.storedDurationSeconds)) : '—'}</td>
                              <td><span class="badge ${r.status === 'ok' ? 'badge-ok' : r.status === 'warning' ? 'badge-warn' : r.status === 'error' ? 'badge-danger' : ''}">${r.status === 'ok' ? 'OK' : r.status === 'warning' ? 'Review' : r.status === 'error' ? 'Issue' : 'No replay file'}</span></td>
                            </tr>`).join('')}
                        </tbody>
                      </table>
                    </div>
                    ${(timing.replays || []).length > 50 ? `<div class="data-row-sub">Showing first 50 of ${timing.replays.length} replays.</div>` : ''}`
                  : ''}
              `}
              <div class="row-wrap">
                <button class="btn btn-sm btn-primary" id="timing-recheck" type="button">${icon('refresh', 14)}<span>Check Again</span></button>
                <button class="btn btn-sm" id="timing-recheck-links" type="button">${icon('link', 14)}<span>Recheck Clip Links</span></button>
              </div>
            </section>

            <!-- Database health & repair -->
            <section class="card stack-12" id="database-health-card">
              <div class="card-header" style="margin-bottom:4px">
                <div>
                  <div class="card-title">${icon('shield', 15)}<span>Database Health &amp; Repair</span></div>
                  <div class="card-sub">Checks integrity, foreign keys and broken links, then rebuilds indexes and compacts the file.</div>
                </div>
                <span class="badge ${d.integrityOk ? 'badge-ok' : 'badge-warn'}">${d.integrityOk ? 'Integrity OK' : 'Needs attention'}</span>
              </div>
              <div class="mono" style="font-size:11.5px;color:var(--text-muted);white-space:nowrap;overflow:hidden;text-overflow:ellipsis" title="${esc(data.databasePath)}">${esc(data.databasePath)}</div>
              <div class="data-row-sub">
                Integrity: ${esc(d.integrityText || '—')} · Foreign key issues: ${d.foreignKeyIssues ?? 0} · Deleted items: ${d.deletedItems ?? 0}
              </div>
              ${repairResult ? `
                <div class="notice-bar ${repairResult.ok ? '' : 'warn'}">
                  ${icon(repairResult.ok ? 'check' : 'info', 16)}
                  <div>
                    <div><strong>${esc(repairResult.summary || '')}</strong></div>
                    ${(repairResult.actions || []).length ? `<div style="font-size:11.5px;color:var(--text-muted);margin-top:4px">${(repairResult.actions || []).map((a) => esc(a)).join(' · ')}</div>` : ''}
                  </div>
                </div>` : ''}
              <div class="row-wrap">
                <button class="btn btn-sm btn-primary" id="data-repair" type="button">${icon('refresh', 14)}<span>Repair Database</span></button>
                <button class="btn btn-sm" id="data-recheck" type="button">${icon('check', 14)}<span>Check Again</span></button>
                <button class="btn btn-sm" id="data-open-folder" type="button">${icon('folder', 14)}<span>Open Data Folder</span></button>
              </div>
              <div class="mono" style="font-size:11px;color:var(--text-muted)">Backups folder: ${esc(data.backupDirectory || '')}</div>
            </section>

            <!-- Crash log -->
            <section class="card stack-12">
              <div class="card-header" style="margin-bottom:4px">
                <div>
                  <div class="card-title">${icon('info', 15)}<span>Crash Log</span></div>
                  <div class="card-sub">Unexpected errors and startup recovery notes are written here automatically.</div>
                </div>
                <span class="badge">${fmtBytes(crash.sizeBytes ?? 0)}</span>
              </div>
              <div class="mono" style="font-size:11px;color:var(--text-muted);white-space:nowrap;overflow:hidden;text-overflow:ellipsis" title="${esc(crash.path || '')}">${esc(crash.path || '')}</div>
              ${crash.text
                ? `<pre class="crash-log-box">${esc(crash.text)}</pre>`
                : `<div class="mini-empty">${icon('check', 15)}<span>No errors have been logged. Everything is running cleanly.</span></div>`}
              <div class="row-wrap">
                <button class="btn btn-sm" id="data-open-logs" type="button">${icon('folder', 14)}<span>Open Logs Folder</span></button>
                <button class="btn btn-sm btn-ghost" id="data-clear-crash" type="button" ${crash.sizeBytes ? '' : 'disabled'}>${icon('trash', 14)}<span>Clear Log</span></button>
              </div>
            </section>
          </div>
        </div>
      </div>
    `;

    root.querySelector('#health-recheck')?.addEventListener('click', async () => {
      const btn = root.querySelector('#health-recheck');
      if (!btn || btn.disabled) return;
      btn.disabled = true;
      try {
        await load();
        toast(fullHealth?.overall === 'ok' ? 'Health check finished. Everything is healthy.' : 'Health check finished. Review the flagged items.', fullHealth?.overall === 'ok' ? 'ok' : 'warn');
      } catch (err) {
        toast(err.message || 'Could not run the health check.', 'error');
        btn.disabled = false;
      }
    });

    root.querySelectorAll('.health-fix-btn').forEach((btn) => {
      btn.addEventListener('click', async () => {
        if (btn.disabled) return;
        btn.disabled = true;
        try {
          const res = await invoke('health:fix', { id: btn.dataset.id || '' });
          toast(res?.message || 'Fix finished.', res?.ok ? 'ok' : 'warn');
          await ctx.refreshShellStatus?.();
          await load();
        } catch (err) {
          toast(err.message || 'Could not finish the fix.', 'error');
          btn.disabled = false;
        }
      });
    });

    root.querySelectorAll('.health-open-route').forEach((btn) => {
      btn.addEventListener('click', () => {
        const route = btn.dataset.route || '';
        const check = btn.closest('.health-check-row')?.dataset.check || '';
        if (route === 'data') {
          const targets = { archive: 'archive-health-card', database: 'database-health-card', backups: 'backups-card', disk: 'storage-card' };
          if (focusCard(targets[check] || 'health-check-card')) return;
        }
        if (route) ctx.navigate(route);
      });
    });

    root.querySelector('#offpc-folder')?.addEventListener('input', (e) => {
      offPcFolder = e.target.value.trim();
      saveOffPcFolder();
      paintOffPcFolder();
    });

    root.querySelector('#offpc-browse')?.addEventListener('click', async () => {
      try {
        const picked = await invoke('dialog:pickFolder', { title: 'Select off-PC backup folder' });
        if (picked) {
          offPcFolder = picked;
          saveOffPcFolder();
          const input = root.querySelector('#offpc-folder');
          if (input) input.value = picked;
          paintOffPcFolder();
        }
      } catch (err) { toast(err.message || 'Could not open the folder picker.', 'error'); }
    });

    root.querySelector('#offpc-export')?.addEventListener('click', async () => {
      const btn = root.querySelector('#offpc-export');
      if (!btn || btn.disabled) return;
      const inputFolder = root.querySelector('#offpc-folder')?.value.trim() || '';
      offPcFolder = inputFolder;
      saveOffPcFolder();
      if (!offPcFolder) { toast('Choose an off-PC backup folder first.', 'warn'); return; }
      btn.disabled = true;
      try {
        offPcResult = await invoke('backup:exportOffPc', { folder: offPcFolder });
        toast(offPcResult?.message || (offPcResult?.ok ? 'Off-PC backup created.' : 'Could not create the off-PC backup.'), offPcResult?.ok ? 'ok' : 'warn');
        render();
      } catch (err) {
        toast(err.message || 'Could not create the off-PC backup.', 'error');
        btn.disabled = false;
      }
    });

    root.querySelector('#offpc-test')?.addEventListener('click', async () => {
      const btn = root.querySelector('#offpc-test');
      if (!btn || btn.disabled) return;
      const inputFolder = root.querySelector('#offpc-folder')?.value.trim() || '';
      offPcFolder = inputFolder;
      saveOffPcFolder();
      if (!offPcFolder) { toast('Choose an off-PC backup folder first.', 'warn'); return; }
      btn.disabled = true;
      try {
        offPcResult = await invoke('backup:testOffPc', { folder: offPcFolder });
        toast(offPcResult?.message || (offPcResult?.ok ? 'Off-PC backup test passed.' : 'Off-PC backup test failed.'), offPcResult?.ok ? 'ok' : 'warn');
        render();
      } catch (err) {
        toast(err.message || 'Could not test the off-PC backup.', 'error');
        btn.disabled = false;
      }
    });

    root.querySelector('#data-backup-now')?.addEventListener('click', async () => {
      try {
        const b = await invoke('data:createBackup');
        toast(`Backup created: ${b.name}`, 'ok');
        await load();
      } catch (err) { toast(err.message, 'error'); }
    });

    root.querySelector('#data-export')?.addEventListener('click', async () => {
      try {
        const r = await invoke('data:exportBackup');
        if (r.ok) toast(`Backup exported to ${r.path}`, 'ok');
      } catch (err) { toast(err.message, 'error'); }
    });

    root.querySelector('#data-import')?.addEventListener('click', async () => {
      try {
        const r = await invoke('data:pickBackupFile');
        if (!r || r.cancelled) return;
        if (!r.valid) { toast(`Cannot import this file: ${r.message}`, 'error'); return; }
        const name = String(r.path || '').split(/[\\/]/).pop() || 'Backup file';
        confirmRestore({ name, path: r.path, createdAtUtc: r.backup?.createdAtUtc, sizeBytes: r.backup?.sizeBytes }, r.preview);
      } catch (err) { toast(err.message, 'error'); }
    });

    root.querySelectorAll('.data-restore-backup').forEach((btn) => {
      btn.addEventListener('click', () => {
        const b = backups.find((x) => x.path === btn.dataset.path);
        if (b) confirmRestore(b);
      });
    });

    root.querySelector('#data-open-backups')?.addEventListener('click', async () => {
      try { await invoke('data:openFolder', { which: 'backups' }); } catch (err) { toast(err.message || 'Could not open the backup folder.', 'error'); }
    });
    root.querySelector('#data-backup-settings')?.addEventListener('click', () => ctx.navigate('settings'));

    root.querySelector('#storage-clean-temp')?.addEventListener('click', async () => {
      const btn = root.querySelector('#storage-clean-temp');
      if (!btn || btn.disabled) return;
      btn.disabled = true;
      try {
        const res = await invoke('studio:cleanTemp');
        if (res && res.ok === false) throw new Error(res.message || 'Could not clean temporary export files.');
        toast(res?.message || `Freed ${fmtBytes(res?.removedBytes ?? 0)} of temporary export files.`, 'ok');
        await refreshStorageReport();
        render();
      } catch (err) {
        toast(err.message || 'Could not clean temporary export files.', 'error');
        btn.disabled = false;
      }
    });

    root.querySelector('#storage-open-backups')?.addEventListener('click', async () => {
      try { await invoke('studio:openFolder', { target: 'backup' }); }
      catch (err) { toast(err.message || 'Could not open the backup folder.', 'error'); }
    });

    root.querySelector('#storage-open-exports')?.addEventListener('click', async () => {
      try { await invoke('studio:openFolder', { target: 'exports' }); }
      catch (err) { toast(err.message || 'Could not open the exports folder.', 'error'); }
    });

    root.querySelector('#storage-refresh-report')?.addEventListener('click', async () => {
      const btn = root.querySelector('#storage-refresh-report');
      if (!btn || btn.disabled) return;
      btn.disabled = true;
      try {
        await refreshStorageReport();
        render();
        if (!storageReport) toast(storageReportError || 'Storage report unavailable.', 'warn');
      } catch (err) {
        toast(err.message || 'Could not refresh the storage report.', 'error');
        if (btn.isConnected) btn.disabled = false;
      }
    });

    root.querySelector('#storage-move-btn')?.addEventListener('click', async () => {
      const ids = Array.from(root.querySelectorAll('.storage-session-cb:checked')).map((cb) => cb.dataset.id).filter(Boolean);
      if (ids.length === 0) { toast('Select at least one session to move.', 'warn'); return; }
      let preview = null;
      try {
        preview = await invoke('storage:previewMove', { sessionIds: ids });
      } catch (err) {
        toast(err.message || 'Could not prepare the move.', 'error');
        return;
      }
      const sessions = preview?.sessions || [];
      const sampleFiles = sessions.flatMap((s) => s.files || []).slice(0, 8);
      openModal({
        title: 'Move old replay files?',
        size: 'wide',
        bodyHtml: `
          <div class="notice-bar">
            ${icon('folder', 16)}
            <span>Files are moved to the folder you choose. Sessions and match links update automatically. Nothing is deleted, and you can Undo after the move.</span>
          </div>
          <div class="row-wrap" style="margin:10px 0">
            <span class="stat-chip">Sessions <strong>${sessions.length}</strong></span>
            <span class="stat-chip">Files <strong>${preview?.totalFiles ?? 0}</strong></span>
            <span class="stat-chip">Size <strong>${fmtBytes(preview?.totalBytes ?? 0)}</strong></span>
          </div>
          ${sessions.length ? `<div class="data-list" style="max-height:190px;overflow:auto" id="st-preview-sessions">
            ${sessions.map((s) => `
              <div class="data-row" style="padding:8px 10px">
                <div class="data-row-main">
                  <div class="data-row-title" style="font-size:12px">${esc(s.name)}</div>
                  <div class="data-row-sub">${s.fileCount ?? 0} file${(s.fileCount ?? 0) === 1 ? '' : 's'} · ${fmtBytes(s.totalBytes ?? 0)} → ${esc(s.newArchivePath || '')}</div>
                </div>
              </div>`).join('')}
          </div>` : `<div class="mini-empty">${icon('info', 15)}<span>No replay files were found for these sessions.</span></div>`}
          ${sampleFiles.length ? `<div class="field-hint" style="margin-top:6px">Files include: ${sampleFiles.map((f) => esc(String(f.oldPath || '').split(/[\\/]/).pop() || '')).join(', ')}${(preview?.totalFiles || 0) > sampleFiles.length ? '…' : ''}</div>` : ''}
          <div class="field" style="margin-top:12px">
            <label class="field-label" for="st-target-folder">Destination folder</label>
            <div class="input-group">
              <input class="input mono" id="st-target-folder" spellcheck="false" placeholder="Choose a folder for the moved replay files" />
              <button class="btn btn-sm" id="st-pick-folder" type="button">${icon('folder', 14)}<span>Choose Folder…</span></button>
            </div>
            <div class="field-hint" style="margin-top:5px">A subfolder for each session is created inside this folder. The archive keeps working.</div>
          </div>
        `,
        footerHtml: `<button class="btn btn-ghost" id="st-cancel" type="button">Cancel</button><button class="btn btn-primary" id="st-move-confirm" type="button">${icon('folder', 14)}<span>Move Files</span></button>`,
        onMount: (el, close) => {
          const targetInput = el.querySelector('#st-target-folder');
          el.querySelector('#st-cancel').addEventListener('click', close);
          el.querySelector('#st-pick-folder').addEventListener('click', async () => {
            try {
              const picked = await invoke('dialog:pickFolder', { title: 'Select folder for moved replay files' });
              if (picked) targetInput.value = picked;
            } catch (err) { toast(err.message || 'Could not open the folder picker.', 'error'); }
          });
          el.querySelector('#st-move-confirm').addEventListener('click', async () => {
            const btn = el.querySelector('#st-move-confirm');
            if (btn.disabled) return;
            const targetFolder = targetInput.value.trim();
            if (!targetFolder) { toast('Choose a destination folder first.', 'warn'); return; }
            btn.disabled = true;
            try {
              const res = await invoke('storage:moveSessions', { sessionIds: ids, targetFolder });
              close();
              toast(res?.message || 'Replay files moved.', 'ok', res?.undoId ? {
                label: 'Undo',
                onClick: async () => {
                  try {
                    const undo = await invoke('storage:undoMove', { undoId: res.undoId });
                    toast(undo?.message || 'Move undone.', 'ok');
                  } catch (err) { toast(err.message || 'Could not undo the move.', 'error'); }
                  await load();
                }
              } : null);
              await ctx.refreshShellStatus?.();
              await load();
            } catch (err) {
              toast(err.message || 'Could not move the selected files.', 'error');
              btn.disabled = false;
            }
          });
        }
      });
    });
    root.querySelector('#data-open-archive')?.addEventListener('click', async () => {
      try { await invoke('data:openFolder', { which: 'archive' }); } catch (err) { toast(err.message || 'Could not open the archive folder.', 'error'); }
    });

    root.querySelector('#timing-recheck')?.addEventListener('click', async () => {
      const btn = root.querySelector('#timing-recheck');
      if (!btn || btn.disabled) return;
      btn.disabled = true;
      try {
        await load();
        const issueCount = (timing?.issues || []).length;
        toast(issueCount === 0 ? 'Timing check finished. All replay headers are healthy.' : `Timing check finished. Review ${issueCount} item${issueCount === 1 ? '' : 's'}.`, issueCount === 0 ? 'ok' : 'warn');
      } catch (err) {
        toast(err.message || 'Could not run the replay timing check.', 'error');
        btn.disabled = false;
      }
    });

    root.querySelector('#timing-recheck-links')?.addEventListener('click', async () => {
      const btn = root.querySelector('#timing-recheck-links');
      if (!btn || btn.disabled) return;
      btn.disabled = true;
      try {
        const res = await invoke('clips:recheckLinks');
        toast(`Kept ${res?.kept ?? 0}, fixed ${res?.corrected ?? 0}, moved ${res?.flaggedForReview ?? 0} to Needs review, manual links skipped ${res?.manualSkipped ?? 0}.`, (res?.flaggedForReview ?? 0) > 0 ? 'warn' : 'ok');
        await ctx.refreshShellStatus?.();
        await load();
      } catch (err) {
        toast(err.message || 'Could not recheck clip links.', 'error');
        btn.disabled = false;
      }
    });

    root.querySelectorAll('.timing-apply').forEach((btn) => {
      btn.addEventListener('click', async () => {
        if (btn.disabled) return;
        btn.disabled = true;
        try {
          const res = await invoke('replayTiming:apply', { matchId: btn.dataset.id });
          toast(res?.message || (res?.ok ? 'Stored match time updated.' : 'Could not update the match time.'), res?.ok ? 'ok' : 'warn');
          await load();
        } catch (err) {
          toast(err.message || 'Could not apply the replay header time.', 'error');
          btn.disabled = false;
        }
      });
    });

    root.querySelectorAll('.timing-dismiss').forEach((btn) => {
      btn.addEventListener('click', async () => {
        if (btn.disabled) return;
        btn.disabled = true;
        try {
          const res = await invoke('replayTiming:dismiss', { matchId: btn.dataset.id });
          toast(res?.message || 'Timing warning dismissed.', res?.ok ? 'ok' : 'warn');
          await load();
        } catch (err) {
          toast(err.message || 'Could not dismiss the timing warning.', 'error');
          btn.disabled = false;
        }
      });
    });

    root.querySelector('#archive-scan')?.addEventListener('click', async () => {
      const btn = root.querySelector('#archive-scan');
      if (!btn || btn.disabled) return;
      btn.disabled = true;
      try {
        health = await invoke('archive:health');
        toast(health.ok ? 'Archive check finished. Everything is healthy.' : 'Archive check finished. Review the items below.', health.ok ? 'ok' : 'warn');
        render();
      } catch (err) {
        toast(err.message || 'Could not check the archive.', 'error');
        btn.disabled = false;
      }
    });

    root.querySelectorAll('.archive-relink').forEach((btn) => {
      btn.addEventListener('click', async () => {
        if (btn.disabled) return;
        btn.disabled = true;
        try {
          const chosen = await invoke('archive:pickReplay');
          if (!chosen) { btn.disabled = false; return; }
          await invoke('archive:relink', { matchId: btn.dataset.id, path: chosen });
          toast(`Linked ${btn.dataset.label || 'match'} to the chosen replay file.`, 'ok');
          await load();
        } catch (err) {
          toast(err.message || 'Could not relink that file.', 'error');
          btn.disabled = false;
        }
      });
    });

    root.querySelectorAll('.archive-remove').forEach((btn) => {
      btn.addEventListener('click', () => {
        openModal({
          title: 'Remove this archive entry?',
          bodyHtml: `<div class="notice-bar warn">${icon('shield', 16)}<span>This removes the library entry <strong>${esc(btn.dataset.label || '')}</strong> only. No replay files on disk are deleted. You can undo this from the toast or from Recently Deleted.</span></div>`,
          footerHtml: `<button class="btn btn-ghost" id="ar-cancel" type="button">Cancel</button><button class="btn btn-danger" id="ar-confirm" type="button">${icon('trash', 14)}<span>Remove Entry</span></button>`,
          onMount: (el, close) => {
            el.querySelector('#ar-cancel').addEventListener('click', close);
            el.querySelector('#ar-confirm').addEventListener('click', async () => {
              const cbtn = el.querySelector('#ar-confirm');
              if (cbtn.disabled) return;
              cbtn.disabled = true;
              try {
                const res = await invoke('archive:removeEntry', { matchId: btn.dataset.id });
                close();
                toast('Archive entry removed.', 'ok', res?.undoId ? {
                  label: 'Undo',
                  onClick: async () => {
                    const r = await invoke('data:restoreDeleted', { id: res.undoId });
                    toast(r?.message || (r?.ok ? 'Entry restored.' : 'Could not restore entry.'), r?.ok ? 'ok' : 'error');
                    await ctx.refreshShellStatus();
                    await load();
                  }
                } : null);
                await ctx.refreshShellStatus();
                await load();
              } catch (err) {
                toast(err.message || 'Could not remove the entry.', 'error');
                cbtn.disabled = false;
              }
            });
          }
        });
      });
    });

    root.querySelectorAll('.archive-copy-path').forEach((btn) => {
      btn.addEventListener('click', async () => {
        try {
          await invoke('clipboard:copy', { text: btn.dataset.path || '' });
          toast('Archive file path copied to clipboard.', 'ok');
        } catch (err) { toast(err.message || 'Could not copy the path.', 'error'); }
      });
    });

    root.querySelectorAll('.data-restore-deleted').forEach((btn) => {
      btn.addEventListener('click', async () => {
        try {
          const r = await invoke('data:restoreDeleted', { id: btn.dataset.id });
          toast(r?.message || (r?.ok ? 'Item restored.' : 'Could not restore item.'), r?.ok ? 'ok' : 'error');
          await ctx.refreshShellStatus();
          await load();
        } catch (err) { toast(err.message, 'error'); }
      });
    });

    root.querySelector('#data-repair')?.addEventListener('click', async () => {
      try {
        repairResult = await invoke('data:repair');
        toast(repairResult?.summary || 'Repair finished.', repairResult?.ok ? 'ok' : 'warn');
        await ctx.refreshShellStatus();
        await load();
      } catch (err) { toast(err.message, 'error'); }
    });

    root.querySelector('#data-recheck')?.addEventListener('click', () => { repairResult = null; load(); });
    root.querySelector('#data-open-folder')?.addEventListener('click', async () => {
      try { await invoke('data:openFolder', { which: 'data' }); } catch (err) { toast(err.message || 'Could not open the folder.', 'error'); }
    });
    root.querySelector('#data-open-logs')?.addEventListener('click', async () => {
      try { await invoke('data:openFolder', { which: 'logs' }); } catch (err) { toast(err.message || 'Could not open the folder.', 'error'); }
    });
    root.querySelector('#data-clear-crash')?.addEventListener('click', async () => {
      try {
        await invoke('data:clearCrashLog');
        toast('Crash log cleared.', 'ok');
        await load();
      } catch (err) { toast(err.message, 'error'); }
    });
    if (pendingFocus) {
      const targetId = pendingFocus;
      pendingFocus = '';
      requestAnimationFrame(() => focusCard(targetId));
    }
  };

  await load();
}
