using System;
using Microsoft.Windows.ApplicationModel.DynamicDependency;

namespace DiscImageStudio.WinUI.Services;

/// <summary>Finds the system-installed Windows App Runtime 2.7 before any
/// WinUI type is touched. This replaces the SDK's module-initializer bootstrapper, which runs
/// before Main and, on failure, exits or waits on a prompt without leaving any log; here every
/// step is written to the startup log and a failure carries its HRESULT.</summary>
internal static class WindowsAppRuntimeBootstrap
{
    internal static void Initialize(bool interactive)
    {
        uint majorMinor = global::Microsoft.WindowsAppSDK.Release.MajorMinor;
        string tag = global::Microsoft.WindowsAppSDK.Release.VersionTag;
        var minimum = new PackageVersion(global::Microsoft.WindowsAppSDK.Runtime.Version.UInt64);
        DesktopStartupLog.Stage($"Find Windows App Runtime {majorMinor >> 16}.{majorMinor & 0xffff}{(tag.Length > 0 ? "-" + tag : "")} " +
            $">= {minimum.Major}.{minimum.Minor}.{minimum.Build}.{minimum.Revision}");
        // A person starting the app is offered Microsoft's runtime download if it is missing;
        // the unattended smoke run must fail with the error instead of waiting on that prompt.
        var options = interactive ? Bootstrap.InitializeOptions.OnNoMatch_ShowUI : Bootstrap.InitializeOptions.None;
        if (!Bootstrap.TryInitialize(majorMinor, tag, minimum, options, out int result))
            throw new InvalidOperationException(
                $"找不到 Disc Image Studio (WinUI) 需要的 Windows App Runtime（错误 0x{result:X8}）。请安装 Windows App Runtime 2.7 (x64)。");
        DesktopStartupLog.Stage("Windows App Runtime found");
    }
}
