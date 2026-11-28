# Almacenamiento, comandos e Inicio — 0.13.3

Estado: 0.13.3-alpha.20261115 instalada y verificada tras el cierre del usuario.
Trabajo sin subagentes. Voz y panel de procesos se investigaron, sin implementarlos
por indicación del usuario. Ver INVESTIGACION_VOZ_PROCESOS_2026-11-15.md.

## Causas y cambios

StorageView esperaba primero StorageUsage.Measure (límite 20 s) y después
DiskStorageUsage.Measure (25 s, o 120 s en análisis ampliado) antes de Render.
Por eso podía verse una tarjeta vacía durante ambas lecturas aunque WPF siguiera
respondiendo. Ahora se presenta un estado inicial explícito, se consultan los
totales del volumen sin recorrer directorios, se publica el desglose propio y
luego las categorías. La última medición terminada se conserva en memoria durante
la sesión, identificada por perfil y con fecha visible. Reabrir no repite el
análisis; Actualizar medición lo renueva. Una actualización conserva los datos
anteriores mientras trabaja. Se mantienen límites, cancelación y lectura sin
borrar archivos. El primer análisis de categorías sigue siendo un recorrido de
metadatos: no se promete que sea instantáneo ni que cubra todo el disco.

Ranking toleraba algunos patrones de una palabra, pero no un error dentro de
varias palabras. WindowsSystemCommands ahora ofrece sugerencias sobre su
vocabulario limitado de herramientas: prefijos y hasta dos ediciones, todas las
palabras del asunto deben coincidir. No afecta el ranking de archivos ni construye
órdenes de shell. Las consultas con texto adicional, negaciones y configuración
mantienen su comportamiento. “administrados de tareas” y “task managr” encuentran
taskmgr. El hint evita cargar inferencia para estas consultas de herramientas.

Se añadió scout-updates con título/explicación en español e inglés. “actualiza”,
“buscar actualizaciones” y “check updates” abren la página y solicitan una
comprobación manual del canal firmado. Windows Update y actualizar lista de apps
conservan sus destinos. La búsqueda de esta acción no necesita cargar el modelo.
Se conserva la política de avisar y pedir confirmación, sin aplicar instaladores.

WindowsKey enviaba la máscara de Inicio al detectar Win-up, pero devolvía ese
evento original a la cadena. SendInput puede encolar la máscara después de esa
liberación. Ahora la pulsación sola consume la liberación física y envía máscara
y liberación sustitutiva en un lote ordenado. Las combinaciones de teclado y
ratón pasan por la ruta anterior. Si la inyección falla, se deja pasar la
liberación original y se registra el fallo para evitar dejar Win pulsada.
No se bloquea el hilo de interfaz ni se cambian políticas de Windows.
[SendInput](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-sendinput),
[LowLevelKeyboardProc](https://learn.microsoft.com/en-us/windows/win32/winmsg/lowlevelkeyboardproc).
La prueba física con el teclado del usuario sigue pendiente; el fixture no genera
teclas ni afirma que el menú Inicio se haya observado cerrado.

## Procesos y Python

La inspección de procesos actual encontró un Scout.exe --background principal y
un hijo --native-embedding-worker. No eran dos interfaces duplicadas ni un motor
Python. Los trabajadores aíslan códecs/inferencia, se supervisan y tienen ciclo
de vida propio. Esto no demuestra ausencia de fugas en uso prolongado: se necesita
medir sesiones reales. No se termina un auxiliar activo para hacer desaparecer
su fila del Administrador de tareas.

Las fuentes conservan scripts .py para preparar artefactos, evaluar y probar,
además del motor Python de referencia retirado de la edición normal. La carpeta
semantic instalada sólo contiene model-lock.json; las pruebas confirman que no
se compilan SemanticWorker ni PytorchSemanticEngineAdapter. Los .py de carpetas
indexadas de herramientas pueden ser documentos encontrados por Scout: indexar
un archivo no lo ejecuta. No se alteró el catálogo personal para esconderlos.

## Verificación y transición

114 contratos de acciones pasaron, incluidas las frases reportadas, negativos,
destinos fijos, configuración explícita y consultas negadas. El fixture de hooks
pasó instalación/pump/cierre, ambas teclas Windows, Win+E y fallos controlados,
sin entrada sintética. Pasaron 89 comprobaciones WPF aisladas de preferencias,
tema/transición, almacenamiento, caché al reabrir, cancelación, acción de
actualización y cierre. Una primera invocación del grupo de temas omitió la
preparación HWND y falló en el fixture; la combinación correcta prepara el HWND
mediante PreferencesBusy y pasó. No se ocultó ese fallo cambiando la aplicación.

Evidencia: .evaluation/review-0133/{actions.log,hooks.log,ui.log,publish.log} y
fixture .evaluation/startup-25e912aa8c434a0994c421a6b1f5d316/result.json.
Publish Windows x64 autocontenido aprobado. Paquete de 1796 archivos verificado
contra manifiesto: A07F921CE5871E78CA7068F1F668EF1696431A5C1D6274EB575671E5E8C46B52.
Se comprobaron los 1796 archivos de la instalación 0.13.2 antes de preparar la
candidata. Sólo 6 binarios/metadatos de aplicación cambian (6,381,925 bytes).
Evidencia de transición: consolidacion-2026-10-28/reparacion-2026-11-15a.
El instalador exige cierre normal, respalda los archivos cambiados y conserva
perfil, modelos e índices. No repetir el runner si existe installed.json.

Conecta los capítulos 11–13 del plan (interacción WPF, integración, verificación).
No completa el supervisor/coordinadores, la aceptación general CORE01, el próximo
reinicio, la medición de latencia física ni el uso prolongado.

Instalación final verificada: 1796 archivos, 20 archivos persistentes del perfil,
inicio y accesos conservados; identidad dafc9712312c49ab9a03e6a64cb1d3a5.
startup-0133-probe.json confirma tarea real --background, window-loaded e índice
listo sin FailureClass; cero demora, prioridad 5 y Raycast Disabled.
