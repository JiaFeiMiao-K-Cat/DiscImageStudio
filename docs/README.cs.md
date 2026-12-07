<div align="center">

<p align="center">
  <a href="../README.md" title="简体中文" aria-label="简体中文">简</a> ·
  <a href="README.zh-TW.md" title="繁體中文" aria-label="繁體中文">繁</a> ·
  <a href="README.en.md" title="English" aria-label="English">EN</a> ·
  <a href="README.ja.md" title="日本語" aria-label="日本語">JA</a> ·
  <a href="README.tr.md" title="Türkçe" aria-label="Türkçe">TR</a> ·
  <a href="README.es.md" title="Español" aria-label="Español">ES</a> ·
  <strong title="Čeština" aria-label="Čeština">CS</strong> ·
  <a href="README.pt-BR.md" title="Português (Brasil)" aria-label="Português (Brasil)">PT</a>
</p>

![Banner](images/DiscImageStudio_Banner_2.png)

<h2>Všestranný nástroj pro generování a vypalování viditelných obrazů na optické disky</h2>

Disc Image Studio je multiplatformní nástroj pro generování a vypalování obrazů na povrch disků, který vám pomůže vypálit obrazy viditelné pouhým okem na kompatibilní DVD / CD / jednovrstvé Blu-ray disky.

![Verze .NET](https://img.shields.io/badge/.NET-10.0-512bd4?style=flat-square)
![Platforma](https://img.shields.io/badge/Platform-Windows%20%7C%20Linux%20%7C%20macOS-0078d6?style=flat-square)
![Jazyk](https://img.shields.io/badge/Language-C%23-68217A?style=flat-square)
![Velikost repozitáře](https://img.shields.io/github/repo-size/JiaFeiMiao-K-Cat/DiscImageStudio?style=flat-square&color=3cb371)
![Příspěvky vítány](https://img.shields.io/badge/PRs-Welcome-brightgreen?style=flat-square)
[![Licence: GPL-3.0-or-later](https://img.shields.io/badge/License-GPL--3.0--or--later-blue?style=flat-square)](../LICENSE)

<a href="https://trendshift.io/repositories/332271?utm_source=repository-badge&amp;utm_medium=badge&amp;utm_campaign=badge-repository-332271" target="_blank" rel="noopener noreferrer"><img src="https://trendshift.io/api/badge/repositories/332271" alt="JiaFeiMiao-K-Cat%2FDiscImageStudio | Trendshift" width="250" height="55"/></a>

<a href="https://discord.gg/rHkD2g7ufH"><img alt="Připojte se ke komunitě Disc Image Studio na Discordu" src="https://img.shields.io/badge/Join%20us%20on%20Discord-5865F2?style=for-the-badge&logo=discord&logoColor=white" height="40"></a>

</div>

> Český překlad README · [Originál](README.en.md). Podrobná dokumentace je dostupná v původních jazycích.

---

## Výsledky

<p align="center">
  <img src="images/case1.jpg" alt="Ukázka potisku disku" height="300">
  <a href="https://github.com/JiaFeiMiao-K-Cat/DiscImageStudio/issues/61"><img src="images/case-community-61.jpg" alt="Ukázka potisku disku od komunity (Issue #61)" height="300"></a>
  <img src="images/case2.jpg" alt="Ukázka potisku disku" height="300">
</p>

---

## Funkce

- **Kreslení na disk**: podpora CD, DVD a jednovrstvého Blu-ray.
- **Návrh disku**: importujte obrázky nebo SVG a rozmístěte je pomocí vrstev; změna měřítka, otáčení a efekty disku se skládají v reálném čase.
- **Ovládání tónu**: dithering, gama, jas a úrovně šedi dodají černobílým texturám světlo a stín fotografie.
- **Soubory na disku**: jeden disk může sloužit současně k ukládání dat i kresbě; data lze umístit na vnitřní nebo vnější okruh.
- **Barevná kresba**: textura disku a difrakce vytvářejí barevné vzory; barvy se mění podle úhlu pohledu.
- **Asistovaná kalibrace**: odhadněte vnitřní a vnější poloměr a rozteč stop z fotografií disku a opravte radiální zakřivení obrazu.
- **Obraz nebo přímé vypálení**: exportujte ISO, RAW nebo WAV+CUE, případně použijte vestavěné vypalování pro generování a zápis v jednom kroku.

---

## Rychlý start

### 1. Stažení a spuštění

Ve Windows 10 / 11 zvolte `win-x64.exe` (ARM64: `win-arm64.exe`) a spusťte jej dvojklikem. Balíčky vydání obsahují runtime .NET. [Stáhněte nejnovější verzi](https://github.com/JiaFeiMiao-K-Cat/DiscImageStudio/releases/latest)

### 2. Vytvoření projektu

Na domovské stránce zvolte CD, DVD nebo Blu-ray, určete umístění výstupu a pokračujte na stránku Návrh.

### 3. Kalibrace parametrů nebo výběr stávajících

Při prvním použití doporučujeme podle [tutoriálu kalibrace](CALIBRATION_TUTORIAL.en.md) vyfotografovat disk a zkalibrovat vnitřní a vnější poloměr a rozteč stop; můžete také zvolit vestavěnou předvolbu odpovídající disku.

### 4. Návrh, náhled a vypálení

Importujte obrázky a upravte tón; na stránce Náhled zkontrolujte výsledek a poté exportujte obraz nebo vypalte přímo.

Linux a macOS nabízejí experimentální verzi příkazové řádky; rozbalte ji a spusťte `./disc-image-studio --help`.

---

## Náhled rozhraní

<p align="center">
  <img src="images/ui-design.png" width="49%" alt="Návrh: vrstvy, plátno a tón">
  <img src="images/ui-export.png" width="49%" alt="Export: výstup obrazu nebo přímé vypálení">
</p>

---

## Podpora a poznámky

- **Média**: CD-R/RW, jednovrstvé DVD±R/RW a jednovrstvé BD-R/BD-RE (BD-RE bez náhradní oblasti).
- **Systém**: Windows 10 2004 nebo novější a Windows 11; experimentální verze příkazové řádky pro Linux a macOS.
- **Vypalování**: používá vestavěné Windows IMAPI2; nevyžaduje ovladače.
- **Vzhled**: výsledek je citlivý na světlo a úhel. Pokud vypálíte barevnou kresbu, budou se barvy na fotografiích lišit od náhledu na obrazovce.

---

## Referenční normy

Implementace a fyzikální modely Disc Image Studio vycházejí především z těchto specifikací:

| Médium | Norma a vydání | Rozsah použitý v tomto projektu |
| --- | --- | --- |
| CD-R | [ECMA-394, 1. vydání, prosinec 2010](https://ecma-international.org/publications-and-standards/standards/ecma-394/) — *Recordable Compact Disc Systems CD-R Multi-Speed* ([oficiální PDF](https://ecma-international.org/wp-content/uploads/ECMA-394_1st_edition_december_2010.pdf)) | Médium CD-R, vícerychlostní záznam a kompatibilita CD-DA; tento projekt generuje zvukové stopy CD-DA. |
| Společný formát DVD / DVD-ROM | [ECMA-267, 3. vydání, duben 2001](https://ecma-international.org/publications-and-standards/standards/ecma-267/) — *120 mm DVD – Read-only disk* ([oficiální PDF](https://ecma-international.org/wp-content/uploads/ECMA-267_3rd_edition_april_2001.pdf)) | Datové rámce DVD, ECC, kódování EFMPlus a převodní tabulky přílohy G; pro pravidla zapisovatelných médií se také odkazuje na ECMA-359. |
| DVD-R | [ECMA-359, 1. vydání, prosinec 2004](https://ecma-international.org/publications-and-standards/standards/ecma-359/) — *80 mm (1,46 Gbytes per side) and 120 mm (4,70 Gbytes per side) DVD Recordable Disk (DVD-R)* ([oficiální PDF](https://ecma-international.org/wp-content/uploads/ECMA-359_1st_edition_december_2004.pdf)) | Geometrie jednovrstvého DVD-R, sektory, oprava chyb a kódování; norma pokrývá jednostranná i oboustranná média. Oboustranné neznamená dvouvrstvé. |
| BD-R | [ISO/IEC 30190:2021, 3. vydání, leden 2021](https://www.iso.org/standard/80770.html) — Specifikace pro výměnu a ukládání informací na 120 mm jednovrstvých (25,0 GB) a dvouvrstvých (50,0 GB) zapisovatelných BD | Experimentální režim používá uspořádání stop a sektorů, opravu chyb a kódování pro jednovrstvé disky 25 GB. Dvouvrstvé disky nejsou aktuálně podporovány. |

Společné komponenty kódování CD také vycházejí z [ECMA-130, 2. vydání (CD-ROM, 1996)](https://ecma-international.org/publications-and-standards/standards/ecma-130/).

---

## Licence

Tento projekt je licencován pod [GNU GPL v3.0 nebo novější](../LICENSE) (`GPL-3.0-or-later`). Implementace prokládání CD obsahuje kód převzatý a upravený z projektu CDImage a celý projekt je distribuován pod kompatibilní licencí GPL. Distribuce binárek nebo upravených verzí vyžaduje dodržení požadavků na odpovídající zdrojový kód a dalších platných podmínek. Písma a komponenty třetích stran si zachovávají vlastní licence; viz [oznámení o licenci](../LICENSE-NOTICE.md) a [oznámení třetích stran](../THIRD-PARTY-NOTICES.txt).

## Poděkování

Děkujeme [projektu CDImage od arduinocelentano](https://github.com/arduinocelentano/cdimage), který ukázal, jak generováním zvukových stop CD vytvořit viditelné obrazy na povrchu disku. Implementace prokládání CD v tomto projektu byla převzata z jeho souvisejícího kódu a dále upravena; přístup ke kreslení na povrch CD byl také inspirován tímto projektem. Práce původního autora a přispěvatelů projektu CDImage poskytuje tomuto projektu důležitý základ.

Děkujeme r-value a přispěvatelům projektu RayInk za zveřejnění metody a implementace barevné difrakční kresby na Blu-ray. Barevný modul Blu-ray v Disc Image Studio vychází z inverzního výpočtu LDC/EDC, míchání ploch a ditheringu podle stop projektu RayInk a DVD RGBK vychází z jeho míchání ploch a výběru rámců. Původní autorská práva a podmínky MIT se distribuují s programem. [Projekt RayInk](https://github.com/r-value/RayInk)

[Oznámení třetích stran](../THIRD-PARTY-NOTICES.txt)

---

## Odvozené projekty komunity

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
   <img alt="Graf historie hvězd" src="https://api.star-history.com/chart?repos=jiafeimiao-k-cat/discimagestudio&type=date&legend=top-left" />
 </picture>
</a>
