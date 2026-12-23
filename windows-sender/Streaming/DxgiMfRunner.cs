using System.Diagnostics;
using System.Runtime.InteropServices;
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
/// Motor nativo de captura e codificação GPU in-process (Zero-ADM, sem subprocesso ffmpeg.exe):
/// - Captura direta da VRAM via DXGI Desktop Duplication (IDXGIOutputDuplication), a mesma API do Sunshine.
/// - Conversão de cor BGRA -> NV12 e escala 100% na GPU via ID3D11VideoProcessor (Zero-Copy).
/// - Codificação H.264 / HEVC direta via Hardware MFT do Windows Media Foundation (NVENC / Intel QSV / AMD AMF)
///   com CODECAPI_AVLowLatencyMode = TRUE, B-frames = 0 e emissão imediata quadro a quadro (sem pipe!).
/// - Suporta pedido instantâneo de keyframe (IDR) sem reiniciar o encoder.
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

    private static readonly Guid IID_IMFTransform = new("BF94C121-5B05-4E6F-8000-BA598961414D");
    private static readonly Guid IID_ID3D11Texture2D = new("6F15AAF2-D208-4E89-9AB4-489535D34F9C");

    private const uint MFT_ENUM_FLAG_SYNCMFT = 0x00000001;
    private const uint MFT_ENUM_FLAG_ASYNCMFT = 0x00000002;
    private const uint MFT_ENUM_FLAG_HARDWARE = 0x00000004;
    private const uint MFT_ENUM_FLAG_SORTANDFILTER = 0x00000040;
    private const uint MF_SDK_VERSION = 0x00020070;

    private static readonly object MfInitLock = new();
    private static bool _mfStarted;

    private volatile bool _forceIdrPending;
    public string ActiveEncoderLabel { get; private set; } = "GPU-HW";

    public void RequestImmediateIdr() => _forceIdrPending = true;

    public Task<FfmpegRunOutcome> RunOnceAsync(
        FfmpegStreamSpec spec,
        LumaFrameWriter writer,
        Func<bool> isRestartRequested,
        Action<string> log,
        CancellationToken token,
        Action<byte[], byte, long>? udpVideoSink = null)
    {
        return Task.Run(() => RunBlocking(spec, writer, isRestartRequested, log, token, udpVideoSink), token);
    }

    private FfmpegRunOutcome RunBlocking(
        FfmpegStreamSpec spec,
        LumaFrameWriter writer,
        Func<bool> isRestartRequested,
        Action<string> log,
        CancellationToken token,
        Action<byte[], byte, long>? udpVideoSink)
    {
        EnsureMfStarted();

        bool isHevc = string.Equals(spec.Codec, "hevc", StringComparison.OrdinalIgnoreCase);
        var codecFlag = isHevc ? LumaFrameProtocol.FlagHevc : (byte)0;
        var outSubtype = isHevc ? MFVideoFormat_HEVC : MFVideoFormat_H264;
        var videoCodec = isHevc ? VideoCodec.Hevc : VideoCodec.Avc;

        int outW = Math.Max(16, (int)(spec.Monitor.Width * (spec.ScalePercent / 100.0)) & ~1);
        int outH = Math.Max(16, (int)(spec.Monitor.Height * (spec.ScalePercent / 100.0)) & ~1);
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
        ID3D11Texture2D? bgraTex = null;
        ID3D11Texture2D? nv12Tex = null;
        ID3D11VideoProcessorInputView? vpInView = null;
        ID3D11VideoProcessorOutputView? vpOutView = null;
        IMFDXGIDeviceManager? dxgiManager = null;
        IMFTransform? encoder = null;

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
            int srcW = Math.Max(16, (int)dupDesc.ModeDescription.Width);
            int srcH = Math.Max(16, (int)dupDesc.ModeDescription.Height);

            videoDevice = d3dDevice.QueryInterfaceOrNull<ID3D11VideoDevice>();
            videoContext = d3dContext.QueryInterfaceOrNull<ID3D11VideoContext>();
            if (videoDevice == null || videoContext == null)
            {
                log("[DXGI-HW] ID3D11VideoDevice indisponível; usando fallback FFmpeg.");
                return FfmpegRunOutcome.Failed;
            }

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

            nv12Tex = d3dDevice.CreateTexture2D(new Texture2DDescription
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
            vpOutView = videoDevice.CreateVideoProcessorOutputView(
                nv12Tex,
                vpEnum,
                new VideoProcessorOutputViewDescription
                {
                    ViewDimension = VideoProcessorOutputViewDimension.Texture2D,
                    Texture2D = new Texture2DVideoProcessorOutputView { MipSlice = 0 }
                });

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

            writer.WriteStreamConfig(isHevc ? "hevc" : "h264", outW, outH, fps);

            encoder!.ProcessMessage(TMessageType.MessageNotifyBeginStreaming, UIntPtr.Zero);
            encoder.ProcessMessage(TMessageType.MessageNotifyStartOfStream, UIntPtr.Zero);

            var splitter = new AnnexBSplitter(videoCodec);
            var aus = new List<AccessUnit>(4);
            byte[]? lastConfig = null;
            var startTicks = Stopwatch.GetTimestamp();
            long frameDurationHns = 10_000_000L / fps;
            int frameIntervalMs = Math.Max(4, 1000 / fps);
            bool hasFirstFrame = false;
            var nextTickSw = Stopwatch.StartNew();
            long frameIndex = 0;

            var eventGen = isAsync ? encoder.QueryInterfaceOrNull<IMFMediaEventGenerator>() : null;
            var codecApi = QueryCodecApi(encoder);

            try
            {
                if (isAsync && eventGen != null)
                {
                    while (!token.IsCancellationRequested && !isRestartRequested())
                    {
                        var ev = eventGen.GetEvent(0);
                        try
                        {
                            var evType = ev.EventType;
                            if (evType == MediaEventTypes.TransformNeedInput)
                            {
                                PaceFrame(nextTickSw, frameIntervalMs, token);
                                if (token.IsCancellationRequested || isRestartRequested()) break;

                                AcquireAndConvertFrame(duplication, d3dContext, videoContext, vp, vpInView, vpOutView, bgraTex, ref hasFirstFrame, frameIntervalMs);
                                if (_forceIdrPending && codecApi != null)
                                {
                                    _forceIdrPending = false;
                                    TrySetCodecApiUInt32(codecApi, CODECAPI_AVEncVideoForceKeyFrame, 1);
                                }

                                long sampleTimeHns = frameIndex++ * frameDurationHns;
                                SubmitD3D11Sample(encoder, nv12Tex, sampleTimeHns, frameDurationHns);
                            }
                            else if (evType == MediaEventTypes.TransformHaveOutput)
                            {
                                DrainOutputSample(encoder, splitter, aus, writer, udpVideoSink, codecFlag, startTicks, ref lastConfig);
                            }
                        }
                        finally
                        {
                            ev.Dispose();
                        }
                    }
                }
                else
                {
                    // Loop síncrono (MFT síncrono)
                    while (!token.IsCancellationRequested && !isRestartRequested())
                    {
                        PaceFrame(nextTickSw, frameIntervalMs, token);
                        if (token.IsCancellationRequested || isRestartRequested()) break;

                        AcquireAndConvertFrame(duplication, d3dContext, videoContext, vp, vpInView, vpOutView, bgraTex, ref hasFirstFrame, frameIntervalMs);
                        if (_forceIdrPending && codecApi != null)
                        {
                            _forceIdrPending = false;
                            TrySetCodecApiUInt32(codecApi, CODECAPI_AVEncVideoForceKeyFrame, 1);
                        }

                        long sampleTimeHns = frameIndex++ * frameDurationHns;
                        SubmitD3D11Sample(encoder, nv12Tex, sampleTimeHns, frameDurationHns);
                        DrainOutputSample(encoder, splitter, aus, writer, udpVideoSink, codecFlag, startTicks, ref lastConfig);
                    }
                }
            }
            finally
            {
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
            vpOutView?.Dispose();
            vpInView?.Dispose();
            vp?.Dispose();
            vpEnum?.Dispose();
            nv12Tex?.Dispose();
            bgraTex?.Dispose();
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

    private static void AcquireAndConvertFrame(
        IDXGIOutputDuplication duplication,
        ID3D11DeviceContext d3dContext,
        ID3D11VideoContext videoContext,
        ID3D11VideoProcessor vp,
        ID3D11VideoProcessorInputView vpInView,
        ID3D11VideoProcessorOutputView vpOutView,
        ID3D11Texture2D bgraTex,
        ref bool hasFirstFrame,
        int timeoutMs)
    {
        var result = duplication.AcquireNextFrame((uint)timeoutMs, out _, out var desktopRes);
        if (result.Success && desktopRes != null)
        {
            try
            {
                using var desktopTex = desktopRes.QueryInterface<ID3D11Texture2D>();
                d3dContext.CopyResource(bgraTex, desktopTex);
                hasFirstFrame = true;
            }
            finally
            {
                desktopRes.Dispose();
                try { duplication.ReleaseFrame(); } catch { }
            }
        }
        else if (result.Code != Vortice.DXGI.ResultCode.WaitTimeout.Code)
        {
            result.CheckError();
        }

        if (hasFirstFrame)
        {
            var stream = new VideoProcessorStream
            {
                Enable = true,
                InputSurface = vpInView
            };
            videoContext.VideoProcessorBlt(vp, vpOutView, 0, 1, [stream]);
        }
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

    private static void DrainOutputSample(
        IMFTransform encoder,
        AnnexBSplitter splitter,
        List<AccessUnit> aus,
        LumaFrameWriter writer,
        Action<byte[], byte, long>? udpVideoSink,
        byte codecFlag,
        long startTicks,
        ref byte[]? lastConfig)
    {
        var streamInfo = encoder.GetOutputStreamInfo(0);
        bool mftProvidesSample = (streamInfo.Flags & (int)(OutputStreamInfoFlags.OutputStreamProvidesSamples | OutputStreamInfoFlags.OutputStreamCanProvideSamples)) != 0;

        IMFSample? allocatedSample = null;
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
            if (res.Failure || outBuf.Sample == null) return;

            var sample = outBuf.Sample;
            try
            {
                using var contiguous = sample.ConvertToContiguousBuffer();
                contiguous.Lock(out IntPtr ptr, out _, out int curLen);
                try
                {
                    if (curLen <= 0 || ptr == IntPtr.Zero) return;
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
                            if (udpVideoSink != null)
                                udpVideoSink(au.Data, flags, ptsUs);
                            else
                                writer.WriteFrame(LumaFrameProtocol.TypeVideoFrame, flags, au.Data, ptsUs);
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
                        }
                    }

                    try { mft.ProcessMessage(TMessageType.MessageSetD3DManager, (UIntPtr)dxgiManager.NativePointer); }
                    catch { /* Alguns drivers aceitam mesmo sem D3DManager */ }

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
                            TrySetCodecApiUInt32(codecApi, CODECAPI_AVEncCommonMaxBitRate, (uint)bitrateBps);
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
                        mft.SetOutputType(0, outType, 0);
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
            4 => false, // usuário pediu CPU explicitamente -> deixa cair para FFmpeg x264/x265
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

    private static void PaceFrame(Stopwatch sw, int intervalMs, CancellationToken token)
    {
        long elapsed = sw.ElapsedMilliseconds;
        int wait = intervalMs - (int)elapsed;
        if (wait > 1)
        {
            token.WaitHandle.WaitOne(wait - 1);
        }
        sw.Restart();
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
