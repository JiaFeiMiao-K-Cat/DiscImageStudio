using System.IO;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using DiscImageStudio;
using DiscImageStudio.Localization;
using DiscImageStudio.ViewModels;

/// <summary>The Chinese/English-only text (CD Extra window, album lookup, CD-Extra burn log)
/// follows the Windows display language: Chinese on a Chinese system, English otherwise.</summary>
internal static class ZhTests
{
    internal static void Run()
    {
        bool original = Zh.IsChinese;
        try
        {
            Zh.IsChinese = true;
            Require(Zh.T("中", "en") == "中" && CdExtraCdTextModel.OriginTags == "标签" && ZhExtension.Text("关闭") == "关闭",
                "a Chinese system shows Chinese");
            Zh.IsChinese = false;
            Require(Zh.T("中", "en") == "en" && CdExtraCdTextModel.OriginTags == "Tag" && ZhExtension.Text("关闭") == "Close",
                "any other system shows English");
            Require(ZhExtension.Text("没有登记的文字") == "没有登记的文字", "unknown XAML text falls back to itself");
            foreach ((string chinese, string english) in ZhExtension.English)
            {
                Require(english.Length > 0 && !Regex.IsMatch(english, "[\\u4e00-\\u9fff]"),
                    "the English counterpart contains no Chinese: " + chinese);
            }
        }
        finally
        {
            Zh.IsChinese = original;
        }

        // In the application the pair is only the fallback: the Chinese text is a catalog key
        // and the language chosen in the settings decides.
        string current = L.CurrentLanguage;
        try
        {
            Zh.FollowApplication();
            const string key = "尚未添加曲目";
            Require(L.Entries.ContainsKey(key), "the CD Extra text is in a catalog");
            foreach (string language in new[] { L.Chinese, L.TraditionalChinese, L.English, L.Japanese, L.Turkish, L.Spanish, L.Czech })
            {
                L.Initialize(language);
                Require(Zh.T(key, "fallback") == L.T(key) && ZhExtension.Text(key) == L.T(key), "the catalog text is used in " + language);
                Require(language == L.Chinese || !Regex.IsMatch(L.T(key), "尚未添加曲目"), "the CD Extra text is translated into " + language);
            }
            L.Initialize(L.English);
            Require(Zh.T("没有登记的文字", "not registered") == "not registered" || Zh.T("没有登记的文字", "not registered") == "没有登记的文字",
                "text without a catalog entry falls back to the pair");
            int tracks = 3;
            string format = FormattableStringFactory.Create("已准备 {0} 首 · 音乐 {1:F2} 分钟", tracks, 1.5).Format;
            Require(L.Entries.ContainsKey(format), "interpolated CD Extra text is keyed by its composite format");
            L.Initialize(L.Japanese);
            string japanese = Zh.F($"已准备 {tracks} 首 · 音乐 {1.5:F2} 分钟", $"{tracks} tracks ready · {1.5:F2} min of music");
            Require(japanese.Contains('3') && !japanese.Contains("已准备") && !japanese.Contains("tracks ready"), "interpolated text is formatted from the translated format");
            foreach ((string entry, Dictionary<string, string> translations) in L.Entries)
            {
                if (!translations.TryGetValue(L.English, out string? english) || string.IsNullOrWhiteSpace(english)) continue;
                foreach (string language in new[] { L.TraditionalChinese, L.Japanese, L.Turkish, L.Spanish, L.Czech })
                    Require(translations.TryGetValue(language, out string? text) && !string.IsNullOrWhiteSpace(text),
                        "every catalog entry is translated into " + language + ": " + entry);
            }
        }
        finally
        {
            L.Initialize(current);
            Zh.IsChinese = original;
        }
        Console.WriteLine("zh: Chinese on a Chinese system, English otherwise; catalog text in all seven languages passed");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("zh: " + message);
    }
}
