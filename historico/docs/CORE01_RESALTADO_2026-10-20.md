# Corrección del resaltado de ajustes

## Revisión posterior: fila y destino de IP

El equipo de prueba tiene Wi-Fi activo y ningún adaptador Ethernet disponible. El acceso IP anterior apuntaba siempre a `network-ethernet` y terminaba en Inicio. Ahora la acción se llama «Dirección IP y DNS» y elige Wi-Fi o Ethernet según el perfil de Internet y los adaptadores disponibles. Sin ninguno de los dos abre la vista general de red. No presupone una conexión por cable.

Para Wi-Fi abre `network-wifi` y sigue el enlace identificado «Hardware properties» (alias en seis idiomas), sin pulsar Editar ni modificar valores. El navegador solo admite enlaces de navegación explícitos del catálogo, con identidad única y patrón Invoke; rechaza interruptores y opciones de selección. No hay pulsaciones por coordenadas dentro de esta función del producto.

El marco busca el contenedor de una sola fila en el árbol de accesibilidad, con altura acotada para excluir grupos de varias opciones. Es violeta, sin relleno, de dos píxeles lógicos y dura dos segundos, con desvanecimiento final. Se posiciona después del primer diseño de WPF para evitar el desplazamiento observado. Conserva el recorte nativo del centro y se retira al cambiar de ventana, al mover o redimensionar Configuración y al recibir clic o rueda.

Validación: Release win-x64 publicado; 38 comprobaciones de CORE01 correctas. En el PC físico, la acción IP llegó a las propiedades del Wi-Fi tanto con Configuración abierta como después de cerrarla y reabrirla. Se observó el contorno ajustado a la fila «IP assignment», dejando visibles su valor y Editar. La búsqueda «wifi» mantiene Wi-Fi como resultado directo y abre su página. La captura de esta última prueba se obtuvo después de desaparecer el marco temporal; no certifica visualmente su geometría en Wi-Fi. No se cambiaron ajustes del sistema. La candidata final quedó en ejecución y el instalador se regeneró.

Límites: no se validaron aquí Ethernet físico, varias conexiones simultáneas, VPN, otros idiomas de Windows ni varios monitores con distintas escalas. Si un enlace no tiene una identidad única, no se invoca y se informa del límite.

## Primera corrección (sustituida por la revisión anterior)

Las capturas aportadas por el usuario muestran navegación a Pantalla y Wi-Fi. En Wi-Fi, el marco amarillo oculta el interruptor. Esta observación corresponde a la compilación ejecutada desde `src/Scout.App/bin/Release/net10.0-windows10.0.19041.0`, no a la candidata publicada anteriormente.

Se eliminó el relleno interior del resaltado y se añadió una región nativa con el centro recortado. El contorno queda fuera del rectángulo del control y su ventana permite pasar los clics sin activarse. Si no puede crear el recorte, se cierra. La duración se redujo de seis a tres segundos.

La aplicación se compiló y publicó en la misma carpeta `candidates/core01`, sin sobrescribir el proceso abierto ni modificar índices, modelos o preferencias. Para mantener el perfil aislado de prueba, iniciar mediante `tools/Start-Core01.ps1`, después de salir de la instancia anterior desde la bandeja. Abrir directamente otro ejecutable puede utilizar el perfil cotidiano.

Validación de esta corrección: publicación Release win-x64 correcta. Pendiente comprobar visualmente el control descubierto con esta compilación; las capturas anteriores no validan el recorte nuevo. No se cambiaron valores de Configuración durante esta corrección.

El instalador `candidates/ScoutSetup-CORE01.exe` se vuelve a generar con esta candidata. No se ejecuta ni se sustituye automáticamente la instalación cotidiana.
