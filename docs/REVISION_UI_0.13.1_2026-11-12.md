# Revisión de interfaz 0.13.1 — 12 de noviembre de 2026

Estado: instalada tras cierre normal del usuario. Se verificaron los 1796 archivos
del paquete y los 21 persistentes del perfil, con inicio y accesos conservados.
Identidad `da5dcdcb0ee9424bb58e4c148f10b8e0`. Arrancó desde su tarea de Windows
y registró índice disponible. Falta aceptación visual del usuario en sus monitores.

## Correcciones conectadas a producción

Este bloque corresponde a WPF e integración verificable (capítulos 11–13 del
plan). No completa las brechas generales de supervisor, scheduler o NTFS CORE01.

**Cambio de tema.** Los pinceles capturados por estilos y controles creados en
código conservaban colores anteriores. Cambiar sólo su propiedad Color no bastaba
para actualizar todos los textos renderizados. La paleta reemplaza recursos y
las vistas mantienen referencias dinámicas, incluidos iconos, botones y menús.
Se comprobó texto renderizado, además de leer propiedades de los controles.

**Transparencia.** Se retiró el mínimo oculto de tinte 80/88%, que hacía ineficaz
parte del deslizador y casi opaco el fondo. Se respetan 30–85%, se propaga el
material a ventanas abiertas y las vistas previas no lo cubren con otra capa
opaca. Apariencia muestra el estado efectivo de Windows y distingue un fondo
sólido de la preferencia solicitada. Alto contraste y rechazo de DWM mantienen
el fondo sólido real. La aceptación óptica en los monitores del usuario sigue
requiriendo su prueba visual, además de las comprobaciones nativas DWM.

**Idioma.** Se amplió el catálogo al texto propio de comandos, categorías, menús,
favoritos, carpetas, diagnósticos, controles de PDF/HTML, avisos y estados de
progreso. Las búsquedas aceptan alias ES/EN y conservan IDs y destinos. No se
traducen archivos, rutas ni nombres personalizados. Los informes técnicos
originales de motores/Windows se identifican como tales. Espacio/Space depende
del idioma de interfaz; el formato anterior se conserva para clientes existentes.

**Semántica.** La edición nativa no muestra dispositivo FP32 ni procesamiento
FP32 como opciones activas. Un motor único se presenta como información. Las
rutas personalizadas y la detección efectiva están en una sección avanzada
plegable; los campos vacíos indican detección automática. Buscar esos ajustes
expande la sección. Se preservan valores persistidos y checkpoints anteriores.

**Almacenamiento.** Nueva pestaña dentro de Ajustes, también accesible desde
comando/bandeja/acciones. Muestra tamaño, uso y espacio libre del volumen, barra
proporcional y desglose de Scout: programa, runtime, modelos, índices/WAL, caché,
perfil y componente NTFS. Modelos compartidos se declaran por separado. La barra
identifica explícitamente Scout y archivos compartidos medidos, otros/no atribuidos
y libre. No se inventan categorías del resto del disco ni se borra contenido.

La medición ocurre fuera de WPF, se cancela al salir, tiene presupuesto temporal
y de entradas, evita duplicados por identidad y no sigue enlaces/reparse points.
Los resultados incompletos o desconocidos se señalan. Cambiar idioma reutiliza
el resultado sin volver a medir. Tamaños lógicos no equivalen al espacio físico
recuperable. La referencia de video se interpretó como diseño de almacenamiento;
no como permiso para limpiar cachés o papelera.

## Comprobaciones

- 102 checks integrados: búsqueda e índices en fixture aislada, preferencias con
  trabajo activo, transición en la misma página/ventanas, DWM, almacenamiento
  cancelable, respuesta WPF bajo escritura retenida y cierre con drenaje.
- 49 checks de preferencias, incluida creación diferida de almacenamiento,
  ocultación de opciones inactivas, despliegue de rutas avanzadas y fallo durable.
- 565 checks de idioma: catálogo y alias, búsquedas reales ES/EN, menús, pantallas,
  preservación de contenido y regreso EN→ES. Ningún comando del sistema ejecutado.
- 103 contratos de acciones Windows, incluidos Lupa y Administrador de
  dispositivos, preservan descubrimiento y precedencia de herramientas.
- 18 ciclos de tema/color con comprobación de píxeles de texto; DWM claro/oscuro
  con tintes 30/50/85 y retorno real a sólido en alto contraste.
- Pruebas dirigidas de almacenamiento con hardlinks/junctions, panel de acciones
  y render de WebView2 con recursos relativos aprobadas.

La medición de sólo lectura sobre las ubicaciones reales examinó 40,542 archivos:
12,965,634,517 bytes propios y 2,464,446,352 compartidos en ese instante. No hubo
límite alcanzado ni identidades sin verificar. No se recorrió todo C: y no se
tocaron contenidos, índices ni preferencias personales para medirlos.

Evidencia local: `.evaluation/ui-0131`, `language-final/result.txt`,
`storage-live-readonly.json`, `integration-final.log`; renders integrados en
`.evaluation/startup-f7f300eb58c547c29555e12d57ccc110`.
Paquete y transición: `consolidacion-2026-10-28/reparacion-2026-11-12h`.
El canal público de actualizaciones y la firma siguen pendientes, sin publicación.
