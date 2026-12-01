using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace DiscImageStudio.Burning;

/// <summary>Aggregates CD-Extra progress across audio tracks and the picture session.
/// Byte counts are WRITE commands acknowledged by the recorder, as for BD-R.</summary>
internal sealed class CdExtraProgressTracker
{
    private readonly Action<OpticalBurnProgress>? _report;
    private readonly long _audioBytes;
    private readonly Func<TimeSpan> _elapsed;
    private long _totalBytes;
    private long _phaseBase;
    private long _completed;
    private string _label = Zh.T("正在准备", "Preparing");
    private int _sectorBytes = CdExtraAudioTrack.SectorBytes;
    // Null until the first report: TimeSpan.MinValue would overflow in `now - last`.
    private TimeSpan? _lastReport;
    private (TimeSpan Time, long Bytes)? _rateStart;

    internal CdExtraProgressTracker(Action<OpticalBurnProgress>? report, long audioBytes, long predictedDataBytes,
        Func<TimeSpan>? elapsed = null)
    {
        _report = report;
        _audioBytes = audioBytes;
        _totalBytes = checked(audioBytes + Math.Max(0, predictedDataBytes));
        long started = Stopwatch.GetTimestamp();
        _elapsed = elapsed ?? (() => Stopwatch.GetElapsedTime(started));
    }

    internal long AudioBytes => _audioBytes;
    internal long CompletedBytes => _completed;
    internal long TotalBytes => _totalBytes;

    internal void SetDataBytes(long dataBytes) => _totalBytes = checked(_audioBytes + Math.Max(0, dataBytes));

    internal void BeginPhase(string label, long baseBytes, int sectorBytes = CdExtraAudioTrack.SectorBytes)
    {
        _label = label;
        _phaseBase = baseBytes;
        _completed = baseBytes;
        _sectorBytes = sectorBytes;
        _rateStart = null;
        _lastReport = null;
        Publish(new("write", $"{label}…", _completed, _totalBytes, SectorBytes: _sectorBytes));
    }

    internal void ReportAccepted(long bytesInPhase)
    {
        _completed = _phaseBase + bytesInPhase;
        TimeSpan now = _elapsed();
        _rateStart ??= (now, _completed);
        if (_lastReport is { } last && now - last < TimeSpan.FromMilliseconds(250) && _completed < _totalBytes) return;
        _lastReport = now;
        double seconds = (now - _rateStart.Value.Time).TotalSeconds;
        double? rate = seconds >= 1 ? (_completed - _rateStart.Value.Bytes) / seconds : null;
        Publish(new("write", Zh.FI($"{_label}：刻录机已接收 {_completed / 1048576.0:F1} / {_totalBytes / 1048576.0:F1} MiB…", $"{_label}: the recorder has accepted {_completed / 1048576.0:F1} / {_totalBytes / 1048576.0:F1} MiB…"),
            _completed, _totalBytes, rate, _sectorBytes));
    }

    internal void Verify(long sectors, long total)
        => Publish(new("verify", Zh.F($"正在读回校验图案：{sectors:N0} / {total:N0} 扇区", $"Reading back and verifying the picture: {sectors:N0} / {total:N0} sectors"),
            sectors * CdExtraDataContent.SectorBytes, total * CdExtraDataContent.SectorBytes,
            SectorBytes: CdExtraDataContent.SectorBytes));

    internal void Stage(string stage, string message) => Publish(new(stage, message, _completed, _totalBytes));

    private void Publish(OpticalBurnProgress progress)
    {
        try { _report?.Invoke(progress); }
        catch { /* Progress observers must not interrupt a physical write. */ }
    }
}

public sealed partial class WindowsImapiBurner : ICdExtraBurner
{
    public Task<CdExtraBurnResult> BurnCdExtraAsync(
        CdExtraBurnRequest request,
        IProgress<OpticalBurnProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        request.Validate();
        return _operationGate.RunAsync(() => ImapiCom.RunOnStaThread(() =>
        {
            var tracker = new CdExtraProgressTracker(value => progress?.Report(value), request.AudioBytes,
                request.PredictedDataSectors * CdExtraDataContent.SectorBytes);
            return CdExtraReconnect.Burn(request, tracker, cancellationToken,
                () => BurnCdExtraOnDevice(request, tracker, cancellationToken),
                use => OpenOriginalCdRecorder(request.DeviceId, tracker, cancellationToken, use));
        }), cancellationToken);
    }

    private static CdExtraBurnResult BurnCdExtraOnDevice(CdExtraBurnRequest request,
        CdExtraProgressTracker tracker, CancellationToken cancellationToken)
    {
        tracker.Stage("device", Zh.T("正在检查刻录机和空白 CD…", "Checking the recorder and the blank CD…"));
        cancellationToken.ThrowIfCancellationRequested();
        List<string> cleanupWarnings = [];
        dynamic recorder = ImapiCom.CreateRecorder(request.DeviceId);
        dynamic? format = null;
        CdExtraBurnResult? result = null;
        Exception? failure = null;
        // The same pre-write device lines as every other burn path, cached for a failure report.
        List<string> deviceContext = [];
        try
        {
            ReportDevice(() => BurnDeviceDiagnostics.DescribeEnvironment(request));
            ReportDevice(() => BurnDeviceDiagnostics.DescribeRecorder((object)recorder));
            format = ImapiCom.CreateComObject("IMAPI2.MsftDiscFormat2Data");
            format.Recorder = recorder;
            format.ClientName = "Disc Image Studio";
            ReportDevice(() => BurnDeviceDiagnostics.DescribePhysicalMedia((object)format));
            ValidateRequestedMedia(OpticalBurnMediaKind.CdAudio, recorder, format);
            if (!Convert.ToBoolean(format.MediaPhysicallyBlank))
                throw new InvalidOperationException(Zh.T("CD-Extra 需要全新的空白 CD-R 或已擦除的 CD-RW，当前盘片不是空白盘，已取消刻录。", "CD-Extra needs a new blank CD-R or an erased CD-RW; this disc is not blank, so the burn was cancelled."));
            if (request.WriteSpeed is null)
            {
                IReadOnlyList<OpticalWriteSpeed> speeds = ReadSupportedWriteSpeeds(format);
                ReportDevice(() => Zh.T("可选写入速度：", "Available write speeds: ")
                    + (speeds.Count == 0 ? "none" : string.Join(" | ", speeds.Select(BurnDeviceDiagnostics.DescribeSpeed))) + "。");
                request = request with { WriteSpeed = ResolveWriteSpeed(null, speeds) };
            }
            ReportDevice(() => Zh.T("请求写入速度：", "Requested write speed: ") + BurnDeviceDiagnostics.DescribeSpeed(request.WriteSpeed) + "。");

            using DynamicCdExtraSession session = new((object)recorder, (object)format, tracker.ReportAccepted,
                cleanupWarnings.Add, message => tracker.Stage("diagnostic", message));
            result = BurnCdExtra(session, request, tracker, cancellationToken);
        }
        catch (COMException exception)
        {
            failure = new InvalidOperationException(
                Zh.F($"Windows 刻录接口返回错误 0x{exception.HResult:X8}：{exception.Message}", $"The Windows burning interface returned error 0x{exception.HResult:X8}: {exception.Message}"), exception);
        }
        catch (Exception exception)
        {
            failure = exception;
        }
        finally
        {
            if (failure is not null)
            {
                try
                {
                    if (!failure.Data.Contains("Burn.DeviceContext"))
                        failure.Data["Burn.DeviceContext"] = string.Join("\n", deviceContext);
                }
                catch { /* Optional diagnostics must preserve the original failure. */ }
            }
            // As the IMAPI path: eject after a finished real burn, never after a test write.
            CompleteBurnCleanup(failure, cleanupWarnings,
                () => { if (format is not null) ImapiCom.ReleaseComObject((object)format); },
                () => ImapiCom.ReleaseComObject((object)recorder),
                ejectMedia: request.EjectOnSuccess && !request.TestWrite && result is not null
                    ? () => recorder.EjectMedia() : null,
                reportEjectDiagnostic: message => tracker.Stage("diagnostic", message),
                cancellationToken: cancellationToken);
        }

        void ReportDevice(Func<string?> describe)
            => BurnDeviceDiagnostics.Report(message =>
            {
                deviceContext.Add(message);
                tracker.Stage("diagnostic", message);
            }, describe);

        tracker.Stage("complete", request.TestWrite
            ? Zh.T("模拟写入完成：光驱接受了全部写入命令，盘片没有被改变。", "Test write finished: the drive accepted every write command and the disc was not changed.")
            : result!.VerifiedPictureSectors == 0
                ? Zh.T("盘片已封盘；按设置没有读回校验图案。", "The disc is closed; as set, the picture was not read back.")
                : Zh.F($"盘片已封盘，图案轨全部 {result!.VerifiedPictureSectors:N0} 个扇区读回校验通过。", $"The disc is closed; all {result!.VerifiedPictureSectors:N0} sectors of the picture track were read back and verified."));
        return result!;
    }

    /// <summary>
    /// Records both sessions and verifies the finalized picture against its saved image.
    /// A failed picture write leaves the track open for recovery. Earlier failures drain accepted audio.
    /// </summary>
    internal static CdExtraBurnResult BurnCdExtra(ICdExtraSession session, CdExtraBurnRequest request,
        CdExtraProgressTracker tracker, CancellationToken cancellationToken, Action<string>? reportDiagnostic = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(tracker);
        request.Validate();
        Stopwatch timer = Stopwatch.StartNew();
        string operation = Zh.T("准备 CD-Extra 刻录", "Preparing the CD-Extra burn");
        bool acquired = false;
        bool writeStarted = false;
        bool session1Closed = false;
        bool finalized = false;
        bool verified = false;
        string? checkpoint = null;
        CdExtraCheckpoint? picture = null;
        OpticalWriteSpeed? speed = null;
        FileStream? reference = null;
        List<long> trackStarts = [];
        long dataBytes = 0;
        Exception? failure = null;
        try
        {
            Set("media", Zh.T("锁定刻录机", "Locking the recorder"));
            session.Acquire();
            acquired = true;
            cancellationToken.ThrowIfCancellationRequested();
            Set("media", Zh.T("检查空白 CD 与 Track-at-Once 写入能力", "Checking the blank CD and Track-at-Once support"));
            CdExtraMediaInfo media = session.ReadMedia();
            Diagnose(Zh.F($"CD-Extra 介质：Profile=0x{media.Profile:X4}；DiscStatus={media.DiscStatus}；", $"CD-Extra medium: Profile=0x{media.Profile:X4}; DiscStatus={media.DiscStatus}; ")
                + $"LastSessionState={media.LastSessionState}；AtipLeadoutStart={media.AtipLeadoutStart}；"
                + $"TAO Current={media.TaoFeature.Current}；BUF={media.TaoFeature.BufferUnderrunFree}；"
                + $"TestWrite={media.TaoFeature.TestWrite}；DataTypes=0x{media.TaoFeature.DataTypes:X4}；"
                + $"Page05Length={media.WriteParametersPageLength}。");
            ValidateCdExtraMedia(request, media);
            if (media.TaoFeature.DataTypes == 0)
            {
                Set("media", Zh.T("TAO 格式位图为空，设置并读回 Mode 1 数据和 CD-DA 音频参数", "The TAO format bitmap is empty; setting and reading back the Mode 1 data and CD-DA audio parameters"));
                cancellationToken.ThrowIfCancellationRequested();
                session.ConfirmTaoWriteFormats(request.TestWrite);
                Diagnose(Zh.T("光驱已通过 05h 模式页确认 Mode 1 数据和 CD-DA 音频两种写入参数。", "The drive confirmed both the Mode 1 data and the CD-DA audio write parameters through mode page 05h."));
            }

            Set("speed", Zh.T("设置写入速度", "Setting the write speed"));
            speed = session.ConfigureWrite(request.WriteSpeed);
            tracker.Stage("speed", Zh.F($"设备设置速度={speed.GetMultiplier(OpticalBurnMediaKind.CdAudio):0.#}×（设备返回的设置值）。", $"Device speed set to {speed.GetMultiplier(OpticalBurnMediaKind.CdAudio):0.#}× (the value the device returned)."));

            // CD-TEXT needs the lead-in and gaps other than the Track-at-Once two seconds need
            // the host-written pre-gaps, both of which only Session-at-Once allows. Every check
            // happens before the first WRITE, so a refusal leaves a blank disc that the
            // unchanged Track-at-Once sequence below can still record.
            (CdSaoLayout? sao, long leadInStart, string? cdTextSkipped) = PrepareCdExtraSessionAtOnce(
                session, request, request.AudioTracks.Select(track => track.Sectors).ToArray(),
                Set, Diagnose, cancellationToken);

            long audioBase = 0;
            IDisposable? pinnedAudio = null;
            try
            {
                if (request.PrepareAudio is not null)
                {
                    // Every source is checked (and kept unchanged) before the first WRITE, so a
                    // file edited after planning cannot abort the session half-way.
                    Set("media", Zh.T("确认音乐文件未被修改", "Checking that the music files are unchanged"));
                    pinnedAudio = request.PrepareAudio();
                }
                if (sao is not null)
                {
                    writeStarted = true;
                    audioBase = WriteSessionAtOnce(session, sao, leadInStart, sao.HasCdText ? request.CdText : null,
                        request.AudioTracks.Select(track => (track.Sectors, track.ContentLength, track.ProducePcm)).ToArray(),
                        request.EffectiveBufferOptions, tracker, Set, cancellationToken);
                    trackStarts.AddRange(sao.TrackStarts);
                }
                for (int index = 0; sao is null && index < request.AudioTracks.Count; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    CdExtraAudioTrack track = request.AudioTracks[index];
                    string label = Zh.F($"第 1 区段：写入第 {index + 1}/{request.AudioTracks.Count} 首音乐", $"Session 1: writing music track {index + 1}/{request.AudioTracks.Count}");
                    Set("write", label);
                    tracker.BeginPhase(label, audioBase);
                    using GeneratedContentComStream pcm = new(track.ContentLength, track.ProducePcm, null,
                        cancellationToken, request.EffectiveBufferOptions);
                    pcm.WaitUntilPrebuffered(cancellationToken);
                    writeStarted = true;
                    using (cancellationToken.Register(session.CancelWrite))
                        trackStarts.Add(session.WriteAudioTrack(pcm, track.Sectors, request.TestWrite));
                    audioBase += track.ContentLength;
                }
            }
            finally
            {
                pinnedAudio?.Dispose();
            }

            cancellationToken.ThrowIfCancellationRequested();
            CdExtraSessionStart start;
            if (request.TestWrite)
            {
                if (sao is not null) session.Flush();
                Set("flush", Zh.T("模拟写入：跳过关闭第 1 区段", "Test write: closing session 1 is skipped"));
                start = new CdExtraSessionStart(request.PredictedSession2StartLba,
                    Math.Max(0, media.AtipLeadoutStart - request.PredictedSession2StartLba - CdExtraBurnRequest.RunOutSectors),
                    media.AtipLeadoutStart, trackStarts.AsReadOnly(), Simulated: true);
            }
            else
            {
                if (sao is null)
                {
                    Set("close-session", Zh.T("关闭第 1 区段（写入导入区与导出区，请等待完成）", "Closing session 1 (writing the lead-in and lead-out; please wait)"));
                    session.CloseSession(finalize: false);
                }
                else
                {
                    Set("close-session", Zh.T("完成第 1 区段（光驱写入含 CD-TEXT 的导入区与导出区，请等待完成）", "Finishing session 1 (the drive writes the lead-in with CD-TEXT and the lead-out; please wait)"));
                    session.CompleteSessionAtOnce(finalize: false);
                }
                session1Closed = true;
                Set("media", Zh.T("读取第 2 区段起始地址", "Reading the start address of session 2"));
                (long nwa, long free) = session.ReadNextSessionStart();
                start = new CdExtraSessionStart(nwa, free, media.AtipLeadoutStart, trackStarts.AsReadOnly());
                Diagnose(Zh.F($"CD-Extra 第 2 区段：预测 LBA {request.PredictedSession2StartLba}，光驱报告 LBA {nwa}", $"CD-Extra session 2: predicted LBA {request.PredictedSession2StartLba}, the drive reports LBA {nwa}")
                    + Zh.F($"（相差 {nwa - request.PredictedSession2StartLba}），可写 {free} 扇区；音轨起点=", $" (difference {nwa - request.PredictedSession2StartLba}), {free} sectors writable; track starts=")
                    + string.Join(",", trackStarts) + "。");
            }

            cancellationToken.ThrowIfCancellationRequested();
            Set("media", Zh.F($"按 LBA {start.NextWritableAddress:N0} 生成第 2 区段图片", $"Generating the session 2 picture for LBA {start.NextWritableAddress:N0}"));
            CdExtraDataContent data = request.CreateData(start)
                ?? throw new InvalidOperationException(Zh.T("没有生成第 2 区段的图片数据。", "No picture data was generated for session 2."));
            ArgumentNullException.ThrowIfNull(data.Produce);
            if (data.Sectors < CdExtraAudioTrack.MinimumSectors)
                throw new InvalidOperationException(Zh.F($"第 2 区段图片数据只有 {data.Sectors:N0} 扇区，至少需要 {CdExtraAudioTrack.MinimumSectors} 扇区。", $"The session 2 picture data is only {data.Sectors:N0} sectors; at least {CdExtraAudioTrack.MinimumSectors} are needed."));
            if (!request.TestWrite && data.Sectors > start.FreeBlocks)
                throw new InvalidOperationException(Zh.F($"第 2 区段图片数据需要 {data.Sectors:N0} 扇区，光驱报告只剩 {start.FreeBlocks:N0} 扇区。", $"The session 2 picture data needs {data.Sectors:N0} sectors, but the drive reports only {start.FreeBlocks:N0} left."));
            dataBytes = data.ContentLength;
            tracker.SetDataBytes(dataBytes);

            Action<Stream, CancellationToken> produce = data.Produce;
            if (!request.TestWrite)
            {
                Set("media", Zh.T("保存图案断点和源镜像", "Saving the picture checkpoint and source image"));
                var snapshot = CdExtraCheckpoint.Prepare(data, request, media, start,
                    session.ReadPictureIdentity(trackStarts), cancellationToken);
                checkpoint = snapshot.Path;
                picture = snapshot.Job;
                reference = snapshot.Image;
                produce = (output, token) => CdExtraCheckpoint.CopyImage(snapshot.Image, output, token);
                Diagnose(Zh.F($"图案断点：{checkpoint}", $"Picture checkpoint: {checkpoint}"));
            }

            string dataLabel = Zh.T("第 2 区段：写入图片数据轨", "Session 2: writing the picture data track");
            Set("write", dataLabel);
            tracker.BeginPhase(dataLabel, audioBase, CdExtraDataContent.SectorBytes);
            using (GeneratedContentComStream content = new(data.ContentLength, produce, null,
                cancellationToken, request.EffectiveBufferOptions))
            {
                content.WaitUntilPrebuffered(cancellationToken);
                using (cancellationToken.Register(session.CancelWrite))
                    session.WriteDataTrack(content, data.Sectors, start.NextWritableAddress, request.TestWrite);
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (request.TestWrite)
                Set("flush", Zh.T("模拟写入：跳过封盘", "Test write: closing the disc is skipped"));
            else
            {
                Set("finalize", Zh.T("关闭第 2 区段并封盘（请等待完成）", "Closing session 2 and the disc (please wait)"));
                session.CloseSession(finalize: true);
                finalized = true;
                if (request.VerifyPicture)
                {
                    Set("verify", Zh.T("盘片已封盘，正在读回校验整条图案轨", "The disc is closed; reading back and verifying the whole picture track"));
                    tracker.Verify(0, data.Sectors);
                    session.VerifyPicture(reference!, start.NextWritableAddress, data.Sectors,
                        done => tracker.Verify(done, data.Sectors), cancellationToken);
                    Diagnose(Zh.F($"图案校验通过：LBA {start.NextWritableAddress} 起的 {data.Sectors} 个扇区与源镜像逐字节一致。", $"Picture verified: the {data.Sectors} sectors from LBA {start.NextWritableAddress} match the source image byte for byte."));
                    verified = true;
                }
                else Diagnose(Zh.T("按设置跳过图案读回校验：盘片已封盘，光驱接受了全部写入命令。", "As set, the picture readback is skipped: the disc is closed and the drive accepted every write command."));
            }

            CdTextBurnOutcome? cdTextOutcome = request.CdText is null ? null
                : sao is not { HasCdText: true } ? new CdTextBurnOutcome(false, null, null, cdTextSkipped)
                : request.TestWrite ? new CdTextBurnOutcome(false, null, null, Zh.T("模拟写入不会写入 CD-TEXT。", "A test write does not write CD-TEXT."))
                : ReadBackCdText(session, Set, Diagnose);

            Set("release", Zh.T("释放刻录机", "Releasing the recorder"));
            return new CdExtraBurnResult(request.DeviceId, trackStarts.AsReadOnly(), start.NextWritableAddress,
                audioBase, dataBytes, timer.Elapsed, speed, request.TestWrite)
            { VerifiedPictureSectors = verified ? data.Sectors : 0, CdText = cdTextOutcome };
        }
        catch (Exception exception)
        {
            failure = exception;
            string state = finalized ? (request.VerifyPicture ? Zh.T("盘片已封盘，图案读回校验未通过或未完成。", "The disc is closed; the picture readback failed or did not finish.") : Zh.T("盘片已封盘。", "The disc is closed.")) : session1Closed
                ? Zh.T("第 1 区段（音乐）已经关闭，音乐会话已写入，图片区段的完成状态未能确认。", "Session 1 (music) is closed and written; whether the picture session finished could not be confirmed.")
                : writeStarted && !request.TestWrite
                    ? Zh.T("第 1 区段没有关闭，这张盘可能无法在 CD 机上播放。", "Session 1 was not closed; this disc may not play in a CD player.")
                    : Zh.T("尚未向盘片写入数据。", "Nothing has been written to the disc yet.");
            if (checkpoint is not null) state += Zh.F($" 图案断点：{checkpoint}", $" Picture checkpoint: {checkpoint}");
            try
            {
                exception.Data["Burn.Operation"] = operation;
                exception.Data["Burn.CdExtraContext"] = Zh.F($"CD-Extra 失败：Operation={operation}；", $"CD-Extra failed: Operation={operation}; ")
                    + $"ElapsedMs={timer.Elapsed.TotalMilliseconds:F0}；WriteStarted={writeStarted}；"
                    + $"Session1Closed={session1Closed}；TrackStarts={string.Join(",", trackStarts)}；"
                    + $"CancellationRequested={cancellationToken.IsCancellationRequested}。";
            }
            catch { }
            var uncertain = picture is null ? null : CdExtraWriteWindow.FromCommand(exception, picture);
            if (uncertain is not null) picture = picture!.WithUncertainCommand(checkpoint!, uncertain);
            if (exception is OperationCanceledException || cancellationToken.IsCancellationRequested)
                throw new OperationCanceledException(Zh.F($"CD-Extra 刻录已取消（{operation}）。{state}", $"The CD-Extra burn was cancelled ({operation}). {state}"), exception,
                    cancellationToken);
            string message = Zh.F($"CD-Extra 刻录在“{operation}”时失败：{exception.Message}{state}", $"The CD-Extra burn failed during \"{operation}\": {exception.Message}{state}");
            if (picture is not null && (uncertain is not null || CdExtraReconnect.IsTransportFailure(exception)))
                throw new CdExtraPictureInterrupted(message, exception, picture, checkpoint!, speed!);
            throw new InvalidOperationException(message, exception);
        }
        finally
        {
            reference?.Dispose();
            if (acquired)
            {
                // A TAO SYNCHRONIZE CACHE can finish a partial track and destroy its writable address.
                if (failure is not null && writeStarted && checkpoint is null)
                {
                    // Drain accepted blocks, but never close a failed or cancelled session.
                    try { session.Flush(); }
                    catch (Exception flushFailure)
                    {
                        Diagnose(Zh.F($"CD-Extra 失败后清理：Flush failed；HRESULT=0x{flushFailure.HResult:X8}；{flushFailure.Message}", $"CD-Extra cleanup after failure: Flush failed; HRESULT=0x{flushFailure.HResult:X8}; {flushFailure.Message}"));
                    }
                }
                try { session.Release(); }
                catch (Exception releaseFailure) when (failure is not null)
                {
                    Diagnose(Zh.F($"CD-Extra 失败后清理：Release failed；HRESULT=0x{releaseFailure.HResult:X8}；{releaseFailure.Message}", $"CD-Extra cleanup after failure: Release failed; HRESULT=0x{releaseFailure.HResult:X8}; {releaseFailure.Message}"));
                }
            }
            if (failure is null && checkpoint is not null) CdExtraCheckpoint.RemoveScratch(checkpoint);
        }

        void Set(string stage, string value)
        {
            operation = value;
            tracker.Stage(stage, value + "…");
        }

        void Diagnose(string message)
        {
            try { reportDiagnostic?.Invoke(message); tracker.Stage("diagnostic", message); }
            catch { }
        }
    }

    /// <summary>Decides whether the audio session is written Session-at-Once with CD-TEXT. Only
    /// device queries and a cue sheet are sent; when the recorder cannot (no current CD
    /// Mastering feature, no SAO, no test write in SAO, or it refuses the cue sheet), the user
    /// decides whether to burn without CD-TEXT, and the Track-at-Once path runs unchanged.</summary>
    internal static (CdSaoLayout? Layout, long LeadInStart, string? SkippedReason) PrepareSessionAtOnce(
        ICdExtraSession session, CdTextLeadIn cdText, IReadOnlyList<long> tracks, bool finalize, bool testWrite,
        Func<string, bool>? confirmWithoutCdText, Action<string, string> set, Action<string> diagnose,
        CancellationToken cancellationToken, long? leadoutLimit = null)
    {
        set("media", Zh.T("检查光驱能否写入 CD-TEXT（Session-at-Once）", "Checking whether the drive can write CD-TEXT (Session-at-Once)"));
        string? refusal = null;
        // A finalized single-session disc needs no TAO-equal lead-out position.
        CdSaoLayout layout = new(tracks, HasCdText: true, finalize ? 0 : CdSaoLayout.TrailingSilenceSectors);
        long leadIn = 0;
        try
        {
            CdSaoCapability capability = session.ReadSaoCapability();
            diagnose(Zh.F($"CD-TEXT 写入能力：{capability.Describe()}。", $"CD-TEXT write capability: {capability.Describe()}."));
            if (!capability.CanWriteCdText)
                refusal = Zh.T("所选光驱没有报告 Session-at-Once（SAO）写入，无法写入 CD-TEXT。", "The selected drive does not report Session-at-Once (SAO) writing, so it cannot write CD-TEXT.");
            else if (testWrite && !capability.TestWrite)
                refusal = Zh.T("所选光驱不支持 SAO 模式的模拟写入，无法在模拟写入中包含 CD-TEXT。", "The selected drive does not support test writes in SAO mode, so a test write cannot include CD-TEXT.");
            else
            {
                leadIn = session.ReadLeadInStart();
                byte[] cue = layout.BuildCueSheet();
                if (leadoutLimit is { } limit && layout.LeadoutLba > limit)
                    refusal = Zh.F($"SAO 布局的导出区 LBA {layout.LeadoutLba:N0} 超出盘片可写范围（LBA {limit:N0}）。", $"The lead-out of the SAO layout at LBA {layout.LeadoutLba:N0} is beyond the writable range of the disc (LBA {limit:N0}).");
                else if (capability.MaximumCueSheetLength > 0 && cue.Length > capability.MaximumCueSheetLength)
                    refusal = Zh.F($"光驱的 cue sheet 上限为 {capability.MaximumCueSheetLength} 字节，本盘需要 {cue.Length} 字节。", $"The drive accepts a cue sheet of at most {capability.MaximumCueSheetLength} bytes; this disc needs {cue.Length}.");
                else
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    session.BeginSessionAtOnce(cue, finalize, testWrite);
                    diagnose(Zh.F($"已发送 SAO cue sheet：{cue.Length / 8} 项；导入区起点 LBA {leadIn}；CD-TEXT {cdText.PackCount} 个数据包；", $"SAO cue sheet sent: {cue.Length / 8} entries; lead-in starts at LBA {leadIn}; CD-TEXT {cdText.PackCount} packs; ")
                        + Zh.F($"音轨起点 {string.Join(",", layout.TrackStarts)}；导出区 LBA {layout.LeadoutLba}。", $"track starts {string.Join(",", layout.TrackStarts)}; lead-out at LBA {layout.LeadoutLba}."));
                    return (layout, leadIn, null);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or COMException or TimeoutException or NotSupportedException)
        {
            refusal = Zh.F($"光驱拒绝了带 CD-TEXT 的 Session-at-Once 写入：{exception.Message}", $"The drive refused the Session-at-Once write with CD-TEXT: {exception.Message}");
        }

        diagnose(refusal + Zh.T(" 尚未向盘片写入任何数据。", " Nothing has been written to the disc yet."));
        if (confirmWithoutCdText?.Invoke(refusal) != true)
            throw new OperationCanceledException(Zh.F($"{refusal} 已按你的选择取消刻录，盘片未被写入。", $"{refusal} The burn was cancelled as you chose; the disc was not written."));
        diagnose(Zh.T("已确认不带 CD-TEXT 继续，改用原有写入方式。", "Continuing without CD-TEXT as confirmed, using the original write method."));
        return (null, 0, refusal);
    }

    /// <summary>Decides how the CD-Extra music session is written. Session-at-Once is needed
    /// for CD-TEXT and for any gap other than the Track-at-Once default; when the recorder
    /// cannot, the user decides (CD-TEXT and gaps separately) whether to go on without them,
    /// and null selects the unchanged Track-at-Once path. Nothing is written here. Returns the
    /// reason CD-TEXT was dropped, if it was.</summary>
    internal static (CdSaoLayout? Layout, long LeadInStart, string? CdTextSkipped) PrepareCdExtraSessionAtOnce(
        ICdExtraSession session, CdExtraBurnRequest request, IReadOnlyList<long> tracks,
        Action<string, string> set, Action<string> diagnose, CancellationToken cancellationToken)
    {
        bool wantText = request.CdText is not null;
        bool wantGaps = request.HasCustomTrackGaps;
        if (!wantText && !wantGaps) return (null, 0, null);

        set("media", wantText ? Zh.T("检查光驱能否写入 CD-TEXT（Session-at-Once）", "Checking whether the drive can write CD-TEXT (Session-at-Once)") : Zh.T("检查光驱能否按所选停顿写入（Session-at-Once）", "Checking whether the drive can write the chosen gaps (Session-at-Once)"));
        CdSaoLayout layout = new(tracks, HasCdText: wantText) { TrackGaps = wantGaps ? request.TrackGapSectors : null };
        string? refusal = null;
        try
        {
            CdSaoCapability capability = session.ReadSaoCapability();
            diagnose(Zh.F($"Session-at-Once 写入能力：{capability.Describe()}。", $"Session-at-Once write capability: {capability.Describe()}."));
            if (!capability.CanWriteCdText)
                refusal = Zh.T("所选光驱没有报告 Session-at-Once（SAO）写入。", "The selected drive does not report Session-at-Once (SAO) writing.");
            else if (request.TestWrite && !capability.TestWrite)
                refusal = Zh.T("所选光驱不支持 SAO 模式的模拟写入。", "The selected drive does not support test writes in SAO mode.");
            else
            {
                long leadIn = wantText ? session.ReadLeadInStart() : 0;
                byte[] cue = layout.BuildCueSheet();
                if (capability.MaximumCueSheetLength > 0 && cue.Length > capability.MaximumCueSheetLength)
                    refusal = Zh.F($"光驱的 cue sheet 上限为 {capability.MaximumCueSheetLength} 字节，本盘需要 {cue.Length} 字节。", $"The drive accepts a cue sheet of at most {capability.MaximumCueSheetLength} bytes; this disc needs {cue.Length}.");
                else
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    session.BeginSessionAtOnce(cue, finalize: false, request.TestWrite);
                    diagnose(Zh.F($"已发送 SAO cue sheet：{cue.Length / 8} 项；", $"SAO cue sheet sent: {cue.Length / 8} entries; ")
                        + (wantText ? Zh.F($"导入区起点 LBA {leadIn}；CD-TEXT {request.CdText!.PackCount} 个数据包；", $"lead-in starts at LBA {leadIn}; CD-TEXT {request.CdText!.PackCount} packs; ") : Zh.T("无 CD-TEXT；", "no CD-TEXT; "))
                        + Zh.F($"音轨起点 {string.Join(",", layout.TrackStarts)}；导出区 LBA {layout.LeadoutLba}。", $"track starts {string.Join(",", layout.TrackStarts)}; lead-out at LBA {layout.LeadoutLba}."));
                    return (layout, leadIn, null);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or COMException or TimeoutException or NotSupportedException)
        {
            refusal = Zh.F($"光驱拒绝了 Session-at-Once 写入：{exception.Message}", $"The drive refused the Session-at-Once write: {exception.Message}");
        }

        diagnose(refusal + Zh.T(" 尚未向盘片写入任何数据。", " Nothing has been written to the disc yet."));
        if (wantText)
        {
            string reason = refusal + Zh.T("无法写入 CD-TEXT。", "CD-TEXT cannot be written.");
            if (request.ConfirmWithoutCdText?.Invoke(reason) != true)
                throw new OperationCanceledException(Zh.F($"{reason} 已按你的选择取消刻录，盘片未被写入。", $"{reason} The burn was cancelled as you chose; the disc was not written."));
            diagnose(Zh.T("已确认不带 CD-TEXT 继续。", "Continuing without CD-TEXT as confirmed."));
        }
        if (wantGaps)
        {
            string reason = refusal + Zh.T("无法按所选的曲间停顿写入，只能用光驱默认的约 2 秒停顿。", "The chosen track gaps cannot be written; only the drive's default gap of about 2 seconds is possible.");
            if (request.ConfirmDefaultTrackGaps?.Invoke(reason) != true)
                throw new OperationCanceledException(Zh.F($"{reason} 已按你的选择取消刻录，盘片未被写入。", $"{reason} The burn was cancelled as you chose; the disc was not written."));
            diagnose(Zh.T("已确认改用约 2 秒的默认曲间停顿。", "Using the default track gap of about 2 seconds as confirmed."));
        }
        diagnose(Zh.T("改用 Track-at-Once 写入音乐区段。", "Writing the music session Track-at-Once instead."));
        return (null, 0, wantText ? refusal + Zh.T("无法写入 CD-TEXT。", "CD-TEXT cannot be written.") : null);
    }

    /// <summary>Writes the whole SAO audio session: lead-in with CD-TEXT, the 150-block pre-gap,
    /// each track (later tracks behind a 152-block silent pre-gap) and two closing blocks of
    /// silence. Returns the music bytes written.</summary>
    internal static long WriteSessionAtOnce(ICdExtraSession session, CdSaoLayout layout, long leadInStart,
        CdTextLeadIn? cdText, IReadOnlyList<(long Sectors, long Bytes, Action<Stream, CancellationToken> Produce)> tracks,
        OpticalBurnBufferOptions buffer, CdExtraProgressTracker tracker, Action<string, string> set,
        CancellationToken cancellationToken)
    {
        if (cdText is not null)
        {
            set("write", Zh.T("写入导入区 CD-TEXT", "Writing the CD-TEXT lead-in"));
            using (cancellationToken.Register(session.CancelWrite))
                session.WriteSaoLeadIn(leadInStart, cdText);
        }
        using (cancellationToken.Register(session.CancelWrite))
            session.WriteSaoSilence(-CdSaoLayout.FirstPregapSectors, CdSaoLayout.FirstPregapSectors);
        IReadOnlyList<long> starts = layout.TrackStarts;
        long audioBase = 0;
        for (int index = 0; index < tracks.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (index > 0 && layout.GapBefore(index) is > 0 and var gap)
            {
                using (cancellationToken.Register(session.CancelWrite))
                    session.WriteSaoSilence(starts[index] - gap, gap);
            }
            string withText = cdText is null ? "" : Zh.T("，含 CD-TEXT", ", with CD-TEXT");
            string label = Zh.F($"第 1 区段：写入第 {index + 1}/{tracks.Count} 首音乐（SAO{withText}）", $"Session 1: writing music track {index + 1}/{tracks.Count} (SAO{withText})");
            set("write", label);
            tracker.BeginPhase(label, audioBase);
            using GeneratedContentComStream pcm = new(tracks[index].Bytes, tracks[index].Produce, null,
                cancellationToken, buffer);
            pcm.WaitUntilPrebuffered(cancellationToken);
            using (cancellationToken.Register(session.CancelWrite))
                session.WriteSaoAudio(pcm, starts[index], tracks[index].Sectors);
            audioBase += tracks[index].Bytes;
        }
        if (layout.TrailingSilence > 0)
        {
            using (cancellationToken.Register(session.CancelWrite))
                session.WriteSaoSilence(starts[^1] + tracks[^1].Sectors, layout.TrailingSilence);
        }
        return audioBase;
    }

    /// <summary>Reads the CD-TEXT back from the finished disc. A failure is reported, never
    /// thrown: the music and picture are already written and verified.</summary>
    internal static CdTextBurnOutcome ReadBackCdText(ICdExtraSession session, Action<string, string> set, Action<string> diagnose)
    {
        set("cdtext-verify", Zh.T("从盘片读回 CD-TEXT", "Reading the CD-TEXT back from the disc"));
        try
        {
            byte[] packs = session.ReadCdTextPacks();
            diagnose(Zh.F($"CD-TEXT 读回：{packs.Length / CdTextLeadIn.PackBytes} 个数据包。", $"CD-TEXT read back: {packs.Length / CdTextLeadIn.PackBytes} packs."));
            return new CdTextBurnOutcome(true, packs, packs.Length == 0 ? Zh.T("光驱没有从盘片读出 CD-TEXT。", "The drive read no CD-TEXT from the disc.") : null);
        }
        catch (Exception exception) when (exception is IOException or COMException or TimeoutException)
        {
            diagnose(Zh.F($"CD-TEXT 读回失败：{exception.Message}", $"Reading the CD-TEXT back failed: {exception.Message}"));
            return new CdTextBurnOutcome(true, null, exception.Message);
        }
    }

    internal static void ValidateCdExtraMedia(CdExtraBurnRequest request, CdExtraMediaInfo media)
    {
        if (!DynamicCdExtraSession.IsRecordableCdProfile(media.Profile))
            throw new InvalidOperationException(Zh.F($"CD-Extra 需要 CD-R 或 CD-RW 盘片（当前 Profile 0x{media.Profile:X4}）。", $"CD-Extra needs a CD-R or CD-RW disc (current Profile 0x{media.Profile:X4})."));
        if (media.DiscStatus != CdDiscInformation.Empty)
            throw new InvalidOperationException(Zh.T("CD-Extra 需要全新的空白 CD-R 或已擦除的 CD-RW，当前盘片已有数据，已取消刻录。", "CD-Extra needs a new blank CD-R or an erased CD-RW; this disc already holds data, so the burn was cancelled."));
        CdTaoFeature tao = media.TaoFeature;
        if (!tao.Current || tao.DataTypes != 0 && (!tao.SupportsDataBlockType(CdWriteParameters.RawAudioBlock)
            || !tao.SupportsDataBlockType(CdWriteParameters.Mode1Block)))
            throw new InvalidOperationException(Zh.T("所选光驱没有报告 CD 轨道一次写入（Track-at-Once）所需的音频与 Mode 1 数据块格式。", "The selected drive does not report the audio and Mode 1 data block formats that Track-at-Once writing needs."));
        if (request.TestWrite && !tao.TestWrite)
            throw new InvalidOperationException(Zh.T("所选光驱不支持模拟写入（Test Write）。", "The selected drive does not support test writes."));
        // The data track ends two run-out blocks before the ATIP lead-out start.
        long available = media.AtipLeadoutStart - CdExtraBurnRequest.RunOutSectors - request.PredictedSession2StartLba;
        if (available < CdExtraAudioTrack.MinimumSectors + CdExtraBurnRequest.DataPostgapSectors)
            throw new InvalidOperationException(
                Zh.F($"盘片容量不足：音乐结束后第 2 区段预计从 LBA {request.PredictedSession2StartLba:N0} 开始，", $"Not enough room on the disc: after the music, session 2 is expected to start at LBA {request.PredictedSession2StartLba:N0}, ")
                + Zh.F($"到预刻槽引出区 LBA {media.AtipLeadoutStart:N0} 只剩 {Math.Max(0, available):N0} 扇区。", $"leaving only {Math.Max(0, available):N0} sectors before the pregroove lead-out at LBA {media.AtipLeadoutStart:N0}."));
    }
}
