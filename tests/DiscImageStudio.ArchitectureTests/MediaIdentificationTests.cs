using System.Buffers.Binary;
using System.Dynamic;
using DiscImageStudio.Burning;

internal static class MediaIdentificationTests
{
    internal static void Run()
    {
        CheckCdIdentification();
        CheckCdCapacityAndEraseConsent();
        CheckBluRayCurrentProfile();
        CheckDvdProfileFallback();
        Console.WriteLine("media-identification: generic CD types, capacity/erase consent, authoritative BD profile and DVD fallback passed (no hardware)");
    }

    private static void CheckCdIdentification()
    {
        foreach (OpticalBurnMediaKind kind in new[] { OpticalBurnMediaKind.CdAudio, OpticalBurnMediaKind.CdData })
        {
            foreach ((int physical, int profile, int expected) in new[]
            {
                (0x1, 0x9, 0x2), (0x1, 0xA, 0x3), (0x2, 0x9, 0x2), (0x3, 0xA, 0x3),
            })
            {
                Require(Validate(kind, physical, [profile]) == expected,
                    $"{kind} resolves physical 0x{physical:X2} and profile 0x{profile:X4}");
                Require(WindowsImapiBurner.IsWritableMedia(kind, physical, [profile]),
                    "the writable-media check accepts the same CD reports as preflight");
            }

            Require(Validate(kind, 0x1, [0x8, 0x9]) == 0x2,
                "a CD-ROM compatibility profile does not hide the CD-R profile");
            foreach ((int physical, int[] profiles) in new (int, int[])[]
            {
                (0x1, [0x8]), (0x1, []), (0x1, [0x9, 0xA]),
                (0x2, [0xA]), (0x3, [0x9]), (0x0, [0x9]),
                (0x9, [0x11]), (0x12, [0x41]),
            })
            {
                Throws<InvalidOperationException>(() => Validate(kind, physical, profiles));
                Require(!WindowsImapiBurner.IsWritableMedia(kind, physical, profiles),
                    "read-only, ambiguous, conflicting and cross-family reports remain incompatible");
            }
        }

        Throws<InvalidOperationException>(() => Validate(OpticalBurnMediaKind.DvdData, 0x1, [0x9]));
        Throws<InvalidOperationException>(() => Validate(OpticalBurnMediaKind.DvdData, 0x4, [0x11]));
    }

    private static void CheckCdCapacityAndEraseConsent()
    {
        const long totalSectors = 359_845;
        foreach (OpticalBurnMediaKind kind in new[] { OpticalBurnMediaKind.CdAudio, OpticalBurnMediaKind.CdData })
        {
            int cdR = Validate(kind, 0x1, [0x9]);
            OpticalMediaCapacity recorded = WindowsImapiBurner.ReadCdMediaCapacity(
                totalSectors, physicallyBlank: false, cdR);
            Require(recorded.WritableSectors == 0 && !recorded.RequiresErase,
                "normalizing a used CD-R cannot make it reusable");

            object recorder = CreateRecorder([0xA]);
            object format = CreateFormat(0x1, physicallyBlank: false);
            int cdRw = WindowsImapiBurner.ValidateRequestedMedia(kind, recorder, format);
            OpticalMediaCapacity rewritable = WindowsImapiBurner.ReadCdMediaCapacity(
                totalSectors, physicallyBlank: false, cdRw);
            Require(rewritable.WritableSectors == totalSectors - 2 && rewritable.RequiresErase,
                "a generic CD-RW retains the capacity and erase requirement of a typed CD-RW");

            OpticalBurnRequest request = new("simulated-cd", kind,
                OpticalBurnMedia.GetSectorBytes(kind), (_, _) => { });
            Throws<InvalidOperationException>(() => WindowsImapiBurner.ValidateWriterSupportBeforeBurn(
                request, cdRw, recorder, format));
            Require(WindowsImapiBurner.ValidateWriterSupportBeforeBurn(
                request with { ConfirmCdRwErase = () => true }, cdRw, recorder, format),
                "the normalized CD-RW enters preparation only with erase consent");

            OpticalMediaCapacity blank = WindowsImapiBurner.ReadCdMediaCapacity(
                totalSectors, physicallyBlank: true, cdRw);
            Require(blank.WritableSectors == totalSectors - 2 && !blank.RequiresErase,
                "normalizing a blank CD-RW does not request an erase");
        }
    }

    private static void CheckBluRayCurrentProfile()
    {
        // No CurrentProfiles member: querying IMAPI again would fail on this recorder.
        object recorder = new ExpandoObject();
        ProfileTransport sequential = new(0x41);
        Require(WindowsImapiBurner.ValidateRequestedMedia(OpticalBurnMediaKind.BluRayData,
            recorder, CreateFormat(0x12), sequential) == 0x12 && sequential.Reads == 1,
            "a sequential BD-R does not depend on a second IMAPI profile query");
        Throws<InvalidOperationException>(() => WindowsImapiBurner.ValidateRequestedMedia(
            OpticalBurnMediaKind.BluRayData, recorder, CreateFormat(0x12), new ProfileTransport(0x42)));
        Throws<InvalidOperationException>(() => WindowsImapiBurner.ValidateRequestedMedia(
            OpticalBurnMediaKind.BluRayData, recorder, CreateFormat(0x13), new ProfileTransport(0x41)));

        foreach (int[] reportedProfiles in new int[][] { [], [0x40], [0x42] })
        {
            ProfileTransport transport = new(0x41);
            Require(Validate(OpticalBurnMediaKind.BluRayData, 0x12, reportedProfiles, transport) == 0x12,
                "the direct sequential BD-R profile resolves an omitted or stale IMAPI list");
            Require(transport.Reads == 1, "BD identification performs one read-only profile query");
        }

        foreach (int currentProfile in new[] { 0x40, 0x42 })
        {
            Throws<InvalidOperationException>(() => Validate(OpticalBurnMediaKind.BluRayData,
                0x12, [0x41], new ProfileTransport(currentProfile)));
        }
        Throws<InvalidOperationException>(() => Validate(OpticalBurnMediaKind.BluRayData,
            0x11, [0x41], new ProfileTransport(0x41)));
        Require(Validate(OpticalBurnMediaKind.BluRayData, 0x0, [], new ProfileTransport(0x43)) == 0x13,
            "an unformatted BD-RE retains the direct-profile route");
    }

    private static void CheckDvdProfileFallback()
    {
        foreach ((int physical, int profile) in new[] { (0x7, 0x1A), (0xA, 0x13), (0xA, 0x14) })
        {
            ProfileTransport transport = new(profile);
            Require(Validate(OpticalBurnMediaKind.DvdData, physical, [], transport) == physical
                && transport.Reads == 1, "DVD rewritable media retains its direct-profile fallback");
        }
        Throws<InvalidOperationException>(() => Validate(OpticalBurnMediaKind.DvdData,
            0x7, [], new ProfileTransport(0x13)));
        Require(Validate(OpticalBurnMediaKind.DvdData, 0x9, [0x11]) == 0x9,
            "matched write-once DVD identification continues without a fallback query");
    }

    private static int Validate(OpticalBurnMediaKind kind, int physical, int[] profiles,
        IMmcCommandTransport? transport = null)
        => WindowsImapiBurner.ValidateRequestedMedia(kind, CreateRecorder(profiles), CreateFormat(physical), transport);

    private static object CreateRecorder(int[] profiles)
    {
        dynamic recorder = new ExpandoObject();
        recorder.CurrentProfiles = profiles;
        return recorder;
    }

    private static object CreateFormat(int physical, bool physicallyBlank = true)
    {
        dynamic format = new ExpandoObject();
        format.CurrentPhysicalMediaType = physical;
        format.MediaPhysicallyBlank = physicallyBlank;
        format.IsRecorderSupported = new Func<object, bool>(_ => true);
        format.IsCurrentMediaSupported = new Func<object, bool>(_ => true);
        return format;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("Media identification check failed: " + message);
    }

    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException("Expected " + typeof(T).Name);
    }

    private sealed class ProfileTransport(int profile) : IMmcCommandTransport
    {
        internal int Reads { get; private set; }

        public MmcCommandResult Execute(byte[] cdb, int allocationLength, uint timeoutSeconds)
        {
            Require(cdb[0] == 0x46 && allocationLength == 8,
                "identification uses only GET CONFIGURATION");
            Reads++;
            byte[] data = new byte[8];
            BinaryPrimitives.WriteUInt32BigEndian(data, 4);
            BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(6), checked((ushort)profile));
            return new(0, [], data);
        }
    }
}
