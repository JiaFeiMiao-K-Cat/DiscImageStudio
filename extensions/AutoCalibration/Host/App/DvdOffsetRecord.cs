using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using DiscImageStudio.Core;

namespace DiscImageStudio.AutoCalibration;

internal sealed record DvdOffsetRecord(int Version, Guid Id, DateTimeOffset CapturedAt, string DriveName,
    string Transport, uint? UsableSectors, TimingMeasurement Measurement)
{
    internal const string Extension = ".dvd-offset.json";
    private const int MaximumFileBytes = 128 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        WriteIndented = true,
    };

    internal static string DirectoryPath =>
        Path.Combine(Path.GetDirectoryName(DiscPresetJsonStore.GetDefaultPath())!, "AutomaticCalibration");

    internal void Save()
    {
        Validate();
        Directory.CreateDirectory(DirectoryPath);
        string path = Path.Combine(DirectoryPath, $"{CapturedAt:yyyyMMdd-HHmmss}-{Id:N}{Extension}");
        string temporary = path + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
                JsonSerializer.Serialize(stream, this, JsonOptions);
            File.Move(temporary, path);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    internal static DvdOffsetRecord Load(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > MaximumFileBytes) throw new TimingCalibrationException("InvalidTimingRecord");
            var record = JsonSerializer.Deserialize<DvdOffsetRecord>(stream, JsonOptions)
                ?? throw new TimingCalibrationException("InvalidTimingRecord");
            record.Validate();
            return record;
        }
        catch (JsonException)
        {
            throw new TimingCalibrationException("InvalidTimingRecord");
        }
    }

    private void Validate()
    {
        if (Version != 1 || Id == Guid.Empty || CapturedAt == default || Measurement is null
            || string.IsNullOrWhiteSpace(DriveName) || string.IsNullOrWhiteSpace(Transport))
            throw new TimingCalibrationException("InvalidTimingRecord");
        Measurement.ValidateDvd();
        try { DvdCompletionCheck.Parameters(Measurement.Geometry, UsableSectors).Validate(); }
        catch (ArgumentException) { throw new TimingCalibrationException("InvalidTimingRecord"); }
    }
}
