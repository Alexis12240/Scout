# Revisión visual — candidata 9

Referencia: opción de paleta integrada seleccionada por el usuario. Implementación nativa WPF, manteniendo la navegación de las cuatro secciones de ajustes. Comparación: [referencia e implementación](docs/qa-local-9/comparison-appearance.png).

## Iteración 1

La comparación conjunta detectó controles demasiado pequeños frente a la referencia (P2): switch 42×24, selector de altura 28, slider corto y texto secundario pequeño. Se ampliaron switch a 50×28, selector a mínimo 38, botones a fuente 14, slider a 300 y títulos/explicaciones a 15/12.

## Iteración 2

Comparación conjunta revisada después de regenerar los renders. Las cuatro filas mantienen alineación, separación, jerarquía y controles amplios; Listo y el estado Guardado usan la paleta compartida. La captura de 760×540 conserva desplazamiento cuando falta altura, sin recortar controles. La navegación de secciones y el botón global de ajustes son adaptaciones a Scout. Las superficies de cristal reales dependen de DWM y no están representadas por esta captura de componente.

Sin defectos P0/P1/P2 pendientes dentro del alcance del componente. Verificadas también las capturas estrechas y las pruebas de preferencias (17 comprobaciones). La revisión cruzada corrigió el bloqueo de ajustes posteriores a un atajo rechazado y la recuperación de inicio automático si falla su registro. Tema: seis paletas y contraste calculado >=4.5:1 del texto del botón sobre normal/hover/pulsado. Layout y composición nativa aprobados. HTML: documento real de Python con CSS, scripts e imágenes de su carpeta superior.

Pendiente de aceptación en la aplicación real: apariencia del cristal sobre el escritorio, comportamiento del atajo Windows, ausencia del botón en la barra de tareas y uso del visor durante la indexación. La compilación y los renders no sustituyen esa aceptación.

## Candidata 10 — revisión tras uso real

Las nuevas capturas del usuario identificaron superposición de Acerca de sobre Ajustes, índice PDF recortado, selección de texto sin letras visibles y un menú de acciones todavía distinto de los ajustes. Se corrigieron las rutas y plantillas correspondientes. Los renders del índice a 180/250 DIP muestran títulos multilínea y sin desplazamiento horizontal; los del menú de acciones muestran filtro superior, filas amplias y ausencia de marco duplicado. Una prueba de píxeles confirma que el modo expandido tiene fondo propio y el compacto conserva transparencia. La selección usa color de texto explícito y menor opacidad; el render mantiene las letras, pero el ciclo real ocultar/reabrir sigue pendiente de aceptación.

La búsqueda general incorpora las opciones internas del menú; 216 comprobaciones generales y 12 de navegación aprobadas. Publicación Release de local-10 aprobada. Detalle de alcance en docs/VALIDACION_LOCAL_10.md.
