<div align="center">

<p align="center">
  <a href="../README.md" title="简体中文" aria-label="简体中文">简</a> ·
  <a href="README.zh-TW.md" title="繁體中文" aria-label="繁體中文">繁</a> ·
  <a href="README.en.md" title="English" aria-label="English">EN</a> ·
  <strong title="日本語" aria-label="日本語">JA</strong> ·
  <a href="README.tr.md" title="Türkçe" aria-label="Türkçe">TR</a> ·
  <a href="README.es.md" title="Español" aria-label="Español">ES</a> ·
  <a href="README.cs.md" title="Čeština" aria-label="Čeština">CS</a> ·
  <a href="README.pt-BR.md" title="Português (Brasil)" aria-label="Português (Brasil)">PT</a>
</p>

![Banner](images/DiscImageStudio_Banner_2.png)

<h2>光ディスクの記録面に可視画像を生成・書き込みするオールインワンツール</h2>

Disc Image Studio は、対応する DVD / CD / 単層 Blu-ray ディスクの記録面に肉眼で見える画像を刻むための、マルチプラットフォーム対応のディスク記録面画像生成・書き込みツールです。

![.NET バージョン](https://img.shields.io/badge/.NET-10.0-512bd4?style=flat-square)
![対応プラットフォーム](https://img.shields.io/badge/Platform-Windows%20%7C%20Linux%20%7C%20macOS-0078d6?style=flat-square)
![開発言語](https://img.shields.io/badge/Language-C%23-68217A?style=flat-square)
![GitHub リポジトリサイズ](https://img.shields.io/github/repo-size/JiaFeiMiao-K-Cat/DiscImageStudio?style=flat-square&color=3cb371)
![コントリビューション歓迎](https://img.shields.io/badge/PRs-Welcome-brightgreen?style=flat-square)
[![ライセンス：GPL-3.0-or-later](https://img.shields.io/badge/License-GPL--3.0--or--later-blue?style=flat-square)](../LICENSE)

<a href="https://trendshift.io/repositories/332271?utm_source=repository-badge&amp;utm_medium=badge&amp;utm_campaign=badge-repository-332271" target="_blank" rel="noopener noreferrer"><img src="https://trendshift.io/api/badge/repositories/332271" alt="JiaFeiMiao-K-Cat%2FDiscImageStudio | Trendshift" width="250" height="55"/></a>

<a href="https://discord.gg/rHkD2g7ufH"><img alt="Disc Image Studio の Discord コミュニティに参加" src="https://img.shields.io/badge/Join%20us%20on%20Discord-5865F2?style=for-the-badge&logo=discord&logoColor=white" height="40"></a>

</div>

---

## 作例

<p align="center">
  <img src="images/case1.jpg" alt="盤面の作例" height="300">
  <a href="https://github.com/JiaFeiMiao-K-Cat/DiscImageStudio/issues/61"><img src="images/case-community-61.jpg" alt="コミュニティ提供の盤面作例（Issue #61）" height="300"></a>
  <img src="images/case2.jpg" alt="盤面の作例" height="300">
</p>

---

## 機能

- **ディスクへの描画**：CD / DVD / 単層 Blu-ray の 3 種類に対応します。
- **ディスクデザイン**：画像または SVG を読み込み、レイヤーでレイアウト。拡大縮小・回転・ディスク効果をリアルタイムに合成します。
- **トーン調整**：ディザリング、ガンマ、明るさ、階調レベルで、白黒テクスチャに写真のような明暗を表現します。
- **ディスク同梱ファイル**：1 枚のディスクにデータと描画を同時に記録でき、データを内周または外周に配置できます。
- **カラー描画**：ディスクのテクスチャと回折によりカラー模様を生成します。色は見る角度によって変化します。
- **補助キャリブレーション**：ディスクの写真から内外半径とトラックピッチを見積もり、模様の半径方向のゆがみを補正します。
- **イメージ作成または直接書き込み**：ISO、RAW、WAV+CUE をエクスポートするか、内蔵の書き込み機能で生成しながら書き込みます。

---

## クイックスタート

### 1. ダウンロードして実行

Windows 10 / 11 では `win-x64.exe`（ARM64 は `win-arm64.exe`）を選び、ダブルクリックして実行します。リリースパッケージにはランタイムが同梱されています。[最新バージョンをダウンロード](https://github.com/JiaFeiMiao-K-Cat/DiscImageStudio/releases/latest)

### 2. プロジェクトを作成

ホームで CD、DVD、Blu-ray のいずれかを選び、出力先を指定してデザインページへ進みます。

### 3. パラメーターをキャリブレーションするか既存のパラメーターを選択

初めて使用する場合は、[キャリブレーションのチュートリアル](CALIBRATION_TUTORIAL.en.md)に従ってディスクを撮影し、内外半径とトラックピッチをキャリブレーションすることをおすすめします。ディスクに合った内蔵プリセットを選ぶこともできます。

### 4. デザイン、プレビュー、書き込み

画像を読み込んでトーンを調整し、プレビューページで確認してからイメージをエクスポートするか、直接書き込みます。

Linux と macOS では実験的なコマンドライン版を提供しています。展開して `./disc-image-studio --help` を実行してください。

---

## 画面プレビュー

<p align="center">
  <img src="images/ui-design.png" width="49%" alt="デザインページ：レイヤー、キャンバス、トーン">
  <img src="images/ui-export.png" width="49%" alt="エクスポートページ：イメージ出力または直接書き込み">
</p>

---

## サポートと注意事項

- **メディア**：CD-R/RW、片面一層 DVD±R/RW、片面一層 BD-R/BD-RE（BD-RE はスペア領域のないもの）。
- **システム**：Windows 10 2004 以降、Windows 11。Linux と macOS は実験的なコマンドライン版を提供します。
- **書き込み**：Windows 標準の IMAPI2 を使用するため、ドライバーのインストールは不要です。
- **見え方**：仕上がりは光の当たり方や角度に敏感です。カラー模様を書き込んだ場合、実物の色は画面のプレビューと異なります。

---

## 参考規格

Disc Image Studio の実装と物理モデルは、主に以下の規格を参考にしています：

| メディア | 規格と版 | 本プロジェクトで採用している範囲 |
| --- | --- | --- |
| CD-R | [ECMA-394、第 1 版、2010 年 12 月](https://ecma-international.org/publications-and-standards/standards/ecma-394/) — *Recordable Compact Disc Systems CD-R Multi-Speed*（[公式 PDF](https://ecma-international.org/wp-content/uploads/ECMA-394_1st_edition_december_2010.pdf)） | CD-R メディア、マルチスピード記録および CD-DA との互換関係。本プロジェクトは CD-DA 音声トラックを生成します。 |
| DVD 共通フォーマット / DVD-ROM | [ECMA-267、第 3 版、2001 年 4 月](https://ecma-international.org/publications-and-standards/standards/ecma-267/) — *120 mm DVD – Read-only disk*（[公式 PDF](https://ecma-international.org/wp-content/uploads/ECMA-267_3rd_edition_april_2001.pdf)） | DVD のデータフレーム、ECC、EFMPlus エンコードおよび附属書 G の変換テーブル。記録型ディスクのメディア規則は別途 ECMA-359 を参照しています。 |
| DVD-R | [ECMA-359、第 1 版、2004 年 12 月](https://ecma-international.org/publications-and-standards/standards/ecma-359/) — *80 mm (1,46 Gbytes per side) and 120 mm (4,70 Gbytes per side) DVD Recordable Disk (DVD-R)*（[公式 PDF](https://ecma-international.org/wp-content/uploads/ECMA-359_1st_edition_december_2004.pdf)） | 片面一層 DVD-R のジオメトリ、セクター、誤り訂正とエンコード。規格は片面および両面メディアを含みますが、両面は二層を意味しません。 |
| BD-R | [ISO/IEC 30190:2021、第 3 版、2021 年 1 月](https://www.iso.org/standard/80770.html) — 120 mm 一層（25.0 GB）および二層（50.0 GB）記録型 BD の情報交換と記録の規格 | 実験モードでは一層 25 GB のトラック、セクター配置、誤り訂正とエンコードを採用しています。現在、二層ディスクには対応していません。 |

CD の共通エンコード部分については、[ECMA-130、第 2 版（CD-ROM、1996）](https://ecma-international.org/publications-and-standards/standards/ecma-130/)も参考にしています。

---

## ライセンス

本プロジェクトは [GNU GPL v3.0 or later](../LICENSE)（`GPL-3.0-or-later`）の下で公開されています。CD インターリーブの実装には CDImage から移植・改変したコードが含まれており、全体として互換性のある GPL ライセンスで配布されます。バイナリや改変版を配布する際は、対応するソースコードの提供などの要件を遵守する必要があります。サードパーティのフォントとコンポーネントはそれぞれのライセンスに従います。詳しくは[ライセンスに関する説明](../LICENSE-NOTICE.md)および[サードパーティに関する表示](../THIRD-PARTY-NOTICES.txt)をご覧ください。

## 謝辞

[arduinocelentano 氏の CDImage プロジェクト](https://github.com/arduinocelentano/cdimage)に感謝します。このプロジェクトは、CD 音声トラックを生成してディスクの記録面に可視画像を形成する方法を示しました。本プロジェクトの CD インターリーブ実装はその関連コードから移植し、さらに改変したものであり、CD の記録面に描画するという発想もそこから着想を得ています。CDImage の原作者およびコントリビューターの皆さまの成果は、本プロジェクトの重要な基盤となっています。

Blu-ray のカラー回折描画の方法と実装を公開してくださった r-value 氏と RayInk のコントリビューターの皆さまに感謝します。Disc Image Studio の Blu-ray カラーモジュールは、RayInk の LDC/EDC 逆算、面積混色、トラックベースのディザリングを参考にしており、DVD RGBK は面積混色とフレーム割り当ての実装を参考にしています。原作者の著作権と MIT 条項はプログラムとともに配布されます。[RayInk プロジェクト](https://github.com/r-value/RayInk)

[サードパーティに関する表示](../THIRD-PARTY-NOTICES.txt)

---

## コミュニティの派生プロジェクト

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
