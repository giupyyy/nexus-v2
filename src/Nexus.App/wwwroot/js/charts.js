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

export function drawLineChart(canvas, seriesList, options = {}) {
  if (!canvas) return;
  const { ctx, w, h } = prepCanvas(canvas);
  const pad = { top: 14, right: 16, bottom: 26, left: 42 };
  const plotW = Math.max(10, w - pad.left - pad.right);
  const plotH = Math.max(10, h - pad.top - pad.bottom);

  const allVals = seriesList.flatMap((s) => s.values.filter((v) => typeof v === 'number' && !Number.isNaN(v)));
  const maxY = options.maxY ?? Math.max(1, ...(allVals.length ? allVals : [1])) * 1.15;
  const unit = options.unit ?? '';
  const labels = options.labels ?? [];

  // Horizontal gridlines
  const gridColor = cssVar('--grid-line', 'rgba(255,255,255,0.055)');
  const axisColor = cssVar('--chart-axis', '#657285');
  ctx.font = '10.5px "Cascadia Mono", Consolas, monospace';
  ctx.textAlign = 'right';
  ctx.textBaseline = 'middle';
  const gridSteps = 4;
  for (let i = 0; i <= gridSteps; i++) {
    const ratio = i / gridSteps;
    const y = pad.top + ratio * plotH;
    ctx.strokeStyle = gridColor;
    ctx.lineWidth = 1;
    ctx.beginPath();
    ctx.moveTo(pad.left, y);
    ctx.lineTo(pad.left + plotW, y);
    ctx.stroke();

    const val = (1 - ratio) * maxY;
    ctx.fillStyle = axisColor;
    ctx.fillText(`${formatAxis(val)}${unit}`, pad.left - 8, y);
  }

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

  const maxY = Math.max(1, ...values.map((v) => v || 0)) * 1.15;
  const gridColor = cssVar('--grid-line', 'rgba(255,255,255,0.055)');
  const axisColor = cssVar('--chart-axis', '#657285');

  ctx.font = '10.5px "Cascadia Mono", Consolas, monospace';
  ctx.textAlign = 'right';
  ctx.textBaseline = 'middle';
  for (let i = 0; i <= 4; i++) {
    const ratio = i / 4;
    const y = pad.top + ratio * plotH;
    ctx.strokeStyle = gridColor;
    ctx.beginPath();
    ctx.moveTo(pad.left, y);
    ctx.lineTo(pad.left + plotW, y);
    ctx.stroke();
    ctx.fillStyle = axisColor;
    ctx.fillText(`${formatAxis((1 - ratio) * maxY)}${unit}`, pad.left - 8, y);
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
  if (v >= 1000) return `${(v / 1000).toFixed(1)}k`;
  if (v >= 10) return Math.round(v).toString();
  return v.toFixed(v % 1 === 0 ? 0 : 1);
}

function hexAlpha(hex, alpha) {
  const clean = hex.replace('#', '');
  if (clean.length !== 6) return hex;
  const r = parseInt(clean.slice(0, 2), 16);
  const g = parseInt(clean.slice(2, 4), 16);
  const b = parseInt(clean.slice(4, 6), 16);
  return `rgba(${r},${g},${b},${alpha})`;
}
