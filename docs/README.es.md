<div align="center">

<p align="center">
  <a href="../README.md" title="简体中文" aria-label="简体中文">简</a> ·
  <a href="README.zh-TW.md" title="繁體中文" aria-label="繁體中文">繁</a> ·
  <a href="README.en.md" title="English" aria-label="English">EN</a> ·
  <a href="README.ja.md" title="日本語" aria-label="日本語">JA</a> ·
  <a href="README.tr.md" title="Türkçe" aria-label="Türkçe">TR</a> ·
  <strong title="Español" aria-label="Español">ES</strong> ·
  <a href="README.cs.md" title="Čeština" aria-label="Čeština">CS</a> ·
  <a href="README.pt-BR.md" title="Português (Brasil)" aria-label="Português (Brasil)">PT</a>
</p>

![Banner](images/DiscImageStudio_Banner_2.png)

<h2>Una herramienta integral para generar y grabar imágenes visibles en discos ópticos</h2>

Disc Image Studio es una herramienta multiplataforma de generación y grabación de imágenes en la superficie de discos que te ayuda a grabar imágenes visibles a simple vista en discos DVD / CD / Blu-ray de una capa compatibles.

![Versión de .NET](https://img.shields.io/badge/.NET-10.0-512bd4?style=flat-square)
![Plataforma](https://img.shields.io/badge/Platform-Windows%20%7C%20Linux%20%7C%20macOS-0078d6?style=flat-square)
![Lenguaje](https://img.shields.io/badge/Language-C%23-68217A?style=flat-square)
![Tamaño del repositorio](https://img.shields.io/github/repo-size/JiaFeiMiao-K-Cat/DiscImageStudio?style=flat-square&color=3cb371)
![Contribuciones bienvenidas](https://img.shields.io/badge/PRs-Welcome-brightgreen?style=flat-square)
[![Licencia: GPL-3.0-or-later](https://img.shields.io/badge/License-GPL--3.0--or--later-blue?style=flat-square)](../LICENSE)

<a href="https://trendshift.io/repositories/332271?utm_source=repository-badge&amp;utm_medium=badge&amp;utm_campaign=badge-repository-332271" target="_blank" rel="noopener noreferrer"><img src="https://trendshift.io/api/badge/repositories/332271" alt="JiaFeiMiao-K-Cat%2FDiscImageStudio | Trendshift" width="250" height="55"/></a>

<a href="https://discord.gg/rHkD2g7ufH"><img alt="Únete a la comunidad de Discord de Disc Image Studio" src="https://img.shields.io/badge/Join%20us%20on%20Discord-5865F2?style=for-the-badge&logo=discord&logoColor=white" height="40"></a>

</div>

> Traducción al español · [Original](README.en.md). La documentación detallada se mantiene en sus idiomas originales.

---

## Resultados

<p align="center">
  <img src="images/case1.jpg" alt="Ejemplo de la superficie del disco" height="300">
  <a href="https://github.com/JiaFeiMiao-K-Cat/DiscImageStudio/issues/61"><img src="images/case-community-61.jpg" alt="Ejemplo de superficie aportado por la comunidad (Issue #61)" height="300"></a>
  <img src="images/case2.jpg" alt="Ejemplo de la superficie del disco" height="300">
</p>

---

## Funciones

- **Grabación de dibujos**: compatible con CD, DVD y Blu-ray de una capa.
- **Diseño del disco**: importa imágenes o SVG y organízalas con capas; la escala, la rotación y los efectos del disco se componen en tiempo real.
- **Control de tono**: el tramado, la gamma, el brillo y los niveles de gris dan a las texturas en blanco y negro la luz y la sombra de una fotografía.
- **Archivos en el disco**: un mismo disco puede almacenar datos y dibujo; los datos pueden situarse en la zona interior o exterior.
- **Dibujo en color**: la textura del disco y la difracción generan dibujos en color; los colores cambian según el ángulo de observación.
- **Calibración asistida**: estima los radios interior y exterior y el paso de pista a partir de fotos del disco, y corrige la curvatura radial del dibujo.
- **Imagen o grabación directa**: exporta ISO, RAW o WAV+CUE, o usa la grabación integrada para generar y escribir a la vez.

---

## Inicio rápido

### 1. Descarga y ejecución

En Windows 10 / 11, elige `win-x64.exe` (ARM64: `win-arm64.exe`) y haz doble clic. Los paquetes publicados incluyen el entorno de ejecución. [Descarga la última versión](https://github.com/JiaFeiMiao-K-Cat/DiscImageStudio/releases/latest)

### 2. Crea un proyecto

Elige CD, DVD o Blu-ray en la página de inicio, indica una ubicación de salida y continúa a Diseño.

### 3. Calibra los parámetros o elige unos existentes

Para el primer uso, sigue el [tutorial de calibración](CALIBRATION_TUTORIAL.es.md) para fotografiar el disco y calibrar los radios interior y exterior y el paso de pista; también puedes elegir un preajuste integrado que coincida con tu disco.

### 4. Diseña, previsualiza y graba

Importa imágenes y ajusta el tono; comprueba el resultado en Vista previa y exporta una imagen o graba directamente.

Linux y macOS ofrecen una versión de línea de comandos experimental; extráela y ejecuta `./disc-image-studio --help`.

---

## Vista de la interfaz

<p align="center">
  <img src="images/ui-design.png" width="49%" alt="Diseño: capas, lienzo y tono">
  <img src="images/ui-export.png" width="49%" alt="Exportar: imagen de salida o grabación directa">
</p>

---

## Soporte y notas

- **Medios**: CD-R/RW, DVD±R/RW de una capa y BD-R/BD-RE de una capa (BD-RE sin área de reserva).
- **Sistema**: Windows 10 2004 o posterior y Windows 11; versiones de línea de comandos experimentales para Linux y macOS.
- **Grabación**: usa IMAPI2 integrado en Windows; no requiere controladores.
- **Visualización**: el resultado depende de la luz y del ángulo. Si grabas dibujos en color, los colores de las fotos diferirán de la vista previa en pantalla.

---

## Normas de referencia

La implementación y los modelos físicos de Disc Image Studio se basan principalmente en estas especificaciones:

| Medio | Norma y edición | Ámbito usado por este proyecto |
| --- | --- | --- |
| CD-R | [ECMA-394, 1.ª edición, diciembre de 2010](https://ecma-international.org/publications-and-standards/standards/ecma-394/) — *Recordable Compact Disc Systems CD-R Multi-Speed* ([PDF oficial](https://ecma-international.org/wp-content/uploads/ECMA-394_1st_edition_december_2010.pdf)) | Medios CD-R, grabación multivelocidad y compatibilidad CD-DA; este proyecto genera pistas de audio CD-DA. |
| Formato DVD común / DVD-ROM | [ECMA-267, 3.ª edición, abril de 2001](https://ecma-international.org/publications-and-standards/standards/ecma-267/) — *120 mm DVD – Read-only disk* ([PDF oficial](https://ecma-international.org/wp-content/uploads/ECMA-267_3rd_edition_april_2001.pdf)) | Tramas de datos DVD, ECC, codificación EFMPlus y tablas de conversión del Anexo G; también se consulta ECMA-359 para las reglas de los discos grabables. |
| DVD-R | [ECMA-359, 1.ª edición, diciembre de 2004](https://ecma-international.org/publications-and-standards/standards/ecma-359/) — *80 mm (1,46 Gbytes per side) and 120 mm (4,70 Gbytes per side) DVD Recordable Disk (DVD-R)* ([PDF oficial](https://ecma-international.org/wp-content/uploads/ECMA-359_1st_edition_december_2004.pdf)) | Geometría, sectores, corrección de errores y codificación DVD-R de una capa; la norma cubre discos de una y dos caras. Dos caras no significa doble capa. |
| BD-R | [ISO/IEC 30190:2021, 3.ª edición, enero de 2021](https://www.iso.org/standard/80770.html) — Especificación para intercambio y almacenamiento de información en BD grabables de 120 mm de una capa (25,0 GB) y doble capa (50,0 GB) | El modo experimental usa la distribución de pistas y sectores, la corrección de errores y la codificación de discos de 25 GB y una capa. Actualmente no admite doble capa. |

Los componentes comunes de codificación CD también toman como referencia [ECMA-130, 2.ª edición (CD-ROM, 1996)](https://ecma-international.org/publications-and-standards/standards/ecma-130/).

---

## Licencia

Este proyecto se distribuye bajo [GNU GPL v3.0 o posterior](../LICENSE) (`GPL-3.0-or-later`). La implementación de intercalado CD incluye código portado y modificado de CDImage, y el proyecto completo se distribuye con una licencia GPL compatible. La distribución de binarios o versiones modificadas exige cumplir los requisitos relativos al código fuente correspondiente y los demás requisitos aplicables. Las fuentes y componentes de terceros conservan sus propias licencias; consulta el [aviso de licencia](../LICENSE-NOTICE.md) y los [avisos de terceros](../THIRD-PARTY-NOTICES.txt).

## Agradecimientos

Gracias al [proyecto CDImage de arduinocelentano](https://github.com/arduinocelentano/cdimage), que mostró cómo crear imágenes visibles sobre discos generando pistas de audio CD. La implementación de intercalado CD de este proyecto se portó de su código y se modificó después; también inspiró el enfoque del dibujo sobre superficies CD. El trabajo de su autor original y sus colaboradores constituye una base importante para este proyecto.

Gracias a r-value y a los colaboradores de RayInk por publicar su método e implementación para el dibujo por difracción en color en Blu-ray. El módulo de color Blu-ray de Disc Image Studio adapta el cálculo inverso LDC/EDC, la mezcla de áreas y el tramado por pistas de RayInk, y DVD RGBK adapta su mezcla de áreas y selección de tramas. Los derechos de autor originales y los términos MIT se distribuyen con el programa. [Proyecto RayInk](https://github.com/r-value/RayInk)

[Avisos de terceros](../THIRD-PARTY-NOTICES.txt)

---

## Proyectos derivados de la comunidad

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

## Historial de estrellas

<a href="https://www.star-history.com/?repos=jiafeimiao-k-cat%2Fdiscimagestudio&type=date&legend=top-left">
 <picture>
   <source media="(prefers-color-scheme: dark)" srcset="https://api.star-history.com/chart?repos=jiafeimiao-k-cat/discimagestudio&type=date&theme=dark&legend=top-left" />
   <source media="(prefers-color-scheme: light)" srcset="https://api.star-history.com/chart?repos=jiafeimiao-k-cat/discimagestudio&type=date&theme=light&legend=top-left" />
   <img alt="Gráfico del historial de estrellas" src="https://api.star-history.com/chart?repos=jiafeimiao-k-cat/discimagestudio&type=date&legend=top-left" />
 </picture>
</a>
