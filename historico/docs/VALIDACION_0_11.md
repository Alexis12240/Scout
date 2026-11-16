# Scout 0.11 · Verificación y estado de entrega

Fecha: 15 octubre 2026. Esta es una versión candidata para pruebas en Windows. El entorno de desarrollo es Linux: compilar WPF no equivale a ejecutar la interfaz nativa.

## Verificación automática

- Publicación win-x64 framework-dependent para .NET Desktop Runtime 10: correcta. Compilación integrada sin advertencias ni errores.
- Scout.Checks: **115 comprobaciones aprobadas**. Incluye alias y errores de aplicaciones, separación VS Code/IDE, persistencia, contenido incremental, perfil y dimensiones semánticas, reutilización exacta de fragmentos, checkpoints de primera pasada y publicación atómica, posiciones y coordinación de render PDF, favoritos, estados de tecla Windows.
- Scout.Index.Checks: **28 comprobaciones aprobadas**. Archivos nuevos mientras la extracción completa está ocupada, carpetas movidas/renombradas, extensiones parciales y migración, borrados, exclusiones, cancelación y persistencia.
- Scout.Worker.Checks: **10 comprobaciones aprobadas** de fallos JSON/identificador/EOF/error/cancelación y recuperación del proceso. Usa un worker de prueba; no demuestra inferencia real del modelo.
- Python: **12 pruebas aprobadas** de selección de dispositivo, retroceso CUDA por memoria y recursos de interfaz. El retroceso 4→2→1 usa dobles de prueba; no se ejecutó GPU real.
- Scout.Storage.Checks: categorías, WAL, enlaces de caché, rutas solapadas y cancelación aprobados.
- Instalador: **41 comprobaciones aprobadas**, y **14** de requisitos (.NET Desktop x64 real, arquitectura de host, códigos de WinGet y búsqueda desde proceso x86).
- NSIS: compilación del asistente sin advertencias. Publicación final integrada se incorpora antes del empaquetado.

Medición final con 2.000 archivos de prueba: primera pasada 1.181,21 ms; comprobación de metadatos sin cambios 152,62 ms; consulta léxica mediana 0,200 ms, p95 0,560 ms; archivo nuevo mientras índice ocupado 8,18 ms. Son mediciones de Core en Linux, no latencia de interfaz Windows ni promesa sobre los archivos reales del usuario.

## Cambios implementados, pendientes de prueba nativa

| Área | Entrega y comprobación pendiente |
| --- | --- |
| Aplicaciones | Alias, palabras parciales, un error pequeño y App Paths 32/64 bits. Probar VS Code, Visual Studio y DigUp instalados en Windows. |
| Archivos | Extensiones progresivas y llegada de carpetas completas. Verificar eventos del sistema en carpetas reales. |
| Ficha y visor | Selección muestra ficha ligera. Espacio/Ampliar abre visor ancho. Volver reutiliza visor y posición. Miniatura PDF indica que es primera página; la evidencia textual no se presenta como si fuera esa imagen. |
| PDF | Scroll continuo, salto, miniaturas/marcadores ya disponibles; raster explícito, cancelación, retención durante zoom y posición guardada. Probar los documentos que antes mostraban blanco; no se afirma corregido visualmente solo por compilar. |
| Vídeo | Inicia silenciado en vista ampliada; se pausa al salir y conserva posición. Códecs del sistema; orientación no modificada. |
| Acciones | Panel WPF interno, filtro de palabras parciales y teclado. Probar Ctrl+K con apps, archivos y carpetas. |
| Navegación | Ajustes, estado, favoritos, editor, comandos y carpetas dentro de Scout. Selectores de archivos/carpetas nativos se conservan. |
| Tecla Windows | Gancho activo al abrir ajustes; suspensión limitada a captura de atajo. Probar Windows sola, Win+E y demás combinaciones con todas las páginas. |
| Movimiento | Saludo, ojos largos, mirada visible, transición 150 ms; reducido al desactivar animaciones. Scroll deja de animarse ante arrastre o teclas de navegación. |
| Favoritos | Gestión y edición internas; favoritos y sugerencias mantienen su lógica de uso y persistencia anterior, cubierta por pruebas Core. |
| Almacenamiento | Conteo asíncrono de tamaños lógicos. Caché de modelo compartida separada; sin recorrer enlaces, sin eliminar archivos. Runtimes globales y espacio físico asignado no atribuidos a Scout. |
| Instalación | Conservación y reparación por componente, progreso por etapas y procesos ocultos. Verificar wizard/WinGet/UAC/driver en Windows. |
| Semántica | Reutilización exacta del mismo título/texto/perfil, consulta vectorial con buffer reutilizado y solo textos de mejores resultados; lectura anticipada de un documento; modo Equilibrado solicita hasta 8 y worker CUDA procesa hasta 4, con reducción 2/1 ante falta de memoria. Económico mantiene uno. |
| Cobertura progresiva | Primeros 30 fragmentos de texto por documento largo, luego otros archivos y continuación. Checkpoints reanudables; documento incompleto aún no se publica por significado. La interfaz lo indica. |

## Puntos que siguen abiertos

- **Borde superior y transparencia:** se mantiene el marco sin caption nativo y el Acrylic del sistema; se homogeneizan pestañas y páginas internas. No hay evidencia de Windows para afirmar que desapareció el artefacto superior. Debe verificarse explícitamente; no marcar ese objetivo como cerrado.
- **Iconos anclados:** conserva mecanismo existente de ICO con huella, propiedades de tarea y actualización de accesos. Caché real de Explorer/barra de tareas pendiente de comprobar; no se reinicia Explorer ni se borran cachés globales.
- **Navegador:** continúa integrado y sus controles existentes se conservan. El inicio de sesión de Google puede bloquearse por restricciones del proveedor. No se añade un método para saltarlas.
- **llama.cpp/GGUF:** estudiada arquitectura de DigUp (Q8_0, lectura solapada y cobertura progresiva). Esta entrega conserva Python/FP32 y el índice compatible. No se ha descargado otro modelo, migrado vectores ni medido aceleración real en GPU. La prueba nativa cuantizada continúa pendiente; cualquier código reutilizado requerirá avisos MIT y revisión de licencias de dependencias.
- **Extracción:** mantiene PDF hasta 500 páginas y texto; no añade OCR ni embeddings de imágenes/audio/vídeo. La primera tanda son fragmentos de texto, no páginas PDF.
- No se garantiza la aparición de embeddings de un archivo nuevo sin ejecutar/reanudar la tarea semántica; su nombre se incorpora por la vía rápida independiente.

## Orden de prueba recomendado

1. Actualizar conservando semántica. Abrir desde Inicio y el atajo; confirmar versión y que favoritos/raíces permanecen.
2. Buscar `vs code`, `visual studio`, `digup` y una extensión incompleta; guardar/mover/renombrar un archivo con índice ocupado.
3. Abrir Ctrl+K, filtrar y ejecutar; entrar/salir de ajustes, favoritos, carpetas y estado con Escape y tecla Windows.
4. Seleccionar PDF, ampliar, desplazarse, ir a página y volver; reabrir. Repetir vídeo y comprobar silencio/pausa/posición.
5. Medir Almacenamiento. Verificar que entorno y caché del modelo aparezcan por separado.
6. Modo Equilibrado: reanudar semántica y revisar fase, microlote, checkpoints, tiempo de cálculo y guardado. Reiniciar y confirmar que no recomputa contenido sin cambios.
7. Comparar borde, transparencia y mascota sobre fondos claros/oscuros; icono elegido en bandeja, ventana, Inicio y anclado.
