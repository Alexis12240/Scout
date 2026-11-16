# Balance del alcance de este chat: SCOUT CORE 01

Fecha: 21 de octubre de 2026. Auditoría de solo lectura del programa y sus datos; este archivo documenta el resultado. No se ejecutaron suites adicionales ni se repararon dependencias durante esta revisión.

## Estimación global: 60% del alcance entregado

Es una estimación de ingeniería del grado de entrega funcional, no una medición de líneas escritas, pruebas aprobadas ni porcentaje de archivos personales correctamente procesados. Los documentos iniciales no definían ponderaciones. Para hacer explícito el cálculo se agrupan el plan, la línea base S01-S25 y las ampliaciones autorizadas en diez ámbitos con igual peso (10% cada uno).

Escala: 0% ausente; 25% implementación inicial o recorrido actualmente bloqueado; 50% integración parcial con brechas importantes; 75% operativo y comprobado en casos concretos, con aceptación amplia pendiente; 100% requisitos del ámbito aceptados en uso representativo y sin defectos bloqueantes conocidos. Las puntuaciones son estimaciones por ámbito, no métricas instrumentadas. No se presenta ningún ámbito como terminado al 100%.

| Ámbito | Avance | Evidencia y límite |
|---|---:|---|
| Worker nativo e IPC, sin Python/HTTP obligatorio | 75% | Código integrado, publicado, proceso nativo observado y equivalencia de vectores comprobada anteriormente. Falta aceptación prolongada con cargas diversas, memoria y fallos reales. |
| Identidad fuerte, derivados y persistencia | 75% | Hashes encadenados a extracción/derivados, revisión, leases, fences, checkpoints y recibos. Falta demostrar todos los casos de hard links, reemplazo atómico, suspensión, corrupción y renombres masivos; no se ha completado el backfill del corpus habitual. |
| NTFS/MFT/USN y servicio persistente | 75% | Servicio protegido instalado y activo tras el reinicio observado, IPC con ámbitos, journal real y cursor MFT reanudable. Persisten reconciliaciones usn-unresolved; no se demostró enumeración completa y continuidad bajo todos los fallos de volumen. |
| Supervisor, coordinadores y DAG global | 50% | DurableWorkGraph, admisión y publicación idempotente integrados. No es todavía el supervisor universal propuesto; MainWindow sigue coordinando numerosos servicios y hay 31 archivos partial que declaran esa clase en el árbol actual. |
| Gestión autoadaptativa de recursos y E/S | 50% | Políticas por batería, actividad, CPU, memoria y presión GPU; admisión, lotes y dosificación. Parte de E/S es estimada, sin medición global de cola física/disco ni cobertura de cada operación; no demuestra proteger vida útil del SSD. |
| Filtros generales, código y alias multilingües | 75% | Prefijos generales y combinables, varios idiomas y código con líneas. No es traducción universal ni análisis sintáctico completo por lenguaje/repositorio. Falta aceptación del equilibrio entre documentos personales y código. |
| Relevancia, latencia y evaluación de recuperación | 50% | Corrección del borrado mecánico de imágenes por 100 frases, canales y métricas por etapa. No hay conjunto humano representativo aceptado ni comparación completa de perfiles/dimensiones. La captura cua muestra una coincidencia en cuando por encima de Cuaderno; la prioridad por intención/nombre no está cerrada. |
| Documentos/PDF, imágenes, audio y vídeo | 50% | Extracción, transcripción local por intervalos, cobertura y apertura temporal integradas y probadas en corpus pequeño. El visor PDF está actualmente bloqueado por artefactos incompatibles. Faltan medios largos, variados, varios idiomas y validación de cobertura/relevancia en la colección habitual. La miniatura no acredita el visor completo. |
| Integración Windows y experiencia: acciones, tecla, apariencia | 50% | Tecla Windows confirmada físicamente en una sesión; acciones multilingües, navegación IP adaptada a Wi-Fi y resaltado por fila. Transparencia visual reportada como fallida; DWM aceptando Acrylic no constituye aceptación visual. Faltan varios monitores, escalas, idiomas y continuidad general tras reinicios. |
| Distribución, arranque, actualización y aceptación final | 50% | Candidata única, instalador generado y ensayado en modalidad de evaluación, inicio automático corregido y respaldo de configuración. Dependencias PDF apuntan a caché externa de Codex, el perfil de pruebas tiene configuración diferente, y no se completó aceptación integral de instalación/actualización/rollback/uso prolongado. |

Suma: 600 puntos / 10 ámbitos = 60%. No significa que el 60% de las búsquedas sea correcto. No hay evidencia para ofrecer ese tipo de tasa. Una ponderación diferente puede mover la estimación; se recomienda leerla como aproximadamente 55-65%, no como una cifra precisa de certificación.

## Defecto PDF confirmado el 21 de octubre

Mensaje observado: «Lector PDF alternativo no coincide con sus artefactos verificados».

Ruta que lo genera: `NativeMediaReader.VerifyPdfTools`, antes de ejecutar el lector. El perfil habitual referencia el modelo `.evaluation/embeddinggemma-2-Q8_0.gguf`; el manifiesto adyacente `.evaluation/media-tools.json` referencia Poppler en la caché compartida de Codex.

Comparación de archivos reales con el manifiesto, de solo lectura:

| Artefacto | SHA-256 esperado | SHA-256 actual |
|---|---|---|
| pdftoppm.exe | bbb9d17eae3d4c4219ef062924989d0305c82223b3ea7a4d7558d327f9aae2f5 | 23d2a578f39c7478d153f7904c7ac8981e12076e230129b17c46d1f55ab8a465 |
| pdfinfo.exe | 44c82f5ba9cfc38c7c9de3107a9533eb1da1d553937f51e9d1ff928be75f296b | 79436f4c7cf3eeebdd40ac4b14fd0708c590e2273cd1e18715fa4698c4167e5a |

Ambos archivos existen, pero ambos hashes difieren. Esto explica el rechazo del lector sin atribuir daños al PDF. No se determinó qué proceso actualizó los artefactos. No se cambiaron hashes para aceptar ciegamente los binarios actuales. La corrección futura debe verificar/proveer una dependencia estable propiedad de Scout y actualizar su manifiesto de forma controlada.

## Qué impide cerrar el hito

1. Resolver regresiones visibles: visor PDF, transparencia y prioridades de resultados.
2. Hacer autosuficiente y reproducible la distribución de herramientas y perfiles, evitando dependencia mutable de cachés ajenas.
3. Completar la integración del supervisor y los presupuestos donde todavía son parciales.
4. Demostrar continuidad NTFS, cancelación, suspensión y recuperación sobre el corpus habitual.
5. Aceptación conjunta mediante consultas humanas y sesiones reales; las comprobaciones focalizadas previas no sustituyen esa aceptación.

## Fuentes contrastadas

- `C:/Users/alexis/Downloads/Scout_plan.pdf`, especialmente arquitectura, misión CORE01 y aceptación.
- `C:/Users/alexis/Downloads/SCOUT_LINEA_BASE_INTEGRACION_2026-10-19.md`, matriz S01-S25.
- `docs/CORE01_IMPLEMENTACION_2026-10-20.md`: evidencia histórica parcial; su sección de auxiliar por sesión fue sustituida por el servicio posterior y no describe el estado actual.
- `docs/CORE01_RESALTADO_2026-10-20.md` y `docs/CORE01_ARRANQUE_2026-10-21.md`.
- Código actual de NativeWorkerBackend, NativeLlamaApi, NtfsSources/NtfsBrokerClient, Scout.Ntfs.Service, ScopedMftDiscovery, DurableWorkGraph, DerivedWorkSession, ResourceGovernor, IndexStore.ContentProof, SettingsCatalog, SettingsFocusWorker, WindowPolicy, NativeMediaReader y NativeMediaIntegration.
- Servicio/procesos actuales, manifiesto PDF y hashes de sus ejecutables; capturas y resultados aportados por el usuario en este chat.

Conclusión de estado: CORE01 sigue abierto. Hay una implementación considerable y recorridos reales útiles, pero no una entrega integral terminada ni validada para uso cotidiano sin estas reservas.
