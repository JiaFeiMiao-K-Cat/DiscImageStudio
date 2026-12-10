# DVD 数据替换后处理

打开主程序中的工程，从侧栏进入「数据替换后处理」。选择全盘绘图的 DVD RGBK ISO，或关闭读取兼容性的二值 dispersion ISO。原始镜像须保留相邻的 `.iso.json`。选择要写入的文件或文件夹，以及新的 ISO 输出路径。可附加多个文件，例如视频、图片和说明文档。

## 匹配方式

- **纹理匹配**根据绘图扇区的特征和文件片段的近似跳变密度分配写入位置。
- **纯随机**对绘图区按无放回的方式随机选址。
- **白区编码**使用早期 GameDisc 的黑白编码方式。周期保护与长白码保护适用于黑白盘的纹理匹配和纯随机模式。

纹理匹配和纯随机模式可指定 **1–2048 字节**的片段长度。2048 字节是一个 DVD 数据扇区，也是默认值。使用较小片段时，一个扇区内可以交错保留绘图和文件数据。「允许跨扇区匹配」使用相邻两个扇区作为匹配范围，至少一个完整的多字节片段可以跨越两者的边界。较细粒度及跨扇区模式需要用成品随附的新读取程序。

点击「回读原盘和成品」可并排查看处理前后盘面，并同步缩放、滚动或切换差异图。文件区以实际字节的 EFMPlus 跳变密度估算亮度。实体盘的可读性和呈色需用相应盘片和光驱验证。

## 命令行

在仓库根目录运行以下命令，也可用桌面程序执行相同的 DVD 命令。

```powershell
dotnet run --project src/DiscImageStudio.Cli -c Release -- dvd-pack .\art.iso .\Media .\textured.iso --fragment-bytes 97 --cross-sector true --add .\credits.txt
dotnet run --project src/DiscImageStudio.Cli -c Release -- dvd-pack .\art.iso .\Media .\random.iso --placement random
dotnet run --project src/DiscImageStudio.Cli -c Release -- dvd-pack-preview .\textured.iso .\readback.png .\art.iso
```

回读命令从成品扇区生成 PNG 和 JSON。提供原盘时还会生成原盘对照图。纹理和随机模式同时提供差异图。

## 恢复文件和替换读取程序

挂载成品 ISO 或将其作为整张镜像刻录，然后运行盘内的 `Setup.exe`，选择文件恢复位置。也可以把读取器复制到硬盘启动，再指定成品 ISO 或光驱。默认读取器使用 Windows 的 .NET Framework 4.8。它根据索引重组文件包，校验 SHA-256 后解包到新目录。恢复完成后，可以从目标目录播放视频、查看图片或运行其中的程序。

```powershell
$reader = '.\tools\GameDisc\Reader\bin\Release\net48\Setup.exe'
$process = Start-Process $reader -ArgumentList '--extract-image ".\textured.iso" ".\Recovered"' -Wait -PassThru
$process.ExitCode
```

从光驱直接恢复可使用 `Setup.exe --extract-drive F: <新目录>`。退出码 0 表示成功。

在「盘内读取程序」选择自己的独立 Windows EXE，或在命令行传入 `--reader .\MyReader.exe`。替代程序以 `Setup.exe` 出现在光盘根目录。可从 [Reader 项目](Reader/GameDisc.Reader.csproj) 的入口开始定制，调用 `DiscReader` 和 `DiscExtractor.Extract` 恢复文件，再提供所需的播放、看图或启动操作。

## 验证

构建解决方案后，从仓库根目录运行 `./tools/GameDisc/Test-RoundTrip.ps1`。测试生成小型绘图 ISO，验证命令路由、整扇区和字节粒度、跨扇区边界、盘内读取程序替换、回读和文件恢复。
