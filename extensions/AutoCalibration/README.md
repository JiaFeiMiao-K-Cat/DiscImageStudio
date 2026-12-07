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
