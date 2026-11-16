> Historial diagnóstico. El recorrido final está instalado y aceptado; ver
> docs/ATAJO_ADMIN_0.13.6_2026-11-15.md. Los estados pendientes siguientes son históricos.

# Windows sola — diagnóstico y candidata 0.13.6

El usuario confirmó que Inicio continúa apareciendo con 0.13.5. Su último recibo
registró 22 pulsaciones solas, cero fallos de SendInput y cero fallos al solicitar
Scout; correspondía a ocultar Scout, con ChatGPT en primer plano. Esto confirma
entrega de eventos y aceptación de la entrada, no prevención de Inicio al mostrar.
Se conserva copia en `.evaluation/winkey-0136/installed-0135-last-tap.json`.

La máscara de 0.13.5 se enviaba durante Win-up; se retiró la sustitución de esa
liberación. La candidata envía una pulsación neutra completa VK_FF al recibir
Win-down, incluidas repeticiones, y deja pasar todos los eventos físicos originales.
No retiene ni vuelve a enviar los modificadores y no altera el recorrido Win+E,
otros modificadores o uso del ratón. Sigue activando Scout sólo tras detectar la
liberación de una pulsación sola. Si falla la máscara, el fallo se registra y se
mantiene el atajo alternativo. Que la máscara temprana resuelva este equipo sigue
siendo hipótesis hasta la prueba física.

Referencia primaria: [AutoHotkey A_MenuMaskKey](https://github.com/AutoHotkey/AutoHotkeyDocs/blob/v2/docs/lib/A_MenuMaskKey.htm)
documenta la pulsación neutra durante Win-down para conservar su uso de modificador.
No se copia implementación de AutoHotkey ni se añade como dependencia.

Prueba automatizada: `.evaluation/winkey-0136/hooks.log`, sin generar entrada;
ciclo nativo de instalación/disposición de hooks, máscara en down/repetición,
liberaciones físicas, Win+E, modificadores, ratón y fallos de máscara/activación.
La prueba no certifica la reacción del shell ante hardware real.

`Scout.Hook.Checks --physical-probe` es una prueba explícita y acotada de diez
minutos con el mismo WindowsKey y Native candidatos, sin interfaz, perfil ni índices.
Se niega a iniciar mientras haya Scout; termina si reaparece Scout o se crea
`physical-probe.stop` en su carpeta de trabajo. Sólo registra contadores sin valores
de teclas ni texto. Para comprobar Inicio se necesita observación del usuario.
Cierre normal de Scout solicitado; candidata aún no instalada.

## Contexto corregido: aplicaciones elevadas

El usuario precisó que Scout responde en aplicaciones normales y falla con
Administrador de tareas al frente. La máscara temprana por sí sola no se acepta
como solución. CUA confirmó que Task Manager tiene mayor integridad que el helper.
La lectura de tokens dio RID 8192 (medio) para la shell y RID 12288 (alto) para
Taskmgr PID 32532. Evidencia: `.evaluation/winkey-0136/integrity-levels.json`.
Scout inicia con LeastPrivilege.

[Microsoft: SendInput y UIPI](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-sendinput)
explica la restricción entre niveles y que GetLastError no identifica UIPI.
La hipótesis de permisos necesita prueba física en ese contexto.

La primera prueba aislada no llegó a ejecutar: la ruta TFM era incorrecta;
stderr.log conserva el error. Su proceso terminó, sin resultado físico ni hooks
simultáneos. Ruta real verificada: `tests/Scout.Hook.Checks/bin/Release/net10.0-windows/Scout.Hook.Checks.exe`.

Se pidió autorización explícita para una prueba temporal del componente de captura
elevado, con confirmación UAC y máximo diez minutos, sin cambios persistentes.
El usuario autorizó explícitamente la prueba temporal. Se inició el ejecutable
verificado con confirmación UAC, PID 24508. Lectura del token confirmó RID 12288
(alto), igual que Task Manager. Carpeta:
`.evaluation/winkey-0136/elevated-d7a4f4cf1e6c4b29a91ebec9358f62f0`.
El recibo confirmó seis pulsaciones sin fallos de máscara. El usuario confirmó
que Inicio seguía apareciendo frente a Task Manager y Win+E funcionaba. Resultado
NEGATIVO: ni elevar ni adelantar la máscara fueron suficientes. La prueba se
detuvo mediante señal y se verificó salida del proceso.
Scout está cerrado; no instalar la candidata ni cambiar sus permisos de inicio
basándose sólo en la máscara temprana. Al terminar, crear la señal de parada y
comprobar la salida del proceso. Ningún permiso persistente fue modificado.

### Bloqueo directo, sin entrada simulada

Prueba diagnóstica acotada de dos minutos, PID 38256, integridad alta verificada.
Intercepta y suprime únicamente los eventos físicos de Windows; no abre Scout ni
inyecta entradas. El usuario confirmó frente a Task Manager: «Inicio ya no se abre».
Contó siete pares de Windows. Carpeta `suppression-273967938f744245ab82c97be220ce0f`
dentro de `.evaluation/winkey-0136`. Esta prueba bloqueaba también combinaciones;
NO es una solución entregable. Su proceso terminó; teclado restablecido.

Se preparó una segunda variante diagnóstica que suprime sólo el Win-up de un tap,
con WinTap y paso directo de combinaciones. Comprueba el estado lógico después de
la liberación física: si quedara atascado, intenta liberarlo y termina. PID 19564,
carpeta `tap-only-773268e888ab4fdbaf7fa4a11c8af0e0`. Resultado físico pendiente.
No se ha instalado ninguna de estas variantes en Scout.
