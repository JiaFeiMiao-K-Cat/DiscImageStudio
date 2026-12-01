using System.Globalization;
using System.Runtime.InteropServices;

namespace DiscImageStudio;

/// <summary>Text of the CD Extra window, its album lookup and the CD-Extra burn log, written in
/// the code as a Chinese/English pair. The application installs <see cref="Translate"/>, which
/// looks the Chinese text up in its catalogs and returns it in the language chosen in the
/// settings. Without it (or when a test forces a language through <see cref="IsChinese"/>) the
/// pair itself is used: Chinese on a Chinese Windows, English otherwise.</summary>
public static class Zh
{
    /// <summary>Overrides the detection: a value starting with "zh" selects Chinese, anything
    /// else English. For tests and screenshots.</summary>
    public const string OverrideVariable = "DISCIMAGESTUDIO_SYSTEM_LANGUAGE";

    private static bool? _chinese;
    private static bool _forced;

    /// <summary>Setting it forces the Chinese/English pair and bypasses <see cref="Translate"/>.</summary>
    public static bool IsChinese
    {
        get => _chinese ??= Detect();
        set { _chinese = value; _forced = true; }
    }

    /// <summary>Returns the text for a Chinese key (a composite format for <see cref="F"/>) in
    /// the application's language, or null when the key is unknown.</summary>
    public static Func<string, string?>? Translate { get; set; }

    /// <summary>Undoes a forced <see cref="IsChinese"/>: the application's language applies again.</summary>
    public static void FollowApplication() => _forced = false;

    private static string? Find(string key) => _forced ? null : Translate?.Invoke(key);

    public static string T(string chinese, string english) => Find(chinese) ?? (IsChinese ? chinese : english);

    /// <summary>Interpolated text. Translations are composite formats over the holes of the
    /// Chinese string, in its order. Both arguments are evaluated, so holes must not have side effects.</summary>
    public static string F(FormattableString chinese, FormattableString english)
        => Find(chinese.Format) is { } format
            ? string.Format(CultureInfo.CurrentCulture, format, chinese.GetArguments())
            : (IsChinese ? chinese : english).ToString();

    /// <summary><see cref="F"/> with invariant number formatting.</summary>
    public static string FI(FormattableString chinese, FormattableString english)
        => Find(chinese.Format) is { } format
            ? string.Format(CultureInfo.InvariantCulture, format, chinese.GetArguments())
            : (IsChinese ? chinese : english).ToString(CultureInfo.InvariantCulture);

    private static bool Detect()
    {
        string? forced = Environment.GetEnvironmentVariable(OverrideVariable);
        if (!string.IsNullOrWhiteSpace(forced))
            return forced.Trim().StartsWith("zh", StringComparison.OrdinalIgnoreCase);
        if (OperatingSystem.IsWindows())
        {
            // The primary language of the user's preferred display language; 0x04 is Chinese
            // (Simplified and Traditional alike). The application may already have replaced
            // CultureInfo.CurrentUICulture with its own language, so that is not consulted.
            try { return (GetUserDefaultUILanguage() & 0x3FF) == 0x04; }
            catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException) { }
        }
        return CultureInfo.InstalledUICulture.TwoLetterISOLanguageName == "zh";
    }

    [DllImport("kernel32.dll")]
    private static extern ushort GetUserDefaultUILanguage();
}
