<div align="center">

<p align="center">
  <a href="../README.md" title="简体中文" aria-label="简体中文">简</a> ·
  <a href="README.zh-TW.md" title="繁體中文" aria-label="繁體中文">繁</a> ·
  <strong title="English" aria-label="English">EN</strong> ·
  <a href="README.ja.md" title="日本語" aria-label="日本語">JA</a> ·
  <a href="README.tr.md" title="Türkçe" aria-label="Türkçe">TR</a> ·
  <a href="README.es.md" title="Español" aria-label="Español">ES</a> ·
  <a href="README.cs.md" title="Čeština" aria-label="Čeština">CS</a> ·
  <a href="README.pt-BR.md" title="Português (Brasil)" aria-label="Português (Brasil)">PT</a>
</p>

![Banner](images/DiscImageStudio_Banner_2.png)

<h2>An all-in-one tool for generating and burning visible images onto optical discs</h2>

Disc Image Studio is a multi-platform disc-surface image generation and burning tool that helps you etch images visible to the naked eye onto compatible DVD / CD / single-layer Blu-ray discs.

![.NET version](https://img.shields.io/badge/.NET-10.0-512bd4?style=flat-square)
![Platform](https://img.shields.io/badge/Platform-Windows%20%7C%20Linux%20%7C%20macOS-0078d6?style=flat-square)
![Language](https://img.shields.io/badge/Language-C%23-68217A?style=flat-square)
![GitHub Repo size](https://img.shields.io/github/repo-size/JiaFeiMiao-K-Cat/DiscImageStudio?style=flat-square&color=3cb371)
![Contributions welcome](https://img.shields.io/badge/PRs-Welcome-brightgreen?style=flat-square)
[![License: GPL-3.0-or-later](https://img.shields.io/badge/License-GPL--3.0--or--later-blue?style=flat-square)](../LICENSE)

<a href="https://trendshift.io/repositories/332271?utm_source=repository-badge&amp;utm_medium=badge&amp;utm_campaign=badge-repository-332271" target="_blank" rel="noopener noreferrer"><img src="https://trendshift.io/api/badge/repositories/332271" alt="JiaFeiMiao-K-Cat%2FDiscImageStudio | Trendshift" width="250" height="55"/></a>

<a href="https://discord.gg/rHkD2g7ufH"><img alt="Join the Disc Image Studio Discord community" src="https://img.shields.io/badge/Join%20us%20on%20Discord-5865F2?style=for-the-badge&logo=discord&logoColor=white" height="40"></a>

</div>

---

## Results

<p align="center">
  <img src="images/case1.jpg" alt="Disc artwork example" height="300">
  <a href="https://github.com/JiaFeiMiao-K-Cat/DiscImageStudio/issues/61"><img src="images/case-community-61.jpg" alt="Community artwork example (Issue #61)" height="300"></a>
  <img src="images/case2.jpg" alt="Disc artwork example" height="300">
</p>

---

## Features

- **Disc artwork**: Covers CD, DVD, and single-layer Blu-ray.
- **Disc design**: Import images or SVG and arrange them with layers; scaling, rotation, and disc effects composite in real time.
- **Tone control**: Dithering, gamma, brightness, and grayscale levels give black-and-white textures the light and shadow of a photograph.
- **Files on disc**: Use one disc for both data and artwork, with the data placed on the inner or outer ring.
- **Color artwork**: Disc texture and diffraction produce color patterns; the colors change with the viewing angle.
- **Assisted calibration**: Estimate the inner and outer radii and track pitch from disc photos, and correct radial distortion of the artwork.
- **Image or direct burn**: Export ISO, RAW, or WAV+CUE, or use the built-in burner to generate and write in one pass.

---

## Quick Start

### 1. Download and Run

On Windows 10 / 11, choose `win-x64.exe` (ARM64: `win-arm64.exe`) and double-click it. Release packages include the runtime. [Download the latest release](https://github.com/JiaFeiMiao-K-Cat/DiscImageStudio/releases/latest)

### 2. Create a Project

Choose CD, DVD, or Blu-ray on the home page, specify an output location, and continue to the Design page.

### 3. Calibrate Parameters or Pick a Preset

For first use, follow the [calibration tutorial](CALIBRATION_TUTORIAL.en.md) to photograph the disc and calibrate its inner and outer radii and track pitch; you can also select a built-in preset that matches your disc.

### 4. Design, Preview, Burn

Import images and adjust the tone; check the result on the Preview page, then export an image or burn directly.

Linux and macOS offer an experimental command-line version; extract it and run `./disc-image-studio --help`.

---

## Interface Preview

<p align="center">
  <img src="images/ui-design.png" width="49%" alt="Design page: layers, canvas, and tone">
  <img src="images/ui-export.png" width="49%" alt="Export page: output an image or burn directly">
</p>

---

## Support and Notes

- **Media**: CD-R/RW, single-layer DVD±R/RW, and single-layer BD-R/BD-RE (BD-RE must have no spare area).
- **System**: Windows 10 2004 or later and Windows 11; experimental command-line builds for Linux and macOS.
- **Burning**: Uses Windows' built-in IMAPI2; no drivers required.
- **Viewing**: The result is sensitive to light and angle. If you burn color artwork, the colors in photos will differ from the on-screen preview.

---

## Reference Standards

Disc Image Studio’s implementation and physical models primarily reference the following specifications:

| Media | Standard and edition | Scope used by this project |
| --- | --- | --- |
| CD-R | [ECMA-394, 1st edition, December 2010](https://ecma-international.org/publications-and-standards/standards/ecma-394/) — *Recordable Compact Disc Systems CD-R Multi-Speed* ([official PDF](https://ecma-international.org/wp-content/uploads/ECMA-394_1st_edition_december_2010.pdf)) | CD-R media, multi-speed recording, and CD-DA compatibility; this project generates CD-DA audio tracks. |
| DVD common format / DVD-ROM | [ECMA-267, 3rd edition, April 2001](https://ecma-international.org/publications-and-standards/standards/ecma-267/) — *120 mm DVD – Read-only disk* ([official PDF](https://ecma-international.org/wp-content/uploads/ECMA-267_3rd_edition_april_2001.pdf)) | DVD data frames, ECC, EFMPlus encoding, and the Annex G conversion tables; ECMA-359 is also referenced for recordable-media rules. |
| DVD-R | [ECMA-359, 1st edition, December 2004](https://ecma-international.org/publications-and-standards/standards/ecma-359/) — *80 mm (1,46 Gbytes per side) and 120 mm (4,70 Gbytes per side) DVD Recordable Disk (DVD-R)* ([official PDF](https://ecma-international.org/wp-content/uploads/ECMA-359_1st_edition_december_2004.pdf)) | Single-layer DVD-R geometry, sectors, error correction, and encoding; the standard covers single-sided and double-sided media. Double-sided does not mean dual-layer. |
| BD-R | [ISO/IEC 30190:2021, 3rd edition, January 2021](https://www.iso.org/standard/80770.html) — Specification for information interchange and storage on 120 mm single-layer (25.0 GB) and dual-layer (50.0 GB) recordable BD | The experimental mode uses the track and sector layout, error correction, and encoding for single-layer 25 GB discs. Dual-layer discs are not currently supported. |

The common CD encoding components also reference [ECMA-130, 2nd edition (CD-ROM, 1996)](https://ecma-international.org/publications-and-standards/standards/ecma-130/).

---

## License

This project is licensed under [GNU GPL v3.0 or later](../LICENSE) (`GPL-3.0-or-later`). The CD interleaving implementation includes code ported and modified from CDImage, and the project as a whole is distributed under a compatible GPL license. Distributing binaries or modified versions requires compliance with the corresponding-source and other applicable requirements. Third-party fonts and components retain their own licenses; see the [license notice](../LICENSE-NOTICE.md) and [third-party notices](../THIRD-PARTY-NOTICES.txt).

## Acknowledgments

Thanks to [arduinocelentano’s CDImage project](https://github.com/arduinocelentano/cdimage), which demonstrated how to create visible images on a disc surface by generating CD audio tracks. This project’s CD interleaving implementation was ported from its related code and further modified, and the approach to drawing on CD surfaces was also inspired by it. The work of CDImage’s original author and contributors provides an important foundation for this project.

Thanks to r-value and the RayInk contributors for sharing their method and implementation for color diffraction artwork on Blu-ray. Disc Image Studio adapts RayInk’s inverse LDC/EDC construction, area mixing, and track-based dithering for Blu-ray, as well as its area mixing and frame selection for DVD RGBK. The original copyright and MIT terms ship with the program. [RayInk project](https://github.com/r-value/RayInk)

[Third-party notices](../THIRD-PARTY-NOTICES.txt)

---

## Community Projects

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
