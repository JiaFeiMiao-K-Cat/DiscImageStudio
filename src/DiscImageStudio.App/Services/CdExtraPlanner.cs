using System.IO;
using System.Security;
using DiscImageStudio.Burning;
using DiscImageStudio.Cd;
using DiscImageStudio.Core;
using DiscImageStudio.Localization;

namespace DiscImageStudio.Services;

/// <summary>One music file as read for the design page. <see cref="Error"/> is worded each
/// time it is read, so a language switch re-words it without reading the file again.</summary>
internal sealed record CdExtraTrackProbe(string Path, CdMusicTrackInfo? Info, Exception? Failure = null)
{
    public string? Error => Failure is null ? null : CdExtraPlanner.DescribeProbeError(Failure);
}

internal enum CdExtraPlanProblem
{
    None,
    NoMusic,
    UnreadableMusic,
    /// <summary>The music leaves too little room for the picture session.</summary>
    Capacity,
    /// <summary>The picture session fits, but not together with the disc files.</summary>
    DataCapacity,
    /// <summary>The picture session's filesystem cannot be planned: the folder is missing or
    /// unreadable, the volume label is invalid, or a file is not supported.</summary>
    DataError,
}

/// <summary>A CD-Extra plan for previews, export and burning: the music layout of session 1
/// and the picture session's data track. Without a measured address the session 2 start is
/// the Track-at-Once prediction; the burner replaces it with the recorder's value. With
/// <see cref="CdExtraPlanProblem.DataCapacity"/> or <see cref="CdExtraPlanProblem.DataError"/>
/// the music layout is still known, so the rings and shares can be shown with the problem.</summary>
internal sealed record CdExtraPlan(
    IReadOnlyList<CdExtraTrackProbe> Tracks,
    CdExtraLayout? Layout,
    CdDataLayoutPlan? DataPlan,
    CdExtraPlanProblem Problem,
    Exception? DataFailure = null)
{
    public bool IsValid => Layout is not null && DataPlan is not null && Problem == CdExtraPlanProblem.None;

    public TimeSpan MusicDuration => TimeSpan.FromTicks(Tracks.Sum(track => track.Info?.Duration.Ticks ?? 0));
}

/// <summary>Single CD-Extra planning path shared by the design guide, previews, export and
/// burning, so all of them see the same rings and the same picture session.</summary>
internal static class CdExtraPlanner
{
    /// <summary>One probe per listed file, so the number of tracks is the number of files.
    /// For layouts and previews a file in another format is only measured; with
    /// <paramref name="forWriting"/> its converted CD-audio WAV is required (burning).</summary>
    internal static IReadOnlyList<CdExtraTrackProbe> Probe(IReadOnlyList<string> paths,
        CancellationToken cancellationToken = default, bool forWriting = false)
    {
        ArgumentNullException.ThrowIfNull(paths);
        List<CdExtraTrackProbe> probes = new(paths.Count);
        foreach (string path in paths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                probes.Add(new CdExtraTrackProbe(path, forWriting
                    ? CdMusicFile.Inspect(CdMusicSources.Resolve(path)) : CdMusicSources.Measure(path)));
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException
                or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                probes.Add(new CdExtraTrackProbe(path, null, exception));
            }
        }
        return probes;
    }

    internal static CdExtraPlan Plan(CdDiscParameters parameters, IReadOnlyList<string> trackPaths,
        string? dataDirectory, string volumeLabel, bool filesAtOuterRing,
        long? measuredSession2StartLba = null, long? dataTrackSectorLimit = null,
        CancellationToken cancellationToken = default, IReadOnlyList<long>? trackGaps = null, bool forWriting = false)
        => Plan(parameters, Probe(trackPaths, cancellationToken, forWriting), dataDirectory, volumeLabel, filesAtOuterRing,
            measuredSession2StartLba, dataTrackSectorLimit, trackGaps);

    internal static CdExtraPlan Plan(CdDiscParameters parameters, IReadOnlyList<CdExtraTrackProbe> probes,
        string? dataDirectory, string volumeLabel, bool filesAtOuterRing,
        long? measuredSession2StartLba = null, long? dataTrackSectorLimit = null, IReadOnlyList<long>? trackGaps = null)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        ArgumentNullException.ThrowIfNull(probes);
        if (probes.Count == 0)
            return new CdExtraPlan(probes, null, null, CdExtraPlanProblem.NoMusic);
        if (probes.Any(probe => probe.Info is null))
            return new CdExtraPlan(probes, null, null, CdExtraPlanProblem.UnreadableMusic);
        if (probes.Count > CdExtraLayout.MaximumAudioTracks)
            return new CdExtraPlan(probes, null, null, CdExtraPlanProblem.Capacity);

        CdExtraLayout layout;
        try
        {
            layout = CdExtraLayout.Plan(parameters,
                probes.Select(probe => probe.Info!.RecordedSectors).ToArray(),
                measuredSession2StartLba, dataTrackSectorLimit, trackGaps);
        }
        catch (Exception exception) when (IsCapacity(exception))
        {
            return new CdExtraPlan(probes, null, null, CdExtraPlanProblem.Capacity, exception);
        }

        try
        {
            CdDataLayoutPlan dataPlan = PrepareSession(parameters, layout, dataDirectory, volumeLabel, filesAtOuterRing);
            return new CdExtraPlan(probes, layout, dataPlan, CdExtraPlanProblem.None);
        }
        catch (Exception exception) when (IsCapacity(exception))
        {
            // When an empty filesystem still fits, the folder is what does not fit;
            // otherwise the music left too little room for the picture session.
            return dataDirectory is not null && FitsWithoutFiles(parameters, layout, volumeLabel)
                ? new CdExtraPlan(probes, layout, null, CdExtraPlanProblem.DataCapacity, exception)
                : new CdExtraPlan(probes, null, null, CdExtraPlanProblem.Capacity, exception);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException or SecurityException)
        {
            return new CdExtraPlan(probes, layout, null, CdExtraPlanProblem.DataError, exception);
        }
    }

    /// <summary>The localized reason a plan cannot be exported, previewed or burned.</summary>
    internal static string DescribeProblem(CdExtraPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return plan.Problem switch
        {
            CdExtraPlanProblem.NoMusic => L.T("CD-Extra 需要至少一首音乐：请在设计页添加音乐，或切换回“整盘图片”。"),
            CdExtraPlanProblem.UnreadableMusic when plan.Tracks.Any(track => track.Info is null)
                && plan.Tracks.All(track => track.Info is not null || CdMusicSources.IsConverting(track.Failure))
                => plan.Tracks.Any(track => track.Failure is CdMusicConvertingException { MeasuringOnly: false })
                    ? L.T("音乐正在转换为 CD 音频，完成后显示布局。")
                    : L.T("正在读取音乐长度，完成后显示布局。"),
            CdExtraPlanProblem.UnreadableMusic => L.T("有音乐文件无法使用，请删除或替换标红的音轨。"),
            CdExtraPlanProblem.DataCapacity => L.T("随盘文件太大：图片区段放不下这些文件。"),
            CdExtraPlanProblem.DataError => L.F($"图片区段无法规划：{plan.DataFailure?.Message}"),
            _ => L.T("音乐太长：音乐区之后没有足够空间写入图片区段。"),
        };
    }

    internal static string DescribeProbeError(Exception exception) => exception switch
    {
        CdMusicConvertingException { MeasuringOnly: true } => L.T("正在读取长度…"),
        CdMusicConvertingException => L.T("正在转换为 CD 音频…"),
        CdMusicDecodeException { InnerException: System.Runtime.InteropServices.COMException or NotImplementedException } decode
            => L.F($"Windows 无法解码此文件（{DescribeDecoderCode(decode.InnerException!)}）：可能缺少解码器，或文件已损坏"),
        CdMusicDecodeException decode => L.F($"无法转换为 CD 音频：{decode.Message}"),
        FileNotFoundException or DirectoryNotFoundException => L.T("文件不存在"),
        InvalidDataException => L.T("需要 44.1 kHz、16 位、立体声 PCM 的 WAV 文件"),
        UnauthorizedAccessException => L.T("没有读取权限"),
        _ => exception.Message,
    };

    private static string DescribeDecoderCode(Exception exception)
        => exception is NotImplementedException ? "NotImplemented" : $"0x{exception.HResult:X8}";

    private static CdDataLayoutPlan PrepareSession(CdDiscParameters parameters, CdExtraLayout layout,
        string? dataDirectory, string volumeLabel, bool filesAtOuterRing)
        => CdDataImageGenerator.PrepareSessionLayout(parameters, layout.Session2StartLba, layout.DataTrackSectors,
            dataDirectory, volumeLabel, filesAtOuterRing);

    private static bool FitsWithoutFiles(CdDiscParameters parameters, CdExtraLayout layout, string volumeLabel)
    {
        try
        {
            PrepareSession(parameters, layout, null, volumeLabel, filesAtOuterRing: false);
            return true;
        }
        catch (Exception exception) when (exception is ArgumentException or IOException)
        {
            return false;
        }
    }

    private static bool IsCapacity(Exception exception)
        => exception is CdExtraCapacityException
            || exception is ArgumentException argument
                && (argument.Message.Contains("leaves no CD sectors for drawing")
                    || argument.Message.Contains("exceed the disc capacity")
                    || argument.Message.Contains("disc has only")
                    || argument.Message.Contains("too small for filesystem metadata")
                    || argument.Message.Contains("does not fit the"));

    /// <summary>
    /// CD-Extra request: the music tracks stream their padded PCM; the picture session is
    /// generated only after the recorder reports where session 2 starts, so the picture and
    /// its filesystem use the measured address rather than the prediction. In a simulated
    /// burn the predicted address is used.
    /// </summary>
    internal static CdExtraBurnRequest CreateBurnRequest(
        string imagePath,
        CdDiscParameters parameters,
        CdExtraPlan plan,
        string? dataDirectory,
        string volumeLabel,
        bool filesAtOuterRing,
        ToneProfile tone,
        string deviceId,
        OpticalWriteSpeed? writeSpeed,
        bool testWrite = false,
        Func<CdExtraLayout, CdDataLayoutPlan, CdExtraDataContent, CdExtraDataContent>? prepareImage = null,
        IReadOnlyList<long>? trackGaps = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        parameters.Validate();
        if (!plan.IsValid)
        {
            throw new ArgumentException(CdExtraPlanner.DescribeProblem(plan));
        }

        ToneProfile capturedTone = tone.Normalized();
        string? folder = string.IsNullOrWhiteSpace(dataDirectory) ? null : dataDirectory.Trim();
        string label = string.IsNullOrWhiteSpace(volumeLabel) ? "CD_IMAGE" : volumeLabel.Trim();
        CdMusicTrackInfo[] tracks = plan.Tracks.Select(track => track.Info!).ToArray();
        long[] sectors = tracks.Select(track => track.RecordedSectors).ToArray();
        // PrepareAudio pins and verifies every file before the first WRITE; the producers
        // then read the samples through those handles, so neither an edit nor a changed
        // timestamp can stop the music session half-way.
        PinnedMusic pinned = new();
        CdExtraAudioTrack[] audio = tracks
            .Select(track => new CdExtraAudioTrack(track.RecordedSectors,
                (output, token) => pinned.WritePaddedPcm(track, output, token)))
            .ToArray();
        CdExtraLayout predicted = plan.Layout!;
        return new CdExtraBurnRequest(deviceId, audio, start =>
            {
                // The gaps the recorder actually wrote: the chosen ones, or the Track-at-Once
                // default when the user agreed to fall back to it.
                IReadOnlyList<long>? written = start.AudioTrackStarts.Count == sectors.Length
                    ? CdExtraLayout.GapsFromStarts(start.AudioTrackStarts, sectors)
                    : trackGaps;
                CdExtraLayout layout = start.Simulated
                    ? predicted
                    : CdExtraLayout.Plan(parameters, sectors, start.NextWritableAddress, start.FreeBlocks,
                        written is { } gaps && gaps.All(gap => gap is >= 0 and <= CdExtraLayout.MaximumTrackGapSectors) ? gaps : null);
                CdDataLayoutPlan data = CdDataImageGenerator.PrepareSessionLayout(parameters,
                    layout.Session2StartLba, layout.DataTrackSectors, folder, label, filesAtOuterRing);
                var content = new CdExtraDataContent(data.TrackSectors, (output, token) =>
                    CdDataImageGenerator.GenerateToStream(imagePath, output, parameters, data,
                        cancellationToken: token, tone: capturedTone));
                return prepareImage?.Invoke(layout, data, content) ?? content;
            },
            predicted.Session2StartLba,
            plan.DataPlan!.TrackSectors,
            writeSpeed,
            TestWrite: testWrite,
            PrepareAudio: () => pinned.Pin(tracks))
        {
            TrackGapSectors = trackGaps,
        };
    }

    /// <summary>Hands the music files pinned by PrepareAudio to the track producers. Without a
    /// pin (a recorder that never calls PrepareAudio) each producer verifies its file itself.</summary>
    private sealed class PinnedMusic
    {
        private CdMusicPin? _pin;

        internal IDisposable Pin(IReadOnlyList<CdMusicTrackInfo> tracks)
        {
            CdMusicPin pin = CdMusicFile.PinUnchanged(tracks);
            Volatile.Write(ref _pin, pin);
            return pin;
        }

        internal void WritePaddedPcm(CdMusicTrackInfo track, Stream output, CancellationToken cancellationToken)
        {
            if (Volatile.Read(ref _pin) is { } pin) pin.WritePaddedPcm(track, output, cancellationToken);
            else CdMusicFile.WritePaddedPcm(track, output, cancellationToken);
        }
    }

}
