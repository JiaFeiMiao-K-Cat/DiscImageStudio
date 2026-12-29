using DiscImageStudio.Burning;

internal static class BluRayRewritableBurnTests
{
    private const uint FullCapacity = BluRayDataZone.StandardSectors;
    private static readonly BluRayRewritableMedia Unformatted = new(false, true, false, FullCapacity, 0, BluRayDataZone.Standard);
    private static readonly BluRayRewritableMedia WithSpareArea = new(true, true, false, FullCapacity - 32, 1, BluRayDataZone.Standard);
    private static readonly BluRayRewritableMedia WithoutSpareArea = new(true, false, false, FullCapacity, 0, BluRayDataZone.Standard);

    internal static void Run()
    {
        Require(WindowsImapiBurner.IsWritableMedia(OpticalBurnMediaKind.BluRayData, 0x13, [0x43])
            && !WindowsImapiBurner.IsWritableMedia(OpticalBurnMediaKind.BluRayData, 0x13, [0x41])
            && !WindowsImapiBurner.IsWritableBluRayMedia(0x13, [0x43]),
            "BD-RE has a separate route from the BD-R sequential writer");
        CheckMiniBluRay();
        CheckPreparation(Unformatted, BluRayRewritablePreparation.Format, "media", "confirm", "report", "format");
        CheckPreparation(WithSpareArea, BluRayRewritablePreparation.Reformat, "media", "confirm", "report", "format");
        CheckPreparation(WithoutSpareArea, BluRayRewritablePreparation.Overwrite, "media", "layout", "confirm");

        FakeSession session = new(Unformatted);
        OpticalBurnRequest request = Request(BluRayRewritablePreparation.Format, _ => false);
        Throws<OperationCanceledException>(() => BluRayRewritableBurn.Prepare(session, request, default, _ => { }));
        Require(session.Operations.SequenceEqual(["media"]), "declining cannot format a disc");

        session = new(WithSpareArea);
        request = Request(BluRayRewritablePreparation.Overwrite, _ => throw new InvalidOperationException("stale confirmation"));
        Throws<InvalidOperationException>(() => BluRayRewritableBurn.Prepare(session, request, default, _ => { }));
        Require(session.Operations.SequenceEqual(["media"]), "changed preparation stops before confirmation and formatting");

        session = new(Unformatted with { CanFormatWithoutSpareArea = false });
        request = Request(BluRayRewritablePreparation.Format, _ => true);
        Throws<NotSupportedException>(() => BluRayRewritableBurn.Prepare(session, request, default, _ => { }));
        Require(session.Operations.SequenceEqual(["media"]), "no-spare support is mandatory for formatting");

        session = new(WithoutSpareArea with { IsWriteProtected = true });
        request = Request(BluRayRewritablePreparation.Overwrite, _ => true);
        Throws<InvalidOperationException>(() => BluRayRewritableBurn.Prepare(session, request, default, _ => { }));
        Require(session.Operations.SequenceEqual(["media"]), "write protection stops before changes");

        session = new(Unformatted);
        request = Request(BluRayRewritablePreparation.Format, _ => true) with { ContentLength = 2048 };
        Throws<InvalidOperationException>(() => BluRayRewritableBurn.Prepare(session, request, default, _ => { }));
        Require(session.Operations.SequenceEqual(["media"]), "invalid length cannot cause formatting");

        using CancellationTokenSource cancellation = new();
        session = new(Unformatted);
        request = Request(BluRayRewritablePreparation.Format, _ =>
        {
            cancellation.Cancel();
            return true;
        });
        Throws<OperationCanceledException>(() => BluRayRewritableBurn.Prepare(session, request, cancellation.Token, _ => { }));
        Require(session.Operations.SequenceEqual(["media"]), "cancellation after consent prevents formatting");
        Console.WriteLine("blu-ray-rewritable-burn: passed (separate profile, distinct consent, verified mapping and no fallback)");
    }

    private static void CheckMiniBluRay()
    {
        byte[] data = MiniBluRayFixture.RecordableStructure();
        data[8] = 1;
        data[14] = (byte)'W';
        data[15] = 0x42;
        data[16] = 0x14;
        BluRayDataZone zone = BluRayDataZone.ParseDiscInformation(data.AsSpan(4), rewritable: true)
            ?? throw new InvalidOperationException("Invalid 80 mm BD-RE fixture.");
        BluRayRewritableMedia disc = Unformatted with { CurrentSectors = zone.Sectors, DataZone = zone };
        CheckPreparation(disc, BluRayRewritablePreparation.Format, "media", "confirm", "report", "format");
        CheckPreparation(disc with { IsFormatted = true, SpareClusters = 1, CurrentSectors = zone.Sectors - 32 },
            BluRayRewritablePreparation.Reformat, "media", "confirm", "report", "format");
        CheckPreparation(disc with { IsFormatted = true, CanFormatWithoutSpareArea = false },
            BluRayRewritablePreparation.Overwrite, "media", "layout", "confirm");
        FakeSession session = new(disc);
        OpticalBurnRequest request = Request(BluRayRewritablePreparation.Format, _ =>
            throw new Exception("Wrong diameter or oversized content cannot request consent."));
        Throws<InvalidOperationException>(() => BluRayRewritableBurn.Prepare(session, request, default, _ => { }));
        Throws<InvalidOperationException>(() => BluRayRewritableBurn.Prepare(session,
            request with { BluRayPhysicalRadiusMm = 40, ContentLength = (zone.Sectors + 32L) * 2048 }, default, _ => { }));
        Throws<InvalidOperationException>(() => BluRayRewritableBurn.Prepare(session,
            request with { BluRayPhysicalRadiusMm = 40, ExpectedMediaTotalSectors = zone.Sectors + 32 }, default, _ => { }));
        Require(session.Operations.SequenceEqual(["media", "media", "media"]), "unsafe 80 mm format stopped before consent");
    }

    private static void CheckPreparation(BluRayRewritableMedia media, BluRayRewritablePreparation preparation,
        params string[] expected)
    {
        FakeSession session = new(media);
        OpticalBurnRequest request = Request(preparation, operation =>
        {
            Require(operation == preparation, "consent indicates the actual operation");
            session.Operations.Add("confirm");
            return true;
        }) with { BluRayPhysicalRadiusMm = media.DataZone.RadiusMm, ExpectedMediaTotalSectors = media.DataZone.Sectors };
        BluRayRewritableLayout layout = BluRayRewritableBurn.Prepare(
            session, request, default, _ => session.Operations.Add("report"));
        Require(layout == session.Layout && session.Operations.SequenceEqual(expected),
            "the preparation result is the layout reported by the device");
    }

    private static OpticalBurnRequest Request(BluRayRewritablePreparation preparation, Func<BluRayRewritablePreparation, bool> confirm)
        => new("device", OpticalBurnMediaKind.BluRayData, 32 * 2048, (_, _) => { })
        {
            BluRayRewritablePreparation = preparation,
            ConfirmBluRayRewritable = confirm,
            ProduceMappedBluRayContent = (_, _, _, _) => { },
        };

    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class FakeSession(BluRayRewritableMedia media) : IBluRayRewritablePreparationSession
    {
        public List<string> Operations { get; } = [];
        public BluRayRewritableLayout Layout { get; } = new(0x100000, media.DataZone.Sectors);

        public BluRayRewritableMedia ReadRewritableMedia()
        {
            Operations.Add("media");
            return media;
        }

        public BluRayRewritableLayout ReadRewritableLayout()
        {
            Operations.Add("layout");
            return Layout;
        }

        public BluRayRewritableLayout FormatRewritableWithoutSpareArea(BluRayDataZone expectedZone, CancellationToken cancellationToken)
        {
            Require(expectedZone == media.DataZone, "format request retains the verified physical extent");
            Operations.Add("format");
            return Layout;
        }
    }
}
