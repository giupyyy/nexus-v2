import { invoke } from '../bridge.js';
import { icon } from '../icons.js';
import { esc, toast } from '../ui.js';
import { shrinkImage } from '../share.js';

export async function renderSettings(root, ctx) {
  const [cfg, profileLoaded] = await Promise.all([
    invoke('settings:get'),
    invoke('profile:get').catch(() => null)
  ]);
  const s = JSON.parse(JSON.stringify(cfg.settings));
  let clipFolders = (s.clipFolders || []).slice();
  let profile = {
    displayName: profileLoaded?.displayName || '',
    avatarDataUrl: profileLoaded?.avatarDataUrl || ''
  };
  let dirty = false;
  let lastSavedAt = null;
  let profileTimer = null;
  let profileSaving = false;
  let profileQueued = false;

  const paintStatus = () => {
    const el = root.querySelector('#set-status');
    if (!el) return;
    if (dirty) {
      el.dataset.state = 'dirty';
      el.innerHTML = `<span class="status-dot"></span><span>Unsaved changes</span>`;
    } else {
      el.dataset.state = 'ok';
      el.innerHTML = `<span class="status-dot"></span><span>${lastSavedAt ? `Saved · ${esc(lastSavedAt)}` : 'All changes saved'}</span>`;
    }
  };

  const setProfileStatus = (text, state = 'ok') => {
    const el = root.querySelector('#set-profile-status');
    if (!el) return;
    el.dataset.state = state;
    el.textContent = text;
  };

  const paintAvatar = () => {
    const el = root.querySelector('#set-avatar');
    if (el) {
      el.innerHTML = profile.avatarDataUrl
        ? `<img src="${esc(profile.avatarDataUrl)}" alt="Profile picture" />`
        : icon('user', 26);
    }
    const rm = root.querySelector('#set-avatar-remove');
    if (rm) rm.disabled = !profile.avatarDataUrl;
  };

  const persistProfile = async () => {
    if (profileSaving) { profileQueued = true; return; }
    profileSaving = true;
    setProfileStatus('Saving…', 'saving');
    try {
      const saved = await invoke('profile:save', profile);
      profile = {
        displayName: saved?.displayName || '',
        avatarDataUrl: saved?.avatarDataUrl || ''
      };
      ctx.appState.profile = saved;
      setProfileStatus(`Saved · ${new Date().toLocaleTimeString(undefined, { hour: '2-digit', minute: '2-digit' })}`, 'ok');
    } catch (err) {
      setProfileStatus(`Save failed: ${err.message}`, 'error');
    }
    profileSaving = false;
    if (profileQueued) {
      profileQueued = false;
      persistProfile();
    }
  };

  const queueProfileSave = () => {
    clearTimeout(profileTimer);
    setProfileStatus('Saving…', 'saving');
    profileTimer = setTimeout(persistProfile, 500);
  };

  const persist = async (showToast = true) => {
    const payload = {
      ...s,
      replaySourceFolder: root.querySelector('#set-demos')?.value.trim() ?? s.replaySourceFolder,
      archiveFolder: root.querySelector('#set-archive')?.value.trim() ?? s.archiveFolder,
      defaultGameMode: root.querySelector('#set-mode')?.value ?? s.defaultGameMode,
      clipAutoMatchWindowMinutes: Number(root.querySelector('#set-window')?.value) || 15,
      minimizeToTray: root.querySelector('#set-tray')?.checked ?? false,
      closeToTray: root.querySelector('#set-close-tray')?.checked ?? true,
      closePromptEnabled: root.querySelector('#set-close-prompt')?.checked ?? true,
      startWithWindows: root.querySelector('#set-startup')?.checked ?? false,
      startHidden: root.querySelector('#set-start-hidden')?.checked ?? false,
      notifyOnMatchSaved: root.querySelector('#set-notify')?.checked ?? true,
      confirmStopSession: root.querySelector('#set-confirm')?.checked ?? true,
      clipsEnabled: root.querySelector('#set-clips-enabled')?.checked ?? false,
      clipFolders
    };
    const res = await invoke('settings:save', payload);
    s.clipsEnabled = Boolean(res.settings?.clipsEnabled);
    ctx.appState.clipsEnabled = Boolean(res.clipsEnabled);
    dirty = false;
    lastSavedAt = new Date().toLocaleTimeString(undefined, { hour: '2-digit', minute: '2-digit' });
    if (showToast) toast('Settings saved.', 'ok');
    await ctx.refreshShellStatus();
    return res;
  };

  const render = () => {
    root.innerHTML = `
      <div class="stack-16 settings-page">
        <!-- Profile: only a name and a picture, saved automatically -->
        <section class="card settings-profile">
          <div class="sp-avatar-wrap">
            <div class="sp-avatar" id="set-avatar">${icon('user', 26)}</div>
            <div class="sp-avatar-actions">
              <button class="btn btn-xs" id="set-avatar-pick" type="button">${icon('upload', 12)}<span>Picture</span></button>
              <button class="btn btn-xs btn-ghost" id="set-avatar-remove" type="button">Remove</button>
            </div>
          </div>
          <div class="sp-fields">
            <label class="field-label" for="set-profile-name">Your name</label>
            <div class="sp-name-row">
              <input class="input sp-name" id="set-profile-name" maxlength="32" autocomplete="off" spellcheck="false" placeholder="Enter your name" value="${esc(profile.displayName)}" />
              <span class="save-status" id="set-profile-status" data-state="ok">Saved automatically</span>
            </div>
            <div class="field-hint">NEXUS greets you with this name and uses it on session share images. Your picture is stored only on this PC.</div>
          </div>
        </section>

        <div class="action-bar">
          <div class="action-bar-info">
            ${icon('settings', 16)}
            <span>Paths, read-only replay safety, optional clips and local backups.</span>
          </div>
          <div class="action-bar-actions">
            <span class="save-status" id="set-status" data-state="ok"></span>
            <button class="btn btn-primary btn-sm" id="save-settings" type="button">${icon('check', 14)}<span>Save Settings</span></button>
          </div>
        </div>

        <section class="grid-12 settings-grid">
          <div class="col-span-7 stack-16">
            <!-- Replay Safety & Paths -->
            <section class="card stack-12">
              <div class="card-header" style="margin-bottom:4px">
                <div>
                  <div class="card-title">${icon('shield', 15)}<span>Fortnite Replays &amp; Archive</span></div>
                  <div class="card-sub">Original .replay files are opened read-only and never modified, moved or deleted.</div>
                </div>
                <span class="badge ${cfg.demosFolderExists ? 'badge-ok' : 'badge-warn'}">${cfg.demosFolderExists ? 'Demos folder found' : 'Demos folder missing'}</span>
              </div>
              <div class="field">
                <label class="field-label" for="set-demos">Fortnite Demos Folder (Source, Read-Only)</label>
                <div class="input-group">
                  <input class="input mono" id="set-demos" value="${esc(s.replaySourceFolder)}" spellcheck="false" />
                  <button class="btn btn-sm" id="pick-demos" type="button">Browse</button>
                </div>
              </div>
              <div class="field">
                <label class="field-label" for="set-archive">NEXUS Session Archive Folder (Destination Copies)</label>
                <div class="input-group">
                  <input class="input mono" id="set-archive" value="${esc(s.archiveFolder)}" spellcheck="false" />
                  <button class="btn btn-sm" id="pick-archive" type="button">Browse</button>
                </div>
              </div>

              <div class="form-grid-2">
                <div class="field">
                  <label class="field-label" for="set-mode">Default Session Mode</label>
                  <select class="select" id="set-mode">
                    ${['Ranked Solo', 'Ranked Duo', 'Tournament Solo', 'Tournament Duo', 'Tournament Trio', 'Reload', 'Scrims', 'Creative / 1v1']
                      .map((m) => `<option ${s.defaultGameMode === m ? 'selected' : ''}>${m}</option>`).join('')}
                  </select>
                </div>
                <div class="field">
                  <label class="field-label">Session Preferences</label>
                  <div class="stack-8">
                    <label class="row" style="gap:8px;cursor:pointer"><input type="checkbox" id="set-confirm" ${s.confirmStopSession ? 'checked' : ''} /><span>Confirm before stopping an active session</span></label>
                    <label class="row" style="gap:8px;cursor:pointer"><input type="checkbox" id="set-tray" ${s.minimizeToTray ? 'checked' : ''} /><span>Minimize button sends NEXUS to the system tray</span></label>
                    <label class="row" style="gap:8px;cursor:pointer"><input type="checkbox" id="set-close-prompt" ${s.closePromptEnabled !== false ? 'checked' : ''} /><span>Ask before closing (Minimize to tray or Quit NEXUS)</span></label>
                    <label class="row" style="gap:8px;cursor:pointer"><input type="checkbox" id="set-close-tray" ${s.closeToTray !== false ? 'checked' : ''} /><span>When not asking: close button minimizes to the tray (tracking keeps running)</span></label>
                    <label class="row" style="gap:8px;cursor:pointer"><input type="checkbox" id="set-startup" ${s.startWithWindows ? 'checked' : ''} /><span>Start NEXUS with Windows</span></label>
                    <label class="row" style="gap:8px;cursor:pointer"><input type="checkbox" id="set-start-hidden" ${s.startHidden ? 'checked' : ''} /><span>Start hidden in the system tray (no window)</span></label>
                    <label class="row" style="gap:8px;cursor:pointer"><input type="checkbox" id="set-notify" ${s.notifyOnMatchSaved !== false ? 'checked' : ''} /><span>Show a notification when a match is saved</span></label>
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
                  ? `<div class="mini-empty">${icon('folder', 15)}<span>No clips folder chosen. Choose a folder to enable the Clips view.</span></div>`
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
                  <label class="field-label" for="set-window">Auto-Match Clip Window (minutes)</label>
                  <input class="input mono" type="number" min="1" max="180" id="set-window" value="${s.clipAutoMatchWindowMinutes ?? 15}" style="max-width:180px" />
                </div>` : ''}
            </section>
          </div>

          <div class="col-span-5 stack-16">
            <!-- Appearance shortcut -->
            <section class="card stack-12">
              <div class="card-header" style="margin-bottom:4px">
                <div>
                  <div class="card-title">${icon('palette', 15)}<span>Appearance &amp; Layout</span></div>
                  <div class="card-sub">Themes, adaptive background colors, dashboard widgets and sidebar layout.</div>
                </div>
              </div>
              <div class="row-wrap">
                <button class="btn btn-sm btn-primary" id="btn-customize" type="button">${icon('palette', 14)}<span>Open Customization Studio</span></button>
              </div>
            </section>

            <!-- Tour, shortcuts and updates -->
            <section class="card stack-12">
              <div class="card-header" style="margin-bottom:4px">
                <div>
                  <div class="card-title">${icon('sparkles', 15)}<span>Tour, Shortcuts &amp; Updates</span></div>
                  <div class="card-sub">Redo the tour any time, view shortcuts or check GitHub for a newer NEXUS version.</div>
                </div>
              </div>
              <div class="row-wrap">
                <button class="btn btn-sm btn-primary" id="btn-tour" type="button">${icon('play', 14)}<span>Take the Tour</span></button>
                <button class="btn btn-sm" id="btn-shortcuts" type="button">${icon('keyboard', 14)}<span>Keyboard Shortcuts</span></button>
              </div>
              <div class="inline-list-row">
                <div>
                  <div style="font-weight:600;font-size:12.5px">NEXUS v${esc(cfg.appVersion || '0.2.0')}</div>
                  <div style="font-size:11.5px;color:var(--text-muted)">Update check reads the public GitHub releases page only.</div>
                </div>
                <button class="btn btn-sm" id="btn-check-updates" type="button">${icon('refresh', 14)}<span>Check for Updates</span></button>
              </div>
              <div id="set-update-result" style="font-size:12px;color:var(--text-secondary)"></div>
            </section>

            <!-- Data & Backups -->
            <section class="card stack-12">
              <div class="card-header" style="margin-bottom:4px">
                <div>
                  <div class="card-title">${icon('hardDrive', 15)}<span>Local Database &amp; Backups</span></div>
                  <div class="card-sub">Automatic daily backups (7 kept), restore, import/export, undo delete and repair.</div>
                </div>
              </div>
              <div class="mono" style="font-size:11.5px;color:var(--text-muted);white-space:nowrap;overflow:hidden;text-overflow:ellipsis" title="${esc(cfg.databasePath)}">${esc(cfg.databasePath)}</div>
              <div class="row-wrap">
                <button class="btn btn-sm" id="btn-backup" type="button">${icon('download', 14)}<span>Backup Database (.db)</span></button>
                <button class="btn btn-sm" id="btn-copy-data" type="button">${icon('copy', 14)}<span>Copy Data Path</span></button>
              </div>
              <div class="row-wrap">
                <button class="btn btn-sm btn-primary" id="btn-data-repair" type="button">${icon('shield', 14)}<span>Backups, Import &amp; Repair</span></button>
              </div>
            </section>

            <!-- Read-only promise -->
            <section class="card stack-8" style="background:linear-gradient(160deg, var(--accent-dim), transparent 60%), var(--bg-surface)">
              <div class="card-title" style="font-size:13.5px">${icon('shield', 15)}<span>Your replays always stay safe</span></div>
              <div style="font-size:12px;line-height:1.6;color:var(--text-secondary)">
                NEXUS only reads finished replays and copies them into your archive folder. Deleting a session or match in NEXUS removes the record, never your original Fortnite replay.
              </div>
            </section>
          </div>
        </section>
      </div>
    `;

    root.querySelectorAll('#set-demos, #set-archive, #set-mode, #set-window, #set-confirm, #set-tray, #set-close-prompt, #set-close-tray, #set-startup, #set-start-hidden, #set-notify').forEach((el) => {
      el.addEventListener('input', () => { dirty = true; paintStatus(); });
      el.addEventListener('change', () => { dirty = true; paintStatus(); });
    });

    // ---- Profile (auto-save) ----
    paintAvatar();
    const nameInput = root.querySelector('#set-profile-name');
    nameInput.addEventListener('input', () => {
      profile.displayName = nameInput.value;
      queueProfileSave();
    });
    nameInput.addEventListener('blur', () => {
      if (profileTimer) {
        clearTimeout(profileTimer);
        profileTimer = null;
        persistProfile();
      }
    });
    root.querySelector('#set-avatar-pick').addEventListener('click', async () => {
      try {
        const path = await invoke('dialog:pickFile', {
          title: 'Choose profile picture',
          filter: 'Images (*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.gif)|*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.gif'
        });
        if (!path) return;
        const dataUrl = await invoke('files:readImage', { path });
        const small = await shrinkImage(dataUrl, 256);
        profile.avatarDataUrl = small;
        paintAvatar();
        await persistProfile();
      } catch (err) {
        toast(err.message, 'error');
      }
    });
    root.querySelector('#set-avatar-remove').addEventListener('click', async () => {
      if (!profile.avatarDataUrl) return;
      profile.avatarDataUrl = '';
      paintAvatar();
      await persistProfile();
    });

    root.querySelector('#pick-demos').addEventListener('click', async () => {
      const p = await invoke('dialog:pickFolder', { title: 'Select Fortnite Demos folder' });
      if (p) { root.querySelector('#set-demos').value = p; dirty = true; paintStatus(); }
    });
    root.querySelector('#pick-archive').addEventListener('click', async () => {
      const p = await invoke('dialog:pickFolder', { title: 'Select NEXUS archive destination folder' });
      if (p) { root.querySelector('#set-archive').value = p; dirty = true; paintStatus(); }
    });
    root.querySelector('#add-clip-folder').addEventListener('click', async () => {
      const p = await invoke('dialog:pickFolder', { title: 'Choose a folder containing your clips' });
      if (p && !clipFolders.includes(p)) {
        clipFolders.push(p);
        dirty = true;
        render();
      }
    });
    root.querySelectorAll('.rm-clip-folder').forEach((btn) => {
      btn.addEventListener('click', () => {
        clipFolders.splice(Number(btn.dataset.i), 1);
        dirty = true;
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
    root.querySelector('#btn-data-repair').addEventListener('click', () => ctx.navigate('data'));
    root.querySelector('#btn-customize').addEventListener('click', () => ctx.navigate('customization'));
    root.querySelector('#btn-tour').addEventListener('click', () => ctx.startTour());
    root.querySelector('#btn-shortcuts').addEventListener('click', () => ctx.openShortcuts());
    root.querySelector('#btn-check-updates').addEventListener('click', async () => {
      const resultEl = root.querySelector('#set-update-result');
      const btn = root.querySelector('#btn-check-updates');
      btn.disabled = true;
      resultEl.innerHTML = '<span style="color:var(--text-muted)">Checking GitHub releases…</span>';
      try {
        const r = await invoke('update:check');
        if (!r?.ok) {
          resultEl.innerHTML = `<span style="color:var(--warn)">${esc(r?.message || 'Update check failed.')}</span>`;
        } else if (r.hasUpdate) {
          resultEl.innerHTML = `<div class="notice-bar" style="margin:0">${icon('download', 15)}<span><strong>Version ${esc(r.latestVersion)} is available.</strong> You have v${esc(r.currentVersion)}. <a href="${esc(r.releaseUrl || cfg.releasesUrl)}" target="_blank" rel="noopener noreferrer">Open the release page</a></span></div>`;
        } else {
          resultEl.innerHTML = `<span style="color:var(--ok)">${icon('check', 14)} ${esc(r.message || 'You are up to date.')}</span>`;
        }
      } catch (err) {
        resultEl.innerHTML = `<span style="color:var(--warn)">${esc(err.message || 'Update check failed.')}</span>`;
      }
      btn.disabled = false;
    });

    root.querySelector('#save-settings').addEventListener('click', async () => {
      try {
        await persist(true);
        paintStatus();
      } catch (err) {
        toast(err.message, 'error');
      }
    });

    paintStatus();
  };

  render();

  return () => {
    clearTimeout(profileTimer);
    if (profileTimer) persistProfile().catch(() => { });
  };
}
