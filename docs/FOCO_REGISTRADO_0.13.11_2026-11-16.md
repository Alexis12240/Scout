# Scout 0.13.11: permiso de foco mediante atajo registrado por Windows

Estado actualizado: 0.13.11 instalada y preparada desde Scout.Setup con UAC,
exit0. Identidad cd49679ec2c149d5ab321d0a8eb633b1:2198archivos y27archivos del
perfil verificados; inicio y accesos conservados. Componente401hashes protegido,
SystemComponent=1/ParentKeyName=Scout, sin triggers propios. Main12272 arranco desde
su tarea habitual; window-loaded/local-index-ready sin FailureClass. Protocolo4,
rutaRegisteredHotkey, cero fallos de canal y sin pendientes.

Primera pulsacion FISICA del arranque, 16nov02:19:21Cancun: usuario confirma que
aparecio delante sin bandeja. RegistroTap1: ForegroundGrant=true, Foreground=true,
Visible/NativeVisible=true, despacho31ms, procesoalfrenteScout. Esta aceptacion es
real y distinta de los tests aislados. El usuario tambien confirmo Win+E y Windows con TaskManager al frente, sin bandeja.
Sin subagentes.

## Evidencia del fallo real

El observador readonly capturo el arranque de 0.13.10, PID25704: las pulsaciones
1-5 llegaron, Visible/Active/NativeVisible=true, pero Foreground=false y
SetForegroundWindow retorno false. El componente tambien retorno false antes de
pedir mostrar. Tras el clic de bandeja hubo activaciones correctas. El registro
incluye fallos posteriores12/13: no atribuirlo exclusivamente al primer arranque.
La captura conservada excluye consultas/teclas escritas y no envio entrada.

La captura descarta perdida de pulsaciones en ese caso, no todos los posibles
fallos de captura. El parche anterior de activacion directa no resolvio el permiso
que Windows exige al proceso que activa. No declararlo resuelto por latidos.

## Comprobacion nativa previa a integrar

Se lanzaron pruebas normales desde tareas temporales SIN disparadores. En el
proceso nuevo SetForegroundWindow fue rechazado. Una tecla reservada y registrada
por la propia prueba produjo un WM_HOTKEY autentico; desde ese manejador obtuvo
permiso y activo la ventana. Otra prueba transfirio el permiso entre dos procesos:
AllowSetForegroundWindow=false antes, true desde WM_HOTKEY, y cliente con foco real.

Se repitio usando la clase y la funcion nativa de produccion, incluida una ventana
cliente inicialmente OCULTA: permiso y foco reales true. Las tareas temporales se
retiraron; se verifico que no quedara ninguna. Estas pruebas emitieron exclusivamente
la tecla interna que habian reservado; no emitieron Windows ni Win+E ni texto.

## Cambio integrado

ScoutRegisteredShortcut reserva un canal F13-F24 no ocupado antes de emitirlo.
El componente protegido posee esa reserva y elige la tecla internamente: el cliente
NO puede pedirle teclas ni comandos arbitrarios. Solo el callback de una pulsacion
fisica Win sola crea un ticket; los eventos inyectados no crean pulsaciones.
El propio Windows entrega WM_HOTKEY; ese manejador concede permiso al cliente y
manda mostrar/ocultar. La interfaz se mantiene sin elevar. El modo local usa la
misma clase, recibe WM_HOTKEY en su propio hilo y activa Scout directamente.

Mensajes de canal sin ticket no activan Scout; la cola admite como maximo32tickets,
los fallos de insercion se cancelan y se cuentan, y el cierre drena la captura antes
de liberar la reserva. No cambia atajos ya registrados ni las combinaciones Win+E.
No introduce Alt artificial, AttachThreadInput, cambios globales de Windows ni
servicios de terceros. Sigue siendo un componente interno de Scout y se prepara
con su instalador, no una aplicacion adicional. La reserva termina al desactivar
Windows sola o cerrar Scout. No se garantiza que aplicaciones con macros F13-F24
no globales sigan recibiendo la tecla que Scout reserve mientras este modo este
activo; los registros globales existentes si se respetan.

Protocolo4 agrega ruta RegisteredHotkey, permiso concedido y fallos de insercion
separados de la recepcion. Conserva la recuperacion grafica WPF, perfiles, modelos,
dimensiones, indice y preferencias. No se modifico la politica de RAM semantica.

## Verificacion y limites

45 checks WPF finales verifican foco por el canal registrado real, ocultacion,
protocolo4/errores y recuperacion de render. 36 contratos del componente verifican
reserva sin conflicto, tickets, limites, fallo y cierre; no generan entrada.
El test anterior que pedia foco directamente sin permiso fallo, coherente con el
fallo real; se reemplazo por una prueba del recorrido registrado de produccion,
conservando la comprobacion de foco nativo. Los logs anteriores se conservaron.
Compilaciones/publish de app, setup y componente sin errores. 2198 archivos en el
paquete; 17 archivos cambian (8605893bytes). Manifiesto SHA256 verificado:
767424F4EF0F64B1C0AFAF6F7299D6B5A2711B2AD67FA798D1B8B97530475AE4.

Capitulo13: integra activacion con ciclo de vida y separacion de privilegios;
capitulo3: diagnostica concesion, entrega y fallos acotados. No acredita CORE01,
estabilidad prolongada, arranque del sistema completo ni relevancia semantica.

Aceptacion fisica completada en esta ronda: primera pulsacion desde arranque sin
bandeja, Win+E y apertura delante de TaskManager confirmados por el usuario.
El registro nativo confirma ForegroundGrant=true y foco real desde Tap1. Ver
physical-acceptance-final.json para las muestras finales. Queda observar uso
prolongado; no acredita reinicio completo del equipo ni cierre global CORE01.

[Microsoft: un atajo registrado concede permiso de activacion](https://devblogs.microsoft.com/oldnewthing/20090226-00/?p=19013)
[RegisterHotKey](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-registerhotkey)
[AllowSetForegroundWindow](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-allowsetforegroundwindow)


## Bloqueo durante instalacion y autorizacion futura

Primer intento hizo rollback por Directory.Move/sharing violation. Se verificaron
los17destinos de delta anteriores y27archivos de perfil intactos. Handle firmado
porMicrosoft encontro SnippingTool38044 con handle de la carpeta de instalacion;
parent21220(Scout ya muerto), comando ms-screenclip:, sin ventana. Se abrio su UI
inicial vacia y se cerro normalmente; siguio backend. RestartManager sin fuerza
retorno351, luego RmRestart/RmEndSession. Se termino solo ese huerfano, tras validar
identidad, origen y ausencia de ventana. Se verifico acceso de rename antes del
reintento. El reintento finalizo y verifico todos los archivos. Otros programas y
capturas guardadas no se modificaron.

El usuario autoriza desde ahora que el agente cierre Scout normalmente para futuras
actualizaciones; no volver a pedir ese paso. No implica matar Scout ni omitir su
guardado. Pendiente de producto: evitar que herramientas externas hereden la carpeta
de instalacion como directorio de trabajo. No se cambio esta candidata a mitad de
instalacion para abordar ese launcher generico.

[Herramienta de diagnostico Handle](https://learn.microsoft.com/en-us/sysinternals/downloads/handle)
[Cierre de Restart Manager](https://learn.microsoft.com/en-us/windows/win32/api/restartmanager/nf-restartmanager-rmshutdown)


## Confirmacion final del usuario

El usuario respondio que Win+E y Scout delante del Administrador de tareas funcionan
ambos. La primera pulsacion del arranque tambien fue aceptada antes de tocar la
bandeja. Se conservaron registros nativos; ya no se clasifica ese caso como pendiente.
La autorizacion de cierres normales automaticos en futuras actualizaciones queda
vigente. No crear un actualizador automatico de releases a partir de esa autorizacion.
