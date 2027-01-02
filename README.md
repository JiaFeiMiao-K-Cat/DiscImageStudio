<div align="center">

<p align="center">
  <strong title="简体中文" aria-label="简体中文">简</strong> ·
  <a href="docs/README.zh-TW.md" title="繁體中文" aria-label="繁體中文">繁</a> ·
  <a href="docs/README.en.md" title="English" aria-label="English">EN</a> ·
  <a href="docs/README.ja.md" title="日本語" aria-label="日本語">JA</a> ·
  <a href="docs/README.tr.md" title="Türkçe" aria-label="Türkçe">TR</a> ·
  <a href="docs/README.es.md" title="Español" aria-label="Español">ES</a> ·
  <a href="docs/README.cs.md" title="Čeština" aria-label="Čeština">CS</a> ·
  <a href="docs/README.pt-BR.md" title="Português (Brasil)" aria-label="Português (Brasil)">PT</a>
</p>

![Banner](docs/images/DiscImageStudio_Banner_2.png)

<h2>全能的光盘盘面可见图像生成与刻录工具</h2>

Disc Image Studio 是一个多平台的光盘盘面图像生成与刻录工具，可在兼容的 DVD、CD 和单层蓝光盘上刻出肉眼可见的图像。

![.NET 版本](https://img.shields.io/badge/.NET-10.0-512bd4?style=flat-square)
![运行平台](https://img.shields.io/badge/Platform-Windows%20%7C%20Linux%20%7C%20macOS-0078d6?style=flat-square)
![开发语言](https://img.shields.io/badge/Language-C%23-68217A?style=flat-square)
![GitHub Repo size](https://img.shields.io/github/repo-size/JiaFeiMiao-K-Cat/DiscImageStudio?style=flat-square&color=3cb371)
![贡献欢迎](https://img.shields.io/badge/PRs-Welcome-brightgreen?style=flat-square)
[![许可证：GPL-3.0-or-later](https://img.shields.io/badge/License-GPL--3.0--or--later-blue?style=flat-square)](LICENSE)

<a href="https://trendshift.io/repositories/332271?utm_source=repository-badge&amp;utm_medium=badge&amp;utm_campaign=badge-repository-332271" target="_blank" rel="noopener noreferrer"><img src="https://trendshift.io/api/badge/repositories/332271" alt="JiaFeiMiao-K-Cat%2FDiscImageStudio | Trendshift" width="250" height="55"/></a>

<a href="https://discord.gg/rHkD2g7ufH"><img alt="加入 Disc Image Studio 的 Discord 社区" src="https://img.shields.io/badge/Join%20us%20on%20Discord-5865F2?style=for-the-badge&logo=discord&logoColor=white" height="40"></a>

</div>

---

## 效果预览

<p align="center">
  <img src="docs/images/case1.jpg" alt="盘面效果示例" height="300">
  <a href="https://github.com/JiaFeiMiao-K-Cat/DiscImageStudio/issues/61"><img src="docs/images/case-community-61.jpg" alt="社区提供的盘面效果示例（Issue #61）" height="300"></a>
  <img src="docs/images/case2.jpg" alt="盘面效果示例" height="300">
</p>

---

## 功能

- **烧刻图案**：覆盖 CD / DVD / 单层蓝光 三种盘型。
- **盘面设计**：导入图片或 SVG，用图层排版；缩放、旋转与盘面效果实时合成。
- **影调控制**：抖动、伽马、亮度与灰阶档位，让黑白纹理呈现照片的明暗层次。
- **随盘文件**：一张盘同时用于存储数据与烧刻图案，可指定数据存储到内圈或外圈位置。
- **彩色绘图**：借助盘面纹理与衍射生成彩色图案；颜色随观察角度变化。
- **辅助标定**：用盘面照片估计内外半径与轨距，智能修正图案的径向弯曲。
- **镜像或直接刻录**：导出 ISO、RAW、WAV+CUE，或用内置的刻录功能边生成边写入。

---

## 快速开始

### 1. 下载并运行

Windows 10 / 11 选择 `win-x64.exe`（ARM64 选 `win-arm64.exe`），双击运行。发布包已自带运行时。[下载最新版本](https://github.com/JiaFeiMiao-K-Cat/DiscImageStudio/releases/latest)

正常使用无需管理员权限。若 Windows 拒绝访问光驱，便携版会在侧栏、刻录页或标定页显示「以管理员身份重启」。请先确认当前工程和素材可信，再点击按钮并通过 Windows 授权。若未检测到光驱或托盘内没有光盘，请先检查连接或放入光盘。

重启后会回到当前页面，保留工程和标定中未保存的修改及原保存路径。新窗口恢复成功后，原窗口才会关闭。取消授权或恢复失败时，可在原窗口继续操作。重启不会自动刻录或擦除光盘。

### 2. 新建工程

在主页选择 CD、DVD 或蓝光，指定输出位置，然后进入设计页。

### 3. 标定参数或选择现有参数

首次使用建议按[标定教程](docs/CALIBRATION_TUTORIAL.md)拍摄盘面照片，校准内外半径与轨距；也可以直接选择与盘片匹配的内置预设。

### 4. 设计、预览、刻录

导入图片、调整影调；在预览页确认效果后导出镜像，或直接刻录。

Linux 与 macOS 提供实验性命令行版，解压后运行 `./disc-image-studio --help`。

---

## 界面预览

<p align="center">
  <img src="docs/images/ui-design.png" width="49%" alt="设计页：图层、画布与影调">
  <img src="docs/images/ui-export.png" width="49%" alt="导出页：输出镜像或直接刻录">
</p>

---

## 支持与说明

- **盘型**：CD-R/RW、单层 DVD±R/RW、单层 BD-R/BD-RE（BD-RE 需无备用区）。
- **系统**：Windows 10 2004 及以上、Windows 11；Linux 与 macOS 提供实验性命令行版。
- **刻录**：使用 Windows 自带的 IMAPI2，无需安装驱动。
- **观赏**：成像效果对光线和角度敏感。如您选择烧刻彩色图案，实拍颜色会与屏幕预览不同。

---

## 参考标准

Disc Image Studio 的实现与物理模型主要参考以下规范：

| 介质 | 标准与版本 | 本项目采用的范围 |
| --- | --- | --- |
| CD-R | [ECMA-394，第 1 版，2010 年 12 月](https://ecma-international.org/publications-and-standards/standards/ecma-394/) — *Recordable Compact Disc Systems CD-R Multi-Speed*（[官方 PDF](https://ecma-international.org/wp-content/uploads/ECMA-394_1st_edition_december_2010.pdf)） | CD-R 介质、多速录制及 CD-DA 兼容关系；本项目生成 CD-DA 音轨。 |
| DVD 公共格式 / DVD-ROM | [ECMA-267，第 3 版，2001 年 4 月](https://ecma-international.org/publications-and-standards/standards/ecma-267/) — *120 mm DVD – Read-only disk*（[官方 PDF](https://ecma-international.org/wp-content/uploads/ECMA-267_3rd_edition_april_2001.pdf)） | DVD 数据帧、ECC、EFMPlus 编码及附录 G 转换表；可记录盘的介质规则另参考 ECMA-359。 |
| DVD-R | [ECMA-359，第 1 版，2004 年 12 月](https://ecma-international.org/publications-and-standards/standards/ecma-359/) — *80 mm (1,46 Gbytes per side) and 120 mm (4,70 Gbytes per side) DVD Recordable Disk (DVD-R)*（[官方 PDF](https://ecma-international.org/wp-content/uploads/ECMA-359_1st_edition_december_2004.pdf)） | 单层 DVD-R 的几何、扇区、纠错和编码；标准包含单面及双面介质，双面不等于双层。 |
| BD-R | [ISO/IEC 30190:2021，第 3 版，2021 年 1 月](https://www.iso.org/standard/80770.html) — 120 mm 单层（25.0 GB）及双层（50.0 GB）可记录 BD 的信息交换与存储规范 | 实验模式支持 12 cm 和 8 cm 单层盘。8 cm 直刻要求光驱提供可核验的盘片信息。目前不支持双层盘。 |

CD 公共编码部分还参考了 [ECMA-130，第 2 版（CD-ROM，1996）](https://ecma-international.org/publications-and-standards/standards/ecma-130/)。

---

## 许可证

项目采用 [GNU GPL v3.0 or later](LICENSE)（`GPL-3.0-or-later`）。CD 交织实现包含从 CDImage 移植并修改的代码，整体分发沿用兼容的 GPL 授权；分发二进制或修改版时须遵守对应源代码等要求。第三方字体与组件遵循各自许可证，详见 [授权说明](LICENSE-NOTICE.md) 和 [第三方声明](THIRD-PARTY-NOTICES.txt)。

## 致谢

感谢 arduinocelentano 的 CDImage 项目，它展示了通过生成 CD 音轨在盘面形成可见图像的方法。本项目的 CD 交织实现由其相关代码移植并继续修改，CD 盘面绘图思路也受其启发。CDImage 原作者及贡献者的工作为本项目提供了重要基础。[CDImage 项目](https://github.com/arduinocelentano/cdimage)

感谢 r-value 和 RayInk 的贡献者公开蓝光彩色衍射绘图的方法与实现。Disc Image Studio 的蓝光彩色模块借鉴了 RayInk 的 LDC/EDC 逆算、面积混色和轨道抖动分配，DVD RGBK 借鉴了它的面积混色和帧分配实现。原作者的版权和 MIT 条款随程序分发。 [RayInk 项目](https://github.com/r-value/RayInk)

[第三方声明](THIRD-PARTY-NOTICES.txt)

---

## 社区衍生项目

<p align="center">
  <a href="https://github.com/Ashley-QwQ/disc-probe"><img src="docs/images/community-disc-probe.png" width="32%" alt="disc-probe"></a>&nbsp;
  <a href="https://github.com/Neo-626/DiscColorStudio"><img src="docs/images/community-disc-color.png" width="32%" alt="Disc Color Studio"></a>&nbsp;
  <a href="https://github.com/Neo-626/DiscDiffractStudio"><img src="docs/images/community-disc-diffract.png" width="32%" alt="Disc Diffraction Studio"></a>
  <br>
  <a href="https://github.com/POPCORNBOOM/Discratcher"><img src="docs/images/community-discratcher.png" width="32%" alt="Discratcher"></a>&nbsp;
  <a href="https://github.com/drewmedina55-ux/HoloStudio3D"><img src="docs/images/community-holostudio3d.png" width="32%" alt="HoloStudio3D"></a>&nbsp;
  <a href="https://github.com/TNAUser/optical-litho"><img src="docs/images/community-optical-litho.png" width="32%" alt="optical-litho"></a>
  <br>
  <a href="https://github.com/r-value/RayInk"><img src="docs/images/community-rayink.png" width="32%" alt="RayInk"></a>
</p>

---

## Star History

<a href="https://www.star-history.com/?repos=jiafeimiao-k-cat%2Fdiscimagestudio&type=date&legend=top-left">
 <picture>
   <source media="(prefers-color-scheme: dark)" srcset="https://api.star-history.com/chart?repos=jiafeimiao-k-cat/discimagestudio&type=date&theme=dark&legend=top-left" />
   <source media="(prefers-color-scheme: light)" srcset="https://api.star-history.com/chart?repos=jiafeimiao-k-cat/discimagestudio&type=date&legend=top-left" />
   <img alt="Star History Chart" src="https://api.star-history.com/chart?repos=jiafeimiao-k-cat/discimagestudio&type=date&legend=top-left" />
 </picture>
</a>
