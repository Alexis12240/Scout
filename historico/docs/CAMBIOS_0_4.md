# Scout 0.4

La revisión añade búsqueda semántica local opcional y más control sobre los iconos.

- Indicador de ventana abierta debajo del icono de app; reconocimiento por ruta de ejecutable resuelta desde el acceso directo. Intenta activar su ventana en lugar de lanzar otra instancia.
- Iconos obtenidos del recurso de ejecutable/acceso a 64 px, con alternativa del Shell. Se elimina el fondo que añadía la fila de Scout; no se alteran los píxeles del icono original.
- Sustitución individual con PNG/ICO desde Acciones; se copia el recurso a la configuración de Scout y puede restaurarse.
- Seis controles de navegación/configuración: selector Lucide / Tabler, con licencias incluidas.
- Radar / Destello en Cyan, Violet, Amber o Coral; vista previa y aplicación a cabecera, ventana y bandeja. El icono del ejecutable y de accesos de instalación sigue siendo Radar Cyan provisional.
- EmbeddingGemma 2: instalación separada, activación explícita, carga diferida CPU/texto, fragmentos solapados, actualización incremental, cancelación, búsqueda al pulsar Enter y liberación manual del modelo.
- SQLite FTS5 continúa funcionando sin Python/modelo. Índice semántico separado y con revisión del modelo verificada.

## Límites

Windows sola no se ha implementado como sustituto de Inicio. Raycast sí ofrece esa función; su implementación interna no se ha verificado. El registro de combinaciones de Scout sigue siendo configurable.

La detección de ventanas por ejecutable no identifica todos los accesos Store, intermediarios ni procesos protegidos. La comprobación visual y de integración nativa requiere Windows.

El módulo semántico incluye texto extraído y código, sin imágenes, audio, OCR ni respuestas generadas. La primera carga descarga pesos. Utiliza CPU/RAM y varios GB de disco entre dependencias y caché; no se presenta como libre de consumo ni hay cifras universales de velocidad.

Fuentes:
- https://huggingface.co/google/embeddinggemma-2
- https://manual.raycast.com/settings
- https://github.com/lucide-icons/lucide
- https://github.com/tabler/tabler-icons
