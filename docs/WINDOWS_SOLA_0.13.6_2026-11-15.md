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
