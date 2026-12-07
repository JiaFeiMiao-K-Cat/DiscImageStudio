<div align="center">

<p align="center">
  <a href="../README.md" title="简体中文" aria-label="简体中文">简</a> ·
  <a href="README.zh-TW.md" title="繁體中文" aria-label="繁體中文">繁</a> ·
  <a href="README.en.md" title="English" aria-label="English">EN</a> ·
  <a href="README.ja.md" title="日本語" aria-label="日本語">JA</a> ·
  <a href="README.tr.md" title="Türkçe" aria-label="Türkçe">TR</a> ·
  <a href="README.es.md" title="Español" aria-label="Español">ES</a> ·
  <a href="README.cs.md" title="Čeština" aria-label="Čeština">CS</a> ·
  <strong title="Português (Brasil)" aria-label="Português (Brasil)">PT</strong>
</p>

![Banner](images/DiscImageStudio_Banner_2.png)

<h2>Uma ferramenta completa para gerar e gravar imagens visíveis em discos ópticos</h2>

O Disc Image Studio é uma ferramenta multiplataforma de geração e gravação de imagens na superfície de discos que permite gravar imagens visíveis a olho nu em DVDs, CDs e discos Blu-ray de camada única compatíveis.

![Versão do .NET](https://img.shields.io/badge/.NET-10.0-512bd4?style=flat-square)
![Plataforma](https://img.shields.io/badge/Platform-Windows%20%7C%20Linux%20%7C%20macOS-0078d6?style=flat-square)
![Linguagem](https://img.shields.io/badge/Language-C%23-68217A?style=flat-square)
![Tamanho do repositório no GitHub](https://img.shields.io/github/repo-size/JiaFeiMiao-K-Cat/DiscImageStudio?style=flat-square&color=3cb371)
![Contribuições bem-vindas](https://img.shields.io/badge/PRs-Welcome-brightgreen?style=flat-square)
[![Licença: GPL-3.0-or-later](https://img.shields.io/badge/License-GPL--3.0--or--later-blue?style=flat-square)](../LICENSE)

<a href="https://trendshift.io/repositories/332271?utm_source=repository-badge&amp;utm_medium=badge&amp;utm_campaign=badge-repository-332271" target="_blank" rel="noopener noreferrer"><img src="https://trendshift.io/api/badge/repositories/332271" alt="JiaFeiMiao-K-Cat%2FDiscImageStudio | Trendshift" width="250" height="55"/></a>

<a href="https://discord.gg/rHkD2g7ufH"><img alt="Junte-se à comunidade do Disc Image Studio no Discord" src="https://img.shields.io/badge/Join%20us%20on%20Discord-5865F2?style=for-the-badge&logo=discord&logoColor=white" height="40"></a>

</div>

> Tradução para português (Brasil) · [Original](README.en.md). A documentação detalhada permanece nos idiomas originais.

---

## Resultados

<p align="center">
  <img src="images/case1.jpg" alt="Exemplo de arte no disco" height="300">
  <a href="https://github.com/JiaFeiMiao-K-Cat/DiscImageStudio/issues/61"><img src="images/case-community-61.jpg" alt="Exemplo de arte da comunidade (Issue #61)" height="300"></a>
  <img src="images/case2.jpg" alt="Exemplo de arte no disco" height="300">
</p>

---

## Recursos

- **Gravação de desenhos**: abrange CD, DVD e Blu-ray de camada única.
- **Design do disco**: importe imagens ou SVG e organize-as com camadas; escala, rotação e efeitos do disco são compostos em tempo real.
- **Controle de tom**: dithering, gama, brilho e níveis de cinza dão às texturas em preto e branco a luz e a sombra de uma fotografia.
- **Arquivos no disco**: um mesmo disco pode armazenar dados e desenho; os dados podem ficar no anel interno ou externo.
- **Desenho colorido**: textura do disco e difração geram padrões coloridos; as cores mudam conforme o ângulo de observação.
- **Calibração assistida**: estime os raios interno e externo e o passo de trilha a partir de fotos do disco, e corrija a curvatura radial do desenho.
- **Imagem ou gravação direta**: exporte ISO, RAW ou WAV+CUE, ou use a gravação integrada para gerar e gravar de uma vez.

---

## Início rápido

### 1. Baixe e execute

No Windows 10 / 11, escolha `win-x64.exe` (ARM64: `win-arm64.exe`) e clique duas vezes. Os pacotes de versão incluem o runtime do .NET. [Baixe a versão mais recente](https://github.com/JiaFeiMiao-K-Cat/DiscImageStudio/releases/latest)

### 2. Crie um projeto

Escolha CD, DVD ou Blu-ray na página inicial, especifique um local de saída e continue para a página Design.

### 3. Calibre os parâmetros ou escolha um existente

No primeiro uso, siga o [tutorial de calibração](CALIBRATION_TUTORIAL.en.md) para fotografar o disco e calibrar os raios interno e externo e o passo de trilha; você também pode escolher uma predefinição integrada compatível com o disco.

### 4. Projete, visualize e grave

Importe imagens e ajuste o tom; confira o resultado na página de Prévia e exporte uma imagem ou grave diretamente.

Linux e macOS oferecem uma versão de linha de comando experimental; extraia-a e execute `./disc-image-studio --help`.

---

## Prévia da interface

<p align="center">
  <img src="images/ui-design.png" width="49%" alt="Design: camadas, tela e tom">
  <img src="images/ui-export.png" width="49%" alt="Exportar: imagem de saída ou gravação direta">
</p>

---

## Suporte e observações

- **Mídia**: CD-R/RW, DVD±R/RW de camada única e BD-R/BD-RE de camada única (BD-RE sem área sobressalente).
- **Sistema**: Windows 10 2004 ou posterior e Windows 11; versões de linha de comando experimentais para Linux e macOS.
- **Gravação**: usa o IMAPI2 integrado do Windows; não requer drivers.
- **Visualização**: o resultado depende da luz e do ângulo. Se você gravar desenhos coloridos, as cores nas fotos serão diferentes da prévia na tela.

---

## Padrões de referência

A implementação e os modelos físicos do Disc Image Studio referenciam principalmente as seguintes especificações:

| Mídia | Padrão e edição | Escopo usado por este projeto |
| --- | --- | --- |
| CD-R | [ECMA-394, 1ª edição, dezembro de 2010](https://ecma-international.org/publications-and-standards/standards/ecma-394/) — *Recordable Compact Disc Systems CD-R Multi-Speed* ([PDF oficial](https://ecma-international.org/wp-content/uploads/ECMA-394_1st_edition_december_2010.pdf)) | Mídia CD-R, gravação em múltiplas velocidades e compatibilidade CD-DA; este projeto gera faixas de áudio CD-DA. |
| Formato comum de DVD / DVD-ROM | [ECMA-267, 3ª edição, abril de 2001](https://ecma-international.org/publications-and-standards/standards/ecma-267/) — *120 mm DVD – Read-only disk* ([PDF oficial](https://ecma-international.org/wp-content/uploads/ECMA-267_3rd_edition_april_2001.pdf)) | Quadros de dados de DVD, ECC, codificação EFMPlus e as tabelas de conversão do Anexo G; ECMA-359 também é referenciado para regras de mídia gravável. |
| DVD-R | [ECMA-359, 1ª edição, dezembro de 2004](https://ecma-international.org/publications-and-standards/standards/ecma-359/) — *80 mm (1,46 Gbytes per side) and 120 mm (4,70 Gbytes per side) DVD Recordable Disk (DVD-R)* ([PDF oficial](https://ecma-international.org/wp-content/uploads/ECMA-359_1st_edition_december_2004.pdf)) | Geometria, setores, correção de erros e codificação de DVD-R de camada única; o padrão cobre mídias de face única e face dupla. Face dupla não significa camada dupla. |
| BD-R | [ISO/IEC 30190:2021, 3ª edição, janeiro de 2021](https://www.iso.org/standard/80770.html) — Specification for information interchange and storage on 120 mm single-layer (25.0 GB) and dual-layer (50.0 GB) recordable BD | O modo experimental usa o layout de trilhas e setores, a correção de erros e a codificação para discos de camada única de 25 GB. Discos de camada dupla não são suportados no momento. |

Os componentes comuns de codificação de CD também referenciam [ECMA-130, 2ª edição (CD-ROM, 1996)](https://ecma-international.org/publications-and-standards/standards/ecma-130/).

---

## Licença

Este projeto é licenciado sob a [GNU GPL v3.0 ou posterior](../LICENSE) (`GPL-3.0-or-later`). A implementação de intercalação de CD inclui código portado e modificado do CDImage, e o projeto como um todo é distribuído sob uma licença GPL compatível. A distribuição de binários ou versões modificadas exige conformidade com os requisitos de código-fonte correspondente e outras exigências aplicáveis. Fontes tipográficas e componentes de terceiros mantêm suas próprias licenças; consulte o [aviso de licença](../LICENSE-NOTICE.md) e os [avisos de terceiros](../THIRD-PARTY-NOTICES.txt).

## Agradecimentos

Agradecemos ao [projeto CDImage de arduinocelentano](https://github.com/arduinocelentano/cdimage), que demonstrou como criar imagens visíveis na superfície de um disco gerando faixas de áudio de CD. A implementação de intercalação de CD deste projeto foi portada de seu código relacionado e posteriormente modificada, e a abordagem de desenhar em superfícies de CD também foi inspirada nele. O trabalho do autor original e dos contribuidores do CDImage fornece uma base importante para este projeto.

Agradecemos a r-value e aos contribuidores do RayInk por publicarem o método e a implementação de desenho colorido por difração em Blu-ray. O módulo de cor Blu-ray do Disc Image Studio adapta o cálculo inverso LDC/EDC, a mistura de áreas e o dithering por trilhas do RayInk, e o DVD RGBK adapta sua mistura de áreas e seleção de quadros. Os direitos autorais originais e os termos MIT são distribuídos com o programa. [Projeto RayInk](https://github.com/r-value/RayInk)

[Avisos de terceiros](../THIRD-PARTY-NOTICES.txt)

---

## Projetos derivados da comunidade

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

## Histórico de estrelas

<a href="https://www.star-history.com/?repos=jiafeimiao-k-cat%2Fdiscimagestudio&type=date&legend=top-left">
 <picture>
   <source media="(prefers-color-scheme: dark)" srcset="https://api.star-history.com/chart?repos=jiafeimiao-k-cat/discimagestudio&type=date&theme=dark&legend=top-left" />
   <source media="(prefers-color-scheme: light)" srcset="https://api.star-history.com/chart?repos=jiafeimiao-k-cat/discimagestudio&type=date&theme=light&legend=top-left" />
   <img alt="Gráfico do histórico de estrelas" src="https://api.star-history.com/chart?repos=jiafeimiao-k-cat/discimagestudio&type=date&legend=top-left" />
 </picture>
</a>
