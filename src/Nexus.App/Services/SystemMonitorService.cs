using System.Diagnostics;
using System.IO;
using System.Management;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Nexus.App.Models;

namespace Nexus.App.Services;

/// <summary>
/// Samples real Windows system telemetry (CPU, RAM, GPU 3D engine if exposed,
/// network throughput, disk I/O, drive space, hardware info).
/// Never fabricates unavailable sensors (e.g. CPU/GPU temperature reports null/N/A).
/// </summary>
public sealed class SystemMonitorService : IDisposable
{
    private const int HistoryCapacity = 120;
    private readonly object _lock = new();
    private readonly Queue<SystemSnapshot> _history = new();
    private readonly SystemHardwareInfo _hardware;
    private PerformanceCounter? _cpuCounter;
    private PerformanceCounter? _diskReadCounter;
    private PerformanceCounter? _diskWriteCounter;
    private List<PerformanceCounter> _gpuCounters = new();
    private long _prevNetRecv;
    private long _prevNetSent;
    private long _prevCpuIdle;
    private long _prevCpuTotal;
    private DateTime _prevSampleUtc = DateTime.UtcNow;
    private Timer? _timer;
    private bool _disposed;
    private volatile bool _paused;
    private DateTime _nexusTreeAt = DateTime.MinValue;
    private List<int> _nexusWebViewPids = new();

    public bool IsPaused => _paused;

    public event Action<SystemSnapshot>? SnapshotUpdated;

    public SystemMonitorService()
    {
        _hardware = QueryHardwareInfo();
        InitCounters();
        (_prevNetRecv, _prevNetSent) = ReadTotalNetworkBytes();
        if (GetSystemTimes(out var idle, out var kernel, out var user))
        {
            _prevCpuIdle = idle;
            _prevCpuTotal = kernel + user;
        }
        _prevSampleUtc = DateTime.UtcNow;

        // Seed first real snapshot immediately (no fake values)
        var first = Sample();
        lock (_lock) _history.Enqueue(first);
        _timer = new Timer(_ => OnTick(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
    }

    public List<SystemSnapshot> GetHistory()
    {
        lock (_lock) return _history.ToList();
    }

    public SystemSnapshot GetLatest()
    {
        lock (_lock) return _history.Count > 0 ? _history.Last() : Sample();
    }

    /// <summary>Stops all sampling and releases performance counters while hidden in the tray or while a game runs.</summary>
    public void Pause()
    {
        if (_disposed || _paused) return;
        _paused = true;
        try { _timer?.Dispose(); } catch { }
        _timer = null;
        DisposeCounters();
    }

    /// <summary>Restarts sampling after Pause(). Resets baselines so the first sample is real, then emits it.</summary>
    public void Resume()
    {
        if (_disposed || !_paused) return;
        _paused = false;
        InitCounters();
        (_prevNetRecv, _prevNetSent) = ReadTotalNetworkBytes();
        if (GetSystemTimes(out var idle, out var kernel, out var user))
        {
            _prevCpuIdle = idle;
            _prevCpuTotal = kernel + user;
        }
        _prevSampleUtc = DateTime.UtcNow;
        try
        {
            var first = Sample();
            lock (_lock)
            {
                _history.Enqueue(first);
                while (_history.Count > HistoryCapacity) _history.Dequeue();
            }
            SnapshotUpdated?.Invoke(first);
        }
        catch { }
        _timer = new Timer(_ => OnTick(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
    }

    private void DisposeCounters()
    {
        try { _cpuCounter?.Dispose(); } catch { }
        _cpuCounter = null;
        try { _diskReadCounter?.Dispose(); } catch { }
        try { _diskWriteCounter?.Dispose(); } catch { }
        _diskReadCounter = null;
        _diskWriteCounter = null;
        foreach (var pc in _gpuCounters) { try { pc.Dispose(); } catch { } }
        _gpuCounters.Clear();
    }

    private void OnTick()
    {
        if (_disposed || _paused) return;
        try
        {
            var snap = Sample();
            lock (_lock)
            {
                _history.Enqueue(snap);
                while (_history.Count > HistoryCapacity) _history.Dequeue();
            }
            SnapshotUpdated?.Invoke(snap);
        }
        catch
        {
            // Keep telemetry loop resilient
        }
    }

    private void InitCounters()
    {
        try
        {
            _cpuCounter = new PerformanceCounter("Processor Information", "% Processor Utility", "_Total", true);
            _ = _cpuCounter.NextValue();
        }
        catch
        {
            try
            {
                _cpuCounter = new PerformanceCounter("Processor", "% Processor Time", "_Total", true);
                _ = _cpuCounter.NextValue();
            }
            catch
            {
                _cpuCounter = null;
            }
        }

        try
        {
            _diskReadCounter = new PerformanceCounter("PhysicalDisk", "Disk Read Bytes/sec", "_Total", true);
            _diskWriteCounter = new PerformanceCounter("PhysicalDisk", "Disk Write Bytes/sec", "_Total", true);
            _ = _diskReadCounter.NextValue();
            _ = _diskWriteCounter.NextValue();
        }
        catch
        {
            _diskReadCounter = null;
            _diskWriteCounter = null;
        }

        // Best-effort GPU 3D engine utilization (available natively on Windows 10/11)
        try
        {
            var cat = new PerformanceCounterCategory("GPU Engine");
            var names = cat.GetInstanceNames()
                .Where(n => n.Contains("engtype_3D", StringComparison.OrdinalIgnoreCase))
                .ToList();
            foreach (var name in names)
            {
                try
                {
                    var pc = new PerformanceCounter("GPU Engine", "Utilization Percentage", name, true);
                    _ = pc.NextValue();
                    _gpuCounters.Add(pc);
                }
                catch { }
            }
        }
        catch
        {
            _gpuCounters = new List<PerformanceCounter>();
        }
    }

    private SystemSnapshot Sample()
    {
        var now = DateTime.UtcNow;
        var elapsedSec = Math.Max(0.2, (now - _prevSampleUtc).TotalSeconds);
        _prevSampleUtc = now;

        double? cpu = ReadCpuPercentViaWin32();
        if (!cpu.HasValue && _cpuCounter != null)
        {
            try { cpu = Math.Clamp(Math.Round(_cpuCounter.NextValue(), 1), 0, 100); }
            catch { cpu = null; }
        }

        var (ramTotal, ramUsed, ramPct) = ReadMemoryStatus();

        double? gpu = null;
        if (_gpuCounters.Count > 0)
        {
            try
            {
                double sum = 0;
                foreach (var pc in _gpuCounters)
                {
                    try { sum += pc.NextValue(); } catch { }
                }
                gpu = Math.Clamp(Math.Round(sum, 1), 0, 100);
            }
            catch { gpu = null; }
        }

        var (recv, sent) = ReadTotalNetworkBytes();
        var downKbps = Math.Max(0, Math.Round(((recv - _prevNetRecv) / 1024.0) / elapsedSec, 1));
        var upKbps = Math.Max(0, Math.Round(((sent - _prevNetSent) / 1024.0) / elapsedSec, 1));
        _prevNetRecv = recv;
        _prevNetSent = sent;

        // NEXUS's own memory: main process plus its WebView2 child processes.
        long nexusOwnWs = 0, nexusPrivate = 0, nexusWebView = 0;
        try
        {
            using var self = Process.GetCurrentProcess();
            self.Refresh();
            nexusOwnWs = self.WorkingSet64;
            nexusPrivate = self.PrivateMemorySize64;
        }
        catch { }
        RefreshNexusWebViewTree();
        foreach (var pid in _nexusWebViewPids)
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                p.Refresh();
                nexusWebView += p.WorkingSet64;
            }
            catch { }
        }

        double? diskRead = null;
        double? diskWrite = null;
        try
        {
            if (_diskReadCounter != null) diskRead = Math.Round(_diskReadCounter.NextValue() / 1024.0, 1);
            if (_diskWriteCounter != null) diskWrite = Math.Round(_diskWriteCounter.NextValue() / 1024.0, 1);
        }
        catch { }

        return new SystemSnapshot
        {
            TimestampUtc = now.ToString("O"),
            CpuPercent = cpu,
            RamPercent = ramPct,
            RamUsedBytes = ramUsed,
            RamTotalBytes = ramTotal,
            GpuPercent = gpu,
            CpuTempC = null, // Honest N/A: standard Win32 user-mode APIs don't reliably expose CPU die temp without a kernel driver
            GpuTempC = null,
            NetDownKbps = downKbps,
            NetUpKbps = upKbps,
            DiskReadKbps = diskRead,
            DiskWriteKbps = diskWrite,
            UptimeSeconds = Environment.TickCount64 / 1000,
            Drives = ReadDrives(),
            Hardware = _hardware,
            NexusWorkingSetBytes = nexusOwnWs,
            NexusPrivateBytes = nexusPrivate,
            NexusWebViewBytes = nexusWebView,
            NexusWebViewProcessCount = _nexusWebViewPids.Count,
            NexusTotalBytes = nexusOwnWs + nexusWebView
        };
    }

    /// <summary>Finds WebView2 processes that descend from the current NEXUS process. The process tree is cached for 15 seconds.</summary>
    private void RefreshNexusWebViewTree()
    {
        if ((DateTime.UtcNow - _nexusTreeAt).TotalSeconds < 15) return;
        _nexusTreeAt = DateTime.UtcNow;
        try
        {
            var links = new List<(int Pid, int Parent, string Name)>();
            using var searcher = new ManagementObjectSearcher(
                "SELECT ProcessId, ParentProcessId, Name FROM Win32_Process WHERE Name='msedgewebview2.exe' OR Name='NEXUS.exe'");
            foreach (var obj in searcher.Get())
            {
                try
                {
                    var pid = Convert.ToInt32(obj["ProcessId"]);
                    var ppid = Convert.ToInt32(obj["ParentProcessId"]);
                    var name = obj["Name"]?.ToString() ?? string.Empty;
                    links.Add((pid, ppid, name));
                }
                catch { }
            }
            var children = new List<int>();
            var seen = new HashSet<int> { Environment.ProcessId };
            var queue = new Queue<int>();
            queue.Enqueue(Environment.ProcessId);
            while (queue.Count > 0)
            {
                var parent = queue.Dequeue();
                foreach (var l in links)
                {
                    if (l.Parent != parent || seen.Contains(l.Pid)) continue;
                    seen.Add(l.Pid);
                    queue.Enqueue(l.Pid);
                    if (l.Name.Equals("msedgewebview2.exe", StringComparison.OrdinalIgnoreCase))
                        children.Add(l.Pid);
                }
            }
            _nexusWebViewPids = children;
        }
        catch
        {
            // Keep the previous cache if WMI is unavailable.
        }
    }

    private static (long Total, long Used, double Pct) ReadMemoryStatus()
    {
        var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (GlobalMemoryStatusEx(ref mem) && mem.ullTotalPhys > 0)
        {
            var total = (long)mem.ullTotalPhys;
            var used = (long)(mem.ullTotalPhys - mem.ullAvailPhys);
            var pct = Math.Round((double)used / total * 100.0, 1);
            return (total, used, pct);
        }
        return (0, 0, 0);
    }

    private static (long Recv, long Sent) ReadTotalNetworkBytes()
    {
        long recv = 0, sent = 0;
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                var stats = ni.GetIPv4Statistics();
                recv += stats.BytesReceived;
                sent += stats.BytesSent;
            }
        }
        catch { }
        return (recv, sent);
    }

    private static List<DiskDriveSnapshot> ReadDrives()
    {
        var drives = new List<DiskDriveSnapshot>();
        try
        {
            foreach (var d in DriveInfo.GetDrives())
            {
                if (!d.IsReady || d.DriveType != DriveType.Fixed) continue;
                var total = d.TotalSize;
                var free = d.AvailableFreeSpace;
                var usedPct = total > 0 ? Math.Round((double)(total - free) / total * 100.0, 1) : 0;
                drives.Add(new DiskDriveSnapshot
                {
                    Name = d.Name.TrimEnd('\\'),
                    Label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? "Local Disk" : d.VolumeLabel,
                    TotalBytes = total,
                    FreeBytes = free,
                    UsedPercent = usedPct
                });
            }
        }
        catch { }
        return drives;
    }

    private static SystemHardwareInfo QueryHardwareInfo()
    {
        var (ramTotal, _, _) = ReadMemoryStatus();
        var info = new SystemHardwareInfo
        {
            CpuThreads = Environment.ProcessorCount,
            CpuCores = Environment.ProcessorCount,
            TotalRamBytes = ramTotal,
            OsVersion = Environment.OSVersion.VersionString,
            MachineName = Environment.MachineName
        };

        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Name, NumberOfCores, NumberOfLogicalProcessors FROM Win32_Processor");
            foreach (var obj in searcher.Get())
            {
                info.CpuName = obj["Name"]?.ToString()?.Trim() ?? info.CpuName;
                if (obj["NumberOfCores"] != null) info.CpuCores = Convert.ToInt32(obj["NumberOfCores"]);
                if (obj["NumberOfLogicalProcessors"] != null) info.CpuThreads = Convert.ToInt32(obj["NumberOfLogicalProcessors"]);
                break;
            }
        }
        catch { }

        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Name, AdapterRAM FROM Win32_VideoController");
            foreach (var obj in searcher.Get())
            {
                var name = obj["Name"]?.ToString()?.Trim();
                if (string.IsNullOrWhiteSpace(name)) continue;
                info.GpuName = name;
                long vram = LookupGpuVramFromRegistry(name);
                if (vram <= 0 && obj["AdapterRAM"] != null)
                {
                    // AdapterRAM is a 32-bit value and wraps at 4 GB; use it only as a fallback.
                    vram = Convert.ToInt64(obj["AdapterRAM"]);
                }
                if (vram > 0) info.GpuVramBytes = vram;
                break;
            }
        }
        catch { }

        return info;
    }

    private static long LookupGpuVramFromRegistry(string gpuName)
    {
        try
        {
            long firstFound = 0;
            using var baseKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if (baseKey == null) return 0;
            foreach (var subName in baseKey.GetSubKeyNames())
            {
                if (subName.Length != 4 || !subName.All(char.IsDigit)) continue;
                using var sub = baseKey.OpenSubKey(subName);
                if (sub == null) continue;
                var vram = ReadRegistrySize(sub.GetValue("HardwareInformation.qwMemorySize"));
                if (vram <= 0) continue;
                if (firstFound == 0) firstFound = vram;
                var desc = sub.GetValue("DriverDesc")?.ToString();
                if (!string.IsNullOrWhiteSpace(desc) && desc.Trim().Equals(gpuName, StringComparison.OrdinalIgnoreCase))
                    return vram;
            }
            return firstFound;
        }
        catch { return 0; }
    }

    private static long ReadRegistrySize(object? value)
    {
        try
        {
            if (value is long l) return l;
            if (value is int i) return i;
            if (value is uint u) return u;
            if (value is byte[] bytes && bytes.Length >= 8) return BitConverter.ToInt64(bytes, 0);
            return value == null ? 0 : Convert.ToInt64(value);
        }
        catch { return 0; }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    private double? ReadCpuPercentViaWin32()
    {
        if (!GetSystemTimes(out var idle, out var kernel, out var user))
            return null;

        var total = kernel + user; // kernel time includes idle time
        if (_prevCpuTotal > 0 && total > _prevCpuTotal)
        {
            var deltaTotal = total - _prevCpuTotal;
            var deltaIdle = idle - _prevCpuIdle;
            _prevCpuIdle = idle;
            _prevCpuTotal = total;
            return Math.Clamp(Math.Round(100.0 * (1.0 - (double)deltaIdle / deltaTotal), 1), 0, 100);
        }

        _prevCpuIdle = idle;
        _prevCpuTotal = total;
        return null;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out long lpIdleTime, out long lpKernelTime, out long lpUserTime);

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _timer?.Dispose(); } catch { }
        _timer = null;
        DisposeCounters();
    }
}
