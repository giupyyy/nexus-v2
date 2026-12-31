import { icon } from '../icons.js';
import { OWNER } from '../share.js';

function hostOf(url) {
  try { return new URL(url).hostname.replace(/^www\./, ''); } catch { return url; }
}

export async function renderInfo(root) {
  root.innerHTML = `
    <div class="info-hero">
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
    </div>
  `;
}
