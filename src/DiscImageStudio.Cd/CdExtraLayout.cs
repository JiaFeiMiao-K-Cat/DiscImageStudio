namespace DiscImageStudio.Cd;

/// <summary>Raised when the music leaves no room for the picture session.</summary>
public sealed class CdExtraCapacityException(string message) : ArgumentException(message);

/// <summary>One audio track of the first session, in absolute LBAs (LBA 0 = 00:02:00).</summary>
public sealed record CdExtraAudioTrackLayout(int Number, long StartLba, long Sectors)
{
    public long EndLbaExclusive => StartLba + Sectors;
}

/// <summary>
/// Enhanced CD (Blue Book, "CD-Extra") layout written in Track-at-Once mode: session 1
/// holds the audio tracks, session 2 one Mode 1 data track that carries the picture.
/// Audio CD players read only the first session's table of contents and stop at its
/// lead-out, so the picture session is never played as audio.
/// </summary>
/// <remarks>
/// Addresses follow MMC TAO recording: the first track starts at LBA 0 behind its drive
/// written pre-gap; every later track follows two run-out blocks and a 150-block
/// pause; the first session's lead-out starts two run-out blocks after the last track.
/// Gaps chosen per track replace the run-out plus pause; such a session is written
/// Session-at-Once, which ends the same way, with two blocks of silence before the lead-out.
/// The next session's program area begins 11,400 blocks later (6,750 lead-out +
/// 4,500 lead-in + 150 pre-gap, see cdrtools README.multi and ECMA-394). The drive
/// reports the real next writable address once session 1 is closed; the picture must
/// be generated from that measured address, because one sector of error rotates it by
/// 16–37°. A prediction is used only for design previews.
/// </remarks>
public sealed record CdExtraLayout(
    CdDiscParameters Parameters,
    IReadOnlyList<CdExtraAudioTrackLayout> Tracks,
    long MusicEndLbaExclusive,
    long Session1LeadoutLba,
    long Session2StartLba,
    bool Session2StartMeasured,
    long DataEndLbaExclusive)
{
    public const int MinimumTrackSectors = 300;
    public const int MaximumAudioTracks = 98;
    public const int TrackPauseSectors = 150;
    public const int RunOutSectors = 2;

    /// <summary>Silence between two tracks when nothing else is chosen: what Track-at-Once
    /// recording leaves (two run-out blocks plus the 150-block pause). Any other length needs
    /// Session-at-Once, where the host writes each track's INDEX 00 pre-gap itself.</summary>
    public const int DefaultTrackGapSectors = RunOutSectors + TrackPauseSectors;

    /// <summary>Longest silence the window offers between two tracks: one minute.</summary>
    public const int MaximumTrackGapSectors = 60 * 75;
    public const int FirstLeadoutSectors = 6750;
    public const int NextLeadinSectors = 4500;
    public const int DataPregapSectors = 150;
    public const int SessionGapSectors = FirstLeadoutSectors + NextLeadinSectors + DataPregapSectors;
    public const int DataPostgapSectors = 150;

    /// <summary>The data track must hold the ISO volume and its post-gap.</summary>
    public const int MinimumDataTrackSectors = MinimumTrackSectors + DataPostgapSectors;

    /// <summary>No session 2 can start earlier: one four-second track, the first session's
    /// lead-out and the next session's lead-in come first, whatever mode wrote them.</summary>
    public const int MinimumSession2StartLba = MinimumTrackSectors + FirstLeadoutSectors + NextLeadinSectors;

    public long DataTrackSectors => DataEndLbaExclusive - Session2StartLba;

    /// <summary>Sectors recorded for the music, including track padding and pauses.</summary>
    public long MusicSectors => MusicEndLbaExclusive;

    public double MusicInnerRadiusMm => RadiusAtLba(0);
    public double MusicOuterRadiusMm => RadiusAtLba(MusicEndLbaExclusive);
    public double PictureInnerRadiusMm => RadiusAtLba(Session2StartLba);
    public double PictureOuterRadiusMm => RadiusAtLba(DataEndLbaExclusive);

    /// <summary>Area shares of the program area from LBA 0 to the end of the data track.
    /// Under constant linear velocity they equal the sector shares for a constant pitch.</summary>
    public double MusicAreaFraction => AreaFraction(0, MusicEndLbaExclusive);
    public double SessionGapAreaFraction => AreaFraction(MusicEndLbaExclusive, Session2StartLba);
    public double PictureAreaFraction => AreaFraction(Session2StartLba, DataEndLbaExclusive);

    public double RadiusAtLba(long lba)
        => Parameters.RadiusFromByte(checked(Math.Max(0, lba) * CdDiscParameters.BytesPerSector));

    /// <summary>Reads a measured session 2 start: the LBA itself ("34506" or, as the app
    /// prints it, "34,506"), or the whole "first,second" output of cdrecord -msinfo, whose
    /// second number is that start. A session 2 start is never below
    /// <see cref="MinimumSession2StartLba"/>, so it is never a single three-digit group and the
    /// two forms cannot be confused; a smaller result is a typing error and is refused.</summary>
    public static bool TryParseSession2Start(string? text, out long lba)
    {
        lba = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        string value = text.Trim();
        if (!System.Text.RegularExpressions.Regex.IsMatch(value, @"^\d{1,3}(,\d{3})+$"))
        {
            int comma = value.LastIndexOf(',');
            if (comma >= 0) value = value[(comma + 1)..].Trim();
        }
        return long.TryParse(value, System.Globalization.NumberStyles.AllowThousands,
                System.Globalization.CultureInfo.InvariantCulture, out lba)
            && lba >= MinimumSession2StartLba;
    }

    /// <summary>True when every gap is the Track-at-Once default (or none were chosen).</summary>
    public static bool IsDefaultGaps(IReadOnlyList<long>? trackGaps)
        => trackGaps is null || trackGaps.All(gap => gap == DefaultTrackGapSectors);

    /// <summary>Predicted address of session 2 for a list of recorded track lengths.</summary>
    /// <param name="trackGaps">Silence between consecutive tracks (one entry fewer than tracks);
    /// null uses <see cref="DefaultTrackGapSectors"/> everywhere.</param>
    public static long PredictSession2StartLba(IReadOnlyList<long> trackSectors, IReadOnlyList<long>? trackGaps = null)
    {
        ValidateTracks(trackSectors);
        ValidateGaps(trackSectors, trackGaps);
        long end = MusicEndFor(trackSectors, trackGaps);
        return checked(end + RunOutSectors + SessionGapSectors);
    }

    /// <param name="measuredSession2StartLba">The next writable address the drive reported after
    /// session 1 was closed; null predicts it from the TAO layout.</param>
    /// <param name="dataTrackSectorLimit">Free blocks the drive reported for the data track.</param>
    /// <param name="trackGaps">Silence between consecutive tracks (one entry fewer than tracks,
    /// 0..<see cref="MaximumTrackGapSectors"/>); null uses <see cref="DefaultTrackGapSectors"/>.</param>
    public static CdExtraLayout Plan(CdDiscParameters parameters, IReadOnlyList<long> trackSectors,
        long? measuredSession2StartLba = null, long? dataTrackSectorLimit = null, IReadOnlyList<long>? trackGaps = null)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        parameters.Validate();
        ValidateTracks(trackSectors);
        ValidateGaps(trackSectors, trackGaps);
        List<CdExtraAudioTrackLayout> tracks = new(trackSectors.Count);
        long start = 0;
        for (int index = 0; index < trackSectors.Count; index++)
        {
            if (index > 0) start = checked(start + GapBefore(trackGaps, index));
            tracks.Add(new CdExtraAudioTrackLayout(index + 1, start, trackSectors[index]));
            start = checked(start + trackSectors[index]);
        }

        long musicEnd = tracks[^1].EndLbaExclusive;
        long leadout = checked(musicEnd + RunOutSectors);
        long predicted = checked(leadout + SessionGapSectors);
        long session2 = measuredSession2StartLba ?? predicted;
        if (session2 <= leadout)
            throw new ArgumentOutOfRangeException(nameof(measuredSession2StartLba),
                $"Session 2 cannot start at LBA {session2}, inside the first session ending at {leadout}.");
        // Whatever mode wrote session 1 (TAO, SAO), its program area holds every track before
        // the lead-out and the next lead-in; an earlier measured start is a typing error.
        long earliest = checked(trackSectors.Sum() + FirstLeadoutSectors + NextLeadinSectors);
        if (session2 < earliest)
            throw new ArgumentOutOfRangeException(nameof(measuredSession2StartLba),
                $"Session 2 cannot start at LBA {session2}: the music session needs at least LBA {earliest}.");

        long dataEnd = Math.Min(parameters.OutputSectors, parameters.Sectors - RunOutSectors);
        if (dataTrackSectorLimit is { } limit)
        {
            if (limit < 0) throw new ArgumentOutOfRangeException(nameof(dataTrackSectorLimit));
            dataEnd = Math.Min(dataEnd, checked(session2 + limit));
        }

        long available = dataEnd - session2;
        if (available < MinimumDataTrackSectors)
        {
            throw new CdExtraCapacityException(
                $"The music needs {musicEnd} sectors and session 2 starts at LBA {session2}, leaving "
                + $"{Math.Max(0, available)} sectors for the picture track; at least {MinimumDataTrackSectors} are required.");
        }

        return new CdExtraLayout(parameters, tracks.AsReadOnly(), musicEnd, leadout, session2,
            measuredSession2StartLba.HasValue, dataEnd);
    }

    private static long MusicEndFor(IReadOnlyList<long> trackSectors, IReadOnlyList<long>? trackGaps)
    {
        long end = 0;
        for (int index = 0; index < trackSectors.Count; index++)
            end = checked(end + trackSectors[index] + (index == 0 ? 0 : GapBefore(trackGaps, index)));
        return end;
    }

    /// <summary>Silence in front of track <paramref name="index"/> (0-based, at least 1).</summary>
    public static long GapBefore(IReadOnlyList<long>? trackGaps, int index)
        => trackGaps is null ? DefaultTrackGapSectors : trackGaps[index - 1];

    /// <summary>The gaps between tracks that start at <paramref name="trackStarts"/>, as a
    /// recorder actually wrote them.</summary>
    public static long[] GapsFromStarts(IReadOnlyList<long> trackStarts, IReadOnlyList<long> trackSectors)
    {
        ArgumentNullException.ThrowIfNull(trackStarts);
        ArgumentNullException.ThrowIfNull(trackSectors);
        if (trackStarts.Count != trackSectors.Count)
            throw new ArgumentException("Every track needs a start address.", nameof(trackStarts));
        long[] gaps = new long[Math.Max(0, trackStarts.Count - 1)];
        for (int index = 1; index < trackStarts.Count; index++)
            gaps[index - 1] = trackStarts[index] - trackStarts[index - 1] - trackSectors[index - 1];
        return gaps;
    }

    private static void ValidateGaps(IReadOnlyList<long> trackSectors, IReadOnlyList<long>? trackGaps)
    {
        if (trackGaps is null) return;
        if (trackGaps.Count != trackSectors.Count - 1)
            throw new ArgumentOutOfRangeException(nameof(trackGaps),
                $"{trackSectors.Count} tracks need {trackSectors.Count - 1} gaps, not {trackGaps.Count}.");
        foreach (long gap in trackGaps)
        {
            if (gap is < 0 or > MaximumTrackGapSectors)
                throw new ArgumentOutOfRangeException(nameof(trackGaps),
                    $"A gap between tracks must be 0..{MaximumTrackGapSectors} sectors.");
        }
    }

    private static void ValidateTracks(IReadOnlyList<long> trackSectors)
    {
        ArgumentNullException.ThrowIfNull(trackSectors);
        if (trackSectors.Count is 0 or > MaximumAudioTracks)
            throw new ArgumentOutOfRangeException(nameof(trackSectors),
                $"A CD-Extra disc needs 1..{MaximumAudioTracks} audio tracks.");
        foreach (long sectors in trackSectors)
        {
            if (sectors < MinimumTrackSectors)
                throw new ArgumentOutOfRangeException(nameof(trackSectors),
                    $"Each audio track needs at least {MinimumTrackSectors} sectors (4 s).");
        }
    }

    private double AreaFraction(long startLba, long endLbaExclusive)
    {
        double inner = RadiusAtLba(0);
        double outer = RadiusAtLba(DataEndLbaExclusive);
        double total = outer * outer - inner * inner;
        if (total <= 0) return 0;
        double a = RadiusAtLba(startLba);
        double b = RadiusAtLba(endLbaExclusive);
        return Math.Clamp((b * b - a * a) / total, 0, 1);
    }
}
