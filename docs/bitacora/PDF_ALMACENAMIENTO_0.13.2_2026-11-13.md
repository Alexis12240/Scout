# PDF, almacenamiento general y canal público — 0.13.2

Estado: instalada y verificada tras el cierre normal indicado por el usuario.
Trabajo realizado sin subagentes.

Este bloque conecta WPF, extracción y una interfaz verificable (capítulos 11–13
del plan). No declara completado el supervisor ni la aceptación general CORE01.

## PDF

La página anterior era sólo un raster. Ahora tiene una capa de texto con
geometría real de caracteres del PDF, selección por arrastre, doble clic, Shift,
selección entre páginas, Ctrl+C, menú contextual y botón Copiar selección.
Ctrl+A selecciona el texto de la página actual, indicado en el menú. Las
coordenadas se escalan con el zoom; los resaltados de búsqueda siguen separados.
La extracción y preparación de copia ocurren fuera de WPF. Hay límites de
caracteres/páginas y caché de geometría acotada; no se modifica el PDF original.

Las páginas escaneadas muestran una acción explícita para reconocer texto. Usa
el trabajador OCR existente, supervisado y limitado, sobre una imagen de esa
página. Produce selección por palabras y copia desde ese OCR, con aviso de
posibles errores. No cambia preferencias globales, no descarga idiomas ni
reescribe el PDF. El texto OCR vive sólo durante la vista previa.

La prueba con el lector Windows dentro del proceso WPF reprodujo un cierre
nativo 0xc0000005 en atidxx64.dll al terminar. La decodificación de respaldo se
trasladó al trabajador visual supervisado, igual que otros códecs; ya no comparte
su vida D3D con WPF. El cierre espera operaciones físicas pendientes. Poppler
verificado sigue siendo preferente cuando está disponible. No se cambiaron
controladores, configuración gráfica del sistema ni inferencia del usuario.

## Almacenamiento

La vista general precede al desglose Scout. La barra simple se sustituyó por una
matriz de celdas coloreadas, leyenda por categorías, foco al pasar el puntero y
selección para ver detalles, siguiendo la referencia del video. Respeta tema
claro/oscuro. No replica las acciones de borrar cachés o papelera del video.

Se clasifican metadatos locales en video, audio, imágenes, documentos, archivos
comprimidos, desarrollo/modelos, datos, programas, cachés, Scout y otros. Se
recorren ubicaciones personales, programas y trabajo con equidad entre raíces,
sin leer contenidos ni seguir enlaces. Se deduplican identidades y se limita a
25 segundos/200 mil entradas; Análisis ampliado permite 120 segundos/2 millones.
Salir cancela. Accesos no disponibles, enlaces y análisis parcial se declaran.
El resto del disco conserva su categoría no atribuida; no se inventan cifras.

Los programas instalados se obtienen de los registros de desinstalación de
Windows, no de Win32_Product. El tamaño reportado por el instalador se etiqueta
como tal y no se suma a los bytes medidos. La lista puede omitir apps Store que
no tengan ese registro. [Referencia de Microsoft](https://learn.microsoft.com/en-us/windows/win32/msi/uninstall-registry-key).

El primer análisis real de sólo lectura clasificó 139,637 archivos y encontró
83 programas registrados; declaró límite alcanzado, 9 accesos no disponibles y
142 enlaces omitidos. Los números corresponden a ese instante, no a un escaneo
exhaustivo. Evidencia local: `.evaluation/ui-0132/storage-real-readonly.json`.

## Canal

Ver [CANAL_PUBLICO_2026-11-13](../CANAL_PUBLICO_2026-11-13.md): ambas URLs públicas
están operativas y verificadas con firma. Código privado conservado. No hay
todavía un instalador publicado ni descarga/aplicación silenciosa.

## Evidencia de aceptación

Las pruebas ocultan sus ventanas y usan perfiles/archivos de fixture. La prueba
de copia ejecuta el botón real con escritor de portapapeles inyectado, preservando
el portapapeles personal. Se comprobó además texto real del informe original y
su hash inalterado, OCR Windows real de una página rasterizada, copia inversa y
entre páginas, zoom, detalle de categorías y lista de programas. Los renders
son fixtures con cifras sintéticas; no se presentan como la ocupación del usuario.
Falta la prueba interactiva del usuario en la instalación final y sus monitores.

Pasaron 17 pruebas WPF de selección/OCR/almacenamiento, 17 contratos de datos y
firmas, 102 pruebas integradas de preferencias/temas/respuesta/cierre, 49 de
preferencias y 51 de actualizaciones. El diseño del índice PDF también pasó en
anchos de 180 y 250 DIP. Ambos canales HTTPS públicos verificaron su firma.
Evidencia: `.evaluation/ui-0132/package-selection`, `final-integration.log` y
logs de suites bajo `.evaluation/ui-0132`. La preparación de instalación usa
`consolidacion-2026-10-28/reparacion-2026-11-13a`: 1796 archivos verificados,
12 binarios cambiados (8,095,278 bytes), con respaldo pequeño de los anteriores.

Instalación final: identidad ecec45e9a9a945038ea9908babe5cc8b, 1796 archivos
y 20 archivos persistentes del perfil verificados; inicio y accesos conservados.
Arranque real --background con window-loaded y local-index-ready sin fallo.
Evidencia: installed.json y startup-0132-probe.json en el directorio anterior.
Raycast estaba habilitado otra vez y quedó Disabled; Scout conserva cero demora.
