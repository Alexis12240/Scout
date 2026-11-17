# Metas para las próximas versiones de Scout

Corte: 17 de noviembre de 2026. Rama `claude/scout-ui-on-fable`, instalada en local
como **0.13.14-alpha.20261117** (sin publicar en el canal). Este documento fija las
metas acordadas con el usuario para las siguientes iteraciones. No acredita ninguna
aceptación: cada meta indica cómo se comprueba y qué falta.

Referencia de experiencia buscada: DigUp (github.com/ARahim3/DigUp, mismo motor:
EmbeddingGemma 2 Q8 + llama.cpp + SQLite), Raycast y Spotlight de macOS.

## Lo que ya entró en 0.13.13–0.13.14 (para no repetirlo)

- USN por alcance: los registros fuera de las raíces ya no marcan huecos; borrar o
  renombrar un archivo dentro de una raíz se verifica por ruta. Carpetas movidas,
  enlaces duros y registros no ubicables siguen reconciliando. (`NtfsRecordScope`)
- Extracción: cola prioritaria persistente para archivos nuevos o cambiados, tandas
  acotadas (~1 s, hasta 64 archivos), turnos encadenados mientras quede trabajo,
  lectura permitida durante un barrido, un fallo ya no frena la cola.
- Reposo: limpieza ociosa sin bucle, temporizadores espaciados con Scout oculto,
  vistas previas liberadas al cerrar, miniatura PDF fuera de proceso, inicio
  `--background` sin mostrar ventana, caché persistente de identidad del ayudante de
  teclado y relevo sin hueco.
- Interfaz: Estado con anillos de puntos en vertical; mapa de Almacenamiento más
  ligero y animado; arrastre de mascota sin bucle modal; instalador sin congelarse y
  respetando el idioma elegido.

## Metas por prioridad

### 1. Velocidad de procesamiento (pedido explícito: "muchísimo más rápido")

- **Lectura de contenido en paralelo.** Hoy un solo lector secuencial. Meta: N
  lectores acotados por el gobernador de recursos (I/O y CPU), con prioridad para lo
  nuevo. Medir archivos/s antes y después con el perfil real (27.8k archivos).
- **Primeras páginas primero en PDF** (como DigUp: 30 páginas inmediatas, el resto
  después). Hoy el PDF se procesa en su propia cola; unificar la prioridad.
- **Semántica:** medir fragmentos/s reales en la RTX 3060 (modo Máximo rendimiento)
  y el coste de replanificar el corpus completo en cada pasada automática
  (`TextWorkPlanner` pagina todos los documentos). Meta: planificación incremental
  solo de documentos con texto nuevo, y lotes de GPU dimensionados por medición.
- **Barrido de reconciliación:** medir su duración con 27.8k archivos y evitar que
  repita trabajo de contenido ya confirmado.
- Comprobación: tiempo desde que llega un archivo hasta que es buscable por contenido
  y por significado (meta: segundos), y tiempo total para vaciar el atraso.

### 2. Conservar vectores entre versiones del runtime

- El cambio a worker nativo (`|ipc-b11671-v1`) abrió un índice nuevo (4 documentos)
  y dejó los 24,239 anteriores solo para lectura.
- Meta: vectores de referencia por versión de llama.cpp/modelo; si coinciden,
  reutilizar el índice existente en vez de empezar de cero.
- **Requiere autorización explícita del usuario**: es una migración/backfill de
  modelo (AGENTS.md lo excluye salvo petición).

### 3. Respuesta instantánea al escribir

- Métricas reales (`search-metrics-v1.json`): primera etapa p50 ≈ 18 ms, p95 ≈ 560 ms.
- Meta: p95 < 100 ms para nombres y apps; la parte semántica llega después sin mover
  la lista ya mostrada.

### 4. Peso en disco

- Perfil actual ≈ 8.7 GB (`index.sqlite` 3.1 GB para 27.8k archivos, grafo de
  trabajo 350 MB, diario 140 MB, dos índices semánticos, páginas PDF).
- Meta: límites y compactación para historiales (`catalog_body_history`,
  `catalog_integrity_history`), retirar el índice semántico heredado cuando el nuevo
  lo cubra (con autorización), y medir tamaño por archivo indexado.

### 5. Experiencia tipo Raycast / Spotlight

- Raycast: historial del portapapeles, fragmentos de texto, gestión de ventanas,
  enlaces rápidos y comandos de script/extensiones.
- Spotlight: consultas en lenguaje natural con fechas y tipos ("PDF de la semana
  pasada") sobre los filtros estructurados existentes, y una "mejor coincidencia".

### 6. Instalador

- Hacerlo tan dinámico y reactivo como la app (animación continua, progreso por
  etapa con detalle, sin pantallas estáticas).
- Confirmar en Windows que el color de la mascota elegido se conserva.

### 7. Aplicaciones

- Investigar el caso reportado de "no termina de encontrar y reparar las rutas de los
  programas": accesos directos huérfanos tras desinstalar, apps de la Tienda sin
  `.lnk` y destino cambiado sin cambio del `.lnk`. Necesita un caso concreto.

## Aceptación pendiente en Windows (sigue vigente)

- Reinicio completo: primer acceso y ausencia de destello con `--background`.
- Consumo en reposo prolongado (CPU/RAM) con el perfil habitual.
- MFT/USN de extremo a extremo y aceptación completa de PDF (CORE01).
- Relevo de teclado con solape (sin prueba automática: requiere gancho real).
- Recuperación semántica textual con el índice personal.
- `Scout.DocumentInspection.Checks` y `Scout.NativePriority.Checks` necesitan Modo de
  desarrollador (enlaces simbólicos) para ejecutarse completas.
