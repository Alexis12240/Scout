# Reparación de incidencias — 12 de noviembre de 2026

Versión: `0.12.2-alpha.20261112`. Fuentes: rama
`fix/2026-11-12-incidencias`, derivada de la instalación vigente del 11 de noviembre.
Referencia de síntomas: `Scout_Informe_Consolidado_2026-11-11.pdf`, aportado por
Alexis, y reporte adicional de que «lupa» abría Ajustes. Las propuestas futuras
del PDF no se trataron como autorización para publicar, migrar a nube o borrar datos.

## Correcciones conectadas a producción

| Casos | Corrección y evidencia |
|---|---|
| SC-01, SC-02, SC-06 | Reproducido `UNIQUE constraint failed: catalog_metadata_changes.slot` al reutilizar el anillo de 8192 cambios bajo UPSERT. Triggers migrados atómicamente, sin reiniciar generación ni borrar índices. Prueba incluye migración desde trigger anterior y FTS. |
| SC-01 | El nombre exacto, incluidos guiones y espacios, prevalece sobre menciones de contenido. Las filas muestran ruta y tooltip completo. Consulta de sólo lectura en el catálogo habitual devuelve `music-library-respaldo.json` primero. |
| SC-02 | Descubrimiento productivo publica nombres sin esperar extracción. La cola independiente sigue incorporando contenido y reparaciones de versión. Arranque reutiliza recibo persistido únicamente con continuidad USN comprobada; gaps reales y fallback conservan reconciliación. |
| SC-02, SC-06 | Invalidación de hashes normaliza rutas Windows igual que al guardarlas; un gap ya no conserva por error hashes antiguos. El pie de búsqueda deja de mostrar porcentajes rutinarios; detalles permanecen en Estado. Final del catálogo distingue nombres de contenido. |
| SC-03, SC-04 | Recuperación lexical conserva evidencia de página, región o timestamp. ASR literal usa motores locales verificados aunque la semántica no esté disponible. OCR real PNG/PDF y ASR real WAV sintético recuperados desde procesos nuevos. |
| SC-05 | Preferencias muestran las rutas efectivas detectadas o el componente ausente. La búsqueda base y herramientas funcionan sin GGUF. No se cambian modelo, dimensiones ni elección semántica del usuario. |
| SC-07 | Catálogo directo para Lupa, teclado en pantalla, Narrador, mapa de caracteres, Calculadora, Bloc de notas y Liberador de espacio, además de las herramientas existentes. `lupa` prioriza `Magnify.exe`; `ajustes de lupa` conserva Configuración. Destinos fijos, sin interpolar consultas en comandos. |
| Bloqueo de actualización | Aplicaciones y herramientas se abren con carpeta de trabajo personal, evitando heredar la instalación de Scout. MATLAB y sus auxiliares retenían esa carpeta; se comprobó su liberación después del cierre normal confirmado por Alexis. Se mantienen los destinos de ejecutables, accesos, URLs y Shell. |
| SC-08 | Vista sin coincidencias locales visible incluso si hay alternativa web; informa trabajo pendiente cuando está activo. Si falla apertura del índice, informa indisponibilidad en vez de quedar buscando. |
| SC-09, SC-10 | Instalador permite cambiar inicio y color con preferencias existentes; guarda sólo ambas elecciones de forma atómica. Controles, áreas y botones ES/EN ajustados. Accesos equivalentes se reutilizan. |
| SC-11 | Desinstalador incorporado en el payload y registrado en Aplicaciones instaladas tras el commit. Verifica identidad, hashes y rutas; preserva archivos ajenos y perfil. Detalles y límites en `src/Scout.Setup/README.md`. |
| SC-12 | Ajustes se persisten sobre copia antes de modificar valores vivos; fallos de disco no terminan guardándose indirectamente. Errores y dependencias visibles, controles restaurados si cambio no aplicable, cierre pendiente si falla el último guardado. |
| SC-14 | Material conserva apariencia del marco mediante WM_NCACTIVATE sin activar la ventana ni recuperar foco. Prueba WPF comprueba visibilidad, tinte y transferencia de foco. Windows conserva sus restricciones de accesibilidad/energía; no se certifican todos los efectos de composición por captura WPF. |

## Validación acotada

- Metadata: 27 comprobaciones; Hybrid: 86; Catalog: 50; Index: 37.
- NativePriority, contratos de catálogo: 54; TextPlanning: 51; Maintenance: 118.
- Actions: 95, incluyendo Lupa/alias/destinos y separación de Configuración.
- Preferences: 33; Media: 26 y tres lecturas en procesos nuevos con OCR/ASR reales.
- Setup: 139; Setup.Ui: 50 con WPF/COM real en fixtures, ES/EN y áreas DIP/escala
  de texto simuladas 100/125/150%. No equivale a cambiar DPI real entre monitores.
- Startup WPF: una pasada de 38 comprobaciones del recorrido de búsqueda/estado/
  foco/cierre. La repetición final pasó búsqueda, layout, visibilidad y tinte, pero
  falló la aserción de foreground exacto durante interacción física del usuario;
  no se presenta como una segunda pasada íntegra.
- Startup sin mostrar ventanas: 37 comprobaciones finales, incluidas búsquedas,
  estado vacío y carpeta de trabajo de aplicaciones/herramientas.
- App, Setup y payload Windows x64 publicados sin advertencias ni errores.
- Paquete completo: 1796 archivos, manifiesto SHA-256
  `46335D4F24960F9644BE3A5A947959CCC021D67414384DE2919EFCEEC85D0D3B`.
- `git -c core.whitespace=cr-at-eol diff --check` sin incidencias; se conserva el
  estilo de fin de línea de los archivos existentes.

La suite NativePriority completa encuentra una restricción preexistente para
crear enlaces simbólicos en pruebas de permisos. Se ejecutó el subconjunto de
catálogo explícito; no se elevó el proceso ni se debilitó la prueba de permisos.

## Instalación y recuperación

Paquete: `C:\ScoutBuilds\reparacion-20261112-01` (`INSTALAR.cmd`).
Destino: `%LOCALAPPDATA%\Programs\Scout`.
Perfil: `%LOCALAPPDATA%\Scout`.

Evidencia de transición:
`C:\Work\active\Scout\consolidacion-2026-10-28\reparacion-2026-11-12`.
El cierre normal fue confirmado por Alexis y comprobado por proceso/mutex.
`respaldo` contiene 1388 archivos de la instalación anterior y 19 archivos
superiores del perfil (bases, sidecars y preferencias), 8.518.268.504 bytes;
`backup-manifest.json` registra SHA-256 de origen y copia. Modelos personales y
subcarpetas de perfil permanecen en su ubicación y no se reemplazan.

`ApplyRepair` utiliza el motor transaccional del producto, comprueba respaldo y
estado previo, conserva inicio/accesos y registra el desinstalador. El archivo
`installed.json`, sólo emitido después del éxito, es la evidencia de instalación
y de igualdad del perfil antes del primer arranque corregido.

Instalación completada y verificada: 1796 archivos de producto y 19 archivos de
perfil coinciden con sus hashes esperados. Inicio y accesos conservados;
`CleanupDeferred=false`. Identidad instalada:
`9268e2d41e1549f2bd602ed5742caec2`. El primer intento revirtió sin alterar la
instalación anterior por la carpeta retenida por MATLAB; el segundo terminó
después de su cierre normal. El servicio NTFS externo no se sustituyó.

Primer arranque de la instalación corregida: el proceso responde. Lectura de
sólo consulta confirma los siete triggers de catálogo migrados y ninguna clave
de preferencias cambiada respecto al respaldo (`startup-readonly.json`). Esto
no sustituye la aceptación visual ni una prueba de estabilidad prolongada.

El control de pantalla quedó detenido por Escape; el reintento posterior a la
autorización de Alexis siguió devolviendo detención. No se presenta la validación
WPF aislada como una comprobación visual de la instalación habitual.

## Pendientes que no se ocultan

- SC-13: no se eliminó WAL manualmente, no se limpiaron índices/modelos ni
  versiones históricas. Se conserva el desglose y mantenimiento existentes.
  Falta medir almacenamiento estable durante uso prolongado.
- SC-11: desinstalación preserva siempre perfil y servicio NTFS externo. No ofrece
  todavía borrar opcionalmente el perfil; la copia temporal verificada del
  desinstalador queda para recuperación, con limpieza diferida documentada.
- SC-03/04: los fixtures no certifican toda la biblioteca. ASR lexical conserva
  el límite explícito de primera ventana de audio; video largo sigue requiriendo
  su validación específica.
- SC-14: no se promete transparencia uniforme en toda política de Windows/GPU.
- SC-15 a SC-18: nuevas acciones Windows Update, actualizador GitHub, publicación
  y migración cloud son propuestas futuras y quedan fuera de esta reparación.
- Falta aceptación de tres reinicios reales, próximo inicio de Windows y uso
  prolongado. CORE01 sigue sin aceptación completa.
