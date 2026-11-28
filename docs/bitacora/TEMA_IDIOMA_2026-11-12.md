# Temas, idioma y preparación de actualizaciones — 0.13.0

## Arquitectura y conexión real

Este bloque corresponde a la separación WPF y la integración verificable de los
capítulos 11–13 del plan. No completa los coordinadores ni las brechas restantes
del supervisor, scheduler o continuidad NTFS descritas en el plan CORE01.

La aplicación WPF ya tenía recursos y estilos comunes; no tenía una paleta
completa para claro ni un catálogo de idioma conectado al instalador. Esta
entrega completa esa base sin cambiar catálogo, ranking, modelos o índices.

`ThemePalette` define colores por función y actualiza pinceles existentes.
`AppearanceTheme` conecta Claro/Oscuro/Sistema con Windows, alto contraste,
material DWM y WebView2. Las plantillas usan recursos dinámicos. Cambiar el tema
en Preferencias aplica la paleta a ventanas abiertas y se guarda en `ThemeMode`.
El modo Sistema sigue el tema de aplicaciones de Windows, también cuando cambia.
Las transparencias mantienen un tinte mínimo para legibilidad del texto.

`ScoutLocalization` contiene texto de interfaz español/inglés. `UiText` conecta
recursos WPF, búsqueda principal, menú, clasificación de resultados y ajustes.
Los valores internos de opciones y los identificadores no se traducen: por
ejemplo `Claro` se presenta como `Light` sin modificar el contrato persistido.
El idioma de interfaz es independiente del idioma OCR y de los documentos.
Los mensajes técnicos originales de motores, rutas, contenido y nombres que
proporciona Windows se conservan. No se afirma una traducción completa de todo
el diagnóstico técnico histórico.

El instalador guarda `UILanguage` en un perfil nuevo según la elección explícita
(es-MX/en-US), incluso si Windows está en el otro idioma. Reparaciones conservan
el idioma de la aplicación existente, incluido el español implícito de perfiles
anteriores. Ajustes permite cambiarlo. Guardar sigue siendo transaccional: un
fallo de escritura no modifica el estado activo ni se filtra a otro guardado.

Actualizaciones se integran en Ajustes/General y Acerca de Scout; admiten Avisar
o Manual. El temporizador y las consultas no retrasan el inicio del buscador.
La fuente pública todavía es nula de forma explícita. La interfaz informa de
esa falta y no afirma estar actualizada. No existe descarga o instalación
silenciosa; véase [SCOUT_ACTUALIZACIONES](../SCOUT_ACTUALIZACIONES.md).

## Evidencia

- 54 comprobaciones WPF integradas con perfil aislado: búsqueda/índice reales de
  fixture, guardado durante trabajo activo, temas, idioma, canal sin configurar y
  cierre que espera escrituras pendientes.
- 40 comprobaciones de preferencias: valores persistidos, fallo de escritura,
  cambio de idioma en controles abiertos y selección inglesa con valor canónico.
- 12 combinaciones de tema/color: contraste de texto >=4.5, hover/pressed,
  controles existentes, selección de texto, switch, slider y estado deshabilitado.
- 144 comprobaciones del instalador: primera elección ES/EN, reparación, integridad,
  recuperación transaccional y fallos de proceso en fronteras de confirmación.
- 51 contratos de actualización con HTTP simulado: límites, cancelación,
  ausencia de fuente, identidad, consentimiento y verificación de autenticidad.
- Panel de acciones, material real DWM claro/oscuro, WebView2 HTML y hooks pasan
  sus comprobaciones dirigidas. No son prueba de un nuevo inicio físico de Windows
  ni de funcionamiento de un canal público que aún no está publicado.

Los renders se inspeccionaron en `.evaluation/startup-11052c6ef0b641d198349461e413eb66`
y `tests/Scout.Theme.Checks/bin/Release/net10.0-windows`. Se usaron perfiles
aislados; no se reindexó el corpus personal para probar interfaz.

## Límites de aceptación

No cambia el estado de aceptación general CORE01. Falta probar uso prolongado,
el próximo inicio real de sesión y la distribución pública con identidad de
publicador verificada. La preparación de actualizaciones no equivale a publicar
una versión ni a aceptar o ejecutar automáticamente su instalador.
