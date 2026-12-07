<div align="center">

<p align="center">
  <a href="../README.md" title="简体中文" aria-label="简体中文">简</a> ·
  <strong title="繁體中文" aria-label="繁體中文">繁</strong> ·
  <a href="README.en.md" title="English" aria-label="English">EN</a> ·
  <a href="README.ja.md" title="日本語" aria-label="日本語">JA</a> ·
  <a href="README.tr.md" title="Türkçe" aria-label="Türkçe">TR</a> ·
  <a href="README.es.md" title="Español" aria-label="Español">ES</a> ·
  <a href="README.cs.md" title="Čeština" aria-label="Čeština">CS</a> ·
  <a href="README.pt-BR.md" title="Português (Brasil)" aria-label="Português (Brasil)">PT</a>
</p>

![Banner](images/DiscImageStudio_Banner_2.png)

<h2>全功能光碟表面可見圖像製作與燒錄工具</h2>

Disc Image Studio 是一個多平台的光碟表面圖像產生與燒錄工具，協助您使用任何燒錄光碟機，在相容的 DVD / CD / 單層藍光 光碟上燒錄出肉眼可見的圖像。

![.NET 版本](https://img.shields.io/badge/.NET-10.0-512bd4?style=flat-square)
![執行平台](https://img.shields.io/badge/Platform-Windows%20%7C%20Linux%20%7C%20macOS-0078d6?style=flat-square)
![開發語言](https://img.shields.io/badge/Language-C%23-68217A?style=flat-square)
![GitHub Repo size](https://img.shields.io/github/repo-size/JiaFeiMiao-K-Cat/DiscImageStudio?style=flat-square&color=3cb371)
![歡迎貢獻](https://img.shields.io/badge/PRs-Welcome-brightgreen?style=flat-square)
[![授權：GPL-3.0-or-later](https://img.shields.io/badge/License-GPL--3.0--or--later-blue?style=flat-square)](../LICENSE)

<a href="https://trendshift.io/repositories/332271?utm_source=repository-badge&amp;utm_medium=badge&amp;utm_campaign=badge-repository-332271" target="_blank" rel="noopener noreferrer"><img src="https://trendshift.io/api/badge/repositories/332271" alt="JiaFeiMiao-K-Cat%2FDiscImageStudio | Trendshift" width="250" height="55"/></a>

<a href="https://discord.gg/rHkD2g7ufH"><img alt="加入 Disc Image Studio 的 Discord 社群" src="https://img.shields.io/badge/Join%20us%20on%20Discord-5865F2?style=for-the-badge&logo=discord&logoColor=white" height="40"></a>

</div>

---

## 效果預覽

<p align="center">
  <img src="images/case1.jpg" alt="碟面效果範例" height="300">
  <a href="https://github.com/JiaFeiMiao-K-Cat/DiscImageStudio/issues/61"><img src="images/case-community-61.jpg" alt="社群提供的碟面效果範例（Issue #61）" height="300"></a>
  <img src="images/case2.jpg" alt="碟面效果範例" height="300">
</p>

---

## 功能

- **燒錄圖案**：涵蓋 CD / DVD / 單層藍光三種碟片。
- **碟面設計**：匯入圖片或 SVG，以圖層排版；縮放、旋轉與碟面效果即時合成。
- **影調控制**：抖動、Gamma、亮度與灰階級數，讓黑白紋理呈現相片的明暗層次。
- **隨碟檔案**：同一張碟可同時儲存資料與燒錄圖案，並可指定資料存放於內圈或外圈位置。
- **彩色繪圖**：藉助碟面紋理與繞射產生彩色圖案；顏色會隨觀看角度變化。
- **輔助校準**：用碟面相片估計內外半徑與軌距，智慧修正圖案的徑向彎曲。
- **映像或直接燒錄**：匯出 ISO、RAW、WAV+CUE，或使用內建燒錄功能邊產生邊寫入。

---

## 快速開始

### 1. 下載並執行

Windows 10 / 11 請選擇 `win-x64.exe`（ARM64 選 `win-arm64.exe`），雙擊執行。發布套件已內含執行階段。[下載最新版本](https://github.com/JiaFeiMiao-K-Cat/DiscImageStudio/releases/latest)

### 2. 新增專案

在首頁選擇 CD、DVD 或藍光，指定輸出位置，然後進入設計頁。

### 3. 校準參數或選擇現有參數

首次使用建議依[校準教學](CALIBRATION_TUTORIAL.md)拍攝碟面相片，校準內外半徑與軌距；也可以直接選擇與碟片相符的內建預設。

### 4. 設計、預覽、燒錄

匯入圖片、調整影調；在預覽頁確認效果後匯出映像，或直接燒錄。

Linux 與 macOS 提供實驗性命令列版，解壓縮後執行 `./disc-image-studio --help`。

---

## 介面預覽

<p align="center">
  <img src="images/ui-design.png" width="49%" alt="設計頁：圖層、畫布與影調">
  <img src="images/ui-export.png" width="49%" alt="匯出頁：輸出映像或直接燒錄">
</p>

---

## 支援與說明

- **碟片類型**：CD-R/RW、單層 DVD±R/RW、單層 BD-R/BD-RE（BD-RE 需無備用區）。
- **系統**：Windows 10 2004 以上、Windows 11；Linux 與 macOS 提供實驗性命令列版。
- **燒錄**：使用 Windows 內建的 IMAPI2，無須安裝驅動程式。
- **觀賞**：成像效果對光線與角度敏感。若您選擇燒錄彩色圖案，實拍顏色會與螢幕預覽不同。

---

## 參考標準

Disc Image Studio 的實作與物理模型主要參考以下規範：

| 媒體 | 標準與版本 | 本專案採用的範圍 |
| --- | --- | --- |
| CD-R | [ECMA-394，第 1 版，2010 年 12 月](https://ecma-international.org/publications-and-standards/standards/ecma-394/) — *Recordable Compact Disc Systems CD-R Multi-Speed*（[官方 PDF](https://ecma-international.org/wp-content/uploads/ECMA-394_1st_edition_december_2010.pdf)） | CD-R 媒體、多速錄製及 CD-DA 相容關係；本專案產生 CD-DA 音軌。 |
| DVD 共通格式 / DVD-ROM | [ECMA-267，第 3 版，2001 年 4 月](https://ecma-international.org/publications-and-standards/standards/ecma-267/) — *120 mm DVD – Read-only disk*（[官方 PDF](https://ecma-international.org/wp-content/uploads/ECMA-267_3rd_edition_april_2001.pdf)） | DVD 資料框、ECC、EFMPlus 編碼及附錄 G 轉換表；可錄式光碟的媒體規則另參考 ECMA-359。 |
| DVD-R | [ECMA-359，第 1 版，2004 年 12 月](https://ecma-international.org/publications-and-standards/standards/ecma-359/) — *80 mm (1,46 Gbytes per side) and 120 mm (4,70 Gbytes per side) DVD Recordable Disk (DVD-R)*（[官方 PDF](https://ecma-international.org/wp-content/uploads/ECMA-359_1st_edition_december_2004.pdf)） | 單層 DVD-R 的幾何、磁區、錯誤更正與編碼；標準包含單面及雙面媒體，雙面不等於雙層。 |
| BD-R | [ISO/IEC 30190:2021，第 3 版，2021 年 1 月](https://www.iso.org/standard/80770.html) — 120 mm 單層（25.0 GB）及雙層（50.0 GB）可錄式 BD 的資訊交換與儲存規範 | 實驗模式採用單層 25 GB 的軌道、磁區配置、錯誤更正與編碼；目前不支援雙層光碟。 |

CD 共通編碼部分也參考了 [ECMA-130，第 2 版（CD-ROM，1996）](https://ecma-international.org/publications-and-standards/standards/ecma-130/)。

---

## 授權條款

本專案採用 [GNU GPL v3.0 or later](../LICENSE)（`GPL-3.0-or-later`）。CD 交錯實作包含從 CDImage 移植並修改的程式碼，整體散佈沿用相容的 GPL 授權；散佈二進位檔或修改版本時，須遵守提供對應原始碼等要求。第三方字型與元件依循各自的授權條款，詳見[授權說明](../LICENSE-NOTICE.md)與[第三方聲明](../THIRD-PARTY-NOTICES.txt)。

## 致謝

感謝 [arduinocelentano 的 CDImage 專案](https://github.com/arduinocelentano/cdimage)，它展示了透過產生 CD 音軌，在碟面形成可見圖像的方法。本專案的 CD 交錯實作由其相關程式碼移植並持續修改，CD 碟面繪圖的構想也受到其啟發。CDImage 原作者及貢獻者的工作，為本專案提供了重要基礎。

感謝 r-value 和 RayInk 的貢獻者公開藍光彩色繞射繪圖的方法與實作。Disc Image Studio 的藍光彩色模組借鑑了 RayInk 的 LDC/EDC 逆算、面積混色與軌道抖動分配，DVD RGBK 借鑑了它的面積混色與幀分配實作。原作者的著作權與 MIT 條款隨程式散布。[RayInk 專案](https://github.com/r-value/RayInk)

[第三方聲明](../THIRD-PARTY-NOTICES.txt)

---

## 社群衍生專案

<p align="center">
  <a href="https://github.com/Ashley-QwQ/disc-probe"><img src="images/community-disc-probe.png" width="32%" alt="disc-probe"></a>&nbsp;
  <a href="https://github.com/Neo-626/DiscColorStudio"><img src="images/community-disc-color.png" width="32%" alt="Disc Color Studio"></a>&nbsp;
  <a href="https://github.com/Neo-626/DiscDiffractStudio"><img src="images/community-disc-diffract.png" width="32%" alt="Disc Diffraction Studio"></a>
  <br>
  <a href="https://github.com/POPCORNBOOM/Discratcher"><img src="images/community-discratcher.png" width="32%" alt="Discratcher"></a>&nbsp;
  <a href="https://github.com/drewmedina55-ux/HoloStudio3D"><img src="images/community-holostudio3d.png" width="32%" alt="HoloStudio3D"></a>&nbsp;
  <a href="https://github.com/TNAUser/optical-litho"><img src="images/community-optical-litho.png" width="32%" alt="optical-litho"></a>
  <br>
  <a href="https://github.com/r-value/RayInk"><img src="images/community-rayink.png" width="32%" alt="RayInk"></a>
</p>

---

## Star History

<a href="https://www.star-history.com/?repos=jiafeimiao-k-cat%2Fdiscimagestudio&type=date&legend=top-left">
 <picture>
   <source media="(prefers-color-scheme: dark)" srcset="https://api.star-history.com/chart?repos=jiafeimiao-k-cat/discimagestudio&type=date&theme=dark&legend=top-left" />
   <source media="(prefers-color-scheme: light)" srcset="https://api.star-history.com/chart?repos=jiafeimiao-k-cat/discimagestudio&type=date&theme=light&legend=top-left" />
   <img alt="Star History Chart" src="https://api.star-history.com/chart?repos=jiafeimiao-k-cat/discimagestudio&type=date&legend=top-left" />
 </picture>
</a>
