import { invoke } from '../bridge.js';
import { icon } from '../icons.js';
import { esc, toast, openModal, fmtDateTime } from '../ui.js';

const GAME_NAMES = {
  fortnite: 'Fortnite', valorant: 'Valorant', cs2: 'Counter-Strike 2', lol: 'League of Legends',
  dota2: 'Dota 2', pubg: 'PUBG: Battlegrounds', rocketleague: 'Rocket League'
};
const gameLabel = (id) => GAME_NAMES[id] || (id ? String(id) : '');
const GROUPS = [
  ['sessions', 'Sessions', 'sessions'],
  ['matches', 'Archived matches', 'matches'],
  ['tracked', 'Tracked matches', 'radar'],
  ['clips', 'Clips', 'clips'],
  ['tournaments', 'Tournaments', 'trophy'],
  ['notes', 'Session notes', 'edit']
];

export async function renderSearch(root, ctx, options = {}) {
  let disposed = false;
  let savedViews = [];
  let results = null;
  let lastParams = null;
  let timer = null;

  root.innerHTML = `
    <div class="stack-16 search-page">
      <section class="card search-hero">
        <div class="card-header" style="margin-bottom:4px">
          <div>
            <div class="card-title">${icon('search', 15)}<span>Search everything</span></div>
            <div class="card-sub">Find sessions, archived replays, tracked matches, clips, tournaments and session notes in one place. Type plain words too: game names, wins, losses, clips, favorites and this week are understood.</div>
          </div>
          <button class="btn btn-sm" id="search-save-view" type="button">${icon('check', 14)}<span>Save View</span></button>
        </div>
        <div class="search-bar">
          <input class="input search-input" id="search-input" placeholder="Try: Fortnite wins with clips this week" autocomplete="off" spellcheck="false" />
          <button class="btn btn-primary" id="search-run" type="button">${icon('search', 14)}<span>Search</span></button>
          <button class="btn btn-ghost" id="search-clear" type="button">Clear</button>
        </div>
        <div class="search-examples" id="search-examples">
          <span class="search-hint">Try:</span>
          ${['Fortnite wins with clips this week', 'Valorant losses last week', 'Clips this month', 'Clips linked favorite'].map((q) => `<button class="search-example" type="button" data-query="${esc(q)}">${esc(q)}</button>`).join('')}
        </div>
        <label class="search-clip-text-toggle" for="search-clip-text">
          <input type="checkbox" id="search-clip-text" />
          <span class="search-clip-text-text">
            <strong>Search inside clip text</strong>
            <span>Uses local transcripts and sidecar .srt/.txt files only.</span>
          </span>
        </label>
        <div class="search-saved" id="search-saved-list"></div>
      </section>

      <section class="card search-filters">
        <div class="search-filter-grid">
          <div class="field">
            <label class="field-label" for="search-game">Game</label>
            <select class="select" id="search-game">
              <option value="">Any game</option>
              ${Object.entries(GAME_NAMES).map(([id, name]) => `<option value="${id}">${esc(name)}</option>`).join('')}
            </select>
          </div>
          <div class="field">
            <label class="field-label" for="search-result">Result</label>
            <select class="select" id="search-result">
              <option value="">Any result</option>
              <option value="win">Wins only</option>
              <option value="loss">Losses only</option>
            </select>
          </div>
          <div class="field">
            <label class="field-label" for="search-tag">Tag contains</label>
            <input class="input" id="search-tag" placeholder="e.g. clutch" autocomplete="off" spellcheck="false" />
          </div>
          <div class="field">
            <label class="field-label" for="search-from">From date</label>
            <input class="input" id="search-from" type="date" />
          </div>
          <div class="field">
            <label class="field-label" for="search-to">To date</label>
            <input class="input" id="search-to" type="date" />
          </div>
          <div class="field search-fav-field">
            <label class="search-fav-toggle"><input type="checkbox" id="search-favorite" /><span>Favorites only (tracked matches and clips)</span></label>
          </div>
        </div>
        <div class="field-hint">The boxes above override words in the search text. Plain words like game names, wins, losses, clips, favorite, linked and this week are understood in the search box.</div>
      </section>

      <div id="search-summary" class="search-summary"></div>
      <div id="search-results" class="search-results stack-12"><div class="mini-empty">${icon('search', 16)}<span>Type a word or choose filters to search your library.</span></div></div>
    </div>
  `;

  const el = (sel) => root.querySelector(sel);
  const clipTextSearchOn = () => Boolean(el('#search-clip-text')?.checked);
  const highlightSnippet = (text, query) => {
    const safe = esc(String(text || ''));
    const tokens = String(query || '').trim().split(/\s+/)
      .map((t) => t.replace(/[.*+?^${}()|[\]\\]/g, '\\$&'))
      .filter((t) => t.length >= 2)
      .slice(0, 8);
    if (!tokens.length) return safe;
    try {
      return safe.replace(new RegExp(`(${tokens.join('|')})`, 'gi'), '<mark class="search-mark">$1</mark>');
    } catch {
      return safe;
    }
  };
  const textSourceLabel = (source) => {
    const key = String(source || '').toLowerCase();
    if (key === 'sidecar') return 'Sidecar file';
    if (key === 'whisper') return 'Local transcript';
    if (key === 'transcript' || key === 'manual') return 'Transcript';
    return key ? key : 'Clip text';
  };
  const dateInputValue = (iso) => {
    if (!iso) return '';
    const d = new Date(iso);
    if (Number.isNaN(d.getTime())) return '';
    const pad = (n) => String(n).padStart(2, '0');
    return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`;
  };
  const collect = () => {
    const from = el('#search-from')?.value || '';
    const to = el('#search-to')?.value || '';
    let fromUtc = '';
    let toUtc = '';
    if (from) {
      const d = new Date(`${from}T00:00:00`);
      if (!Number.isNaN(d.getTime())) fromUtc = d.toISOString();
    }
    if (to) {
      const d = new Date(`${to}T23:59:59.999`);
      if (!Number.isNaN(d.getTime())) toUtc = d.toISOString();
    }
    return {
      query: (el('#search-input')?.value || '').trim(),
      game: el('#search-game')?.value || '',
      result: el('#search-result')?.value || '',
      tag: (el('#search-tag')?.value || '').trim(),
      favorite: Boolean(el('#search-favorite')?.checked),
      searchClipText: clipTextSearchOn(),
      fromUtc,
      toUtc
    };
  };
  const applyParams = (p = {}) => {
    if (el('#search-input')) el('#search-input').value = p.query || '';
    if (el('#search-game')) el('#search-game').value = p.game || '';
    if (el('#search-result')) el('#search-result').value = p.result || '';
    if (el('#search-tag')) el('#search-tag').value = p.tag || '';
    if (el('#search-favorite')) el('#search-favorite').checked = Boolean(p.favorite);
    if (el('#search-from')) el('#search-from').value = dateInputValue(p.fromUtc);
    if (el('#search-to')) el('#search-to').value = dateInputValue(p.toUtc);
    if (el('#search-clip-text') && typeof p.searchClipText === 'boolean') el('#search-clip-text').checked = p.searchClipText;
  };

  const openResult = (kind, item) => {
    if (!item) return;
    if (kind === 'sessions') ctx.navigate('sessions', { selectedId: item.id });
    else if (kind === 'matches') ctx.navigate('matches', { search: String(item.title || '').split(' · ')[0] });
    else if (kind === 'tracked') ctx.navigate('tracker', { pane: 'stats', matchId: item.id, game: item.game || 'all' });
    else if (kind === 'clips' || kind === 'clipText') ctx.navigate('clips', { search: item.fileName || item.title });
    else if (kind === 'tournaments') ctx.navigate('tournaments', { selectedId: item.id });
    else if (kind === 'notes') ctx.navigate('sessions', { selectedId: item.sessionId });
  };

  const renderResults = () => {
    const holder = el('#search-results');
    const summary = el('#search-summary');
    if (!holder || !results) return;
    const counts = results.counts || {};
    const textMatches = Array.isArray(results.clipTextMatches) ? results.clipTextMatches : [];
    const textCount = Math.max(Number(counts.clipText) || 0, textMatches.length);
    const groupCountSum = GROUPS.reduce((sum, [key]) => sum + (Number(counts[key]) || 0), 0);
    const total = Math.max(Number(counts.total) || 0, groupCountSum + textCount);
    const showTextSection = clipTextSearchOn() || textMatches.length > 0;
    if (!total && !showTextSection) {
      summary.innerHTML = '';
      holder.innerHTML = `<div class="card mini-empty">${icon('search', 16)}<span>No matching records. Try a shorter word or clear a filter.</span></div>`;
      return;
    }
    const chips = GROUPS.filter(([key]) => (counts[key] || 0) > 0)
      .map(([key, label]) => `<span class="stat-chip">${esc(label)} <strong>${counts[key]}</strong></span>`).join('')
      + (textCount > 0 ? `<span class="stat-chip">Inside clip text <strong>${textCount}</strong></span>` : '');
    const interpreted = (Array.isArray(results.interpreted) ? results.interpreted : [])
      .map((x) => `<span class="search-interpreted-chip">${esc(x)}</span>`).join('');
    summary.innerHTML = `<div class="row-between" style="flex-wrap:wrap;gap:8px"><div class="row-wrap">${interpreted ? `<span class="search-hint">Searched as</span>${interpreted}` : ''}${chips}</div><span class="search-total">${total} result${total === 1 ? '' : 's'}</span></div>`;
    const groupsHtml = GROUPS.map(([key, label, iconName]) => {
      const items = Array.isArray(results[key]) ? results[key] : [];
      const count = counts[key] || 0;
      if (count === 0) return '';
      const list = items.length
        ? `<div class="search-result-list">${items.map((it, idx) => `
            <button class="search-result" type="button" data-kind="${key}" data-idx="${idx}">
              <div class="search-result-main">
                <div class="search-result-title">${esc(it.title || 'Untitled')}${it.favorite ? ` <span class="badge badge-volt">${icon('star', 10)} FAVORITE</span>` : ''}${it.result ? ` <span class="badge">${esc(it.result)}</span>` : ''}</div>
                <div class="search-result-sub">${esc(it.subtitle || '')}</div>
                <div class="search-result-meta">${it.dateUtc ? `${esc(fmtDateTime(it.dateUtc))}` : ''}${it.tags ? ` · ${esc(it.tags)}` : ''}${it.snippet ? ` · ${esc(it.snippet)}` : ''}</div>
              </div>
              <span class="search-result-go">${icon('arrowRight', 14)}</span>
            </button>`).join('')}</div>`
        : `<div class="search-group-empty">No matches.</div>`;
      const more = count > items.length ? `<div class="search-group-more">Showing ${items.length} of ${count}. Add a filter or word to narrow the list.</div>` : '';
      return `
        <section class="card search-group" data-group="${key}">
          <div class="card-header" style="margin-bottom:2px">
            <div class="card-title">${icon(iconName, 15)}<span>${esc(label)}</span></div>
            <span class="badge">${count}</span>
          </div>
          ${list}${more}
        </section>`;
    }).join('');
    let textHtml = '';
    if (showTextSection) {
      const query = (el('#search-input')?.value || '').trim();
      const rows = textMatches.length
        ? `<div class="search-result-list">${textMatches.map((m, idx) => `
            <button class="search-result search-text-result" type="button" data-text-idx="${idx}">
              <div class="search-result-main">
                <div class="search-result-title">${esc(m.fileName || 'Clip')} <span class="badge search-source-badge">${esc(textSourceLabel(m.source))}</span></div>
                <div class="search-result-sub">${esc(m.folderGroup || 'Clips')}</div>
                <div class="search-result-meta search-text-snippet">${highlightSnippet(m.snippet || '', query) || 'Clip text match'}</div>
              </div>
              <span class="search-result-go">${icon('arrowRight', 14)}</span>
            </button>`).join('')}</div>`
        : `<div class="search-group-empty search-text-empty">No words found in clip text. Add a transcript in a clip’s Manage window, or place a matching .srt/.txt file next to the clip.</div>`;
      textHtml = `
        <section class="card search-group search-text-group" data-group="clipText">
          <div class="card-header" style="margin-bottom:2px">
            <div class="card-title">${icon('search', 15)}<span>Inside clip text</span></div>
            <span class="badge">${textMatches.length}</span>
          </div>
          ${rows}
          ${textMatches.length ? `<div class="search-group-more">Clip text is indexed locally. Open a clip’s Manage window to edit its transcript.</div>` : ''}
        </section>`;
    }
    const noMatchHtml = total === 0 && textMatches.length === 0
      ? `<div class="card mini-empty">${icon('search', 16)}<span>No matching records. Try a shorter word or clear a filter.</span></div>`
      : '';
    holder.innerHTML = `${noMatchHtml}${groupsHtml}${textHtml}`;
    holder.querySelectorAll('.search-result[data-kind]').forEach((btn) => {
      btn.addEventListener('click', () => {
        const kind = btn.dataset.kind;
        const item = (results[kind] || [])[Number(btn.dataset.idx)];
        openResult(kind, item);
      });
    });
    holder.querySelectorAll('.search-text-result').forEach((btn) => {
      btn.addEventListener('click', () => {
        const item = textMatches[Number(btn.dataset.textIdx)];
        openResult('clipText', item);
      });
    });
  };

  const run = async () => {
    const params = collect();
    lastParams = params;
    const summary = el('#search-summary');
    if (summary) summary.innerHTML = '<span class="search-hint">Searching…</span>';
    try {
      const res = await invoke('search:query', params);
      if (disposed) return;
      results = res;
      renderResults();
    } catch (err) {
      if (disposed) return;
      toast(err.message || 'Search failed.', 'error');
      if (summary) summary.innerHTML = '';
    }
  };
  const schedule = () => {
    clearTimeout(timer);
    timer = setTimeout(() => { timer = null; if (!disposed) run(); }, 220);
  };

  const paintSavedViews = () => {
    const holder = el('#search-saved-list');
    if (!holder) return;
    if (!savedViews.length) {
      holder.innerHTML = '<span class="search-hint">No saved views yet. Set filters and press Save View to keep them.</span>';
      return;
    }
    holder.innerHTML = `<span class="search-hint">Saved views:</span>${savedViews.map((v) => `
      <span class="search-view-chip">
        <button class="search-saved-apply" type="button" data-view-apply="${esc(v.id)}" title="Apply this saved view">${esc(v.name)}</button>
        <button class="search-saved-del" type="button" data-view-del="${esc(v.id)}" title="Delete saved view" aria-label="Delete saved view">×</button>
      </span>`).join('')}`;
    holder.querySelectorAll('[data-view-apply]').forEach((btn) => {
      btn.addEventListener('click', () => {
        const view = savedViews.find((v) => v.id === btn.dataset.viewApply);
        if (!view) return;
        try {
          const p = JSON.parse(view.queryJson || '{}');
          applyParams(p);
          run();
        } catch {
          toast('Could not read this saved view.', 'warn');
        }
      });
    });
    holder.querySelectorAll('[data-view-del]').forEach((btn) => {
      btn.addEventListener('click', async () => {
        btn.disabled = true;
        try {
          const res = await invoke('search:deleteView', { id: btn.dataset.viewDel });
          savedViews = Array.isArray(res?.views) ? res.views : savedViews.filter((v) => v.id !== btn.dataset.viewDel);
          paintSavedViews();
          toast('Saved view deleted.', 'ok');
        } catch (err) {
          toast(err.message || 'Could not delete the saved view.', 'error');
          btn.disabled = false;
        }
      });
    });
  };

  const loadSavedViews = async () => {
    try {
      const res = await invoke('search:savedViews');
      savedViews = Array.isArray(res) ? res : [];
    } catch {
      savedViews = [];
    }
    if (!disposed) paintSavedViews();
  };

  const loadClipTextSetting = async () => {
    try {
      const cfg = await invoke('settings:get');
      const cb = el('#search-clip-text');
      if (!disposed && cb) cb.checked = Boolean(cfg?.settings?.clipTextSearchEnabled);
    } catch { }
  };

  const persistClipTextSetting = async (enabled) => {
    try {
      const cfg = await invoke('settings:get');
      if (!cfg?.settings) throw new Error('Settings are unavailable.');
      await invoke('settings:save', { ...cfg.settings, clipTextSearchEnabled: enabled });
    } catch {
      if (!disposed) toast('Search inside clip text is on for this search, but the setting could not be saved.', 'warn');
    }
  };

  const openSaveViewModal = () => {
    openModal({
      title: 'Save Search View',
      bodyHtml: `
        <div class="field">
          <label class="field-label" for="sv-name">View name</label>
          <input class="input" id="sv-name" maxlength="60" placeholder="e.g. Valorant clutch clips" autocomplete="off" spellcheck="false" />
        </div>
        <div class="field-hint">The current word and filters are saved on this PC. Press the view name later to apply them.</div>`,
      footerHtml: `<button class="btn btn-ghost" id="sv-cancel" type="button">Cancel</button><button class="btn btn-primary" id="sv-save" type="button">${icon('check', 14)}<span>Save View</span></button>`,
      onMount: (modal, close) => {
        const nameInput = modal.querySelector('#sv-name');
        modal.querySelector('#sv-cancel').addEventListener('click', close);
        modal.querySelector('#sv-save').addEventListener('click', async () => {
          const btn = modal.querySelector('#sv-save');
          if (btn.disabled) return;
          const name = (nameInput.value || '').trim();
          if (!name) { toast('Type a name for this view.', 'warn'); nameInput.focus(); return; }
          btn.disabled = true;
          try {
            const res = await invoke('search:saveView', { name, query: collect() });
            savedViews = Array.isArray(res?.views) ? res.views : savedViews;
            paintSavedViews();
            close();
            toast(`Saved view "${name}".`, 'ok');
          } catch (err) {
            toast(err.message || 'Could not save the view.', 'error');
            btn.disabled = false;
          }
        });
        setTimeout(() => nameInput.focus(), 40);
      }
    });
  };

  el('#search-run')?.addEventListener('click', run);
  el('#search-clear')?.addEventListener('click', () => {
    applyParams({});
    run();
  });
  el('#search-input')?.addEventListener('input', schedule);
  el('#search-input')?.addEventListener('keydown', (e) => {
    if (e.key === 'Enter') { e.preventDefault(); clearTimeout(timer); run(); }
  });
  ['#search-game', '#search-result', '#search-tag', '#search-favorite', '#search-from', '#search-to'].forEach((sel) => {
    const node = el(sel);
    if (!node) return;
    node.addEventListener('change', () => { clearTimeout(timer); run(); });
    if (sel === '#search-tag') node.addEventListener('input', schedule);
  });
  el('#search-clip-text')?.addEventListener('change', () => {
    const enabled = clipTextSearchOn();
    clearTimeout(timer);
    run();
    persistClipTextSetting(enabled);
  });
  el('#search-save-view')?.addEventListener('click', openSaveViewModal);
  root.querySelectorAll('.search-example').forEach((btn) => {
    btn.addEventListener('click', () => {
      const q = btn.dataset.query || '';
      // Examples start from a clean filter set so old UI filters do not hide their results.
      applyParams({ query: q });
      clearTimeout(timer);
      run();
    });
  });

  if (options?.query || options?.game || options?.result || options?.tag || options?.favorite) {
    applyParams(options);
  }
  await Promise.all([loadSavedViews(), loadClipTextSetting()]);
  if (disposed) return;
  run();

  return () => {
    disposed = true;
    clearTimeout(timer);
  };
}
