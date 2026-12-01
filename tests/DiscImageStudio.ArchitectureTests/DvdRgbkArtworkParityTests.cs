using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using DiscImageStudio.Core;
using DiscImageStudio.Dvd;

internal static class DvdRgbkArtworkParityTests
{
    private const string CompositeSha256 = "0357726e8c5734cbb9fae0eeed416326d7e317b36b672b5a1c6875cc7360ece4";
    private const string BurnedPayloadSha256 = "ad152e81def9dc00a9b7424872be13aaa15d0c0bcda1f4071fc195a64a89251a";
    private const int SectorBytes = 2048;
    private const int BlockSectors = 16;
    private const int BlockBytes = SectorBytes * BlockSectors;

    internal static void Run(string compositePath, string measurementPath)
    {
        ProjectStoreTests.TestDvdRgbkRoundtrip();
        using (FileStream composite = File.OpenRead(compositePath))
        {
            if (Convert.ToHexStringLower(SHA256.HashData(composite)) != CompositeSha256)
                throw new InvalidDataException("Expected the original composite PNG from the 43284 RGBK burn.");
        }

        DvdDiscPresetDefinition preset = DiscPresetJsonStore.LoadBuiltIn().DvdPresets.Single(preset =>
            preset.Id == "verbatim-dvd-rw-43284-43285");
        DvdStreamingOptions options = new(preset.TotalSectors, preset.InnerRadiusMm, preset.OuterRadiusMm,
            ChannelBitLengthNm: preset.ChannelBitLengthNm, PitchLinear: preset.PitchLinear,
            PitchQuadratic: preset.PitchQuadratic, PitchCubic: preset.PitchCubic,
            UsableSectors: preset.UsableSectors, SourceImageOuterRadiusMm: preset.OuterRadiusMm);

        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(measurementPath));
        JsonElement measurement = document.RootElement;
        if (measurement.GetProperty("schema").GetString() != "dvd-43284-rgbk-measurement-v1"
            || measurement.GetProperty("purpose").GetString() != "artwork"
            || measurement.GetProperty("bytes").GetInt64() != options.ContentLength
            || measurement.GetProperty("payloadSha256").GetString() != BurnedPayloadSha256)
        {
            throw new InvalidDataException("Expected the reference report for the complete burned 43284 artwork.");
        }

        BlockSample[] samples = measurement.GetProperty("samples").EnumerateArray()
            .Select(sample => new BlockSample(sample.GetProperty("lba").GetUInt32(),
                Convert.FromHexString(sample.GetProperty("sha256").GetString()!)))
            .OrderBy(sample => sample.Lba).ToArray();
        if (samples.Length != 22 || samples[0].Lba != 0 || samples[^1].Lba + BlockSectors != options.TotalSectors
            || samples.Select(sample => sample.Lba).Distinct().Count() != samples.Length
            || samples.Any(sample => sample.Lba % BlockSectors != 0 || sample.Digest.Length != 32))
        {
            throw new InvalidDataException("Expected the 22 ECC blocks sampled from the burned disc.");
        }

        using var output = new ArtworkHashStream(samples);
        DvdStreamingSummary summary = DvdRgbkStreamingGenerator.Generate(compositePath, output, options);
        if (summary.Sectors != options.TotalSectors || summary.BytesWritten != options.ContentLength
            || output.Length != options.ContentLength || output.MatchedSamples != samples.Length
            || output.Finish() != BurnedPayloadSha256)
        {
            throw new InvalidDataException("Production RGBK output differs from the 43284 burn payload.");
        }

        Console.WriteLine($"dvd-rgbk-artwork: passed ({summary.Sectors:N0} sectors and {samples.Length} burned ECC samples)");
    }

    private sealed record BlockSample(uint Lba, byte[] Digest)
    {
        public long Offset => (long)Lba * SectorBytes;
    }

    private sealed class ArtworkHashStream(BlockSample[] samples) : Stream
    {
        private readonly IncrementalHash _payloadHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private readonly IncrementalHash _sampleHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private long _written;

        public int MatchedSamples { get; private set; }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => _written;
        public override long Position { get => _written; set => throw new NotSupportedException(); }

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            long end = _written + buffer.Length;
            _payloadHash.AppendData(buffer);
            while (MatchedSamples < samples.Length && samples[MatchedSamples].Offset < end)
            {
                BlockSample sample = samples[MatchedSamples];
                long sampleEnd = sample.Offset + BlockBytes;
                int startOffset = (int)Math.Max(0, sample.Offset - _written);
                int endOffset = (int)Math.Min(buffer.Length, sampleEnd - _written);
                _sampleHash.AppendData(buffer[startOffset..endOffset]);
                if (sampleEnd > end) break;
                if (!_sampleHash.GetHashAndReset().AsSpan().SequenceEqual(sample.Digest))
                    throw new InvalidDataException($"Mismatched DVD RGBK payload at LBA {sample.Lba}.");
                MatchedSamples++;
            }
            _written = end;
        }

        public string Finish() => Convert.ToHexStringLower(_payloadHash.GetHashAndReset());
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _payloadHash.Dispose();
                _sampleHash.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
