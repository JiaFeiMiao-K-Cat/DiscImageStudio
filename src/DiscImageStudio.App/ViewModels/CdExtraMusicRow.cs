using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using DiscImageStudio.Cd;

namespace DiscImageStudio.ViewModels;

/// <summary>A row of the CD Extra window's music list: the file and, from the second track on,
/// the silence in front of it. The gap is typed in seconds (75 blocks each) and kept per file,
/// so it moves with the track when the list is reordered.</summary>
public partial class CdExtraMusicRow : ObservableObject
{
    private readonly Action<CdExtraMusicRow> _gapChanged;

    internal CdExtraMusicRow(string path, int number, long? gapSectors, Action<CdExtraMusicRow> gapChanged)
    {
        Path = path;
        Number = number;
        _gapChanged = gapChanged;
        _gapText = FormatSeconds(gapSectors ?? CdExtraLayout.DefaultTrackGapSectors);
        GapSectors = gapSectors ?? CdExtraLayout.DefaultTrackGapSectors;
    }

    public string Path { get; }

    public int Number { get; }

    public string Name => System.IO.Path.GetFileName(Path);

    /// <summary>The first track always starts behind the standard two-second pre-gap.</summary>
    public bool HasGap => Number > 1;

    [ObservableProperty]
    private string _gapText;

    [ObservableProperty]
    private bool _gapInvalid;

    /// <summary>The last valid gap typed into the row.</summary>
    internal long GapSectors { get; private set; }

    partial void OnGapTextChanged(string value)
    {
        if (TryParseSeconds(value, out long sectors))
        {
            GapInvalid = false;
            GapSectors = sectors;
        }
        else
        {
            GapInvalid = true;
        }
        _gapChanged(this);
    }

    /// <summary>Seconds as typed ("0", "2", "1.5", "0,5"), rounded to whole blocks, 0–60 s.
    /// Exactly two seconds means the Track-at-Once default, so it does not force SAO.</summary>
    internal static bool TryParseSeconds(string? text, out long sectors)
    {
        sectors = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        string value = text.Trim().Replace(',', '.');
        if (!double.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double seconds)
            || double.IsNaN(seconds) || seconds < 0 || seconds > CdExtraLayout.MaximumTrackGapSectors / 75.0)
            return false;
        sectors = (long)Math.Round(seconds * 75, MidpointRounding.AwayFromZero);
        if (sectors == 150) sectors = CdExtraLayout.DefaultTrackGapSectors;
        return true;
    }

    internal static string FormatSeconds(long sectors)
        => sectors == CdExtraLayout.DefaultTrackGapSectors
            ? "2"
            : (sectors / 75.0).ToString("0.##", CultureInfo.InvariantCulture);
}
