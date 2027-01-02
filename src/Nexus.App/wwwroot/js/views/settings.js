import { invoke } from '../bridge.js';
import { icon } from '../icons.js';
import { esc, toast, openModal, fmtBytes } from '../ui.js';
import { shrinkImage } from '../share.js';
import { showUpdateModal } from '../update.js';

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
  let settingsTimer = null;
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
        : icon('user', 22);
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
    profileTimer = setTimeout(() => { profileTimer = null; persistProfile(); }, 500);
  };

  const syncFormToState = () => {
    s.replaySourceFolder = root.querySelector('#set-demos')?.value.trim() ?? s.replaySourceFolder;
    s.archiveFolder = root.querySelector('#set-archive')?.value.trim() ?? s.archiveFolder;
    s.defaultGameMode = root.querySelector('#set-mode')?.value ?? s.defaultGameMode;
    s.clipAutoMatchWindowMinutes = Number(root.querySelector('#set-window')?.value) || 15;
    s.minimizeToTray = root.querySelector('#set-tray')?.checked ?? false;
    s.closeToTray = root.querySelector('#set-close-tray')?.checked ?? true;
    s.closePromptEnabled = root.querySelector('#set-close-prompt')?.checked ?? true;
    s.startWithWindows = root.querySelector('#set-startup')?.checked ?? false;
    s.notifyOnMatchSaved = root.querySelector('#set-notify')?.checked ?? true;
    s.confirmStopSession = root.querySelector('#set-confirm')?.checked ?? true;
    s.trackAllGamesWhenEnabled = root.querySelector('#set-track-all')?.checked ?? false;
    s.backupFolder = root.querySelector('#set-backup-folder')?.value.trim() ?? s.backupFolder ?? '';
    s.autoImportReplays = root.querySelector('#set-auto-import')?.checked ?? false;
    s.archiveGuardEnabled = root.querySelector('#set-archive-guard')?.checked ?? true;
    s.clipAutoLink = root.querySelector('#set-clip-autolink')?.checked ?? true;
  };

  const persist = async (showToast = true) => {
    syncFormToState();
    const payload = {
      ...s,
      clipsEnabled: true,
      clipFolders
    };
    const res = await invoke('settings:save', payload);
    s.clipsEnabled = true;
    ctx.appState.clipsEnabled = Boolean(res.clipsEnabled);
    dirty = false;
    lastSavedAt = new Date().toLocaleTimeString(undefined, { hour: '2-digit', minute: '2-digit' });
    if (showToast) toast('Settings saved.', 'ok');
    await ctx.refreshShellStatus();
    return res;
  };

  // Settings save by themselves shortly after a change, so navigating away never loses edits.
  const markDirty = () => {
    dirty = true;
    paintStatus();
    clearTimeout(settingsTimer);
    settingsTimer = setTimeout(async () => {
      settingsTimer = null;
      if (!dirty) return;
      try {
        await persist(false);
        paintStatus();
      } catch (err) {
        toast(err.message || 'Could not save settings.', 'error');
      }
    }, 700);
  };

  const toggleRow = ({ id, title, desc = '', checked }) => `
    <label class="set-row set-row-toggle">
      <span class="set-row-text">
        <span class="set-row-title">${esc(title)}</span>
        ${desc ? `<span class="set-row-desc">${esc(desc)}</span>` : ''}
      </span>
      <span class="switch"><input type="checkbox" id="${id}" ${checked ? 'checked' : ''} /><span class="switch-track"></span></span>
    </label>`;

  const MODE_OPTIONS = ['Standard', 'Ranked', 'Competitive', 'Casual', 'Scrims', 'Tournament', 'Training', 'Custom'];

  const folderLeaf = (p) => {
    const parts = String(p || '').trim().split(/[\\/]+/).filter(Boolean);
    return parts.length ? parts[parts.length - 1] : '';
  };

  const folderCard = ({ id, value, emptyTitle, emptySub, buttons = '', small = false }) => {
    const text = String(value || '').trim();
    const leaf = folderLeaf(text);
    const empty = !text;
    return `
      <div class="folder-card ${small ? 'folder-card-sm' : ''} ${empty ? 'is-empty' : ''}" data-folder-card="${esc(id)}" data-empty-title="${esc(emptyTitle)}" data-empty-sub="${esc(emptySub)}">
        <span class="folder-card-ic" aria-hidden="true">${icon('folder', small ? 14 : 16)}</span>
        <div class="folder-card-info">
          <span class="folder-card-name" id="${esc(id)}-fname">${esc(empty ? emptyTitle : leaf)}</span>
          <span class="folder-card-path mono" id="${esc(id)}-fpath" title="${esc(text)}">${esc(empty ? emptySub : text)}</span>
        </div>
        ${buttons ? `<div class="folder-card-actions">${buttons}</div>` : ''}
      </div>`;
  };

  const windowHint = (minutes) => `A clip saved up to ${minutes} minute${minutes === 1 ? '' : 's'} before or after a match is linked to it. Linked clips also show in that session.`;

  const render = () => {
    const currentMode = s.defaultGameMode || 'Standard';
    const modeOptions = MODE_OPTIONS.includes(currentMode) ? MODE_OPTIONS : [currentMode, ...MODE_OPTIONS];
    root.innerHTML = `
      <div class="stack-12 settings-page">
        <div class="set-topbar">
          <div class="set-topbar-text">
            <strong>Settings</strong>
            <span>Preferences for NEXUS on this PC. Changes save automatically.</span>
          </div>
          <div class="row" style="gap:10px">
            <span class="save-status" id="set-status" data-state="ok"></span>
            <button class="btn btn-primary btn-sm" id="save-settings" type="button">${icon('check', 14)}<span>Save Settings</span></button>
          </div>
        </div>

        <section class="card settings-profile set-profile-card">
          <div class="sp-avatar-wrap">
            <div class="sp-avatar" id="set-avatar">${icon('user', 22)}</div>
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
          </div>
        </section>

        <div class="settings-cols">
          <div class="stack-12">
            <section class="card set-card">
              <div class="set-card-head">
                <div class="set-card-title">${icon('settings', 15)}<span>General</span></div>
              </div>
              <div class="set-rows">
                ${toggleRow({ id: 'set-track-all', title: 'Track all games when Auto Tracking is enabled', desc: 'On: enabled games are detected and recorded without a session. Off: start a session first — NEXUS records only while it is open.', checked: Boolean(s.trackAllGamesWhenEnabled) })}
                ${toggleRow({ id: 'set-confirm', title: 'Confirm before stopping a session', checked: s.confirmStopSession !== false })}
                ${toggleRow({ id: 'set-notify', title: 'Notify when a match is saved', checked: s.notifyOnMatchSaved !== false })}
                ${toggleRow({ id: 'set-tray', title: 'Minimize button sends NEXUS to the tray', checked: s.minimizeToTray })}
                ${toggleRow({ id: 'set-close-prompt', title: 'Ask before closing', desc: 'Minimize to tray or quit NEXUS', checked: s.closePromptEnabled !== false })}
                ${toggleRow({ id: 'set-close-tray', title: 'Close button minimizes to tray when not asking', checked: s.closeToTray !== false })}
                ${toggleRow({ id: 'set-startup', title: 'Start with Windows', checked: s.startWithWindows })}
              </div>
            </section>

            <section class="card set-card">
              <div class="set-card-head">
                <div class="set-card-title">${icon('sessions', 15)}<span>Replay Archive</span></div>
                <span class="badge ${cfg.demosFolderExists ? 'badge-ok' : 'badge-warn'}">${cfg.demosFolderExists ? 'Replay folder found' : 'Replay folder missing'}</span>
              </div>
              <div class="set-field-row">
                <label class="set-field-label" for="set-demos">Replay folder (read-only, optional)</label>
                <input class="sr-only" id="set-demos" value="${esc(s.replaySourceFolder)}" spellcheck="false" tabindex="-1" aria-hidden="true" />
                ${folderCard({
                  id: 'set-demos',
                  value: s.replaySourceFolder,
                  emptyTitle: 'No replay folder chosen',
                  emptySub: 'Optional · choose your Fortnite replay folder',
                  buttons: `<button class="btn btn-sm" id="pick-demos" type="button">${icon('folder', 13)}<span>Change Folder…</span></button><button class="btn btn-sm btn-ghost" id="clear-demos" type="button" ${s.replaySourceFolder ? '' : 'disabled'}>Clear</button>`
                })}
              </div>
              <div class="set-field-row">
                <label class="set-field-label" for="set-archive">Archive folder</label>
                <input class="sr-only" id="set-archive" value="${esc(s.archiveFolder)}" spellcheck="false" tabindex="-1" aria-hidden="true" />
                ${folderCard({
                  id: 'set-archive',
                  value: s.archiveFolder,
                  emptyTitle: 'Archive folder not set',
                  emptySub: 'Choose where NEXUS keeps archived replay copies',
                  buttons: `<button class="btn btn-sm" id="pick-archive" type="button">${icon('folder', 13)}<span>Change Folder…</span></button>`
                })}
              </div>
              <div class="form-grid-2">
                <div class="field">
                  <label class="field-label" for="set-mode">Default session mode</label>
                  <select class="select" id="set-mode">
                    ${modeOptions.map((m) => `<option ${currentMode === m ? 'selected' : ''}>${m}</option>`).join('')}
                  </select>
                </div>
              </div>
              ${toggleRow({ id: 'set-auto-import', title: 'Import new replays automatically', desc: 'Checks the replay folder every 20 seconds. New finished .replay files are copied read-only into a new imported session. Originals stay untouched.', checked: Boolean(s.autoImportReplays) })}
              ${toggleRow({ id: 'set-archive-guard', title: 'Background archive guard', desc: 'Checks archived replay files every few minutes and warns when files are moved or missing. You can relink the file or open Archive Health.', checked: s.archiveGuardEnabled !== false })}
              <div class="set-note">${icon('shield', 13)}<span>Watches .replay files (Unreal Engine games, for example Fortnite) while a session is open and copies finished replays to the archive folder. Originals stay untouched.</span></div>
            </section>

            <section class="card set-card">
              <div class="set-card-head">
                <div class="set-card-title">${icon('clips', 15)}<span>Clips</span></div>
                ${clipFolders.length > 0 ? `<span class="badge badge-ok">${clipFolders.length} folder(s)</span>` : ''}
              </div>
              <div class="set-note">${icon('shield', 13)}<span>Read-only clip indexing. Choose a folder to scan your clips; files are never moved or changed. OBS Studio clip saving is set up on the Clips page.</span></div>
              ${toggleRow({ id: 'set-clip-autolink', title: 'Link clips to matches and sessions automatically', desc: 'When NEXUS scans clips, clips near a match time are linked to that match and shown in its session. You can still change or remove links on the Clips page.', checked: s.clipAutoLink !== false })}
              <div class="stack-8" id="clip-folders-list">
                ${clipFolders.length === 0
                  ? `<div class="folder-empty">${icon('folder', 16)}<span><strong>No clips folders yet.</strong> Add a folder with your clips. NEXUS only reads files and never moves or changes them.</span></div>`
                  : clipFolders.map((f, idx) => folderCard({
                      id: `clip-folder-${idx}`,
                      value: f,
                      small: true,
                      emptyTitle: 'Clips folder',
                      emptySub: '',
                      buttons: `<button class="icon-btn rm-clip-folder" data-i="${idx}" type="button" title="Remove folder" aria-label="Remove ${esc(folderLeaf(f) || 'clips folder')}">${icon('trash', 14)}</button>`
                    })).join('')}
              </div>
              <div class="row-wrap">
                <button class="btn btn-sm" id="add-clip-folder" type="button">${icon('plus', 14)}<span>Add Clips Folder</span></button>
              </div>
              <div class="clip-window-field">
                <div class="clip-window-head">
                  <label class="field-label" for="set-window">Link clips within (minutes)</label>
                  <span class="badge" id="clip-window-badge">${Number(s.clipAutoMatchWindowMinutes ?? 15)} min before &amp; after</span>
                </div>
                <div class="clip-window-row">
                  <input class="input mono" type="number" min="1" max="180" id="set-window" value="${s.clipAutoMatchWindowMinutes ?? 15}" aria-describedby="clip-window-hint" />
                  <span class="clip-window-unit">minutes before and after each match</span>
                </div>
                <div class="clip-window-hint" id="clip-window-hint">${esc(windowHint(Number(s.clipAutoMatchWindowMinutes ?? 15) || 15))}</div>
              </div>
            </section>
          </div>

          <div class="stack-12">
            <section class="card set-card">
              <div class="set-card-head">
                <div class="set-card-title">${icon('palette', 15)}<span>Appearance</span></div>
              </div>
              <div class="set-note">Themes, colors, wallpapers, dashboard widgets and animation effects.</div>
              <div class="row-wrap">
                <button class="btn btn-sm btn-primary" id="btn-customize" type="button">${icon('palette', 14)}<span>Open Customization</span></button>
                <button class="btn btn-sm" id="btn-theme-quick" type="button">${icon('eye', 14)}<span>Light / Dark</span></button>
              </div>
            </section>

            <section class="card set-card">
              <div class="set-card-head">
                <div class="set-card-title">${icon('hardDrive', 15)}<span>Data &amp; Backups</span></div>
              </div>
              <div class="set-path mono" title="${esc(cfg.databasePath)}">${esc(cfg.databasePath)}</div>
              <div class="set-note">One automatic backup per day (newest 7 kept) and a safety backup before every update or restore. Backups include sessions, matches, profile, settings and archive records.</div>
              <div class="set-field-row">
                <label class="set-field-label" for="set-backup-folder">Backup folder</label>
                <input class="sr-only" id="set-backup-folder" value="${esc(s.backupFolder || '')}" placeholder="${esc(cfg.defaultBackupDirectory || '')}" spellcheck="false" tabindex="-1" aria-hidden="true" />
                ${folderCard({
                  id: 'set-backup-folder',
                  value: s.backupFolder || '',
                  emptyTitle: 'Default backup folder',
                  emptySub: cfg.backupDirectory || cfg.defaultBackupDirectory || '',
                  buttons: `<button class="btn btn-sm" id="pick-backup-folder" type="button">${icon('folder', 13)}<span>Change Folder…</span></button><button class="btn btn-sm btn-ghost" id="clear-backup-folder" type="button" ${s.backupFolder ? '' : 'disabled'}>Use Default</button>`
                })}
                <div class="set-hint" id="backup-folder-current">Current: ${esc(cfg.backupDirectory || cfg.defaultBackupDirectory || '')}</div>
              </div>
              <div class="row-wrap">
                <button class="btn btn-sm" id="btn-backup" type="button">${icon('download', 14)}<span>Backup Database</span></button>
                <button class="btn btn-sm" id="btn-copy-data" type="button">${icon('copy', 14)}<span>Copy Path</span></button>
                <button class="btn btn-sm" id="btn-data-repair" type="button">${icon('shield', 14)}<span>Backups &amp; Repair</span></button>
              </div>
            </section>

            <section class="card set-card" id="migration-card">
              <div class="set-card-head">
                <div class="set-card-title">${icon('external', 15)}<span>Move to a New PC</span></div>
              </div>
              <div class="set-note">${icon('shield', 13)}<span>Export one bundle with your database, settings, themes, profile, archive manifest and checksums. Replay files are optional. Import it on another PC with a preview.</span></div>
              <div class="row-wrap">
                <button class="btn btn-sm btn-primary" id="mig-export" type="button">${icon('download', 14)}<span>Export Bundle…</span></button>
                <button class="btn btn-sm" id="mig-import" type="button">${icon('upload', 14)}<span>Import Bundle…</span></button>
              </div>
            </section>

            <section class="card set-card">
              <div class="set-card-head">
                <div class="set-card-title">${icon('sparkles', 15)}<span>Help &amp; Updates</span></div>
              </div>
              <div class="row-wrap">
                <button class="btn btn-sm" id="btn-tour" type="button">${icon('play', 14)}<span>Take the Tour</span></button>
                <button class="btn btn-sm" id="btn-shortcuts" type="button">${icon('keyboard', 14)}<span>Shortcuts</span></button>
              </div>
              <div class="set-update-row">
                <div>
                  <div style="font-weight:600;font-size:12.5px">NEXUS v${esc(cfg.appVersion || '0.17.0')}</div>
                  <div class="set-hint">NEXUS checks for updates on every start. Updates install by themselves and restart NEXUS.</div>
                </div>
                <button class="btn btn-sm" id="btn-check-updates" type="button">${icon('refresh', 14)}<span>Check for Updates</span></button>
              </div>
              ${cfg.rollback?.available ? `
                <div class="set-update-row" id="set-rollback-row">
                  <div>
                    <div style="font-weight:600;font-size:12.5px">Previous version saved${cfg.rollback.previousVersion ? ` (v${esc(cfg.rollback.previousVersion)})` : ''}</div>
                    <div class="set-hint">NEXUS keeps the app files from before your last update. You can go back to that version. Your data stays untouched.</div>
                  </div>
                  <button class="btn btn-sm" id="btn-rollback" type="button">${icon('rotate', 14)}<span>Go Back</span></button>
                </div>` : ''}
              <div id="set-update-result" class="set-update-result"></div>
            </section>
          </div>
        </div>
      </div>
    `;

    const paintFolderCard = (id, rawValue) => {
      const card = root.querySelector(`[data-folder-card="${id}"]`);
      if (!card) return;
      const value = String(rawValue || '').trim();
      const leaf = folderLeaf(value);
      const empty = !value;
      const emptyTitle = card.dataset.emptyTitle || 'No folder selected';
      const emptySub = card.dataset.emptySub || '';
      card.classList.toggle('is-empty', empty);
      const nameEl = root.querySelector(`#${id}-fname`);
      const pathEl = root.querySelector(`#${id}-fpath`);
      if (nameEl) nameEl.textContent = empty ? emptyTitle : leaf;
      if (pathEl) {
        pathEl.textContent = empty ? emptySub : value;
        pathEl.title = empty ? '' : value;
      }
      if (id === 'set-backup-folder') {
        const cur = root.querySelector('#backup-folder-current');
        if (cur) cur.textContent = `Current: ${value || cfg.backupDirectory || cfg.defaultBackupDirectory || ''}`;
        const clear = root.querySelector('#clear-backup-folder');
        if (clear) clear.disabled = empty;
      }
      if (id === 'set-demos') {
        const clear = root.querySelector('#clear-demos');
        if (clear) clear.disabled = empty;
      }
    };
    const syncFolderCards = () => {
      paintFolderCard('set-demos', root.querySelector('#set-demos')?.value ?? '');
      paintFolderCard('set-archive', root.querySelector('#set-archive')?.value ?? '');
      paintFolderCard('set-backup-folder', root.querySelector('#set-backup-folder')?.value ?? '');
    };
    const updateClipWindowHint = () => {
      const raw = Number(root.querySelector('#set-window')?.value);
      const minutes = Math.max(1, Math.min(180, Number.isFinite(raw) && raw > 0 ? Math.round(raw) : 15));
      const hint = root.querySelector('#clip-window-hint');
      if (hint) hint.textContent = windowHint(minutes);
      const badge = root.querySelector('#clip-window-badge');
      if (badge) badge.textContent = `${minutes} min before & after`;
    };

    root.querySelectorAll('#set-demos, #set-archive, #set-backup-folder, #set-mode, #set-window, #set-track-all, #set-confirm, #set-tray, #set-close-prompt, #set-close-tray, #set-startup, #set-notify, #set-auto-import, #set-clip-autolink').forEach((el) => {
      el.addEventListener('input', () => {
        if (el.matches('#set-demos, #set-archive, #set-backup-folder')) syncFolderCards();
        if (el.id === 'set-window') updateClipWindowHint();
        markDirty();
      });
      el.addEventListener('change', markDirty);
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
      const p = await invoke('dialog:pickFolder', { title: 'Select replay folder' });
      if (p) { root.querySelector('#set-demos').value = p; syncFolderCards(); markDirty(); }
    });
    root.querySelector('#clear-demos')?.addEventListener('click', () => {
      root.querySelector('#set-demos').value = ''; syncFolderCards(); markDirty();
    });
    root.querySelector('#pick-archive').addEventListener('click', async () => {
      const p = await invoke('dialog:pickFolder', { title: 'Select NEXUS archive destination folder' });
      if (p) { root.querySelector('#set-archive').value = p; syncFolderCards(); markDirty(); }
    });
    root.querySelector('#pick-backup-folder').addEventListener('click', async () => {
      const p = await invoke('dialog:pickFolder', { title: 'Select NEXUS backup folder' });
      if (p) { root.querySelector('#set-backup-folder').value = p; syncFolderCards(); markDirty(); }
    });
    root.querySelector('#clear-backup-folder')?.addEventListener('click', () => {
      root.querySelector('#set-backup-folder').value = ''; syncFolderCards(); markDirty();
    });
    root.querySelector('#add-clip-folder').addEventListener('click', async () => {
      const p = await invoke('dialog:pickFolder', { title: 'Choose a folder containing your clips' });
      if (p && !clipFolders.includes(p)) {
        syncFormToState();
        clipFolders.push(p);
        markDirty();
        render();
      }
    });
    root.querySelectorAll('.rm-clip-folder').forEach((btn) => {
      btn.addEventListener('click', () => {
        syncFormToState();
        clipFolders.splice(Number(btn.dataset.i), 1);
        markDirty();
        render();
      });
    });
    root.querySelector('#btn-backup').addEventListener('click', async () => {
      try {
        const r = await invoke('settings:backupDb');
        if (r.ok) toast(`Backup saved to ${r.path}`, 'ok');
      } catch (err) {
        toast(err.message || 'Could not create a backup.', 'error');
      }
    });
    root.querySelector('#btn-copy-data').addEventListener('click', async () => {
      try {
        await invoke('clipboard:copy', { text: cfg.dataDirectory });
        toast('Data folder path copied to clipboard.', 'ok');
      } catch (err) {
        toast(err.message || 'Could not copy the path.', 'error');
      }
    });
    root.querySelector('#btn-data-repair').addEventListener('click', () => ctx.navigate('data'));
    root.querySelector('#btn-customize').addEventListener('click', () => ctx.navigate('customization'));
    root.querySelector('#btn-theme-quick').addEventListener('click', () => ctx.toggleLightTheme());
    root.querySelector('#btn-tour').addEventListener('click', () => ctx.startTour());
    root.querySelector('#btn-shortcuts').addEventListener('click', () => ctx.openShortcuts());

    // ---- Migration bundle: move NEXUS to another PC ----
    root.querySelector('#mig-export')?.addEventListener('click', () => {
      openModal({
        title: 'Export Migration Bundle',
        bodyHtml: `
          <div class="notice-bar">${icon('shield', 16)}<span>The bundle contains a copy of your database (sessions, matches, tracked stats, clips index, tournaments, profile, settings and themes) plus a manifest with SHA-256 checksums and your archive list.</span></div>
          <label class="row-between" style="padding:10px 0;gap:12px">
            <span><strong style="font-size:12.5px">Include replay files</strong><br><span class="set-hint">Adds the archived .replay files from this PC. The bundle can be large.</span></span>
            <span class="switch"><input type="checkbox" id="mig-include-replays" /><span class="switch-track"></span></span>
          </label>`,
        footerHtml: `<button class="btn btn-ghost" id="mig-export-cancel" type="button">Cancel</button><button class="btn btn-primary" id="mig-export-confirm" type="button">${icon('download', 14)}<span>Save Bundle…</span></button>`,
        onMount: (el, close) => {
          el.querySelector('#mig-export-cancel').addEventListener('click', close);
          el.querySelector('#mig-export-confirm').addEventListener('click', async () => {
            const btn = el.querySelector('#mig-export-confirm');
            if (btn.disabled) return;
            btn.disabled = true;
            try {
              const r = await invoke('migration:export', { includeReplays: el.querySelector('#mig-include-replays').checked });
              if (!r || r.cancelled) { btn.disabled = false; return; }
              if (!r.ok) throw new Error(r.message || 'Export failed.');
              close();
              toast(`${r.message || 'Migration bundle saved.'} ${fmtBytes(r.bytes || 0)} · ${r.path}`, 'ok');
            } catch (err) {
              toast(err.message || 'Could not export the migration bundle.', 'error');
              btn.disabled = false;
            }
          });
        }
      });
    });

    root.querySelector('#mig-import')?.addEventListener('click', async () => {
      try {
        const path = await invoke('dialog:pickFile', {
          title: 'Choose NEXUS migration bundle',
          filter: 'NEXUS bundle (*.nexusbundle.zip)|*.nexusbundle.zip'
        });
        if (!path) return;
        const preview = await invoke('migration:preview', { path });
        if (!preview?.valid) { toast(preview?.message || 'This migration bundle is not valid.', 'error'); return; }
        const counts = preview.counts || {};
        const hasReplays = (preview.replayFileCount || 0) > 0 && preview.includeReplays;
        openModal({
          title: 'Import Migration Bundle?',
          bodyHtml: `
            <div class="notice-bar warn">${icon('shield', 16)}<span>This replaces your current NEXUS data with the data in the bundle. Your current database is saved first as a safety backup. Settings, profile and themes come from the bundle.</span></div>
            <div class="row-wrap" style="margin:10px 0">
              <span class="stat-chip">Sessions <strong>${counts.sessions ?? 0}</strong></span>
              <span class="stat-chip">Matches <strong>${counts.matches ?? 0}</strong></span>
              <span class="stat-chip">Tracked <strong>${counts.trackedMatches ?? 0}</strong></span>
              <span class="stat-chip">Tournaments <strong>${counts.tournaments ?? 0}</strong></span>
              <span class="stat-chip">Clips <strong>${counts.clips ?? 0}</strong></span>
            </div>
            <div class="data-row-sub" style="margin-bottom:8px">${preview.profileName ? `Profile: ${esc(preview.profileName)} · ` : ''}Bundle from NEXUS v${esc(preview.appVersion || '?')} · ${fmtBytes(preview.sizeBytes || 0)} · Replays: ${preview.replayFileCount || 0} file(s), ${fmtBytes(preview.replayBytes || 0)}</div>
            <label class="row-between" style="padding:8px 0;gap:12px">
              <span><strong style="font-size:12.5px">Restore replay files from the bundle</strong><br><span class="set-hint">${hasReplays ? 'Extracts replay copies into this PC\'s archive folder and links them to their matches.' : 'This bundle has no replay files included. Match paths stay as recorded in the database.'}</span></span>
              <span class="switch"><input type="checkbox" id="mig-import-replays" ${hasReplays ? 'checked' : ''} ${hasReplays ? '' : 'disabled'} /><span class="switch-track"></span></span>
            </label>`,
          footerHtml: `<button class="btn btn-ghost" id="mig-import-cancel" type="button">Cancel</button><button class="btn btn-danger" id="mig-import-confirm" type="button">${icon('upload', 14)}<span>Import Bundle</span></button>`,
          onMount: (el, close) => {
            el.querySelector('#mig-import-cancel').addEventListener('click', close);
            el.querySelector('#mig-import-confirm').addEventListener('click', async () => {
              const btn = el.querySelector('#mig-import-confirm');
              if (btn.disabled) return;
              btn.disabled = true;
              try {
                const cb = el.querySelector('#mig-import-replays');
                const r = await invoke('migration:import', { path, includeReplays: Boolean(cb && cb.checked && !cb.disabled) });
                if (!r?.ok) throw new Error(r?.message || 'Import failed.');
                close();
                toast(r.message || 'Migration bundle imported.', 'ok');
                try { await ctx.reloadCustomization?.(); } catch { }
                try { await ctx.refreshShellStatus?.(); } catch { }
                if (Array.isArray(r.warnings) && r.warnings.length) toast(r.warnings[0], 'warn');
              } catch (err) {
                toast(err.message || 'Could not import the migration bundle.', 'error');
                btn.disabled = false;
              }
            });
          }
        });
      } catch (err) {
        toast(err.message || 'Could not open the migration bundle.', 'error');
      }
    });
    root.querySelector('#btn-rollback')?.addEventListener('click', () => {
      const nextVersion = cfg.rollback?.previousVersion ? `v${cfg.rollback.previousVersion}` : 'the previous version';
      openModal({
        title: 'Go back to the previous version?',
        bodyHtml: `<div class="notice-bar warn">${icon('rotate', 16)}<span>NEXUS will close, replace its app files with ${esc(nextVersion)} and start again. Your data, settings and replays stay untouched.</span></div>`,
        footerHtml: `<button class="btn btn-ghost" id="rb-cancel" type="button">Cancel</button><button class="btn btn-primary" id="rb-confirm" type="button">${icon('rotate', 14)}<span>Go Back</span></button>`,
        onMount: (el, close) => {
          el.querySelector('#rb-cancel').addEventListener('click', close);
          el.querySelector('#rb-confirm').addEventListener('click', async () => {
            const btn = el.querySelector('#rb-confirm');
            if (btn.disabled) return;
            btn.disabled = true;
            try {
              const r = await invoke('update:rollback');
              if (!r?.ok) throw new Error(r?.message || 'Could not start the rollback.');
              close();
              toast(r.message || 'NEXUS will go back to the previous version.', 'ok');
            } catch (err) {
              toast(err.message || 'Could not start the rollback.', 'error');
              el.querySelector('#rb-cancel').click();
            }
          });
        }
      });
    });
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
          resultEl.innerHTML = `<div class="notice-bar" style="margin:0">${icon('download', 15)}<span><strong>Version ${esc(r.latestVersion)} is available.</strong> You have v${esc(r.currentVersion)}. <button class="btn btn-primary btn-sm" id="btn-do-update" type="button" style="margin-left:8px">${icon('download', 13)}<span>Update now</span></button></span></div>`;
          resultEl.querySelector('#btn-do-update')?.addEventListener('click', () => showUpdateModal(r));
        } else {
          resultEl.innerHTML = `<span style="color:var(--ok)">${esc(r.message || 'You are up to date.')}</span>`;
        }
      } catch (err) {
        resultEl.innerHTML = `<span style="color:var(--warn)">${esc(err.message || 'Update check failed.')}</span>`;
      }
      btn.disabled = false;
    });

    root.querySelector('#save-settings').addEventListener('click', async () => {
      clearTimeout(settingsTimer);
      settingsTimer = null;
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
    clearTimeout(settingsTimer);
    settingsTimer = null;
    if (dirty) {
      // Flush pending edits when leaving Settings.
      try { persist(false).catch(() => { }); } catch { }
    }
    if (profileTimer) {
      clearTimeout(profileTimer);
      profileTimer = null;
      persistProfile().catch(() => { });
    }
  };
}
