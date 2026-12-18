# Disc Image Studio for WinUI 3

## 中文

这个可选的 Windows x64 前端提供原生主页、设计画布、预览、导出、刻录、标定和设置。它直接复用现有视图模型和引擎，沿用 WPF 的工程格式、用户设置和最近工程列表。切换语言可立即生效，切换主题需要重启。请避免同时用两个前端编辑同一工程。

在 Windows 10 2004 或更高版本上准备 .NET 10 SDK 和 Windows App Runtime 2.7 x64。从仓库根目录执行下方命令。此项目单独构建，默认解决方案、安装程序和发布流程保持原样。

## English

The optional WinUI 3 desktop application provides native Home, Design, Preview, Export, Burn, Calibration and Settings views. It shares the WPF view models, engines, project format, preferences and recent projects. Language changes apply immediately. Restart to switch themes. Avoid editing the same project in both applications at once.

Use Windows 10 version 2004 or later with the .NET 10 SDK and Windows App Runtime 2.7 x64. Run the following commands from the repository root. The separate project leaves the default solution, installer and release workflow unchanged.

## 构建与运行 / Build and run

```powershell
$project = 'src/DiscImageStudio.WinUI/DiscImageStudio.WinUI.csproj'
dotnet build $project -c Release -r win-x64
dotnet run --project $project -c Release --no-build
```

## 原生窗口自检 / Native window smoke test

```powershell
dotnet run --project $project -c Release --no-build -- --ui-smoke artifacts/winui-smoke
Get-Content -Raw artifacts/winui-smoke/smoke.json
```

自检需要交互式 Windows 桌面。它使用独立的设置和缓存目录，生成临时测试图，检查弹窗、动效、设置、图层、预览和导航，使用无光驱的模拟环境检查刻录按钮。测试结束时自动关闭窗口，结果保存在 `smoke.json`。

The smoke test requires an interactive Windows desktop. It uses separate settings and cache paths, generates sample images and exercises dialogs, motion, settings, layers, preview and navigation. It checks the disabled burn button with a no-drive fixture. The window closes after the test and records the result in `smoke.json`.

## 本地发布 / Local publish

```powershell
dotnet publish $project -c Release -r win-x64 --self-contained true -o artifacts/winui
```

将发布目录作为整体使用，保留 `resources.pri` 和 Assets。该目录包含 .NET 运行库，另需安装 Windows App Runtime 2.7 x64。

Keep the full publish directory, including `resources.pri` and Assets. It bundles .NET and resolves Windows App Runtime 2.7 x64 from the machine. The Microsoft.WindowsAppSDK.WinUI and Microsoft.WindowsAppSDK.Runtime dependencies use the Microsoft Windows App SDK license terms supplied in their NuGet packages.
