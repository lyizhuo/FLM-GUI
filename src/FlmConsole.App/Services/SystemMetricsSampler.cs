using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Vanara.PInvoke;

namespace FlmConsole.App.Services;

/// <summary>
/// One reading of the machine's load. Nulls mean "this machine cannot report
/// it", never "zero load".
/// </summary>
public sealed record SystemMetrics(
    double? CpuPercent,
    double? MemoryUsedPercent,
    long? MemoryAvailableBytes,
    long? MemoryTotalBytes,
    string? GpuName,
    double? GpuPercent,
    string? NpuName,
    double? NpuPercent)
{
    public bool GpuPresent => GpuName is not null;

    public bool NpuPresent => NpuName is not null;

    public static SystemMetrics Empty { get; } = new(null, null, null, null, null, null, null, null);
}

public interface ISystemMetricsSampler
{
    SystemMetrics Sample();
}

/// <summary>
/// Reads CPU, memory, iGPU and NPU load from interfaces Windows documents for
/// it, so the app does not depend on FLM exposing a telemetry endpoint.
/// </summary>
/// <remarks>
/// NPU utilization has no counter set of its own. WDDM exposes the NPU as a
/// GPU-engine adapter, so the documented path is:
/// <list type="number">
/// <item>DXCore enumerates the hardware NPU adapter and its LUID
/// (<c>DXCORE_HARDWARE_TYPE_ATTRIBUTE_NPU</c>).</item>
/// <item>PDH's <c>\GPU Engine(*)\Utilization Percentage</c> reports each engine
/// per process; summing per engine and taking the busiest engine for that LUID
/// gives the same number Task Manager shows.</item>
/// </list>
/// This mirrors what FastFlowLM itself does in
/// <c>src/common/device_load_windows.cpp</c>. The first PDH collection has no
/// baseline yet, so utilization stays null until the second sample.
/// </remarks>
public sealed class SystemMetricsSampler : ISystemMetricsSampler, IDisposable
{
    private const string EngineCounterPath = @"\GPU Engine(*)\Utilization Percentage";

    private static readonly Guid FactoryIid = new("78ee5945-c36e-4b13-a669-005dd11c0f06");
    private static readonly Guid ListIid = new("526c7776-40e9-459b-b711-f32ad76dfc28");
    private static readonly Guid AdapterIid = new("f0db4c7f-fe5a-42a2-bd62-f2a6cf6fc83e");
    private static readonly Guid GpuAttribute = new("b69eb219-3ded-4464-979f-a00bd4687006");
    private static readonly Guid NpuAttribute = new("d46140c4-add7-451b-9e56-06fe8c3b58ed");

    private static readonly Regex EngineInstance = new(
        @"^pid_\d+_luid_0x([0-9A-Fa-f]+)_0x([0-9A-Fa-f]+)_phys_\d+_eng_(\d+)_engtype_",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly object _gate = new();
    private readonly Dictionary<(uint High, uint Low), double> _engineUsage = [];
    private readonly Dictionary<(uint High, uint Low, int Engine), double> _perEngine = [];

    private DateTime _adapterRetryAt;
    private DateTime _pdhRetryAt;
    private bool _adaptersLoaded;
    private bool _pdhFailed;
    private bool _disposed;

    private object? _factoryObject;
    private AdapterInfo? _gpu;
    private AdapterInfo? _npu;

    private Pdh.SafePDH_HQUERY? _query;
    private Pdh.SafePDH_HCOUNTER? _counter;

    private ulong _previousIdle;
    private ulong _previousKernel;
    private ulong _previousUser;
    private bool _hasCpuBaseline;

    public SystemMetrics Sample()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return SystemMetrics.Empty;
            }

            // GPU/NPU discovery is optional: a broken or missing DXCore/PDH must
            // never stop CPU and memory from being reported.
            Dictionary<(uint High, uint Low), double>? engineUsage = null;
            try
            {
                EnsureAdapters();
                engineUsage = ReadEngineUsage();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                engineUsage = null;
            }

            double? npu = null;
            double? gpu = null;
            if (engineUsage is not null)
            {
                npu = Lookup(engineUsage, _npu);
                gpu = Lookup(engineUsage, _gpu);
            }

            var memory = ReadMemory();
            var cpu = ReadCpu();

            return new SystemMetrics(
                cpu,
                memory.UsedPercent,
                memory.AvailableBytes,
                memory.TotalBytes,
                _gpu?.Name,
                gpu,
                _npu?.Name,
                npu);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _counter?.Dispose();
            _query?.Dispose();
            _counter = null;
            _query = null;

            // Drop the DXCore factory so the native adapter objects can go away;
            // a finalizer would release them eventually, but the sampler is a
            // process-wide singleton and explicit release keeps shutdown tidy.
            var factory = _factoryObject;
            _factoryObject = null;
            ReleaseCom(factory);
            _gpu = null;
            _npu = null;
        }
    }

    private static double? Lookup(Dictionary<(uint High, uint Low), double> usage, AdapterInfo? adapter)
    {
        if (adapter is null ||
            !usage.TryGetValue((adapter.High, adapter.Low), out var value) ||
            !double.IsFinite(value))
        {
            return null;
        }

        return Math.Clamp(value, 0, 100);
    }

    // ------------------------------------------------------------ adapters

    private void EnsureAdapters()
    {
        if (_adaptersLoaded)
        {
            return;
        }

        var now = DateTime.UtcNow;
        if (now < _adapterRetryAt)
        {
            return;
        }

        _adapterRetryAt = now.AddMinutes(1);
        try
        {
            if (_factoryObject is null)
            {
                var factoryGuid = FactoryIid;
                var result = DXCore.DXCoreCreateAdapterFactory(in factoryGuid, out var created);
                if (result.Failed || created is null)
                {
                    return;
                }

                _factoryObject = created;
            }

            var factory = (DXCore.IDXCoreAdapterFactory)_factoryObject;
            _gpu = FindHardwareAdapter(factory, GpuAttribute);
            _npu = FindHardwareAdapter(factory, NpuAttribute);
            _adaptersLoaded = _gpu is not null || _npu is not null;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            // DXCore is not present at all (older Windows / restricted image).
            // Retrying every minute cannot help, so stop trying and keep the
            // other metrics working.
            _gpu = null;
            _npu = null;
            _adaptersLoaded = true;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or PlatformNotSupportedException)
        {
            _gpu = null;
            _npu = null;
        }
    }

    private static AdapterInfo? FindHardwareAdapter(DXCore.IDXCoreAdapterFactory factory, Guid attribute)
    {
        var listGuid = ListIid;
        var listObject = (object?)null;
        if (factory.CreateAdapterList(1, [attribute], in listGuid, out listObject).Failed || listObject is null)
        {
            return null;
        }

        try
        {
            var list = (DXCore.IDXCoreAdapterList)listObject;
            for (var index = 0u; index < list.GetAdapterCount(); index++)
            {
                var adapterGuid = AdapterIid;
                var adapterObject = (object?)null;
                if (list.GetAdapter(index, in adapterGuid, out adapterObject).Failed || adapterObject is null)
                {
                    continue;
                }

                try
                {
                    var adapter = (DXCore.IDXCoreAdapter)adapterObject;
                    if (DXCore.GetProperty(adapter, DXCore.DXCoreAdapterProperty.IsHardware, out bool hardware).Failed ||
                        !hardware)
                    {
                        continue;
                    }

                    if (DXCore.GetProperty(adapter, DXCore.DXCoreAdapterProperty.InstanceLuid, out LUID luid).Failed)
                    {
                        continue;
                    }

                    adapter.GetPropertySize(DXCore.DXCoreAdapterProperty.DriverDescription, out var size);
                    if (size == 0 || size > 4096)
                    {
                        continue;
                    }

                    var buffer = Marshal.AllocHGlobal((int)size);
                    string name;
                    try
                    {
                        if (adapter.GetProperty(DXCore.DXCoreAdapterProperty.DriverDescription, size, buffer).Failed)
                        {
                            continue;
                        }

                        name = Marshal.PtrToStringUTF8(buffer) ?? string.Empty;
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(buffer);
                    }

                    return new AdapterInfo((uint)luid.HighPart, luid.LowPart, name.Trim());
                }
                finally
                {
                    ReleaseCom(adapterObject);
                }
            }

            return null;
        }
        finally
        {
            ReleaseCom(listObject);
        }
    }

    private static void ReleaseCom(object? value)
    {
        if (value is null || !Marshal.IsComObject(value))
        {
            return;
        }

        try
        {
            Marshal.FinalReleaseComObject(value);
        }
        catch (Exception ex) when (ex is COMException or InvalidComObjectException or ArgumentException)
        {
            // Already released or not a usable COM object; GC will finish it.
        }
    }

    // ------------------------------------------------------------ WDDM counters

    private Dictionary<(uint High, uint Low), double>? ReadEngineUsage()
    {
        EnsurePdh();
        if (_query is null || _counter is null)
        {
            return null;
        }

        if (Pdh.PdhCollectQueryData(_query).Failed)
        {
            ResetPdh();
            return null;
        }

        for (var attempt = 0; attempt < 3; attempt++)
        {
            uint size = 0;
            uint count = 0;
            Pdh.PdhGetFormattedCounterArray(
                _counter, Pdh.PDH_FMT.PDH_FMT_DOUBLE, ref size, out count, IntPtr.Zero);
            if (size == 0)
            {
                return null;
            }

            var buffer = Marshal.AllocHGlobal((int)size);
            try
            {
                var result = Pdh.PdhGetFormattedCounterArray(
                    _counter, Pdh.PDH_FMT.PDH_FMT_DOUBLE, ref size, out count, buffer);
                if (result.Failed)
                {
                    // The instance set changed between sizing and reading, or
                    // this is the first collection (no baseline yet). Retry.
                    continue;
                }

                _perEngine.Clear();
                // LPWSTR + PDH_FMT_COUNTERVALUE. Correct for x64/arm64 (the
                // published targets): on x86 the struct is padded differently.
                var itemSize = IntPtr.Size + 16;
                for (var index = 0u; index < count; index++)
                {
                    var item = buffer + (int)(index * itemSize);
                    var namePointer = Marshal.ReadIntPtr(item);
                    if (namePointer == IntPtr.Zero)
                    {
                        continue;
                    }

                    var status = (uint)Marshal.ReadInt32(item, IntPtr.Size);
                    if (status is not (0 or 1))
                    {
                        continue;
                    }

                    var name = Marshal.PtrToStringUni(namePointer);
                    if (name is null)
                    {
                        continue;
                    }

                    var match = EngineInstance.Match(name);
                    if (!match.Success)
                    {
                        continue;
                    }

                    var high = Convert.ToUInt32(match.Groups[1].Value, 16);
                    var low = Convert.ToUInt32(match.Groups[2].Value, 16);
                    var engine = int.Parse(match.Groups[3].Value);
                    var value = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(item, IntPtr.Size + 8));

                    var key = (high, low, engine);
                    _perEngine[key] = _perEngine.GetValueOrDefault(key) + value;
                }

                _engineUsage.Clear();
                foreach (var (key, total) in _perEngine)
                {
                    var adapter = (key.High, key.Low);
                    _engineUsage[adapter] = Math.Max(_engineUsage.GetValueOrDefault(adapter), total);
                }

                return _engineUsage;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        return null;
    }

    private void EnsurePdh()
    {
        if (_query is not null && _counter is not null)
        {
            return;
        }

        if (_pdhFailed && DateTime.UtcNow < _pdhRetryAt)
        {
            return;
        }

        if (Pdh.PdhOpenQuery(null, IntPtr.Zero, out var query).Failed)
        {
            MarkPdhFailed();
            return;
        }

        if (Pdh.PdhAddEnglishCounter(query, EngineCounterPath, IntPtr.Zero, out var counter).Failed)
        {
            query.Dispose();
            MarkPdhFailed();
            return;
        }

        _query = query;
        _counter = counter;
        _pdhFailed = false;
    }

    private void MarkPdhFailed()
    {
        _pdhFailed = true;
        _pdhRetryAt = DateTime.UtcNow.AddMinutes(1);
    }

    private void ResetPdh()
    {
        _counter?.Dispose();
        _query?.Dispose();
        _counter = null;
        _query = null;
        MarkPdhFailed();
    }

    // ------------------------------------------------------------ CPU and memory

    private (double? UsedPercent, long? AvailableBytes, long? TotalBytes) ReadMemory()
    {
        var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        if (!GlobalMemoryStatusEx(ref status) || status.TotalPhys == 0)
        {
            return (null, null, null);
        }

        var used = (double)(status.TotalPhys - status.AvailablePhys) / status.TotalPhys * 100;
        return (Math.Clamp(used, 0, 100), (long)status.AvailablePhys, (long)status.TotalPhys);
    }

    private double? ReadCpu()
    {
        if (!GetSystemTimes(out var idleTime, out var kernelTime, out var userTime))
        {
            return null;
        }

        var idle = idleTime.ToUInt64();
        var kernel = kernelTime.ToUInt64();
        var user = userTime.ToUInt64();

        if (!_hasCpuBaseline)
        {
            _previousIdle = idle;
            _previousKernel = kernel;
            _previousUser = user;
            _hasCpuBaseline = true;
            return null;
        }

        var idleDelta = idle - _previousIdle;
        var kernelDelta = kernel - _previousKernel;
        var userDelta = user - _previousUser;
        _previousIdle = idle;
        _previousKernel = kernel;
        _previousUser = user;

        // Kernel time includes idle time, so total = kernel + user.
        var total = (double)(kernelDelta + userDelta);
        if (total <= 0)
        {
            return null;
        }

        return Math.Clamp((total - idleDelta) / total * 100, 0, 100);
    }

    // ------------------------------------------------------------ native

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out FileTime idleTime, out FileTime kernelTime, out FileTime userTime);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus buffer);

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime
    {
        public uint Low;
        public uint High;

        public readonly ulong ToUInt64() => ((ulong)High << 32) | Low;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailablePhys;
        public ulong TotalPageFile;
        public ulong AvailablePageFile;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }

    private sealed record AdapterInfo(uint High, uint Low, string Name);
}

