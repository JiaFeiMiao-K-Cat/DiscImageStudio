using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using DiscImageStudio.Burning;
using DiscImageStudio.Cd;
using DiscImageStudio.Core;
using DiscImageStudio.Dvd;
using DiscImageStudio.Iso;

// Opt-in full-disc probe. Only the source image is read. No recorder or output file.
internal static class CdDvdStreamingBenchmark
{
    private const int MiB = 1024 * 1024;
    private static readonly string[] Modes = ["cd", "data", "cd-rgbk", "dvd", "dvd-rgbk"];

    internal static void Run(string image, string mode, string speed)
    {
        if (speed is not ("direct" or "paced")) throw new ArgumentException("Expected direct or paced.");
        foreach (string route in mode == "all" ? Modes : new[] { mode })
            Measure(image, route, speed == "paced");
    }

    private static void Measure(string image, string route, bool paced)
    {
        var presets = DiscPresetJsonStore.LoadBuiltIn();
        var c = presets.CdPresets.Single(x => x.Id == "verbatim-azo-43438");
        CdDiscParameters cd = new(c.InnerRadiusMm, c.OuterRadiusMm, c.Sectors, ImageOuterRadiusMm: c.OuterRadiusMm,
            PitchLinear: c.PitchLinear, PitchQuadratic: c.PitchQuadratic, PitchCubic: c.PitchCubic, UsableSectors: c.UsableSectors);
        var d = presets.DvdPresets.Single(x => x.Id == "verbatim-dvd-r-azo-43533");
        DvdStreamingOptions dvd = new(d.TotalSectors, d.InnerRadiusMm, d.OuterRadiusMm, d.ChannelBitLengthNm,
            PitchLinear: d.PitchLinear, PitchQuadratic: d.PitchQuadratic, PitchCubic: d.PitchCubic,
            UsableSectors: d.UsableSectors, Tone: ToneProfile.Photo);
        // Fixed metadata timestamps make the complete Mode 1 stream reproducible.
        CdDataLayoutPlan data = new(Iso9660ImageWriter.Plan(null, checked((uint)cd.OutputSectors),
            "CD_IMAGE", new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)));
        long length = route switch
        {
            "cd" or "cd-rgbk" => cd.TotalBytes,
            "data" => data.ContentLength,
            "dvd" or "dvd-rgbk" => dvd.ContentLength,
            _ => throw new ArgumentException("Unknown CD/DVD route.")
        };
        int rate = route switch
        {
            "cd" or "cd-rgbk" => 52 * 75 * 2352,
            "data" => 52 * 75 * 2048,
            _ => 24 * 1_385_000
        };
        void Generate(Stream output, CancellationToken token)
        {
            switch (route)
            {
                case "cd":
                    CdTrackGenerator.GenerateToStream(image, output, cd, interleave: true, cancellationToken: token,
                        audioByteOrder: CdAudioByteOrder.LittleEndian, tone: ToneProfile.Photo);
                    break;
                case "data":
                    CdDataImageGenerator.GenerateToStream(image, output, cd, data, cancellationToken: token, tone: ToneProfile.Photo);
                    break;
                case "cd-rgbk":
                    CdRgbkStreamingGenerator.Generate(image, output, cd, cancellationToken: token);
                    break;
                case "dvd":
                    DvdStreamingGenerator.Generate(image, output, dvd, cancellationToken: token);
                    break;
                case "dvd-rgbk":
                    DvdRgbkStreamingGenerator.Generate(image, output, dvd with { Tone = null }, cancellationToken: token);
                    break;
            }
        }

        Console.WriteLine($"BEGIN {route} length={length} target={rate} paced={paced}");
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var timer = Stopwatch.StartNew();
        if (!paced)
        {
            using var sink = new Sink(hash, timer);
            Generate(sink, default);
            timer.Stop();
            if (sink.Length != length) throw new InvalidDataException("Wrong stream length.");
            double seconds = timer.Elapsed.TotalSeconds - sink.FirstWrite;
            Console.WriteLine($"DIRECT {route} startup={sink.FirstWrite:F4}s feed={seconds:F4}s rate={length / 1e6 / seconds:F3} MB/s maxGap={sink.MaxGap * 1000:F2}ms");
        }
        else
        {
            using var queue = new GeneratedContentComStream(length, Generate, null, default, OpticalBurnBufferOptions.Default);
            queue.WaitUntilPrebuffered(default);
            Console.WriteLine($"PREBUFFER {route} ready={timer.Elapsed.TotalSeconds:F4}s");
            long minimum = long.MaxValue;
            byte[] buffer = new byte[64 * 1024];
            timer.Restart();
            for (long offset = 0; offset < length; offset += buffer.Length)
            {
                double remaining = offset / (double)rate - timer.Elapsed.TotalSeconds;
                if (remaining >= .001) Thread.Sleep((int)(remaining * 1000));
                int bytes = (int)Math.Min(buffer.Length, length - offset);
                queue.Read(buffer, bytes, IntPtr.Zero);
                var snapshot = queue.GetDiagnosticSnapshot();
                if (snapshot.ReadBytes != offset + bytes) throw new EndOfStreamException();
                hash.AppendData(buffer, 0, bytes);
                if (snapshot.PublishedBytes < length) minimum = Math.Min(minimum, snapshot.BufferedBytes);
                if (snapshot.ReadBytes % (512 * MiB) == 0)
                    Console.WriteLine($"{route} {snapshot.ReadBytes / MiB} MiB waits={snapshot.ReaderWaitCount}");
            }
            timer.Stop();
            var final = queue.GetDiagnosticSnapshot();
            Console.WriteLine($"PACED {route} feed={timer.Elapsed.TotalSeconds:F4}s waits={final.ReaderWaitCount} minimum={minimum / (double)MiB:F3} MiB");
            if (final.ReaderWaitCount != 0) Environment.ExitCode = 1;
        }
        Console.WriteLine($"SHA256 {route} {Convert.ToHexString(hash.GetHashAndReset())}");
    }

    private sealed class Sink(IncrementalHash hash, Stopwatch timer) : Stream
    {
        private double _previous;
        private long _length;
        internal double FirstWrite { get; private set; }
        internal double MaxGap { get; private set; }
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
        public override void Write(ReadOnlySpan<byte> data)
        {
            if (data.IsEmpty) return;
            double now = timer.Elapsed.TotalSeconds;
            if (_length == 0) FirstWrite = now;
            else MaxGap = Math.Max(MaxGap, now - _previous);
            _previous = now;
            hash.AppendData(data);
            long before = _length;
            _length += data.Length;
            if ((_length >> 30) != (before >> 30))
                Console.WriteLine($"  {_length / MiB} MiB in {now - FirstWrite:F2}s");
        }
        public override long Length => _length;
        public override long Position { get => _length; set => throw new NotSupportedException(); }
        public override bool CanWrite => true;
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
