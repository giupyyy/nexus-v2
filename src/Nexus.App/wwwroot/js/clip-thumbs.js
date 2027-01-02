// Clip thumbnails: decode one frame per clip in the WebView video engine,
// cache it in localStorage, and show it on clip cards. No files are changed.

const CACHE_PREFIX = 'nx-clip-thumb-v2:';
// Drop cached frames from the old cache version (some could be blank).
try {
  for (let i = localStorage.length - 1; i >= 0; i--) {
    const key = localStorage.key(i);
    if (key && key.startsWith('nx-clip-thumb-v1:')) localStorage.removeItem(key);
  }
} catch { /* storage unavailable */ }
const memory = new Map();
const queue = [];
let active = 0;
const MAX_ACTIVE = 2;

const cacheKey = (clip) => `${clip.id}:${clip.modifiedAtUtc || ''}:${clip.fileSizeBytes || 0}`;

function loadCached(clip) {
  const key = cacheKey(clip);
  if (memory.has(key)) return memory.get(key);
  try {
    const value = localStorage.getItem(CACHE_PREFIX + key);
    if (value) {
      memory.set(key, value);
      return value;
    }
  } catch { /* storage unavailable */ }
  return null;
}

function storeCached(clip, dataUrl) {
  const key = cacheKey(clip);
  memory.set(key, dataUrl);
  try {
    localStorage.setItem(CACHE_PREFIX + key, dataUrl);
  } catch { /* quota exceeded: keep in memory for this session */ }
}

function applyThumb(node, dataUrl) {
  if (!node || !node.isConnected) return;
  let img = node.querySelector('.clip-thumb-img');
  if (!img) {
    img = document.createElement('img');
    img.className = 'clip-thumb-img';
    img.alt = '';
    img.decoding = 'async';
    node.prepend(img);
  }
  img.src = dataUrl;
  node.classList.remove('thumb-loading', 'thumb-missing');
  node.classList.add('has-thumb');
}

function frameLooksBlank(canvas) {
  try {
    const ctx = canvas.getContext('2d', { willReadFrequently: true });
    const data = ctx.getImageData(0, 0, canvas.width, canvas.height).data;
    let min = 255;
    let max = 0;
    for (let i = 0; i < data.length; i += 4 * 97) {
      const lum = data[i] * 0.299 + data[i + 1] * 0.587 + data[i + 2] * 0.114;
      if (lum < min) min = lum;
      if (lum > max) max = lum;
    }
    return max < 16 || max - min < 3;
  } catch { return false; }
}

function captureFrame(mediaUrl, timeoutMs = 12000) {
  return new Promise((resolve) => {
    const video = document.createElement('video');
    video.muted = true;
    video.playsInline = true;
    video.preload = 'metadata';
    video.crossOrigin = 'anonymous';
    video.style.cssText = 'position:fixed;left:-9999px;top:-9999px;width:2px;height:2px;opacity:0;pointer-events:none';
    video.setAttribute('aria-hidden', 'true');

    let done = false;
    let drawTimer = 0;
    let retryTimer = 0;
    let blankTries = 0;
    const canvas = document.createElement('canvas');

    const finish = (value) => {
      if (done) return;
      done = true;
      clearTimeout(timeout);
      clearTimeout(drawTimer);
      clearTimeout(retryTimer);
      try {
        video.pause();
        video.removeAttribute('src');
        video.load();
      } catch { }
      video.remove();
      resolve(value);
    };

    const draw = () => {
      try {
        const vw = video.videoWidth;
        const vh = video.videoHeight;
        if (!vw || !vh) return finish(null);
        const width = 480;
        const height = Math.max(1, Math.round((width * vh) / vw));
        canvas.width = width;
        canvas.height = height;
        const ctx = canvas.getContext('2d', { willReadFrequently: true });
        ctx.drawImage(video, 0, 0, width, height);
        // A seek can report 'seeked' before WebView2 presents the new frame.
        // Retry briefly instead of caching a black thumbnail.
        if (blankTries < 3 && frameLooksBlank(canvas)) {
          blankTries += 1;
          retryTimer = setTimeout(draw, 110);
          return;
        }
        finish(canvas.toDataURL('image/jpeg', 0.72));
      } catch {
        finish(null);
      }
    };

    // Wait for the decoded frame to be painted before reading pixels.
    const scheduleDraw = () => {
      if (typeof requestAnimationFrame === 'function') {
        requestAnimationFrame(() => requestAnimationFrame(draw));
      } else {
        setTimeout(draw, 50);
      }
    };

    const timeout = setTimeout(() => finish(null), timeoutMs);
    video.addEventListener('error', () => finish(null), { once: true });
    video.addEventListener('seeked', () => { clearTimeout(drawTimer); scheduleDraw(); }, { once: true });
    video.addEventListener('loadedmetadata', () => {
      const duration = Number.isFinite(video.duration) ? video.duration : 0;
      if (duration > 0.15) {
        const target = Math.min(2, Math.max(0.1, duration * 0.25));
        try {
          video.currentTime = target;
        } catch {
          scheduleDraw();
        }
        // If the seek never produces a frame, draw the first available frame.
        drawTimer = setTimeout(() => {
          if (video.readyState >= 2) scheduleDraw();
        }, 3500);
      } else {
        video.addEventListener('loadeddata', scheduleDraw, { once: true });
      }
    });

    video.src = mediaUrl;
    video.load();
  });
}

function pump() {
  while (active < MAX_ACTIVE && queue.length > 0) {
    const job = queue.shift();
    active++;
    captureFrame(job.mediaUrl)
      .then((data) => {
        if (data) {
          storeCached(job.clip, data);
          applyThumb(job.node, data);
        } else if (job.node?.isConnected) {
          job.node.classList.remove('thumb-loading');
          job.node.classList.add('thumb-missing');
        }
      })
      .catch(() => { })
      .finally(() => {
        active--;
        pump();
      });
  }
}

export function hydrateClipThumbs(root, clips) {
  if (!root || !clips || clips.length === 0) return;
  const byId = new Map(clips.map((c) => [c.id, c]));
  const nodes = Array.from(root.querySelectorAll('.clip-thumb[data-clip-id]'));
  if (nodes.length === 0) return;

  const observe = (node) => {
    const clip = byId.get(node.dataset.clipId);
    if (!clip) return;
    const cached = loadCached(clip);
    if (cached) {
      applyThumb(node, cached);
      return;
    }
    node.classList.add('thumb-loading');
    queue.push({ node, clip, mediaUrl: clip.mediaUrl });
    pump();
  };

  if (typeof IntersectionObserver === 'function') {
    const io = new IntersectionObserver((entries) => {
      for (const entry of entries) {
        if (!entry.isIntersecting) continue;
        io.unobserve(entry.target);
        observe(entry.target);
      }
    }, { rootMargin: '240px 0px' });
    nodes.forEach((node) => io.observe(node));
  } else {
    nodes.forEach(observe);
  }
}
