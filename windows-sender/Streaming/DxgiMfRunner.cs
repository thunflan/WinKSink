using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using LumaDesk.Display;
using LumaDesk.Protocol;
using SharpGen.Runtime;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using Vortice.MediaFoundation;

namespace LumaDesk.Streaming;

/// <summary>
/// Motor nativo de captura e codificação GPU in-process inspirado diretamente no código do Sunshine
/// (display_base.cpp + display_vram.cpp + stream.cpp), mantendo 100% Zero-ADM no Windows:
///
/// 1. Captura orientada a eventos via DXGI Desktop Duplication (IDXGIOutputDuplication):
///    - Em movimento: frame-pacing preciso com timeBeginPeriod(1) + AcquireNextFrame(0ms) (sem dupla espera!).
///    - Em tela estática: AcquireNextFrame(100ms) acorda em <1ms no instante exato em que a GPU atualiza a tela.
/// 2. Zero-Copy na VRAM com Ring Buffer de 3 texturas NV12 (ID3D11VideoProcessor BGRA -> NV12):
///    - Evita stall entre a captura do quadro N+1 e a codificação assíncrona do quadro N na GPU.
/// 3. Codificação direta via Media Foundation Hardware MFT (NVENC / Intel QSV / AMD AMF):
///    - MF_LOW_LATENCY = 1 + CODECAPI_AVLowLatencyMode = TRUE + B-frames = 0 + IDR instantâneo.
/// 4. Envio UDP+FEC desacoplado em thread de alta prioridade com fila de 2 quadros (DropOldest).
/// </summary>
public sealed class DxgiMfRunner
{
    private static readonly Guid MFVideoFormat_H264 = new("34363248-0000-0010-8000-00AA00389B71");
    private static readonly Guid MFVideoFormat_HEVC = new("43564548-0000-0010-8000-00AA00389B71");
    private static readonly Guid MFVideoFormat_NV12 = new("3231564E-0000-0010-8000-00AA00389B71");

    private static readonly Guid MFT_FRIENDLY_NAME_Attribute = new("314FFBAE-5B41-4C95-9C19-4E7D586FACE3");
    private static readonly Guid CODECAPI_AVLowLatencyMode = new("9C27891A-ED7A-40E1-88E8-B22727A024EE");
    private static readonly Guid CODECAPI_AVEncCommonRateControlMode = new("1C0608E9-370C-4710-8A58-CB6181C8D02F");
    private static readonly Guid CODECAPI_AVEncCommonMeanBitRate = new("F7222374-2144-4815-B550-A37F8E12EE52");
    private static readonly Guid CODECAPI_AVEncCommonMaxBitRate = new("9651EAE4-39B9-4EBF-85EF-D7F444EC7465");
    private static readonly Guid CODECAPI_AVEncMPVDefaultBPictureCount = new("8D390AAC-DC5C-4200-B57F-814D04BABAB2");
    private static readonly Guid CODECAPI_AVEncMPVGOPSize = new("95F31B26-95A4-41AA-9303-246A7FC6EEF1");
    private static readonly Guid CODECAPI_AVEncVideoForceKeyFrame = new("398C1B98-8353-475A-9EF2-8F265D260345");
    private static readonly Guid CODECAPI_AVEncCommonQualityVsSpeed = new("98332DF8-03CD-476B-89FA-3F9E442DEC9F");
    private static readonly Guid CODECAPI_AVEncH264CABACEnable = new("EE6CAD62-D305-4248-A50E-E1B255F7CAF8");
    private static readonly Guid IID_ID3D11Texture2D = new("6F15AAF2-D208-4E89-9AB4-489535D34F9C");

    private const uint MFT_ENUM_FLAG_SYNCMFT = 0x00000001;
    private const uint MFT_ENUM_FLAG_ASYNCMFT = 0x00000002;
    private const uint MFT_ENUM_FLAG_HARDWARE = 0x00000004;
    private const uint MFT_ENUM_FLAG_SORTANDFILTER = 0x00000040;
    private const int RING_SIZE = 3;

    private const uint ES_CONTINUOUS = 0x80000000;
    private const uint ES_DISPLAY_REQUIRED = 0x00000002;
    private const uint CURSOR_SHOWING = 0x00000001;
    private const uint DI_NORMAL = 0x0003;

    [DllImport("winmm.dll")]
    private static extern uint timeBeginPeriod(uint uPeriod);

    [DllImport("winmm.dll")]
    private static extern uint timeEndPeriod(uint uPeriod);

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint esFlags);

    [DllImport("user32.dll")]
    private static extern bool GetCursorInfo(ref CURSORINFO pci);

    [DllImport("user32.dll")]
    private static extern bool GetIconInfo(IntPtr hIcon, out ICONINFO piconinfo);

    [DllImport("user32.dll")]
    private static extern bool DrawIconEx(
        IntPtr hdc, int xLeft, int yTop, IntPtr hIcon,
        int cxWidth, int cyHeight, uint istepIfAniCur,
        IntPtr hbrFlickerFreeDraw, uint diFlags);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct CURSORINFO
    {
        public int cbSize;
        public uint flags;
        public IntPtr hCursor;
        public POINT ptScreenPos;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        public bool fIcon;
        public int xHotspot;
        public int yHotspot;
        public IntPtr hbmMask;
        public IntPtr hbmColor;
    }

    private readonly record struct PendingUdpPacket(byte[] Data, byte Flags, long PtsUs);

    private static readonly object MfInitLock = new();
    private static bool _mfStarted;

    private volatile bool _forceIdrPending;
    public string ActiveEncoderLabel { get; private set; } = "DXGI+GPU";

    public void RequestImmediateIdr() => _forceIdrPending = true;

    public Task<FfmpegRunOutcome> RunOnceAsync(
        FfmpegStreamSpec spec,
        LumaFrameWriter writer,
        Func<bool> isRestartRequested,
        Action<string> log,
        CancellationToken token,
        Action<byte[], byte, long>? udpVideoSink = null,
        Action? onFirstFrameEmitted = null)
    {
        return Task.Factory.StartNew(
            () => RunBlocking(spec, writer, isRestartRequested, log, token, udpVideoSink, onFirstFrameEmitted),
            token,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
    }

    private FfmpegRunOutcome RunBlocking(
        FfmpegStreamSpec spec,
        LumaFrameWriter writer,
        Func<bool> isRestartRequested,
        Action<string> log,
        CancellationToken token,
        Action<byte[], byte, long>? udpVideoSink,
        Action? onFirstFrameEmitted)
    {
        EnsureMfStarted();

        bool timerRaised = false;
        try
        {
            timeBeginPeriod(1);
            timerRaised = true;
            SetThreadExecutionState(ES_CONTINUOUS | ES_DISPLAY_REQUIRED);
            try { Thread.CurrentThread.Priority = ThreadPriority.AboveNormal; } catch { }

            return RunPipelineCore(spec, writer, isRestartRequested, log, token, udpVideoSink, onFirstFrameEmitted);
        }
        finally
        {
            try { Thread.CurrentThread.Priority = ThreadPriority.Normal; } catch { }
            try { SetThreadExecutionState(ES_CONTINUOUS); } catch { }
            if (timerRaised) try { timeEndPeriod(1); } catch { }
        }
    }

    private FfmpegRunOutcome RunPipelineCore(
        FfmpegStreamSpec spec,
        LumaFrameWriter writer,
        Func<bool> isRestartRequested,
        Action<string> log,
        CancellationToken token,
        Action<byte[], byte, long>? udpVideoSink,
        Action? onFirstFrameEmitted)
    {
        bool isHevc = string.Equals(spec.Codec, "hevc", StringComparison.OrdinalIgnoreCase);
        var codecFlag = isHevc ? LumaFrameProtocol.FlagHevc : (byte)0;
        var outSubtype = isHevc ? MFVideoFormat_HEVC : MFVideoFormat_H264;
        var videoCodec = isHevc ? VideoCodec.Hevc : VideoCodec.Avc;

        // Múltiplo de 8 evita E_INVALIDARG/travamento no Intel QSV MFT (ex.: 1920x1080 permanece exato; 810 -> 808)
        int outW = Math.Max(16, (int)(spec.Monitor.Width * (spec.ScalePercent / 100.0)) & ~7);
        int outH = Math.Max(16, (int)(spec.Monitor.Height * (spec.ScalePercent / 100.0)) & ~7);
        int fps = Math.Clamp(spec.Fps, 30, 144);
        int bitrateBps = ParseBitrateBps(spec.Bitrate);
        int gop = spec.UseUdpFec ? Math.Max(30, fps) : Math.Max(60, fps * 2);

        IDXGIFactory1? factory = null;
        IDXGIAdapter1? adapter = null;
        IDXGIOutput1? output1 = null;
        ID3D11Device? d3dDevice = null;
        ID3D11DeviceContext? d3dContext = null;
        IDXGIOutputDuplication? duplication = null;
        ID3D11VideoDevice? videoDevice = null;
        ID3D11VideoContext? videoContext = null;
        ID3D11VideoProcessorEnumerator? vpEnum = null;
        ID3D11VideoProcessor? vp = null;
        ID3D11Texture2D? bgraCleanTex = null;
        ID3D11Texture2D? bgraTex = null;
        bool gdiCursorEnabled = false;
        ID3D11VideoProcessorInputView? vpInView = null;
        var nv12Ring = new ID3D11Texture2D?[RING_SIZE];
        var vpOutViews = new ID3D11VideoProcessorOutputView?[RING_SIZE];
        IMFDXGIDeviceManager? dxgiManager = null;
        IMFTransform? encoder = null;
        Channel<PendingUdpPacket>? udpChannel = null;
        Task? udpSenderTask = null;

        try
        {
            factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
            if (!FindAdapterAndOutput(factory, spec.Monitor, out adapter, out output1))
            {
                log("[DXGI-HW] Monitor não localizado via DXGI; usando fallback FFmpeg.");
                return FfmpegRunOutcome.Failed;
            }

            var creationFlags = DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport;
            FeatureLevel[] levels = [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0, FeatureLevel.Level_10_1];
            var hr = D3D11.D3D11CreateDevice(
                adapter,
                DriverType.Unknown,
                creationFlags,
                levels,
                out d3dDevice,
                out _,
                out d3dContext);

            if (hr.Failure || d3dDevice == null || d3dContext == null)
            {
                log($"[DXGI-HW] D3D11CreateDevice falhou ({hr}); usando fallback FFmpeg.");
                return FfmpegRunOutcome.Failed;
            }

            using (var mt = d3dDevice.QueryInterfaceOrNull<ID3D11Multithread>())
            {
                mt?.SetMultithreadProtected(true);
            }

            duplication = output1!.DuplicateOutput(d3dDevice);
            var dupDesc = duplication.Description;
            int srcW = dupDesc.ModeDescription.Width > 0 ? (int)dupDesc.ModeDescription.Width : Math.Max(16, spec.Monitor.Width);
            int srcH = dupDesc.ModeDescription.Height > 0 ? (int)dupDesc.ModeDescription.Height : Math.Max(16, spec.Monitor.Height);

            videoDevice = d3dDevice.QueryInterfaceOrNull<ID3D11VideoDevice>();
            videoContext = d3dContext.QueryInterfaceOrNull<ID3D11VideoContext>();
            if (videoDevice == null || videoContext == null)
            {
                log("[DXGI-HW] ID3D11VideoDevice indisponível; usando fallback FFmpeg.");
                return FfmpegRunOutcome.Failed;
            }

            bgraCleanTex = d3dDevice.CreateTexture2D(new Texture2DDescription
            {
                Width = (uint)srcW,
                Height = (uint)srcH,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.ShaderResource
            });

            try
            {
                bgraTex = d3dDevice.CreateTexture2D(new Texture2DDescription
                {
                    Width = (uint)srcW,
                    Height = (uint)srcH,
                    MipLevels = 1,
                    ArraySize = 1,
                    Format = Format.B8G8R8A8_UNorm,
                    SampleDescription = new SampleDescription(1, 0),
                    Usage = ResourceUsage.Default,
                    BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
                    MiscFlags = ResourceOptionFlags.GdiCompatible
                });
                gdiCursorEnabled = true;
            }
            catch
            {
                bgraTex = d3dDevice.CreateTexture2D(new Texture2DDescription
                {
                    Width = (uint)srcW,
                    Height = (uint)srcH,
                    MipLevels = 1,
                    ArraySize = 1,
                    Format = Format.B8G8R8A8_UNorm,
                    SampleDescription = new SampleDescription(1, 0),
                    Usage = ResourceUsage.Default,
                    BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource
                });
                gdiCursorEnabled = false;
            }

            var contentDesc = new VideoProcessorContentDescription
            {
                InputFrameFormat = VideoFrameFormat.Progressive,
                InputWidth = (uint)srcW,
                InputHeight = (uint)srcH,
                OutputWidth = (uint)outW,
                OutputHeight = (uint)outH,
                InputFrameRate = new Rational((uint)fps, 1),
                OutputFrameRate = new Rational((uint)fps, 1),
                Usage = VideoUsage.PlaybackNormal
            };
            vpEnum = videoDevice.CreateVideoProcessorEnumerator(contentDesc);
            vp = videoDevice.CreateVideoProcessor(vpEnum, 0);

            vpInView = videoDevice.CreateVideoProcessorInputView(
                bgraTex,
                vpEnum,
                new VideoProcessorInputViewDescription
                {
                    ViewDimension = VideoProcessorInputViewDimension.Texture2D,
                    Texture2D = new Texture2DVideoProcessorInputView { MipSlice = 0, ArraySlice = 0 }
                });

            // Ring buffer de 3 texturas NV12 na VRAM (mesmo padrão Zero-Copy do Sunshine)
            for (int i = 0; i < RING_SIZE; i++)
            {
                nv12Ring[i] = d3dDevice.CreateTexture2D(new Texture2DDescription
                {
                    Width = (uint)outW,
                    Height = (uint)outH,
                    MipLevels = 1,
                    ArraySize = 1,
                    Format = Format.NV12,
                    SampleDescription = new SampleDescription(1, 0),
                    Usage = ResourceUsage.Default,
                    BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource
                });
                vpOutViews[i] = videoDevice.CreateVideoProcessorOutputView(
                    nv12Ring[i]!,
                    vpEnum,
                    new VideoProcessorOutputViewDescription
                    {
                        ViewDimension = VideoProcessorOutputViewDimension.Texture2D,
                        Texture2D = new Texture2DVideoProcessorOutputView { MipSlice = 0 }
                    });
            }

            dxgiManager = MediaFactory.MFCreateDXGIDeviceManager();
            dxgiManager.ResetDevice(d3dDevice);

            if (!CreateHardwareEncoderMft(outSubtype, spec.EncoderChoice, dxgiManager, outW, outH, fps, bitrateBps, gop, isHevc, out encoder, out bool isAsync, out string friendlyName))
            {
                log("[DXGI-HW] Nenhum Hardware Encoder MFT compatível encontrado; usando fallback FFmpeg.");
                return FfmpegRunOutcome.Failed;
            }

            ActiveEncoderLabel = ShortFriendlyEncoder(friendlyName);
            var modeTag = spec.UseUdpFec && udpVideoSink != null ? "UDP+FEC" : "TCP";
            log($"[DXGI-HW/{modeTag}] Motor nativo ativo: {friendlyName} • {outW}×{outH}@{fps} • {spec.Bitrate} (Zero-Copy GPU)");

            // Canal UDP desacoplado de alta prioridade (fila de 2 quadros DropOldest: rede nunca trava o encoder!)
            if (spec.UseUdpFec && udpVideoSink != null)
            {
                udpChannel = Channel.CreateBounded<PendingUdpPacket>(new BoundedChannelOptions(2)
                {
                    FullMode = BoundedChannelFullMode.DropOldest,
                    SingleReader = true,
                    SingleWriter = true
                });
                var chReader = udpChannel.Reader;
                udpSenderTask = Task.Factory.StartNew(async () =>
                {
                    try { Thread.CurrentThread.Priority = ThreadPriority.Highest; } catch { }
                    try
                    {
                        await foreach (var f in chReader.ReadAllAsync(token))
                        {
                            udpVideoSink(f.Data, f.Flags, f.PtsUs);
                        }
                    }
                    catch { }
                }, token, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();
            }

            writer.WriteStreamConfig(isHevc ? "hevc" : "h264", outW, outH, fps);

            encoder!.ProcessMessage(TMessageType.MessageNotifyBeginStreaming, UIntPtr.Zero);
            encoder.ProcessMessage(TMessageType.MessageNotifyStartOfStream, UIntPtr.Zero);

            var splitter = new AnnexBSplitter(videoCodec);
            var aus = new List<AccessUnit>(4);
            byte[]? lastConfig = null;
            var startTicks = Stopwatch.GetTimestamp();
            long frameDurationHns = 10_000_000L / fps;
            double frameIntervalTicks = Stopwatch.Frequency / (double)fps;

            // Estado do frame-pacing group (inspirado diretamente em display_base.cpp do Sunshine)
            long pacingGroupStartTicks = 0;
            long pacingGroupFrames = 0;
            bool hasFirstFrame = false;
            bool hwCursorVisible = true;
            long frameIndex = 0;
            long lastEncodedTicks = 0;
            long encodedFramesCount = 0;

            var eventGen = isAsync ? encoder.QueryInterfaceOrNull<IMFMediaEventGenerator>() : null;
            var codecApi = QueryCodecApi(encoder);

            bool CaptureNextIntoRing(out int slotIdx)
            {
                slotIdx = (int)(frameIndex % RING_SIZE);
                bool gotNewFrame = false;

                // Se estamos num grupo de movimento ativo, espera até o instante exato do próximo frame e faz AcquireNextFrame(0ms)
                if (pacingGroupStartTicks > 0)
                {
                    long targetTicks = pacingGroupStartTicks + (long)(pacingGroupFrames * frameIntervalTicks);
                    long now = Stopwatch.GetTimestamp();
                    long remainTicks = targetTicks - now;
                    if (remainTicks > 0)
                    {
                        double remainMs = remainTicks * 1000.0 / Stopwatch.Frequency;
                        if (remainMs >= 1.5)
                        {
                            token.WaitHandle.WaitOne((int)(remainMs - 0.5));
                        }
                        if (token.IsCancellationRequested || isRestartRequested()) return false;
                    }
                    else
                    {
                        pacingGroupStartTicks = 0;
                        pacingGroupFrames = 0;
                    }

                    if (pacingGroupStartTicks > 0)
                    {
                        var st = TryAcquireFrame(duplication, d3dContext, bgraCleanTex, 0, ref hwCursorVisible);
                        if (st == AcquireStatus.Ok)
                        {
                            hasFirstFrame = true;
                            gotNewFrame = true;
                            pacingGroupFrames++;
                        }
                        else if (st == AcquireStatus.AccessLost)
                        {
                            throw new InvalidOperationException("DXGI_ERROR_ACCESS_LOST");
                        }
                        else
                        {
                            pacingGroupStartTicks = 0;
                            pacingGroupFrames = 0;
                        }
                    }
                }

                // Se não houve quadro no grupo de pacing (ou tela parada), aguarda evento real da GPU até 80ms!
                if (!gotNewFrame)
                {
                    var st = TryAcquireFrame(duplication, d3dContext, bgraCleanTex, 80, ref hwCursorVisible);
                    if (st == AcquireStatus.Ok)
                    {
                        hasFirstFrame = true;
                        gotNewFrame = true;
                        pacingGroupStartTicks = Stopwatch.GetTimestamp();
                        pacingGroupFrames = 1;
                    }
                    else if (st == AcquireStatus.AccessLost)
                    {
                        throw new InvalidOperationException("DXGI_ERROR_ACCESS_LOST");
                    }
                    else
                    {
                        long now = Stopwatch.GetTimestamp();
                        double sinceStartMs = (now - startTicks) * 1000.0 / Stopwatch.Frequency;
                        double sinceLastMs = (now - lastEncodedTicks) * 1000.0 / Stopwatch.Frequency;
                        // Enquanto ainda não emitiu o 1º quadro, permite enviar frames iniciais mesmo com tela estática
                        // para destravar o priming de MFTs assíncronos (Intel QSV / NVENC)
                        if (encodedFramesCount > 0)
                        {
                            if (!hasFirstFrame || (!_forceIdrPending && sinceLastMs < 500.0))
                            {
                                return false;
                            }
                        }
                        else if (!hasFirstFrame && sinceStartMs >= 2000.0)
                        {
                            throw new InvalidOperationException("DXGI_NO_INITIAL_FRAME");
                        }
                    }
                }

                d3dContext.CopyResource(bgraTex, bgraCleanTex);
                if (gdiCursorEnabled && hwCursorVisible)
                {
                    DrawHardwareCursor(bgraTex, spec.Monitor);
                }

                var stream = new VideoProcessorStream
                {
                    Enable = true,
                    InputSurface = vpInView
                };
                videoContext.VideoProcessorBlt(vp, vpOutViews[slotIdx]!, 0, 1, [stream]);
                d3dContext.Flush();
                lastEncodedTicks = Stopwatch.GetTimestamp();
                return true;
            }

            try
            {
                const int MF_EVENT_FLAG_NO_WAIT = 1;
                const int MF_E_NO_EVENTS_AVAILABLE = unchecked((int)0xC00D3E80);

                if (isAsync && eventGen != null)
                {
                    while (!token.IsCancellationRequested && !isRestartRequested())
                    {
                        if (!factory.IsCurrent)
                            throw new InvalidOperationException("DXGI_FACTORY_NOT_CURRENT");

                        IMFMediaEvent? ev = null;
                        try
                        {
                            ev = eventGen.GetEvent(MF_EVENT_FLAG_NO_WAIT);
                        }
                        catch (SharpGenException sge) when (sge.HResult == MF_E_NO_EVENTS_AVAILABLE)
                        {
                            token.WaitHandle.WaitOne(2);
                        }

                        if (ev != null)
                        {
                            try
                            {
                                var evType = ev.EventType;
                                if (evType == MediaEventTypes.TransformNeedInput)
                                {
                                    int slotIdx = 0;
                                    while (!token.IsCancellationRequested && !isRestartRequested())
                                    {
                                        if (CaptureNextIntoRing(out slotIdx)) break;
                                    }
                                    if (token.IsCancellationRequested || isRestartRequested()) break;

                                    if (_forceIdrPending && codecApi != null)
                                    {
                                        _forceIdrPending = false;
                                        TrySetCodecApiUInt32(codecApi, CODECAPI_AVEncVideoForceKeyFrame, 1);
                                    }

                                    long sampleTimeHns = frameIndex++ * frameDurationHns;
                                    SubmitD3D11Sample(encoder, nv12Ring[slotIdx]!, sampleTimeHns, frameDurationHns);
                                }
                                else if (evType == MediaEventTypes.TransformHaveOutput)
                                {
                                    int emitted = DrainOutputSample(encoder, splitter, aus, writer, udpChannel?.Writer, codecFlag, startTicks, ref lastConfig);
                                    if (emitted > 0)
                                    {
                                        if (encodedFramesCount == 0)
                                        {
                                            log("[DXGI-HW] 1º quadro codificado e enviado ao tablet!");
                                            onFirstFrameEmitted?.Invoke();
                                        }
                                        encodedFramesCount += emitted;
                                    }
                                }
                            }
                            finally
                            {
                                ev.Dispose();
                            }
                        }

                        long nowTicks = Stopwatch.GetTimestamp();
                        if (encodedFramesCount == 0 && (nowTicks - startTicks) * 1000.0 / Stopwatch.Frequency >= 2500.0)
                        {
                            log("[DXGI-HW] 0 quadros codificados em 2,5s — alternando automaticamente para FFmpeg.");
                            return FfmpegRunOutcome.Failed;
                        }
                    }
                }
                else
                {
                    while (!token.IsCancellationRequested && !isRestartRequested())
                    {
                        if (!factory.IsCurrent)
                            throw new InvalidOperationException("DXGI_FACTORY_NOT_CURRENT");

                        if (!CaptureNextIntoRing(out int slotIdx)) continue;
                        if (token.IsCancellationRequested || isRestartRequested()) break;

                        if (_forceIdrPending && codecApi != null)
                        {
                            _forceIdrPending = false;
                            TrySetCodecApiUInt32(codecApi, CODECAPI_AVEncVideoForceKeyFrame, 1);
                        }

                        long sampleTimeHns = frameIndex++ * frameDurationHns;
                        SubmitD3D11Sample(encoder, nv12Ring[slotIdx]!, sampleTimeHns, frameDurationHns);
                        int emitted = DrainOutputSample(encoder, splitter, aus, writer, udpChannel?.Writer, codecFlag, startTicks, ref lastConfig);
                        if (emitted > 0)
                        {
                            if (encodedFramesCount == 0)
                            {
                                log("[DXGI-HW] 1º quadro codificado e enviado ao tablet!");
                                onFirstFrameEmitted?.Invoke();
                            }
                            encodedFramesCount += emitted;
                        }

                        long nowTicks = Stopwatch.GetTimestamp();
                        if (encodedFramesCount == 0 && (nowTicks - startTicks) * 1000.0 / Stopwatch.Frequency >= 2500.0)
                        {
                            log("[DXGI-HW] 0 quadros codificados em 2,5s — alternando automaticamente para FFmpeg.");
                            return FfmpegRunOutcome.Failed;
                        }
                    }
                }
            }
            finally
            {
                udpChannel?.Writer.TryComplete();
                if (udpSenderTask != null) try { udpSenderTask.Wait(200); } catch { }
                if (codecApi != null) try { Marshal.ReleaseComObject(codecApi); } catch { }
                eventGen?.Dispose();
                try { encoder.ProcessMessage(TMessageType.MessageNotifyEndOfStream, UIntPtr.Zero); } catch { }
                try { encoder.ProcessMessage(TMessageType.MessageNotifyEndStreaming, UIntPtr.Zero); } catch { }
            }

            if (token.IsCancellationRequested) return FfmpegRunOutcome.Stopped;
            if (isRestartRequested()) return FfmpegRunOutcome.RestartRequested;
            return FfmpegRunOutcome.Failed;
        }
        catch (OperationCanceledException)
        {
            return FfmpegRunOutcome.Stopped;
        }
        catch (IOException)
        {
            return FfmpegRunOutcome.Failed;
        }
        catch (InvalidOperationException ex) when (ex.Message is "DXGI_ERROR_ACCESS_LOST" or "DXGI_FACTORY_NOT_CURRENT")
        {
            log("[DXGI-HW] Superfície DXGI alterada pelo Windows; reinicializando captura...");
            return FfmpegRunOutcome.RestartRequested;
        }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested) return FfmpegRunOutcome.Stopped;
            if (isRestartRequested()) return FfmpegRunOutcome.RestartRequested;
            log($"[DXGI-HW] Falha no motor nativo ({ex.Message}); alternando para FFmpeg...");
            return FfmpegRunOutcome.Failed;
        }
        finally
        {
            encoder?.Dispose();
            dxgiManager?.Dispose();
            for (int i = 0; i < RING_SIZE; i++)
            {
                vpOutViews[i]?.Dispose();
                nv12Ring[i]?.Dispose();
            }
            vpInView?.Dispose();
            vp?.Dispose();
            vpEnum?.Dispose();
            bgraTex?.Dispose();
            bgraCleanTex?.Dispose();
            videoContext?.Dispose();
            videoDevice?.Dispose();
            duplication?.Dispose();
            d3dContext?.Dispose();
            d3dDevice?.Dispose();
            output1?.Dispose();
            adapter?.Dispose();
            factory?.Dispose();
        }
    }

    private enum AcquireStatus { Ok, Timeout, AccessLost }

    private static AcquireStatus TryAcquireFrame(
        IDXGIOutputDuplication duplication,
        ID3D11DeviceContext d3dContext,
        ID3D11Texture2D bgraCleanTex,
        int timeoutMs,
        ref bool hwCursorVisible)
    {
        var result = duplication.AcquireNextFrame((uint)timeoutMs, out var frameInfo, out var desktopRes);
        if (result.Success && desktopRes != null)
        {
            try
            {
                if (frameInfo.LastMouseUpdateTime != 0)
                {
                    hwCursorVisible = frameInfo.PointerPosition.Visible;
                }
                using var desktopTex = desktopRes.QueryInterface<ID3D11Texture2D>();
                d3dContext.CopyResource(bgraCleanTex, desktopTex);
                return AcquireStatus.Ok;
            }
            finally
            {
                desktopRes.Dispose();
                try { duplication.ReleaseFrame(); } catch { }
            }
        }

        if (result.Code == Vortice.DXGI.ResultCode.WaitTimeout.Code)
            return AcquireStatus.Timeout;

        if (result.Code == Vortice.DXGI.ResultCode.AccessLost.Code ||
            result.Code == Vortice.DXGI.ResultCode.AccessDenied.Code)
            return AcquireStatus.AccessLost;

        result.CheckError();
        return AcquireStatus.Timeout;
    }

    private static void DrawHardwareCursor(ID3D11Texture2D bgraTex, MonitorTarget monitor)
    {
        try
        {
            var ci = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
            if (!GetCursorInfo(ref ci) || (ci.flags & CURSOR_SHOWING) == 0 || ci.hCursor == IntPtr.Zero)
                return;

            int relX = ci.ptScreenPos.X - monitor.X;
            int relY = ci.ptScreenPos.Y - monitor.Y;
            if (relX < -64 || relY < -64 || relX >= monitor.Width + 64 || relY >= monitor.Height + 64)
                return;

            int hotX = 0, hotY = 0;
            if (GetIconInfo(ci.hCursor, out var ii))
            {
                hotX = ii.xHotspot;
                hotY = ii.yHotspot;
                if (ii.hbmMask != IntPtr.Zero) DeleteObject(ii.hbmMask);
                if (ii.hbmColor != IntPtr.Zero) DeleteObject(ii.hbmColor);
            }

            using var surface = bgraTex.QueryInterfaceOrNull<IDXGISurface1>();
            if (surface == null) return;
            IntPtr hdc = surface.GetDC(false);
            try
            {
                DrawIconEx(hdc, relX - hotX, relY - hotY, ci.hCursor, 0, 0, 0, IntPtr.Zero, DI_NORMAL);
            }
            finally
            {
                surface.ReleaseDC(null);
            }
        }
        catch { }
    }

    private static void SubmitD3D11Sample(IMFTransform encoder, ID3D11Texture2D nv12Tex, long sampleTimeHns, long durationHns)
    {
        using var sample = MediaFactory.MFCreateSample();
        using var buffer = MediaFactory.MFCreateDXGISurfaceBuffer(IID_ID3D11Texture2D, nv12Tex, 0, false);
        using (var buf2d = buffer.QueryInterfaceOrNull<IMF2DBuffer>())
        {
            if (buf2d != null)
            {
                buffer.CurrentLength = (int)buf2d.ContiguousLength;
            }
        }
        sample.AddBuffer(buffer);
        sample.SampleTime = sampleTimeHns;
        sample.SampleDuration = durationHns;
        encoder.ProcessInput(0, sample, 0);
    }

    private static int DrainOutputSample(
        IMFTransform encoder,
        AnnexBSplitter splitter,
        List<AccessUnit> aus,
        LumaFrameWriter writer,
        ChannelWriter<PendingUdpPacket>? udpQueue,
        byte codecFlag,
        long startTicks,
        ref byte[]? lastConfig)
    {
        var streamInfo = encoder.GetOutputStreamInfo(0);
        bool mftProvidesSample = (streamInfo.Flags & (int)(OutputStreamInfoFlags.OutputStreamProvidesSamples | OutputStreamInfoFlags.OutputStreamCanProvideSamples)) != 0;

        IMFSample? allocatedSample = null;
        int emittedCount = 0;
        try
        {
            var outBuf = new OutputDataBuffer { StreamID = 0 };
            if (!mftProvidesSample)
            {
                allocatedSample = MediaFactory.MFCreateSample();
                using var memBuf = MediaFactory.MFCreateMemoryBuffer(Math.Max(256 * 1024, streamInfo.Size));
                allocatedSample.AddBuffer(memBuf);
                outBuf.Sample = allocatedSample;
            }

            var res = encoder.ProcessOutput(ProcessOutputFlags.None, 1, ref outBuf, out _);
            if (res.Failure || outBuf.Sample == null) return 0;

            var sample = outBuf.Sample;
            try
            {
                using var contiguous = sample.ConvertToContiguousBuffer();
                contiguous.Lock(out IntPtr ptr, out _, out int curLen);
                try
                {
                    if (curLen <= 0 || ptr == IntPtr.Zero) return 0;
                    var raw = new byte[curLen];
                    Marshal.Copy(ptr, raw, 0, curLen);

                    aus.Clear();
                    splitter.Push(raw, aus);
                    splitter.FlushPending(aus);

                    long ptsUs = (Stopwatch.GetTimestamp() - startTicks) * 1_000_000L / Stopwatch.Frequency;
                    foreach (var au in aus)
                    {
                        if (au.Config.Length > 0)
                        {
                            bool changed = lastConfig == null || !au.Config.AsSpan().SequenceEqual(lastConfig);
                            if (changed || au.IsKeyframe)
                            {
                                lastConfig = au.Config;
                                writer.WriteFrame(LumaFrameProtocol.TypeVideoConfig, codecFlag, au.Config, ptsUs);
                            }
                        }
                        else if (au.IsKeyframe && lastConfig != null)
                        {
                            writer.WriteFrame(LumaFrameProtocol.TypeVideoConfig, codecFlag, lastConfig, ptsUs);
                        }

                        if (au.Data.Length > 0)
                        {
                            byte flags = codecFlag;
                            if (au.IsKeyframe) flags |= LumaFrameProtocol.FlagKeyframe;
                            // Keyframes (IDR) sempre via TCP confiável (elimina tela preta por perda de burst UDP);
                            // P-frames voam via UDP+FEC sem head-of-line blocking!
                            if (udpQueue != null && !au.IsKeyframe)
                                udpQueue.TryWrite(new PendingUdpPacket(au.Data, flags, ptsUs));
                            else
                                writer.WriteFrame(LumaFrameProtocol.TypeVideoFrame, flags, au.Data, ptsUs);
                            emittedCount++;
                        }
                    }
                }
                finally
                {
                    contiguous.Unlock();
                }
            }
            finally
            {
                if (!ReferenceEquals(sample, allocatedSample))
                    sample.Dispose();
            }
        }
        finally
        {
            allocatedSample?.Dispose();
        }
        return emittedCount;
    }

    private static bool CreateHardwareEncoderMft(
        Guid outSubtype,
        int encoderChoice,
        IMFDXGIDeviceManager dxgiManager,
        int width,
        int height,
        int fps,
        int bitrateBps,
        int gop,
        bool isHevc,
        out IMFTransform? encoder,
        out bool isAsync,
        out string friendlyName)
    {
        encoder = null;
        isAsync = false;
        friendlyName = "";

        var outTypeInfo = new RegisterTypeInfo
        {
            GuidMajorType = MediaTypeGuids.Video,
            GuidSubtype = outSubtype
        };

        var flags = MFT_ENUM_FLAG_HARDWARE | MFT_ENUM_FLAG_ASYNCMFT | MFT_ENUM_FLAG_SYNCMFT | MFT_ENUM_FLAG_SORTANDFILTER;
        MediaFactory.MFTEnumEx(
            TransformCategoryGuids.VideoEncoder,
            flags,
            null,
            outTypeInfo,
            out IntPtr ppActivate,
            out uint count);

        if (count == 0 || ppActivate == IntPtr.Zero) return false;

        var activates = new List<IMFActivate>((int)count);
        try
        {
            for (int i = 0; i < count; i++)
            {
                IntPtr ptr = Marshal.ReadIntPtr(ppActivate, i * IntPtr.Size);
                if (ptr != IntPtr.Zero) activates.Add(new IMFActivate(ptr));
            }
        }
        finally
        {
            Marshal.FreeCoTaskMem(ppActivate);
        }

        try
        {
            foreach (var act in activates)
            {
                string name = "";
                try { name = act.GetString(MFT_FRIENDLY_NAME_Attribute) ?? ""; } catch { }
                if (!MatchesEncoderChoice(name, encoderChoice)) continue;

                IMFTransform? mft = null;
                try
                {
                    act.ActivateObject(out mft);
                    if (mft == null) continue;

                    bool asyncMft = false;
                    using (var attrs = mft.Attributes)
                    {
                        if (attrs != null)
                        {
                            try
                            {
                                asyncMft = attrs.GetUInt32(TransformAttributeKeys.TransformAsync) != 0;
                                if (asyncMft)
                                    attrs.Set(TransformAttributeKeys.TransformAsyncUnlock, 1);
                            }
                            catch { }
                            // MF_LOW_LATENCY diretamente nos atributos do MFT
                            try { attrs.Set(CODECAPI_AVLowLatencyMode, 1); } catch { }
                        }
                    }

                    try { mft.ProcessMessage(TMessageType.MessageSetD3DManager, (UIntPtr)dxgiManager.NativePointer); }
                    catch { }

                    var codecApi = QueryCodecApi(mft);
                    if (codecApi != null)
                    {
                        try
                        {
                            TrySetCodecApiBool(codecApi, CODECAPI_AVLowLatencyMode, true);
                            TrySetCodecApiUInt32(codecApi, CODECAPI_AVEncCommonRateControlMode, 3); // LowDelayVBR
                            TrySetCodecApiUInt32(codecApi, CODECAPI_AVEncMPVDefaultBPictureCount, 0);
                            TrySetCodecApiUInt32(codecApi, CODECAPI_AVEncMPVGOPSize, (uint)gop);
                            TrySetCodecApiUInt32(codecApi, CODECAPI_AVEncCommonMeanBitRate, (uint)bitrateBps);
                            TrySetCodecApiUInt32(codecApi, CODECAPI_AVEncCommonMaxBitRate, (uint)(bitrateBps * 3L / 2L));
                            TrySetCodecApiUInt32(codecApi, CODECAPI_AVEncCommonQualityVsSpeed, 70);
                            if (!isHevc) TrySetCodecApiBool(codecApi, CODECAPI_AVEncH264CABACEnable, true);
                        }
                        finally
                        {
                            try { Marshal.ReleaseComObject(codecApi); } catch { }
                        }
                    }

                    using (var outType = MediaFactory.MFCreateMediaType())
                    {
                        outType.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
                        outType.Set(MediaTypeAttributeKeys.Subtype, outSubtype);
                        outType.Set(MediaTypeAttributeKeys.AvgBitrate, bitrateBps);
                        outType.Set(MediaTypeAttributeKeys.InterlaceMode, 2); // Progressive
                        outType.Set(MediaTypeAttributeKeys.FrameSize, Pack2UInt32((uint)width, (uint)height));
                        outType.Set(MediaTypeAttributeKeys.FrameRate, Pack2UInt32((uint)fps, 1));
                        outType.Set(MediaTypeAttributeKeys.PixelAspectRatio, Pack2UInt32(1, 1));
                        if (!isHevc)
                        {
                            outType.Set(MediaTypeAttributeKeys.Mpeg2Profile, 100); // H.264 High
                        }
                        try
                        {
                            mft.SetOutputType(0, outType, 0);
                        }
                        catch when (!isHevc)
                        {
                            outType.DeleteItem(MediaTypeAttributeKeys.Mpeg2Profile);
                            mft.SetOutputType(0, outType, 0);
                        }
                    }

                    using (var inType = MediaFactory.MFCreateMediaType())
                    {
                        inType.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
                        inType.Set(MediaTypeAttributeKeys.Subtype, MFVideoFormat_NV12);
                        inType.Set(MediaTypeAttributeKeys.InterlaceMode, 2); // Progressive
                        inType.Set(MediaTypeAttributeKeys.FrameSize, Pack2UInt32((uint)width, (uint)height));
                        inType.Set(MediaTypeAttributeKeys.FrameRate, Pack2UInt32((uint)fps, 1));
                        inType.Set(MediaTypeAttributeKeys.PixelAspectRatio, Pack2UInt32(1, 1));
                        mft.SetInputType(0, inType, 0);
                    }

                    encoder = mft;
                    isAsync = asyncMft;
                    friendlyName = string.IsNullOrWhiteSpace(name) ? "Hardware MFT" : name;
                    return true;
                }
                catch
                {
                    mft?.Dispose();
                }
            }
            return false;
        }
        finally
        {
            foreach (var a in activates) a.Dispose();
        }
    }

    private static bool FindAdapterAndOutput(IDXGIFactory1 factory, MonitorTarget monitor, out IDXGIAdapter1? foundAdapter, out IDXGIOutput1? foundOutput)
    {
        foundAdapter = null;
        foundOutput = null;

        for (uint a = 0; factory.EnumAdapters1(a, out var adapter).Success; a++)
        {
            for (uint o = 0; adapter.EnumOutputs(o, out var output).Success; o++)
            {
                var desc = output.Description;
                if (desc.Monitor == monitor.HMonitor ||
                    string.Equals(desc.DeviceName, monitor.DeviceName, StringComparison.OrdinalIgnoreCase))
                {
                    foundAdapter = adapter;
                    foundOutput = output.QueryInterface<IDXGIOutput1>();
                    output.Dispose();
                    return true;
                }
                output.Dispose();
            }
            adapter.Dispose();
        }
        return false;
    }

    private static bool MatchesEncoderChoice(string friendlyName, int choice)
    {
        var n = friendlyName.ToLowerInvariant();
        return choice switch
        {
            1 => n.Contains("nvidia") || n.Contains("nvenc"),
            2 => n.Contains("intel") || n.Contains("qsv") || n.Contains("quick sync"),
            3 => n.Contains("amd") || n.Contains("amf") || n.Contains("radeon"),
            4 => false,
            _ => true
        };
    }

    private static string ShortFriendlyEncoder(string name)
    {
        var n = name.ToLowerInvariant();
        if (n.Contains("nvidia") || n.Contains("nvenc")) return "DXGI+NVENC";
        if (n.Contains("intel") || n.Contains("qsv")) return "DXGI+QSV";
        if (n.Contains("amd") || n.Contains("amf") || n.Contains("radeon")) return "DXGI+AMF";
        return "DXGI+HW";
    }

    private static ulong Pack2UInt32(uint high, uint low) => ((ulong)high << 32) | low;

    private static int ParseBitrateBps(string bitrate)
    {
        if (bitrate.EndsWith("M", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(bitrate[..^1], out var mbps))
        {
            return Math.Clamp(mbps, 2, 100) * 1_000_000;
        }
        return 14_000_000;
    }

    private static void EnsureMfStarted()
    {
        lock (MfInitLock)
        {
            if (_mfStarted) return;
            MediaFactory.MFStartup(true);
            _mfStarted = true;
        }
    }

    private static ICodecAPI? QueryCodecApi(IMFTransform mft)
    {
        try
        {
            var iid = new Guid("901DB4C7-31CE-41A2-85DC-8FA0BF41B8DA");
            if (Marshal.QueryInterface(mft.NativePointer, ref iid, out IntPtr ptr) == 0 && ptr != IntPtr.Zero)
            {
                try
                {
                    return Marshal.GetObjectForIUnknown(ptr) as ICodecAPI;
                }
                finally
                {
                    Marshal.Release(ptr);
                }
            }
        }
        catch { }
        return null;
    }

    private static void TrySetCodecApiBool(ICodecAPI api, Guid key, bool value)
    {
        try
        {
            object v = value;
            api.SetValue(ref key, ref v);
        }
        catch { }
    }

    private static void TrySetCodecApiUInt32(ICodecAPI api, Guid key, uint value)
    {
        try
        {
            object v = value;
            api.SetValue(ref key, ref v);
        }
        catch { }
    }

    [ComImport]
    [Guid("901DB4C7-31CE-41A2-85DC-8FA0BF41B8DA")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICodecAPI
    {
        [PreserveSig] int IsSupported([In] ref Guid api);
        [PreserveSig] int IsModifiable([In] ref Guid api);
        [PreserveSig] int GetParameterRange([In] ref Guid api, out object valueMin, out object valueMax, out object steppingDelta);
        [PreserveSig] int GetParameterValues([In] ref Guid api, out IntPtr values, out uint valuesCount);
        [PreserveSig] int GetDefaultValue([In] ref Guid api, out object value);
        [PreserveSig] int GetValue([In] ref Guid api, out object value);
        [PreserveSig] int SetValue([In] ref Guid api, [In] ref object value);
    }
}
