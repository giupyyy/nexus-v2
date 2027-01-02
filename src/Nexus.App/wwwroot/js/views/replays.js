import { invoke } from '../bridge.js';
import { icon } from '../icons.js';
import { esc, toast, fmtBytes, fmtDateTime, fmtRelative } from '../ui.js';

export async function renderReplays(root, ctx) {
  let status = null;
  let list = null;
  let verify = null;
  let restoreTest = null;
  let syncResult = null;
  let busy = '';
  const collapsedGames = new Set();
  const selectedOrphans = new Set();

  const load = async () => {
    try {
      const [st, li] = await Promise.all([
        invoke('mirror:status'),
        invoke('mirror:list').catch(() => ({ root: '', defaultRoot: '', rootExists: false, sessions: [], orphans: [], totalReplays: 0, orphanCount: 0, orphanBytes: 0 }))
      ]);
      status = st;
      list = li;
      const valid = new Set((list?.orphans || []).map((o) => o.path));
      [...selectedOrphans].forEach((p) => { if (!valid.has(p)) selectedOrphans.delete(p); });
    } catch (err) {
      root.innerHTML = `<div class="notice-bar warn">${icon('info', 16)}<span>Could not load the replay mirror: ${esc(err.message)}</span></div>`;
      return;
    }
    render();
  };

  const run = async (kind, action) => {
    if (busy) return;
    busy = kind;
    render();
    try {
      await action();
    } catch (err) {
      toast(err.message || 'The action failed.', 'error');
    } finally {
      busy = '';
      render();
    }
  };

  const splitFolder = (folderName) => {
    const text = String(folderName || '');
    const parts = text.split(/[\\/]/).filter(Boolean);
    if (parts.length <= 1) return { game: parts[0] || 'Other', leaf: parts[0] || 'Other' };
    return { game: parts[0], leaf: parts.slice(1).join('\\') };
  };

  const parentPath = (path) => {
    const text = String(path || '').replace(/[\\/]+$/, '');
    const i = Math.max(text.lastIndexOf('\\'), text.lastIndexOf('/'));
    return i > 0 ? text.slice(0, i) : text;
  };

  const folderLeaf = (p) => {
    const parts = String(p || '').trim().split(/[\\/]+/).filter(Boolean);
    return parts.length ? parts[parts.length - 1] : '';
  };

  const paintMirrorFolder = () => {
    const input = root.querySelector('#mirror-folder');
    if (!input) return;
    const value = input.value.trim() || status?.defaultFolder || '';
    const isDefault = !status?.defaultFolder || value.toLowerCase() === String(status.defaultFolder).toLowerCase();
    const nameEl = root.querySelector('#mirror-folder-fname');
    const pathEl = root.querySelector('#mirror-folder-fpath');
    const kindEl = root.querySelector('#mirror-folder-kind');
    if (nameEl) nameEl.textContent = folderLeaf(value) || 'No folder selected';
    if (pathEl) {
      pathEl.textContent = value;
      pathEl.title = value;
    }
    if (kindEl) kindEl.textContent = isDefault ? 'Default folder' : 'Custom folder';
    const defaultBtn = root.querySelector('#mirror-use-default');
    if (defaultBtn) defaultBtn.disabled = isDefault;
  };

  const render = () => {
    if (!status) return;
    const sessions = list?.sessions || [];
    const orphans = list?.orphans || [];
    const lastSync = status.lastSyncUtc ? fmtDateTime(status.lastSyncUtc) : 'Not synced yet';
    const byGame = new Map();
    for (const g of sessions) {
      const { game, leaf } = splitFolder(g.folderName);
      if (!byGame.has(game)) byGame.set(game, []);
      byGame.get(game).push({ ...g, leaf });
    }
    const gameGroups = [...byGame.entries()].sort((a, b) => a[0].localeCompare(b[0], undefined, { sensitivity: 'base' }));
    const orphanSelected = selectedOrphans.size;
    const allOrphansSelected = orphans.length > 0 && orphans.every((o) => selectedOrphans.has(o.path));
    const orphanBytes = list?.orphanBytes ?? orphans.reduce((sum, o) => sum + (o.sizeBytes || 0), 0);

    const statusLine = verify
      ? `<div class="notice-bar ${verify.ok ? '' : 'warn'}" id="mirror-verify-result">${icon(verify.ok ? 'check' : 'info', 15)}<span>${esc(verify.message || '')}${verify.missingCount || verify.mismatchCount ? ` Missing: ${verify.missingCount}, different: ${verify.mismatchCount}.` : ''}</span></div>`
      : restoreTest
        ? `<div class="notice-bar ${restoreTest.ok ? '' : 'warn'}" id="mirror-test-result">${icon(restoreTest.ok ? 'check' : 'info', 15)}<span>${esc(restoreTest.message || '')}${restoreTest.details?.length ? ` ${restoreTest.details.map((d) => `${d.fileName}: ${d.ok ? 'OK' : 'FAIL'}`).join(' · ')}` : ''}</span></div>`
        : '';
    const syncLine = syncResult
      ? `<div class="notice-bar ${syncResult.ok ? '' : 'warn'}" id="mirror-sync-result">${icon(syncResult.ok ? 'check' : 'info', 15)}<span>${esc(syncResult.message || '')}${syncResult.errorDetails?.length ? ` ${esc(syncResult.errorDetails.slice(0, 3).join(' · '))}` : ''}</span></div>`
      : '';

    const sessionCard = (g) => `
      <div class="mirror-session-card">
        <div class="mirror-session-head">
          <div style="min-width:0">
            <div class="data-row-title">${icon('folder', 14)}<span title="${esc(g.folderName)}">${esc(g.leaf)}</span> <span class="badge">${g.replays.length} replay${g.replays.length === 1 ? '' : 's'}</span></div>
            <div class="data-row-sub">${esc(g.sessionName || '')}${g.sessionId ? '' : ' · folder found on disk'} · ${esc(g.folderPath)}</div>
          </div>
          <button class="btn btn-sm btn-ghost mirror-folder-reveal" data-path="${esc(g.replays[0]?.path || g.folderPath)}" type="button" title="Show in File Explorer">${icon('folder', 13)}<span>Show Folder</span></button>
        </div>
        <div class="data-list">
          ${g.replays.map((r) => `
            <div class="data-row mirror-replay-row" data-path="${esc(r.path)}">
              <div class="data-row-main">
                <div class="data-row-title" style="font-size:12px">${esc(r.fileName)} ${r.sourcePath ? '' : '<span class="badge badge-warn">source missing</span>'}</div>
                <div class="data-row-sub">${fmtBytes(r.sizeBytes || 0)}${r.sourcePath ? ` · from ${esc(r.sourcePath)}` : ''}</div>
              </div>
              <div class="row-wrap" style="gap:6px;justify-content:flex-end">
                <button class="btn btn-sm btn-primary mirror-open-replay" data-path="${esc(r.path)}" type="button" title="Open this replay with its Windows app">${icon('play', 13)}<span>Play Replay</span></button>
                <button class="btn btn-sm btn-ghost mirror-reveal-replay" data-path="${esc(r.path)}" type="button" title="Show in File Explorer">${icon('folder', 13)}</button>
              </div>
            </div>`).join('')}
        </div>
      </div>`;

    root.innerHTML = `
      <div class="stack-16 mirror-page">
        <div class="notice-bar">
          ${icon('shield', 16)}
          <span>NEXUS keeps a second copy of your replays in <strong>Nexus Replays\\Game name\\session name\\file.replay</strong>. This folder is only for replays; clips stay in your clip folders. NEXUS watches for changes and fixes missing or changed copies automatically. Source files stay untouched.</span>
        </div>

        <div class="stat-grid-6 mirror-stats">
          <div class="stat-tile"><b>${gameGroups.length}</b><span>Game folders</span></div>
          <div class="stat-tile"><b>${status.sessions ?? 0}</b><span>Session folders</span></div>
          <div class="stat-tile"><b>${status.replays ?? 0}</b><span>Replay copies</span></div>
          <div class="stat-tile"><b>${orphans.length}</b><span>Unused copies</span></div>
          <div class="stat-tile"><b>${status.errors ?? 0}</b><span>Last errors</span></div>
          <div class="stat-tile"><b>${status.hasSynced ? esc(fmtRelative(status.lastSyncUtc)) : '—'}</b><span>Last sync</span></div>
        </div>

        <section class="card stack-12">
          <div class="card-header" style="margin-bottom:4px">
            <div>
              <div class="card-title">${icon('folder', 15)}<span>Mirror Folder</span></div>
              <div class="card-sub">Default: ${esc(status.defaultFolder || '')}</div>
            </div>
            <span class="badge ${status.folderExists ? 'badge-ok' : ''}">${status.folderExists ? 'Folder ready' : 'Folder not created yet'}</span>
          </div>
          <div class="set-field-row">
            <label class="set-field-label" for="mirror-folder">Replays folder</label>
            <input class="sr-only" id="mirror-folder" value="${esc(status.folder || '')}" placeholder="${esc(status.defaultFolder || '')}" spellcheck="false" tabindex="-1" aria-hidden="true" />
            <div class="folder-card" data-folder-card="mirror-folder">
              <span class="folder-card-ic" aria-hidden="true">${icon('folder', 16)}</span>
              <div class="folder-card-info">
                <div class="folder-card-top">
                  <span class="folder-card-name" id="mirror-folder-fname">${esc(folderLeaf(status.folder || status.defaultFolder || '') || 'No folder selected')}</span>
                  <span class="badge" id="mirror-folder-kind">${status.folder && status.defaultFolder && status.folder.toLowerCase() !== String(status.defaultFolder).toLowerCase() ? 'Custom folder' : 'Default folder'}</span>
                </div>
                <span class="folder-card-path mono" id="mirror-folder-fpath" title="${esc(status.folder || '')}">${esc(status.folder || '')}</span>
              </div>
              <div class="folder-card-actions">
                <button class="btn btn-sm" id="mirror-browse" type="button">${icon('folder', 13)}<span>Change Folder…</span></button>
                <button class="btn btn-sm btn-ghost" id="mirror-use-default" type="button">Use Default</button>
                <button class="btn btn-sm btn-primary" id="mirror-save" type="button">${icon('check', 13)}<span>Save Folder</span></button>
              </div>
            </div>
            <div class="set-hint">Default folder: ${esc(status.defaultFolder || '')}</div>
          </div>
          <div class="mirror-options-row">
            <label class="mirror-toggle"><span class="switch"><input type="checkbox" id="mirror-auto" ${status.autoSync ? 'checked' : ''} /><span class="switch-track"></span></span><span>Sync automatically and watch for replay changes</span></label>
          </div>
          <div class="row-wrap">
            <button class="btn btn-sm btn-primary" id="mirror-sync" type="button" ${busy ? 'disabled' : ''}>${icon('refresh', 14)}<span>${busy === 'sync' ? 'Copying…' : 'Sync Now'}</span></button>
            <button class="btn btn-sm" id="mirror-verify" type="button" ${busy ? 'disabled' : ''}>${icon('shield', 14)}<span>${busy === 'verify' ? 'Checking…' : 'Verify Copies'}</span></button>
            <button class="btn btn-sm" id="mirror-test-restore" type="button" ${busy ? 'disabled' : ''}>${icon('download', 14)}<span>${busy === 'test' ? 'Testing…' : 'Test Restore'}</span></button>
            <button class="btn btn-sm" id="mirror-open-folder" type="button">${icon('external', 14)}<span>Open Folder</span></button>
          </div>
          <div class="card-sub" id="mirror-last-sync">${icon('hardDrive', 13)}<span>Last sync: ${esc(lastSync)}${status.message ? ` · ${esc(status.message)}` : ''}</span></div>
          ${syncLine}
          ${statusLine}
        </section>

        <section class="card stack-12" id="mirror-sessions-card">
          <div class="card-header" style="margin-bottom:4px">
            <div>
              <div class="card-title">${icon('sessions', 15)}<span>Game and Session Folders</span></div>
              <div class="card-sub">Saved under ${esc(list?.root || status.folder || '')} as Game name\\session name</div>
            </div>
            <span class="badge">${sessions.length} folder${sessions.length === 1 ? '' : 's'}</span>
          </div>
          ${sessions.length === 0
            ? `<div class="mini-empty" id="mirror-empty">${icon('folder', 15)}<span>No replay copies yet. Press “Sync Now” to copy your archived replays into game and session folders.</span></div>`
            : `<div class="mirror-game-list">
                ${gameGroups.map(([game, items]) => {
                  const collapsed = collapsedGames.has(game);
                  const firstReplay = items.find((g) => g.replays.length)?.replays[0]?.path || '';
                  const gamePath = parentPath(items[0]?.folderPath || '');
                  const replayCount = items.reduce((sum, g) => sum + g.replays.length, 0);
                  return `
                    <div class="mirror-game-group" data-game="${esc(game)}">
                      <div class="mirror-game-head">
                        <button class="mirror-game-toggle" data-game="${esc(game)}" type="button" aria-expanded="${!collapsed}">
                          <span class="mirror-game-caret">${collapsed ? '▸' : '▾'}</span>
                          ${icon('folder', 15)}
                          <span class="mirror-game-name">${esc(game)}</span>
                          <span class="badge">${items.length} session${items.length === 1 ? '' : 's'}</span>
                          <span class="badge">${replayCount} replay${replayCount === 1 ? '' : 's'}</span>
                        </button>
                        <div class="mirror-game-meta">
                          <span class="mirror-game-path" title="${esc(gamePath)}">${esc(gamePath)}</span>
                          <button class="btn btn-sm btn-ghost mirror-folder-reveal" data-path="${esc(firstReplay || items[0]?.folderPath || '')}" type="button" title="Show game folder in File Explorer">${icon('folder', 13)}<span>Show Game</span></button>
                        </div>
                      </div>
                      ${collapsed ? '' : `<div class="mirror-session-list">${items.map(sessionCard).join('')}</div>`}
                    </div>`;
                }).join('')}
              </div>`}
        </section>

        <section class="card stack-12" id="mirror-orphans-card">
          <div class="card-header" style="margin-bottom:4px">
            <div>
              <div class="card-title">${icon('shield', 15)}<span>Unused Copies</span></div>
              <div class="card-sub">Replay copies in Nexus Replays that no longer belong to a current session or match. Removing them never touches archived or source replays.</div>
            </div>
            <span class="badge ${orphans.length ? 'badge-warn' : 'badge-ok'}">${orphans.length} file${orphans.length === 1 ? '' : 's'} · ${fmtBytes(orphanBytes)}</span>
          </div>
          ${orphans.length === 0
            ? `<div class="mini-empty" id="mirror-no-orphans">${icon('check', 15)}<span>No unused copies. Nexus Replays matches your current sessions.</span></div>`
            : `<div class="mirror-orphan-toolbar">
                <label class="mirror-check"><input type="checkbox" id="mirror-orphans-all" ${allOrphansSelected ? 'checked' : ''} /><span>Select all</span></label>
                <span class="card-sub">${orphanSelected} selected</span>
                <button class="btn btn-sm btn-danger" id="mirror-orphans-remove" type="button" ${orphanSelected === 0 || busy ? 'disabled' : ''}>${busy === 'orphans' ? 'Removing…' : 'Remove Selected'}</button>
              </div>
              <div class="data-list">
                ${orphans.map((o) => `
                  <div class="data-row mirror-orphan-row" data-path="${esc(o.path)}">
                    <label class="mirror-check"><input type="checkbox" class="mirror-orphan-cb" data-path="${esc(o.path)}" ${selectedOrphans.has(o.path) ? 'checked' : ''} /><span class="sr-only">Select ${esc(o.fileName)}</span></label>
                    <div class="data-row-main">
                      <div class="data-row-title" style="font-size:12px">${esc(o.fileName)}</div>
                      <div class="data-row-sub">${esc(o.folderName || '')} · ${fmtBytes(o.sizeBytes || 0)}</div>
                    </div>
                    <button class="btn btn-sm btn-ghost mirror-folder-reveal" data-path="${esc(o.path)}" type="button" title="Show in File Explorer">${icon('folder', 13)}</button>
                  </div>`).join('')}
              </div>`}
        </section>
      </div>
    `;

    bind();
  };

  const bind = () => {
    root.querySelector('#mirror-browse')?.addEventListener('click', async () => {
      try {
        const p = await invoke('dialog:pickFolder', { title: 'Select replay folder' });
        if (p) {
          root.querySelector('#mirror-folder').value = p;
          paintMirrorFolder();
        }
      } catch (err) { toast(err.message || 'Could not pick a folder.', 'error'); }
    });

    root.querySelector('#mirror-use-default')?.addEventListener('click', () => {
      const input = root.querySelector('#mirror-folder');
      if (!input) return;
      input.value = status?.defaultFolder || '';
      paintMirrorFolder();
    });

    root.querySelector('#mirror-save')?.addEventListener('click', () => run('save', async () => {
      const folder = root.querySelector('#mirror-folder')?.value.trim() || '';
      const autoSync = root.querySelector('#mirror-auto')?.checked ?? true;
      status = await invoke('mirror:configure', { folder, autoSync });
      syncResult = null;
      verify = null;
      restoreTest = null;
      toast('Replay Copies settings saved.', 'ok');
      await load();
    }));

    root.querySelector('#mirror-sync')?.addEventListener('click', () => run('sync', async () => {
      syncResult = await invoke('mirror:sync');
      verify = null;
      restoreTest = null;
      toast(syncResult.message || 'Replay copies updated.', syncResult.ok ? 'ok' : 'warn');
      await load();
    }));

    root.querySelector('#mirror-verify')?.addEventListener('click', () => run('verify', async () => {
      verify = await invoke('mirror:verify');
      restoreTest = null;
      toast(verify.message || 'Check finished.', verify.ok ? 'ok' : 'warn');
      await load();
    }));

    root.querySelector('#mirror-test-restore')?.addEventListener('click', () => run('test', async () => {
      restoreTest = await invoke('mirror:testRestore');
      verify = null;
      toast(restoreTest.message || 'Test restore finished.', restoreTest.ok ? 'ok' : 'warn');
      await load();
    }));

    root.querySelector('#mirror-open-folder')?.addEventListener('click', async () => {
      try { await invoke('mirror:openFolder'); }
      catch (err) { toast(err.message || 'Could not open the replay folder.', 'error'); }
    });

    root.querySelectorAll('.mirror-game-toggle').forEach((btn) => {
      btn.addEventListener('click', () => {
        const game = btn.dataset.game || '';
        if (collapsedGames.has(game)) collapsedGames.delete(game); else collapsedGames.add(game);
        render();
      });
    });

    root.querySelectorAll('.mirror-orphan-cb').forEach((cb) => {
      cb.addEventListener('change', () => {
        const path = cb.dataset.path || '';
        if (cb.checked) selectedOrphans.add(path); else selectedOrphans.delete(path);
        const all = root.querySelector('#mirror-orphans-all');
        const boxes = [...root.querySelectorAll('.mirror-orphan-cb')];
        if (all) all.checked = boxes.length > 0 && boxes.every((b) => b.checked);
        const removeBtn = root.querySelector('#mirror-orphans-remove');
        if (removeBtn) removeBtn.disabled = selectedOrphans.size === 0 || !!busy;
        const label = root.querySelector('#mirror-orphans-card .mirror-orphan-toolbar .card-sub');
        if (label) label.textContent = `${selectedOrphans.size} selected`;
      });
    });

    root.querySelector('#mirror-orphans-all')?.addEventListener('change', (ev) => {
      const checked = !!ev.target.checked;
      selectedOrphans.clear();
      if (checked) (list?.orphans || []).forEach((o) => selectedOrphans.add(o.path));
      render();
    });

    root.querySelector('#mirror-orphans-remove')?.addEventListener('click', () => run('orphans', async () => {
      const paths = [...selectedOrphans];
      if (paths.length === 0) return;
      if (!window.confirm(`Remove ${paths.length} unused replay cop${paths.length === 1 ? 'y' : 'ies'} from Nexus Replays? Source replays and archived replays are not touched.`)) return;
      const res = await invoke('mirror:removeOrphans', { paths });
      toast(res.message || 'Unused copies updated.', res.ok ? 'ok' : 'warn');
      selectedOrphans.clear();
      await load();
    }));

    root.querySelectorAll('.mirror-open-replay').forEach((btn) => {
      btn.addEventListener('click', async () => {
        if (btn.disabled) return;
        btn.disabled = true;
        try { await invoke('replays:open', { path: btn.dataset.path }); }
        catch (err) { toast(err.message || 'Could not open this replay.', 'error'); }
        finally { btn.disabled = false; }
      });
    });

    root.querySelectorAll('.mirror-reveal-replay, .mirror-folder-reveal').forEach((btn) => {
      btn.addEventListener('click', async () => {
        if (btn.disabled) return;
        btn.disabled = true;
        try { await invoke('replays:reveal', { path: btn.dataset.path }); }
        catch (err) { toast(err.message || 'Could not show this file.', 'error'); }
        finally { btn.disabled = false; }
      });
    });
  };

  await load();
}
