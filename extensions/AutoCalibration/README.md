# Disc Image Studio 自动标定源码工程

基线是 DiscImageStudio 1.8.0。仓库根目录的 Directory.Build.targets 在构建时发现本扩展目录。Windows 桌面版通过 WPF 使用标定。Linux 和 macOS 通过便携 CLI 使用标定。

    DiscImageStudio/
    ├── DiscImageStudio.slnx
    ├── Directory.Build.targets
    ├── src/
    └── extensions/AutoCalibration/
        ├── Core/                   标定算法
        ├── Host/                   界面、光驱会话和宿主接入
        ├── Tests/                  标定模拟测试
        ├── Build.ps1               构建带扩展版或原版
        └── Verify-Upstream.ps1     对照原始 ZIP 校验现有文件

## 构建与移除

在仓库根目录使用 Windows 和 .NET 10 SDK。

    .\extensions\AutoCalibration\Build.ps1
    .\extensions\AutoCalibration\Build.ps1 -WithoutAutoCalibration

第一条生成 artifacts/enabled/win-x64/DiscImageStudio.exe。第二条生成 artifacts/stock/win-x64/DiscImageStudio.exe。也可以移除整个 extensions/AutoCalibration 目录，再用原工程的 dotnet publish 命令生成原版。

打开或新建工程后，可从侧栏进入「自动标定（实验性）」。可以在首页按 Ctrl+6 直接进入自动标定。

### DVD 读取偏移修正

普通标定使用默认读取位置。标定完成后可以直接保存预设和新建设计。部分光驱会晚一个 ECC 块报告 DVD 读取完成，计时拟合和复测仍可能正常，成品图案却从内圈到外圈扭曲。此时可展开自动标定页的「DVD 读取偏移修正」。 [实盘案例](https://github.com/Ashley-QwQ/disc-probe/issues/33)

- DVD 测量记录自动存入用户预设目录下的 `AutomaticCalibration` 文件夹。重启后可用「打开 DVD 测量记录」选回对应记录。
- 已知偏移时直接选择额外扇区数，点击「用所选偏移重新拟合」并另存预设。可选 `0`、`±16`、`±32`。正在读盘的地址和原盘容量保持原值。
- 偏移未知时先「生成十字检查盘记录」，在「手动标定」打开该记录，生成 ISO 或直接刻录检查盘。导入实盘照片，校正圆盘轮廓，沿同一条十字臂在内圈、中圈和外圈分别描点，然后保存包含照片和描点的标定记录。
- 回到自动标定页用「比较已描线的检查盘记录」选中该文件。软件用同一组描点比较多个整块偏移并给出建议。匹配不明确时，可以继续用原项目的「精细标定」修正几何。 [上游整块搜索说明](https://github.com/Ashley-QwQ/disc-probe/releases/tag/v1.0.0.0-alpha.12052)

可在 IDE 打开仓库根目录的 DiscImageStudio.slnx。模拟测试命令如下。

    dotnet run --project extensions/AutoCalibration/Tests/DiscImageStudio.AutoCalibrationTests.csproj -c Release

## Linux 和 macOS CLI

从同一批盘中选一张制作标定盘。`--sectors` 填入刻录软件报告的可写数据扇区数。DVD 以 16 扇区对齐。以下 DVD 扇区数是示例，实际值以盘片可写容量为准。

    ./disc-image-studio calibration-image --media dvd --sectors 2295104 --output calibration.iso

用系统或外部刻录软件将 ISO **作为镜像**写入单区段数据盘并封盘。已有卷标为 DISCPROBE_RANDOM 的标定盘可以直接复测。Linux 可用 `ls /dev/sr*` 找设备，macOS 可用 `diskutil list` 找整盘的 `diskN`。

    ./disc-image-studio auto-calibrate --device /dev/sr0 --quality standard --name MyDVD --output my-dvd.json
    ./disc-image-studio auto-calibrate --device /dev/disk4 --quality standard --name MyDVD --output my-dvd.json

Linux 内核要求对光驱设备有读写权限，才能通过 SG_IO 锁定托盘和设置读速。标定命令只读取盘片数据。若系统无法以所需权限打开 /dev/srN，可以使用同一光驱对应的 /dev/sgN。macOS 通过 IOKit 的 MMC/SCSI 接口获取独占访问，盘片仍挂载时可先执行 `diskutil unmountDisk /dev/disk4` 并保留盘片。macOS 从源码构建时使用 Xcode Command Line Tools，发布包内置本机架构的桥接库。

`auto-calibrate` 只读取光盘数据，将结果写入独立的 Disc Image Studio 预设 JSON。若已有用户预设库，把生成文件中的对应 `dvdPresets` 或 `cdPresets` 条目添加到原列表。CLI 保留已有同名输出文件。CD 使用数据盘镜像，绝对沿轨角度仍依赖照片精调。

### CLI 的 DVD 读取偏移修正

使用 `--measurement` 保存 DVD 测量记录。Windows 自动标定页与 CLI 读写相同的 `.dvd-offset.json` 格式。若已知光驱的偏移，可在测量命令加 `--completion-sectors +16`。支持 `0`、`±16`、`±32`，默认是 `0`。

    ./disc-image-studio auto-calibrate --device /dev/sr0 --output initial.json --measurement sample.dvd-offset.json
    ./disc-image-studio calibration-refit --measurement sample.dvd-offset.json --completion-sectors +16 --output corrected.json

macOS 将 `/dev/sr0` 换成对应的 `/dev/diskN`。重拟合仅使用记录，输出新预设。无需重新插入数据标定盘。

偏移未知时可生成十字检查盘 ISO 和配套记录。用刻录软件将 ISO 作为镜像写入光盘。如果已有 Windows 手动标定保存的照片和描点记录，可直接用它比较偏移。

    ./disc-image-studio calibration-check --measurement sample.dvd-offset.json --output check.calibration.json --iso check.iso
    ./disc-image-studio calibration-refit --measurement sample.dvd-offset.json --check traced.calibration.json --output corrected.json

也可以在 Linux 或 macOS 上用图像查看器记录检查盘照片的像素坐标，再交给 CLI 矫正透视并比较候选。

    ./disc-image-studio calibration-refit --measurement sample.dvd-offset.json --check check.calibration.json --trace points.json --output corrected.json

`points.json` 包含以下字段。坐标以同一张照片的左上角为原点，x 向右，y 向下。使用包含完整盘边和中心孔的照片，长边不超过 8192 像素。

| 字段 | 内容 |
| --- | --- |
| `targetId` | 生成检查盘时输出的 Target ID，也可从检查盘记录中的 `target.id` 获取 |
| `physicalOuterRadiusMm` | 12 cm 盘填 `60`，8 cm 盘填 `40` |
| `outerBoundary` | 实体外缘上的点数组，至少 5 点，均匀分布一圈 |
| `holeBoundary` | 中心孔边缘上的点数组，至少 5 点，均匀分布一圈 |
| `armPixels` | 同一条十字臂的点数组，内、中、外圈各至少两个分开的位置 |

数组中的每个点形如 `{"x": 312, "y": 419}`。当照片无法可靠区分偏移时，命令会报错并保留测量和检查盘记录。

Linux/macOS CI 用解包后的 CLI 检查命令路由、ISO 生成、现有文件保护以及无设备时的诊断。CI 机器没有实体光驱。

## 构建输入

扩展中的 Core 保存标定算法。Host/App 保存 WPF 界面、资源及接入代码。Host/Burning 仅增加读取计时用的 Windows 光驱会话，刻录仍走项目原有的刻录服务。

启用时，MSBuild 链接 Host/Overlay 中的四个宿主文件，替代编译中的对应输入。磁盘上的原文件仍用于未启用的构建。

| 宿主编译输入 | 扩展在该处接入的行为 |
| --- | --- |
| MainWindow.xaml.cs | 创建内嵌页面、使用现有侧栏控件注册入口、刷新语言。关闭时先取消并等待标定退出 |
| ViewModels/ShellViewModel.cs | 复用标定导航、项目模式和任务栏取消 |
| ViewModels/Workspace.cs | 追加自动标定页面枚举 |
| UnifiedCommandRunner.cs | 允许内置截图命令选择自动标定页面 |

宿主 XAML 直接使用原文件。启用构建前会检查这些宿主输入、原窗口 XAML 和 MMC 接口文件的 SHA-256。若升级上游并改到这些输入，需要先检查对应接入点，再更新扩展的兼容基线。关闭扩展仍可按上游项目正常构建。

## 校验

Verify-Upstream.ps1 逐个比较原始 DiscImageStudio-1.8.0.zip 和仓库同路径文件的 MD5。可用 -Archive 指定原始 ZIP 的位置。默认报告路径为 artifacts/verification/upstream-md5.csv。

自动标定沿用原应用的预设目录。已有标定盘可只读测量，制作标定盘或覆盖可擦写盘仍需用户勾选确认。CD 的绝对沿轨角度仍需拍照精调。

## Review and hardware checks

- Rotation checks retry only unstable sample windows, up to three attempts per zone. Adapted from [sn41lz's patch](https://github.com/jenovavey/DiscImageStudio/pull/1).
- Windows SPTI requires read/write handle access for IOCTL 0x4D014. Measurement sends no media writes. After a speed change, cleanup requests unrestricted speed (0xffff). This cannot reconstruct a previous custom speed limit. Check warnings for reset or tray unlock failures.
- Before merging, repeat macOS hardware measurements and verify the burned image against the actual disc. Record drive, firmware, media code, speed, fit and independent RMS, and visible twist. The SE-208GB report confirms successful commands but does not establish picture accuracy.
- Before distributing signed macOS builds, verify bridge loading and device access under hardened runtime and notarization.
