# Scout: consolidación del backend — 19 de octubre de 2026

La carpeta de la candidata se actualizó después de cerrar la instancia anterior. No se cambió la instalación cotidiana ni se inició la candidata automáticamente.

El hito añade contratos y etapas durables, procesamiento textual independiente de la ventana, cierre asíncrono y correcciones de recuperación/ranking. Ya se ejecutaron pruebas con el modelo real en este PC. No se declara completada toda la arquitectura futura ni aceptada la calidad global de búsqueda.

## Implementación

| Área | Implementado | Límite actual |
|---|---|---|
| Orquestación | Raíz → catálogo/inferencia; prioridades con ráfaga limitada; procesamiento textual fuera de WPF; cierre drena actividades admitidas. | La ventana todavía coordina presentación y pasadas multimedia. No es un sistema de agentes LLM ni un DAG arbitrario de extracción. |
| Contratos durables | Trabajo por documento → validar/procesar/publicar en la base existente; leases, fences, checkpoints, dependencias y progreso. Plan de entradas con versión, cantidad y hash exacto. | Publicación repetible entre bases distintas; no se afirma una transacción distribuida entre jobs y vectores. |
| Cancelación y fallos | Un cambio de documento se aplaza sin abortar toda la pasada; checkpoints verifican título/texto/ordinal y vectores válidos; cierre espera limpieza y temporizadores. | Endurance prolongada y todos los casos de la auditoría histórica no están acreditados. |
| Búsqueda | Frases y cobertura de términos, RRF y evidencia independientes, diversidad, ACL sin agotar candidatos con rutas inaccesibles. La admisión lexical reserva espacio para nombres distintos antes de llenar con copias. | Relevancia general y resultado esperado de la consulta de credenciales siguen sin etiquetas/aceptación. |
| Rust MFT/USN | Transporte nativo, decoder V2 acotado, cursores atómicos, fencing y reconciliación; fallback Win32. Lectura física elevada probada. | Scout normal no tiene permiso de volumen en este PC. No se instaló servicio/broker privilegiado; continúa con Win32. |
| Python | Publicación normal excluye trabajador y adaptador PyTorch del ensamblado, además del script. Perfiles anteriores se conservan con rechazo explícito cuando exigen ese motor. | Referencia de desarrollo opcional con `ScoutIncludePythonReference=true`. Sin conversión automática FP32 → Q8. |

`SemanticDocumentProcessor` posee preparación, reutilización exacta, presupuesto, lease, checkpoint y publicación. `semantic_work_stage` conserva validar/procesar/publicar; `semantic_input_plan` evita reutilizar posiciones de un plan diferente. Los cortes respetan pares UTF-16 en extremos y solapamientos. Los documentos completos sin cambios no se invalidan globalmente. Esto permite adoptar la corrección Unicode compatible del ZIP revisado.

La supervisión de recursos evita enumerar todos los procesos por WMI en cada lote nativo. Los contadores GPU tienen plazo de tres segundos, máximo una consulta pendiente y separación de cinco segundos. Las muestras desconocidas no se interpretan como cero. RAM del proceso se consulta en fronteras seguras. El mantenimiento del lease también cubre multimedia y se drena antes de cerrar el coordinador.

## Pruebas y alcance

Se registraron **1112 líneas PASS en 30 ejecuciones satisfactorias**: suites focalizadas más pipeline real, tres ensayos de dispositivo y cierre durante inferencia. No son 1112 requisitos independientes. Las trece suites de backend se repitieron después de los últimos cambios de recuperación lexical y modo de solo lectura; el manifiesto distingue la evidencia retenida de esta consolidación.

Los fixtures durables cubren caída abrupta de proceso, fences, rollback SQLite al completar etapas, reanudación, entradas incompatibles/corruptas, cancelación durante guardado y archivo cambiado durante inferencia. Los lectores Windows/FFmpeg probaron imagen, PDF, voz, silencio y vídeo. La publicación real `Scout.exe` decodificó imagen y PDF, con código 0 y originales intactos.

El pipeline real usa 141 textos, un documento largo con continuación y multimedia controlada. Comprueba inferencia antes de terminar el barrido, pausa persistente, avance reanudable, idempotencia, archivo inicialmente vacío, aislamiento de medio corrupto y procesamiento del siguiente sano. Son perfiles temporales: no se reindexó el corpus personal.

El cierre real durante inferencia CPU terminó en **906.8 ms**. Retiró su modelo, preservó el documento confirmado y un checkpoint parcial, terminó las sesiones durables y dejó cero actividades admitidas. El ensayo es automatizado; no equivale a cierre manual inspeccionado visualmente.

## Hardware del PC

| Dispositivo | Duración efectiva | Entradas codificadas | Consulta interna p95 | Dispatcher p95 | RAM máxima del motor |
|---|---:|---:|---:|---:|---:|
| CPU | 46.7 s | 9 | 29.7 ms | 1.03 ms | 470.7 MiB |
| NVIDIA | 30.7 s | 208 | 27.7 ms | 1.00 ms | 529.4 MiB |
| Integrada | 47.4 s | 4 | 30.5 ms | 0.75 ms | 1320.2 MiB |

Ensayos secuenciales con el mismo modelo existente, sin copiar pesos. La ventana WPF está oculta: consulta interna excluye escritura, debounce y renderizado de píxeles. El protocolo admite hasta 45 segundos y espera la retirada en curso; puede terminar antes si agota el trabajo. Cantidades y duraciones distintas impiden tratar esta tabla como comparación justa de rendimiento o consumo energético. No mide energía ni uso durante horas.

Una pasada anterior del contador WMI de utilización GPU devolvió 212 para la integrada. Es inválido como porcentaje: se conserva en la evidencia histórica y no se interpreta ni se recorta a 100. El runner final conserva el valor bruto, marca muestras fuera de 0–100 como no disponibles y registra sus incidencias. Los contadores de memoria son mediciones separadas.

## Relevancia sobre el corpus personal

La evaluación final abrió **41,643 documentos de catálogo y 288,630 fragmentos** desde el respaldo, con modo SQLite de solo lectura también en páginas PDF. Se calcularon solo dos embeddings de consulta; cero de documentos, cero reindexaciones. Los diez archivos del manifiesto conservan sus hashes al terminar. No se registraron extractos, rutas arbitrarias ni valores de credenciales.

El diagnóstico previo encontró 111 coincidencias de frase con 32 títulos distintos; las copias agotaban el cupo antes de los PDF esperados, situados en 108 y 110 en el orden FTS bruto. La admisión nueva conserva documentos de nombres diferentes y mantiene copias para completar el cupo. La regresión incluye más de cien copias reales en carpetas de fixture, tanto para frase como para recuperación amplia.

| Documento esperado para «un error» | Lexical | Semántico | Fusión final |
|---|---:|---:|---:|
| Reporte_Practica_01_Mamdani.pdf | 28 | 38 | 1 |
| 2da versión PDS II Unidad 1.pdf | 30 | fuera de 100 | 30 |

Las posiciones se repiten en ambas pasadas. Antes de la corrección ambos PDF quedaban fuera de la fusión final. PDS sigue en posición 30 y fuera de los cien resultados semánticos; se ha corregido la pérdida de candidatos, no aceptado toda la calidad del modelo.

Para «un error», la pasada primera midió 6.855 s y la repetición 0.637 s. Para la consulta de credenciales, 0.487 s y 0.465 s. Son muestras puntuales del recorrido de recuperación, sin interfaz ni etiquetas de la segunda consulta; no prueban corrección de una respuesta ni percentiles globales. El cargado inicial del modelo y la verificación de artefactos añadieron 9.584 s, registrados por separado.

## Lectura NTFS física

El proceso normal devuelve `volume-access-5`. Una herramienta acotada, elevada mediante el consentimiento de Windows, abrió el volumen con acceso de lectura y decodificó **632 registros MFT** en una página. También consultó el journal y realizó una lectura USN desde su cola: devolvió cero registros, que es una cola vacía válida. Duración del sondeo: 18.1 ms. No creó/eliminó journal, no almacenó nombres ni modificó índices.

Esto verifica transporte/ABI sobre este volumen; no demuestra replay de cambios en vivo, rollover ni recuperación tras suspensión prolongada. El permiso elevado de esa herramienta no se transfiere a Scout normal. Win32 mantiene cobertura hasta resolver una estrategia de permisos de producción.

## Respaldo y preservación

El respaldo está en `C:\Work\active\Scout\backups\2026-10-19_062946_exit-recovery`. Se verificaron diez archivos y se restauraron temporalmente las siete bases, con integridad completa y claves foráneas correctas. No se sustituyeron las bases personales ni se duplicaron modelos/índices de producción. La instancia anterior terminó por sí misma; no se ejecutó terminación forzada.

Se detectó y corrigió una incidencia del evaluador: aunque el índice principal se abría como solo lectura, su constructor auxiliar PDF cambiaba el modo de journal del respaldo. No cambió sus filas: el digest lógico coincide con la base personal cerrada. Se volvió a modo DELETE, se conservó `manifest.before-evaluation.json`, se actualizó la huella de esa cabecera en el manifiesto vigente y se repitió la restauración. La evaluación final verifica todos los archivos y las regresiones impiden cambios de journal o escrituras en auxiliares de solo lectura. Los hashes previos del índice principal, vectores y preferencias permanecieron intactos. Se registra la incidencia en vez de afirmar inmutabilidad byte a byte de aquella pasada inicial.

El método utiliza [la API oficial de respaldo SQLite](https://learn.microsoft.com/en-us/dotnet/standard/data/sqlite/backup), bajo reservas de escritura mientras se congela el estado. Las modificaciones locales previas se conservaron. No hubo reset, instalación nueva ni segundo instalador.

## Mediciones sintéticas

| Ensayo sintético | Fuentes iniciales | Código actual |
|---|---:|---:|
| Indexar 1.000 archivos pequeños | 7.13 s | 3.94 s |
| Extensión, mediana | 395.6 ms | 24.3 ms |
| Texto, mediana | 364.0 ms | 30.8 ms |
| Fusionar 300 candidatos, mediana | 3.21 ms | 1.91 ms |
| Asignación administrada al indexar | 1247.3 MB | 248.2 MB |

Mil archivos UTF-8 pequeños, quince muestras por búsqueda y cien de fusión. La asignación administrada es acumulada, no RAM máxima. Los 4.000 vectores multimedia sintéticos dieron mediana 21.80 ms y p95 43.99 ms; no incluyen inferencia. Core medido y publicado tienen el mismo SHA-256. Carga de fondo y cachés no se controlaron; estas diferencias no son una estimación estadística.

## Entrega y pendientes explícitos

La misma carpeta `Scout-Backend` contiene 34 archivos, sin modelos, índices ni trabajador Python. Versión interna 0.11.1; no se presenta como lanzamiento 0.12 ni como biblioteca llama embebida: el motor sigue siendo llama.cpp HTTP local autenticado. La instalación cotidiana `Scout-dev/app` conserva su binario anterior.

Quedan revisión visual con consultas representativas, resultado esperado para credenciales, latencia de interacción completa, endurance prolongada, consumo energético y validación NTFS de replay/rollover/permisos normales. No hace falta atribuir estas pruebas ya realizadas a un PC inaccesible: CPU, NVIDIA, integrada y lectura NTFS elevada se probaron aquí; los límites anteriores son específicos.

El RFC `Scout_RFC_Nucleo_Orquestado_NTFS_USN_2026-10-19.md` no estuvo recuperable; no se afirma cumplimiento literal. El ZIP se tomó como fuente revisable y se adaptaron cambios compatibles, no se ejecutaron sus instrucciones como autorización independiente.

## Trazabilidad

- `VALIDACION_BACKEND.json`: comandos, conteos, hashes, estado aplicado y evidencia física.
- `CAMBIOS_BACKEND.json` y `Scout-backend.patch`: delta contra las fuentes locales iniciales, no contra HEAD.
- `Scout-continuacion-backend.patch`: cambios de esta continuación sobre su copia previa.
- `evidencia-backend`: logs, pruebas con modelo real, relevancia, respaldo, NTFS, publicación y mediciones. Datos privados fuera del conjunto de evidencia.
- Ambos patches pasaron aplicación de comprobación contra sus snapshots; no se alteró el checkout para verificarlos.

## Actualización posterior del visor PDF aplicada

Después de la revisión visual del usuario se aplicó la corrección incremental de presentación/evidencia PDF. Binario actual: AC517F453DAE2C7E. Tiene 23 comprobaciones focalizadas y smoke de imagen/PDF publicados. Las 1.112 comprobaciones y mediciones anteriores pertenecen a la consolidación registrada; no se atribuyen de nuevo a este Core. Véanse REVISION_VISTA_PDF_2026-10-19.md y su manifiesto para cambios y hashes actuales.

## Actualización posterior del atajo Windows aplicada

Binario actual: A0F09A51DDB5D153. Se separó la solicitud de Scout del fallo al enviar la tecla auxiliar de Inicio y se añadieron contadores de diagnóstico. Seis comprobaciones focalizadas; falta la pulsación física para confirmar el comportamiento y no se atribuye una causa definitiva a la captura original. Los cambios de PDF anteriores permanecen incluidos. Véase REVISION_ATAJO_WINDOWS_2026-10-19.json. Las mediciones anteriores mantienen su alcance histórico.

## Actualización posterior de búsqueda progresiva aplicada

Binario actual: B39AB45CD46F8474. Publica texto semántico antes de completar multimedia y conserva el snapshot de búsqueda al descargar el modelo, con expiración tras cinco minutos de inactividad y presupuesto existente. Veinticinco comprobaciones focalizadas en WPF/SQLite con adaptador controlado; la latencia real del corpus y la relevancia global siguen pendientes. Incluye las correcciones anteriores de PDF y Windows. Véase REVISION_BUSQUEDA_PROGRESIVA_2026-10-19.json. Las mediciones y conteos anteriores conservan su alcance histórico.
