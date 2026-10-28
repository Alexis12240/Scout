# Matriz completa de la guía: incremento local 17

18 de octubre de 2026, America/Cancun.

Cada encabezado de la guía original aparece una vez, con su intervalo de líneas hasta el siguiente encabezado. Estos intervalos cubren el documento íntegro, incluidas tablas, contratos, restricciones, riesgos y bibliografía. Cubrir un punto en la matriz no significa haber terminado su implementación.

Fuente: [SCOUT_GUIA_CODEX.md](arquitectura-2026-10-18/SCOUT_GUIA_CODEX.md). Resultado de integración y pruebas: [AVANCE_SISTEMA_LOCAL_17.md](AVANCE_SISTEMA_LOCAL_17.md).

| Punto original | Líneas | Responsable | Estado | Aplicación y límite |
|---|---:|---|---|---|
| Scout: arquitectura de búsqueda local y plan de evolución | 1-4 | orquestador | Contexto conservado | Solicitud actual de implementar todos los frentes con agentes; hechos, propuestas y límites separados. |
| 1. Alcance, lectura y niveles de evidencia | 5-22 | orquestador | Contexto conservado | Solicitud actual de implementar todos los frentes con agentes; hechos, propuestas y límites separados. |
| 1.1 Contexto de la conversación y límites de recuperación | 23-40 | orquestador | Contexto conservado | Solicitud actual de implementar todos los frentes con agentes; hechos, propuestas y límites separados. |
| 2. Inventario y diagnóstico de la versión disponible | 41-42 | orquestador | Baseline refijado | Raíz/HEAD/cambios, artefactos, perfil y datos identificados; la versión declarada sola no identifica la candidata. |
| 2.1 Tres identidades de versión que no deben confundirse | 43-70 | orquestador | Baseline refijado | Raíz/HEAD/cambios, artefactos, perfil y datos identificados; la versión declarada sola no identifica la candidata. |
| 2.2 Mapa de componentes inspeccionados | 71-97 | orquestador | Baseline refijado | Raíz/HEAD/cambios, artefactos, perfil y datos identificados; la versión declarada sola no identifica la candidata. |
| 2.3 Datos, extracción e indexación actuales | 98-107 | orquestador | Baseline refijado | Raíz/HEAD/cambios, artefactos, perfil y datos identificados; la versión declarada sola no identifica la candidata. |
| 2.4 Perfiles, reutilización y recuperación actuales | 108-121 | orquestador | Baseline refijado | Raíz/HEAD/cambios, artefactos, perfil y datos identificados; la versión declarada sola no identifica la candidata. |
| 2.5 Pausas, reanudación y hardware: qué ya existe | 122-129 | orquestador | Baseline refijado | Raíz/HEAD/cambios, artefactos, perfil y datos identificados; la versión declarada sola no identifica la candidata. |
| 2.6 Evidencia de validación y resultados históricos | 130-139 | orquestador | Baseline refijado | Raíz/HEAD/cambios, artefactos, perfil y datos identificados; la versión declarada sola no identifica la candidata. |
| 3. Decisiones de arquitectura que gobiernan la evolución | 140-153 | orquestador | Aplicado como restricciones | Migraciones aditivas, perfiles separados, app utilizable y sin Windows Search obligatorio. |
| 4. Spotlight macOS/iOS: documentación e ingeniería inversa | 154-167 | investigación heredada | Contexto | Mecanismos Spotlight informan contratos; no se replican servicios propietarios ni se revalidó bibliografía. |
| 5. Raycast macOS/Windows, Rust y escaneo NTFS | 168-177 | eventos_incrementales | Contexto + fallback | No se prometen MFT/Rust ni cifras de Raycast; proveedor base propio y durable. |
| 6. DigUp y EmbeddingGemma 2: nombres y código contrastados | 178-185 | contratos_dedupe + multimodal | Contexto | Mantener modelo y perfil Q8 existentes; un encoder textual no implica soporte visual/audio. |
| 6.1 Qué se comprobó en el código público de DigUp | 186-214 | contratos_dedupe + multimodal | Contexto | Mantener modelo y perfil Q8 existentes; un encoder textual no implica soporte visual/audio. |
| 7. Google Search y diseño de recuperación local | 215-225 | extraccion_relevancia + calidad_real | Parcial | HTML legible, extracto por evidencia y evaluación local; calidad humana no sustituida por asserts. |
| 8. Arquitectura propuesta y límites de los componentes | 226-229 | orquestador | Integrado por etapas | Catálogo, extracción, búsqueda, colas, supervisión y diagnóstico conectados; sin reescritura global. |
| 8.1 Capas y flujo de datos | 230-239 | orquestador | Integrado por etapas | Catálogo, extracción, búsqueda, colas, supervisión y diagnóstico conectados; sin reescritura global. |
| 8.2 Identidad de archivos, rutas y revisiones | 240-261 | identidad_catalogo | Parcial | Catálogo integrado, identidad ordinaria, ubicaciones/revisiones; clones y encarnaciones robustas pendientes. |
| 8.3 NTFS, MFT y USN con degradación controlada | 262-271 | eventos_incrementales | Fallback implementado | Journal durable de watcher y reconciliación con fence; USN/MFT/Rust no activos. |
| 9. Hashes, deduplicación y grafo de invalidación | 272-273 | identidad_catalogo + contratos_dedupe | Parcial | Reutilización exacta y contratos separados; límites de F3/F6 declarados. |
| 9.1 Identidad de bytes frente a identidad de entrada | 274-289 | identidad_catalogo + contratos_dedupe | Parcial | SHA-256 acotado optativo, input exacto y separación por perfil; sin auditoría global ni claims durables por contenido. |
| 9.2 Cortes estables y capas distintas | 290-295 | contratos_dedupe | Pendiente | Se conserva chunker legacy 3000/350; no CDC ni segmentación estructural activados. |
| 9.3 Invalidación mínima obligatoria | 296-312 | seguridad + contratos_dedupe | Parcial | Versión de extractor y epoch separadas, perfiles y caché exacta; F6 sigue experimental. |
| 10. Contratos de servicios y esquema de datos | 313-314 | agentes + orquestador | Parcial | Contratos operativos implementados según cada recorrido; no grafo completo universal de artefactos. |
| 10.1 Contratos operativos versionados | 315-354 | contratos_dedupe + aislamiento_ocr | Parcial | Perfil v1 explícito y protocolo OCR acotado con revisión/nonce; no contrato universal para todos los servicios. |
| 10.2 Esquema lógico propuesto | 355-492 | identidad_catalogo + trabajos_reanudacion | Parcial | Tablas aditivas reales de catálogo, extracción, jobs, sesiones y eventos; DDL completo de referencia no aplicado indiscriminadamente. |
| 11. Scheduler durable, multihilo y procesamiento heterogéneo | 493-494 | trabajos_reanudacion + recursos | Parcial | Scheduler textual durable y observabilidad; multimodal general y energía pendientes. |
| 11.1 Trabajos, leases y commits | 495-504 | trabajos_reanudacion | Parcial | Cola por documento integrada, token/owner/lease/checkpoint y replay; sin outbox ACID común ni claims globales. |
| 11.2 Pausa, cancelación, cierre e hibernación | 505-514 | trabajos_reanudacion + aislamiento_ocr | Parcial | Pausa durable, suspensión y cierre con checkpoints; hibernación física y kernels no cooperativos no acreditados. |
| 11.3 Presupuestos y política CPU/iGPU/dGPU | 515-526 | recursos + orquestador | Parcial | Presupuestos explícitos, lote hasta8, lectura adelantada acotada y writer1; política GPU previa conservada, sin nuevo autotuning ni energía. |
| 11.4 Progreso y observabilidad | 527-534 | recursos + orquestador | Instrumentado | Relojes durables activo/pausa/sueño/espera/calendario/desconocido; métricas p50/p95 acotadas y saneadas. |
| 12. Extracción multimodal y evidencia navegable | 535-536 | multimodal + aislamiento_ocr | Parcial | Canales locales opcionales, evidencia y worker; cobertura restante declarada. |
| 12.1 Canales complementarios | 537-550 | multimodal + aislamiento_ocr | Parcial | OCR local aislado, HTML/texto y adaptador ASR con tiempos; escenas/encoder visual/acústico/CAD no implantados. |
| 12.2 Herramientas candidatas y licencias | 551-558 | multimodal | Condicional | OCR de Windows instalado; FFmpeg/whisper.cpp requieren selección, hashes y licencias. Sin descargar modelos ni cambiar backend. |
| 12.3 Límites, fallos y precisión | 559-566 | extraccion_relevancia + aislamiento_ocr | Parcial | Cobertura, cuotas, errores, página/bbox/tiempo; parser nativo puede fallar en hijo sin publicar salida inválida. |
| 13. Protección de datos, exclusiones y borrado | 567-577 | seguridad + orquestador | Parcial | Acceso por handle/raíces/exclusiones, filtrado antes topk, borrado de vínculos explícito. Sin cifrado app/sandbox kernel/GC total. |
| 14. Migración incremental y plan ejecutable para Codex | 578-581 | orquestador | Aplicado | Código integrado en candidata nueva; originales y perfiles conservados. |
| 14.1 Fases, dependencias y entregables | 582-599 | orquestador | Incremento integrado | Fases y pendientes conservados explícitamente; no se declara terminada la arquitectura completa. |
| 14.2 Respaldo y publicación sin pérdida | 600-607 | orquestador | Validado en copia | Respaldo con hashes, restauración de tres bases, migración del índice real en copia y originales sin cambios. |
| 14.3 Prompt autocontenido para iniciar la implementación | 608-648 | orquestador | Adaptado al pedido actual | Coordinación multiagente, integración y candidata17; las restricciones de protección se conservan. |
| 15. Benchmarks, corpus y criterios de aceptación | 649-652 | calidad_real + orquestador | Acotado | Pruebas necesarias por cambio, copia real de migración y dos consultas; sin cifras globales inventadas. |
| 15.1 Diseño de experimentos reproducibles | 653-664 | calidad_real + orquestador | Parcial | Fixtures y evaluación mínima de dos consultas; no corpus de100 qrels humanos ni estudio estadístico. |
| 15.2 Matriz de pruebas funcionales y de interrupción | 665-689 | agentes + orquestador | Parcial | Invariantes cubiertas por suites específicas; escala10000, cross-volume real y suspensión física pendientes. |
| 15.3 Calidad y rendimiento | 690-703 | calidad_real + recursos + pdf_semantica | Medición acotada | Dos consultas y reparación de dos PDF en copia: Mamdani primero fusionado; PDS36. No acredita objetivos p95/calidad/energía globales. |
| 15.4 Comprobaciones actuales y reproducción acotada | 704-716 | orquestador | Actualizado | Se compilaron fuentes nuevas y suites pertinentes; no se repitieron baterías ajenas ni inferencia documental. |
| 16. Riesgos, decisiones pendientes y definición de terminado | 717-740 | orquestador | Riesgos explícitos | No cerrar F6/F7/F8 ni prometer calidad total, cero recomputación legacy o hibernación física sin evidencia. |
| 17. Trazabilidad del snapshot local | 741-776 | orquestador | Trazado | Hashes de investigación conservados; cambios nuevos y publicación con manifiesto propio. |
| 17.1 Guía de lectura de fuentes y procedencia | 777-782 | orquestador | Conservado | Procedencia histórica separada de pruebas nuevas; no se revalidaron las fuentes externas. |
| 17.2 Uso de los entregables y compilación | 783-789 | orquestador | Conservado | TEX/PDF/MD originales copiados con hashes; no recompilación o rediseño del documento. |
| 17.3 Verificación de los entregables | 790-807 | orquestador | Histórico + nuevo manifiesto | Las verificaciones históricas se mantienen como tales; nueva candidata tiene manifiesto propio. |
| 18. Bibliografía y código fuente | 808-919 | investigación heredada | Fuentes conservadas | 55 referencias originales; no nuevas afirmaciones de actualidad ni revisión de licencias externas completas. |

## Puertas que permanecen abiertas

No se activaron: F6 sin título, nuevo chunker, ANN, nuevos modelos, USN/MFT ni comprensión visual de escenas. La transcripción ASR requiere artefactos locales y validación real. OCR se ejecuta por hijos supervisados; el defecto nativo no se considera corregido dentro del motor.

El caso personal de relevancia se rige por el resultado de VALIDACION_CALIDAD_LOCAL_17.md. No se extrapolan dos consultas a calidad global o percentiles. La candidata se publica separada de la instalación cotidiana y su activación no equivale a aceptación humana.
