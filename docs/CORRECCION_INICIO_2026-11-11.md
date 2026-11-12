# Scout 0.12.1 alpha: contrato de inicio Windows

Esta alpha corrige la integración del arranque entre el instalador y la aplicación.
Ambos comparten `src/Shared/ScoutStartupRegistration.cs`: comando canónico con
`--background`, comparación de ejecutable y perfil, y reconocimiento acotado de
los formatos históricos del propio instalador. Los argumentos desconocidos,
perfiles diferentes y ejecutables ajenos se preservan con un diagnóstico visible.

Desactivar el inicio reconoce las entradas propias que el instalador antiguo
escribía sin `--background`, incluyendo el indicador de preparación NTFS. Una
preferencia falsa y una entrada ausente continúan sin registrar autoinicio.
Un conflicto de arranque ya no evita intentar crear el acceso solicitado; los
errores de ambas integraciones permanecen visibles y localizados.

Validación: 58 comprobaciones de regresión del contrato y los fallos independientes;
112 comprobaciones del motor de instalación; App y Setup compilan sin advertencias.
Estos resultados no equivalen a un reinicio real ni a la aceptación total de CORE01.

La migración de instalaciones/accesos históricos sigue siendo explícita. No se
adoptan automáticamente carpetas sin marcador ni se sobrescriben accesos ajenos.
La herramienta de desarrollo Scout.Package añade `install` para instalar una vez
el payload verificado en un destino nuevo absoluto, con exclusión de Scout activo,
motor transaccional real y comprobación SHA-256 posterior. No modifica por sí sola
preferencias, accesos, registro de inicio o servicio NTFS; son pasos separados de
una transición autorizada. Rechaza destinos existentes y enlaces.

La aplicación se identifica como 0.12.1-alpha.20261111 para distinguir estos binarios
de las varias compilaciones históricas que compartían la etiqueta 0.12.0.
Modelos, dimensiones, originales y almacenes personales se conservan.
