# Windows sola frente a aplicaciones administrativas — candidata 0.13.6

El caso relevante era Task Manager al frente. El usuario rechazó físicamente las
máscaras de 0.13.5 y la máscara temprana, incluso con el proceso elevado. Bloquear
todos los eventos Win sí impidió Inicio, pero también bloqueaba combinaciones.
Bloquear únicamente Win-up dejaba el modificador lógico presionado: la prueba
lo liberó y terminó, por lo que se descartó.

La variante final retiene Win-down cuando puede ser una pulsación sola. Si se
libera sola, consume ambos eventos y notifica Scout sin inyectar ninguna tecla.
Si se forma una combinación, entrega el prefijo retenido y el siguiente evento
en un lote ordenado; las liberaciones físicas continúan normalmente. Incluye
repeticiones, ambas teclas Windows, modificadores previos, botones/rueda del ratón
y rechazo seguro de un lote fallido para no convertir un atajo en texto accidental.

## Evidencia física

- Variante final con permisos normales: el usuario todavía vio Inicio con Task
  Manager al frente; recibo `routing-normal-8aefa2e6f319433aa2f760b35324565a`.
- La misma variante elevada: el usuario confirmó «Inicio cerrado y Win+E funciona».
  Recibo `routing-high-69d91d65110b4bb2bd789154a2e83e44`: 11 pulsaciones solas,
  cero fallos registrados. Era una captura aislada, sin ventana de Scout.
- Todos los procesos de prueba se cerraron; no se modificaron permisos persistentes.

Las carpetas están en `.evaluation/winkey-0136`. RID medido del proceso normal:
8192; del elevado y Task Manager: 12288. Esto no prueba todavía la activación de
la ventana real de Scout desde el auxiliar instalado.

## Separación de privilegios

`Scout.KeyBridge` contiene sólo captura y entrega del atajo, no usa Scout.Core
como dependencia de ejecución, no abre índices/modelos/perfil y no tiene red ni
un protocolo de ejecución de comandos. Enlaza el router puro y los archivos de
captura. La interfaz, búsquedas y motores siguen con permisos normales.

Instalación propuesta (requiere autorización nueva, distinta de las pruebas):

- 400 archivos, aproximadamente 140 MiB, en una carpeta por usuario bajo
  `Program Files/Scout Keyboard`. Directorios y cada archivo: propietario
  Administradores, escritura sólo Administradores/SYSTEM, usuario sólo lectura
  y ejecución. No se confía en ACL heredadas de los archivos copiados.
- Tarea por SID con token interactivo elevado, protegida por una DACL que impide
  al usuario normal modificar su acción. Se verifica propietario/ACL después de
  registrarla. Sin trigger de inicio de sesión ni de arranque: Scout la solicita
  cuando la opción Tecla Windows está habilitada. El auxiliar termina al perder
  su destinatario; no añade una demora al inicio normal de Scout.
- Entrada nativa Rust de 9 KiB: sólo inicia el hijo fijo protegido con entorno
  nuevo, sin variables CLR de hooks/profilers/probing controladas por el usuario.
  No instala certificados ni cambia UAC. El runtime es autocontenido y protegido.
- Protocolo de ventanas de mensajes con ruta exacta y sesión verificadas. El
  auxiliar espera un acuse antes de capturar: Scout retira primero su hook local.
  Sólo hay aviso de pulsación física y ciclo de vida, sin parámetros de teclas,
  rutas o comandos. La interfaz recupera captura local si el auxiliar desaparece.
- Cerrar Scout, capturar otro atajo o desactivar Tecla Windows detiene el enlace.
  Perfiles aislados de pruebas no se conectan al auxiliar instalado.

## Comprobaciones

- `routing.log`: hook real/pump/disposición sin entradas generadas en la suite,
  orden de prefijos y liberaciones, Win+E, ambas Win, ratón, modificadores previos
  y fallos con recuperación. Win+E también pasó la prueba física elevada.
- `bridge-contracts.log`: 12 contratos de identidad de tarea, ausencia de trigger,
  propietario/DACL, rechazo de escritura del usuario normal, ruta protegida,
  identificación de procesos y rechazo de operaciones privilegiadas sin UAC.
- `handover.log`: 22 checks WPF en perfil aislado. Rechazo de par incorrecto,
  retiro del hook local antes del acuse y parada acotada antes de destruir receptor.
- `startup.log`: 34 checks del uso diario anterior: paginación, idioma, mascota
  y cierre. No se cambian sus datos ni rutas de almacenamiento.
- `launcher-verification.json`: hijo de prueba inocuo autocontenido, argumentos
  fijos y entorno limpio pese a variables CLR/profiler falsas del proceso padre.
  Paquete completo del auxiliar verificado por SHA-256.

La inscripción real de la tarea/ACL y la activación de Scout delante de Task
Manager siguen pendientes de autorización, instalación y aceptación. No es CORE01
terminado. Contribuye a la separación de WPF, contratos y ciclo de vida de los
capítulos 11–13 del plan; no cambia modelo, NTFS, coordinadores ni ranking.

## Retirada y límites de esta primera entrega

Hay una entrada independiente en Aplicaciones instaladas para el auxiliar;
retirarlo solicita UAC, detiene y elimina su tarea y retira esa entrada. Los
binarios protegidos se conservan recuperables; no se tocan datos de Scout.
Una actualización con bytes distintos se rechaza antes de detener la versión
previa hasta disponer de una transición verificada; no se sobreescribe en vivo.
La integración en un instalador público general y su publicación no se realizaron
en esta reparación. La selección de tema/idioma y los modelos no se modifican.

Fuentes: [SendInput y UIPI](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-sendinput),
[restricciones de UIAccess](https://learn.microsoft.com/en-us/windows/win32/winauto/uiauto-securityoverview).

## Instalación y aceptación final

El usuario autorizó explícitamente el auxiliar permanente. La tarea/ACL reales
quedaron verificadas: propietario Administradores, usuario con lectura/ejecución,
ningún trigger independiente. Los 400 archivos instalados coinciden por hash;
la apertura de escritura desde el usuario normal fue rechazada sin escribir datos.
El fallo inicial de tarea inexistente era FileNotFoundException mapeada por el
binder COM; se corrigió y el caso se comprobó contra Scheduler real (13 checks).
El auxiliar instalado proviene de `bridge-fixed`, fuente `8ad3311`.

La app final procede de `app-final/payload`, identidad
`124e4a02950c480294ee61540775c53e`, 1796 archivos y 21 archivos persistentes de perfil
verificados, inicio y accesos conservados. Evidencia principal:
`consolidacion-2026-10-28/reparacion-2026-11-15e`. `15d` conserva la primera transición
y la verificación completa del auxiliar. No repetir los ejecutores de reparación.

Arranque real: interfaz/motor RID 8192, auxiliar/lanzador RID 12288; recibos
window-loaded/local-index-ready de 0.13.6 sin fallo. El usuario confirmó con Task
Manager al frente: Scout responde, Inicio permanece cerrado y Win+E funciona.
Recibo: auxiliar conectado, Visible=true, Active=true, ForegroundProcess=Scout,
StartForeground=false. Todas las capturas temporales de prueba están cerradas.
Esta aceptación es de ese recorrido real; no declara CORE01 global ni reinicio
medido o publicación de un instalador público.
