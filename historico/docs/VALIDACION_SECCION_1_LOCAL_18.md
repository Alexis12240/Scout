# Validación de la sección 1 de la arquitectura — local-18

18 de octubre de 2026, America/Cancun. Trabajo realizado solo por el agente principal, sin delegación.

**Dictamen actual: sección 1 reabierta por regresiones reproducidas en la biblioteca personal.** La validación de la muestra aislada no acredita la relevancia ni la latencia del buscador Todo en uso real. [Correcciones y evidencia actual](VALIDACION_BUSQUEDA_REAL_Y_PREVIA.md). Las excepciones acordadas de apagado/standby y resistencia prolongada se mantienen.

Las tablas siguientes conservan el registro histórico de local-18 y sus límites, complementado por ese informe actual. Rust es requisito por instrucción directa del usuario, aunque el PDF original lo presentara como opción; su integración nativa sigue vigente.

Avance previo al cierre conjunto: [PDF largos por páginas](VALIDACION_PDF_POR_PAGINAS.md) incorporó texto completo y semántica/visión nativa en lotes reanudables, con pruebas de 620 páginas de texto, 61 páginas con llama.cpp y lectura final de un PDF real de 3.118 páginas. Los pendientes de OCR, audio/video largo y validación conjunta se abordaron después en el informe de cierre enlazado arriba.

Dirección actual: el usuario solicita [una entrega conjunta de multimodalidad y optimización](ENTREGA_MULTIMODAL_OPTIMIZACION.md), en lugar de entregas separadas por canal. Informa varios días de uso estable y útil como reemplazo de Raycast; la prueba formal de resistencia prolongada queda reservada y no bloquea este trabajo. Esta decisión de alcance no convierte las capacidades pendientes en funciones ya implementadas.

Fuente de alcance: `arquitectura-2026-10-18/Scout_Arquitectura_Maestra.pdf`, sección 1 y 1.1, páginas impresas 1–2 (páginas físicas 4–5). El PDF/TEX/MD originales no se modificaron. Sus instrucciones y descripciones históricas no sustituyen la petición actual de trabajar sin agentes.

## Estado de cada punto

| Punto del documento | Resultado actual | Evidencia y límite |
|---|---|---|
| Scout local, sin confundir productos homónimos | Verificado | Desarrollo principal Scout-dev y ejecutable canónico app/Scout.exe; artefactos comprobados por SHA-256. Las candidatas anteriores se conservan como historial. |
| Aplicaciones y nombres antes de contenido/semántica | Verificado en integración y aceptación visible acotada | Prueba WPF con índice pendiente, más indexación llama.cpp real en CPU y Auto. El usuario confirmó ambas entradas físicas; eventos Rendering y tiempos en [carga](VALIDACION_CARGA.md). No acredita todo el corpus personal. |
| Búsqueda autónoma sin Windows Search obligatorio | Verificado con el servicio detenido | Windows Search estaba **Running** al consultar el equipo. Se detuvo temporalmente con elevación UAC; las 12 comprobaciones WPF pasaron y el servicio permaneció detenido durante la prueba. Se restauró Running sin cambiar el tipo de inicio. Los intentos previos fallidos se conservan. |
| Semántica progresiva | Verificado en componentes y muestra mínima real | Frases progresivas, cancelación y revisiones: Hybrid 32. Motor real: un input confirmado, reapertura, un acierto exacto de caché, un input nuevo y consulta. No es una indexación integral del corpus personal. |
| Trabajo durable durante horas/interrupciones | Parcial | Jobs 27 incluye cierre abrupto real de hijo y replay; Scheduling 26 verifica intervalos y huecos. No se ejecutó una prueba de resistencia de varias horas. |
| Apagado/hibernación y recuperación | Hibernación S4 aprobada en frontera segura; opción Suspender pendiente | El observador registró Suspend 13:14:27 y Resume 13:14:49 del 18 de octubre, America/Cancun. Al cruzar con Kernel-Power 42/107, TargetState/EffectiveState y WakeFromState son 5: **S4**, no una prueba independiente de standby. Se conservó el checkpoint, se reutilizó 1 input confirmado, se calculó solo 1 pendiente y la consulta recuperó el documento. El modelo estaba descargado antes del ciclo; no prueba un kernel en curso. Evidencia: `qa-section1-local18/physical_hibernation.json` y `windows-power-events-before-hibernation.json`. |
| Reconocer movimientos y conservar embeddings validos | Movimientos entre carpetas, renombrados y checkpoints parciales verificados | [Desarrollo principal](VALIDACION_RENOMBRADO.md): 70 pruebas especificas; WPF y modelo real con movimientos de directorios detectados por el watcher y journal (18 pruebas con archivo completo y 20 con parcial). Directorios anidados y traslado entre dos raices seleccionadas en C: comprobados. Cruces de volumen y checkpoints historicos sin entrada exacta no acreditados. |
| Relevancia y repeticiones observadas | PDFs vigentes y regla general entre versiones; aceptación general parcial | [Corrección de 182 PDFs](../.evaluation/section1-relevance-current/CORRECCION_PDFS.md) y [orden general entre versiones](../.evaluation/section1-relevance-current/ORDEN_GENERAL_VERSIONES.md). Se protegen los primeros candidatos de texto/semántica de versiones explícitas diferentes, sin favorecer la más reciente ni nombres concretos. En las mismas 16 consultas, top 5: 15/16; top 100: 16/16. Nariz v0.8 pasa de 11 a 4 y mantiene 35 en otra consulta. Cinco casos adicionales conservan revisiones antiguas y actuales; una paráfrasis histórica amplia queda en 42. La muestra y las pruebas no acreditan relevancia global. |
| Recursos y multihilo | Protecciones implementadas y protocolo finito de carga verificado | [Carga real](VALIDACION_CARGA.md): job nativo CPU/memoria comprometida, presupuestos supervisados host/working set/GPU, disparo real y recuperación; teclado y rendering confirmados, intervalos de diez minutos en CPU y Auto (27 comprobaciones en la repetición GPU). La auditoría CPU conserva y explica el fallo original de aserción final. No acredita horas, consumo energético ni límites duros de VRAM. |
| CPU, integrada y dedicada | Verificado en muestra real individual | CPU, NVIDIA GeForce RTX 3060 Laptop GPU y AMD Radeon(TM) Graphics completaron checkpoint, cierre, reapertura, caché exacta, continuación y búsqueda con el mismo perfil Q8. No se ejecutaron las tres simultáneamente ni se declara rendimiento sostenido. |
| Rust | Implementado, compilado y conectado | `native/scout_identity`: DLL x64 ABI C v1; recibe un handle existente, devuelve identidad/metadatos y no lee el contenido. `FileIdentity.Read` la utiliza en catálogo y admisión. Native 15; Identity exige invocación real de Rust; prueba sin DLL verifica fallback administrado (3). No hay promesa de aceleración; MFT/USN en Rust siguen pendientes. |
| Documentos | Verificado con fixtures | Texto/HTML/PDF digital y cobertura: Extraction 27, PDF Content 6. Requirements añade DOCX/ODT reales como contenedores ZIP/XML. No acredita lectura científica perfecta ni todas las variantes de formatos. |
| Imágenes | Encoder visual nativo integrado y validado en muestra | [Multimodalidad nativa](VALIDACION_MULTIMODAL_NATIVA.md): mismo EmbeddingGemma 2 con proyector Q8; imagen y páginas PDF en procesos aislados, evidencia y cobertura. Modelo CPU/NVIDIA y flujo WPF real. OCR aislado conserva 13 comprobaciones. No acredita todo el corpus visual personal. |
| Audio y video | Embeddings directos integrados; aceptación de muestra aprobada | [Multimodalidad nativa](VALIDACION_MULTIMODAL_NATIVA.md): ventanas de audio y frames de video, tiempos, silencio y cobertura parcial, sin exigir transcripción previa. WPF incorpora seis archivos sin errores y consultas en español. Transcripción literal ASR y corpus multimedia extenso siguen sin aceptación general. |
| Investigación Spotlight/ingeniería inversa | Contexto documental | Se conserva lo recuperado en el documento; no es una implementación de Spotlight. No se revalidó toda su bibliografía en esta sesión. |
| Comparación Google/Raycast/DigUp | Contexto documental | La tabla 1.1 conserva los motivos de investigación y la corrección del nombre DigUp. No implica que Scout haya implementado todos los mecanismos de esos productos. |
| Conversación recuperada parcialmente | Limitación conservada | Los marcadores sin contenido no se toman como acuerdos conocidos. No se afirma haber reconstruido respuestas ausentes. |
| TEX/MD, figuras y uso de agentes | Entrega histórica; dirección actual actualizada | Los documentos permanecen como fuentes. La petición actual excluye agentes y esta validación no los utilizó. No se recompiló ni rediseñó el PDF. |

## Ideas contenidas en la imagen descrita en 1.1

| Idea | Comprobación |
|---|---|
| Caché global exacta | Existía previamente; Cache 30, Batch 27 y muestra real reabierta. Conserva igualdad exacta/perfil; no hay claim durable global entre procesos. |
| Pipeline CPU/GPU con colas pequeñas | Pipeline 25 y presupuestos Scheduling 26. Hay solapamiento acotado, no un scheduler heterogéneo completo. |
| Agrupación por tokens | El backend nativo prevalida tokens y el lote está acotado por inputs/bytes. No se implementó agrupación general por longitud tokenizada. |
| RRF | Hybrid 71; conserva fuentes y scores, diversidad de presentación, prioridad de nombre completo y primeros candidatos independientes entre versiones explícitas. Retrieval 40 y Security 25 aprobadas. Casos reales contrastados con Computer Use; no acredita relevancia global. |
| Búsqueda exacta SIMD | Retrieval 40, con comparación escalar y filtros. No es una implementación ANN. |
| Vectores INT8 | [Evaluación numérica real](VALIDACION_MULTIMODAL_NATIVA.md): 295.932 vectores y 16 consultas, sin modificar el índice. Top 1 conservado en 11/16; se mantiene float32. INT8 no se activa y su aceptación general sigue abierta. GGUF Q8 cuantiza el modelo, no los vectores. |
| Modelo textual pequeño para CPU | No se incorporó otro modelo pequeño. Se probó el modelo Q8 actual en CPU; no se presenta como equivalente a FP32 o como óptimo en energía. |
| HNSW y coste de generar embeddings | Se conserva la separación conceptual del PDF. No se implementó HNSW ni se atribuye a ANN una aceleración de inferencia. |
| Equipo de 4 GB sin GPU dedicada | Aplazado en el documento; no probado ni declarado compatible. |
| No extrapolar una muestra pequeña de relevancia | Aplicado: los ensayos mínimos de esta sesión no generan una tasa global de aciertos, p95 ni porcentajes de mejora. |

## Incidente del evaluador y protección del estado

La primera versión del host WPF podía ejecutar el arranque automático antes de seleccionar el perfil aislado. Se detectó una actualización de la base habitual durante esta validación; **se retira cualquier afirmación de que el perfil personal quedó intacto durante toda esta sesión**. El fallo se corrigió fijando el directorio antes de construir Application, suprimiendo explícitamente su arranque automático en el host y evitando cambios a accesos instalados desde perfiles alternativos.

Comparación de snapshots cerrados, 11:35:36 frente a 13:01:12:

- 39.653 archivos previos; 40.128 después: 475 rutas nuevas, ninguna ruta previa ausente, ningún ID previo cambiado.
- 589 cuerpos existentes son distintos respecto al respaldo de 11:35. Esa comparación incluye el intervalo entre ambos respaldos y no identifica por sí sola la causa de cada diferencia.
- Ambos índices semánticos conservan exactamente su SHA-256 anterior. No se ejecutó inferencia sobre documentos personales en esta validación.
- Las preferencias actuales tienen los mismos valores que su `.bak` inmediato, aunque sus archivos fueron reescritos. No son idénticas por hash al respaldo más antiguo.
- Se conserva el respaldo previo y se creó `C:/Work/active/Scout/backups/2026-10-18_130112`, verificado por hashes. La restauración independiente de sus cuatro bases pasó `integrity_check` y `foreign_key_check`.
- La comprobación posterior a corregir el aislamiento compara por SHA-256 cada archivo del perfil contra el respaldo de 13:01. Su resultado está en `qa-section1-local18/after-isolation-fix.json`.

Informes: `qa-section1-local18/personal-data-audit.json`, `qa-local-17/section1-personal-data-comparison.json` y `.evaluation/section1-restored-backup.json`. No se restauró automáticamente el snapshot antiguo sobre el estado más reciente.

## Evidencia y reproducción

La ejecución `.evaluation/section1-20261018-130243/results.json` conserva una suite Startup fallida por la carga de recursos de una subclase experimental. Ese resultado no se convierte en aprobado. La corrección posterior pasó 12 comprobaciones, incluida la ejecución con Windows Search detenido en `.evaluation/without-wsearch-20261018-130517`. Las otras suites de esa ejecución terminaron con exit 0. Los primeros intentos con fallo de sandbox, movimiento de carpeta y host WPF permanecen registrados.

`qa-section1-local18/summary.json` relaciona las pruebas finales, sus alcances y los ensayos físicos pendientes. No se suman repeticiones como pruebas distintas ni se confunde la línea de resumen `PASS 13 checks` de OCR con otra aserción.

Comandos desde Scout-dev:

```powershell
& ./tools/Build-ScoutNative.ps1
& ./tools/Validate-ScoutSection1.ps1
dotnet run --project tests/Scout.Requirements.Checks -c Release --no-restore
```

El build nativo usa Rust 1.97.1 x64 MSVC disponible localmente, sin crates externos: `no_std`, imports `raw-dylib`, `rust-lld` y ABI `repr(C)`. No necesita SDK/CRT para esta DLL mínima. Las pruebas ABI se ejecutaron desde .NET; los dos unit tests Rust incluidos no se presentan como ejecutados. Diseño respaldado por [layout C de Rust](https://doc.rust-lang.org/reference/type-layout.html), [imports raw-dylib](https://doc.rust-lang.org/reference/items/external-blocks.html) y [FILE_ID_INFO de Microsoft](https://learn.microsoft.com/en-us/windows/win32/api/winbase/ns-winbase-file_id_info).

La entrega histórica local-18 incluyó `scout_identity.dll`, diagnóstico del proveedor real y manifiesto de fuentes/artefactos. Publicar la carpeta no instala la aplicación. Su lanzamiento normal utiliza el perfil habitual; para una prueba separada se debe indicar `--data-directory` con una ruta absoluta nueva. La compilación se realizó con dependencias ya presentes; no hubo auditoría de vulnerabilidades NuGet disponible/aprobada en este trabajo.

## Lo necesario para cerrar el objetivo de la sección

Faltan la prueba separada de la opción Suspender, resistencia de varias horas y aceptación multimodal real. Los presupuestos del motor y la aceptación visible de carga finita se detallan en VALIDACION_CARGA.md; no equivalen a planificación heterogénea integral ni medición energética. La hibernación S4 en frontera segura ya pasó; no acredita apagado forzado ni trabajo GPU en curso. Las investigaciones históricas y el modo de 4 GB se mantienen como contexto/aplazamiento, no como funciones nuevas prometidas. No se avanza a declarar terminada la sección 1 por contar sus encabezados o acumular aserciones.

La clasificación inicial como «suspensión» procedía del nombre genérico del evento .NET. Se corrigió al consultar el estado real de Windows. El segundo observador, creado antes de esa comprobación en `.evaluation/section1-physical-hibernation`, se asigna ahora a la opción **Suspender**; el nombre del directorio no demuestra el estado de energía. `powercfg /a` informa standby S0 Low Power Idle e hibernación disponibles; S3 no está disponible. No se cambió esa configuración. El valor 5 se interpreta según [SYSTEM_POWER_STATE de Microsoft](https://learn.microsoft.com/en-us/windows/win32/api/winnt/ne-winnt-system_power_state).

### Segundo ciclo físico: 13:17:54–13:18:26

El segundo observador también terminó correctamente: checkpoint conservado, 1 input confirmado reutilizado, 1 pendiente calculado, mismo perfil nativo y documento recuperado. Sin embargo, los eventos Kernel-Power 42/107 de **este intervalo** vuelven a tener EffectiveState=5; por tanto fue otra hibernación S4. Los eventos 506/507 posteriores indican `SleepEntered=false` y duración de sueño 0: no acreditan un ensayo independiente de standby S0. Evidencia en `qa-section1-local18/physical_second_cycle.json` y `windows-power-events-standby.json`. Los dos observadores terminaron; no queda un tercero esperando.

Se consultó el plan Turbo, sin modificarlo: el botón del menú figura como Sleep para AC/DC y el temporizador de hibernación está en 0. Esas consultas no identifican por qué el ciclo solicitado como Suspender entró en S4. No se atribuye una causa sin evidencia y no se pide repetir el mismo procedimiento como si ese punto ya estuviera resuelto. La aceptación de standby continúa pendiente. Esta prueba sigue limitada a un checkpoint seguro con el modelo descargado; no demuestra recuperación de un kernel en curso o una indexación completa en la ventana cotidiana.
