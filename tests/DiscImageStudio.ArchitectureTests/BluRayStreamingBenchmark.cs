using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using DiscImageStudio.BluRay;
using DiscImageStudio.Burning;
using DiscImageStudio.Core;
using DiscImageStudio.ImageIO;
using DiscImageStudio.Services;

// Opt-in only. Consume a full disc in memory with the same queue used by the burner.
internal static class BluRayStreamingBenchmark
{
    private const int MiB = 1024 * 1024;
    private const int Cluster = BluRayDiscParameters.PayloadBytesPerCluster;

    internal static void Run(string mode, string? imagePath, bool monochrome)
    {
        bool direct = mode == "direct";
        double speed = direct ? 0 : double.Parse(mode, CultureInfo.InvariantCulture);
        if (!direct && !(speed is >= 0.1 and <= 100))
            throw new ArgumentOutOfRangeException(nameof(mode), "Specify direct or a BD speed in multiples of 1x.");

        var disc = BluRayDiscPreset.Find("bd-re-verbatim-43614").CreateParameters();
        BluRayStreamingOptions options = new(disc, 0, disc.OutputSectors);
        long length = options.ContentLength;
        Stopwatch clock = Stopwatch.StartNew();
        Func<Stream, CancellationToken, BluRayStreamingSummary> generate;
        if (monochrome)
        {
            var raster = imagePath is null ? BluRayImageLoader.ConsumeGray8(TestPattern(), ToneProfile.Photo, default)
                : BluRayCompositeLoader.Load(imagePath, ToneProfile.Photo, default);
            var mapping = new BluRayImagePayloadMapping(disc, raster, new BluRayRunLengthMapping());
            generate = (stream, token) => BluRayStreamingGenerator.GenerateToStream(stream, options, mapping, cancellationToken: token);
        }
        else
        {
            var artwork = imagePath is null ? ColorPattern(disc)
                : BluRayCompositeLoader.LoadDiffraction(imagePath, disc, disc.OutputOuterRadiusMm, default);
            generate = (stream, token) => BluRayDiffractionStreamingGenerator.GenerateToStream(stream, options, artwork, cancellationToken: token);
        }
        Console.WriteLine($"BD {(monochrome ? "monochrome" : "color")} {mode}, {length} bytes, image preparation {clock.Elapsed.TotalSeconds:F3}s excluded");

        void Produce(Stream stream, CancellationToken token)
        {
            var result = generate(stream, token);
            if (result.BytesWritten != length) throw new InvalidDataException("Incorrect generated length.");
        }

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        if (direct)
        {
            using var sink = new HashStream(hash);
            clock.Restart();
            Produce(sink, default);
            clock.Stop();
        }
        else
        {
            byte[] buffer = new byte[Cluster];
            clock.Restart();
            using var queue = new GeneratedContentComStream(length, Produce, null, default, OpticalBurnBufferOptions.BluRayDefault);
            queue.WaitUntilPrebuffered(default);
            Console.WriteLine($"Prebuffer {clock.Elapsed.TotalSeconds:F3}s, {queue.GetDiagnosticSnapshot().BufferedBytes / (double)MiB:F2} MiB");
            long minimum = long.MaxValue;
            clock.Restart();
            for (long offset = 0; offset < length; offset += Cluster)
            {
                // Fixed deadlines let the consumer catch up after a late wake-up.
                double remaining = offset / (4_500_000 * speed) - clock.Elapsed.TotalSeconds;
                if (remaining >= 0.001) Thread.Sleep((int)(remaining * 1000));
                queue.Read(buffer, Cluster, IntPtr.Zero);
                var status = queue.GetDiagnosticSnapshot();
                if (status.ReadBytes != offset + Cluster) throw new EndOfStreamException();
                hash.AppendData(buffer);
                // Exclude the intentional final drain after the last publication.
                if (status.PublishedBytes < length) minimum = Math.Min(minimum, status.BufferedBytes);
                if (status.ReadBytes % (1024L * MiB) == 0)
                    Console.WriteLine($"{status.ReadBytes / MiB} MiB, waits={status.ReaderWaitCount}, buffer={status.BufferedBytes / (double)MiB:F2} MiB");
            }
            clock.Stop();
            var final = queue.GetDiagnosticSnapshot();
            Console.WriteLine($"Reader waits={final.ReaderWaitCount}, minimum active buffer={minimum / (double)MiB:F3} MiB");
            if (final.ReaderWaitCount > 0) Environment.ExitCode = 1;
        }
        double seconds = clock.Elapsed.TotalSeconds;
        Console.WriteLine($"{seconds:F4}s, {length / 1e6 / seconds:F3} MB/s, SHA256 {Convert.ToHexString(hash.GetHashAndReset())}");
    }

    private static BgraRaster TestPattern()
    {
        const int size = 16384, strip = size * 1024 * 4;
        static int Ramp(int x) => Math.Abs((x & 511) - 255) * 255 / 256;
        byte[] pixels = new byte[size * size * 4];
        for (int y = 0; y < 1024; y++)
        for (int x = 0; x < size; x++)
        {
            int u = (x & 511) - 256, v = (y & 511) - 256;
            int radiusSquared = u * u + v * v;
            uint color = ((x + 2 * y) & 127) < 3 || ((3 * x - y) & 255) < 5 ? 0 :
                ((x - y) & 127) == 0 || radiusSquared is >= 40000 and <= 41616 ? 0xffffff :
                radiusSquared < 40000 ? (uint)(Ramp(x + y) << 16 | Ramp(x - 2 * y) << 8 | Ramp(x + 3 * y)) :
                (x & 512) != 0 ? 0x166da3 : (uint)(Ramp(y - 14) << 16 | Ramp(x * 3) << 8 | Ramp(x - y));
            BinaryPrimitives.WriteUInt32LittleEndian(pixels.AsSpan((y * size + x) * 4, 4), color | 0xff000000);
        }
        for (int offset = strip; offset < pixels.Length; offset += strip)
            Buffer.BlockCopy(pixels, 0, pixels, offset, strip);
        return new(size, size, pixels);
    }

    private static BluRayDiffractionArtwork ColorPattern(BluRayDiscParameters disc)
    {
        var image = TestPattern();
        uint ReadPixel(int x, int y) => BinaryPrimitives.ReadUInt32LittleEndian(image.Pixels.AsSpan((y * image.Width + x) * 4, 4));
        return BluRayDiffractionArtwork.FromPixelSource(disc, image.Width, image.Height, ReadPixel, disc.OutputOuterRadiusMm);
    }

    private sealed class HashStream(IncrementalHash hash) : Stream
    {
        public override void Write(byte[] buffer, int offset, int count) => hash.AppendData(buffer, offset, count);
        public override void Write(ReadOnlySpan<byte> buffer) => hash.AppendData(buffer);
        public override bool CanWrite => true;
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override void Flush() { }
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
