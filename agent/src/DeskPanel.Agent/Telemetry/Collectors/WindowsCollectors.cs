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
            if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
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
    public override string CollectorId => "disk";
    public override IReadOnlyCollection<string> MetricIds { get; } = ["disk.percent"];

    protected override IReadOnlyList<MetricSample> SampleCore()
    {
        var root = Path.GetPathRoot(Environment.SystemDirectory) ?? "/";
        var drive = new DriveInfo(root);
        double percent = 0;
        if (drive.IsReady && drive.TotalSize > 0)
        {
            percent = 100.0 * (drive.TotalSize - drive.AvailableFreeSpace) / drive.TotalSize;
        }

        return [new MetricSample { Id = "disk.percent", Kind = "percent", Value = Math.Round(percent, 1), Unit = "%", Min = 0, Max = 100 }];
    }
}

public sealed class GpuCollector : MetricCollectorBase
{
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
            new MetricSample { Id = "gpu.load", Kind = "percent", Value = load, Unit = "%", Min = 0, Max = 100, Available = load is not null },
            new MetricSample { Id = "gpu.temp", Kind = "celsius", Value = null, Unit = "C", Available = false },
            new MetricSample { Id = "gpu.power", Kind = "watts", Value = null, Unit = "W", Available = false }
        ];
    }

    [SupportedOSPlatform("windows")]
    private static double? TryReadGpuEngineLoad()
    {
        try
        {
            if (!PerformanceCounterCategory.Exists("GPU Engine"))
            {
                return null;
            }

            var category = new PerformanceCounterCategory("GPU Engine");
            double total = 0;
            var count = 0;
            foreach (var instance in category.GetInstanceNames())
            {
                if (!instance.Contains("engtype_3D", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                using var counter = new PerformanceCounter("GPU Engine", "Utilization Percentage", instance);
                total += counter.NextValue();
                count++;
            }

            return count == 0 ? null : Math.Clamp(total, 0, 100);
        }
        catch (Exception)
        {
            return null;
        }
    }
}

public sealed class ProcessCollector : MetricCollectorBase
{
    private readonly Dictionary<int, TimeSpan> _prevCpu = new();
    private DateTime _prevSample = DateTime.MinValue;

    public override string CollectorId => "processes";
    public override IReadOnlyCollection<string> MetricIds { get; } = ["processes.cpu", "processes.ram"];

    public ProcessFrame SampleProcesses(string sort, int limit = 8)
    {
        var samples = Sample();
        _ = samples;
        return LastFrame ?? new ProcessFrame { Sort = sort, Processes = [] };
    }

    public ProcessFrame? LastFrame { get; private set; }

    protected override IReadOnlyList<MetricSample> SampleCore()
    {
        var now = DateTime.UtcNow;
        var elapsed = _prevSample == DateTime.MinValue ? 1 : Math.Max(0.2, (now - _prevSample).TotalSeconds);
        var entries = new List<ProcessEntry>();
        foreach (var process in Process.GetProcesses())
        {
            try
            {
                var cpu = process.TotalProcessorTime;
                double percent = 0;
                if (_prevCpu.TryGetValue(process.Id, out var prev))
                {
                    percent = Math.Max(0, (cpu - prev).TotalSeconds / elapsed / Environment.ProcessorCount * 100.0);
                }

                _prevCpu[process.Id] = cpu;
                entries.Add(new ProcessEntry
                {
                    Pid = process.Id,
                    Name = process.ProcessName,
                    CpuPercent = Math.Round(percent, 1),
                    RamBytes = process.WorkingSet64
                });
            }
            catch (Exception)
            {
            }
            finally
            {
                process.Dispose();
            }
        }

        _prevSample = now;
        LastFrame = new ProcessFrame
        {
            Sort = "cpu",
            Processes = entries.OrderByDescending(e => e.CpuPercent).Take(8).ToList()
        };

        return
        [
            new MetricSample { Id = "processes.cpu", Kind = "number", Value = LastFrame.Processes.Count },
            new MetricSample { Id = "processes.ram", Kind = "number", Value = LastFrame.Processes.Count }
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
            _cached = Native.TryReadBrightness() ?? _cached;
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
    public override IReadOnlyCollection<string> MetricIds { get; } = ["media.session"];

    protected override IReadOnlyList<MetricSample> SampleCore()
    {
        return [new MetricSample { Id = "media.session", Kind = "boolean", Value = false }];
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

    internal static int? TryReadBrightness()
    {
        // DDC/CI is intentionally best-effort and on-demand. A missing monitor API returns null.
        return null;
    }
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
        new MediaCollector()
    ];
}
