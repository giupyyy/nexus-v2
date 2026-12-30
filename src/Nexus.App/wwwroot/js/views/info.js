import { invoke } from '../bridge.js';
import { icon } from '../icons.js';
import { esc, toast } from '../ui.js';

function validUrl(u) {
  try {
    const parsed = new URL(u);
    return parsed.protocol === 'https:' || parsed.protocol === 'http:';
  } catch { return false; }
}

export async function renderInfo(root, ctx) {
  let profile = await invoke('profile:get');
  profile = JSON.parse(JSON.stringify(profile || {}));
  profile.links = Array.isArray(profile.links) ? profile.links.slice() : [];

  const render = () => {
    const links = [
      ...(profile.discordUrl ? [{ label: 'Discord', url: profile.discordUrl }] : []),
      ...(profile.gitHubUrl ? [{ label: 'GitHub', url: profile.gitHubUrl }] : []),
      ...profile.links
    ];

    root.innerHTML = `
      <div class="stack-16" style="max-width:960px">
        <!-- Live Profile Preview -->
        <section class="hero-card">
          <div class="row-between" style="flex-wrap:wrap;gap:18px">
            <div class="row" style="gap:16px;align-items:center">
              <div class="brand-mark" id="pi-preview-avatar" style="width:54px;height:54px;border-radius:16px;font-size:20px;font-weight:700;font-family:var(--font-display);color:var(--accent)">
                ${esc((profile.displayName || 'N').trim().charAt(0).toUpperCase())}
              </div>
              <div class="stack-8">
                <div id="pi-preview-name" style="font-family:var(--font-display);font-size:22px;font-weight:700">${esc(profile.displayName || 'Your Name')}</div>
                <div id="pi-preview-tagline" class="${profile.tagline ? '' : 'hidden'}" style="color:var(--accent);font-weight:600;font-size:12.5px">${esc(profile.tagline || '')}</div>
                <div id="pi-preview-bio" class="${profile.bio ? '' : 'hidden'}" style="color:var(--text-secondary);font-size:12.5px;max-width:560px">${esc(profile.bio || '')}</div>
              </div>
            </div>
            <span class="badge badge-volt">${icon('user', 12)} LIVE PREVIEW</span>
          </div>
          ${links.length > 0 ? `
            <div class="row-wrap" style="margin-top:16px">
              ${links.map((l) => `
                <a class="btn btn-sm" href="${esc(l.url)}" target="_blank" rel="noopener noreferrer" title="${esc(l.url)}">
                  ${icon('external', 13)}<span>${esc(l.label)}</span>
                </a>
              `).join('')}
            </div>` : ''}
        </section>

        <!-- Editable Profile -->
        <section class="card stack-12">
          <div class="card-header" style="margin-bottom:4px">
            <div>
              <div class="card-title">${icon('edit', 15)}<span>Edit Your Profile</span></div>
              <div class="card-sub">Your name and links only. NEXUS never invents social profiles or filler content.</div>
            </div>
          </div>
          <div class="form-grid-2">
            <div class="field">
              <label class="field-label" for="pi-name">Your Name</label>
              <input class="input" id="pi-name" value="${esc(profile.displayName || '')}" placeholder="e.g. giupyyy" maxlength="48" />
            </div>
            <div class="field">
              <label class="field-label" for="pi-tagline">Tagline / Role (optional)</label>
              <input class="input" id="pi-tagline" value="${esc(profile.tagline || '')}" placeholder="e.g. Competitive Fortnite Player" maxlength="90" />
            </div>
          </div>
          <div class="field">
            <label class="field-label" for="pi-bio">About You (optional)</label>
            <textarea class="textarea" id="pi-bio" placeholder="Write whatever you want shown on your Info page…" maxlength="600">${esc(profile.bio || '')}</textarea>
          </div>
        </section>

        <!-- Links -->
        <section class="card stack-12">
          <div class="card-header" style="margin-bottom:4px">
            <div>
              <div class="card-title">${icon('link', 15)}<span>Discord, GitHub &amp; Other Links</span></div>
              <div class="card-sub">Links open in your default browser. Only https:// and http:// addresses are accepted.</div>
            </div>
            <button class="btn btn-sm" id="pi-add-link" type="button">${icon('plus', 14)}<span>Add Link</span></button>
          </div>
          <div class="form-grid-2">
            <div class="field">
              <label class="field-label" for="pi-discord">Discord Invite</label>
              <input class="input mono" id="pi-discord" value="${esc(profile.discordUrl || '')}" placeholder="https://discord.gg/…" />
            </div>
            <div class="field">
              <label class="field-label" for="pi-github">GitHub Profile</label>
              <input class="input mono" id="pi-github" value="${esc(profile.gitHubUrl || '')}" placeholder="https://github.com/…" />
            </div>
          </div>
          <div class="stack-8">
            ${profile.links.map((l, idx) => `
              <div class="row" style="gap:8px;flex-wrap:wrap">
                <input class="input" data-link-label="${idx}" value="${esc(l.label || '')}" placeholder="Label (e.g. Twitch)" style="flex:0 1 180px" maxlength="40" />
                <input class="input mono" data-link-url="${idx}" value="${esc(l.url || '')}" placeholder="https://…" style="flex:1 1 260px" />
                <button class="icon-btn rm-link" data-i="${idx}" type="button" title="Remove link">${icon('trash', 14)}</button>
              </div>
            `).join('')}
          </div>
          <div class="notice-bar">
            ${icon('shield', 16)}
            <span>Default links: <strong>https://discord.gg/y7Up9gkAuK</strong> and <strong>https://github.com/giupyyy</strong>. Change them to your own whenever you like.</span>
          </div>
        </section>

        <div class="row" style="justify-content:flex-end">
          <button class="btn btn-primary" id="pi-save" type="button">${icon('check', 15)}<span>Save Profile</span></button>
        </div>
      </div>
    `;

    const syncFields = () => {
      profile.displayName = root.querySelector('#pi-name').value;
      profile.tagline = root.querySelector('#pi-tagline').value;
      profile.bio = root.querySelector('#pi-bio').value;
      profile.discordUrl = root.querySelector('#pi-discord').value.trim();
      profile.gitHubUrl = root.querySelector('#pi-github').value.trim();
      profile.links = profile.links.map((l, idx) => ({
        label: root.querySelector(`[data-link-label="${idx}"]`)?.value.trim() || '',
        url: root.querySelector(`[data-link-url="${idx}"]`)?.value.trim() || ''
      }));
    };

    ['#pi-name', '#pi-tagline', '#pi-bio'].forEach((sel) => {
      root.querySelector(sel)?.addEventListener('input', () => {
        const cursor = root.querySelector(sel).selectionStart;
        syncFields();
        root.querySelectorAll('#pi-name, #pi-tagline, #pi-bio').forEach((el) => { el.value = profile[el.id.replace('pi-', '')] || ''; });
        const el = root.querySelector(sel);
        if (el && cursor !== null) { el.focus(); el.setSelectionRange(cursor, cursor); }
        updatePreviewOnly();
      });
    });

    const updatePreviewOnly = () => {
      const avatar = root.querySelector('#pi-preview-avatar');
      if (avatar) avatar.textContent = (profile.displayName || 'N').trim().charAt(0).toUpperCase();
      const name = root.querySelector('#pi-preview-name');
      if (name) name.textContent = profile.displayName || 'Your Name';
      const tag = root.querySelector('#pi-preview-tagline');
      if (tag) { tag.textContent = profile.tagline || ''; tag.classList.toggle('hidden', !profile.tagline); }
      const bio = root.querySelector('#pi-preview-bio');
      if (bio) { bio.textContent = profile.bio || ''; bio.classList.toggle('hidden', !profile.bio); }
    };

    root.querySelector('#pi-add-link').addEventListener('click', () => {
      syncFields();
      profile.links.push({ label: '', url: '' });
      render();
    });
    root.querySelectorAll('.rm-link').forEach((b) => b.addEventListener('click', () => {
      syncFields();
      profile.links.splice(Number(b.dataset.i), 1);
      render();
    }));
    root.querySelectorAll('[data-link-label], [data-link-url]').forEach((el) => {
      el.addEventListener('input', syncFields);
    });

    root.querySelector('#pi-save').addEventListener('click', async () => {
      syncFields();
      for (const url of [profile.discordUrl, profile.gitHubUrl, ...profile.links.map((l) => l.url)]) {
        if (url && !validUrl(url)) {
          toast(`Invalid link "${url}". Use a full https:// or http:// address.`, 'error');
          return;
        }
      }
      try {
        const saved = await invoke('profile:save', profile);
        profile = JSON.parse(JSON.stringify(saved));
        ctx.appState.profile = profile;
        render();
        toast('Profile saved.', 'ok');
      } catch (err) {
        toast(err.message, 'error');
      }
    });
  };

  render();
}
