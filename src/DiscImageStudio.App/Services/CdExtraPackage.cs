using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using DiscImageStudio.Burning;
using DiscImageStudio.Cd;
using DiscImageStudio.Core;
using NAudio.Wave;

namespace DiscImageStudio.Services;

internal sealed record CdExtraProgress(string Message, double? Fraction = null);
/// <summary>One track of a burn package. <paramref name="GapBefore"/> is the silence in front of
/// it in blocks (75 per second), chosen in the CD Extra window; absent on the first track and
/// in packages made before 11.1.4, which use <see cref="CdExtraLayout.DefaultTrackGapSectors"/>.</summary>
internal sealed record CdExtraPackageTrack(string File, string Title, string Sha256, long Sectors,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    long? GapBefore = null);

/// <summary>CD-TEXT of a burn package: album fields and one entry per track, in track order.
/// Absent in packages without CD-TEXT (and in all packages made before CD-TEXT support), which then
/// burn exactly as before.</summary>
internal sealed record CdExtraPackageCdText(string? AlbumTitle, string? AlbumPerformer,
    IReadOnlyList<CdTextTrack> Tracks)
{
    internal CdTextAlbum ToAlbum() => new CdTextAlbum(AlbumTitle, AlbumPerformer, Tracks).Normalized();
}
internal sealed record CdExtraPackage(int Version, CdDiscParameters Geometry, ToneProfile Tone,
    string ArtworkSha256, IReadOnlyList<CdExtraPackageTrack> Tracks,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    CdExtraPackageCdText? CdText = null)
{
    internal const string ManifestName = "package.cdextra.json";
    internal static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    internal long EstimatedStart => CdExtraLayout.Plan(Geometry, Tracks.Select(t => t.Sectors).ToArray(),
        trackGaps: TrackGaps).Session2StartLba;

    /// <summary>Silence between consecutive tracks; null when every gap is the default, so
    /// such packages burn exactly as before (Track-at-Once unless CD-TEXT needs SAO).</summary>
    internal IReadOnlyList<long>? TrackGaps
    {
        get
        {
            long[] gaps = Tracks.Skip(1).Select(track => track.GapBefore ?? CdExtraLayout.DefaultTrackGapSectors).ToArray();
            return CdExtraLayout.IsDefaultGaps(gaps) ? null : gaps;
        }
    }

    internal static CdExtraPackage Create(string directory, string image, IReadOnlyList<string> music,
        CdDiscParameters geometry, ToneProfile tone, Action<string> progress, CancellationToken token,
        IProgress<CdExtraProgress>? status = null, CdExtraPackageCdText? cdText = null,
        IReadOnlyList<long>? trackGaps = null)
    {
        if (cdText is not null)
        {
            if (cdText.Tracks.Count != music.Count) throw new ArgumentException(Zh.T("CD-TEXT 曲目数与音乐数不一致。", "The number of CD-TEXT tracks does not match the music."));
            _ = CdTextPacks.Encode(cdText.ToAlbum());
        }
        geometry.Validate(); tone.Validate();
        if (music.Count is < 1 or > 98) throw new ArgumentException(Zh.T("请选择 1–98 首音乐。", "Choose 1 to 98 music tracks."));
        if (trackGaps is not null && (trackGaps.Count != music.Count - 1
            || trackGaps.Any(gap => gap is < 0 or > CdExtraLayout.MaximumTrackGapSectors)))
            throw new ArgumentException(Zh.T("曲间停顿必须在 0–60 秒之间。", "A track gap must be from 0 to 60 seconds."));
        token.ThrowIfCancellationRequested();
        string staging = directory + ".partial-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(staging);
        try
        {
            CdExtraPackage created = WritePackage(staging, image, music, geometry, tone, progress, token, status, cdText, trackGaps);
            token.ThrowIfCancellationRequested();
            Directory.Move(staging, directory);
            return created;
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        }
    }

    private static CdExtraPackage WritePackage(string directory, string image, IReadOnlyList<string> music,
        CdDiscParameters geometry, ToneProfile tone, Action<string> progress, CancellationToken token,
        IProgress<CdExtraProgress>? status, CdExtraPackageCdText? cdText, IReadOnlyList<long>? trackGaps)
    {
        File.Copy(image, Path.Combine(directory, "artwork.png"), overwrite: false);
        List<CdExtraPackageTrack> tracks = [];
        for (int i = 0; i < music.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            progress(Zh.F($"转换音乐 {i + 1}/{music.Count}：{Path.GetFileName(music[i])}", $"Converting music {i + 1}/{music.Count}: {Path.GetFileName(music[i])}"));
            string name = $"track-{i + 1:D2}.wav";
            string path = Path.Combine(directory, name);
            long sectors = ConvertAudio(music[i], path, geometry.TotalBytes, token);
            tracks.Add(new(name, Path.GetFileName(music[i]), Hash(path), sectors,
                i > 0 && trackGaps is not null ? trackGaps[i - 1] : null));
            _ = CdExtraLayout.Plan(geometry, tracks.Select(t => t.Sectors).ToArray(),
                trackGaps: trackGaps?.Take(tracks.Count - 1).ToArray());
            status?.Report(new(Zh.F($"已转换音乐 {i + 1}/{music.Count}", $"Converted music {i + 1}/{music.Count}"), (i + 1.0) / music.Count));
        }
        CdExtraPackage package = new(1, geometry, tone, Hash(Path.Combine(directory, "artwork.png")), tracks, cdText);
        File.WriteAllText(Path.Combine(directory, ManifestName), JsonSerializer.Serialize(package, Json));
        File.WriteAllText(Path.Combine(directory, "README.txt"),
            Zh.T("CD Extra 刻录包\r\n在 DiscImageStudio 刻录页打开 CD Extra，选择“打开刻录包”。\r\n", "CD Extra burn package\r\nOpen CD Extra from the burn page of DiscImageStudio and choose \"Open package\".\r\n")
            + Zh.T("第一会话是 track-XX.wav 音乐，第二会话是图案数据。不要把图案另刻为 AUDIO 轨。\r\n", "Session 1 is the music (track-XX.wav); session 2 is the picture data. Do not burn the picture as an AUDIO track.\r\n")
            + Zh.T("图案数据镜像在音乐刻完、读取实际第二会话起点后生成；不要手工拼接 WAV 与 ISO。\r\n", "The picture image is generated after the music is written and the real start of session 2 is read; do not join the WAVs and an ISO by hand.\r\n")
            + Zh.T("音乐越长，外圈可绘图范围越小。每轨不足 4 秒时补静音至 4 秒。\r\n", "The longer the music, the smaller the drawable outer area. Tracks shorter than 4 seconds are padded with silence to 4 seconds.\r\n")
            + Zh.T("第二会话采用 Mode 1 数据轨，镜像按刻录机报告的实际起点生成。\r\n", "Session 2 is a Mode 1 data track; its image is generated for the start address the recorder reports.\r\n"));
        return package;
    }

    internal static CdExtraPackage Load(string directory)
    {
        CdExtraPackage package = JsonSerializer.Deserialize<CdExtraPackage>(
            File.ReadAllText(Path.Combine(directory, ManifestName)), Json)
            ?? throw new InvalidDataException(Zh.T("刻录包为空。", "The package is empty."));
        if (package.Version != 1 || package.Geometry is null || package.Tracks is null || package.Tracks.Count is < 1 or > 98)
            throw new InvalidDataException(Zh.T("刻录包格式不受支持。", "The package format is not supported."));
        package.Geometry.Validate(); package.Tone.Validate();
        if (Hash(Path.Combine(directory, "artwork.png")) != package.ArtworkSha256)
            throw new InvalidDataException(Zh.T("图案文件已变化，请重新准备刻录包。", "The picture file has changed; prepare the package again."));
        foreach (var track in package.Tracks)
        {
            if (track is null || string.IsNullOrWhiteSpace(track.File) || track.File != Path.GetFileName(track.File) || !track.File.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(Zh.T("刻录包曲目路径无效。", "A track path in the package is invalid."));
            string path = Path.Combine(directory, track.File);
            ValidateWave(path, track.Sectors);
            if (Hash(path) != track.Sha256) throw new InvalidDataException(Zh.T("音乐文件已变化：", "A music file has changed: ") + track.File);
            if (track.GapBefore is { } gap && (ReferenceEquals(track, package.Tracks[0])
                || gap is < 0 or > CdExtraLayout.MaximumTrackGapSectors))
                throw new InvalidDataException(Zh.T("刻录包的曲间停顿无效。", "A track gap in the package is invalid."));
        }
        if (package.CdText is { } text)
        {
            if (text.Tracks is null || text.Tracks.Count != package.Tracks.Count)
                throw new InvalidDataException(Zh.T("刻录包的 CD-TEXT 曲目数与音乐数不一致。", "The number of CD-TEXT tracks in the package does not match the music."));
            try { _ = CdTextPacks.Encode(text.ToAlbum()); }
            catch (CdTextTooLongException) { throw new InvalidDataException(Zh.T("刻录包的 CD-TEXT 超出一张盘的容量。", "The package's CD-TEXT exceeds what a disc can hold.")); }
        }
        _ = package.EstimatedStart;
        return package;
    }

    internal CdExtraBurnRequest CreateBurnRequest(string directory, string deviceId, OpticalWriteSpeed speed,
        CancellationToken token, Action<string> log)
    {
        token.ThrowIfCancellationRequested();
        string session = Path.Combine(directory, "data-" + Guid.NewGuid().ToString("N"));
        string files = Path.Combine(session, "files");
        Directory.CreateDirectory(files);
        File.WriteAllText(Path.Combine(files, "README.TXT"),
            "DiscImageStudio artwork data session. Audio is in the first session.\r\n");
        string[] tracks = Tracks.Select(t => Path.Combine(directory, t.File)).ToArray();
        IReadOnlyList<long>? gaps = TrackGaps;
        CdExtraPlan plan = CdExtraPlanner.Plan(Geometry, tracks, files, "CD_EXTRA", false, cancellationToken: token, trackGaps: gaps);
        CdExtraBurnRequest request = CdExtraPlanner.CreateBurnRequest(Path.Combine(directory, "artwork.png"), Geometry, plan, files,
            "CD_EXTRA", false, Tone, deviceId, speed, prepareImage: SaveMeasuredImage, trackGaps: gaps);
        CdTextAlbum? album = CdText?.ToAlbum();
        return album is null || album.IsEmpty ? request
            : request with { CdText = new CdTextLeadIn(CdTextPacks.Encode(album).Packs) };

        CdExtraDataContent SaveMeasuredImage(CdExtraLayout layout, CdDataLayoutPlan dataPlan, CdExtraDataContent data)
        {
            token.ThrowIfCancellationRequested();
            string iso = Path.Combine(session, "artwork-data.iso");
            string partial = iso + ".partial";
            log(Zh.F($"第二会话从 LBA {layout.Session2StartLba} 开始，生成 {data.Sectors} 扇区的图案镜像。", $"Session 2 starts at LBA {layout.Session2StartLba}; generating a picture image of {data.Sectors} sectors."));
            try
            {
                using (FileStream output = new(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    data.Produce(output, token);
                    if (output.Length != data.ContentLength) throw new IOException(Zh.T("图案镜像长度与布局不符。", "The picture image length does not match the layout."));
                    output.Flush(true);
                }
                token.ThrowIfCancellationRequested();
                File.Move(partial, iso);
            }
            finally { File.Delete(partial); }

            CdExtraImageMetadata metadata = CdExtraImageMetadata.Create(layout, dataPlan, Tone);
            CdExtraImageMetadata.Save(iso, metadata);
            File.WriteAllText(Path.Combine(session, "layout.json"), JsonSerializer.Serialize(new
            {
                format = metadata.Format, sessionStart = layout.Session2StartLba, drawingStart = dataPlan.DrawingStartLba,
                endExclusive = layout.DataEndLbaExclusive, geometry = Geometry,
            }, Json));
            log(Zh.T("已保存本次刻录的图案镜像：", "Saved this burn's picture image: ") + iso);
            return new CdExtraDataContent(data.Sectors, (output, cancellation) =>
            {
                using FileStream input = File.OpenRead(iso);
                byte[] buffer = new byte[128 * 1024];
                int read;
                while ((read = input.Read(buffer)) != 0)
                {
                    cancellation.ThrowIfCancellationRequested();
                    output.Write(buffer, 0, read);
                }
            }) { SavedImagePath = iso };
        }
    }

    /// <summary>The CD-audio bytes <see cref="ConvertAudio"/> would decode from
    /// <paramref name="input"/> (before sector padding), counted without writing anything.</summary>
    internal static long MeasureAudio(string input, long maximumBytes, CancellationToken token)
    {
        using WaveStream source = Path.GetExtension(input).Equals(".wav", StringComparison.OrdinalIgnoreCase)
            ? new WaveFileReader(input) : new MediaFoundationReader(input);
        bool exact = source.WaveFormat.Encoding == WaveFormatEncoding.Pcm
            && source.WaveFormat.SampleRate == 44100 && source.WaveFormat.BitsPerSample == 16
            && source.WaveFormat.Channels == 2;
        using MediaFoundationResampler? converter = exact ? null : new(source, new WaveFormat(44100, 16, 2)) { ResamplerQuality = 60 };
        IWaveProvider provider = converter is null ? source : converter;
        byte[] buffer = new byte[2352 * 64];
        long count = 0;
        int read;
        while ((read = provider.Read(buffer, 0, buffer.Length)) > 0)
        {
            token.ThrowIfCancellationRequested();
            count = checked(count + read);
            if (count > maximumBytes) throw new ArgumentException(Zh.T("音乐超出盘片容量。", "The music exceeds the disc capacity."));
        }
        if (count == 0 || count % 4 != 0) throw new InvalidDataException(Zh.T("音乐解码后没有完整的立体声样本。", "The decoded music has no complete stereo samples."));
        return count;
    }

    internal static long ConvertAudio(string input, string output, long maximumBytes, CancellationToken token)
    {
        using WaveStream source = Path.GetExtension(input).Equals(".wav", StringComparison.OrdinalIgnoreCase)
            ? new WaveFileReader(input) : new MediaFoundationReader(input);
        WaveFormat targetFormat = new(44100, 16, 2);
        bool exact = source.WaveFormat.Encoding == WaveFormatEncoding.Pcm
            && source.WaveFormat.SampleRate == 44100 && source.WaveFormat.BitsPerSample == 16
            && source.WaveFormat.Channels == 2;
        using MediaFoundationResampler? converter = exact ? null : new(source, targetFormat) { ResamplerQuality = 60 };
        IWaveProvider provider = converter is null ? source : converter;
        using FileStream target = new(output, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        target.Write(new byte[44]);
        byte[] buffer = new byte[2352 * 64];
        long count = 0;
        int read;
        while ((read = provider.Read(buffer, 0, buffer.Length)) > 0)
        {
            token.ThrowIfCancellationRequested();
            count = checked(count + read);
            if (count > maximumBytes) throw new ArgumentException(Zh.T("音乐超出盘片容量。", "The music exceeds the disc capacity."));
            target.Write(buffer, 0, read);
        }
        if (count == 0 || count % 4 != 0) throw new InvalidDataException(Zh.T("音乐解码后没有完整的立体声样本。", "The decoded music has no complete stereo samples."));
        long padded = Math.Max(300 * 2352L, checked((count + 2351) / 2352 * 2352));
        if (padded > maximumBytes) throw new ArgumentException(Zh.T("音乐对齐后的长度超出盘片容量。", "The music exceeds the disc capacity after alignment."));
        target.SetLength(44 + padded);
        target.Position = 0;
        Span<byte> header = stackalloc byte[44];
        header.Clear();
        "RIFF"u8.CopyTo(header); BinaryPrimitives.WriteUInt32LittleEndian(header[4..], checked((uint)padded + 36));
        "WAVEfmt "u8.CopyTo(header[8..]); BinaryPrimitives.WriteUInt32LittleEndian(header[16..], 16);
        BinaryPrimitives.WriteUInt16LittleEndian(header[20..], 1); BinaryPrimitives.WriteUInt16LittleEndian(header[22..], 2);
        BinaryPrimitives.WriteUInt32LittleEndian(header[24..], 44100); BinaryPrimitives.WriteUInt32LittleEndian(header[28..], 176400);
        BinaryPrimitives.WriteUInt16LittleEndian(header[32..], 4); BinaryPrimitives.WriteUInt16LittleEndian(header[34..], 16);
        "data"u8.CopyTo(header[36..]); BinaryPrimitives.WriteUInt32LittleEndian(header[40..], checked((uint)padded));
        target.Write(header); target.Flush(true);
        return padded / 2352;
    }

    private static void ValidateWave(string path, long sectors)
    {
        if (sectors < 300 || sectors > 450000) throw new InvalidDataException(Zh.T("曲目长度无效。", "The track length is invalid."));
        using FileStream file = File.OpenRead(path);
        Span<byte> h = stackalloc byte[44]; file.ReadExactly(h);
        if (!h[..4].SequenceEqual("RIFF"u8) || !h.Slice(8, 8).SequenceEqual("WAVEfmt "u8)
            || BinaryPrimitives.ReadUInt32LittleEndian(h[16..]) != 16
            || BinaryPrimitives.ReadUInt16LittleEndian(h[20..]) != 1
            || BinaryPrimitives.ReadUInt16LittleEndian(h[22..]) != 2
            || BinaryPrimitives.ReadUInt32LittleEndian(h[24..]) != 44100
            || BinaryPrimitives.ReadUInt16LittleEndian(h[34..]) != 16
            || !h.Slice(36, 4).SequenceEqual("data"u8)
            || BinaryPrimitives.ReadUInt32LittleEndian(h[40..]) != sectors * 2352
            || file.Length != 44 + sectors * 2352)
            throw new InvalidDataException(Zh.T("曲目不是刻录包的标准 CD PCM：", "The track is not the package's standard CD PCM: ") + path);
    }

    private static string Hash(string path)
    {
        using FileStream file = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(file));
    }
}
