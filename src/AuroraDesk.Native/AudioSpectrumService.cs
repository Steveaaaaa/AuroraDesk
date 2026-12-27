using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace AuroraDesk.Native;

/// <summary>
/// Pure-COM WASAPI Loopback audio capture + radix-2 FFT spectrum analyzer (zero external dependencies).
/// Captures default system render output and produces smooth logarithmic frequency bars for visualization,
/// plus active audio session PIDs for matching the currently playing media app.
/// </summary>
public sealed class AudioSpectrumService : IDisposable
{
    public const int BandCount = 48;
    private const int FftSize = 1024;
    private const int AudClntStreamFlagsLoopback = 0x00020000;
    private const int AudClntShareModeShared = 0;
    private const int AudClntBufferFlagsSilent = 0x2;
    private const int ClsCtxAll = 23;

    private static readonly Guid ClsidMMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid IidAudioClient = new("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
    private static readonly Guid IidAudioCaptureClient = new("C8ADBD64-E71E-48a0-A4DE-185C395CD317");
    private static readonly Guid IidAudioSessionManager2 = new("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");

    private readonly object _sync = new();
    private readonly float[] _ringBuffer = new float[FftSize];
    private readonly float[] _fftReal = new float[FftSize];
    private readonly float[] _fftImag = new float[FftSize];
    private readonly float[] _hannWindow = new float[FftSize];
    private readonly float[] _rawBands = new float[BandCount];
    private readonly float[] _smoothedBands = new float[BandCount];
    private int _ringPos;
    private int _sampleRate = 48000;
    private long _lastSignalTickMs;
    private volatile bool _running;
    private volatile float _sensitivity = 1.0f;
    private Thread? _captureThread;
    private uint[] _activeAudioPids = [];

    public AudioSpectrumService()
    {
        for (int i = 0; i < FftSize; i++)
        {
            _hannWindow[i] = 0.5f * (1f - MathF.Cos(2f * MathF.PI * i / (FftSize - 1)));
        }
    }

    public float Sensitivity
    {
        get => _sensitivity;
        set => _sensitivity = Math.Clamp(value, 0.3f, 3.0f);
    }

    public bool IsAudioActive => Environment.TickCount64 - Volatile.Read(ref _lastSignalTickMs) < 1800;

    public void Start()
    {
        if (_running) return;
        _running = true;
        _captureThread = new Thread(CaptureLoop)
        {
            IsBackground = true,
            Name = "AuroraDesk.AudioSpectrum"
        };
        _captureThread.SetApartmentState(ApartmentState.MTA);
        _captureThread.Start();
    }

    public void Stop()
    {
        _running = false;
        try { _captureThread?.Join(500); } catch { }
        _captureThread = null;
    }

    public void CopyBands(Span<float> destination)
    {
        int count = Math.Min(destination.Length, BandCount);
        bool active = IsAudioActive;
        lock (_sync)
        {
            for (int i = 0; i < count; i++)
            {
                float target = active ? _rawBands[i] : 0f;
                float cur = _smoothedBands[i];
                // Fast attack, smooth natural gravity release
                float rate = target > cur ? 0.42f : 0.16f;
                cur += (target - cur) * rate;
                if (cur < 0.002f) cur = 0f;
                _smoothedBands[i] = cur;
                destination[i] = cur;
            }
        }
    }

    public IReadOnlyList<uint> GetActiveAudioProcessIds()
    {
        lock (_sync) return _activeAudioPids;
    }

    private void CaptureLoop()
    {
        long lastSessionPoll = 0;
        while (_running)
        {
            IMMDeviceEnumerator? enumerator = null;
            IMMDevice? device = null;
            IAudioClient? audioClient = null;
            IAudioCaptureClient? captureClient = null;
            IntPtr mixFormatPtr = IntPtr.Zero;

            try
            {
                var enumType = Type.GetTypeFromCLSID(ClsidMMDeviceEnumerator);
                if (enumType == null) { Thread.Sleep(1500); continue; }
                enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(enumType)!;

                if (enumerator.GetDefaultAudioEndpoint(0 /* eRender */, 1 /* eMultimedia */, out device) != 0 || device == null)
                {
                    Thread.Sleep(1500);
                    continue;
                }

                string activeDeviceId = device.GetId(out var devId) == 0 ? (devId ?? "") : "";
                long lastDeviceCheck = Environment.TickCount64;

                Guid iidClient = IidAudioClient;
                if (device.Activate(ref iidClient, ClsCtxAll, IntPtr.Zero, out object clientObj) != 0)
                {
                    Thread.Sleep(1500);
                    continue;
                }
                audioClient = (IAudioClient)clientObj;

                if (audioClient.GetMixFormat(out mixFormatPtr) != 0 || mixFormatPtr == IntPtr.Zero)
                {
                    Thread.Sleep(1500);
                    continue;
                }

                var fmt = Marshal.PtrToStructure<WaveFormatEx>(mixFormatPtr);
                _sampleRate = Math.Clamp(fmt.nSamplesPerSec, 8000, 192000);
                int channels = Math.Max(1, (int)fmt.nChannels);
                int bitsPerSample = fmt.wBitsPerSample;
                bool isFloat = fmt.wFormatTag == 3 || (fmt.wFormatTag == 0xFFFE && bitsPerSample == 32);

                // 50ms buffer duration in 100-ns units
                int hrInit = audioClient.Initialize(
                    AudClntShareModeShared,
                    AudClntStreamFlagsLoopback,
                    500_000,
                    0,
                    mixFormatPtr,
                    IntPtr.Zero);
                if (hrInit != 0)
                {
                    Thread.Sleep(1500);
                    continue;
                }

                Guid iidCapture = IidAudioCaptureClient;
                if (audioClient.GetService(ref iidCapture, out object capObj) != 0)
                {
                    Thread.Sleep(1500);
                    continue;
                }
                captureClient = (IAudioCaptureClient)capObj;

                if (audioClient.Start() != 0)
                {
                    Thread.Sleep(1500);
                    continue;
                }

                while (_running)
                {
                    long now = Environment.TickCount64;
                    if (now - lastSessionPoll >= 1200)
                    {
                        lastSessionPoll = now;
                        PollActiveAudioPids(device);
                    }

                    // Hot-switch cleanly if user plugged/unplugged headphones or changed default output device
                    if (now - lastDeviceCheck >= 2000)
                    {
                        lastDeviceCheck = now;
                        if (HasDefaultAudioDeviceChanged(enumerator, activeDeviceId))
                        {
                            break;
                        }
                    }

                    int hrNext = captureClient.GetNextPacketSize(out uint packetFrames);
                    if (hrNext != 0) break; // Device changed or invalidated -> reconnect cleanly

                    if (packetFrames == 0)
                    {
                        Thread.Sleep(12);
                        continue;
                    }

                    bool gotAudio = false;
                    while (packetFrames > 0 && _running)
                    {
                        int hrBuf = captureClient.GetBuffer(out IntPtr dataPtr, out uint numFrames, out uint flags, out _, out _);
                        if (hrBuf != 0) goto Reconnect;

                        try
                        {
                            if ((flags & AudClntBufferFlagsSilent) == 0 && dataPtr != IntPtr.Zero && numFrames > 0)
                            {
                                gotAudio |= IngestSamples(dataPtr, (int)numFrames, channels, bitsPerSample, isFloat);
                            }
                        }
                        finally
                        {
                            captureClient.ReleaseBuffer(numFrames);
                        }

                        if (captureClient.GetNextPacketSize(out packetFrames) != 0) goto Reconnect;
                    }

                    if (gotAudio)
                    {
                        Volatile.Write(ref _lastSignalTickMs, Environment.TickCount64);
                        ComputeSpectrumBands();
                    }
                }

            Reconnect:
                try { audioClient.Stop(); } catch { }
            }
            catch
            {
                Thread.Sleep(1200);
            }
            finally
            {
                if (mixFormatPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(mixFormatPtr);
                ReleaseCom(captureClient);
                ReleaseCom(audioClient);
                ReleaseCom(device);
                ReleaseCom(enumerator);
            }

            if (_running) Thread.Sleep(400);
        }
    }

    private static bool HasDefaultAudioDeviceChanged(IMMDeviceEnumerator enumerator, string activeDeviceId)
    {
        IMMDevice? current = null;
        try
        {
            if (enumerator.GetDefaultAudioEndpoint(0 /* eRender */, 1 /* eMultimedia */, out current) != 0 || current == null)
                return false;
            if (current.GetId(out var curId) != 0 || string.IsNullOrEmpty(curId))
                return false;
            return !string.Equals(curId, activeDeviceId, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
        finally
        {
            ReleaseCom(current);
        }
    }

    private void PollActiveAudioPids(IMMDevice device)
    {
        IAudioSessionManager2? mgr = null;
        IAudioSessionEnumerator? sessionEnum = null;
        try
        {
            Guid iidMgr = IidAudioSessionManager2;
            if (device.Activate(ref iidMgr, ClsCtxAll, IntPtr.Zero, out object mgrObj) != 0) return;
            mgr = (IAudioSessionManager2)mgrObj;
            if (mgr.GetSessionEnumerator(out sessionEnum) != 0 || sessionEnum == null) return;
            if (sessionEnum.GetCount(out int count) != 0) return;

            var pids = new List<uint>();
            for (int i = 0; i < count; i++)
            {
                IAudioSessionControl? ctrl = null;
                try
                {
                    if (sessionEnum.GetSession(i, out ctrl) != 0 || ctrl == null) continue;
                    if (ctrl.GetState(out int state) == 0 && state == 1 /* AudioSessionStateActive */ &&
                        ctrl is IAudioSessionControl2 ctrl2 &&
                        ctrl2.GetProcessId(out uint pid) == 0 && pid != 0)
                    {
                        pids.Add(pid);
                    }
                }
                finally
                {
                    ReleaseCom(ctrl);
                }
            }

            lock (_sync) _activeAudioPids = pids.ToArray();
        }
        catch { }
        finally
        {
            ReleaseCom(sessionEnum);
            ReleaseCom(mgr);
        }
    }

    private unsafe bool IngestSamples(IntPtr dataPtr, int frames, int channels, int bitsPerSample, bool isFloat)
    {
        float peak = 0f;
        if (isFloat && bitsPerSample == 32)
        {
            float* src = (float*)dataPtr;
            for (int f = 0; f < frames; f++)
            {
                float mono = 0f;
                int offset = f * channels;
                for (int c = 0; c < channels; c++) mono += src[offset + c];
                mono /= channels;
                float abs = MathF.Abs(mono);
                if (abs > peak) peak = abs;
                _ringBuffer[_ringPos] = mono;
                _ringPos = (_ringPos + 1) & (FftSize - 1);
            }
        }
        else if (bitsPerSample == 16)
        {
            short* src = (short*)dataPtr;
            const float inv = 1f / 32768f;
            for (int f = 0; f < frames; f++)
            {
                float mono = 0f;
                int offset = f * channels;
                for (int c = 0; c < channels; c++) mono += src[offset + c] * inv;
                mono /= channels;
                float abs = MathF.Abs(mono);
                if (abs > peak) peak = abs;
                _ringBuffer[_ringPos] = mono;
                _ringPos = (_ringPos + 1) & (FftSize - 1);
            }
        }
        return peak > 0.0008f;
    }

    private void ComputeSpectrumBands()
    {
        int start = _ringPos;
        for (int i = 0; i < FftSize; i++)
        {
            _fftReal[i] = _ringBuffer[(start + i) & (FftSize - 1)] * _hannWindow[i];
            _fftImag[i] = 0f;
        }

        FftInPlace(_fftReal, _fftImag);

        float nyquist = _sampleRate * 0.5f;
        const float minFreq = 42f;
        float maxFreq = MathF.Min(9200f, nyquist);
        float logMin = MathF.Log(minFreq);
        float logSpan = MathF.Log(maxFreq) - logMin;
        float sens = _sensitivity;
        int halfBins = FftSize / 2;

        Span<float> nextBands = stackalloc float[BandCount];
        for (int b = 0; b < BandCount; b++)
        {
            float f0 = MathF.Exp(logMin + logSpan * b / BandCount);
            float f1 = MathF.Exp(logMin + logSpan * (b + 1) / BandCount);
            int bin0 = Math.Clamp((int)(f0 * FftSize / _sampleRate), 1, halfBins - 1);
            int bin1 = Math.Clamp((int)MathF.Ceiling(f1 * FftSize / _sampleRate), bin0, halfBins - 1);

            float maxMag = 0f;
            for (int k = bin0; k <= bin1; k++)
            {
                float re = _fftReal[k];
                float im = _fftImag[k];
                float mag = MathF.Sqrt(re * re + im * im) / (FftSize * 0.25f);
                if (mag > maxMag) maxMag = mag;
            }

            // Perceptual treble boost so right-side high-frequency bars stay balanced and lively
            float norm = b / (float)(BandCount - 1);
            float tilt = 0.68f + 1.45f * norm * norm + 0.55f * norm;
            float scaled = MathF.Log10(1f + maxMag * 20f * tilt * sens) / 1.12f;
            nextBands[b] = Math.Clamp(scaled, 0f, 1f);
        }

        // Spatial 3-tap smoothing for silkier visual waves
        lock (_sync)
        {
            for (int b = 0; b < BandCount; b++)
            {
                float left = b > 0 ? nextBands[b - 1] : nextBands[b];
                float right = b < BandCount - 1 ? nextBands[b + 1] : nextBands[b];
                _rawBands[b] = left * 0.18f + nextBands[b] * 0.64f + right * 0.18f;
            }
        }
    }

    private static void FftInPlace(float[] real, float[] imag)
    {
        int n = real.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j)
            {
                (real[i], real[j]) = (real[j], real[i]);
                (imag[i], imag[j]) = (imag[j], imag[i]);
            }
        }

        for (int len = 2; len <= n; len <<= 1)
        {
            float angle = -2f * MathF.PI / len;
            float wLenR = MathF.Cos(angle);
            float wLenI = MathF.Sin(angle);
            int half = len >> 1;

            for (int i = 0; i < n; i += len)
            {
                float wR = 1f;
                float wI = 0f;
                for (int j = 0; j < half; j++)
                {
                    int u = i + j;
                    int v = u + half;
                    float tR = real[v] * wR - imag[v] * wI;
                    float tI = real[v] * wI + imag[v] * wR;
                    real[v] = real[u] - tR;
                    imag[v] = imag[u] - tI;
                    real[u] += tR;
                    imag[u] += tI;
                    float nextWR = wR * wLenR - wI * wLenI;
                    wI = wR * wLenI + wI * wLenR;
                    wR = nextWR;
                }
            }
        }
    }

    private static void ReleaseCom(object? obj)
    {
        if (obj != null && Marshal.IsComObject(obj))
        {
            try { Marshal.ReleaseComObject(obj); } catch { }
        }
    }

    public void Dispose() => Stop();

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct WaveFormatEx
    {
        public ushort wFormatTag;
        public ushort nChannels;
        public int nSamplesPerSec;
        public int nAvgBytesPerSec;
        public ushort nBlockAlign;
        public ushort wBitsPerSample;
        public ushort cbSize;
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        [PreserveSig] int OpenPropertyStore(int stgmAccess, out IntPtr properties);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out int state);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        [PreserveSig] int Initialize(int shareMode, int streamFlags, long hnsBufferDuration, long hnsPeriodicity, IntPtr format, IntPtr audioSessionGuid);
        [PreserveSig] int GetBufferSize(out uint numBufferFrames);
        [PreserveSig] int GetStreamLatency(out long phnsLatency);
        [PreserveSig] int GetCurrentPadding(out uint numPaddingFrames);
        [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closestMatch);
        [PreserveSig] int GetMixFormat(out IntPtr deviceFormatPointer);
        [PreserveSig] int GetDevicePeriod(out long defaultDevicePeriod, out long minimumDevicePeriod);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr eventHandle);
        [PreserveSig] int GetService(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
    }

    [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out IntPtr data, out uint numFramesToRead, out uint flags, out ulong devicePosition, out ulong qpcPosition);
        [PreserveSig] int ReleaseBuffer(uint numFramesRead);
        [PreserveSig] int GetNextPacketSize(out uint numFramesInNextPacket);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(IntPtr audioSessionGuid, uint streamFlags, out IntPtr sessionControl);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr audioSessionGuid, uint streamFlags, out IntPtr audioVolume);
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessionEnum);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int sessionCount);
        [PreserveSig] int GetSession(int sessionIndex, out IAudioSessionControl session);
    }

    [ComImport, Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl
    {
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string name);
        [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string value, [MarshalAs(UnmanagedType.LPStruct)] Guid eventContext);
        [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string path);
        [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string value, [MarshalAs(UnmanagedType.LPStruct)] Guid eventContext);
        [PreserveSig] int GetGroupingParam(out Guid groupingParam);
        [PreserveSig] int SetGroupingParam([MarshalAs(UnmanagedType.LPStruct)] Guid Override, [MarshalAs(UnmanagedType.LPStruct)] Guid eventContext);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr client);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr client);
    }

    [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        // IAudioSessionControl slots
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string name);
        [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string value, [MarshalAs(UnmanagedType.LPStruct)] Guid eventContext);
        [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string path);
        [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string value, [MarshalAs(UnmanagedType.LPStruct)] Guid eventContext);
        [PreserveSig] int GetGroupingParam(out Guid groupingParam);
        [PreserveSig] int SetGroupingParam([MarshalAs(UnmanagedType.LPStruct)] Guid Override, [MarshalAs(UnmanagedType.LPStruct)] Guid eventContext);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr client);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr client);
        // IAudioSessionControl2 slots
        [PreserveSig] int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string retVal);
        [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string retVal);
        [PreserveSig] int GetProcessId(out uint retVal);
        [PreserveSig] int IsSystemSoundsSession();
        [PreserveSig] int SetDuckingPreference(bool optOut);
    }
}
