<div align="center">

<p align="center">
  <a href="../README.md" title="简体中文" aria-label="简体中文">简</a> ·
  <a href="README.zh-TW.md" title="繁體中文" aria-label="繁體中文">繁</a> ·
  <a href="README.en.md" title="English" aria-label="English">EN</a> ·
  <a href="README.ja.md" title="日本語" aria-label="日本語">JA</a> ·
  <strong title="Türkçe" aria-label="Türkçe">TR</strong> ·
  <a href="README.es.md" title="Español" aria-label="Español">ES</a> ·
  <a href="README.cs.md" title="Čeština" aria-label="Čeština">CS</a> ·
  <a href="README.pt-BR.md" title="Português (Brasil)" aria-label="Português (Brasil)">PT</a>
</p>

![Banner](images/DiscImageStudio_Banner_2.png)

<h2>Optik disklere görünür görüntüler oluşturmak ve yazmak için hepsi bir arada araç</h2>

Disc Image Studio, uyumlu DVD / CD / tek katmanlı Blu-ray diskler üzerine çıplak gözle görülebilen görüntüler işlemenize yardımcı olan, çok platformlu bir disk yüzeyi görüntüsü oluşturma ve yazma aracıdır.

![.NET version](https://img.shields.io/badge/.NET-10.0-512bd4?style=flat-square)
![Platform](https://img.shields.io/badge/Platform-Windows%20%7C%20Linux%20%7C%20macOS-0078d6?style=flat-square)
![Language](https://img.shields.io/badge/Language-C%23-68217A?style=flat-square)
![GitHub Repo size](https://img.shields.io/github/repo-size/JiaFeiMiao-K-Cat/DiscImageStudio?style=flat-square&color=3cb371)
![Contributions welcome](https://img.shields.io/badge/PRs-Welcome-brightgreen?style=flat-square)
[![License: GPL-3.0-or-later](https://img.shields.io/badge/License-GPL--3.0--or--later-blue?style=flat-square)](../LICENSE)

<a href="https://trendshift.io/repositories/332271?utm_source=repository-badge&amp;utm_medium=badge&amp;utm_campaign=badge-repository-332271" target="_blank" rel="noopener noreferrer"><img src="https://trendshift.io/api/badge/repositories/332271" alt="JiaFeiMiao-K-Cat%2FDiscImageStudio | Trendshift" width="250" height="55"/></a>

<a href="https://discord.gg/rHkD2g7ufH"><img alt="Disc Image Studio Discord topluluğuna katılın" src="https://img.shields.io/badge/Join%20us%20on%20Discord-5865F2?style=for-the-badge&logo=discord&logoColor=white" height="40"></a>

</div>

---

## Sonuçlar

<p align="center">
  <img src="images/case1.jpg" alt="Disk yüzeyi örneği" height="300">
  <a href="https://github.com/JiaFeiMiao-K-Cat/DiscImageStudio/issues/61"><img src="images/case-community-61.jpg" alt="Topluluk tarafından sağlanan disk yüzeyi örneği (Issue #61)" height="300"></a>
  <img src="images/case2.jpg" alt="Disk yüzeyi örneği" height="300">
</p>

---

## Özellikler

- **Diske desen yazma**: CD / DVD / tek katmanlı Blu-ray olmak üzere üç disk türünü kapsar.
- **Disk tasarımı**: Görsel veya SVG içe aktarın, katmanlarla düzenleyin; ölçekleme, döndürme ve disk efektleri gerçek zamanlı olarak birleştirilir.
- **Ton kontrolü**: Sarsıntı (dithering), gama, parlaklık ve gri ton düzeyleriyle siyah-beyaz dokulara fotoğrafik bir ışık-gölge derinliği kazandırın.
- **Diskte dosyalar**: Tek bir diskte hem veri hem de desen saklanabilir; veriler iç veya dış halkaya yerleştirilebilir.
- **Renkli çizim**: Disk dokusu ve kırınım ile renkli desenler oluşturun; renkler bakış açısına göre değişir.
- **Destekli kalibrasyon**: Disk fotoğraflarından iç ve dış yarıçapı ve iz aralığını tahmin edin, desenin radyal eğriliğini düzeltin.
- **İmaj veya doğrudan yazma**: ISO, RAW, WAV+CUE dışa aktarın veya dahili yazma özelliğiyle oluştururken yazın.

---

## Hızlı Başlangıç

### 1. İndirin ve çalıştırın

Windows 10 / 11 için `win-x64.exe` (ARM64 için `win-arm64.exe`) seçip çift tıklayarak çalıştırın. Sürüm paketleri çalışma zamanını içerir. [En son sürümü indirin](https://github.com/JiaFeiMiao-K-Cat/DiscImageStudio/releases/latest)

### 2. Proje oluşturun

Ana sayfada CD, DVD veya Blu-ray seçin, çıktı konumunu belirleyin ve tasarım sayfasına geçin.

### 3. Parametreleri kalibre edin veya mevcut parametreleri seçin

İlk kullanımda [kalibrasyon öğreticisini](CALIBRATION_TUTORIAL.en.md) izleyerek disk fotoğrafı çekmeniz ve iç/dış yarıçap ile iz aralığını kalibre etmeniz önerilir; diskinize uyan yerleşik bir ön ayar da seçebilirsiniz.

### 4. Tasarlayın, önizleyin, yazın

Görseli içe aktarıp tonu ayarlayın; önizleme sayfasında kontrol ettikten sonra imajı dışa aktarın veya doğrudan yazın.

Linux ve macOS için deneysel komut satırı sürümü sunulur; arşivi çıkarıp `./disc-image-studio --help` komutunu çalıştırın.

---

## Arayüz Önizlemesi

<p align="center">
  <img src="images/ui-design.png" width="49%" alt="Tasarım sayfası: katmanlar, tuval ve ton">
  <img src="images/ui-export.png" width="49%" alt="Dışa aktarma sayfası: imaj çıktısı veya doğrudan yazma">
</p>

---

## Destek ve Notlar

- **Medya**: CD-R/RW, tek katmanlı DVD±R/RW, tek katmanlı BD-R/BD-RE (BD-RE yedek alan içermemelidir).
- **Sistem**: Windows 10 2004 ve üzeri, Windows 11; Linux ve macOS için deneysel komut satırı sürümü.
- **Yazma**: Windows'un yerleşik IMAPI2 altyapısını kullanır; sürücü kurulumu gerekmez.
- **Görünüm**: Sonuç ışığa ve açıya duyarlıdır. Renkli desen yazmayı seçerseniz, fotoğraftaki renkler ekran önizlemesinden farklı olacaktır.

---

## Referans Standartlar

Disc Image Studio'nun uygulaması ve fiziksel modelleri öncelikli olarak şu teknik şartnameleri referans alır:

| Medya | Standart ve Sürüm | Bu Proje Tarafından Kullanılan Kapsam |
| --- | --- | --- |
| CD-R | [ECMA-394, 1. baskı, Aralık 2010](https://ecma-international.org/publications-and-standards/standards/ecma-394/) — *Recordable Compact Disc Systems CD-R Multi-Speed* ([resmi PDF](https://ecma-international.org/wp-content/uploads/ECMA-394_1st_edition_december_2010.pdf)) | CD-R medyası, çoklu hızda yazma ve CD-DA uyumluluğu; bu proje CD-DA ses izleri üretir. |
| DVD ortak biçimi / DVD-ROM | [ECMA-267, 3. baskı, Nisan 2001](https://ecma-international.org/publications-and-standards/standards/ecma-267/) — *120 mm DVD – Read-only disk* ([resmi PDF](https://ecma-international.org/wp-content/uploads/ECMA-267_3rd_edition_april_2001.pdf)) | DVD veri çerçeveleri, ECC, EFMPlus kodlama ve Ek G dönüşüm tabloları; kaydedilebilir medya kuralları için ECMA-359 da referans alınır. |
| DVD-R | [ECMA-359, 1. baskı, Aralık 2004](https://ecma-international.org/publications-and-standards/standards/ecma-359/) — *80 mm (taraf başına 1,46 Gbayt) ve 120 mm (taraf başına 4,70 Gbayt) DVD Kaydedilebilir Disk (DVD-R)* ([resmi PDF](https://ecma-international.org/wp-content/uploads/ECMA-359_1st_edition_december_2004.pdf)) | Tek katmanlı DVD-R geometrisi, sektörler, hata düzeltme ve kodlama; standart tek taraflı ve çift taraflı medyaları kapsar (çift taraflı çift katmanlı anlamına gelmez). |
| BD-R | [ISO/IEC 30190:2021, 3. baskı, Ocak 2021](https://www.iso.org/standard/80770.html) — 120 mm tek katmanlı (25,0 GB) ve çift katmanlı (50,0 GB) kaydedilebilir BD üzerinde bilgi değişimi ve depolama şartnamesi | Deneysel mod; tek katmanlı 25 GB diskler için iz ve sektör düzenini, hata düzeltmeyi ve kodlamayı kullanır. Çift katmanlı diskler şu anda desteklenmemektedir. |

Ortak CD kodlama bileşenleri ayrıca [ECMA-130, 2. baskı (CD-ROM, 1996)](https://ecma-international.org/publications-and-standards/standards/ecma-130/) standardını referans alır.

---

## Lisans

Bu proje [GNU GPL v3.0 veya üzeri](../LICENSE) (`GPL-3.0-or-later`) lisansı ile lisanslanmıştır. CD serpiştirme uygulaması, CDImage projesinden uyarlanan ve değiştirilen kodları içerir ve projenin tamamı uyumlu bir GPL lisansı altında dağıtılır. İkili dosyaların veya değiştirilmiş sürümlerin dağıtılması, ilgili kaynak kodun sağlanmasını ve diğer geçerli şartlara uyulmasını gerektirir. Üçüncü taraf yazı tipleri ve bileşenleri kendi lisanslarını korur; bkz. [Lisans Bildirimi](../LICENSE-NOTICE.md) ve [Üçüncü Taraf Bildirimleri](../THIRD-PARTY-NOTICES.txt).

## Teşekkürler

CD ses izleri oluşturarak disk yüzeyinde görünür görüntüler oluşturulabileceğini gösteren [arduinocelentano'nun CDImage projesine](https://github.com/arduinocelentano/cdimage) teşekkür ederiz. Bu projenin CD serpiştirme (interleaving) uygulaması ilgili koddan uyarlanmış ve geliştirilmiştir; CD yüzeyine çizim yapma yaklaşımı da ondan ilham almıştır. CDImage'ın orijinal yazarının ve katkıda bulunanlarının çalışmaları bu proje için önemli bir temel oluşturmaktadır.

Blu-ray üzerinde renkli kırınım çizimi yöntemini ve uygulamasını kamuya açan r-value'ya ve RayInk katkıda bulunanlarına teşekkür ederiz. Disc Image Studio'nun Blu-ray renkli modülü RayInk'in LDC/EDC ters hesaplamasını, alan karıştırmasını ve iz tabanlı sarsıntısını; DVD RGBK ise alan karıştırma ve çerçeve atama uygulamasını örnek alır. Orijinal yazarın telif hakkı ve MIT koşulları programla birlikte dağıtılır. [RayInk projesi](https://github.com/r-value/RayInk)

[Üçüncü Taraf Bildirimleri](../THIRD-PARTY-NOTICES.txt)

---

## Topluluk Türev Projeleri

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
