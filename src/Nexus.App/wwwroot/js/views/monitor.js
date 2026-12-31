import { on } from '../bridge.js';
import { icon } from '../icons.js';
import { drawLineChart } from '../charts.js';
import { esc, fmtBytes, fmtKbps, fmtDuration } from '../ui.js';
import { accentColor, accent2Color, cssVar } from '../customization.js';

export async function renderMonitor(root, ctx) {
  root.innerHTML = `
    <div class="stack-16">
      <div class="notice-bar">
        ${icon('info', 16)}
        <span>All telemetry is sampled live from Windows APIs &amp; Performance Counters (1 Hz, 120s window). CPU/GPU die temperatures report <strong>N/A</strong> because standard user-mode Windows APIs do not expose them reliably without a kernel sensor driver.</span>
      </div>

      <!-- Hardware Overview Strip -->
      <section class="card card-tight">
        <div class="form-grid-4">
          <div>
            <div style="font-size:10.5px;color:var(--text-muted);text-transform:uppercase;letter-spacing:0.06em">Processor</div>
            <div style="font-weight:600;margin-top:2px" id="mon-cpu-name">—</div>
            <div style="font-size:11px;color:var(--text-muted)" id="mon-cpu-cores">—</div>
          </div>
          <div>
            <div style="font-size:10.5px;color:var(--text-muted);text-transform:uppercase;letter-spacing:0.06em">Graphics</div>
            <div style="font-weight:600;margin-top:2px" id="mon-gpu-name">—</div>
            <div style="font-size:11px;color:var(--text-muted)" id="mon-gpu-vram">—</div>
          </div>
          <div>
            <div style="font-size:10.5px;color:var(--text-muted);text-transform:uppercase;letter-spacing:0.06em">Installed RAM</div>
            <div style="font-weight:600;margin-top:2px" id="mon-ram-total">—</div>
            <div style="font-size:11px;color:var(--text-muted)" id="mon-os">—</div>
          </div>
          <div>
            <div style="font-size:10.5px;color:var(--text-muted);text-transform:uppercase;letter-spacing:0.06em">System Uptime</div>
            <div class="mono" style="font-weight:600;margin-top:2px" id="mon-uptime">—</div>
            <div style="font-size:11px;color:var(--text-muted)" id="mon-host">—</div>
          </div>
        </div>
      </section>

      <!-- Live Graphs -->
      <section class="grid-12">
        <div class="card col-span-6">
          <div class="card-header">
            <div class="card-title">${icon('cpu', 15)}<span>CPU &amp; GPU 3D Utilization</span></div>
            <div class="row" style="gap:8px">
              <span class="badge badge-cyan" id="mon-cpu-pct">CPU —</span>
              <span class="badge" style="color:var(--violet)" id="mon-gpu-pct">GPU —</span>
            </div>
          </div>
          <div class="chart-box"><canvas class="chart-canvas" id="mon-chart-cpu"></canvas></div>
        </div>

        <div class="card col-span-6">
          <div class="card-header">
            <div class="card-title">${icon('monitor', 15)}<span>Memory Utilization</span></div>
            <span class="badge badge-volt" id="mon-ram-pct">—</span>
          </div>
          <div class="chart-box"><canvas class="chart-canvas" id="mon-chart-ram"></canvas></div>
        </div>

        <div class="card col-span-6">
          <div class="card-header">
            <div class="card-title">${icon('wifi', 15)}<span>Network Throughput (KB/s)</span></div>
            <div class="row" style="gap:8px">
              <span class="badge badge-cyan" id="mon-net-down">↓ —</span>
              <span class="badge" id="mon-net-up">↑ —</span>
            </div>
          </div>
          <div class="chart-box short"><canvas class="chart-canvas" id="mon-chart-net"></canvas></div>
        </div>

        <div class="card col-span-6">
          <div class="card-header">
            <div class="card-title">${icon('hardDrive', 15)}<span>Disk I/O Throughput (KB/s)</span></div>
            <div class="row" style="gap:8px">
              <span class="badge" id="mon-disk-r">R —</span>
              <span class="badge" id="mon-disk-w">W —</span>
            </div>
          </div>
          <div class="chart-box short"><canvas class="chart-canvas" id="mon-chart-disk"></canvas></div>
        </div>
      </section>

      <!-- NEXUS's own memory -->
      <section class="card">
        <div class="card-header">
          <div class="card-title">${icon('cpu', 15)}<span>NEXUS Memory</span></div>
          <span class="badge badge-cyan" id="mon-nexus-total">—</span>
        </div>
        <div class="form-grid-4">
          <div>
            <div style="font-size:10.5px;color:var(--text-muted);text-transform:uppercase;letter-spacing:0.06em">NEXUS App Process</div>
            <div class="mono" style="font-weight:600;margin-top:2px" id="mon-nexus-app">—</div>
            <div style="font-size:11px;color:var(--text-muted)" id="mon-nexus-private">—</div>
          </div>
          <div>
            <div style="font-size:10.5px;color:var(--text-muted);text-transform:uppercase;letter-spacing:0.06em">WebView2 UI Processes</div>
            <div class="mono" style="font-weight:600;margin-top:2px" id="mon-nexus-wv">—</div>
            <div style="font-size:11px;color:var(--text-muted)" id="mon-nexus-wv-count">—</div>
          </div>
          <div>
            <div style="font-size:10.5px;color:var(--text-muted);text-transform:uppercase;letter-spacing:0.06em">NEXUS Total</div>
            <div class="mono" style="font-weight:600;margin-top:2px;color:var(--accent)" id="mon-nexus-line">—</div>
            <div style="font-size:11px;color:var(--text-muted)">App + WebView2 working set</div>
          </div>
          <div>
            <div style="font-size:10.5px;color:var(--text-muted);text-transform:uppercase;letter-spacing:0.06em">When in the Tray</div>
            <div style="font-weight:600;margin-top:2px">0 WebView2 processes</div>
            <div style="font-size:11px;color:var(--text-muted)">The window and WebView2 close when hidden in the tray.</div>
          </div>
        </div>
      </section>

      <!-- Storage Drives -->
      <section class="card">
        <div class="card-header">
          <div class="card-title">${icon('hardDrive', 15)}<span>Fixed Storage Drives</span></div>
        </div>
        <div id="mon-drives" class="grid-12"></div>
      </section>
    </div>
  `;

  const update = () => {
    const hist = ctx.appState.sysHistory || [];
    const latest = hist[hist.length - 1];
    if (!latest) return;

    const hw = latest.hardware || {};
    root.querySelector('#mon-cpu-name').textContent = hw.cpuName || 'Unknown CPU';
    root.querySelector('#mon-cpu-cores').textContent = `${hw.cpuCores || '?'} cores · ${hw.cpuThreads || '?'} threads · Temp: N/A`;
    root.querySelector('#mon-gpu-name').textContent = hw.gpuName || 'Unknown GPU';
    root.querySelector('#mon-gpu-vram').textContent = hw.gpuVramBytes ? `${fmtBytes(hw.gpuVramBytes)} VRAM · Temp: N/A` : 'Temp: N/A';
    root.querySelector('#mon-ram-total').textContent = fmtBytes(latest.ramTotalBytes);
    root.querySelector('#mon-os').textContent = hw.osVersion || 'Windows';
    root.querySelector('#mon-uptime').textContent = fmtDuration(latest.uptimeSeconds);
    root.querySelector('#mon-host').textContent = hw.machineName || '';
    const nxTotal = Number(latest.nexusTotalBytes || 0);
    root.querySelector('#mon-nexus-total').textContent = nxTotal > 0 ? fmtBytes(nxTotal) : '—';
    root.querySelector('#mon-nexus-app').textContent = fmtBytes(latest.nexusWorkingSetBytes || 0);
    root.querySelector('#mon-nexus-private').textContent = `Private ${fmtBytes(latest.nexusPrivateBytes || 0)}`;
    root.querySelector('#mon-nexus-wv').textContent = fmtBytes(latest.nexusWebViewBytes || 0);
    root.querySelector('#mon-nexus-wv-count').textContent = `${latest.nexusWebViewProcessCount || 0} process${latest.nexusWebViewProcessCount === 1 ? '' : 'es'}`;
    root.querySelector('#mon-nexus-line').textContent = nxTotal > 0 ? fmtBytes(nxTotal) : '—';

    root.querySelector('#mon-cpu-pct').textContent = `CPU ${latest.cpuPercent !== null && latest.cpuPercent !== undefined ? `${latest.cpuPercent.toFixed(1)}%` : 'N/A'}`;
    root.querySelector('#mon-gpu-pct').textContent = `GPU ${latest.gpuPercent !== null && latest.gpuPercent !== undefined ? `${latest.gpuPercent.toFixed(1)}%` : 'N/A'}`;
    root.querySelector('#mon-ram-pct').textContent = `${fmtBytes(latest.ramUsedBytes)} (${latest.ramPercent.toFixed(1)}%)`;
    root.querySelector('#mon-net-down').textContent = `↓ ${fmtKbps(latest.netDownKbps)}`;
    root.querySelector('#mon-net-up').textContent = `↑ ${fmtKbps(latest.netUpKbps)}`;
    root.querySelector('#mon-disk-r').textContent = latest.diskReadKbps !== null && latest.diskReadKbps !== undefined ? `R ${fmtKbps(latest.diskReadKbps)}` : 'R N/A';
    root.querySelector('#mon-disk-w').textContent = latest.diskWriteKbps !== null && latest.diskWriteKbps !== undefined ? `W ${fmtKbps(latest.diskWriteKbps)}` : 'W N/A';

    drawLineChart(root.querySelector('#mon-chart-cpu'), [
      { color: accent2Color(), fill: true, values: hist.map((x) => x.cpuPercent) },
      { color: cssVar('--violet', '#A78BFA'), fill: false, width: 1.6, values: hist.map((x) => x.gpuPercent) }
    ], { maxY: 100, unit: '%' });

    drawLineChart(root.querySelector('#mon-chart-ram'), [
      { color: accentColor(), fill: true, values: hist.map((x) => x.ramPercent) }
    ], { maxY: 100, unit: '%' });

    drawLineChart(root.querySelector('#mon-chart-net'), [
      { color: accent2Color(), fill: true, values: hist.map((x) => x.netDownKbps) },
      { color: cssVar('--info', '#60A5FA'), fill: false, width: 1.5, values: hist.map((x) => x.netUpKbps) }
    ]);

    drawLineChart(root.querySelector('#mon-chart-disk'), [
      { color: cssVar('--ok', '#34D399'), fill: true, values: hist.map((x) => x.diskReadKbps) },
      { color: cssVar('--warn', '#F59E0B'), fill: false, width: 1.5, values: hist.map((x) => x.diskWriteKbps) }
    ]);

    const drivesEl = root.querySelector('#mon-drives');
    drivesEl.innerHTML = (latest.drives || []).map((d) => {
      const cls = d.usedPercent >= 90 ? 'danger' : d.usedPercent >= 75 ? 'warn' : '';
      return `
        <div class="col-span-4 inline-list-row" style="flex-direction:column;align-items:stretch;gap:8px">
          <div class="row-between">
            <span style="font-weight:700">${esc(d.name)} <span style="font-weight:400;color:var(--text-muted)">${esc(d.label)}</span></span>
            <span class="mono" style="font-size:12px">${d.usedPercent.toFixed(1)}%</span>
          </div>
          <div class="bar-track"><div class="bar-fill ${cls}" style="width:${Math.min(100, d.usedPercent)}%"></div></div>
          <div style="font-size:11px;color:var(--text-muted)">${fmtBytes(d.freeBytes)} free of ${fmtBytes(d.totalBytes)}</div>
        </div>
      `;
    }).join('');
  };

  update();
  const unsub = on('system:snapshot', update);
  return () => unsub();
}
