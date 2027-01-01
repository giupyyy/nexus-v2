// Crisp high-DPI HTML5 Canvas charts — zero external CDN libraries

function cssVar(name, fallback) {
  try {
    return getComputedStyle(document.documentElement).getPropertyValue(name).trim() || fallback;
  } catch {
    return fallback;
  }
}

function prepCanvas(canvas) {
  const rect = canvas.getBoundingClientRect();
  const w = Math.max(1, Math.floor(rect.width));
  const h = Math.max(1, Math.floor(rect.height));
  const dpr = window.devicePixelRatio || 1;
  if (canvas.width !== w * dpr || canvas.height !== h * dpr) {
    canvas.width = w * dpr;
    canvas.height = h * dpr;
  }
  const ctx = canvas.getContext('2d');
  ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
  ctx.clearRect(0, 0, w, h);
  return { ctx, w, h };
}

export function drawSparkline(canvas, values, color = cssVar('--accent-2', '#22D3EE'), maxVal = 100) {
  if (!canvas) return;
  const { ctx, w, h } = prepCanvas(canvas);
  const clean = values.map((v) => (typeof v === 'number' && !Number.isNaN(v) ? v : null));
  const nonNull = clean.filter((v) => v !== null);
  if (nonNull.length < 2) {
    ctx.strokeStyle = cssVar('--border-default', 'rgba(255,255,255,0.08)');
    ctx.lineWidth = 1;
    ctx.beginPath();
    ctx.moveTo(0, h - 6);
    ctx.lineTo(w, h - 6);
    ctx.stroke();
    return;
  }

  const peak = maxVal === 'auto' ? Math.max(1, ...nonNull) * 1.15 : maxVal;
  const padY = 4;
  const step = clean.length > 1 ? w / (clean.length - 1) : w;

  const points = [];
  clean.forEach((v, i) => {
    if (v === null) return;
    const x = i * step;
    const y = padY + (1 - Math.min(1, Math.max(0, v / peak))) * (h - padY * 2);
    points.push({ x, y });
  });

  if (points.length < 2) return;

  const grad = ctx.createLinearGradient(0, 0, 0, h);
  grad.addColorStop(0, hexAlpha(color, 0.28));
  grad.addColorStop(1, hexAlpha(color, 0.0));

  ctx.beginPath();
  ctx.moveTo(points[0].x, h);
  points.forEach((p) => ctx.lineTo(p.x, p.y));
  ctx.lineTo(points[points.length - 1].x, h);
  ctx.closePath();
  ctx.fillStyle = grad;
  ctx.fill();

  ctx.beginPath();
  points.forEach((p, idx) => (idx === 0 ? ctx.moveTo(p.x, p.y) : ctx.lineTo(p.x, p.y)));
  ctx.strokeStyle = color;
  ctx.lineWidth = 1.7;
  ctx.lineJoin = 'round';
  ctx.stroke();

  const last = points[points.length - 1];
  ctx.beginPath();
  ctx.arc(last.x - 1, last.y, 2.5, 0, Math.PI * 2);
  ctx.fillStyle = color;
  ctx.fill();
}

// Pick axis ticks that are easy to read (1, 2, 2.5 or 5 times a power of ten).
// Whole-number data (kills, placements, counts) never gets fractional ticks.
function niceStep(rawStep, integerOnly = false) {
  const safe = Math.max(rawStep, 1e-9);
  const exp = Math.floor(Math.log10(safe));
  const fraction = safe / Math.pow(10, exp);
  const candidates = integerOnly ? [1, 2, 5, 10] : [1, 2, 2.5, 5, 10];
  const nice = candidates.find((c) => fraction <= c + 1e-9) ?? 10;
  const step = nice * Math.pow(10, exp);
  if (integerOnly && step < 1) return 1;
  return step;
}

function axisScale(maxValue, { steps = 4, integerOnly = false, headroom = 1.08 } = {}) {
  const target = Math.max(maxValue * headroom, integerOnly ? 1 : 1e-9);
  const step = niceStep(target / steps, integerOnly);
  const count = Math.max(1, Math.ceil(target / step - 1e-9));
  return { max: step * count, step, count };
}

export function drawLineChart(canvas, seriesList, options = {}) {
  if (!canvas) return;
  const { ctx, w, h } = prepCanvas(canvas);
  const pad = { top: 14, right: 16, bottom: 26, left: 42 };
  const plotW = Math.max(10, w - pad.left - pad.right);
  const plotH = Math.max(10, h - pad.top - pad.bottom);

  const allVals = seriesList.flatMap((s) => s.values.filter((v) => typeof v === 'number' && !Number.isNaN(v)));
  const unit = options.unit ?? '';
  const labels = options.labels ?? [];
  let maxY = options.maxY;
  let ticks;
  if (typeof maxY === 'number' && maxY > 0) {
    ticks = Array.from({ length: 5 }, (_, i) => (i / 4) * maxY);
  } else {
    const integerOnly = options.integer ?? allVals.every((v) => Number.isInteger(v));
    const scale = axisScale(Math.max(0, ...allVals), { steps: 4, integerOnly });
    maxY = scale.max;
    ticks = Array.from({ length: scale.count + 1 }, (_, i) => i * scale.step);
  }

  // Horizontal gridlines
  const gridColor = cssVar('--grid-line', 'rgba(255,255,255,0.055)');
  const axisColor = cssVar('--chart-axis', '#657285');
  ctx.font = '10.5px "Cascadia Mono", Consolas, monospace';
  ctx.textAlign = 'right';
  ctx.textBaseline = 'middle';
  ticks.forEach((val) => {
    const y = pad.top + (1 - val / maxY) * plotH;
    ctx.strokeStyle = gridColor;
    ctx.lineWidth = 1;
    ctx.beginPath();
    ctx.moveTo(pad.left, y);
    ctx.lineTo(pad.left + plotW, y);
    ctx.stroke();
    ctx.fillStyle = axisColor;
    ctx.fillText(`${formatAxis(val)}${unit}`, pad.left - 8, y);
  });

  // X labels
  if (labels.length > 0) {
    ctx.textAlign = 'center';
    ctx.textBaseline = 'top';
    const maxLabels = Math.min(8, labels.length);
    const stride = Math.max(1, Math.ceil(labels.length / maxLabels));
    labels.forEach((lbl, idx) => {
      if (idx % stride !== 0 && idx !== labels.length - 1) return;
      const x = pad.left + (labels.length > 1 ? (idx / (labels.length - 1)) * plotW : plotW / 2);
      ctx.fillStyle = axisColor;
      ctx.fillText(lbl, x, pad.top + plotH + 8);
    });
  }

  // Draw each series
  seriesList.forEach((series) => {
    const vals = series.values;
    if (!vals || vals.length === 0) return;
    const pts = [];
    vals.forEach((v, i) => {
      if (typeof v !== 'number' || Number.isNaN(v)) return;
      const x = pad.left + (vals.length > 1 ? (i / (vals.length - 1)) * plotW : plotW / 2);
      const y = pad.top + (1 - Math.min(1, Math.max(0, v / maxY))) * plotH;
      pts.push({ x, y });
    });
    if (pts.length === 0) return;

    if (series.fill && pts.length > 1) {
      const grad = ctx.createLinearGradient(0, pad.top, 0, pad.top + plotH);
      grad.addColorStop(0, hexAlpha(series.color, 0.24));
      grad.addColorStop(1, hexAlpha(series.color, 0.0));
      ctx.beginPath();
      ctx.moveTo(pts[0].x, pad.top + plotH);
      pts.forEach((p) => ctx.lineTo(p.x, p.y));
      ctx.lineTo(pts[pts.length - 1].x, pad.top + plotH);
      ctx.closePath();
      ctx.fillStyle = grad;
      ctx.fill();
    }

    ctx.beginPath();
    pts.forEach((p, idx) => (idx === 0 ? ctx.moveTo(p.x, p.y) : ctx.lineTo(p.x, p.y)));
    ctx.strokeStyle = series.color;
    ctx.lineWidth = series.width ?? 2;
    ctx.lineJoin = 'round';
    ctx.stroke();

    if (series.dots) {
      pts.forEach((p) => {
        ctx.beginPath();
        ctx.arc(p.x, p.y, 3, 0, Math.PI * 2);
        ctx.fillStyle = cssVar('--bg-base', '#090B0E');
        ctx.fill();
        ctx.lineWidth = 1.8;
        ctx.strokeStyle = series.color;
        ctx.stroke();
      });
    }
  });
}

export function drawBarChart(canvas, labels, values, color = cssVar('--accent', '#C8F135'), unit = '') {
  if (!canvas) return;
  const { ctx, w, h } = prepCanvas(canvas);
  const pad = { top: 16, right: 14, bottom: 28, left: 38 };
  const plotW = Math.max(10, w - pad.left - pad.right);
  const plotH = Math.max(10, h - pad.top - pad.bottom);

  const integerOnly = values.every((v) => Number.isInteger(v || 0));
  const scale = axisScale(Math.max(0, ...values.map((v) => v || 0)), { steps: 4, integerOnly });
  const maxY = scale.max;
  const gridColor = cssVar('--grid-line', 'rgba(255,255,255,0.055)');
  const axisColor = cssVar('--chart-axis', '#657285');

  ctx.font = '10.5px "Cascadia Mono", Consolas, monospace';
  ctx.textAlign = 'right';
  ctx.textBaseline = 'middle';
  for (let i = 0; i <= scale.count; i++) {
    const val = i * scale.step;
    const y = pad.top + (1 - val / maxY) * plotH;
    ctx.strokeStyle = gridColor;
    ctx.beginPath();
    ctx.moveTo(pad.left, y);
    ctx.lineTo(pad.left + plotW, y);
    ctx.stroke();
    ctx.fillStyle = axisColor;
    ctx.fillText(`${formatAxis(val)}${unit}`, pad.left - 8, y);
  }

  if (values.length === 0) return;

  const slotW = plotW / values.length;
  const barW = Math.max(6, Math.min(34, slotW * 0.62));

  values.forEach((v, idx) => {
    const val = Math.max(0, v || 0);
    const barH = (val / maxY) * plotH;
    const x = pad.left + idx * slotW + (slotW - barW) / 2;
    const y = pad.top + plotH - barH;

    const grad = ctx.createLinearGradient(0, y, 0, pad.top + plotH);
    grad.addColorStop(0, color);
    grad.addColorStop(1, hexAlpha(color, 0.35));

    roundTopRect(ctx, x, y, barW, barH, 4);
    ctx.fillStyle = grad;
    ctx.fill();

    if (labels.length <= 16 || idx % Math.ceil(labels.length / 12) === 0) {
      ctx.fillStyle = axisColor;
      ctx.textAlign = 'center';
      ctx.textBaseline = 'top';
      ctx.fillText(labels[idx] || '', x + barW / 2, pad.top + plotH + 8);
    }
  });
}

function roundTopRect(ctx, x, y, w, h, r) {
  const rad = Math.min(r, w / 2, h);
  ctx.beginPath();
  ctx.moveTo(x, y + h);
  ctx.lineTo(x, y + rad);
  ctx.quadraticCurveTo(x, y, x + rad, y);
  ctx.lineTo(x + w - rad, y);
  ctx.quadraticCurveTo(x + w, y, x + w, y + rad);
  ctx.lineTo(x + w, y + h);
  ctx.closePath();
}

function formatAxis(v) {
  if (!Number.isFinite(v)) return '0';
  const rounded = Math.round(v);
  const isInt = Math.abs(v - rounded) < 1e-9;
  if (v >= 1000) {
    const k = v / 1000;
    return `${Math.abs(k - Math.round(k)) < 1e-9 ? Math.round(k) : k.toFixed(1)}k`;
  }
  if (isInt) return String(rounded);
  return v >= 10 ? String(rounded) : v.toFixed(1);
}

function hexAlpha(hex, alpha) {
  const clean = hex.replace('#', '');
  if (clean.length !== 6) return hex;
  const r = parseInt(clean.slice(0, 2), 16);
  const g = parseInt(clean.slice(2, 4), 16);
  const b = parseInt(clean.slice(4, 6), 16);
  return `rgba(${r},${g},${b},${alpha})`;
}
