# Scout — investigación de calidad, ciclo de vida y recuperación

Estado: correcciones aplicadas en `C:\Work\active\Scout\Scout-dev\app\Scout.exe` y en la misma candidata Scout-Backend. El primer hito completo continúa abierto. No se creó instalador ni otro índice/modelo de producción.

## Causas comprobadas y correcciones

1. **Candidatos descartados antes de fusionar fuentes.** En el índice real, «un error» tenía 127 coincidencias de frase: los PDF conocidos ocupaban puestos 124 y 126. El canal de texto admitía 100 y después impedía añadir resultados por página. Se mantienen presupuestos independientes para texto y páginas, se verifica la frase completa en páginas y se fusionan rangos mediante RRF antes del límite final de 100. No se codificaron títulos, consultas o carpetas personales para favorecerlos. Se conservan ACL, vigencia, extractos y localizador de página.
2. **Invalidación global por cambios pequeños.** Cualquier modificación confirmada reconstruía unos 305 MiB de vectores. Se añadió un registro durable circular de 8192 cambios. La caché puede reemplazar solo los documentos afectados, sin copiar íntegro el payload anterior; se cargan exclusivamente sus vectores. Hay reconstrucción completa ante huecos, cambios de identidad/perfil, lotes grandes o presupuesto insuficiente. Los cambios y el registro comparten la transacción de publicación; rollback y migración fueron probados. La comparación sigue siendo exacta contra el recorrido SQL, sin ANN, cambios de modelo ni pérdida deliberada de resultados.
3. **Ciclo del motor ligado al fin de una pasada.** Se retiraba el proceso al terminar la indexación y la siguiente consulta podía pagar otra preparación. Ahora la sesión mantiene la gracia de inactividad existente; error, parada explícita y cierre conservan su retirada segura. La fábrica del runtime ya no vuelve a leer todo el GGUF: el backend verifica todos los artefactos inmediatamente antes de ejecutarlos, y la enumeración verifica ejecutable/dependencias antes de usarlos.
4. **Planificación que releía cuerpos y cancelación incompleta.** Se calculaba `length(trim(body))` pese a existir `body_has_text` mantenido por triggers. La planificación usa el metadato durable y puede interrumpir su comando SQLite; una interrupción por cancelación se devuelve como cancelación. No se invalida ni reextrae todo el corpus.
5. **Contadores GPU de Windows dentro de la ruta interactiva.** La medición aisló 3018 ms en WMI y solo 177 ms en recuperación textual. El muestreo single-flight sigue en segundo plano con espera breve para el llamador; una muestra pendiente se declara pendiente y una anterior se conserva solo para el mismo proceso. Se mantienen controles baratos de RAM por frontera y los límites del Job nativo; los contadores GPU siguen siendo observacionales, no un límite duro del asignador.

## Mediciones reales y alcance

Compilación final Scout.dll `8AEEF1BFC85541E5BA0B02E87F435F5FB82698557DD9F0F5ECAD162866870812`; Core `610BF31BC6DD20CF276972FA899DB4E6AB32281B5C52E19775E78629ECF4C136`.

| Medición de «un error» | Primera consulta de esta sesión | Repetición |
|---|---:|---:|
| Frase textual lista, etapa interna | 1804,7 ms | 354,1 ms |
| Consulta interactiva completa | 22.307,9 ms | 2641,5 ms |
| Recuperación textual vectorial | 15.333 ms | 196 ms |
| Construcción del snapshot | 13.273 ms | 0 ms |
| Comprobación de recursos | 14 ms | 77 ms |

Computer Use confirmó visualmente ambos PDF en los primeros resultados a los 4603 ms mientras seguía la búsqueda semántica. Esta es una cota de observación, no una medición del instante exacto del primer píxel. El diagnóstico mide la etapa de frase, sin convertirla automáticamente en tiempo visual. Los PDF quedaron finalmente en puestos 1 y 2. Una carga y una reutilización del snapshot; no hubo un refresco parcial observado en esta pareja de consultas. El refresco parcial se verificó con fixtures, cambios desde otra conexión y oracle SQL, incluyendo adición, modificación, eliminación, cambio de perfil/raíz, vector malformado, rollback, hueco del anillo y presupuesto.

El modelo ya podía estar preparado por la indexación automática. El trabajo de fondo continuó y no se controló la caché de disco de Windows. Dos muestras no certifican p95 ni permiten atribuir un porcentaje causal controlado frente a sesiones previas. La primera recuperación completa sigue siendo lenta: cargar los vectores consumió 13,3 s y es trabajo pendiente.

El sondeo de solo lectura de cuatro consultas está en `evidencia-calidad-latencia/live-lexical.json`: «un error» recuperó ambos PDF sin modelo en 388,8 ms, rangos 4 y 7 y páginas 17/20. `edge` tardó 6,97 s y `network` 5,11 s en contenido amplio; `sonidos`, 187 ms. Son mediciones del canal lexical, sin aplicaciones, inferencia o tiempo visual, y no certifican relevancia de esas otras consultas.

La vista PDF fue comprobada sobre el documento real: página 20 y glifos resaltados. Se observó otro límite existente: «Ir a coincidencia» vuelve al inicio de la página; fue necesario desplazarla para ver el pasaje. Queda registrado para corrección, no se presenta como navegación resuelta.

## Código mantenible y pruebas

La invalidación durable vive en `SemanticStore.SearchChanges.cs`; la fusión lexical y contrato de frase, en `ContentCandidateFusion.cs`; el ciclo del modelo y sus mediciones se mantienen en el host. Las nuevas pruebas son específicas de los contratos que cambiaron. El patch contiene solo el delta de esta investigación sobre el estado local anterior, sin reemplazar el resto de modificaciones preexistentes.

Pruebas: 59 de recuperación, 83 de fusión, 37 de índice, 57 de backend y 60 del adaptador llama.cpp controlado; host WPF final y PDF se detallan en el manifiesto y logs. Las verificaciones del adaptador no ejecutan GPU real; la interfaz sí usó el modelo nativo y corpus existentes. Los 1112 controles históricos de la consolidación inicial no se reasignan a este binario. La consulta de vulnerabilidades de NuGet volvió a indicar NU1900; no constituye una auditoría de dependencias completa.

## Conservación y despliegue

Antes de la migración se respaldaron el índice nativo cerrado, preferencias y binarios en `C:\Work\active\Scout\backups\2026-10-19_before_incremental_query`. La comprobación del respaldo se conserva en evidencia. Se añadió metadata de cambios dentro del mismo índice, sin duplicar vectores ni generar embeddings de nuevo por la migración. La indexación automática siguió incorporando cambios normales.

Los dos accesos existentes de Inicio y escritorio apuntaban a la versión instalada antigua. Se guardaron sus archivos `.lnk` y se dirigieron a la ruta de app indicada por el usuario. No se creó una segunda entrada ni se alteraron argumentos de inicio.

## Situación del primer hito

| Área original | Estado comprobado en esta investigación |
|---|---|
| Orquestación y contratos durables | Se conserva la orquestación existente; se añadió invalidación durable, transaccional y acotada. El planificador no constituye todavía una prioridad global de todo el I/O. |
| Cancelación y fallos | Se corrigió cancelación de planificación SQLite y retirada del modelo; se probaron rollback, huecos y cierre WPF. No se certifican todos los fallos de disco/energía físicos. |
| Recuperación y ranking | Corregida la pérdida de candidatos por páginas; consultas conocidas medidas y presentadas. Recuperación amplia y primera carga vectorial siguen pendientes. |
| Rust MFT/USN y Win32 | Backend actual verifica acceso normal denegado con `volume-access-5` y fallback explícito. No se añade una validación de replay USN elevado o servicio privilegiado. |
| Python fuera de producción | Se conserva la compilación nativa; WPF comprueba ausencia del worker/adaptador Python en la asamblea de producción. Scripts de desarrollo y pruebas pueden usar Python. |
| Datos y una sola entrega | Misma carpeta app y candidata existente, sin otro instalador, modelo o índice de producción. Backups y fixtures son evidencia, no índices operativos alternativos. |

La aceptación completa requiere reducir la primera carga de recuperación, medir más consultas con relevancia juzgada, revisar la competencia de catálogo/SQLite y corregir la navegación al pasaje. No se asigna un porcentaje de finalización inventado al hito.

Al terminar, Scout y su modelo cerraron de forma natural. Se abrió el acceso corregido del escritorio y se verificó el proceso en Scout-dev/app, sin --show-in-taskbar. La opción temporal quedó retirada. El respaldo nativo devolvió quick_check=ok y conserva 20.682 documentos y 290.330 fragmentos. Patch comprobado contra el snapshot previo con --ignore-whitespace para sus finales de línea mezclados.
