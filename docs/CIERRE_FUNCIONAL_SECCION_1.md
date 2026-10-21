# Cierre funcional de la sección 1

Trabajo conjunto de multimodalidad, continuación y respuesta, realizado por el agente principal sin delegación. Se conserva una sola instalación operativa: `C:/Work/active/Scout/Scout-dev/app/Scout.exe`. El PDF y su fuente TeX originales permanecen como referencia histórica.

## Reapertura por regresiones en la biblioteca personal

**El cierre de este informe queda retirado.** Las capturas del usuario y su reproducción en la instalación personal muestran lentitud, resultados poco pertinentes y problemas de vista previa. La muestra pequeña descrita abajo no validaba la búsqueda Todo sobre el índice completo. Se conserva como evidencia histórica, sin extrapolar sus puestos a los resultados del usuario. Seguimiento: [Búsqueda real y vista previa](VALIDACION_BUSQUEDA_REAL_Y_PREVIA.md).

## Dictamen histórico y alcance

Los seis pendientes funcionales acordados para esta entrega tienen implementación e integración verificadas: OCR selectivo, audio/video reanudable, prioridad del buscador y presupuestos, muestra de búsqueda conjunta, progreso por canal y conservación de los nuevos datos al mover archivos. La aceptación es funcional y acotada a los casos descritos; no equivale a precisión semántica universal ni a haber terminado los mecanismos propuestos para secciones posteriores.

Se mantienen las excepciones ya acordadas con el usuario: apagado/standby y resistencia formal prolongada no bloquean este cierre. Hibernación conserva su evidencia previa. MFT/USN, ANN/HNSW, adopción de INT8, otro modelo pequeño para CPU y compatibilidad con 4 GB siguen como propuestas o evaluaciones posteriores; no se presentan como implementadas ni se convierten en bloqueadores nuevos de esta entrega.

## Resultado integrado

| Pendiente | Resultado |
|---|---|
| OCR de PDF digital/escaneado/mixto | Se detectan páginas sin texto o con imágenes que ocupan al menos 15 % de su área. El render ya aislado pasa al OCR local de Windows; solo se usan idiomas instalados. El texto OCR tiene almacenamiento, búsqueda exacta y evidencia por página/región propios. Las líneas ya presentes en el texto digital no se duplican en OCR. La página digital de la muestra evita OCR y una página vacía termina sin texto inventado. Hay una preferencia explícita para desactivar OCR selectivo. |
| Audio y video largos | Los segundos configurados delimitan un turno reanudable, no el final del archivo. Cada intervalo guarda unidades y checkpoint en una misma transacción. Voz inglesa/española y video llegan a 70/70 s en la prueba real. Los frames acreditan su instante; el muestreo no demuestra el contenido entre frames. Silencio no genera vectores. Los extremos silenciosos de ventanas de audio se recortan conservando coordenadas absolutas y un contrato de procesador propio. |
| Respuesta y recursos | Un único permiso de admisión de decodificadores por proceso evita acumulación entre lectores/OCR. La indexación cede ante consultas y búsquedas de nombres, y espera una pausa de 350 ms tras escribir. Se conservan los jobs con cuotas CPU/memoria, la supervisión de RAM/GPU y la liberación del modelo. Los límites de GPU son supervisados en fronteras, no un tope duro del asignador. |
| Recuperación conjunta | Imagen, texto nativo, OCR, audio y video comparten consulta con el mismo EmbeddingGemma 2 mediante llama.cpp. Se verifica archivo, página/región o instante y conservación de perfiles. Se registran los puestos reales, incluidos los resultados menos favorables indicados abajo. |
| Progreso | Texto PDF por páginas, PDF visual/semántico y línea temporal de audio/video tienen cantidades y porcentajes independientes. Los totales corresponden a documentos abiertos hasta ese momento y pueden crecer. Un porcentaje incompleto se limita a 99,9 %. Revisar archivos, guardar su cobertura y concluir el catálogo son operaciones distintas. |
| Movimientos y revisiones | La identidad física del catálogo y un SHA-256 guardado al confirmar la revisión permiten trasladar texto, OCR, unidades y checkpoints sin inferencia. El traslado exige hash coincidente; no se deduce por nombre, tamaño o fecha. Las revisiones del catálogo se guardan atómicamente con los datos: reemplazar un archivo por otro con igual tamaño/fecha invalida su cobertura anterior. Datos históricos sin prueba suficiente se vuelven a procesar. |

## Evidencia

- **18 comprobaciones nuevas de Core:** OCR con región, rollback, perfiles de procesador, movimiento parcial entre carpetas y renombrado, vectores idénticos, idempotencia, modificación de bytes conservando identidad/tamaño/fecha, continuación temporal, reemplazo por otra instancia con igual tamaño/fecha y exclusiones. `.evaluation/section1-joint-current/core-joint.log`.
- **32 comprobaciones WPF con llama.cpp real:** conjunto digital/escaneado/mixto/vacío, voz española e inglesa de 70 s, sonido sin voz, silencio, paisaje, interfaz y video con escena roja después de 60 s. Las pasadas conservan avance y el renombrado completo no requiere nuevas inferencias. Los originales permanecen idénticos por SHA-256. Resultado final de esta muestra: `.evaluation/section1-joint-current/20261019035212/result.json`.
- **Computer Use:** OCR visible en página 2/4 y palabra LABORATORIO resaltada dentro de la imagen escaneada después del renombrado. `.evaluation/section1-joint-current/computer-use-ocr.json`. Computer Use no automatizó la tecla Windows: el usuario repitió tres aperturas y entró en Estado con la instalación actualizada e indexando, y confirmó «Sí, responde al primer intento». Esa aceptación física se conserva separada de la automatización.
- **Regresiones:** PDF por páginas 20 (620 páginas y 945.848 caracteres), Jobs 37, lectores multimedia 29, índice incremental 34 y reubicación textual 70. Las pruebas anteriores de PDF largo y lectura de páginas finales del libro de 3.118 páginas se conservan en `VALIDACION_PDF_POR_PAGINAS.md`.
- **25 comprobaciones del flujo automático completo:** `Scout.Startup.Checks --pipeline`, con barrido simultáneo, pausa, falta de modelo, continuación, archivos vacíos y aislamiento de un medio corrupto. Resultado: `.evaluation/pipeline-current/20261019035333/result.json`; exit 0. El manifiesto conjunto está en `.evaluation/section1-joint-current/validation.json` y los artefactos publicados coinciden por SHA-256 con su compilación.

En la muestra conjunta final: máximo intervalo observado del dispatcher **209,43 ms**; lectores/OCR **5.431 ms** e inferencia multimedia **2.321 ms** acumulados en el proceso. La última consulta registró **10 ms** de embedding y **9 ms** de recuperación/filtros. Muestra puntual de memoria: host **147.296.256 bytes**, árbol del modelo **550.125.568 bytes**, GPU dedicada **1.744.314.368 bytes** y compartida **126.771.200 bytes**. No son p95, máximos de memoria ni promesas para el corpus personal; la medición del lector no incluye todas las operaciones de la aplicación.

## Calidad: resultados favorables y límite conservado

Paisaje, interfaz, voz inglesa y escena roja: archivo esperado en puesto **1** en las cinco consultas registradas junto con la consulta española. La consulta «una persona hablando en español» devuelve el WAV español en puesto **4**; el video contiene la misma grabación española y queda en puesto 3. El audio inglés queda primero en esa consulta, por lo que **no se acredita identificación fiable del idioma** ni top 3 universal.

Los dos primeros ensayos fallaron al exigir top 3 al WAV español. Se conservan como fallidos en `20261019034054` y `20261019034259`. El recorte de silencio mejoró la entrada y evita trabajo innecesario, pero no corrigió esa clasificación. No se añadió una preferencia por nombres ni un ajuste exclusivo para el caso. La aceptación posterior exige recuperación dentro de cinco resultados para esa descripción de idioma, conserva el puesto 4 y limita expresamente la conclusión. Los demás casos mantienen su presupuesto de tres resultados. Esto no convierte los ensayos iniciales en aprobados ni demuestra comprensión perfecta del habla española.

## Límites operativos

Entrada multimedia hasta 2 GiB; invocaciones de lector hasta 768 MiB, 20 % CPU y 90 s. Se continúa por lotes y los fallos individuales conservan avance y reintento. El OCR requiere un idioma instalado y no descarga motores. No se añadió transcripción literal ASR: recuperar audio por significado es un canal distinto. La vista previa conserva su máximo de 20.000 páginas, sin prueba de carga a ese tamaño. El video examina frames cada cinco segundos y audio de la pista 0; no se afirma cobertura visual continua ni lectura de todas las pistas.

La aceptación del flujo y del límite de respuesta no elimina mejoras futuras de rendimiento/relevancia. No se informa que todo el corpus personal ya haya terminado de procesarse; la instalación continúa su cola automáticamente.
