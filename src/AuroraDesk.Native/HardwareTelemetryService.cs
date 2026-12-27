using System;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;

namespace AuroraDesk.Native;

public sealed record HardwareTelemetrySnapshot(
    int CpuPercent,
    int MemoryPercent,
    double MemoryUsedGb,
    double MemoryTotalGb,
    int? GpuPercent,
    int? GpuTempC,
    double? GpuMemUsedGb,
    double? GpuMemTotalGb,
    string? GpuName,
    int? CpuTempC,
    double NetDownBytesPerSec,
    double NetUpBytesPerSec,
    long SystemDriveFreeGb,
    long SystemDriveTotalGb);

/// <summary>
/// Driver-free, antivirus-friendly hardware telemetry service:
/// - CPU / Memory / Disk / Network via native Win32 &amp; .NET APIs
/// - GPU temperature, utilization &amp; VRAM via NVIDIA NVML (nvml.dll, zero admin/driver required)
/// - Optional CPU package temperature via HWiNFO64 shared memory when running (never loads WinRing0)
/// </summary>
public sealed class HardwareTelemetryService : IDisposable
{
    private ulong _prevIdle, _prevKernel, _prevUser;
    private long _prevNetDown, _prevNetUp;
    private long _prevNetTickMs;

    private IntPtr _nvmlHandle;
    private IntPtr _nvmlDevice;
    private bool _nvmlInitialized;
    private bool _initAttempted;
    private readonly object _sync = new();
    private string? _gpuName;
    private NvmlShutdownDelegate? _nvmlShutdown;
    private NvmlDeviceGetTemperatureDelegate? _nvmlGetTemp;
    private NvmlDeviceGetUtilizationRatesDelegate? _nvmlGetUtil;
    private NvmlDeviceGetMemoryInfoDelegate? _nvmlGetMem;

    public HardwareTelemetryService()
    {
        // Defer NVML driver initialization and NIC enumeration to the first background Sample()
        // so creating TelemetryHudWindow never blocks the WPF UI startup thread.
    }

    private void EnsureInitializedLocked()
    {
        if (_initAttempted) return;
        _initAttempted = true;
        TryInitNvml();
        SampleNetworkTotals(out _prevNetDown, out _prevNetUp);
        _prevNetTickMs = Environment.TickCount64;
        ReadCpuPercent(); // prime delta
    }

    public void ResetBaselines()
    {
        lock (_sync)
        {
            if (!_initAttempted) return;
            SampleNetworkTotals(out _prevNetDown, out _prevNetUp);
            _prevNetTickMs = Environment.TickCount64;
            ReadCpuPercent(); // prime delta
        }
    }

    public HardwareTelemetrySnapshot Sample()
    {
        lock (_sync)
        {
            EnsureInitializedLocked();
            int cpu = ReadCpuPercent();

            var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            GlobalMemoryStatusEx(ref mem);
            double memTotalGb = mem.ullTotalPhys / (1024.0 * 1024.0 * 1024.0);
            double memUsedGb = (mem.ullTotalPhys - mem.ullAvailPhys) / (1024.0 * 1024.0 * 1024.0);

            long now = Environment.TickCount64;
            SampleNetworkTotals(out long curDown, out long curUp);
            double elapsedSec = Math.Max(0.2, (now - _prevNetTickMs) / 1000.0);
            double downSpeed = curDown >= _prevNetDown ? (curDown - _prevNetDown) / elapsedSec : 0;
            double upSpeed = curUp >= _prevNetUp ? (curUp - _prevNetUp) / elapsedSec : 0;
            _prevNetDown = curDown;
            _prevNetUp = curUp;
            _prevNetTickMs = now;

            int? gpuPct = null;
            int? gpuTemp = null;
            double? gpuMemUsed = null;
            double? gpuMemTotal = null;
            if (_nvmlInitialized && _nvmlDevice != IntPtr.Zero)
            {
                if (_nvmlGetTemp != null && _nvmlGetTemp(_nvmlDevice, 0 /* NVML_TEMPERATURE_GPU */, out uint t) == 0)
                    gpuTemp = (int)t;
                if (_nvmlGetUtil != null && _nvmlGetUtil(_nvmlDevice, out var util) == 0)
                    gpuPct = (int)Math.Clamp(util.Gpu, 0u, 100u);
                if (_nvmlGetMem != null && _nvmlGetMem(_nvmlDevice, out var vram) == 0 && vram.Total > 0)
                {
                    gpuMemUsed = vram.Used / (1024.0 * 1024.0 * 1024.0);
                    gpuMemTotal = vram.Total / (1024.0 * 1024.0 * 1024.0);
                }
            }

            int? cpuTemp = TryReadHwInfoCpuTemp();

            long freeGb = 0, totalGb = 0;
            try
            {
                var sysDrive = new DriveInfo(Environment.GetEnvironmentVariable("SystemDrive") ?? "C:");
                freeGb = sysDrive.AvailableFreeSpace / (1024L * 1024 * 1024);
                totalGb = sysDrive.TotalSize / (1024L * 1024 * 1024);
            }
            catch { }

            return new HardwareTelemetrySnapshot(
                cpu,
                (int)mem.dwMemoryLoad,
                memUsedGb,
                memTotalGb,
                gpuPct,
                gpuTemp,
                gpuMemUsed,
                gpuMemTotal,
                _gpuName,
                cpuTemp,
                downSpeed,
                upSpeed,
                freeGb,
                totalGb);
        }
    }

    public static string FormatSpeed(double bytesPerSec)
    {
        if (bytesPerSec < 1024) return $"{bytesPerSec:0} B/s";
        double kb = bytesPerSec / 1024.0;
        if (kb < 1024) return $"{kb:0.0} K/s";
        double mb = kb / 1024.0;
        return $"{mb:0.0} M/s";
    }

    private int ReadCpuPercent()
    {
        if (!GetSystemTimes(out var idleFt, out var kernelFt, out var userFt)) return 0;
        ulong idle = ((ulong)idleFt.dwHighDateTime << 32) | idleFt.dwLowDateTime;
        ulong kernel = ((ulong)kernelFt.dwHighDateTime << 32) | kernelFt.dwLowDateTime;
        ulong user = ((ulong)userFt.dwHighDateTime << 32) | userFt.dwLowDateTime;

        ulong idleDiff = idle - _prevIdle;
        ulong totalDiff = (kernel - _prevKernel) + (user - _prevUser);
        _prevIdle = idle; _prevKernel = kernel; _prevUser = user;

        if (totalDiff == 0) return 0;
        return Math.Clamp((int)((totalDiff - idleDiff) * 100 / totalDiff), 0, 100);
    }

    private static void SampleNetworkTotals(out long received, out long sent)
    {
        received = 0;
        sent = 0;
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up ||
                    nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                    continue;
                var stats = nic.GetIPStatistics();
                received += stats.BytesReceived;
                sent += stats.BytesSent;
            }
        }
        catch { }
    }

    private void TryInitNvml()
    {
        try
        {
            if (!NativeLibrary.TryLoad("nvml.dll", out _nvmlHandle)) return;

            var init = GetDelegate<NvmlInitDelegate>(_nvmlHandle, "nvmlInit_v2")
                ?? GetDelegate<NvmlInitDelegate>(_nvmlHandle, "nvmlInit");
            _nvmlShutdown = GetDelegate<NvmlShutdownDelegate>(_nvmlHandle, "nvmlShutdown");
            var getHandle = GetDelegate<NvmlDeviceGetHandleByIndexDelegate>(_nvmlHandle, "nvmlDeviceGetHandleByIndex_v2")
                ?? GetDelegate<NvmlDeviceGetHandleByIndexDelegate>(_nvmlHandle, "nvmlDeviceGetHandleByIndex");
            var getName = GetDelegate<NvmlDeviceGetNameDelegate>(_nvmlHandle, "nvmlDeviceGetName");
            _nvmlGetTemp = GetDelegate<NvmlDeviceGetTemperatureDelegate>(_nvmlHandle, "nvmlDeviceGetTemperature");
            _nvmlGetUtil = GetDelegate<NvmlDeviceGetUtilizationRatesDelegate>(_nvmlHandle, "nvmlDeviceGetUtilizationRates");
            _nvmlGetMem = GetDelegate<NvmlDeviceGetMemoryInfoDelegate>(_nvmlHandle, "nvmlDeviceGetMemoryInfo");

            if (init == null || getHandle == null || init() != 0) return;
            _nvmlInitialized = true;

            if (getHandle(0, out _nvmlDevice) == 0 && getName != null)
            {
                var buf = new byte[96];
                if (getName(_nvmlDevice, buf, (uint)buf.Length) == 0)
                {
                    int nul = Array.IndexOf(buf, (byte)0);
                    _gpuName = Encoding.UTF8.GetString(buf, 0, nul >= 0 ? nul : buf.Length).Trim();
                }
            }
        }
        catch
        {
            _nvmlInitialized = false;
        }
    }

    private static T? GetDelegate<T>(IntPtr lib, string name) where T : Delegate =>
        NativeLibrary.TryGetExport(lib, name, out IntPtr addr) ? Marshal.GetDelegateForFunctionPointer<T>(addr) : null;

    /// <summary>
    /// Reads CPU Package / Tctl / Core temperature from HWiNFO64 shared memory if the user has HWiNFO running.
    /// Completely passive and driver-free.
    /// </summary>
    private static int? TryReadHwInfoCpuTemp()
    {
        try
        {
            using var mmf = MemoryMappedFile.OpenExisting("Global\\HWiNFO_SENS_SM2", MemoryMappedFileRights.Read);
            using var view = mmf.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);

            uint signature = view.ReadUInt32(0);
            if (signature != 0x53695748u) return null; // 'HWiS'

            uint readingOffset = view.ReadUInt32(28);
            uint readingSize = view.ReadUInt32(32);
            uint readingCount = view.ReadUInt32(36);
            if (readingSize < 280 || readingCount == 0 || readingCount > 4096) return null;

            byte[] labelBuf = new byte[128];
            for (uint i = 0; i < readingCount; i++)
            {
                long pos = readingOffset + i * (long)readingSize;
                uint type = view.ReadUInt32(pos);
                if (type != 1 /* SENSOR_TYPE_TEMP */) continue;

                view.ReadArray(pos + 12, labelBuf, 0, labelBuf.Length);
                int nul = Array.IndexOf(labelBuf, (byte)0);
                string label = Encoding.ASCII.GetString(labelBuf, 0, nul >= 0 ? nul : labelBuf.Length);
                if (label.Contains("CPU Package", StringComparison.OrdinalIgnoreCase) ||
                    label.Contains("CPU (Tctl/Tdie)", StringComparison.OrdinalIgnoreCase) ||
                    label.Contains("Core Max", StringComparison.OrdinalIgnoreCase) ||
                    label.Equals("CPU", StringComparison.OrdinalIgnoreCase))
                {
                    // Value double sits after dwType(4)+dwSensorIndex(4)+dwReadingID(4)+szLabelOrig(128)+szLabelUser(128)+szUnit(16) = 284
                    double value = view.ReadDouble(pos + 284);
                    if (value is >= 10 and <= 125) return (int)Math.Round(value);
                }
            }
        }
        catch { }
        return null;
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_nvmlInitialized)
            {
                try { _nvmlShutdown?.Invoke(); } catch { }
                _nvmlInitialized = false;
            }
            if (_nvmlHandle != IntPtr.Zero)
            {
                try { NativeLibrary.Free(_nvmlHandle); } catch { }
                _nvmlHandle = IntPtr.Zero;
            }
            _nvmlDevice = IntPtr.Zero;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FILETIME { public uint dwLowDateTime, dwHighDateTime; }

    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlUtilization { public uint Gpu; public uint Memory; }

    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlMemory { public ulong Total; public ulong Free; public ulong Used; }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int NvmlInitDelegate();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int NvmlShutdownDelegate();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int NvmlDeviceGetHandleByIndexDelegate(uint index, out IntPtr device);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int NvmlDeviceGetNameDelegate(IntPtr device, byte[] name, uint length);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int NvmlDeviceGetTemperatureDelegate(IntPtr device, uint sensorType, out uint temp);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int NvmlDeviceGetUtilizationRatesDelegate(IntPtr device, out NvmlUtilization utilization);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int NvmlDeviceGetMemoryInfoDelegate(IntPtr device, out NvmlMemory memory);

    [DllImport("kernel32.dll")] private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);
    [DllImport("kernel32.dll")] private static extern bool GetSystemTimes(out FILETIME lpIdleTime, out FILETIME lpKernelTime, out FILETIME lpUserTime);
}
