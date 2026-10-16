# Candidata local 8 — materiales, intención y HTML integrado

El usuario autorizó tres frentes con agentes: materiales visuales, búsqueda e intención, y visor HTML. Motor semántico, aceleración y llama.cpp quedan para una tanda posterior.

## Cambios integrados

- Materiales: se elimina el color de caption opaco impuesto por DialogTheme. Bandeja y confirmación usan MaterialWindow, cliente completo y una sola superficie WPF tintada. La confirmación tiene encabezado propio, color/icono actual, arrastre, cancelación y confirmación. Se conserva cierre reentrante protegido y fondo sólido cuando se elige. Detalle en VALIDACION_MATERIAL_LOCAL_8.md.
- Intención: peticiones como «llévame a los ajustes», «tema oscuro», «tamaño de letra», «opacidad» y «animaciones» dirigen a Preferencias/Apariencia; no modifican valores automáticamente. Windows, otras aplicaciones, negaciones y nombres de archivos conservan su contexto. Es vocabulario determinista acotado, no comprensión general mediante un modelo.
- Aplicaciones: «abre Edge», «quiero abrir Edge» y peticiones explícitas equivalentes conservan el nombre de la aplicación. Alias y uso frecuente no permiten que desinstaladores/documentación superen a la app principal. Se conserva el orden explícito de grupos Scout/apps antes de archivos.
- HTML/HTM: Enter abre el documento renderizado dentro de Scout; Espacio/Ctrl+Espacio desde resultados también abre la vista previa. Incluye navegación atrás/adelante, regreso al documento original, recarga y código del documento local actual (lectura limitada a 60.000 caracteres). Volver/Escape regresa a los resultados.
- El visor HTML usa WebView2 y un perfil separado de la navegación general. Un host virtual mapea la carpeta del HTML para CSS, imágenes y JavaScript relativos dentro de esa carpeta. Recursos en carpetas superiores a esa raíz necesitan reorganizarse o abrirse de otra forma. Páginas que requieran servidor/backend no se convierten en aplicaciones funcionales por esta vista.
- Los enlaces HTTP(S) permanecen en el visor. No se exponen objetos nativos ni mensajería a los documentos; se cancelan esquemas externos, descargas y permisos. El cierre libera el visor HTML, sin dejar páginas/audio en segundo plano. La inicialización se cancela al cerrar; pausas transitorias silencian el audio y solicitan suspensión.
- Mientras hay un visor ampliado abierto, los atajos de acciones del lanzador no operan sobre una selección oculta; Escape conserva el regreso. PDF mantiene su caché previa; HTML se libera al cerrar.

## Verificación

- 182 comprobaciones generales aprobadas por el agente de búsqueda; 27 nuevas sobre frases, ambigüedades, alias y utilidades.
- Pruebas WPF existentes de menú, arrastre, estado, halo y agrupación estable aprobadas tras integración.
- Scout.Material.Checks aprobado: bandeja y confirmación sin caption, eliminación del color opaco anterior, alfa uniforme en superficie WPF, sólido/cristal y recuperación.
- Scout.Html.Checks con WebView2 real aprobado: nombre con acentos, espacios, # y %, CSS/JS relativos, canvas con píxeles, enlace HTML relativo y regreso por historial, configuración sin puente nativo, mute restaurado y cancelación durante la creación del entorno. Captura del render inspeccionada: tests/Scout.Html.Checks/bin/Release/net10.0-windows/html-fixture/rendered-html.png. Perfil y fixtures aislados en la salida de pruebas; no se modificaron HTML del usuario.
- Publicación integrada Release win-x64 aprobada. Nuevas pruebas de materiales y HTML no instancian MainWindow, el indexador ni el motor semántico.
- Respaldo previo verificado: C:\Work\active\Scout\backups\2026-10-15_230245.

La captura HTML demuestra renderizado de contenido; las pruebas de material WPF/nativo no muestran el resultado final de DWM. Sigue pendiente aceptación visual en la laptop de franja, foco activo/inactivo y confirmación; también probar Escape con foco nativo en HTML real. No se sustituye la instalación cotidiana ni se cambia el backend semántico.

Referencia de implementación: [contenido local y host virtual de WebView2](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/working-with-local-content).
