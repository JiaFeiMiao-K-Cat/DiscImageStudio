using System.Windows.Markup;

namespace DiscImageStudio.Localization;

/// <summary>XAML text of the CD Extra window and its album lookup: <c>{loc:Zh '中文'}</c> is
/// <see cref="DiscImageStudio.Zh.T"/> with the English counterpart from <see cref="English"/>.</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class ZhExtension(string chinese) : MarkupExtension
{
    public string Chinese { get; } = chinese;

    public override object ProvideValue(IServiceProvider serviceProvider) => Text(Chinese);

    internal static string Text(string chinese)
        => DiscImageStudio.Zh.T(chinese, English.TryGetValue(chinese, out string? english) ? english : chinese);

    internal static readonly IReadOnlyDictionary<string, string> English = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["艺术家"] = "Artist",
        ["来源"] = "Source",
        ["专辑名"] = "Album title",
        ["请填 0 到 60 秒之间的数字"] = "Enter a number from 0 to 60 seconds",
        ["这首歌前的停顿，0 为紧接上一首播放"] = "The gap before this track; 0 plays straight on from the previous one",
        ["用 MusicBrainz（或 Apple Music）查找官方的英文或罗马字专辑与曲目名称；每次搜索前都会询问"] = "Looks up the official English or romanized album and track names on MusicBrainz (or Apple Music); you are asked before every search",
        ["每首紧接上一首播放（需要光驱支持 SAO 写入）"] = "Every track plays straight on from the previous one (the drive must support SAO writing)",
        ["查到的"] = "Found",
        ["按文件名升序排列，数字按数值排序"] = "Sorts by file name, ascending; numbers are compared by value",
        ["恢复默认的约 2 秒停顿"] = "Restores the default gap of about 2 seconds",
        ["当前"] = "Current",
        ["封盘后把整条图案轨再读一遍，和源图逐字节比较。不勾选可以省下这段时间，也少磨损光驱。"] = "After the disc is closed, the whole picture track is read again and compared with the source byte for byte. Leave it unticked to save that time and the wear on the drive.",
        ["取自设计页 CD-TEXT 中同一文件的文字；设计页没有的曲目仍用文件标签"] = "Takes the text the design page's CD-TEXT has for the same file; tracks the design page lacks keep their file tags",
        ["取自上面音乐文件的标签，缺省时用文件名"] = "Takes the tags of the music files above, or the file name when there are none",
        ["优先使用拉丁字母版曲目表与艺术家英文名"] = "Prefers the Latin-script track list and the artist's English name",
        ["在线查找专辑信息 · Disc Image Studio"] = "Look up album info online · Disc Image Studio",
        ["音乐曲目"] = "Music tracks",
        ["这里的文字只用于本窗口的刻录包，不改动设计页。准备刻录包时写入 package.cdextra.json。"] = "This text is used only for this window's package and does not change the design page. It is written to package.cdextra.json when the package is prepared.",
        ["请求倍速"] = "Requested speed",
        ["秒"] = "s",
        ["添加音乐后逐曲列出"] = "Listed track by track once music is added",
        ["添加音乐…"] = "Add music…",
        ["曲间停顿"] = "Track gaps",
        ["曲名"] = "Title",
        ["按列表顺序播放。支持 WAV、MP3、FLAC、M4A、AAC、WMA，取决于 Windows 解码器。每首前的停顿可在列表右侧单独修改（0–60 秒）；不是 2 秒时需要光驱支持 SAO 写入。"] = "Played in list order. WAV, MP3, FLAC, M4A, AAC and WMA are supported, depending on the Windows decoders. The gap before each track can be set on the right of the list (0–60 s); anything other than 2 s needs a drive that supports SAO writing.",
        ["就绪"] = "Ready",
        ["尚未添加曲目"] = "No tracks added yet",
        ["对照"] = "Compare",
        ["填写专辑名或艺术家后点“搜索…”。\n每次搜索前都会先询问。"] = "Enter an album title or an artist, then click \"Search…\".\nYou are asked before every search.",
        ["在线查找专辑信息…"] = "Look up album info online…",
        ["前停顿"] = "Gap before",
        ["刻录机和介质"] = "Recorder and medium",
        ["刻录包"] = "Package",
        ["内圈播放音乐，外圈刻录图案。使用空白 CD-R。"] = "Music plays from the inner rings; the picture is burned on the outer rings. Use a blank CD-R.",
        ["信息来源"] = "Source of the text",
        ["专辑艺术家"] = "Album artist",
        ["在线查找专辑信息"] = "Look up album info online",
        ["移除"] = "Remove",
        ["检查空白盘（不刻录）"] = "Check the blank disc (no burning)",
        ["本窗口导入的音源"] = "Music added in this window",
        ["搜索…"] = "Search…",
        ["按文件名排序"] = "Sort by file name",
        ["打开刻录包…"] = "Open package…",
        ["填入勾选项"] = "Fill in the ticked items",
        ["图案断点续写 / 校验…"] = "Resume / verify the picture…",
        ["同时替换每首的艺术家"] = "Also replace each track's artist",
        ["取消任务"] = "Cancel task",
        ["历史日志…"] = "History logs…",
        ["刻录此包…"] = "Burn this package…",
        ["刻录完成后弹出光盘"] = "Eject disc after burning",
        ["刻录后读回校验图案（较慢）"] = "Read back and verify the picture after burning (slower)",
        ["刷新"] = "Refresh",
        ["准备刻录包…"] = "Prepare package…",
        ["写入 CD-TEXT（专辑、曲名、艺术家）"] = "Write CD-TEXT (album, titles, artists)",
        ["关闭"] = "Close",
        ["全部不停顿"] = "No gaps",
        ["全部 2 秒"] = "2 s everywhere",
        ["下移"] = "Move down",
        ["上移"] = "Move up",
        ["“设计”页的信息"] = "The design page's information",
        ["MusicBrainz（推荐）"] = "MusicBrainz (recommended)",
        ["Apple Music（备选）"] = "Apple Music (alternative)",
        ["音轨刻录范围"] = "Burn range of the tracks",
        ["逐项对照"] = "Item-by-item comparison",
        ["逐曲 CD-TEXT"] = "CD-TEXT per track",
        ["搜索艺术家"] = "Artist to search for",
        ["搜索结果"] = "Search results",
        ["搜索专辑名"] = "Album title to search for",
        ["前停顿（秒）"] = "Gap before (seconds)",
        ["刻录机"] = "Recorder",
        ["任务进度"] = "Task progress",
        ["任务日志"] = "Task log",
        ["Apple 区域"] = "Apple region",
    };
}
