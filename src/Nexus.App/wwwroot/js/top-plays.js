import { invoke } from './bridge.js';
import { icon } from './icons.js';
import { esc, fmtBytes, fmtDateTime, openModal, toast } from './ui.js';

function truncate(ctx, text, maxWidth) {
  let value = String(text || '');
  if (ctx.measureText(value).width <= maxWidth) return value;
  while (value.length > 1 && ctx.measureText(value + '…').width > maxWidth) value = value.slice(0, -1);
  return value + '…';
}

function roundRect(ctx, x, y, w, h, r) {
  ctx.beginPath();
  ctx.moveTo(x + r, y);
  ctx.lineTo(x + w - r, y);
  ctx.quadraticCurveTo(x + w, y, x + w, y + r);
  ctx.lineTo(x + w, y + h - r);
  ctx.quadraticCurveTo(x + w, y + h, x + w - r, y + h);
  ctx.lineTo(x + r, y + h);
  ctx.quadraticCurveTo(x, y + h, x, y + h - r);
  ctx.lineTo(x, y + r);
  ctx.quadraticCurveTo(x, y, x + r, y);
  ctx.closePath();
}

function renderShareCard(result) {
  const plays = (result.plays || []).slice(0, 5);
  const W = 1000;
  const rowH = 62;
  const H = Math.max(380, 230 + plays.length * rowH + 60);
  const canvas = document.createElement('canvas');
  canvas.width = W;
  canvas.height = H;
  const ctx = canvas.getContext('2d');
  const accent = (getComputedStyle(document.documentElement).getPropertyValue('--accent').trim() || '#C8F135');
  const bg = ctx.createLinearGradient(0, 0, W, H);
  bg.addColorStop(0, '#0A0D12');
  bg.addColorStop(1, '#07090D');
  ctx.fillStyle = bg;
  ctx.fillRect(0, 0, W, H);
  const glow = ctx.createRadialGradient(W * 0.85, 0, 10, W * 0.85, 0, 520);
  glow.addColorStop(0, accent + '38');
  glow.addColorStop(1, accent + '00');
  ctx.fillStyle = glow;
  ctx.fillRect(0, 0, W, 520);
  ctx.strokeStyle = 'rgba(255,255,255,0.10)';
  ctx.lineWidth = 2;
  roundRect(ctx, 20, 20, W - 40, H - 40, 28);
  ctx.stroke();

  ctx.fillStyle = accent;
  ctx.font = '700 18px Segoe UI, sans-serif';
  ctx.fillText('NEXUS  ·  TOP PLAYS', 56, 78);
  ctx.fillStyle = '#F6F8FB';
  ctx.font = '700 40px Segoe UI, sans-serif';
  const title = truncate(ctx, result.title || 'Top Plays', W - 112);
  ctx.fillText(title, 56, 132);
  ctx.fillStyle = 'rgba(200,212,228,0.72)';
  ctx.font = '600 18px Segoe UI, sans-serif';
  const scopeLabel = result.scope === 'tournament' ? 'Tournament' : 'Session';
  ctx.fillText(`${scopeLabel} · ${result.totalLinked ?? plays.length} linked clip${(result.totalLinked ?? plays.length) === 1 ? '' : 's'}`, 56, 166);

  let y = 204;
  if (plays.length === 0) {
    ctx.fillStyle = 'rgba(200,212,228,0.65)';
    ctx.font = '500 20px Segoe UI, sans-serif';
    ctx.fillText('No linked clips yet.', 56, y + 24);
  } else {
    plays.forEach((p, i) => {
      roundRect(ctx, 50, y, W - 100, 52, 14);
      ctx.fillStyle = i % 2 ? 'rgba(255,255,255,0.035)' : 'rgba(255,255,255,0.06)';
      ctx.fill();
      ctx.fillStyle = accent;
      ctx.font = '700 24px Segoe UI, sans-serif';
      ctx.fillText(`#${i + 1}`, 68, y + 34);
      ctx.fillStyle = '#EEF3F9';
      ctx.font = '600 21px Segoe UI, sans-serif';
      ctx.fillText(truncate(ctx, p.fileName, 500), 126, y + 33);
      ctx.fillStyle = 'rgba(200,212,228,0.72)';
      ctx.font = '500 16px Segoe UI, sans-serif';
      ctx.textAlign = 'right';
      const reason = (p.reasons || []).slice(0, 2).join(' · ') || (p.matchLabel || '');
      ctx.fillText(truncate(ctx, reason, 300), W - 68, y + 33);
      ctx.textAlign = 'left';
      y += rowH;
    });
  }
  ctx.fillStyle = 'rgba(200,212,228,0.45)';
  ctx.font = '600 15px Segoe UI, sans-serif';
  ctx.fillText(`Made with NEXUS  ·  ${new Date().toLocaleDateString()}`, 56, H - 44);
  return canvas;
}

export async function openTopPlaysModal({ playClip } = {}) {
  let scopes = { sessions: [], tournaments: [] };
  try {
    scopes = await invoke('topPlays:scopes');
  } catch (err) {
    toast(err.message || 'Could not load sessions and tournaments.', 'error');
    return;
  }
  let result = null;
  let selectedType = 'session';

  openModal({
    title: 'Top Plays',
    size: 'wide',
    bodyHtml: `
      <div class="stack-12" id="tp-modal">
        <div class="notice-bar">
          ${icon('star', 16)}
          <span>Top Plays ranks clips linked to matches in one session or tournament. Favorite clips and winning matches rank higher. Play clips here or share the list as a card.</span>
        </div>
        <div class="row-wrap" style="gap:8px">
          <select class="select" id="tp-scope-type" style="width:160px">
            <option value="session">Session</option>
            <option value="tournament">Tournament</option>
          </select>
          <select class="select" id="tp-scope-id" style="flex:1;min-width:240px"></select>
          <button class="btn btn-sm btn-primary" id="tp-load" type="button">${icon('refresh', 13)}<span>Show Top Plays</span></button>
        </div>
        <div class="card-sub" id="tp-summary"></div>
        <div class="stack-8" id="tp-list"></div>
      </div>
    `,
    footerHtml: `
      <button class="btn btn-ghost" id="tp-close" type="button">Close</button>
      <button class="btn btn-primary" id="tp-share" type="button" disabled>${icon('share', 14)}<span>Share Card</span></button>
    `,
    onMount: (el, close) => {
      const typeSel = el.querySelector('#tp-scope-type');
      const idSel = el.querySelector('#tp-scope-id');
      const list = el.querySelector('#tp-list');
      const summary = el.querySelector('#tp-summary');
      const shareBtn = el.querySelector('#tp-share');

      const fillScopes = () => {
        const items = selectedType === 'tournament' ? (scopes.tournaments || []) : (scopes.sessions || []);
        const withClips = items.filter((s) => (s.clipCount || 0) > 0);
        const choices = withClips.length ? withClips : items;
        idSel.innerHTML = choices.length === 0
          ? `<option value="">Nothing to choose</option>`
          : choices.map((s) => `<option value="${esc(s.id)}">${esc(s.name)} (${s.clipCount || 0} clip${(s.clipCount || 0) === 1 ? '' : 's'})</option>`).join('');
        result = null;
        list.innerHTML = `<div class="mini-empty">${icon('info', 15)}<span>Choose a ${selectedType} and press Show Top Plays.</span></div>`;
        summary.textContent = '';
        shareBtn.disabled = true;
      };

      const paint = () => {
        if (!result) return;
        const plays = result.plays || [];
        shareBtn.disabled = plays.length === 0;
        summary.textContent = `${result.title || ''} · ${result.totalLinked || 0} linked clip${(result.totalLinked || 0) === 1 ? '' : 's'} · showing ${plays.length}`;
        if (plays.length === 0) {
          list.innerHTML = `<div class="mini-empty">${icon('link', 15)}<span>No clips are linked to matches in this ${result.scope} yet. Link clips on the Clips page, then run Top Plays again.</span></div>`;
          return;
        }
        list.innerHTML = plays.map((p, i) => `
          <div class="inline-list-row tp-row" data-clip-id="${esc(p.clipId)}">
            <div style="min-width:0;flex:1">
              <div class="data-row-title" style="font-size:12.5px">#${i + 1} ${esc(p.fileName)} <span class="badge badge-cyan">${esc((p.reasons || []).slice(0, 2).join(' · ') || 'Linked clip')}</span></div>
              <div class="data-row-sub">${esc(p.matchLabel || 'Linked match')}${p.eliminations !== null && p.eliminations !== undefined ? ` · ${p.eliminations} elims` : ''}${p.placement ? ` · #${p.placement}` : ''} · ${fmtBytes(p.fileSizeBytes || 0)}</div>
            </div>
            <div class="row-wrap" style="gap:6px">
              <button class="btn btn-sm btn-primary tp-play" data-idx="${i}" type="button">${icon('play', 13)}<span>Play</span></button>
              <button class="btn btn-sm btn-ghost tp-copy-path" data-path="${esc(p.filePath || '')}" type="button" title="Copy clip path">${icon('copy', 13)}</button>
            </div>
          </div>
        `).join('');
        list.querySelectorAll('.tp-play').forEach((btn) => {
          btn.addEventListener('click', () => {
            const p = plays[Number(btn.dataset.idx)];
            if (!p) return;
            const clip = {
              id: p.clipId,
              fileName: p.fileName,
              filePath: p.filePath,
              folderGroup: p.folderGroup,
              mediaUrl: p.mediaUrl,
              fileSizeBytes: p.fileSizeBytes,
              modifiedAtUtc: p.modifiedAtUtc,
              createdAtUtc: p.modifiedAtUtc,
              matchId: p.matchId,
              matchLabel: p.matchLabel,
              isFavorite: p.isFavorite,
              tags: p.tags,
              notes: p.notes
            };
            if (typeof playClip === 'function') playClip(clip);
            else toast('Clip player is not available here.', 'warn');
          });
        });
        list.querySelectorAll('.tp-copy-path').forEach((btn) => {
          btn.addEventListener('click', async () => {
            try {
              await invoke('clipboard:copy', { text: btn.dataset.path || '' });
              toast('Clip path copied to clipboard.', 'ok');
            } catch (err) { toast(err.message || 'Could not copy the path.', 'error'); }
          });
        });
      };

      const loadPlays = async () => {
        const id = idSel.value;
        if (!id) { toast(`Choose a ${selectedType} first.`, 'warn'); return; }
        const btn = el.querySelector('#tp-load');
        if (btn.disabled) return;
        btn.disabled = true;
        try {
          result = await invoke('topPlays:get', { scope: selectedType, id });
          paint();
        } catch (err) {
          toast(err.message || 'Could not load Top Plays.', 'error');
        }
        btn.disabled = false;
      };

      typeSel.addEventListener('change', () => {
        selectedType = typeSel.value === 'tournament' ? 'tournament' : 'session';
        fillScopes();
      });
      el.querySelector('#tp-load').addEventListener('click', loadPlays);
      el.querySelector('#tp-close').addEventListener('click', close);
      shareBtn.addEventListener('click', () => {
        if (!result || !(result.plays || []).length) return;
        const canvas = renderShareCard(result);
        const png = canvas.toDataURL('image/png');
        openModal({
          title: 'Top Plays Share Card',
          size: 'xwide',
          bodyHtml: `<div class="stack-12"><div class="card-sub">Preview · ${canvas.width}×${canvas.height} PNG</div><div style="overflow:auto;text-align:center"><canvas id="tp-share-preview"></canvas></div></div>`,
          footerHtml: `<button class="btn btn-ghost" id="tp-share-close" type="button">Close</button><button class="btn" id="tp-share-copy" type="button">${icon('copy', 14)}<span>Copy PNG</span></button><button class="btn btn-primary" id="tp-share-save" type="button">${icon('download', 14)}<span>Save PNG</span></button>`,
          onMount: (el2, close2) => {
            const preview = el2.querySelector('#tp-share-preview');
            preview.width = canvas.width;
            preview.height = canvas.height;
            preview.style.maxWidth = '100%';
            preview.style.height = 'auto';
            preview.getContext('2d').drawImage(canvas, 0, 0);
            el2.querySelector('#tp-share-close').addEventListener('click', close2);
            el2.querySelector('#tp-share-copy').addEventListener('click', async () => {
              try {
                const r = await invoke('clipboard:copyPng', { data: png });
                toast(r?.ok ? 'Top Plays card copied to clipboard.' : (r?.message || 'Could not copy the image.'), r?.ok ? 'ok' : 'error');
              } catch (err) { toast(err.message || 'Could not copy the image.', 'error'); }
            });
            el2.querySelector('#tp-share-save').addEventListener('click', async () => {
              try {
                const slug = String(result.title || 'top-plays').toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-+|-+$/g, '').slice(0, 32) || 'top-plays';
                const r = await invoke('dialog:savePng', { data: png, defaultName: `NEXUS-top-plays-${slug}.png` });
                if (r?.ok) toast(`PNG saved to ${r.path}`, 'ok');
              } catch (err) { toast(err.message || 'Could not save the image.', 'error'); }
            });
          }
        });
      });

      fillScopes();
    }
  });
}
