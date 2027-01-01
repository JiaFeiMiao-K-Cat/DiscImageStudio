# DiscThumb — 资源管理器缩略图处理器

`tools/DiscThumb` 是一个可选的 Windows 资源管理器 Shell 扩展，为 Disc Image Studio 的工程与导出文件提供「大图标 / 超大图标」缩略图。它不修改主程序，也不参与导出或刻录，只读取主程序写出的文件。

![效果预览](缩略图预览/sheet_preview.png)

## 显示效果

| 文件 | 缩略图 |
|---|---|
| `*.discproj` | 工程内嵌的 `thumbnailPngBase64`（256×256 盘面图） |
| `*.iso` | 同目录同名 `.discproj` 的盘面图；同目录有 `*.iso.json` 时叠加角标：蓝色「彩色 RGBK」/ 灰色「黑白 NRZI」（NRZI 黑白模式自动转灰度） |
| `*.iso.json` | 元数据小卡片：彩色 / 黑白镜像、`format`、内外径、扇区数与 GiB、回放介质或算法 |

`缩略图预览/` 里有逐项样张（`discproj_C.png`、`iso_C.png`、`iso_C_AM3.png`、`json_C.png`、`json_C_AM3.png`）。

## 使用

要求：64 位 Windows 10 2004+ / Windows 11，系统自带 .NET Framework 4.x 编译器（`csc.exe`），**不需要管理员权限**。

- **一键显示缩略图.bat**：
  1. 结束资源管理器（它会锁住旧的 `DiscThumb.dll`）；
  2. 把 `DiscThumb.cs` 编译到 `%LOCALAPPDATA%\DiscThumb\DiscThumb.dll`；
  3. 在当前用户注册表 `HKCU\Software\Classes` 下注册缩略图处理器（CLSID `{7C4E5B2A-9F1D-4D3B-8A6E-1B2C3D4E5F60}`，`DisableProcessIsolation=1`），并把 `.discproj` / `.iso` / `.json` 三个扩展名挂到 `ShellEx\{E357FCCD-A995-4576-B01F-234630154E96}`；
  4. 清一次缩略图缓存并重新启动资源管理器。
- 打开工程或导出目录，右键 → **查看 → 大图标 / 超大图标**。列表 / 详细信息 / 小图标视图只显示图标、不显示缩略图，这是资源管理器的限制。
- **一键卸载缩略图自动显示.bat**：删除注册项与 `%LOCALAPPDATA%\DiscThumb\`，重启资源管理器，恢复系统默认；不会动工程与导出文件。

注册只作用于当前 Windows 用户，装好后新生成的工程 / ISO 自动生效，无需重装；换账户或换电脑后重新运行一次即可。若从网络或聊天软件下载后被 SmartScreen 拦截，点「更多信息 → 仍要运行」。

## 工作原理

- 单个 C# 源文件（`DiscThumb.cs`），无第三方依赖，通过 COM 互操作实现 `IThumbnailProvider` + `IInitializeWithItem`（GUID `7f73be3f-fb79-493c-a6c7-7ee14e245841`）。
- 资源管理器默认把缩略图处理器放在隔离进程里运行，此时只会调用 `IInitializeWithStream`；而 `.iso` 需要文件路径到同目录寻找同名 `.discproj`，所以注册时在 CLSID 下写 `DisableProcessIsolation=1`，让资源管理器在进程内用 `IInitializeWithItem` 初始化。
- `.discproj` 直接解析 JSON 里的 `thumbnailPngBase64`；`.iso` 用去掉扩展名的同名 `.discproj` 取盘面图，再读同名 `.iso.json` 判断 `format` 是否含 `nrzi` 来决定灰度与角标；`*.iso.json` 渲染元数据卡片；其他普通 `.json` 返回失败，由系统回退默认图标。
- 诊断日志写到 `%LOCALAPPDATA%\DiscThumb\log.txt`（卸载时一并删除）。
- 处理器按扩展名注册，与安装路径无关；目录移动或改名不影响使用。

## 文件说明

| 文件 | 说明 |
|---|---|
| `DiscThumb.cs` | 缩略图处理器源码，必须与两个 bat 放在同一目录 |
| `一键显示缩略图.bat` | 安装 / 更新（编译 + 注册 + 重启资源管理器） |
| `一键卸载缩略图自动显示.bat` | 卸载 |
| `logo.ico` / `logo.png` | 图标（256×256 多尺寸 ICO），可用来给 bat 建快捷方式 |
| `缩略图预览/` | 效果预览图 |

## 常见问题

- **编译报错**：多半是 `DiscThumb.cs` 不在 bat 同目录；把窗口里的错误文字发出来即可定位。
- **装了没反应**：确认视图是「大图标」；还不行就在任务管理器里重启「Windows 资源管理器」，或再运行一次 `一键显示缩略图.bat`。
- **`.iso` 没有缩略图**：检查同目录是否有同名 `.discproj`；改名、只拷走 iso 会退回普通图标。
- **覆盖同名文件后还是旧图**：按 F5 刷新，或重启资源管理器让缓存重建。

## 许可

随主仓库以 GPL-3.0-or-later 授权。
