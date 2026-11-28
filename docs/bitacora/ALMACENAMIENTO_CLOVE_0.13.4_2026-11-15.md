# Almacenamiento: referencia Clove y limpieza revisada — 0.13.4

Estado: 0.13.4-alpha.20261115 instalada tras el cierre normal del usuario. La elección del usuario incluye limpieza con revisión y confirmación.
No se emplearon subagentes. Voz y panel de procesos siguen sólo investigados.

## Referencia observada

Se inspeccionó el [sitio de Clove](https://clove.kshv.me/#storage), su demostración
interactiva y la categoría Apps. El encabezado muestra el total usado, disponible
y reanálisis; al señalar una categoría, sustituye el disponible por un resumen
del contenido y atenúa las demás bandas. La barra tiene bandas proporcionales,
bordes y textura de puntos. Debajo hay una leyenda compacta con iconos y tamaños
alineados. El sitio describe caché de media hora y escaneo de baja prioridad.

Scout adapta la interacción y composición a WPF, Windows y sus datos reales;
no se copiaron números, código, marcas ni archivos de Clove. No se usa el
instalador de Clove, que es para macOS. El HTML se guardó sólo como referencia
local en .evaluation/clove-reference.html; no contiene instrucciones aplicadas.

## Vista y funcionamiento

StorageMap usa bandas continuas cuya anchura representa bytes. Los puntos son
textura decorativa, no archivos individuales ni bloques físicamente recuperables.
No hay timer de animación: se dibuja al cambiar tamaño, tema o foco de categoría.
Se conserva la separación entre cifras lógicas medidas y ocupación física.

StorageView presenta el total usado en una línea con tipografía principal para
la cifra, disponible/detalle en una línea estable y reanálisis en la esquina.
La leyenda ordena programas, desarrollo, imágenes, video, documentos, audio,
datos, comprimidos, cachés, papelera, Scout y otros. Usa tres columnas o dos en
espacios estrechos, iconos del sistema y botones accesibles por teclado. Señalar
informa cantidad y archivo mayor medidos; seleccionar abre el desglose y permite
revisar los archivos mostrados. El inventario de programas queda separado.

La papelera se mide con SHQueryRecycleBin para este usuario y cada unidad medida;
si Windows no devuelve cifras, no se inventan. Se abre la Papelera para revisar
o restaurar. No se añade un botón para vaciarla automáticamente. “Sin clasificar”
sigue siendo explícito: no se renombra lo desconocido como “Sistema”.

Se conservan la carga por etapas y la medición en memoria por perfil. La vista
reutiliza el último resultado durante 30 minutos; después solicita uno nuevo
al abrirse. No hay persistencia entre reinicios. El análisis síncrono usa un
trabajador dedicado, con modo de recursos en segundo plano durante su recorrido,
sin rebajar la prioridad del lanzador o su interfaz. Ocultar cancela el análisis.
[Modo de recursos de Windows](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-setthreadpriority).

## Limpieza: alcance de esta entrega

“Revisar temporales” enumera archivos del Temp local de este usuario con al menos
siete días, limitado a 20 mil entradas, cuatro segundos de descubrimiento y 500
candidatos. No limpia de forma general las cachés internas de todas las apps.
El desglose de una categoría permite revisar los archivos personales mostrados,
sin afirmar que esa lista representa todo el disco.

La política permite únicamente raíces personales conocidas y Temp local, en
unidades fijas. Rechaza directorios, enlaces y ancestros enlazados, rutas de red,
flujos alternativos, archivos de sistema o sólo lectura, raíces protegidas,
directorios ocultos, Scout, ejecutables/scripts/configuración, claves, modelos
y bases de datos/WAL/SHM. No desinstala aplicaciones eliminando sus archivos.

La revisión muestra nombre, ruta, tamaño lógico y fecha. Nada está preseleccionado.
El usuario selecciona hasta cien archivos y confirma el lote exacto en un diálogo
con No predeterminado. Cerrar la revisión cancela trabajo pendiente. Después de
confirmar se vuelve a comprobar ruta, identidad de archivo, creación, tamaño y
modificación; se comprueba otra vez en el callback previo a cada operación de
Windows. Un archivo en uso se omite mediante comprobación de apertura exclusiva.

StorageRecycle usa IFileOperation, en un hilo STA separado de WPF, con
FOFX_RECYCLEONDELETE y registro de deshacer, sin elevación, recursión ni llamadas
de borrado permanente. El sink veta operaciones sin la bandera de reciclaje o
con metadatos cambiados. Sólo informa éxito cuando PostDeleteItem entrega el
objeto creado en la Papelera y la ruta original ya no existe. Las advertencias
de Shell se asocian a la ventana de revisión. Un fallo se informa/omite; no se
reintenta por otra ruta de borrado. Las comprobaciones de ruta no se presentan
como una transacción atómica frente a cambios externos concurrentes.
[IFileOperation y banderas](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nf-shobjidl_core-ifileoperation-setoperationflags),
[PreDeleteItem](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nf-shobjidl_core-ifileoperationprogresssink-predeleteitem),
[PostDeleteItem](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nf-shobjidl_core-ifileoperationprogresssink-postdeleteitem).

Enviar a Papelera no se anuncia como espacio liberado. El resultado indica
enviados y omitidos, ofrece abrir la Papelera y marca la medición de almacenamiento
como obsoleta. Volver a almacenamiento vuelve a medir. Los índices conservan su
flujo normal de detección de cambios; esta función no borra ni reescribe índices.

## Evidencia y límites

Logs y publish: .evaluation/clove-0134/{data.log,ui.log,publish.log}. Los renders
storage-clove-* usan datos sintéticos de un disco de 512 GiB y están identificados
como fixtures; no son cifras de la laptop. Se revisaron vistas amplia/estrecha,
español/inglés, claro/oscuro, foco y leyenda. Se corrigió también la conservación
de colores/idioma en botones al cambiar de tema con la vista retenida.

Pruebas de datos: identidad, modificación y reemplazo con igual tamaño/fecha,
raíces protegidas, modelos, carpetas, ADS, temporales recientes, deduplicación y
cancelación. La creación de un symlink de prueba no dispone de privilegio en esta
cuenta: se declara SKIP, sin elevar ni intentar eludirlo. El filtro de enlaces
permanece en producción; esa prueba específica no se declara pasada.

Pruebas WPF: selección vacía, confirmación rechazada, cambio posterior a revisión,
fallo sin borrado alternativo, archivo abierto, cierre antes de ejecutar y
prioridad nativa restaurada. La integración real creó un archivo desechable
único en Temp y comprobó que Windows lo depositó en la Papelera mediante el
callback real. No se retiraron archivos personales ni se vació la Papelera.
Las ejecuciones repetidas dejan únicamente esos pequeños fixtures recuperables.

Faltan aceptación visual en la instalación final, uso prolongado y pruebas de
todos los estados de Papelera (sin capacidad, políticas del equipo, etc.). No se
declara un limpiador exhaustivo ni aceptación general CORE01. La entrega conecta
los capítulos 11–13 del plan; no completa el supervisor y coordinadores pendientes.

## Instalación final verificada

Identidad 9bef633e6707431688442f7d5fefb1e0: 1796 archivos instalados y 20 archivos
del perfil verificados; inicio y accesos conservados. Evidencia y respaldo
pequeño en consolidacion-2026-10-28/reparacion-2026-11-15b. No repetir runner.
startup-0134-probe.json confirma arranque real --background, ventana cargada e
índice listo sin FailureClass. Tarea sin demora, prioridad 5; Raycast Disabled.

Suite final: 106 comprobaciones WPF y 26 de datos. Un fixture de enlace declara
SKIP por falta de privilegio. Renders finales y result.json en
.evaluation/startup-b817b4dd3435471c9681b332bf98657e. Paquete verificado:
1239CF7A2F9E993CA27C8130F922E87FACDE4823487CCE92EE3FBEA0CB256B8F.
Se respaldaron los 6 archivos cambiados (6,434,381 bytes), sin copiar ni alterar
modelos/índices como parte de la reparación. No se ejecutó limpieza personal.
