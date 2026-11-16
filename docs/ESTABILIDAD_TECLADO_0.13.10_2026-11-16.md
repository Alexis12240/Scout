# Scout 0.13.10: foco, integracion de teclado y estabilidad grafica

Estado actualizado: 0.13.10 instalada tras cierre normal y UAC desde Scout.Setup
--prepare-keyboard. Transaccion d5d0850eda244e44bd66d0ab6eb16fb0: 2198 archivos
y 25 archivos del perfil verificados; inicio y accesos conservados. Preparacion
integrada exit 0; 401 hashes protegidos y registro SystemComponent=1/ParentKeyName=
Scout verificados. Sin triggers propios. Interfaz 21220 arrancada desde tarea real,
window-loaded y local-index-ready sin FailureClass; protocolo 3 conectado. Cache de
recuperacion creada por Scout para atidxx64.dll, evento 28490. La prueba fisica de
Windows sola/Win+E y la estabilidad prolongada siguen PENDIENTES.

## Lo observado

- 0.13.9 no pasa aceptacion: el usuario confirma foco intermitente y necesidad de
  tocar la bandeja. Llegaron 66 taps sin pendientes; ForegroundGrant=false. No se
  enviaron pulsaciones/clics durante su prueba fisica.
- RAM: el worker nativo PID 24804 alcanzo 1085 MiB working set y 1272 MiB privados;
  en la primera muestra tenia 228 MiB residentes. Interfaz PID 49788: pico 467 MiB,
  muestra 346 MiB residentes/273 MiB privados. No confundir compromiso privado con
  RAM residente ni atribuir ambos procesos a una fuga de la interfaz.
- Windows registro caida de la interfaz PID 49788 el 16 de noviembre a las 00:41:56
  (Cancun), en atidxx64.dll 31.0.21925.1001, acceso invalido c0000005. Hay dos eventos
  anteriores del mismo modulo/offset en 0.13.6 y 0.13.7. No es una prueba de que todo
  fallo de foco venga del driver. Volcado original conservado en CrashDumps.

## Cambios conectados a produccion

Protocolo 3: el componente recibe la ventana principal validada de Scout y la
activa directamente desde el hilo del evento fisico. La orden mostrar/ocultar se
decide ANTES de activar, para evitar ocultarla tras una activacion correcta. Solo
acepta una ventana raiz del proceso validado; rechaza receptores message-only,
ventanas ajenas y handles inexistentes. Conserva la ventana externa anterior.
No usa AttachThreadInput, teclas artificiales para activar ni cambios de registro
globales de foco. Conserva compatibilidad con protocolos 1/2 y Win+combinaciones.

El teclado forma parte del paquete Scout en keyboard/, se prepara desde su
instalador, admite destino de cliente explicito y se retira desde el desinstalador
de Scout. La entrada administrativa se marca componente hijo de Scout, sin entrada
independiente en Aplicaciones instaladas. Sigue siendo un proceso interno separado
para no elevar la interfaz; no es software de terceros. No acredita distribucion
firmada ni compatibilidad UAC con otra cuenta administrativa.

Recuperacion WPF: observa en segundo plano eventos 1000 de la ruta exacta de Scout
y PID registrado como interfaz, excluyendo workers. Ante fallo grafico registrado,
activa SoftwareOnly para la interfaz; cachea modulo/archivo/tamano/fecha del driver.
La cache solo aplica si el mismo binario sigue en System32. Un cambio de driver la
invalida; los errores ordinarios no la activan. No cambia la GPU semantica ni el
controlador de Windows. La precomprobacion encontro la sesion 49788 en el ledger y
el driver instalado. Esto es mitigacion; falta comprobar estabilidad prolongada.

Las ultimas veinte muestras locales de taps registran permiso, intento y foco
real, sin teclas escritas, consultas ni contenido de documentos. El modelo,
dimensiones, indices y politica de liberacion del motor se conservan: retiro tras
inactividad sin consulta/indexacion activa (60 s, 30 s pausado). No se demuestra
una fuga ni se promete que inferencia multimedia consuma menos de 1 GiB.

Capitulo 13: integra el componente con instalacion/desinstalacion y separacion de
privilegios. Capitulo 3: evidencia de activacion/recuperacion en diagnostico. No
acredita cierre global CORE01, NTFS real, rendimiento prolongado o semantica textual.

## Verificacion

- 44 checks WPF: arranque/cierre, foco, protocolo 3 y recuperacion de renderizado.
- 27 contratos del componente de teclado, sin entrada de teclado generada.
- 52 checks WPF de setup; incluye rechazar paquete incompleto y carpeta de datos
  antes de UAC. No se ejecuto una instalacion desde estas suites.
- 2198 archivos del paquete verificados por Scout.Package; manifiesto SHA256:
  9345FBED66A2EC93B766EC6BAD40679611D68E502E125188E018910B4B44468C.
- 414 cambios frente a 0.13.9: 402 archivos agregados del componente y 12 existentes.
  La transaccion conserva perfil, inicio y accesos y respalda solo binarios previos.
- Lanzador nativo conserva hash. Sin subagentes ni modificacion de datos personales.

Pendiente: respuesta fisica del usuario sobre Windows sola/Win+E y estabilidad
prolongada del renderizador. El registro de recuperacion no demuestra por si solo
que hayan desaparecido las caidas.

## Fuentes tecnicas primarias

[Restricciones de SetForegroundWindow](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setforegroundwindow)
[Activacion desde el hilo de entrada en PowerToys](https://github.com/microsoft/PowerToys/blob/main/src/modules/MouseUtils/MouseJump/dllmain.cpp)
[WPF y fallos de renderizado](https://learn.microsoft.com/en-us/troubleshoot/developer/dotnet/framework/general/wpf-render-thread-failures)
[Renderizado por proceso](https://learn.microsoft.com/en-us/dotnet/api/system.windows.media.renderoptions.processrendermode)


## Respuesta fisica posterior: arranque sigue fallando

El usuario confirma que tuvo que tocar la bandeja antes de poder usar Windows
sola; luego parece funcionar. NO aceptado el arranque en 0.13.10. Los 40 taps
registrados y las ultimas20muestras(10mostrarconForeground=true y10ocultar) son
posteriores a ese clic, no prueban la primera pulsacion. Falta medir el primer tap
de un nuevo arranque SIN usar bandeja. No otra actualizacion a ciegas.
Observador readonly preparado en .evaluation/focus-0140/watch-first-tap.py; no
instala hooks ni envia entrada. Coordinar cierre normal, observar antes de arrancar
la tarea real y pedir una sola pulsacion; si falla, no tocar bandeja antes de guardar
la primera muestra. No requiere UAC ni recompilar para esta prueba.
