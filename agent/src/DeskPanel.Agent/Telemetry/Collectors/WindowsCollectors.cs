using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace DeskPanel.Agent.Telemetry.Collectors;

public sealed class CpuCollector : MetricCollectorBase
{
    private ulong _prevIdle;
    private ulong _prevKernel;
    private ulong _prevUser;

    public override string CollectorId => "cpu";
    public override IReadOnlyCollection<string> MetricIds { get; } = ["cpu.total"];

    protected override IReadOnlyList<MetricSample> SampleCore()
    {
        double percent = 0;
        if (OperatingSystem.IsWindows() && Native.GetSystemTimes(out var idle, out var kernel, out var user))
        {
            var idleTicks = idle.ToUInt64();
            var kernelTicks = kernel.ToUInt64();
            var userTicks = user.ToUInt64();
            var idleDelta = idleTicks - _prevIdle;
            var totalDelta = (kernelTicks - _prevKernel) + (userTicks - _prevUser);
            if (_prevKernel != 0 && totalDelta > 0)
            {
                percent = Math.Clamp(100.0 * (1.0 - (double)idleDelta / totalDelta), 0, 100);
            }

            _prevIdle = idleTicks;
            _prevKernel = kernelTicks;
            _prevUser = userTicks;
        }

        return
        [
            new MetricSample
            {
                Id = "cpu.total",
                Kind = "percent",
                Value = Math.Round(percent, 1),
                Unit = "%",
                Min = 0,
                Max = 100
            }
        ];
    }
}

public sealed class MemoryCollector : MetricCollectorBase
{
    public override string CollectorId => "ram";
    public override IReadOnlyCollection<string> MetricIds { get; } = ["ram.percent", "ram.used"];

    protected override IReadOnlyList<MetricSample> SampleCore()
    {
        double percent = 0;
        ulong used = 0;
        if (OperatingSystem.IsWindows())
        {
            var status = new Native.MemoryStatusEx { Length = (uint)Marshal.SizeOf<Native.MemoryStatusEx>() };
            if (Native.GlobalMemoryStatusEx(ref status) && status.TotalPhys > 0)
            {
                used = status.TotalPhys - status.AvailPhys;
                percent = 100.0 * used / status.TotalPhys;
            }
        }

        return
        [
            new MetricSample { Id = "ram.percent", Kind = "percent", Value = Math.Round(percent, 1), Unit = "%", Min = 0, Max = 100 },
            new MetricSample { Id = "ram.used", Kind = "bytes", Value = used, Unit = "B" }
        ];
    }
}

public sealed class UptimeCollector : MetricCollectorBase
{
    public override string CollectorId => "uptime";
    public override IReadOnlyCollection<string> MetricIds { get; } = ["uptime.seconds"];

    protected override IReadOnlyList<MetricSample> SampleCore()
    {
        long seconds;
        if (OperatingSystem.IsWindows())
        {
            seconds = (long)(Native.GetTickCount64() / 1000UL);
        }
        else if (OperatingSystem.IsLinux() && File.Exists("/proc/uptime"))
        {
            var text = File.ReadAllText("/proc/uptime").Split(' ')[0];
            seconds = (long)double.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
        }
        else
        {
            seconds = Environment.TickCount64 / 1000;
        }

        return [new MetricSample { Id = "uptime.seconds", Kind = "seconds", Value = seconds, Unit = "s" }];
    }
}

public sealed class NetworkCollector : MetricCollectorBase
{
    private long _prevRx;
    private long _prevTx;
    private long _prevTs;

    public override string CollectorId => "network";
    public override IReadOnlyCollection<string> MetricIds { get; } = ["net.rx", "net.tx"];

    protected override IReadOnlyList<MetricSample> SampleCore()
    {
        long rx = 0;
        long tx = 0;
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up ||
                nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel ||
                Discovery.NetworkAddresses.IsVirtualAdapter(nic.Name, nic.Description))
            {
                continue;
            }

            var stats = nic.GetIPStatistics();
            rx += stats.BytesReceived;
            tx += stats.BytesSent;
        }

        var now = Environment.TickCount64;
        double rxRate = 0;
        double txRate = 0;
        if (_prevTs != 0)
        {
            var dt = Math.Max(1, now - _prevTs) / 1000.0;
            rxRate = Math.Max(0, rx - _prevRx) / dt;
            txRate = Math.Max(0, tx - _prevTx) / dt;
        }

        _prevRx = rx;
        _prevTx = tx;
        _prevTs = now;

        return
        [
            new MetricSample { Id = "net.rx", Kind = "bytesPerSecond", Value = Math.Round(rxRate, 0), Unit = "B/s" },
            new MetricSample { Id = "net.tx", Kind = "bytesPerSecond", Value = Math.Round(txRate, 0), Unit = "B/s" }
        ];
    }
}

public sealed class DiskCollector : MetricCollectorBase
{
    private readonly IReadOnlyList<(string MetricId, string Root)> _drives;

    public DiskCollector()
    {
        var system = Path.GetPathRoot(Environment.SystemDirectory) ?? "/";
        var drives = new List<(string, string)> { ("disk.percent", system) };
        if (OperatingSystem.IsWindows())
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                if (drive.DriveType == DriveType.Fixed && drive.Name.Length >= 1 && char.IsAsciiLetter(drive.Name[0]))
                {
                    drives.Add(($"disk.{char.ToLowerInvariant(drive.Name[0])}.percent", drive.Name));
                }
            }
        }

        _drives = drives;
        MetricIds = drives.Select(d => d.Item1).Distinct().ToArray();
    }

    public override string CollectorId => "disk";
    public override IReadOnlyCollection<string> MetricIds { get; }

    protected override IReadOnlyList<MetricSample> SampleCore() =>
        _drives.Select(d => new MetricSample
        {
            Id = d.MetricId,
            Kind = "percent",
            Value = UsedPercent(d.Root),
            Unit = "%",
            Min = 0,
            Max = 100,
            Available = UsedPercent(d.Root) is not null
        }).ToList();

    private static double? UsedPercent(string root)
    {
        try
        {
            var drive = new DriveInfo(root);
            return drive.IsReady && drive.TotalSize > 0
                ? Math.Round(100.0 * (drive.TotalSize - drive.AvailableFreeSpace) / drive.TotalSize, 1)
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}

public sealed class GpuCollector : MetricCollectorBase
{
    private static readonly TimeSpan InstanceRefresh = TimeSpan.FromSeconds(15);
    private Dictionary<string, PerformanceCounter>? _counters;
    private DateTime _instancesReadAt = DateTime.MinValue;

    public override string CollectorId => "gpu";
    public override IReadOnlyCollection<string> MetricIds { get; } = ["gpu.load", "gpu.temp", "gpu.power"];

    protected override IReadOnlyList<MetricSample> SampleCore()
    {
        // Single OS counter source. Temperature and power stay unavailable unless a later
        // dedicated provider is selected; they are never double-polled with a second API.
        double? load = null;
        if (OperatingSystem.IsWindows())
        {
            load = TryReadGpuEngineLoad();
        }

        return
        [
            new MetricSample { Id = "gpu.load", Kind = "percent", Value = load is null ? null : Math.Round(load.Value, 1), Unit = "%", Min = 0, Max = 100, Available = load is not null },
            new MetricSample { Id = "gpu.temp", Kind = "celsius", Value = null, Unit = "C", Available = false },
            new MetricSample { Id = "gpu.power", Kind = "watts", Value = null, Unit = "W", Available = false }
        ];
    }

    /// <summary>
    /// Sums the 3D engine utilisation of every process. Counters stay open between ticks because a rate
    /// counter's first reading is always 0; the instance list is refreshed every 15 seconds.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private double? TryReadGpuEngineLoad()
    {
        try
        {
            if (DateTime.UtcNow - _instancesReadAt > InstanceRefresh)
            {
                RefreshInstances();
            }

            if (_counters is null || _counters.Count == 0)
            {
                return null;
            }

            double total = 0;
            foreach (var (instance, counter) in _counters.ToArray())
            {
                try
                {
                    total += counter.NextValue();
                }
                catch (InvalidOperationException)
                {
                    counter.Dispose();
                    _counters.Remove(instance);
                }
            }

            return Math.Clamp(total, 0, 100);
        }
        catch (Exception)
        {
            return null;
        }
    }

    [SupportedOSPlatform("windows")]
    private void RefreshInstances()
    {
        _instancesReadAt = DateTime.UtcNow;
        _counters ??= new Dictionary<string, PerformanceCounter>(StringComparer.Ordinal);
        if (!PerformanceCounterCategory.Exists("GPU Engine"))
        {
            return;
        }

        var current = new PerformanceCounterCategory("GPU Engine").GetInstanceNames()
            .Where(name => name.Contains("engtype_3D", StringComparison.OrdinalIgnoreCase))
            .ToHashSet(StringComparer.Ordinal);
        foreach (var gone in _counters.Keys.Where(name => !current.Contains(name)).ToArray())
        {
            _counters[gone].Dispose();
            _counters.Remove(gone);
        }

        foreach (var name in current.Where(name => !_counters.ContainsKey(name)))
        {
            var counter = new PerformanceCounter("GPU Engine", "Utilization Percentage", name, readOnly: true);
            counter.NextValue();
            _counters[name] = counter;
        }
    }
}

public sealed class ProcessCollector : MetricCollectorBase
{
    private const int Top = 8;
    private readonly Dictionary<int, (TimeSpan Cpu, DateTime Start)> _prevCpu = new();
    private DateTime _prevSample = DateTime.MinValue;
    private List<ProcessEntry> _all = [];

    public override string CollectorId => "processes";
    public override IReadOnlyCollection<string> MetricIds { get; } = ["processes.cpu", "processes.ram"];

    /// <summary>Top processes from the last sample, by CPU or by memory ("ram").</summary>
    public ProcessFrame? Frame(string sort)
    {
        if (_prevSample == DateTime.MinValue)
        {
            return null;
        }

        var ordered = sort == "ram"
            ? _all.OrderByDescending(e => e.RamBytes)
            : _all.OrderByDescending(e => e.CpuPercent).ThenByDescending(e => e.RamBytes);
        return new ProcessFrame { Sort = sort == "ram" ? "ram" : "cpu", Processes = ordered.Take(Top).ToList() };
    }

    public ProcessFrame? LastFrame => Frame("cpu");

    protected override IReadOnlyList<MetricSample> SampleCore()
    {
        var now = DateTime.UtcNow;
        var elapsed = _prevSample == DateTime.MinValue ? 1 : Math.Max(0.2, (now - _prevSample).TotalSeconds);
        var entries = new List<ProcessEntry>();
        var seen = new HashSet<int>();
        foreach (var process in Process.GetProcesses())
        {
            try
            {
                var entry = new ProcessEntry { Pid = process.Id, Name = process.ProcessName };
                try
                {
                    entry.RamBytes = process.WorkingSet64;
                }
                catch (Exception)
                {
                }

                try
                {
                    var cpu = process.TotalProcessorTime;
                    var start = process.StartTime;
                    if (_prevCpu.TryGetValue(process.Id, out var prev) && prev.Start == start)
                    {
                        entry.CpuPercent = Math.Round(Math.Max(0, (cpu - prev.Cpu).TotalSeconds / elapsed / Environment.ProcessorCount * 100.0), 1);
                    }

                    _prevCpu[process.Id] = (cpu, start);
                    seen.Add(process.Id);
                }
                catch (Exception)
                {
                    // Elevated or protected processes hide CPU time from a normal user; they still show by memory.
                }

                entries.Add(entry);
            }
            catch (Exception)
            {
            }
            finally
            {
                process.Dispose();
            }
        }

        foreach (var pid in _prevCpu.Keys.Where(pid => !seen.Contains(pid)).ToArray())
        {
            _prevCpu.Remove(pid);
        }

        _prevSample = now;
        _all = entries;
        return
        [
            new MetricSample { Id = "processes.cpu", Kind = "number", Value = Math.Min(Top, entries.Count) },
            new MetricSample { Id = "processes.ram", Kind = "number", Value = Math.Min(Top, entries.Count) }
        ];
    }
}

public sealed class BatteryCollector : MetricCollectorBase
{
    public override string CollectorId => "battery";
    public override IReadOnlyCollection<string> MetricIds { get; } = ["battery.pc"];

    protected override IReadOnlyList<MetricSample> SampleCore()
    {
        if (!OperatingSystem.IsWindows() || !Native.GetSystemPowerStatus(out var status))
        {
            return [new MetricSample { Id = "battery.pc", Kind = "percent", Value = null, Available = false }];
        }

        var present = status.BatteryFlag != 128 && status.BatteryLifePercent != 255;
        double? percent = present ? status.BatteryLifePercent : null;
        return
        [
            new MetricSample
            {
                Id = "battery.pc",
                Kind = "percent",
                Value = percent,
                Unit = "%",
                Min = 0,
                Max = 100,
                Available = present
            }
        ];
    }
}

public sealed class BrightnessCollector : MetricCollectorBase
{
    private int? _cached;

    public override string CollectorId => "brightness";
    public override IReadOnlyCollection<string> MetricIds { get; } = ["display.brightness"];
    public override CollectorPollMode PollMode => CollectorPollMode.OnDemand;

    protected override IReadOnlyList<MetricSample> SampleCore()
    {
        if (OperatingSystem.IsWindows())
        {
            _cached = Control.WmiBrightness.Read() ?? _cached;
        }

        return
        [
            new MetricSample
            {
                Id = "display.brightness",
                Kind = "percent",
                Value = _cached,
                Unit = "%",
                Min = 0,
                Max = 100,
                Available = _cached is not null
            }
        ];
    }
}

public sealed class MediaCollector : MetricCollectorBase
{
    public override string CollectorId => "media";
    public override IReadOnlyCollection<string> MetricIds { get; } = ["media.session", "media.playing", "media.title", "media.artist"];

    protected override IReadOnlyList<MetricSample> SampleCore()
    {
        var info = NowPlaying.Read();
        return
        [
            new MetricSample { Id = "media.session", Kind = "boolean", Value = info is not null },
            new MetricSample { Id = "media.playing", Kind = "boolean", Value = info?.Playing ?? false },
            new MetricSample { Id = "media.title", Kind = "text", Value = Clip(info?.Title), Available = info is not null },
            new MetricSample { Id = "media.artist", Kind = "text", Value = Clip(info?.Artist), Available = info is not null }
        ];
    }

    private static string? Clip(string? text) => text is { Length: > 256 } ? text[..256] : text;
}

public sealed class AudioCollector : MetricCollectorBase
{
    public override string CollectorId => "audio";
    public override IReadOnlyCollection<string> MetricIds { get; } = ["audio.volume", "audio.muted", "mic.muted"];

    protected override IReadOnlyList<MetricSample> SampleCore()
    {
        (double Level, bool Muted)? speaker = null;
        (double Level, bool Muted)? mic = null;
        if (OperatingSystem.IsWindows())
        {
            speaker = Control.CoreAudio.Read(Control.CoreAudio.Render);
            mic = Control.CoreAudio.Read(Control.CoreAudio.Capture);
        }

        return
        [
            new MetricSample { Id = "audio.volume", Kind = "percent", Value = speaker?.Level, Unit = "%", Min = 0, Max = 100, Available = speaker is not null },
            new MetricSample { Id = "audio.muted", Kind = "boolean", Value = speaker?.Muted, Available = speaker is not null },
            new MetricSample { Id = "mic.muted", Kind = "boolean", Value = mic?.Muted, Available = mic is not null }
        ];
    }
}

public sealed class ProcessFrame
{
    public string Type { get; init; } = "processes";
    public long Seq { get; set; }
    public DateTimeOffset SampledAt { get; set; } = DateTimeOffset.UtcNow;
    public string Sort { get; set; } = "cpu";
    public List<ProcessEntry> Processes { get; set; } = [];
}

public sealed class ProcessEntry
{
    public int Pid { get; set; }
    public string Name { get; set; } = "";
    public double CpuPercent { get; set; }
    public long RamBytes { get; set; }
}

internal static class Native
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct FileTime
    {
        public uint Low;
        public uint High;
        public ulong ToUInt64() => ((ulong)High << 32) | Low;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SystemPowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")]
    internal static extern bool GetSystemTimes(out FileTime idle, out FileTime kernel, out FileTime user);

    [DllImport("kernel32.dll")]
    internal static extern ulong GetTickCount64();

    [DllImport("kernel32.dll")]
    internal static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    [DllImport("kernel32.dll")]
    internal static extern bool GetSystemPowerStatus(out SystemPowerStatus status);
}

public static class CollectorCatalog
{
    public static IReadOnlyList<IMetricCollector> CreateDefault() =>
    [
        new CpuCollector(),
        new MemoryCollector(),
        new UptimeCollector(),
        new NetworkCollector(),
        new DiskCollector(),
        new GpuCollector(),
        new ProcessCollector(),
        new BatteryCollector(),
        new BrightnessCollector(),
        new MediaCollector(),
        new AudioCollector()
    ];
}
