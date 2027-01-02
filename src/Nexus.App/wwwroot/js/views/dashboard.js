import { invoke, on } from '../bridge.js';
import { icon } from '../icons.js';
import { drawSparkline } from '../charts.js';
import { esc, fmtBytes, fmtKbps, fmtElapsed, fmtRelative, fmtDuration, fmtDateTime, emptyState, toast } from '../ui.js';
import { hydrateClipThumbs } from '../clip-thumbs.js';
import { openSmartRecapModal } from '../clip-studio.js';

const WIDGET_LABELS = {
  hero: 'Overview',
  games: 'Your Games',
  career: 'Career',
  recentMatches: 'Recent Matches',
  telemetry: 'System Monitor',
  trackingStatus: 'Tracking Status',
  tournaments: 'Tournament Snapshot',
  insights: 'Match Insights',
  recentSessions: 'Sessions',
  recentClips: 'Recent Clips'
};

const GAME_ORDER = ['valorant', 'cs2', 'lol', 'dota2', 'pubg', 'rocketleague', 'fortnite'];
const GAME_META = {
  fortnite: { name: 'Fortnite', short: 'FN', icon: 'target', accent: '#C8F135' },
  valorant: { name: 'Valorant', short: 'VAL', icon: 'flame', accent: '#FF4655' },
  cs2: { name: 'Counter-Strike 2', short: 'CS2', icon: 'zap', accent: '#F59E0B' },
  lol: { name: 'League of Legends', short: 'LOL', icon: 'star', accent: '#818CF8' },
  dota2: { name: 'Dota 2', short: 'DOTA', icon: 'shield', accent: '#EF4444' },
  pubg: { name: 'PUBG: Battlegrounds', short: 'PUBG', icon: 'radar', accent: '#FACC15' },
  rocketleague: { name: 'Rocket League', short: 'RL', icon: 'trendUp', accent: '#38BDF8' },
  general: { name: 'Any game', short: 'ANY', icon: 'sessions', accent: '#94A3B8' }
};
const gameMeta = (id) => GAME_META[id] || { name: id ? String(id) : 'Game', short: String(id || '?').slice(0, 4).toUpperCase(), icon: 'target', accent: '#94A3B8' };
const hasNum = (v) => v !== null && v !== undefined && v !== '' && Number.isFinite(Number(v));
const nOrNa = (v) => (hasNum(v) ? String(v) : 'N/A');
const kdOf = (m) => (hasNum(m.kills) && hasNum(m.deaths) ? (Number(m.deaths) === 0 ? Number(m.kills) : Number(m.kills) / Number(m.deaths)) : null);
const resultOf = (m) => (m.win === true ? 'Win' : m.win === false ? 'Loss' : hasNum(m.placement) ? `#${m.placement}` : 'N/A');
const resultTone = (m) => (m.win === true ? 'win' : m.win === false ? 'loss' : '');
const detailOf = (m) => [m.map, m.agent, m.mode].filter(Boolean).join(' · ') || gameMeta(m.game).name;
const fmtAvg = (v, digits = 1) => (hasNum(v) ? Number(v).toFixed(digits) : 'N/A');
const MONTHS_SHORT = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'];
const shortDay = (ymd) => {
  const parts = String(ymd || '').split('-');
  if (parts.length !== 3) return String(ymd || '');
  const month = MONTHS_SHORT[Number(parts[1]) - 1] || parts[1];
  return `${month} ${Number(parts[2])}`;
};
const fmtPlayTime = (seconds) => {
  const s = Math.max(0, Number(seconds) || 0);
  if (s <= 0) return '0m';
  return s >= 3600 ? fmtDuration(s) : `${Math.floor(s / 60)}m`;
};

function computeInsights(matches) {
  const withStats = matches.filter((m) => m.placement !== null && m.placement !== undefined);
  const recent = withStats.slice(0, 10);
  const placeAvg = (list) => (list.length ? list.reduce((a, m) => a + m.placement, 0) / list.length : null);
  const elimAvg = (list) => {
    const e = list.filter((m) => m.eliminations !== null && m.eliminations !== undefined);
    return e.length ? e.reduce((a, m) => a + m.eliminations, 0) / e.length : null;
  };
  const wins = recent.filter((m) => m.placement === 1).length;

  const last5 = recent.slice(0, 5);
  const prev5 = recent.slice(5, 10);
  const lastE = elimAvg(last5);
  const prevE = elimAvg(prev5);
  const trend = (lastE !== null && prevE !== null) ? lastE - prevE : null;

  const spots = new Map();
  for (const m of matches) {
    const spot = (m.dropSpot || '').trim();
    if (!spot) continue;
    if (!spots.has(spot.toLowerCase())) spots.set(spot.toLowerCase(), { name: spot, games: 0, placeSum: 0, placeN: 0, elims: 0, elimN: 0 });
    const g = spots.get(spot.toLowerCase());
    g.games += 1;
    if (m.placement !== null && m.placement !== undefined) { g.placeSum += m.placement; g.placeN += 1; }
    if (m.eliminations !== null && m.eliminations !== undefined) { g.elims += m.eliminations; g.elimN += 1; }
  }
  const dropSpots = [...spots.values()]
    .filter((g) => g.placeN > 0)
    .map((g) => ({ name: g.name, games: g.games, avgPlace: g.placeSum / g.placeN, avgElims: g.elimN ? g.elims / g.elimN : null }))
    .sort((a, b) => a.avgPlace - b.avgPlace || b.games - a.games)
    .slice(0, 4);

  return {
    sampleSize: recent.length,
    avgPlace: placeAvg(recent),
    avgElims: elimAvg(recent),
    winRate: recent.length ? (wins / recent.length) * 100 : null,
    trend,
    dropSpots
  };
}

let recentFavOnly = false;

export async function renderDashboard(root, ctx) {
  const [dash, tournaments, settingsBundle, cust, matches, profileRes, statsRes, careerRes, allClipsRes] = await Promise.all([
    invoke('dashboard:get'),
    invoke('tournaments:list'),
    invoke('settings:get'),
    invoke('customization:get'),
    invoke('matches:list').catch(() => []),
    invoke('profile:get').catch(() => null),
    invoke('tracking:stats', {}).catch(() => null),
    invoke('stats:career').catch(() => null),
    invoke('clips:list').catch(() => [])
  ]);

  const s = settingsBundle.settings;
  const active = dash.activeSession;
  const overview = dash.tracking || { games: [] };
  const stats = statsRes || {};
  const allStats = stats.all || { matches: 0 };
  const byGame = stats.byGame || {};
  const trackedRecent = Array.isArray(stats.recent) ? stats.recent : [];
  const visibleRecent = recentFavOnly ? trackedRecent.filter((m) => m.isFavorite) : trackedRecent;
  const displayName = String(profileRes?.displayName || '').trim();
  const hour = new Date().getHours();
  const greeting = hour < 5 ? 'Still up' : hour < 12 ? 'Good morning' : hour < 18 ? 'Good afternoon' : 'Good evening';
  const allMatches = Array.isArray(matches) ? matches : [];
  const insights = computeInsights(allMatches);
  const allClips = Array.isArray(allClipsRes) ? allClipsRes : [];
  const clipWhen = (c) => Date.parse(c.recordedAtUtc || c.modifiedAtUtc || c.createdAtUtc || '') || 0;
  const weekStart = Date.now() - 7 * 24 * 60 * 60 * 1000;
  const weekClips = allClips.filter((c) => clipWhen(c) >= weekStart);
  const weekLinked = weekClips.filter((c) => c.matchId || c.trackedMatchId || c.sessionId).length;
  const weekFavorites = weekClips.filter((c) => c.isFavorite).length;
  const weekFolders = new Set(weekClips.map((c) => String(c.folderGroup || '').trim() || 'Ungrouped')).size;
  const weekTopClip = weekClips.slice().sort((a, b) =>
    (Number(Boolean(b.isFavorite)) - Number(Boolean(a.isFavorite))) ||
    (Number(Boolean(b.matchId || b.trackedMatchId || b.sessionId)) - Number(Boolean(a.matchId || a.trackedMatchId || a.sessionId))) ||
    (clipWhen(b) - clipWhen(a)))[0] || null;

  const weeklyDigestHtml = () => `
    <div class="dash-digest-head">
      <div>
        <div class="card-title">${icon('clips', 15)}<span>This week in clips</span></div>
        <div class="card-sub">Clips from the last 7 days, ranked by favorites and linked matches.</div>
      </div>
      <div class="row-wrap dash-digest-actions" style="gap:6px">
        <button class="btn btn-sm" id="dash-digest-recap" type="button" title="Build a recap video from this week's clips">${icon('clips', 13)}<span>Build Recap</span></button>
        <button class="btn btn-sm btn-ghost" id="dash-digest-open" type="button">Open Clips ${icon('arrowRight', 12)}</button>
      </div>
    </div>
    <div class="dash-digest-grid">
      <div class="dash-digest-stats">
        <div class="dash-digest-stat"><strong>${weekClips.length}</strong><span>clip${weekClips.length === 1 ? '' : 's'} this week</span></div>
        <div class="dash-digest-stat"><strong>${weekLinked}</strong><span>linked</span></div>
        <div class="dash-digest-stat"><strong>${weekFavorites}</strong><span>favorite${weekFavorites === 1 ? '' : 's'}</span></div>
        <div class="dash-digest-stat"><strong>${weekFolders}</strong><span>folder${weekFolders === 1 ? '' : 's'}</span></div>
      </div>
      ${weekTopClip ? `
        <button class="dash-digest-top" id="dash-digest-play" type="button" data-id="${esc(weekTopClip.id)}" title="Play clip">
          <div class="clip-thumb dash-digest-thumb" data-clip-id="${esc(weekTopClip.id)}"></div>
          <div class="dash-digest-top-info">
            <span class="badge badge-volt">${icon('star', 10)} Top clip</span>
            <div class="dash-digest-top-name">${esc(weekTopClip.fileName)}</div>
            <div class="dash-digest-top-meta">${esc(String(weekTopClip.folderGroup || 'Ungrouped'))} · ${esc(fmtDateTime(weekTopClip.recordedAtUtc || weekTopClip.modifiedAtUtc || weekTopClip.createdAtUtc || ''))}</div>
          </div>
          <span class="dash-digest-play-icon">${icon('play', 16)}</span>
        </button>` : `
        <div class="mini-empty dash-digest-empty">${icon('clips', 16)}<span>No clips this week yet. Open Clips to browse your folders.</span></div>`}
    </div>`;

  const gamesList = (overview.games || []).slice().sort((a, b) => GAME_ORDER.indexOf(a.game) - GAME_ORDER.indexOf(b.game));
  const armed = gamesList.filter((g) => g.enabled && g.configured);
  const activeTracked = overview.activeGame ? gamesList.find((g) => g.game === overview.activeGame) : null;
  const activeTrackedName = overview.activeGame ? (activeTracked?.name || overview.activeGameName || gameMeta(overview.activeGame).name) : '';
  const gamesWithData = GAME_ORDER
    .map((id) => ({ id, meta: gameMeta(id), s: byGame[id] }))
    .filter((x) => x.s && x.s.matches > 0);

  const autoAll = overview.trackAllGamesWhenEnabled === true;
  const openSessionName = overview.openSessionName || active?.name || '';
  const waitingName = overview.waitingGame ? (overview.waitingGameName || gameMeta(overview.waitingGame).name) : '';
  const heroText = overview.activeGame
    ? `Recording ${activeTrackedName}. The match is saved here when the game ends.`
    : waitingName
      ? `${waitingName} is running. Start a session to record it, or turn on "Track all games when Auto Tracking is enabled" in Settings.`
      : openSessionName
        ? `Session "${openSessionName}" is open. Play an enabled game — NEXUS records its matches into this session.`
        : autoAll && armed.length > 0
          ? `Ready for ${armed.map((g) => g.name).join(', ')}. Start any game — NEXUS detects it, records the match and ends the session by itself.`
          : autoAll
            ? 'NEXUS tracks many games. Set up a game once, then just play — matches are saved automatically.'
            : armed.length > 0
              ? `${armed.map((g) => g.name).join(', ')} ${armed.length === 1 ? 'is' : 'are'} ready. Start a session, then play — NEXUS records enabled games only while a session is open.`
              : 'NEXUS tracks many games. Set up a game once, then play — start a session to record matches.';

  const widgets = {
    hero: () => `
      <section class="hero-card ${active || overview.activeGame || openSessionName ? 'session-active' : ''}">
        <div class="row-between" style="flex-wrap:wrap;gap:18px">
          <div class="stack-8" style="min-width:260px;max-width:720px">
            <div class="row" style="gap:8px;flex-wrap:wrap">
              ${overview.activeGame
                ? `<span class="badge badge-volt"><span class="status-dot live" style="width:6px;height:6px"></span> RECORDING ${esc(activeTrackedName.toUpperCase())}</span>`
                : overview.waitingGame
                  ? `<span class="badge badge-warn">SESSION NEEDED</span>`
                  : openSessionName
                    ? `<span class="badge badge-volt"><span class="status-dot live" style="width:6px;height:6px"></span> SESSION ACTIVE</span>`
                    : autoAll
                      ? armed.length > 0
                        ? `<span class="badge badge-ok"><span class="status-dot idle" style="width:6px;height:6px"></span> AUTO TRACKING ON</span>
                           <span class="badge">${armed.length} GAME${armed.length === 1 ? '' : 'S'} READY</span>`
                        : `<span class="badge badge-warn">NO GAME SET UP YET</span>`
                      : armed.length > 0
                        ? `<span class="badge badge-cyan">SESSION MODE</span>
                           <span class="badge">${armed.length} GAME${armed.length === 1 ? '' : 'S'} READY</span>`
                        : `<span class="badge badge-warn">NO GAME SET UP YET</span>`}
              ${(overview.pendingCount || 0) > 0 ? `<span class="badge badge-warn">${overview.pendingCount} WAITING FOR API</span>` : ''}
            </div>
            <h2 style="font-family:var(--font-display);font-size:26px;font-weight:700;letter-spacing:-0.01em">
              ${greeting}${displayName ? `, ${esc(displayName)}` : ''}
            </h2>
            <p style="color:var(--text-secondary);max-width:640px;font-size:13px">${esc(heroText)}</p>
            <div class="row-wrap" style="margin-top:4px">
              <span class="stat-chip">Tracked matches <strong>${allStats.matches ?? 0}</strong></span>
              <span class="stat-chip">Games tracked <strong>${gamesWithData.length}</strong></span>
              ${openSessionName
                ? `${active ? `<span class="stat-chip mono">⏱ <strong id="dash-session-timer">${fmtElapsed(active.startedAtUtc)}</strong></span>` : ''}
                   <span class="stat-chip">Session <strong>${esc(openSessionName)}</strong></span>`
                : ''}
            </div>
          </div>
          <div class="row-wrap" style="gap:10px">
            ${active
              ? `<button class="btn btn-danger" id="dash-stop-session" type="button">${icon('stop', 15)}<span>Stop Session</span></button>
                 <button class="btn" id="dash-view-sessions" type="button">${icon('sessions', 15)}<span>Open Session</span></button>`
              : openSessionName
                ? `<button class="btn" id="dash-view-sessions" type="button">${icon('sessions', 15)}<span>Open Session</span></button>`
                : !autoAll
                  ? `<button class="btn" id="dash-start-session" type="button">${icon('play', 15)}<span>Start Session</span></button>`
                  : ''}
            <button class="btn btn-primary" id="dash-open-tracker" type="button">${icon('radar', 15)}<span>${armed.length > 0 ? 'Open Auto Tracking' : 'Set Up Auto Tracking'}</span></button>
            <button class="btn" id="dash-open-compare" type="button">${icon('compare', 15)}<span>Compare</span></button>
          </div>
        </div>
      </section>`,

    games: () => {
      const n = gamesWithData.length;
      const sharePct = n > 0 ? Math.round(100 / n) : 0;
      return `
      <div class="card stack-12">
        <div class="card-header" style="margin-bottom:0">
          <div>
            <div class="card-title">${icon('radar', 15)}<span>Your Games</span></div>
            <div class="card-sub">${n > 0 ? `${n} game${n === 1 ? '' : 's'} played · equal share each` : 'Tracked matches per game'}</div>
          </div>
          <button class="btn btn-sm btn-ghost" id="dash-all-tracker" type="button">All stats</button>
        </div>
        ${n === 0
          ? `${emptyState({
              iconName: 'radar',
              title: 'No tracked matches yet',
              desc: 'Set up a game in Auto Tracking and play. Only games you actually played get a category here.',
              actionHtml: `<button class="btn btn-primary btn-sm" id="dash-games-setup" type="button">${icon('radar', 14)}<span>Set Up a Game</span></button>`
            })}
            <div class="dash-supported">
              ${GAME_ORDER.map((id) => {
                const m = gameMeta(id);
                return `<button class="dash-supported-tile" type="button" data-setup-game="${esc(id)}" style="--game-color:${m.accent}">
                  <span class="dash-supported-glyph">${icon(m.icon, 15)}</span>
                  <span>${esc(m.name)}</span>
                </button>`;
              }).join('')}
            </div>`
          : `<div class="game-share-bar" aria-hidden="true">
              ${gamesWithData.map(({ meta }) => `<span class="game-share-seg" style="--game-color:${meta.accent}" title="${esc(meta.name)} · ${sharePct}%"></span>`).join('')}
            </div>
            <div class="game-share-legend">
              ${gamesWithData.map(({ meta }) => `<span><i class="game-share-dot" style="background:${meta.accent}"></i>${esc(meta.name)} <strong>${sharePct}%</strong></span>`).join('')}
            </div>
            <div class="dash-games-grid cols-${n}${n === 1 ? ' single' : ''}" style="grid-template-columns:repeat(${n},minmax(0,1fr))">
              ${gamesWithData.map(({ id, meta, s: gs }) => {
                const metrics = [
                  { label: 'Win rate', value: gs.winRate !== null && gs.winRate !== undefined ? `${Math.round(gs.winRate)}%` : 'N/A' },
                  { label: 'K/D', value: fmtAvg(gs.kd, 2) },
                  { label: 'Avg kills', value: fmtAvg(gs.avgKills, 1) }
                ];
                if (hasNum(gs.avgDeaths)) metrics.push({ label: 'Avg deaths', value: fmtAvg(gs.avgDeaths, 1) });
                if (hasNum(gs.avgAssists)) metrics.push({ label: 'Avg assists', value: fmtAvg(gs.avgAssists, 1) });
                if (gs.providesDamage && hasNum(gs.avgDamage)) metrics.push({ label: 'Avg damage', value: Math.round(Number(gs.avgDamage)).toLocaleString('en-US') });
                else if (gs.providesPlacement && hasNum(gs.avgPlacement)) metrics.push({ label: 'Avg placement', value: `#${Number(gs.avgPlacement).toFixed(1)}` });
                return `
                  <button class="dash-game-tile" type="button" data-game-tile="${esc(id)}" title="Open tracked stats" style="--game-color:${meta.accent}">
                    <span class="dash-game-head">
                      <span class="dash-game-glyph">${icon(meta.icon, 16)}</span>
                      <span class="dash-game-name">${esc(meta.name)}</span>
                      <span class="dash-game-count">${gs.matches} match${gs.matches === 1 ? '' : 'es'}</span>
                    </span>
                    <span class="dash-game-metrics">
                      ${metrics.map((mt) => `<span class="dash-game-metric"><span>${mt.label}</span><strong>${mt.value}</strong></span>`).join('')}
                    </span>
                    ${gs.bestMatchLabel ? `<span class="dash-game-best">${esc(gs.bestMatchLabel)}</span>` : ''}
                  </button>`;
              }).join('')}
            </div>`}
      </div>`;
    },

    career: () => {
      const career = careerRes || {};
      const totalMatches = Number(career.totalMatches || 0);
      const activity = Array.isArray(career.activity) ? career.activity : [];
      const curStreak = Number(career.currentStreak || 0);
      const streakVal = curStreak > 0 ? `W${curStreak}` : curStreak < 0 ? `L${Math.abs(curStreak)}` : '—';
      const streakFoot = curStreak > 0 ? 'Win streak' : curStreak < 0 ? 'Loss streak' : 'No decided games yet';
      const topGame = Array.isArray(career.games) ? career.games[0] : null;
      const topMeta = topGame ? gameMeta(topGame.game) : null;
      const recordCard = (iconName, label, value, sub) => `<div class="career-record">
        <span class="career-record-ic">${icon(iconName, 14)}</span>
        <div class="career-record-body">
          <span class="career-record-label">${esc(label)}</span>
          <strong class="career-record-val">${value}</strong>
          <span class="career-record-sub">${sub}</span>
        </div>
      </div>`;
      const mostElims = career.mostElims;
      const bestKd = career.bestKd;
      const recGame = (id) => esc(gameMeta(id).name);
      const heatCells = activity.map((day) => {
        const count = Number(day.matches || 0);
        const lvl = count <= 0 ? 0 : count === 1 ? 1 : count <= 3 ? 2 : count <= 6 ? 3 : 4;
        const tip = `${shortDay(day.date)} · ${count} match${count === 1 ? '' : 'es'}${Number(day.wins) > 0 ? ` · ${day.wins} win${Number(day.wins) === 1 ? '' : 's'}` : ''}`;
        return `<span class="career-heat-cell lvl-${lvl}" data-heat-date="${esc(day.date)}" data-heat-count="${count}" title="${esc(tip)}"></span>`;
      }).join('');
      return `
      <div class="card career-card stack-12" id="dash-career-widget">
        <div class="card-header" style="margin-bottom:0;flex-wrap:wrap;gap:10px">
          <div>
            <div class="card-title">${icon('sparkles', 15)}<span>Career</span></div>
            <div class="card-sub">${totalMatches > 0
              ? `${totalMatches} match${totalMatches === 1 ? '' : 'es'} recorded · ${career.activeDays || 0} active day${Number(career.activeDays) === 1 ? '' : 's'}`
              : 'Your all-time records, streaks and activity in one place'}</div>
          </div>
          <div class="row-wrap">
            <button class="btn btn-xs" id="dash-career-stats" type="button">${icon('trendUp', 12)}<span>Open Stats</span></button>
          </div>
        </div>

        <div class="career-kpis">
          <div class="career-kpi">
            <span>Current streak</span>
            <strong class="${curStreak > 0 ? 'is-win' : curStreak < 0 ? 'is-loss' : ''}">${streakVal}</strong>
            <small>${streakFoot}</small>
          </div>
          <div class="career-kpi">
            <span>Best win streak</span>
            <strong>${Number(career.bestWinStreak) > 0 ? `${career.bestWinStreak}W` : '—'}</strong>
            <small>${Number(career.bestWinStreak) > 0 ? 'Wins in a row' : 'Win 2 to start'}</small>
          </div>
          <div class="career-kpi">
            <span>Play time</span>
            <strong>${fmtPlayTime(career.totalDurationSeconds)}</strong>
            <small>${Number(career.totalElims) > 0 ? `${Number(career.totalElims).toLocaleString('en-US')} eliminations` : 'Across all games'}</small>
          </div>
          <div class="career-kpi">
            <span>Total matches</span>
            <strong>${totalMatches}</strong>
            <small>${hasNum(career.winRate) ? `${Math.round(Number(career.winRate))}% win rate` : 'No decided games yet'}</small>
          </div>
        </div>

        <div class="career-records">
          ${recordCard('radar', 'Most eliminations', mostElims ? esc(mostElims.value) : '—', mostElims ? `${recGame(mostElims.game)}${mostElims.detail ? ` · ${esc(mostElims.detail)}` : ''}` : 'Play a match to set this record')}
          ${recordCard('flame', 'Best K/D', bestKd ? esc(bestKd.value) : '—', bestKd ? `${recGame(bestKd.game)}${bestKd.detail ? ` · ${esc(bestKd.detail)}` : ''}` : 'Play a match to set this record')}
          ${recordCard('target', 'Most played game', topMeta ? esc(topMeta.name) : '—', topGame ? `${topGame.matches} match${topGame.matches === 1 ? '' : 'es'}${hasNum(topGame.winRate) ? ` · ${Math.round(Number(topGame.winRate))}% wins` : ''}` : 'No games played yet')}
          ${recordCard('sparkles', 'Best day', Number(career.bestDayMatches) > 0 ? `${career.bestDayMatches} match${Number(career.bestDayMatches) === 1 ? '' : 'es'}` : '—', Number(career.bestDayMatches) > 0 ? `${shortDay(career.bestDayDate)} · ${career.activeDays || 0} active day${Number(career.activeDays) === 1 ? '' : 's'}` : 'Your busiest day shows here')}
        </div>

        <div class="career-heatmap">
          <div class="row-between" style="margin-bottom:2px">
            <span class="eyebrow">Activity · last 16 weeks</span>
            <span class="career-heat-scale">Less <i class="lvl-0"></i><i class="lvl-1"></i><i class="lvl-2"></i><i class="lvl-3"></i><i class="lvl-4"></i> More</span>
          </div>
          <div class="career-heat-scroll">
            <div class="career-heat-grid" role="img" aria-label="Match activity over the last 16 weeks">${heatCells}</div>
          </div>
        </div>

      </div>`;
    },

    recentMatches: () => `
      <div class="card">
        <div class="card-header">
          <div>
            <div class="card-title">${icon('matches', 15)}<span>Recent Matches</span></div>
            <div class="card-sub">Latest tracked matches from every game</div>
          </div>
          <div class="row" style="gap:6px">
            <button class="btn btn-sm ${recentFavOnly ? 'btn-cyan' : 'btn-ghost'}" id="dash-fav-filter" type="button" aria-pressed="${recentFavOnly ? 'true' : 'false'}" title="Show favorite matches only">${icon('star', 13)}<span>Favorites</span></button>
            <button class="btn btn-sm btn-ghost" id="dash-all-matches" type="button">Open History</button>
          </div>
        </div>
        ${trackedRecent.length === 0
          ? emptyState({
              iconName: 'matches',
              title: 'No tracked matches yet',
              desc: 'Play a tracked game. Each finished match appears here automatically.',
              actionHtml: `<button class="btn btn-primary btn-sm" id="dash-recent-setup" type="button">${icon('radar', 14)}<span>Open Auto Tracking</span></button>`
            })
          : visibleRecent.length === 0
            ? `<div class="mini-empty">${icon('star', 15)}<span>No favorite matches yet. Click a star on any match to add one.</span></div>`
            : `<div class="table-wrap">
              <table class="data-table">
                <thead>
                  <tr>
                    <th>Game</th>
                    <th>Match</th>
                    <th>Result</th>
                    <th>K / D / A</th>
                    <th>K/D</th>
                    <th>Damage</th>
                    <th>When</th>
                    <th style="text-align:right">Actions</th>
                  </tr>
                </thead>
                <tbody>
                  ${visibleRecent.slice(0, 8).map((m) => {
                    const meta = gameMeta(m.game);
                    const kd = kdOf(m);
                    const tone = resultTone(m);
                    return `
                      <tr>
                        <td><span class="tracker-game-tag">${esc(meta.short)}</span> <span style="font-weight:600">${esc(meta.name)}</span></td>
                        <td style="color:var(--text-secondary)">${esc(detailOf(m))} <button class="dash-fav-btn ${m.isFavorite ? 'is-fav' : ''}" type="button" data-dash-fav="${esc(m.id)}" data-fav-next="${m.isFavorite ? '0' : '1'}" title="${m.isFavorite ? 'Remove from favorites' : 'Add to favorites'}" aria-label="${m.isFavorite ? 'Remove from favorites' : 'Add to favorites'}">${icon('star', 13)}</button></td>
                        <td class="${tone === 'win' ? 'tr-result win' : tone === 'loss' ? 'tr-result loss' : ''}">${esc(resultOf(m))}</td>
                        <td class="mono">${esc(nOrNa(m.kills))} / ${esc(nOrNa(m.deaths))} / ${esc(nOrNa(m.assists))}</td>
                        <td class="mono">${kd === null ? 'N/A' : kd.toFixed(2)}</td>
                        <td class="mono">${hasNum(m.damage) ? Math.round(Number(m.damage)).toLocaleString('en-US') : 'N/A'}</td>
                        <td style="color:var(--text-muted);font-size:11.5px">${esc(fmtRelative(m.startedAtUtc))}</td>
                        <td style="text-align:right;white-space:nowrap">
                          <div class="row" style="gap:2px;justify-content:flex-end">
                            <button class="dash-act-btn" data-dash-edit="${esc(m.id)}" type="button" title="Edit match" aria-label="Edit match">${icon('edit', 13)}</button>
                            <button class="dash-act-btn" data-dash-open="${esc(m.id)}" type="button" title="Open match details" aria-label="Open match details">${icon('arrowRight', 13)}</button>
                          </div>
                        </td>
                      </tr>`;
                  }).join('')}
                </tbody>
              </table>
            </div>`}
      </div>`,

    trackingStatus: () => `
      <div class="card stack-12">
        <div class="card-header" style="margin-bottom:0">
          <div>
            <div class="card-title">${icon('shield', 15)}<span>Tracking Status</span></div>
            <div class="card-sub">Automatic game detection</div>
          </div>
          <button class="btn btn-sm btn-ghost" id="dash-manage-tracking" type="button">Manage</button>
        </div>
        ${gamesList.length === 0
          ? `<div class="mini-empty">${icon('info', 15)}<span>Tracking status is loading.</span></div>`
          : `<div class="dash-status-list">
              ${gamesList.map((g) => {
                const meta = gameMeta(g.game);
                const cls = g.recording ? 'badge-volt' : g.state === 'needs_session' ? 'badge-warn' : g.enabled && g.configured ? (g.state === 'error' ? 'badge-warn' : 'badge-ok') : g.enabled ? 'badge-warn' : '';
                const label = g.recording ? 'Recording' : g.state === 'needs_session' ? 'Start session' : (g.statusText || (g.enabled ? 'Enabled' : 'Off'));
                return `
                  <button class="dash-status-row" type="button" data-game-status="${esc(g.game)}" title="${esc(g.detail || '')}">
                    <span class="dash-status-glyph">${icon(meta.icon, 14)}</span>
                    <span class="dash-status-name">${esc(meta.name)}</span>
                    <span class="badge ${cls}">${esc(label)}</span>
                  </button>`;
              }).join('')}
            </div>`}
      </div>`,

    telemetry: () => `
      <section class="card sys-widget">
        <div class="sys-widget-head">
          <div class="card-title">${icon('monitor', 14)}<span>System</span></div>
          <button class="btn btn-xs btn-ghost" id="dash-open-monitor" type="button"><span>Details</span>${icon('external', 11)}</button>
        </div>
        <div class="sys-widget-grid">
          <div class="sys-cell">
            <span class="sys-k">CPU</span>
            <strong class="sys-v mono" style="color:var(--accent-2)" id="d-cpu-val">—</strong>
            <span class="sys-sub" id="d-cpu-sub">Reading…</span>
            <canvas class="sys-spark" id="spark-cpu"></canvas>
          </div>
          <div class="sys-cell">
            <span class="sys-k">RAM</span>
            <strong class="sys-v mono" style="color:var(--accent)" id="d-ram-val">—</strong>
            <span class="sys-sub" id="d-ram-sub">—</span>
            <canvas class="sys-spark" id="spark-ram"></canvas>
          </div>
          <div class="sys-cell">
            <span class="sys-k">NET ↓</span>
            <strong class="sys-v mono" style="color:var(--info)" id="d-net-val">—</strong>
            <span class="sys-sub" id="d-net-sub">↑ —</span>
            <canvas class="sys-spark" id="spark-net"></canvas>
          </div>
          <div class="sys-cell">
            <span class="sys-k">GPU</span>
            <strong class="sys-v mono" style="color:var(--violet)" id="d-gpu-val">—</strong>
            <span class="sys-sub" id="d-gpu-sub">Checking…</span>
            <canvas class="sys-spark" id="spark-gpu"></canvas>
          </div>
        </div>
      </section>`,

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
                  <div style="font-size:11.5px;color:var(--text-muted)">${[dash.activeTournament.format, dash.activeTournament.region, dash.activeTournament.eventDate].filter(Boolean).map((x) => esc(x)).join(' · ') || 'Tournament'}</div>
                </div>
                <span class="badge badge-cyan">${esc(dash.activeTournament.status)}</span>
              </div>
              <div class="form-grid-4">
                <div class="inline-list-row" style="flex-direction:column;align-items:flex-start;gap:2px">
                  <span style="font-size:10.5px;color:var(--text-muted);text-transform:uppercase">Sessions</span>
                  <span class="mono" style="font-size:18px;font-weight:700">${dash.activeTournament.sessionCount ?? 0}</span>
                </div>
                <div class="inline-list-row" style="flex-direction:column;align-items:flex-start;gap:2px">
                  <span style="font-size:10.5px;color:var(--text-muted);text-transform:uppercase">Matches</span>
                  <span class="mono" style="font-size:18px;font-weight:700">${dash.activeTournament.matchCount ?? 0}</span>
                </div>
                <div class="inline-list-row" style="flex-direction:column;align-items:flex-start;gap:2px">
                  <span style="font-size:10.5px;color:var(--text-muted);text-transform:uppercase">Wins</span>
                  <span class="mono" style="font-size:18px;font-weight:700">${dash.activeTournament.wins ?? 0}</span>
                </div>
                <div class="inline-list-row" style="flex-direction:column;align-items:flex-start;gap:2px">
                  <span style="font-size:10.5px;color:var(--text-muted);text-transform:uppercase">Points</span>
                  <span class="mono" style="font-size:18px;font-weight:700;color:var(--accent)">${dash.activeTournament.totalPoints ?? 0}</span>
                </div>
              </div>
            </div>`
          : emptyState({
              iconName: 'trophy',
              title: 'No tournaments yet',
              desc: 'Group sessions into a tournament to see every game, match and result in one place.',
              actionHtml: `<button class="btn btn-sm btn-cyan" id="dash-create-tourney" type="button">${icon('plus', 14)}<span>Create Tournament</span></button>`
            })}
      </div>`,

    insights: () => {
      const pct = (v) => (v === null ? '—' : `${Math.round(v)}%`);
      const placeTxt = insights.avgPlace === null ? '—' : `#${insights.avgPlace.toFixed(1)}`;
      const elimTxt = insights.avgElims === null ? '—' : insights.avgElims.toFixed(2);
      const trendTxt = insights.trend === null ? '—' : `${insights.trend >= 0 ? '+' : ''}${insights.trend.toFixed(2)}`;
      const trendUp = insights.trend !== null && insights.trend > 0.05;
      const trendDown = insights.trend !== null && insights.trend < -0.05;
      return `
      <div class="card stack-12">
        <div class="card-header" style="margin-bottom:0">
          <div>
            <div class="card-title">${icon('sparkles', 15)}<span>Match Insights</span></div>
            <div class="card-sub">Computed from the last ${insights.sampleSize} archived match(es) with placement stats</div>
          </div>
          <button class="btn btn-sm btn-ghost" id="dash-open-insights" type="button">Analytics</button>
        </div>
        ${insights.sampleSize === 0
          ? emptyState({
              iconName: 'sparkles',
              title: 'No archived stats to analyze yet',
              desc: 'Enter placement and eliminations on archived matches to see form trends, win rate and your best drop spots here.',
              actionHtml: `<button class="btn btn-sm" id="dash-insights-matches" type="button">${icon('matches', 14)}<span>Open Match Library</span></button>`
            })
          : `<div class="insight-grid">
              <div class="insight-tile">
                <div class="kpi-top"><span>Avg Placement</span></div>
                <div class="kpi-val">${placeTxt}</div>
                <div class="kpi-foot">Last ${insights.sampleSize} game(s)</div>
              </div>
              <div class="insight-tile">
                <div class="kpi-top"><span>Avg Eliminations</span></div>
                <div class="kpi-val">${elimTxt}</div>
                <div class="kpi-foot">Last ${insights.sampleSize} game(s)</div>
              </div>
              <div class="insight-tile">
                <div class="kpi-top"><span>Win Rate</span></div>
                <div class="kpi-val">${pct(insights.winRate)}</div>
                <div class="kpi-foot">Last ${insights.sampleSize} game(s)</div>
              </div>
              <div class="insight-tile">
                <div class="kpi-top"><span>Elim Trend</span></div>
                <div class="kpi-val" style="color:${trendUp ? 'var(--ok)' : trendDown ? 'var(--danger)' : 'var(--text-primary)'};display:flex;align-items:center;gap:6px">
                  ${trendUp ? icon('trendUp', 18) : trendDown ? icon('trendDown', 18) : ''}<span>${trendTxt}</span>
                </div>
                <div class="kpi-foot">Last 5 vs previous 5 games</div>
              </div>
            </div>
            <div>
              <div class="eyebrow" style="margin-bottom:8px">Best Drop Spots</div>
              ${insights.dropSpots.length === 0
                ? `<div style="font-size:12px;color:var(--text-muted)">Add drop spots when editing match stats to see where you perform best.</div>`
                : `<div class="stack-8">
                    ${insights.dropSpots.map((d, i) => `
                      <div class="inline-list-row" style="padding:8px 12px">
                        <div class="row" style="gap:9px;min-width:0">
                          <span class="spot-rank ${i === 0 ? 'top' : ''}">${i + 1}</span>
                          <span style="font-weight:600;white-space:nowrap;overflow:hidden;text-overflow:ellipsis">${esc(d.name)}</span>
                        </div>
                        <div class="row mono" style="gap:12px;flex-shrink:0;font-size:12px">
                          <span class="mono">Avg <strong style="color:var(--accent)">#${d.avgPlace.toFixed(1)}</strong></span>
                          <span class="mono" style="color:var(--text-muted)">${d.games} game(s)</span>
                        </div>
                      </div>
                    `).join('')}
                  </div>`}
            </div>`}
      </div>`;
    },

    recentSessions: () => `
      <div class="card">
        <div class="card-header">
          <div class="card-title">${icon('sessions', 15)}<span>Sessions</span></div>
          <button class="btn btn-sm btn-ghost" id="dash-sessions-link" type="button">All Sessions</button>
        </div>
        ${dash.recentSessions.length === 0
          ? emptyState({
              iconName: 'sessions',
              title: 'No sessions yet',
              desc: 'Start a session to collect tracked matches and archived replays in one place.'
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
                    <span class="badge">${ses.matchCount} match${ses.matchCount === 1 ? '' : 'es'}</span>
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
              desc: 'Choose a clips folder in Settings, then scan to index your clips.',
              actionHtml: `<button class="btn btn-sm" id="dash-scan-clips" type="button">${icon('refresh', 14)}<span>Scan Clips</span></button>`
            })
          : `<div class="clips-grid" style="grid-template-columns:repeat(2,minmax(0,1fr))">
              ${dash.recentClips.map((c) => `
                <div class="clip-card">
                  <div class="clip-thumb dash-play-clip" data-id="${esc(c.id)}" data-clip-id="${esc(c.id)}" style="height:106px">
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
    .filter((w) => widgets[w.id] && w.visible !== false);

  const digestCard = `<section class="card dash-digest" id="dash-weekly-digest" aria-label="Weekly clip digest">${weeklyDigestHtml()}</section>`;
  let widgetHtml = '';
  if (ordered.length > 0) {
    const slots = ordered.map((w) => `<section class="widget-slot span-${w.span === 2 ? 2 : 1}" data-widget="${w.id}" aria-label="${esc(WIDGET_LABELS[w.id] || w.id)}">${widgets[w.id]()}</section>`);
    const heroIndex = ordered.findIndex((w) => w.id === 'hero');
    if (heroIndex >= 0) slots[heroIndex] = `${slots[heroIndex]}${digestCard}`;
    else slots.unshift(digestCard);
    widgetHtml = `<div class="widget-grid">${slots.join('')}</div>`;
  } else {
    widgetHtml = `<div class="stack-16">${digestCard}<div class="card">${emptyState({
        iconName: 'layout',
        title: 'All dashboard widgets are hidden',
        desc: 'Turn widgets back on in Customization → Dashboard Layout.'
      })}<div class="row" style="justify-content:center;margin-top:12px"><button class="btn btn-sm btn-primary" id="dash-open-cust" type="button">${icon('palette', 14)}<span>Open Customization</span></button></div></div></div>`;
  }
  root.innerHTML = widgetHtml;

  // Wire buttons (all optional — widgets can be hidden by the user)
  root.querySelector('#dash-open-cust')?.addEventListener('click', () => ctx.navigate('customization'));
  root.querySelector('#dash-open-tracker')?.addEventListener('click', () => ctx.navigate('tracker'));
  root.querySelector('#dash-open-compare')?.addEventListener('click', () => ctx.navigate('compare'));
  root.querySelector('#dash-all-tracker')?.addEventListener('click', () => ctx.navigate('tracker', { pane: 'stats' }));
  root.querySelector('#dash-career-stats')?.addEventListener('click', () => ctx.navigate('tracker', { pane: 'stats' }));
  root.querySelector('#dash-games-setup')?.addEventListener('click', () => ctx.navigate('tracker'));
  root.querySelector('#dash-start-session')?.addEventListener('click', () => ctx.navigate('sessions'));
  root.querySelectorAll('[data-setup-game]').forEach((el) => {
    el.addEventListener('click', () => ctx.navigate('tracker'));
  });
  root.querySelector('#dash-recent-setup')?.addEventListener('click', () => ctx.navigate('tracker'));
  root.querySelector('#dash-manage-tracking')?.addEventListener('click', () => ctx.navigate('tracker'));
  root.querySelectorAll('[data-game-tile]').forEach((el) => {
    el.addEventListener('click', () => ctx.navigate('tracker', { pane: 'stats', game: el.dataset.gameTile }));
  });
  root.querySelectorAll('[data-game-status]').forEach((el) => {
    el.addEventListener('click', () => ctx.navigate('tracker'));
  });
  root.querySelector('#dash-stop-session')?.addEventListener('click', () => {
    if (typeof ctx.stopActiveSession === 'function') ctx.stopActiveSession();
  });
  root.querySelector('#dash-open-monitor')?.addEventListener('click', () => ctx.navigate('monitor'));
  root.querySelector('#dash-open-insights')?.addEventListener('click', () => ctx.navigate('matches', { tab: 'analytics' }));
  root.querySelector('#dash-insights-matches')?.addEventListener('click', () => ctx.navigate('matches'));
  root.querySelector('#dash-view-sessions')?.addEventListener('click', () => ctx.navigate('sessions'));
  root.querySelector('#dash-sessions-link')?.addEventListener('click', () => ctx.navigate('sessions'));
  root.querySelector('#dash-all-matches')?.addEventListener('click', () => ctx.navigate('tracker', { pane: 'stats' }));
  root.querySelector('#dash-fav-filter')?.addEventListener('click', () => {
    recentFavOnly = !recentFavOnly;
    ctx.navigate('dashboard');
  });
  root.querySelectorAll('[data-dash-edit]').forEach((btn) => {
    btn.addEventListener('click', (e) => {
      e.stopPropagation();
      const id = btn.dataset.dashEdit;
      ctx.navigate('tracker', { pane: 'stats', matchId: id, editMatchId: id });
    });
  });
  root.querySelectorAll('[data-dash-open]').forEach((btn) => {
    btn.addEventListener('click', (e) => {
      e.stopPropagation();
      ctx.navigate('tracker', { pane: 'stats', matchId: btn.dataset.dashOpen });
    });
  });
  root.querySelectorAll('[data-dash-fav]').forEach((btn) => {
    btn.addEventListener('click', async (e) => {
      e.stopPropagation();
      if (btn.disabled) return;
      btn.disabled = true;
      try {
        await invoke('tracking:updateMatch', { id: btn.dataset.dashFav, isFavorite: btn.dataset.favNext === '1' });
        ctx.navigate('dashboard');
      } catch (err) {
        toast(err.message || 'Could not update the favorite.', 'error');
        btn.disabled = false;
      }
    });
  });
  root.querySelector('#dash-all-clips')?.addEventListener('click', () => ctx.navigate('clips'));
  root.querySelector('#dash-digest-open')?.addEventListener('click', () => ctx.navigate('clips'));
  root.querySelector('#dash-digest-recap')?.addEventListener('click', () => {
    if (weekClips.length === 0) { toast('No clips from the last 7 days to recap yet.', 'warn'); return; }
    openSmartRecapModal({
      title: 'This week in clips',
      clips: weekClips,
      lines: [
        `${weekClips.length} clip${weekClips.length === 1 ? '' : 's'} this week`,
        `${weekLinked} linked to matches`,
        `${weekFavorites} favorite${weekFavorites === 1 ? '' : 's'}`
      ],
      folderName: 'This week',
      onDone: () => ctx.navigate('dashboard')
    });
  });
  root.querySelector('#dash-digest-play')?.addEventListener('click', () => {
    if (weekTopClip) ctx.openClipPlayerModal(weekTopClip, allMatches, () => ctx.navigate('dashboard'));
  });
  root.querySelector('#dash-all-tournaments')?.addEventListener('click', () => ctx.navigate('tournaments'));
  root.querySelector('#dash-create-tourney')?.addEventListener('click', () => ctx.navigate('tournaments', { openNew: true }));
  root.querySelector('#dash-scan-clips')?.addEventListener('click', async (e) => {
    if (!ctx.appState?.clipsEnabled) {
      toast('Choose a clips folder in Settings first.', 'warn');
      ctx.navigate('settings');
      return;
    }
    const btn = e.currentTarget;
    if (btn.disabled) return;
    btn.disabled = true;
    try {
      const list = await invoke('clips:scan');
      toast(`Indexed ${list.length} clip(s).`, 'ok');
      await ctx.refreshShellStatus();
      ctx.navigate('dashboard');
    } catch (err) {
      toast(err.message || 'Could not scan clips. Check the clip folders in Settings.', 'error');
      btn.disabled = false;
    }
  });

  root.querySelectorAll('.dash-play-clip').forEach((el) => {
    el.addEventListener('click', () => {
      const c = dash.recentClips.find((x) => x.id === el.dataset.id);
      if (c) ctx.openClipPlayerModal(c, allMatches, () => ctx.navigate('dashboard'));
    });
  });
  hydrateClipThumbs(root, [...(dash.recentClips || []), ...(weekTopClip ? [weekTopClip] : [])]);

  const renderTelemetry = () => {
    const hist = ctx.appState.sysHistory || [];
    const latest = hist[hist.length - 1];
    if (!latest) return;
    if (!root.querySelector('#d-cpu-val')) return;

    const setText = (id, val) => { const el = root.querySelector(id); if (el) el.textContent = val; };
    setText('#d-cpu-val', latest.cpuPercent !== null && latest.cpuPercent !== undefined ? `${latest.cpuPercent.toFixed(1)}%` : 'N/A');
    setText('#d-cpu-sub', latest.hardware?.cpuCores ? `${latest.hardware.cpuCores}C / ${latest.hardware.cpuThreads}T` : 'CPU');
    if (root.querySelector('#spark-cpu')) drawSparkline(root.querySelector('#spark-cpu'), hist.map((x) => x.cpuPercent), getComputedStyle(document.documentElement).getPropertyValue('--accent-2').trim() || '#22D3EE', 100);

    setText('#d-ram-val', `${latest.ramPercent.toFixed(1)}%`);
    setText('#d-ram-sub', `${fmtBytes(latest.ramUsedBytes)} / ${fmtBytes(latest.ramTotalBytes)}`);
    if (root.querySelector('#spark-ram')) drawSparkline(root.querySelector('#spark-ram'), hist.map((x) => x.ramPercent), getComputedStyle(document.documentElement).getPropertyValue('--accent').trim() || '#C8F135', 100);

    setText('#d-net-val', fmtKbps(latest.netDownKbps));
    setText('#d-net-sub', `↑ ${fmtKbps(latest.netUpKbps)}`);
    if (root.querySelector('#spark-net')) drawSparkline(root.querySelector('#spark-net'), hist.map((x) => x.netDownKbps), getComputedStyle(document.documentElement).getPropertyValue('--info').trim() || '#60A5FA', 'auto');

    setText('#d-gpu-val', latest.gpuPercent !== null && latest.gpuPercent !== undefined ? `${latest.gpuPercent.toFixed(1)}%` : 'N/A');
    setText('#d-gpu-sub', latest.hardware?.gpuName || 'No GPU counter');
    if (root.querySelector('#spark-gpu')) drawSparkline(root.querySelector('#spark-gpu'), hist.map((x) => x.gpuPercent), getComputedStyle(document.documentElement).getPropertyValue('--violet').trim() || '#A78BFA', 100);
  };

  renderTelemetry();
  const unsubSys = on('system:snapshot', renderTelemetry);
  const unsubArchived = on('replay:archived', () => ctx.navigate('dashboard'));
  const unsubTracked = on('tracking:match', () => ctx.navigate('dashboard'));
  const unsubClips = on('clips:changed', () => ctx.navigate('dashboard'));
  const timer = setInterval(() => {
    const tEl = root.querySelector('#dash-session-timer');
    if (tEl && active) tEl.textContent = fmtElapsed(active.startedAtUtc);
  }, 1000);

  return () => {
    unsubSys();
    unsubArchived();
    unsubTracked();
    unsubClips();
    clearInterval(timer);
  };
}
