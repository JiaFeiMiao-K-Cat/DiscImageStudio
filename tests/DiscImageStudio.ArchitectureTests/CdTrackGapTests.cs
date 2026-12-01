using System.IO;
using System.Text.Json;
using DiscImageStudio.Burning;
using DiscImageStudio.Cd;
using DiscImageStudio.Core;
using DiscImageStudio.Services;
using DiscImageStudio.ViewModels;

/// <summary>
/// Gaps between CD-Extra tracks chosen per track in the CD Extra window: the layout moves the
/// tracks and session 2 accordingly; the default two seconds keeps the Track-at-Once burn;
/// any other gap is written Session-at-Once (with or without CD-TEXT), a zero gap without an
/// INDEX 00; a recorder without SAO asks before falling back to the default gaps, and declining
/// writes nothing; the package keeps the gaps and old packages load with the default.
/// </summary>
internal static class CdTrackGapTests
{
    internal static void Run()
    {
        TestLayout();
        TestCueSheet();
        TestBurnWithGaps();
        TestFallback();
        TestPackage();
        TestTyping();
        Console.WriteLine("cd-track-gaps: all checks passed");
    }

    private static readonly CdDiscParameters Disc = new(24.5, 56.8, 359_849);

    private static void TestLayout()
    {
        CdExtraLayout standard = CdExtraLayout.Plan(Disc, [300, 400, 500]);
        CdExtraLayout explicitDefault = CdExtraLayout.Plan(Disc, [300, 400, 500], trackGaps: [152, 152]);
        Require(standard.Tracks.Select(t => t.StartLba).SequenceEqual(new long[] { 0, 452, 1004 })
                && explicitDefault.Session2StartLba == standard.Session2StartLba,
            "no gaps given and two-second gaps are the same Track-at-Once layout");

        CdExtraLayout custom = CdExtraLayout.Plan(Disc, [300, 400, 500], trackGaps: [0, 750]);
        Require(custom.Tracks.Select(t => t.StartLba).SequenceEqual(new long[] { 0, 300, 1450 })
                && custom.MusicEndLbaExclusive == 1950 && custom.Session2StartLba == 1950 + 2 + CdExtraLayout.SessionGapSectors,
            "a zero gap joins the tracks, a ten-second gap pushes the later tracks and session 2 outwards");
        Require(CdExtraLayout.PredictSession2StartLba([300, 400, 500], [0, 750]) == custom.Session2StartLba,
            "the prediction uses the same gaps");
        Require(CdExtraLayout.GapsFromStarts([0, 300, 1450], [300, 400, 500]).SequenceEqual(new long[] { 0, 750 }),
            "the gaps a recorder wrote are read back from the track starts");
        Require(CdExtraLayout.IsDefaultGaps(null) && CdExtraLayout.IsDefaultGaps([152, 152]) && !CdExtraLayout.IsDefaultGaps([152, 0]),
            "only all-default gaps count as default");

        Throws<ArgumentOutOfRangeException>(() => CdExtraLayout.Plan(Disc, [300, 400], trackGaps: [0, 0]), "one gap per later track");
        Throws<ArgumentOutOfRangeException>(() => CdExtraLayout.Plan(Disc, [300, 400], trackGaps: [-1]), "no negative gap");
        Throws<ArgumentOutOfRangeException>(() => CdExtraLayout.Plan(Disc, [300, 400], trackGaps: [CdExtraLayout.MaximumTrackGapSectors + 1]),
            "no gap longer than a minute");
    }

    private static void TestCueSheet()
    {
        CdSaoLayout layout = new([300, 400, 500], HasCdText: false) { TrackGaps = [0, 750] };
        byte[] expected =
        [
            0x01, 0x00, 0x00, 0x01, 0, 0, 0, 0, // lead-in made by the recorder, no CD-TEXT
            .. CdTextTests.Entry(1, 0, -150), .. CdTextTests.Entry(1, 1, 0),
            .. CdTextTests.Entry(2, 1, 300), // played straight after track 1: no INDEX 00
            .. CdTextTests.Entry(3, 0, 700), .. CdTextTests.Entry(3, 1, 1450), // ten seconds of pre-gap
            .. CdTextTests.Entry(0xaa, 1, 1952, 0x01),
        ];
        Require(layout.BuildCueSheet().SequenceEqual(expected) && layout.TrackStarts.SequenceEqual(new long[] { 0, 300, 1450 }),
            "cue sheet: INDEX 00 only where there is a gap, lead-out after the closing silence");
        CdSaoLayout standard = new([300, 400], HasCdText: true);
        CdSaoLayout same = new([300, 400], HasCdText: true) { TrackGaps = [152] };
        Require(standard.BuildCueSheet().SequenceEqual(same.BuildCueSheet()), "explicit two-second gaps change nothing");
    }

    private static CdExtraBurnRequest Request(IReadOnlyList<long>? gaps, bool cdText = false,
        Func<string, bool>? withoutText = null, Func<string, bool>? defaultGaps = null)
        => new CdExtraBurnRequest("fake",
            [
                new CdExtraAudioTrack(300, CdTextTests.Producer(CdTextTests.Pcm(300, 1))),
                new CdExtraAudioTrack(400, CdTextTests.Producer(CdTextTests.Pcm(400, 2))),
                new CdExtraAudioTrack(500, CdTextTests.Producer(CdTextTests.Pcm(500, 3))),
            ],
            _ => new CdExtraDataContent(1_000, CdTextTests.Producer(new byte[1_000 * 2048])),
            CdExtraLayout.PredictSession2StartLba([300, 400, 500], gaps), 1_000, new OpticalWriteSpeed(1200, false))
        {
            RecoveryRoot = Path.Combine(Path.GetTempPath(), "dis-gap-recovery"),
            CdText = cdText ? new CdTextLeadIn(CdTextPacks.Encode(new CdTextAlbum("A", "B",
                [new("one", "x"), new("two", "x"), new("three", "x")])).Packs) : null,
            ConfirmWithoutCdText = withoutText,
            TrackGapSectors = gaps,
            ConfirmDefaultTrackGaps = defaultGaps,
        };

    private static void TestBurnWithGaps()
    {
        CdTextTests.SaoRecorder recorder = new() { ExpectCdText = false };
        CdExtraBurnResult result = WindowsImapiBurner.BurnCdExtra(recorder, Request([0, 750]),
            new CdExtraProgressTracker(null, 1, 1), CancellationToken.None);
        string[] expected =
        [
            "acquire", "media", "speed", "sao?", "begin-sao:7:False:False",
            "silence:-150:150", "audio:0:300", "audio:300:400", "silence:700:750", "audio:1450:500", "silence:1950:2",
            "complete-sao:False", "nwa", "data:1000:12258:False", "close:True", "release",
        ];
        Require(recorder.Steps.SequenceEqual(expected),
            "gaps without CD-TEXT: SAO without a host lead-in, silence only where chosen: " + string.Join(",", recorder.Steps));
        Require(result.AudioTrackStarts.SequenceEqual(new long[] { 0, 300, 1450 }) && result.CdText is null,
            "the result reports the chosen track starts and no CD-TEXT");

        CdTextTests.SaoRecorder withText = new();
        CdExtraBurnResult texted = WindowsImapiBurner.BurnCdExtra(withText, Request([0, 750], cdText: true),
            new CdExtraProgressTracker(null, 1, 1), CancellationToken.None);
        Require(withText.Steps.Contains("lead-in?") && withText.Steps.Any(s => s.StartsWith("lead-in:", StringComparison.Ordinal))
                && withText.Steps.Contains("silence:700:750") && !withText.Steps.Contains("silence:300:152")
                && texted.CdText is { Written: true },
            "gaps and CD-TEXT go into the same SAO session");

        CdTextTests.SaoRecorder plain = new();
        WindowsImapiBurner.BurnCdExtra(plain, Request([152, 152]), new CdExtraProgressTracker(null, 1, 1), CancellationToken.None);
        Require(!plain.Steps.Contains("sao?") && plain.Steps.Count(s => s.StartsWith("tao-audio", StringComparison.Ordinal)) == 3,
            "two-second gaps without CD-TEXT keep the unchanged Track-at-Once burn");
    }

    private static void TestFallback()
    {
        string? asked = null;
        CdTextTests.SaoRecorder tao = new() { Capability = CdSaoCapability.None };
        CdExtraBurnResult result = WindowsImapiBurner.BurnCdExtra(tao, Request([0, 750], defaultGaps: reason => { asked = reason; return true; }),
            new CdExtraProgressTracker(null, 1, 1), CancellationToken.None);
        Require(asked is not null && asked.Contains("2 秒", StringComparison.Ordinal)
                && tao.Steps.IndexOf("sao?") < tao.Steps.IndexOf("tao-audio:300")
                && result.AudioTrackStarts.SequenceEqual(new long[] { 0, 452, 1004 }),
            "without SAO the user is asked, then the tracks are written Track-at-Once with the default gaps");

        CdTextTests.SaoRecorder declined = new() { Capability = CdSaoCapability.None };
        Throws<OperationCanceledException>(() => WindowsImapiBurner.BurnCdExtra(declined, Request([0, 750], defaultGaps: _ => false),
            new CdExtraProgressTracker(null, 1, 1), CancellationToken.None), "declining the default gaps cancels");
        Require(!declined.Steps.Any(s => s.Contains("audio", StringComparison.Ordinal)), "declining writes nothing");

        List<string> questions = [];
        CdTextTests.SaoRecorder both = new() { Capability = CdSaoCapability.None };
        WindowsImapiBurner.BurnCdExtra(both, Request([0, 750], cdText: true,
                withoutText: reason => { questions.Add("text"); return true; },
                defaultGaps: reason => { questions.Add("gaps"); return true; }),
            new CdExtraProgressTracker(null, 1, 1), CancellationToken.None);
        Require(questions.SequenceEqual(new[] { "text", "gaps" }) && both.Steps.Contains("tao-audio:500"),
            "with both CD-TEXT and gaps the user is asked about each before the TAO fallback");

        CdTextTests.SaoRecorder refuses = new() { RefuseCue = true, ExpectCdText = false };
        bool askedAgain = false;
        WindowsImapiBurner.BurnCdExtra(refuses, Request([0, 750], defaultGaps: _ => askedAgain = true),
            new CdExtraProgressTracker(null, 1, 1), CancellationToken.None);
        Require(askedAgain && refuses.Steps.Contains("tao-audio:300"), "a refused cue sheet asks the same question");
    }

    private static void TestPackage()
    {
        CdExtraPackage package = new(1, Disc, ToneProfile.Photo, "00",
        [
            new("track-01.wav", "01.flac", "AA", 300),
            new("track-02.wav", "02.flac", "BB", 400, 0),
            new("track-03.wav", "03.flac", "CC", 500, 750),
        ]);
        string json = JsonSerializer.Serialize(package, CdExtraPackage.Json);
        CdExtraPackage back = JsonSerializer.Deserialize<CdExtraPackage>(json, CdExtraPackage.Json)!;
        Require(back.TrackGaps!.SequenceEqual(new long[] { 0, 750 })
                && back.EstimatedStart == CdExtraLayout.PredictSession2StartLba([300, 400, 500], [0, 750]),
            "the package keeps each track's gap and plans with it");
        CdExtraPackage old = package with
        {
            Tracks = package.Tracks.Select(track => track with { GapBefore = null }).ToArray(),
        };
        string oldJson = JsonSerializer.Serialize(old, CdExtraPackage.Json);
        Require(!oldJson.Contains("GapBefore", StringComparison.Ordinal) && old.TrackGaps is null
                && old.EstimatedStart == CdExtraLayout.PredictSession2StartLba([300, 400, 500]),
            "a package without gaps keeps the earlier manifest shape and the default layout");
        CdExtraPackage twoSeconds = package with
        {
            Tracks = package.Tracks.Select((track, index) => track with { GapBefore = index == 0 ? null : 152 }).ToArray(),
        };
        Require(twoSeconds.TrackGaps is null, "explicit two-second gaps burn like an old package");
    }

    private static void TestTyping()
    {
        (string Text, long? Sectors)[] cases =
        [
            ("0", 0), ("2", 152), ("2.0", 152), ("1.5", 113), ("0,5", 38), (" 10 ", 750), ("60", 4500),
            ("60.1", null), ("-1", null), ("", null), ("abc", null),
        ];
        foreach ((string text, long? sectors) in cases)
        {
            bool ok = CdExtraMusicRow.TryParseSeconds(text, out long parsed);
            Require(sectors is null ? !ok : ok && parsed == sectors, $"typing \"{text}\" gives {sectors?.ToString() ?? "an error"}");
        }
        Require(CdExtraMusicRow.FormatSeconds(152) == "2" && CdExtraMusicRow.FormatSeconds(0) == "0"
                && CdExtraMusicRow.FormatSeconds(113) == "1.51", "gaps are shown in seconds");

        List<CdExtraMusicRow> changed = [];
        CdExtraMusicRow row = new(@"C:\m\b.wav", 2, null, changed.Add);
        Require(row.HasGap && row.GapText == "2" && row.GapSectors == 152, "a new row starts at the default gap");
        row.GapText = "x";
        Require(row.GapInvalid && row.GapSectors == 152 && changed.Count == 1, "an invalid entry is flagged and keeps the last valid gap");
        row.GapText = "0";
        Require(!row.GapInvalid && row.GapSectors == 0, "a valid entry clears the flag");
        Require(!new CdExtraMusicRow(@"C:\m\a.wav", 1, null, _ => { }).HasGap, "the first track has no gap field");
    }

    private static void Throws<T>(Action action, string message) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException("cd-track-gaps: expected " + typeof(T).Name + ": " + message);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("cd-track-gaps: " + message);
    }
}
