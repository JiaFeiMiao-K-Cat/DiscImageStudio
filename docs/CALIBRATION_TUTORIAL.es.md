# Tutorial práctico de calibración de DVD: Verbatim AZO DVD-R

[简体中文](CALIBRATION_TUTORIAL.md) | [English](CALIBRATION_TUTORIAL.en.md) | **Español**

Tomando como ejemplo una prueba real en disco con el **preajuste Verbatim AZO DVD-R**, este tutorial muestra paso a paso cómo marcar los puntos en las tres fases (**calibración gruesa → calibración de bordes → calibración fina**), así como el resultado visible en la superficie del disco tras volver a grabar con los parámetros de calibración fina. Las tres etapas incluyen fotografías, puntos de medición y registros listos para abrir; la foto del resultado posterior a la calibración fina es `P20261104-203512.jpg`.

Utiliza un disco virgen nuevo en cada ronda y mantén siempre vinculados el **registro de generación, el disco grabado realmente y la fotografía de ese disco**. Tras aplicar los resultados de medición, solo el siguiente disco usará los nuevos parámetros; cualquier disco anterior debe seguir analizándose con el registro con el que se generó. Consulta [Calibración asistida](CALIBRATION.en.md) para ver la descripción completa de la función.

## Aprende primero la rectificación fotográfica: alinea el borde físico y el orificio central

Rectifica siempre la fotografía antes de medir bandas anchas o trazar curvas en cualquiera de las tres fases. Si ya tienes un disco de calibración grabado, sigue los pasos siguientes. Si aún no has grabado ninguno, familiarízate primero con el encuadre y la colocación de puntos, y genera después el primer patrón más adelante en esta guía.

1. Fotografía el **borde exterior físico completo y el orificio central del disco**, procurando que el patrón de calibración se vea lo más nítido posible. Si algún reflejo local tapa el patrón, cambia la iluminación y repite la foto sin recortar el borde.
2. En la página de **Calibración asistida**, abre el **registro usado al generar ese disco** e importa su fotografía. Este ejemplo utiliza el tamaño físico de **12 cm**, que corresponde a un radio exterior físico de **60 mm**; no introduzcas el radio exterior aproximado de **58 mm** de la zona grabada.
3. Arrastra cada punto de control exterior hasta el **borde físico exterior** del disco y los puntos de control interiores hasta el **borde del orificio central**. Haz zoom para revisar bien el borde del orificio; el anillo de plástico transparente, el borde de la zona grabada, el anillo reflectante brillante y las sombras no sustituyen a estos dos límites físicos. Usa la rueda del ratón para hacer zoom y arrastra con el botón derecho para desplazarte.
4. Haz clic en **Calcular rectificación** y comprueba el borde exterior y el orificio central en la vista frontal rectificada. Si las posiciones no encajan, vuelve atrás, ajusta los puntos de control y recalcula. Confirma la rectificación cuando esté correcta.
5. Marca todos los puntos posteriores de bandas anchas y curvas sobre la **fotografía rectificada**. Si cambias el tamaño físico o los puntos de control del contorno, vuelve a rectificar y medir.

<img src="images/verbatim-azo-20261104/00-photo-points.png" alt="Puntos de control reconstruidos a partir del registro de calibración gruesa: ocho puntos en el borde físico exterior, ocho en el borde del orificio central y vista ampliada del orificio" width="900">

La imagen anterior se ha reconstruido a partir del registro guardado de este ejemplo: el color **cian** representa los 8 puntos de control del borde físico exterior y el **naranja** los 8 puntos de control del borde del orificio central. La vista ampliada del orificio muestra exactamente qué anillo deben seguir los puntos. Ilustra la colocación de puntos; no es una captura de la interfaz del programa.

<img src="images/verbatim-azo-20261104/00-rectified.png" alt="Vista previa frontal rectificada del disco reconstruida con los mismos puntos de control y el modelo de rectificación del programa" width="640">

La imagen superior es la vista previa rectificada reconstruida desde el registro. El **círculo de referencia cian** corresponde al borde físico exterior y el **círculo de referencia naranja** al orificio central. El tamaño físico restituye la escala en milímetros. La rectificación no elimina la curvatura real de la grabación ni corrige por separado la distorsión radial del objetivo. No muevas los puntos del borde solo para intentar que la cruz parezca recta.

## Archivos de ejemplo

Descarga los siguientes archivos JSON de la secuencia principal y cárgalos en la página de Calibración asistida mediante **Abrir registro de calibración**. Los tres registros incluyen fotografías incrustadas, puntos de control del contorno y puntos de medición, de modo que pueden inspeccionarse o resolverse de nuevo directamente. Que el campo de nivel superior `observations` aparezca vacío no significa que falten mediciones: las medidas sobre foto se guardan en `photo`. Más adelante se muestra además un caso complementario que repite la calibración gruesa antes de pasar a la calibración de bordes.

| Orden | Registro (clic para descargar) | Patrón | Mediciones guardadas |
| --- | --- | --- | --- |
| 1 | [4f0228e6](examples/verbatim-azo-20261104/calibration-4f0228e6.calibration.json) | Calibración gruesa `AngleSweepBands` | Rectificación confirmada; seis puntos de borde para las tres bandas anchas |
| 2 | [3f2ce8c2](examples/verbatim-azo-20261104/calibration-3f2ce8c2.calibration.json) | Calibración de bordes `WavyBoundary` | Rectificación confirmada; 13 segmentos de borde, 154 puntos en total |
| 3 | [14580aac](examples/verbatim-azo-20261104/calibration-14580aac.calibration.json) | Calibración fina `ReferenceCross` | Rectificación confirmada; 33 puntos sobre un brazo fino |

Las imágenes de marcado de puntos de cada fase se han reconstruido a partir de la foto del registro, los parámetros de rectificación y los puntos reales medidos; no son capturas de la interfaz. Las líneas que unen puntos solo indican su orden y no son líneas de predicción del solucionador. Las fotos originales se conservan aparte: [foto de calibración gruesa](images/verbatim-azo-20261104/01-coarse.png), [foto de calibración de bordes](images/verbatim-azo-20261104/02-boundary.png) y [foto de calibración fina](images/verbatim-azo-20261104/03-fine.png). El disco de calibración fina fue realzado localmente con una cuchilla de precisión; la zona exacta se detalla en la nota de la comparativa más adelante.

## Antes de empezar: elige el preajuste y comprueba los valores iniciales

1. Abre **Calibración asistida** desde la página de inicio o la barra lateral del proyecto, selecciona **DVD** y elige el preajuste **Verbatim AZO DVD-R** correspondiente al disco físico. Aunque haya un proyecto abierto, los ajustes de calibración son independientes del proyecto de diseño.
2. Inserta un disco virgen y utiliza **Leer del disco** para comprobar el número de sectores. En este ejemplo, todas las fases y el disco final tras la calibración fina usaron **2.297.888 sectores**, con `linearDensity` de DVD igual a **133,3 nm**. Utiliza siempre los valores reales leídos de tu propio disco.
3. Los radios de generación de la primera ronda en este ejemplo fueron **24,1 / 57,8 mm**. Difieren de los aproximadamente **23,991461 / 57,964894 mm** del preajuste integrado actual de AZO DVD-R; cámbialos al primer par únicamente si quieres reproducir este punto de partida exacto.
4. Mantén el mismo lote de discos, grabadora y configuración de escritura, y guarda el registro de cada ronda por separado. El ejemplo no almacena el modelo de grabadora, la velocidad ni el SKU exacto del disco, por lo que esos datos no se pueden deducir del JSON.

Los parámetros de generación de los tres registros principales conservan los tres coeficientes no nulos de paso de pista del preajuste integrado AZO DVD-R. El patrón de bandas anchas de calibración gruesa se generó y estimó con paso de pista constante; al aplicar el resultado de la calibración gruesa solo se actualizan los radios y se mantienen los coeficientes originales. La calibración de bordes sigue conservando esos coeficientes originales, y es la calibración fina la fase que los vuelve a ajustar. No interpretes la presencia de coeficientes en el registro grueso como si hubieran sido medidos de nuevo en esa ronda.

## Antes de cada fase: genera el disco de calibración correspondiente

Repite este proceso cada vez que cambies a un nuevo disco de calibración.

1. Selecciona la fase y haz clic en **Nuevo objetivo**. El nuevo objetivo fija los parámetros de generación de ese disco; cambiar de fase por sí solo no modifica un objetivo ya generado.
2. Genera el archivo `.iso` de DVD en la página de calibración y grábalo, o utiliza la grabación en flujo (*streaming burn*) de la propia página. Guarda el archivo `.calibration.json` correspondiente; no uses un proyecto normal de diseño para reimportar una vista previa PNG como sustituto de la grabación de calibración.
3. Fotografía el disco, importa la imagen y confirma la rectificación siguiendo los pasos del principio, y pasa después a las mediciones de esa fase.
4. Al terminar cada ronda, haz clic en **Guardar registro de calibración** antes de crear el siguiente objetivo, para que la foto y los puntos anteriores no queden sobrescritos por el nuevo borrador.

## Fase 1: Calibración gruesa, obtener radios próximos al disco real

Registro de esta ronda: [4f0228e6](examples/verbatim-azo-20261104/calibration-4f0228e6.calibration.json). El patrón consta de tres bandas anchas con marcas angulares en su interior.

<img src="images/verbatim-azo-20261104/01-coarse-points.png" alt="Foto rectificada de calibración gruesa con los seis puntos reales de borde de las bandas anchas en orden: 1 interior, 1 exterior, 2 interior, 2 exterior, 3 interior, 3 exterior" width="800">

Los seis puntos de la imagen provienen de este registro de ejemplo y están alineados a lo largo de un mismo radio. Los números **1, 2, 3, 4, 5, 6** corresponden a **1 interior, 1 exterior, 2 interior, 2 exterior, 3 interior, 3 exterior** en la interfaz. Busca el límite entre toda la banda ancha y la zona en blanco; no confundas las franjas angulares internas con el borde de la banda.

1. En la foto rectificada, elige una dirección de un lado donde las tres bandas se distingan con claridad de dentro hacia fuera.
2. Siguiendo las indicaciones de la interfaz, haz clic en **1 interior, 1 exterior, 2 interior, 2 exterior, 3 interior, 3 exterior**, seis bordes en total. Mide los bordes exteriores e interiores de las bandas anchas completas; el programa detectará automáticamente las franjas finas de su interior.
3. Haz clic en **Estimar radios y leer marcas angulares** y revisa tanto la estimación por bandas anchas como el resultado corregido por ángulo. Cuando las tres marcas angulares superan la comprobación, el siguiente objetivo emplea los valores corregidos por ángulo. Si falla el reconocimiento, revisa primero los puntos o repite la foto; la interfaz puede informar únicamente de la estimación por bandas anchas.
4. Aplica los valores iniciales para el siguiente objetivo, guarda el registro de esta ronda, cambia a **Calibración de bordes** y **crea un nuevo objetivo**.

La estimación pura por bandas anchas en esta ronda fue **24,016692871476085 / 57,70924224450089 mm**. Tras leer las tres marcas angulares, se corrigió a **23,99575834805153 / 57,97592653885557 mm**. El disco de calibración de bordes utilizó estos valores corregidos por ángulo, así que distingue bien entre la «estimación por bandas anchas» y los «valores corregidos por ángulo» al usar el resultado.

Al volver a abrir el primer registro, seguirá mostrando sus **24,1 / 57,8 mm** originales. Es el comportamiento esperado.

### Si una ronda gruesa aún no es suficiente, repite la calibración gruesa

Si una sola ronda gruesa todavía no ofrece un valor inicial adecuado para pasar a la calibración de bordes, comprueba primero los puntos y la foto. Si hace falta afinar más, usa el resultado para generar otro disco de calibración gruesa:

1. Aplica la corrección gruesa de esta ronda y guarda el registro actual.
2. Mantén seleccionada **Calibración gruesa**, haz clic en **Nuevo objetivo** y deja que el nuevo patrón utilice los parámetros recién aplicados.
3. Graba el nuevo objetivo en un disco virgen nuevo, fotografíalo, rectifícalo y vuelve a medir los seis bordes de las bandas anchas para estimar de nuevo.
4. Repite el ciclo si es necesario. En cuanto obtengas un valor inicial adecuado, aplica el resultado y crea un objetivo de **Calibración de bordes**.

Pulsar «Estimar» repetidamente sobre la misma foto solo recalcula las mediciones existentes; no equivale a la iteración disco a disco descrita arriba. El caso complementario siguiente realizó tres rondas gruesas, pero no es un requisito fijo ni significa que todos los discos necesiten exactamente tres rondas.

## Fase 2: Calibración de bordes, afinar aún más los radios interior y exterior

Registro de esta ronda: [3f2ce8c2](examples/verbatim-azo-20261104/calibration-3f2ce8c2.calibration.json). Este disco usa los nuevos radios del paso anterior y sigue conservando los coeficientes de paso de pista originales.

<img src="images/verbatim-azo-20261104/02-boundary-points.png" alt="Foto rectificada de calibración de bordes con los puntos reales trazados en trece segmentos de borde, 154 puntos en total" width="800">

La imagen conserva los **13 segmentos y 154 puntos** de este ejemplo junto con su orden. **Los colores solo distinguen segmentos y las líneas discontinuas unen los puntos según el orden de marcado dentro de cada segmento**; no son bordes de predicción ajustados. Salta las zonas tapadas por reflejos y continúa en otro límite claro/oscuro bien visible.

1. Traza el **límite claro/oscuro** claramente visible, no la línea central de una franja clara u oscura. Mientras se vea de forma continua, traza un mismo segmento. Si un reflejo lo interrumpe, cierra el segmento actual y empieza otro en un límite nítido diferente.
2. Distribuye los puntos a distintos radios capturando bien la dirección local del borde. Los **13 segmentos y 154 puntos** de este ejemplo ilustran este método de marcado; no son cifras obligatorias que haya que copiar exactamente.
3. Haz clic en **Inferir parámetros**. El rango guardado en este ejemplo fue **±0,02 mm**, con la expansión automática desactivada. El valor predeterminado actual del programa para una nueva calibración de bordes es **±0,01 mm**; al abrir el ejemplo se restauran sus ajustes guardados.
4. Comprueba si el borde predicho se ajusta tanto a los bordes visibles trazados como a los no trazados. Si el mejor valor queda pegado al extremo del rango de búsqueda, el candidato resulta ambiguo o la cobertura es insuficiente, revisa el valor inicial, añade algún segmento o ajusta el rango y vuelve a resolver.
5. Cuando la visualización de la predicción esté completa, confirma el ajuste del contorno y aplica el candidato actual. Guarda el registro, cambia a **Calibración fina** y **crea un nuevo objetivo**.

Los radios de generación del tercer registro fueron **23,990847220268247 / 57,96535646048506 mm**, aproximadamente **4,911 / 10,570 μm** menores que los de este disco. Los tres coeficientes de paso de pista permanecieron sin cambios.

### Caso complementario: calibración de bordes tras tres rondas gruesas

Registro: [calibration-2ba20083_2.calibration.json](examples/verbatim-azo-20261104/calibration-2ba20083_2.calibration.json). Se trata de otra prueba iniciada desde los mismos parámetros iniciales, en la que se realizaron tres rondas gruesas consecutivas antes de generar el disco de calibración de bordes. Los puntos de borde de esta prueba se muestran a continuación como referencia para cuando se requieran varias rondas gruesas.

Este disco de bordes se generó con radios **23,9966141727963 / 57,96012005643783 mm**, una capacidad de **2.297.888 sectores** y una longitud de bit de **133,3 nm**, manteniendo todavía los coeficientes de paso de pista del Grupo A descritos más abajo. El rango de búsqueda guardado fue **±0,02 mm**, con la expansión automática desactivada.

<img src="images/verbatim-azo-20261104/02-boundary-after-three-coarse-points.png" alt="Disco de calibración de bordes generado tras tres rondas gruesas, con la foto rectificada y los puntos reales reconstruidos desde el registro" width="800">

El registro complementario reconstruye **17 segmentos y 169 puntos**. Los colores solo diferencian segmentos y las líneas discontinuas indican el orden de los puntos dentro de cada segmento; no son líneas de predicción. Abre el registro para inspeccionar los bordes y la segmentación en zonas claras y vuelve a resolverlo siguiendo los pasos de esta sección.

Realizar varias rondas gruesas permite acercar progresivamente el valor inicial. Al entrar en calibración de bordes, sigue verificando las líneas de predicción, los puntos y los reflejos para decidir sobre el resultado real si añadir más puntos o seguir ajustando. Tres rondas fue solo el número usado en esta prueba; no implica que todos los discos requieran tres rondas.

## Fase 3: Calibración fina, ajustar conjuntamente los radios y la forma del paso de pista

Registro de esta ronda: [14580aac](examples/verbatim-azo-20261104/calibration-14580aac.calibration.json). El patrón en cruz todavía se aprecia visiblemente curvado en este disco, como muestra la imagen izquierda de la siguiente sección. En esta fase se marcan puntos a lo largo del brazo fino curvado real.

<img src="images/verbatim-azo-20261104/03-fine-points.png" alt="Foto rectificada de calibración fina con 33 puntos tomados a lo largo de la línea central de un brazo fino curvado de la cruz" width="800">

La imagen muestra los **33 puntos** realmente guardados en este ejemplo; las líneas de unión solo muestran el orden de marcado. Las etiquetas **1, 6, 12, 18, 24, 33** son números de punto. Sigue hacia fuera la línea central del mismo brazo fino y continúa por el mismo brazo al cruzar los círculos concéntricos. La zona realzada manualmente en la foto original y sus limitaciones se explican en el pie de imagen de la siguiente sección.

1. En la foto rectificada, elige un brazo fino nítido de la cruz y coloca puntos de forma continua y uniforme de dentro hacia fuera por su **línea central**, siguiendo siempre el mismo brazo. Los círculos concéntricos ayudan a orientarse; no hace falta colocar los puntos exactamente en las intersecciones.
2. Marca **Ajustar distribución de paso de pista de tres coeficientes**. Se requieren al menos **12 puntos a distintos radios** que cubran el **60 %** del ancho radial de la banda generada. Si el número de puntos o la cobertura son insuficientes, solo se ajustan los radios y se mantienen los coeficientes anteriores. Este ejemplo cuenta con **33 puntos**, cubriendo casi toda el área de dibujo.
3. Haz clic en **Inferir parámetros**. El rango inicial de búsqueda en este ejemplo fue **±0,02 mm**, con la expansión automática activada. Añade puntos siguiendo la curva real para evitar un salto angular cercano a media vuelta entre puntos consecutivos, lo que podría generar ambigüedad de dirección.
4. Comprueba si la línea de predicción sigue todo el brazo fino visible. Vuelve a la foto para revisar cualquier punto marcado en rojo como desviado y resuelve de nuevo tras corregirlo.
5. Confirma el ajuste del contorno y aplica el candidato. Los radios interior y exterior resultantes junto con los tres coeficientes de paso de pista forman **un conjunto completo de parámetros nuevos**; no sumes manualmente los nuevos coeficientes a los anteriores.
6. **Aplica primero y guarda después como preajuste**, dándole un nombre reconocible. Al volver al proyecto de diseño, selecciona este nuevo preajuste para que el proyecto utilice dichos parámetros.

**Guardar registro de calibración** guarda los ajustes originales de generación, la foto, los puntos y la configuración de búsqueda; no guarda el candidato resuelto, el error ni el estado aplicado. **Guardar como preajuste** guarda la configuración actual; ambas funciones tienen fines distintos. Al reabrir un registro antiguo, vuelve a resolver y aplicar antes de guardar el resultado ajustado de esa ronda.

## Resultado tras la calibración fina y cómo volver a calibrar en fino

Después de aplicar el resultado de la calibración fina, vuelve a **crear un nuevo objetivo** en **Calibración fina** y graba un disco nuevo. La imagen derecha muestra el resultado tras grabar con este nuevo conjunto de parámetros. La foto original es [P20261104-203512.jpg](images/verbatim-azo-20261104/04-verification.jpg).

| Antes de la calibración fina: cruz usada para marcar puntos y resolver | Después de la calibración fina: disco grabado con los nuevos parámetros |
| --- | --- |
| ![Cruz visiblemente curvada antes del ajuste fino; la zona inferior izquierda se realzó con una cuchilla para facilitar la fotografía](images/verbatim-azo-20261104/03-fine.png) | ![El brazo visible de la cruz en el disco final se aproxima mucho más a una línea radial recta](images/verbatim-azo-20261104/04-verification.jpg) |
| Foto incrustada de `14580aac` | `P20261104-203512.jpg` |

**Nota fotográfica: la cruz distorsionada en la parte inferior izquierda de la foto izquierda se realzó con una cuchilla de precisión para facilitar la toma fotográfica. Esa zona contiene marcas manuales, por lo que su grosor y contraste no deben interpretarse como resultado directo de la grabación.**

En estas fotografías, los brazos finos izquierdo y derecho del disco posterior a la calibración fina están mucho más cerca de ser líneas radiales rectas. Aún quedan pequeñas imperfecciones locales, pero el brazo resulta mucho más fácil de seguir si se desea repetir otra ronda de calibración fina. Ambas fotos se tomaron con distinta orientación e iluminación; se trata de una comparativa visual y no establece un error milimétrico ni precisión metrológica física.

Para continuar afinando, abre el **registro correspondiente a la generación de ese disco resultado**, importa su fotografía, vuelve a rectificarla y marca e infiere los puntos a lo largo del mismo brazo fino nítido. Utiliza los radios interior y exterior junto con los tres coeficientes de generación de ese disco como entrada completa. Graba otro disco tras aplicar el nuevo resultado; no acumules manualmente los coeficientes nuevos sobre los anteriores.

## Evolución de parámetros y valores de referencia por fase

La siguiente tabla resume los parámetros de generación empleados en las tres fases principales para ilustrar el paso desde los radios iniciales hasta el resultado final de calibración fina. Al abrir cada registro, la interfaz restaura los parámetros de esa fila; la corrección obtenida de la medición actual se aplica al siguiente objetivo.

| Fase (registro) | Radio interior / mm | Radio exterior / mm | Grupo de coeficientes de paso de pista |
| --- | --- | --- | --- |
| Calibración gruesa (`4f0228e6`) | 24.1 | 57.8 | A |
| Calibración de bordes (`3f2ce8c2`) | 23.99575834805153 | 57.97592653885557 | A |
| Calibración fina (`14580aac`) | 23.990847220268247 | 57.96535646048506 | A |

El disco resultado tras la calibración fina se generó con un radio interior de **23,99144094121467 mm**, un radio exterior de **57,964899248503315 mm** y el **Grupo B** de coeficientes de paso de pista que aparece a continuación, documentando los parámetros exactos del resultado final mostrado arriba.

| Campo | A: valores de generación en las tres fases principales | B: valores de generación del disco tras la calibración fina |
| --- | --- | --- |
| `pitchLinear` | -3.9256854319227684E-05 | -7.937249285949148E-05 |
| `pitchQuadratic` | 6.964795915429256E-05 | 0.00014593344294674726 |
| `pitchCubic` | -4.670918950137523E-05 | -8.817669151956023E-05 |

Se trata de coeficientes adimensionales de forma relativa, no de valores de paso de pista en μm. El modelo es `p(x) = p0 × (1 + c1*x + c2*x² + c3*x³)`, donde `x = (r - radio interior) / (radio exterior - radio interior)` y `p0` viene determinado por la longitud total de pista. El radio interior, el radio exterior, la capacidad y los coeficientes deben guardarse juntos; consulta la [documentación de preajustes](DISC_PRESETS.md) para ver el formato.

| Transición de parámetros | Cambio radio interior / μm | Cambio radio exterior / μm | Cambio de coeficientes |
| --- | --- | --- | --- |
| Disco grueso → disco de bordes | -104.241652 | +175.926539 | Se mantiene el Grupo A |
| Disco de bordes → disco de calibración fina | -4.911128 | -10.570078 | Se mantiene el Grupo A |
| Entrada de calibración fina → disco resultado final | +0.593721 | -0.457212 | A actualizado a B |

En este ejemplo, la calibración gruesa y la de bordes corrigieron primero los radios interior y exterior manteniendo los coeficientes del Grupo A. Después, la calibración fina ajustó conjuntamente los radios y la forma del paso de pista, y el disco resultado empleó el Grupo B. La capacidad y la longitud de bit se mantuvieron constantes en todas las fases.

Los valores anteriores se ofrecen para reproducir este ejemplo y comprender cómo evolucionan los parámetros. Para tus propios discos, ajústalos mediante mediciones fotográficas reales y guarda los parámetros completos como un preajuste de usuario.

## Resolución de problemas

| Síntoma | Qué comprobar primero |
| --- | --- |
| La calibración gruesa solo devuelve una estimación por bandas anchas y no lee las marcas angulares | ¿Están los seis puntos alineados en una sola dirección y sobre los bordes de las bandas anchas completas? Cambia la iluminación y repite la foto |
| El resultado de bordes choca con un extremo del rango de búsqueda | ¿Son adecuados el valor inicial y el rango? Añade un borde nítido en otro radio y vuelve a resolver |
| La calibración fina solo ajusta los radios y no genera nuevos coeficientes de paso de pista | ¿Está activado el ajuste cúbico? ¿Se cumplen el mínimo de puntos a distintos radios y el 60 % de cobertura? |
| Hay muchos puntos marcados pero la predicción no encaja | ¿Se mezclaron brazos finos o bordes claro/oscuro distintos? ¿Se confundió un reflejo con el patrón? ¿Es precisa la rectificación del borde físico? |
| Al reabrir tras guardar vuelven a aparecer los parámetros antiguos | El registro restaura los parámetros con los que se generó ese disco; vuelve a resolver y aplicar, y guarda después como preajuste |
| El nuevo disco sigue saliendo curvado | Comprueba que aplicaste el resultado y creaste un nuevo objetivo pasando juntos los cinco parámetros geométricos; continúa midiendo con el registro propio del nuevo disco |

Volver al [README](README.es.md) · [guía completa de Calibración asistida](CALIBRATION.en.md) · [formato de preajustes de disco](DISC_PRESETS.md)
