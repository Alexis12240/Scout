# CORE01: contraste documental y siguiente bloque

Fecha: 21 de octubre de 2026. Fuentes contrastadas: `C:/Users/alexis/Downloads/Scout_plan.pdf` (19 páginas), `CORE01_IMPLEMENTACION_2026-10-20.md`, `CORE01_BALANCE_2026-10-21.md`, estado de este chat y puntos de integración del código local. No se ejecutaron nuevos benchmarks, migraciones ni pruebas de uso en esta revisión.

## Resultado del contraste

La implementación supera el snapshot descrito por el plan en inferencia nativa, persistencia y NTFS. El pendiente principal ya no es crear esas piezas desde cero: es completar su coordinación, eliminar dependencias de la máquina de desarrollo y acreditar su comportamiento conjunto. El 60% del balance sigue siendo una estimación histórica, no una nueva medición ni una tasa de éxito.

El plan distingue diseño, fuentes y aceptación en Windows. Su capítulo 2 describe un snapshot antiguo: no es una lista actual de capacidades ausentes. La implementación del 20 también envejeció: su auxiliar NTFS por sesión fue sucedido por el servicio documentado en el balance, y el Poppler de caché externa fue reemplazado en este chat por una copia fijada del proyecto. Conservar esos informes como evidencia, sin reescribirlos para aparentar aceptación retrospectiva.

## Contraste de las catorce áreas del plan

Las páginas siguientes son páginas físicas del PDF, contando portada. «Código» significa inspección actual; «registro» significa evidencia previa, no repetida en este turno.

| Área del plan | Qué se sostiene | Brecha que debe cerrarse |
|---|---|---|
| 1. Principios, p. 4 | Catálogo e índices propios, persistencia y recuperación híbrida. El plan exige interacción independiente del modelo. | Demostrar búsqueda útil sin modelo y sin Windows Search; acceso vigente al recuperar y abrir; conservar progreso durante pausa/suspensión. |
| 2. Deuda técnica, p. 5 | El código de `NativeWorkerBackend` drena la petición en su frontera nativa. `IndexStore` limita candidatos con consideración del acceso. | No asumir que todos los riesgos del snapshot siguen presentes. Revisar cada fallo contra su recorrido actual; medir cancelación, contención y memoria cuando se modifiquen. |
| 3. Coordinadores, p. 6 | `BackendOrchestrator` limita admisión por dominios. `MainWindow` mantiene coordinación extensa. | Propiedad clara del estado y coordinadores sin dependencia de controles WPF; salud, cancelación y recuperación por dominio. Dividir archivos partial no satisface esto. |
| 4. Scheduler durable, pp. 7–8 | `DurableWorkGraph` persiste nodos, dependencias, propietarios, fencing y recibos. `DerivedWorkSession` integra etapas de medios y reconciliación. | No equivale al scheduler global propuesto: faltan integración general de costes, prioridades, presupuestos y recuperación de todos los trabajos. Mantener las fronteras de commit de cada almacén. |
| 5. NTFS/MFT/USN, pp. 8–9 | El balance registra servicio permanente y cursores reales. `NtfsChangePump` tiene reintento con backoff e invalidación explícita: la omisión permanente de versiones anteriores no describe ese código. | Acreditar scan completo por ámbito, replay y cursor consistentes, gaps/offline y retorno de capacidad. No purgar por enumeración incompleta ni elevar toda la UI. |
| 6. Identidad e invalidación, pp. 9–10 | Verificación de contenido y derivados con revisión/perfil; reutilización y checkpoints registrados. | Renombre de carpetas, hard links, reemplazo atómico y reciclado de File ID; distinguir vectores con título de los independientes del nombre. No prometer cero inferencias nuevas en todo renombre. |
| 7. Recuperación y ranking, pp. 10–11 | FTS, vectores exactos, RRF, señales de nombre y evidencia; corrección registrada de la exclusión mecánica de imágenes. | `cua`/`Cuaderno` frente a `cuando`, equilibrio entre documentos/código y relevancia multimodal. Evaluar consultas reservadas; no ajustar pesos a un solo archivo ni copiar umbrales de DigUp. |
| 8. Dimensiones y precisión, p. 12 | Perfiles versionados; el registro del worker utiliza 256D. | Comparación controlada 256/512/768 y FP16/FP32 aún pendiente. Es una evaluación por coste/calidad, no una migración automática ni requisito para reparar el visor. |
| 9. Worker nativo, p. 13 | Código IPC propio y carga llama.dll/mtmd; equivalencia numérica registrada. La frase del plan sobre HTTP obligatorio quedó superada. | Vida útil de consulta/indexación, recuperación acotada, memoria y cancelación bajo carga real; conservar fallback léxico y contratos de perfil. |
| 10. Multimedia, p. 14 | Página/región/intervalo, ASR por ventanas y estados de cobertura registrados. Poppler fijado localmente; prueba previa de este chat: 20 páginas reales y seis comprobaciones. | Aceptar el visor visible, PDF mixtos/extensos, imágenes, audio/vídeo largos y cambios durante extracción. Mostrar parcial/protegido/error con precisión. No confundir miniatura con visor. |
| 11. Calidad y contratos, p. 15 | Hay módulos y contratos concretos; aún existe coordinación concentrada y formato denso. | Extraer responsabilidades al modificar cada dominio, con revisión de cancelación, persistencia y errores. Evitar una reescritura masiva de formato mezclada con cambios funcionales. |
| 12. Integración A–D, p. 16 | Hay una candidata CORE01 y scripts de publicación/instalación. | Un hito coherente, con varios commits internos y aceptación conjunta. No convertir cada arreglo en otro instalador o carpeta de candidata. |
| 13. Aceptación, p. 17 | Existen registros y pruebas focalizadas. El balance reconoce que no sustituyen uso representativo. | Sesión real de 2–3 horas, consultas humanas, frío/caliente, suspensión, cambios y actualización/rollback, identificando build/perfil/corpus/hardware y comprobaciones pendientes. |
| 14. Riesgos y decisiones, p. 18 | Se conserva fallback Win32, perfiles y derivados. | Elegir cambios de perfiles/workers con evidencia; evitar migraciones simultáneas e incompatibles. La limpieza de disco es independiente del cierre arquitectónico. |

## Siguiente bloque propuesto: una candidata coherente y reproducible

La siguiente entrega debe integrar los cuatro recorridos siguientes en la misma candidata. Los commits son unidades internas de revisión; no cuatro lanzamientos.

1. **Dependencias y ejecución reproducibles.** Inventario versionado de artefactos (origen, versión, SHA-256, licencia), rutas resueltas por instalación/configuración y aprovisionamiento verificable. `NativeMediaTools.Load` y `SpeechTools.Resolve` buscan manifiestos junto al modelo; `LlamaPinnedRuntime.TryFindKnownEvaluation` admite descubrimiento de desarrollo. Esas rutas no bastan como contrato de distribución. `Build-Core01.ps1` publica app/servicio y el NSIS empaqueta la candidata; eso por sí solo no aporta modelos, FFmpeg, speech ni los manifiestos locales. El arreglo de Poppler de este chat es local y no cierra esta brecha.
2. **Visores y apariencia.** Confirmar PDF completo y navegación a evidencia, corregir transparencia a partir de captura real y verificar foco/ocultar/mostrar/arranque. Preservar zoom y posición. Registrar qué efecto se dibuja; una respuesta exitosa de DWM no constituye aceptación visual.
3. **Admisión y orden de resultados.** Seguir la consulta desde nombre/contenido/filtros hasta la fusión y la lista visible. Resolver intención de nombre y prefijos sin que subcadenas débiles dominen. Mantener acceso antes del top-k efectivo y señales multimodales. Comparar antes/después sobre el mismo corpus y consultas humanas, sin reembeddings para ajustes de ranking.
4. **Promoción y recuperación.** Una compilación identificada por commit más estado local y hashes; arranque coherente con el perfil elegido; instalación/actualización y reversión que conserven preferencias, modelos e índices. Probar primero sobre datos aislados o un respaldo consistente. El binario de la sesión abierta no se sustituye mientras escribe.

### Criterios para aceptar este bloque

- El mismo artefacto preparado abre los medios probados sin depender de la caché mutable de Codex. La ausencia o incompatibilidad de una dependencia produce una causa concreta y una vía de reparación; no se desactivan hashes para aceptar archivos desconocidos.
- Visor PDF y transparencia confirmados en pantalla con la compilación identificada; errores pendientes explícitos.
- Conjunto acordado de consultas con documentos esperados, incluidos `cua`, nombres/rutas, contenido, código e intención visual. Registrar orden, falsos positivos, extracto/localizador, primera respuesta y finalización en frío/caliente. Comparar también consultas reservadas, no usadas para ajustar.
- Sin pérdida de progreso ni destrucción de perfiles en instalación, actualización y rollback probados. Sin cambios de dimensiones/modelo para corregir interfaz o ranking.
- Comprobaciones técnicas dirigidas a los cambios más sesión integrada en el equipo. No se declara éxito por número de tests ni se inventa una tolerancia de latencia antes de medir la línea base y acordarla.

## Trabajo posterior que permanece dentro de CORE01

Completar coordinadores/scheduler y cobertura del gobernador; demostrar identidad/invalidación y continuidad NTFS ante fallos; ampliar cobertura y evidencia multimedia; realizar comparación de perfiles si se va a decidir una migración. Cerrar estos puntos requiere evidencia específica además de la candidata anterior. La sesión de aceptación del capítulo 13 cierra el conjunto, no solo los tres defectos visibles.

## GitHub y control de versiones

Se puede versionar ahora el trabajo incompleto con su estado explícito. No es necesario esperar a que CORE01 alcance aceptación para tener commits útiles; publicar fuentes y promover una release son decisiones distintas.

Estado observado al iniciar esta revisión: rama `main`, HEAD `fa5c4d9ca578eefd90d54c179969c896d903c9e7`, 348 archivos seguidos, 60 modificados y 407 archivos nuevos sin seguimiento (antes de añadir este documento); ningún remoto configurado. Los nuevos incluyen código e implementación sustancial: no descartarlos ni restaurar el árbol a HEAD. No se crearon commits ni se modificó el staging.

Propuesta de preparación:

1. Usar `Scout-dev` como raíz del repositorio. Conservar su historial; `archivo`, `backups`, datos cotidianos y entregas quedan fuera de esa raíz. Recomiendo un repositorio privado inicialmente para revisar la documentación/evidencia local antes de cualquier publicación abierta.
2. Revisar explícitamente fuentes, tests, herramientas, contratos de modelos y licencias. Versionar código, versiones/hashes y un procedimiento de preparación; mantener fuera modelos, índices, runtimes descargados, binarios generados, preferencias y credenciales. Se amplió `.gitignore` para esos artefactos locales; ignorar no elimina archivos ni retira nada ya seguido.
3. Revisar documentos, capturas y manifiestos antes del primer push. El barrido limitado del árbol encontró 11 archivos de texto con ciertas referencias locales y no encontró los patrones de claves privadas/GitHub/AWS buscados. No es una revisión completa de datos personales, secretos ni del historial; los JSON con rutas escapadas y las imágenes requieren revisión adicional. Resultado local en `.evaluation/github-readiness-2026-10-21.json`.
4. Preparar una selección explícita para el primer commit de puesta al día y revisar su diff completo. Documentar que es una línea base CORE01 abierta, no una release validada. No usar `git add .` sobre las evidencias sin revisar.
5. Añadir después commits pequeños por problema dentro del bloque integrado; cada uno explica contrato, cambio y comprobación pertinente. No mezclar reformateo general, limpieza histórica y cambios de datos en un único commit funcional.
6. Definir propietario/nombre/visibilidad y remoto cuando se decida subir. Revisar historia y selección final antes del push. No se ha creado un repositorio remoto, subido archivos ni cambiado el historial en esta revisión.

La preparación local del repositorio no requiere tocar la aplicación abierta ni reindexar. La distribución reproducible sigue siendo trabajo de producto aunque el código esté correctamente versionado.
