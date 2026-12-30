import { invoke } from '../bridge.js';
import { icon } from '../icons.js';
import { esc, toast } from '../ui.js';

export async function renderSettings(root, ctx) {
  const cfg = await invoke('settings:get');
  const s = JSON.parse(JSON.stringify(cfg.settings));
  let clipFolders = (s.clipFolders || []).slice();

  const persist = async (showToast = true) => {
    const payload = {
      ...s,
      replaySourceFolder: root.querySelector('#set-demos')?.value.trim() ?? s.replaySourceFolder,
      archiveFolder: root.querySelector('#set-archive')?.value.trim() ?? s.archiveFolder,
      defaultGameMode: root.querySelector('#set-mode')?.value ?? s.defaultGameMode,
      clipAutoMatchWindowMinutes: Number(root.querySelector('#set-window')?.value) || 15,
      minimizeToTray: root.querySelector('#set-tray')?.checked ?? false,
      confirmStopSession: root.querySelector('#set-confirm')?.checked ?? true,
      clipsEnabled: root.querySelector('#set-clips-enabled')?.checked ?? false,
      clipFolders
    };
    const res = await invoke('settings:save', payload);
    s.clipsEnabled = Boolean(res.settings?.clipsEnabled);
    ctx.appState.clipsEnabled = Boolean(res.clipsEnabled);
    if (showToast) toast('Settings saved.', 'ok');
    await ctx.refreshShellStatus();
    return res;
  };

  const render = () => {
    root.innerHTML = `
      <div class="stack-16" style="max-width:900px">
        <!-- Replay Safety & Paths -->
        <section class="card stack-12">
          <div class="card-header" style="margin-bottom:4px">
            <div>
              <div class="card-title">${icon('shield', 15)}<span>Fortnite Replays &amp; Archive</span></div>
              <div class="card-sub">Original .replay files are opened read-only and never modified, moved or deleted.</div>
            </div>
            <span class="badge badge-ok">${cfg.demosFolderExists ? 'Demos folder found' : 'Demos folder missing'}</span>
          </div>
          <div class="field">
            <label class="field-label">Fortnite Demos Folder (Source, Read-Only)</label>
            <div class="input-group">
              <input class="input mono" id="set-demos" value="${esc(s.replaySourceFolder)}" />
              <button class="btn btn-sm" id="pick-demos" type="button">Browse</button>
            </div>
          </div>
          <div class="field">
            <label class="field-label">NEXUS Session Archive Folder (Destination Copies)</label>
            <div class="input-group">
              <input class="input mono" id="set-archive" value="${esc(s.archiveFolder)}" />
              <button class="btn btn-sm" id="pick-archive" type="button">Browse</button>
            </div>
          </div>
          <div class="form-grid-2">
            <div class="field">
              <label class="field-label">Default Session Mode</label>
              <select class="select" id="set-mode">
                ${['Ranked Solo', 'Ranked Duo', 'Tournament Solo', 'Tournament Duo', 'Tournament Trio', 'Reload', 'Scrims', 'Creative / 1v1']
                  .map((m) => `<option ${s.defaultGameMode === m ? 'selected' : ''}>${m}</option>`).join('')}
              </select>
            </div>
            <div class="field">
              <label class="field-label">Session Preferences</label>
              <div class="stack-8">
                <label class="row" style="gap:8px;cursor:pointer"><input type="checkbox" id="set-confirm" ${s.confirmStopSession ? 'checked' : ''} /><span>Confirm before stopping an active session</span></label>
                <label class="row" style="gap:8px;cursor:pointer"><input type="checkbox" id="set-tray" ${s.minimizeToTray ? 'checked' : ''} /><span>Minimize to system tray</span></label>
              </div>
            </div>
          </div>
        </section>

        <!-- Optional Clips (strictly opt-in) -->
        <section class="card stack-12">
          <div class="card-header" style="margin-bottom:4px">
            <div>
              <div class="card-title">${icon('clips', 15)}<span>Clips (Optional, Off by Default)</span></div>
              <div class="card-sub">Nothing is scanned until you choose a clips folder and turn this on. Clip files are indexed read-only — NEXUS never modifies or deletes them.</div>
            </div>
            <label class="switch" title="Enable clips">
              <input type="checkbox" id="set-clips-enabled" ${s.clipsEnabled ? 'checked' : ''} />
              <span class="switch-track"></span>
            </label>
          </div>

          <div class="stack-8" id="clip-folders-list">
            ${clipFolders.length === 0
              ? `<div style="color:var(--text-muted);font-size:12px">No clips folder chosen. Choose a folder to enable the Clips view.</div>`
              : clipFolders.map((f, idx) => `
                <div class="inline-list-row">
                  <span class="mono" style="font-size:12px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis">${esc(f)}</span>
                  <button class="icon-btn rm-clip-folder" data-i="${idx}" type="button" title="Remove folder">${icon('trash', 14)}</button>
                </div>
              `).join('')}
          </div>
          <div class="row-wrap">
            <button class="btn btn-sm" id="add-clip-folder" type="button">${icon('plus', 14)}<span>Choose Clips Folder</span></button>
            ${s.clipsEnabled ? `<span class="badge badge-ok">Clips enabled · ${clipFolders.length} folder(s)</span>` : `<span class="badge">Clips hidden from sidebar &amp; dashboard</span>`}
          </div>
          ${s.clipsEnabled ? `
            <div class="field" style="margin-top:4px">
              <label class="field-label">Auto-Match Clip Window (minutes)</label>
              <input class="input mono" type="number" min="1" max="180" id="set-window" value="${s.clipAutoMatchWindowMinutes ?? 15}" style="max-width:180px" />
            </div>` : ''}
        </section>

        <!-- Personalization shortcuts -->
        <section class="card stack-12">
          <div class="card-header" style="margin-bottom:4px">
            <div>
              <div class="card-title">${icon('palette', 15)}<span>Personalization &amp; Profile</span></div>
              <div class="card-sub">Themes, colors, dashboard widgets, sidebar layout, and your editable Info profile.</div>
            </div>
          </div>
          <div class="row-wrap">
            <button class="btn btn-sm btn-primary" id="btn-customize" type="button">${icon('palette', 14)}<span>Open Customization Studio</span></button>
            <button class="btn btn-sm" id="btn-info" type="button">${icon('user', 14)}<span>Edit Info &amp; Profile</span></button>
          </div>
        </section>

        <!-- Data & Backups -->
        <section class="card stack-12">
          <div class="card-header" style="margin-bottom:4px">
            <div class="card-title">${icon('hardDrive', 15)}<span>Local Database &amp; Backups</span></div>
          </div>
          <div class="mono" style="font-size:11.5px;color:var(--text-muted);white-space:nowrap;overflow:hidden;text-overflow:ellipsis">${esc(cfg.databasePath)}</div>
          <div class="row-wrap">
            <button class="btn btn-sm" id="btn-backup" type="button">${icon('download', 14)}<span>Backup Database (.db)</span></button>
            <button class="btn btn-sm" id="btn-copy-data" type="button">${icon('copy', 14)}<span>Copy Data Path</span></button>
          </div>
        </section>

        <div class="row" style="justify-content:flex-end">
          <button class="btn btn-primary" id="save-settings" type="button">${icon('check', 15)}<span>Save Settings</span></button>
        </div>
      </div>
    `;

    root.querySelector('#pick-demos').addEventListener('click', async () => {
      const p = await invoke('dialog:pickFolder', { title: 'Select Fortnite Demos folder' });
      if (p) root.querySelector('#set-demos').value = p;
    });
    root.querySelector('#pick-archive').addEventListener('click', async () => {
      const p = await invoke('dialog:pickFolder', { title: 'Select NEXUS archive destination folder' });
      if (p) root.querySelector('#set-archive').value = p;
    });
    root.querySelector('#add-clip-folder').addEventListener('click', async () => {
      const p = await invoke('dialog:pickFolder', { title: 'Choose a folder containing your clips' });
      if (p && !clipFolders.includes(p)) {
        clipFolders.push(p);
        render();
      }
    });
    root.querySelectorAll('.rm-clip-folder').forEach((btn) => {
      btn.addEventListener('click', () => {
        clipFolders.splice(Number(btn.dataset.i), 1);
        render();
      });
    });
    root.querySelector('#set-clips-enabled').addEventListener('change', async (e) => {
      if (e.target.checked && clipFolders.length === 0) {
        e.target.checked = false;
        toast('Choose a clips folder first before enabling Clips.', 'error');
        return;
      }
      try {
        await persist(false);
        toast(e.target.checked ? 'Clips enabled and scanned read-only.' : 'Clips disabled and hidden.', 'ok');
        render();
      } catch (err) {
        toast(err.message, 'error');
        render();
      }
    });
    root.querySelector('#btn-backup').addEventListener('click', async () => {
      const r = await invoke('settings:backupDb');
      if (r.ok) toast(`Backup saved to ${r.path}`, 'ok');
    });
    root.querySelector('#btn-copy-data').addEventListener('click', async () => {
      await invoke('clipboard:copy', { text: cfg.dataDirectory });
      toast('Data folder path copied to clipboard.', 'ok');
    });
    root.querySelector('#btn-customize').addEventListener('click', () => ctx.navigate('customization'));
    root.querySelector('#btn-info').addEventListener('click', () => ctx.navigate('info'));

    root.querySelector('#save-settings').addEventListener('click', async () => {
      try {
        await persist(true);
      } catch (err) {
        toast(err.message, 'error');
      }
    });
  };

  render();
}
