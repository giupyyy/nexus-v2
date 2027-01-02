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

  const load = async () => {
    try {
      const [st, li] = await Promise.all([
        invoke('mirror:status'),
        invoke('mirror:list').catch(() => ({ root: '', defaultRoot: '', rootExists: false, sessions: [], clips: [], totalReplays: 0, totalClips: 0 }))
      ]);
      status = st;
      list = li;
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

  const render = () => {
    if (!status) return;
    const sessions = list?.sessions || [];
    const clips = list?.clips || [];
    const lastSync = status.lastSyncUtc ? fmtDateTime(status.lastSyncUtc) : 'Not synced yet';
    const statusLine = verify
      ? `<div class="notice-bar ${verify.ok ? '' : 'warn'}" id="mirror-verify-result">${icon(verify.ok ? 'check' : 'info', 15)}<span>${esc(verify.message || '')}${verify.missingCount || verify.mismatchCount ? ` Missing: ${verify.missingCount}, different: ${verify.mismatchCount}.` : ''}</span></div>`
      : restoreTest
        ? `<div class="notice-bar ${restoreTest.ok ? '' : 'warn'}" id="mirror-test-result">${icon(restoreTest.ok ? 'check' : 'info', 15)}<span>${esc(restoreTest.message || '')}${restoreTest.details?.length ? ` ${restoreTest.details.map((d) => `${d.fileName}: ${d.ok ? 'OK' : 'FAIL'}`).join(' · ')}` : ''}</span></div>`
        : '';
    const syncLine = syncResult
      ? `<div class="notice-bar ${syncResult.ok ? '' : 'warn'}" id="mirror-sync-result">${icon(syncResult.ok ? 'check' : 'info', 15)}<span>${esc(syncResult.message || '')}${syncResult.errorDetails?.length ? ` ${esc(syncResult.errorDetails.slice(0, 3).join(' · '))}` : ''}</span></div>`
      : '';

    root.innerHTML = `
      <div class="stack-16 mirror-page">
        <div class="notice-bar">
          ${icon('shield', 16)}
          <span>NEXUS keeps a second copy of your replays in a separate folder. With only Fortnite replays, each session gets its own folder, for example <strong>Fortnite Replays Nexus\\Friday Ranked\\Friday Ranked - Game 01.replay</strong>. When replays from other games are available, copies move under <strong>Replays Nexus\\Game name\\session name\\file.replay</strong>. Source files stay untouched. Play opens the copied replay with its Windows app (Fortnite for .replay files).</span>
        </div>

        <div class="stat-grid-6 mirror-stats">
          <div class="stat-tile"><b>${status.sessions ?? 0}</b><span>Session folders</span></div>
          <div class="stat-tile"><b>${status.replays ?? 0}</b><span>Replay copies</span></div>
          <div class="stat-tile"><b>${status.clips ?? 0}</b><span>Clip copies</span></div>
          <div class="stat-tile"><b>${list?.totalReplays ?? 0}</b><span>Replays in folder</span></div>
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
          <div class="mirror-folder-row">
            <input class="input mono" id="mirror-folder" value="${esc(status.folder || '')}" placeholder="${esc(status.defaultFolder || '')}" spellcheck="false" />
            <button class="btn btn-sm" id="mirror-browse" type="button">${icon('folder', 14)}<span>Browse</span></button>
            <button class="btn btn-sm btn-primary" id="mirror-save" type="button">${icon('check', 14)}<span>Save Folder</span></button>
          </div>
          <div class="mirror-options-row">
            <label class="mirror-toggle"><span class="switch"><input type="checkbox" id="mirror-clips" ${status.includesClips ? 'checked' : ''} /><span class="switch-track"></span></span><span>Also copy clips into _Clips</span></label>
            <label class="mirror-toggle"><span class="switch"><input type="checkbox" id="mirror-auto" ${status.autoSync ? 'checked' : ''} /><span class="switch-track"></span></span><span>Sync automatically when a session ends and when NEXUS starts</span></label>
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
              <div class="card-title">${icon('sessions', 15)}<span>Session Folders</span></div>
              <div class="card-sub">Saved under ${esc(list?.root || status.folder || '')}</div>
            </div>
            <span class="badge">${sessions.length} folder${sessions.length === 1 ? '' : 's'}</span>
          </div>
          ${sessions.length === 0
            ? `<div class="mini-empty" id="mirror-empty">${icon('folder', 15)}<span>No replay copies yet. Press “Sync Now” to copy your archived replays into per-session folders.</span></div>`
            : `<div class="mirror-session-list">
                ${sessions.map((g) => `
                  <div class="mirror-session-card">
                    <div class="mirror-session-head">
                      <div style="min-width:0">
                        <div class="data-row-title">${icon('folder', 14)}<span>${esc(g.folderName)}</span> <span class="badge">${g.replays.length} replay${g.replays.length === 1 ? '' : 's'}</span></div>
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
                            <button class="btn btn-sm btn-primary mirror-open-replay" data-path="${esc(r.path)}" type="button" title="Open this replay with Fortnite">${icon('play', 13)}<span>Play Replay</span></button>
                            <button class="btn btn-sm btn-ghost mirror-reveal-replay" data-path="${esc(r.path)}" type="button" title="Show in File Explorer">${icon('folder', 13)}</button>
                          </div>
                        </div>`).join('')}
                    </div>
                  </div>`).join('')}
              </div>`}
        </section>

        ${clips.length > 0 ? `
          <section class="card stack-12" id="mirror-clips-card">
            <div class="card-header" style="margin-bottom:4px">
              <div>
                <div class="card-title">${icon('clips', 15)}<span>Mirrored Clips</span></div>
                <div class="card-sub">Second copies of indexed clips, stored in _Clips by folder group.</div>
              </div>
              <span class="badge">${clips.length} clip${clips.length === 1 ? '' : 's'}</span>
            </div>
            <div class="data-list">
              ${clips.map((c) => `
                <div class="data-row mirror-replay-row" data-path="${esc(c.path)}">
                  <div class="data-row-main">
                    <div class="data-row-title" style="font-size:12px">${esc(c.fileName)}</div>
                    <div class="data-row-sub">${esc(c.sessionName || 'Clips')} · ${fmtBytes(c.sizeBytes || 0)}</div>
                  </div>
                  <div class="row-wrap" style="gap:6px;justify-content:flex-end">
                    <button class="btn btn-sm mirror-open-replay" data-path="${esc(c.path)}" type="button">${icon('play', 13)}<span>Open</span></button>
                    <button class="btn btn-sm btn-ghost mirror-reveal-replay" data-path="${esc(c.path)}" type="button">${icon('folder', 13)}</button>
                  </div>
                </div>`).join('')}
            </div>
          </section>` : ''}
      </div>
    `;

    bind();
  };

  const bind = () => {
    root.querySelector('#mirror-browse')?.addEventListener('click', async () => {
      try {
        const p = await invoke('dialog:pickFolder', { title: 'Select replay mirror folder' });
        if (p) root.querySelector('#mirror-folder').value = p;
      } catch (err) { toast(err.message || 'Could not pick a folder.', 'error'); }
    });

    root.querySelector('#mirror-save')?.addEventListener('click', () => run('save', async () => {
      const folder = root.querySelector('#mirror-folder')?.value.trim() || '';
      const includeClips = root.querySelector('#mirror-clips')?.checked ?? true;
      const autoSync = root.querySelector('#mirror-auto')?.checked ?? true;
      status = await invoke('mirror:configure', { folder, includeClips, autoSync });
      syncResult = null;
      verify = null;
      restoreTest = null;
      toast('Replay mirror settings saved.', 'ok');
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
      catch (err) { toast(err.message || 'Could not open the mirror folder.', 'error'); }
    });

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
