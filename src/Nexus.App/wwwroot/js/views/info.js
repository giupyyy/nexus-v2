import { icon } from '../icons.js';
import { esc } from '../ui.js';
import { OWNER } from '../share.js';

function hostOf(url) {
  try { return new URL(url).hostname.replace(/^www\./, ''); } catch { return url; }
}

const POINTS = [
  ['radar', 'Automatic tracking', 'Turn on a game once. NEXUS detects it, records each finished match and ends the session by itself.'],
  ['compare', 'Compare one game at a time', 'Pick two sessions or two matches for the same game and share the result as a PNG.'],
  ['folder', 'Replay Copies', 'Archived replays go to Documents\\Nexus Replays\\<Game>\\<session>. Replays only, one folder per game.'],
  ['shield', 'Health check and off-PC backup', 'Check the database, archive, replay copies, tracking, clips and backups, then save a verified backup to a USB drive or OneDrive.'],
  ['shield', 'Your data stays local', 'Matches, sessions, settings and backups stay on this PC. Original replays are never changed.']
];

export async function renderInfo(root) {
  root.innerHTML = `
    <div class="info-hero">
      <div class="info-layout">
        <section class="card info-card">
          <div class="info-mark" aria-hidden="true">
            <svg viewBox="0 0 28 28" width="30" height="30">
              <polygon points="14,1.5 26.5,14 14,26.5 1.5,14" fill="var(--accent-dim)" stroke="var(--accent)" stroke-width="1.8" />
              <polygon points="14,7.5 20.5,14 14,20.5 7.5,14" fill="var(--accent)" />
            </svg>
          </div>
          <div class="info-eyebrow eyebrow">Created by</div>
          <h2 class="info-name">${OWNER.name}</h2>
          <div class="info-links">
            <a class="info-link info-link-discord" href="${OWNER.discord}" target="_blank" rel="noopener noreferrer">
              <span class="info-link-ic">${icon('discord', 20)}</span>
              <span class="info-link-txt"><strong>Discord</strong><small>${hostOf(OWNER.discord)}</small></span>
              ${icon('external', 14)}
            </a>
            <a class="info-link info-link-github" href="${OWNER.github}" target="_blank" rel="noopener noreferrer">
              <span class="info-link-ic">${icon('github', 20)}</span>
              <span class="info-link-txt"><strong>GitHub</strong><small>${hostOf(OWNER.github)}</small></span>
              ${icon('external', 14)}
            </a>
          </div>
        </section>
        <section class="card info-about">
          <div class="info-about-title">About NEXUS</div>
          <p class="info-about-text">NEXUS is a local desktop companion for your games. It tracks Valorant, Counter-Strike 2, League of Legends, Dota 2, PUBG, Rocket League and Fortnite (replays) in one place, groups sessions into tournaments and compares your performance.</p>
          <ul class="info-points">
            ${POINTS.map(([ic, title, text]) => `
              <li>
                <span class="info-point-ic">${icon(ic, 15)}</span>
                <span><strong>${esc(title)}</strong>${esc(text)}</span>
              </li>`).join('')}
          </ul>
        </section>
      </div>
    </div>
  `;
}
