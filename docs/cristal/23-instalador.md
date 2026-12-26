# Instalador y desinstalador

Cómo se ven las dos ventanas con el aspecto nuevo, pantalla por pantalla: qué hay hoy, qué cambia, con qué medidas y en qué orden hacerlo.

**En una frase:** negro arriba para leer, tu color abajo como piso, y una sola mascota que se mete en el anillo mientras instala.

![Hoy y la propuesta. «Hoy» está redibujado con las medidas del código y «propuesta» está calculada; ninguna es una captura.](img/i01-instalador-hoy-nuevo.jpg)

*Hoy y la propuesta. «Hoy» está redibujado con las medidas del código y «propuesta» está calculada; ninguna es una captura.*

![Recorrido animado: bienvenida, elegir el color cian, la mascota se encoge dentro del anillo, avanza hasta 100 % y vuelve a crecer en la pantalla final](img/i10-recorrido.webp)

*Dibujado cuadro por cuadro con las medidas y los tiempos de esta guía. La instalación va acelerada.*

## Lo que ya decidiste

- **Siempre oscuro,** el instalador y el desinstalador, aunque Windows esté en modo claro. Se van las variantes claras y solo hay una versión que probar. Contraste alto sigue mandando sobre todo.
- **Dos pantallas antes de instalar:** bienvenida y Personaliza. Así todos eligen el color de su mascota.
- El anillo de avance va en el instalador.
- La mascota se queda, con su animación.
- Sin lente ni captura del escritorio. Corre una vez, a veces en equipos sin tarjeta gráfica al día. **Lo confirmo:** el parecido sale del negro, el piso de color y las cápsulas, y se ve igual en todos los equipos.

## Lo que encontré en el código

Leí `src/Scout.Setup` en la rama de la 0.14.0 y en la rama nueva del proyecto Scout, del 25 de diciembre **\[C\]**. **Esa rama ya puso el anillo** en el instalador, con las medidas de [Efectos](22-efectos.md). La propuesta parte de ahí.

| Qué                                                                                                                                                  | Por qué importa                                          | Qué hacer                                                             |
|------------------------------------------------------------------------------------------------------------------------------------------------------|----------------------------------------------------------|-----------------------------------------------------------------------|
| **Dos mascotas a la vez** en el avance: la grande a la izquierda y otra, quieta, dentro del anillo                                                   | Compiten, y la que está en el anillo no tiene vida       | Una sola: la grande viaja al anillo                                   |
| **Letra blanca sobre el acento:** cian 2.4:1, coral 2.8:1, ámbar 2.3:1. Solo el violeta pasa, con 5.6:1 **\[M\]**                                    | «Instalar» casi no se lee con tres de los cuatro colores | Los mismos tonos de la app, con letra oscura                          |
| **No se ve el foco.** Los estilos de botón ponen `FocusVisualStyle` en nada y no lo reemplazan. Tampoco hay botón que responda a Intro o a Esc       | Con teclado no sabes dónde estás                         | Anillo de foco, `IsDefault`, `IsCancel`                               |
| **Dos textos dicen que Windows pedirá permiso para NTFS,** y ya no lo pide: `PrepareNtfsAsync` lo da por listo                                       | Anuncia un paso que no existe                            | Cambiar `SetupIndexHint` y `SetupPreparationWindowDetail`             |
| **Al actualizar desde Scout** (`--update`) se queda en «Bienvenido a Scout», con sus botones activos, mientras espera hasta 120 s a que Scout cierre | Parece una instalación nueva                             | Abrir directo en el avance                                            |
| **Al fallar no hay «Cerrar»:** solo «Volver a intentar» y la equis                                                                                   | No ofrece una salida clara                               | Añadir Cerrar                                                         |
| **El cambio de pantalla se anima siempre,** aunque Windows tenga las animaciones apagadas. El desinstalador sí lo respeta                            | Quien pidió menos movimiento no lo recibe                | La misma condición en los dos                                         |
| **El 100 % no se alcanza a ver:** se pone y en la línea siguiente cambia la pantalla                                                                 | El anillo nunca se cierra ante tus ojos                  | Dejarlo 450 ms                                                        |
| **Reparar puede decir «Reparación terminada»** aunque encuentre archivos dañados                                                                     | El título contradice al texto                            | Otro título en ese caso                                               |
| **El desinstalador siempre es violeta**                                                                                                              | Ignora el color que elegiste                             | Leerlo con `WindowsIntegration.ExistingColor()`, antes de borrar nada |
| **Los detalles se abren en otra ventana,** con botones grises de Windows                                                                             | Se ve de otro programa                                   | Un panel dentro de la misma ventana                                   |
| **Curvas:** el XAML dice 23, el código lo cambia a 16 al abrir, y Windows 11 recorta la ventana en 8                                                 | Quedan dos curvas en cada esquina                        | Radio 0 en el marco: que redondee solo Windows                        |

## Lo que dice Apple

No hay una guía de Apple para instaladores: en Mac casi todo se arrastra o viene de la tienda. Sirven las de bienvenida, avance, botones y avisos **\[A\]**:

| De dónde                                                                                                 | Qué dice                                                                                    | En Scout                                                                       |
|----------------------------------------------------------------------------------------------------------|---------------------------------------------------------------------------------------------|--------------------------------------------------------------------------------|
| [Onboarding](https://developer.apple.com/design/human-interface-guidelines/onboarding)                   | Rápida, agradable y sin nada que memorizar                                                  | Dos pantallas antes de instalar, ninguna más                                   |
| [Onboarding](https://developer.apple.com/design/human-interface-guidelines/onboarding)                   | Dejar para después la configuración que no es esencial y dar buenos valores de fábrica      | Todo viene elegido. Las carpetas se eligen en Scout                            |
| [Onboarding](https://developer.apple.com/design/human-interface-guidelines/onboarding)                   | No enseñar cómo usar el sistema                                                             | Fuera la explicación de NTFS                                                   |
| [Progress indicators](https://developer.apple.com/design/human-interface-guidelines/progress-indicators) | Preferir un avance con medida, exacto y de ritmo parejo; el circular se llena como el reloj | El anillo, con el porcentaje real                                              |
| [Progress indicators](https://developer.apple.com/design/human-interface-guidelines/progress-indicators) | Que siempre se mueva: uno quieto parece trabado. No cambiar de círculo a barra              | La mascota explora dentro. Cuando no hay medida, gira un arco del mismo anillo |
| [Progress indicators](https://developer.apple.com/design/human-interface-guidelines/progress-indicators) | Dejar cancelar si no hace daño                                                              | Cancelar está hasta que los archivos quedan puestos                            |
| [Buttons](https://developer.apple.com/design/human-interface-guidelines/buttons)                         | Uno o dos botones con color; distinguir por estilo, no por tamaño; zona de 44 × 44          | Todos de 44 de alto, uno solo con color                                        |
| [Buttons](https://developer.apple.com/design/human-interface-guidelines/buttons)                         | Lo que destruye nunca es el botón principal, aunque sea lo más probable                     | «Desinstalar» no lleva color                                                   |
| [Alerts](https://developer.apple.com/design/human-interface-guidelines/alerts)                           | El principal a la derecha y Cancelar a la izquierda                                         | La misma fila en todas las pantallas                                           |

Leídas el 25 de diciembre de 2026. Apple no publica medidas para este tipo de ventana: las de abajo son propuesta mía **\[E\]**, salvo los contrastes, que los calculé **\[M\]**.

## La base común

![Medidas de la ventana de 1080 × 690](img/i07-medidas.jpg)

*Medidas de la ventana de 1080 × 690*

### El piso

Es el material D del [mapa](21-mapa.md): sólido, pintado. Negro hasta el 40 % del alto; de ahí se abre al color que elegiste.

| Color                                     | Piso, abajo del todo | Acento       | Letra oscura sobre el acento |
|-------------------------------------------|----------------------|--------------|------------------------------|
| Violeta                                   | `#5A2DB4`            | `#B98AFF`    | 7.1:1                        |
| Cian                                      | `#0B6273`            | `#46D9EE`    | 10.8:1                       |
| Coral                                     | `#93394B`            | `#FF887E`    | 7.9:1                        |
| Ámbar                                     | `#7D5210`            | `#FFC05A`    | 11.3:1                       |
| Sin color: cancelada, falló, borrar datos | `#23232B`            | el que toque | igual                        |

![Los cuatro colores en la pantalla final](img/i05-cuatro-colores.jpg)

*Los cuatro colores en la pantalla final*

``` xml
<!-- Sustituye al degradado diagonal, a las tres diagonales, al brillo y a la línea de arriba -->
<Border x:Name="Floor" Grid.ColumnSpan="2" Background="Black" />
<Border x:Name="FloorColor" Grid.ColumnSpan="2" Background="{DynamicResource FloorBrush}" />
```

``` csharp
// FloorBrush: el color del piso con esta opacidad. Congélalo.
(alfa, posición) = (0, 0.40), (24, 0.55), (54, 0.64), (92, 0.73), (139, 0.82), (194, 0.91), (255, 1.00)
```

Detrás de la mascota va un charco de luz de su color, un `RadialGradientBrush` congelado:

| Pantalla       | Centro   | Radio     | Opacidad en el centro |
|----------------|----------|-----------|-----------------------|
| Mascota grande | 196, 542 | 520 × 322 | 26 %                  |
| Anillo         | 250, 356 | 330       | 20 %                  |

La caída es `(1 - t)²`: con paradas en 0, 0.15, 0.30, 0.45, 0.60, 0.80 y 1 da 100, 72, 49, 30, 16, 4 y 0 % de esa opacidad.

**No hace falta grano.** El piso recorre unos 180 niveles de luz en 414 px, así que cada escalón mide poco más de 2 px y no se ve a rayas **\[M\]**.

**La aurora que quedó anotada para la bienvenida:** no la usaría. El piso hace ese papel y no se mueve sin motivo.

### Columnas

Hoy la columna de la mascota mide 610 en casi todas las pantallas y 470 en Personaliza, así que la mascota salta de tamaño al entrar y al salir **\[C\]**. **Déjala fija:** 540 para la mascota, 460 de contenido, 80 libres a la derecha. En ventanas más anchas crecen en la misma proporción.

### Letra

La misma de la app, Google Sans, con Inter de respaldo como hoy **\[C\]**.

| Uso                  | Hoy                                  | Propuesta                                        |
|----------------------|--------------------------------------|--------------------------------------------------|
| Título de bienvenida | 53                                   | 46, renglón de 52                                |
| Título final         | 43                                   | 36                                               |
| Los demás títulos    | 36 a 42                              | 30                                               |
| Porcentaje           | 13 en la 0.14.0, 44 en la rama nueva | 64                                               |
| Texto                | 15 a 19                              | 15 a 17, blanco al 78 %                          |
| Detalle              | 11 a 13                              | 12.5 a 13, blanco al 72 %. Nada por debajo de 12 |

Peso 600 en títulos y botones, no 700. Google Sans viene como un solo archivo de peso variable **\[C\]**: **comprueba en Windows que 500 y 600 salgan de verdad** y no simulados.

El color del texto deja de salir de la tabla de temas: blanco al 98, 78 o 72 %.

### Botones

Una fila, siempre en el mismo lugar: a 40 px de abajo y a 80 de la derecha. **El principal no se mueve de una pantalla a otra**, y el ratón tampoco tiene que hacerlo.

| Pieza                 | Medida                                            |
|-----------------------|---------------------------------------------------|
| Alto y curva          | 44, cápsula de 22                                 |
| Ancho                 | 120 como mínimo; 24 de aire a cada lado del texto |
| Separación            | 12                                                |
| Dentro de una tarjeta | 34 a 36 de alto                                   |

| Estado           | Principal                                      | Neutro                       |
|------------------|------------------------------------------------|------------------------------|
| Reposo           | acento, letra `#14141B`                        | blanco al 13 %               |
| Encima           | con 12 % de blanco                             | blanco al 19 %               |
| Presionado       | con 12 % de negro                              | blanco al 25 %               |
| Sin poder usarse | blanco al 10 %, letra al 45 %                  | blanco al 7 %, letra al 45 % |
| Foco con Tab     | línea blanca al 92 % de 2 px, a 4 px del borde | igual                        |

Son los niveles 1 y 3 de [Tintes](20-tintes-controles.md). Fuera el borde de 1.2, la línea de brillo de arriba y la flecha de «Continuar».

``` xml
<!-- Se ve solo cuando el foco llega con el teclado -->
<Style x:Key="FocusRing">
  <Setter Property="Control.Template"><Setter.Value><ControlTemplate>
    <Rectangle Margin="-4" RadiusX="26" RadiusY="26" Stroke="#EBFFFFFF" StrokeThickness="2" />
  </ControlTemplate></Setter.Value></Setter>
</Style>
<!-- en Primary y Secondary: FocusVisualStyle="{StaticResource FocusRing}" -->
```

**Intro y Esc:** `IsDefault` en el principal de la pantalla visible e `IsCancel` en Cancelar, Atrás o Cerrar. Durante el avance, Esc no hace nada: cancelar es un clic a propósito.

### Contraste

El peor caso de los cuatro colores **\[M\]**:

| Qué                                     | Contraste                                                |
|-----------------------------------------|----------------------------------------------------------|
| Subtítulo, blanco al 78 %               | 12.3:1                                                   |
| Detalle del avance, al 72 %             | 9.9:1                                                    |
| Ruta dentro de la tarjeta               | 7.8:1                                                    |
| Letra de un botón neutro                | 6.2:1; encima 5.3; presionado 4.5                        |
| Botón principal contra el piso          | 4.3:1                                                    |
| «Desinstalar y borrar», letra `#FF827C` | 4.8:1 sobre el piso gris. Sobre el violeta bajaría a 3.3 |

El riel vacío del anillo queda en 1.8:1. Está bien: el avance lo dicen el arco y el número.

## El instalador, pantalla por pantalla

![El recorrido con el color cian](img/i02-instalador-recorrido.jpg)

*El recorrido con el color cian*

### 1. Bienvenida

| Hoy **\[C\]**                                  | Cambio                                                                                       |
|------------------------------------------------|----------------------------------------------------------------------------------------------|
| Fondo morado con diagonales                    | El piso                                                                                      |
| Mascota de 709, cortada abajo y a la izquierda | 600, con centro en 196, 392. Se corta solo a la izquierda                                    |
| Dos botones de 60, apilados                    | Fila común: Cancelar, Continuar                                                              |
| Idioma: botón de 224 × 42 abajo a la derecha   | Arriba, junto a los controles de la ventana. Callado: sin relleno hasta pasar encima         |
| Menú de idioma con punto de color              | Nace del botón, hacia abajo. Fondo `#1C1C22`, esquina 14, filas de 38, marca de verificación |

### 2. Personaliza

| Hoy **\[C\]**                         | Cambio                                                                               |
|---------------------------------------|--------------------------------------------------------------------------------------|
| Orden: carpeta, color, casillas, NTFS | **Color primero.** Es lo que da gusto; la carpeta casi nadie la cambia y va al final |
| Cuatro mascotas de 49 con borde       | 46 en cuadros de 64, esquina 18. La elegida: blanco al 13 % y borde de acento de 2   |
| Dos casillas de Windows               | Los interruptores de la app, en una tarjeta: blanco al 8 %, esquina 18, filas de 54  |
| Campo de la ruta de 50                | Última fila de la tarjeta, con Cambiar en neutro                                     |
| Caja «Indexación rápida NTFS»         | Una línea: «Luego eliges tus carpetas en Scout.»                                     |

Al elegir un color cambian a la vez mascota, piso, interruptores y botón, en 240 ms. **Esa es la mejor vista previa que puede haber.**

### 3. Avance

El anillo reemplaza a la mascota grande; no se suma a ella.

| Pieza          | Valor                                                                                   |
|----------------|-----------------------------------------------------------------------------------------|
| Anillo         | radio 112, trazo 16, centro en 250, 356. Es `GlowRing` tal como está, con otros números |
| Mascota dentro | 142, con su gradiente y su exploración de siempre                                       |
| Porcentaje     | 64, a la derecha del anillo                                                             |
| Debajo         | título de 22, etapa de 16, archivos y tamaño de 13                                      |

Qué significa cada parte de la vuelta **\[C\]**:

| Etapa                                | Del anillo      |
|--------------------------------------|-----------------|
| Validando el paquete                 | 0 %, sin medida |
| Copiando archivos                    | 0 a 42 %        |
| Verificando archivos                 | 42 a 85 %       |
| Finalizando instalación              | 90 %            |
| Configurando integración con Windows | 95 %            |
| Listo                                | 100 %           |

Copiar y verificar se llevan casi toda la vuelta y avanzan archivo por archivo, así que el ritmo es parejo. No hay que inventar nada.

**Cuando no hay medida** (validando, recuperando, restaurando, cerrando Scout) el motor manda 0 **\[C\]**. Un anillo vacío y quieto parece trabado. Ahí gira un arco de un cuarto de vuelta, 1.4 s por vuelta, y no se escribe porcentaje. Al restaurar va en blanco `#D8D8DE`, porque ya no está instalando.

### 4. Final

- «Scout está instalado» y su línea. Botones: Cerrar, Abrir Scout.
- La mascota vuelve a crecer y mira hacia el resultado, como ya hace **\[C\]**.
- **La luz de entrega:** una línea de 300 px en la orilla de abajo, justo bajo «Abrir Scout». Blanca al centro y de tu color a los lados. Entra en 350 ms y a los 2.2 s ya se fue. Es la misma idea que elegiste para cuando Scout responde: «ya está, y está aquí».

### 5. Pendiente, cancelada y falló

![Los cuatro estados que no son el camino feliz](img/i03-instalador-estados.jpg)

*Los cuatro estados que no son el camino feliz*

| Pantalla                               | Cuándo sale **\[C\]**                                                | Cambio                                                                                                                    |
|----------------------------------------|----------------------------------------------------------------------|---------------------------------------------------------------------------------------------------------------------------|
| **Integración pendiente**              | Falta .NET, falló el teclado o cancelaste cuando ya estaba instalado | Cada aviso en su tarjeta, con icono ámbar y texto blanco. Hoy van en un párrafo, con direcciones web escritas completas   |
| **Cancelada**                          | Cancelar                                                             | Piso gris. Sin icono: no pasó nada malo                                                                                   |
| **Falló**                              | Cualquier error                                                      | Piso gris, icono `#FF827C`, primero la causa y luego «Tus índices, modelos y preferencias no se tocaron.» Se añade Cerrar |
| **Instalado, configuración pendiente** | Falla un paso después de instalar                                    | Igual que Pendiente, no como fallo: Scout ya está                                                                         |

**El piso pierde el color, la mascota no.** Así se nota de un vistazo que algo no terminó, sin poner nada rojo.

![La ventana chica y el panel de detalles](img/i08-chica-y-detalles.jpg)

*La ventana chica y el panel de detalles*

**Los detalles** son un panel de 580 × 350 dentro de la ventana: `#1C1C22`, esquina 22, con lo de atrás oscurecido al 55 %. Cada pendiente trae su botón. Esc lo cierra.

**En ventana chica** (menos de 940 de ancho, menos de 565 de alto, o texto de Windows muy grande **\[C\]**) la mascota grande se esconde, como hoy. En el avance sí aparece, dentro de un anillo de 74 con trazo de 11: es justo lo que ya hizo la rama nueva.

### 6. Al actualizar desde Scout

Abre directo en el avance, sin bienvenida.

1.  Título «Actualizando Scout», arco girando y «Cerrando Scout», que ya existe como texto en el desinstalador.
2.  En cuanto Scout cierra, sigue el anillo normal.
3.  Al llegar a 100 % abre Scout y se cierra, como hoy **\[C\]**. No enseña la pantalla final.

## El desinstalador

![Las pantallas del desinstalador](img/i04-desinstalador.jpg)

*Las pantallas del desinstalador*

Ventana de 780 × 500, igual que hoy. Mascota de 196 a la izquierda, contenido desde 262, botones de 40 a 24 px de abajo.

| Pantalla                 | Hoy **\[C\]**                                            | Cambio                                                                                                                        |
|--------------------------|----------------------------------------------------------|-------------------------------------------------------------------------------------------------------------------------------|
| **Elegir**               | Tres tarjetas con borde; la elegida, con borde de acento | Blanco al 8 %, la elegida al 16 %, sin borde. Un círculo de selección a la izquierda, para que se entienda que es una de tres |
| **Botón de Reparar**     | Acento                                                   | Se queda: no destruye nada                                                                                                    |
| **Botón de Desinstalar** | Acento                                                   | **Neutro.** Es la regla de Apple para lo que borra                                                                            |
| **Borrar mis datos**     | Relleno `#E0606F` con letra blanca, 3.5:1                | Neutro con la palabra en `#FF827C`. El piso pasa a gris en 240 ms                                                             |
| **Confirmar**            | Casilla debajo de las tarjetas                           | Dentro de la tarjeta de borrar, junto a lo que confirma. El botón sigue apagado hasta marcarla                                |
| **Avance**               | Barra de 9                                               | Anillo de 86 con trazo de 12, mascota de 110                                                                                  |
| **Resultado**            | Título y texto                                           | Igual, con Cerrar como principal                                                                                              |
| **Falló**                | Igual que el resultado                                   | Piso gris e icono                                                                                                             |

**Sin Intro en Desinstalar ni en Borrar.** Reparar y Cerrar sí responden a Intro.

El avance de Desinstalar solo tiene tres saltos: 4, 20 y 70 % **\[C\]**. Mientras no reporte más pasos, usa el arco que gira en vez del número. Reparar y borrar datos sí avanzan de verdad.

## Movimiento

![Las dos transiciones grandes, cuadro por cuadro](img/i09-transiciones.jpg)

*Las dos transiciones grandes, cuadro por cuadro*

| Momento           | Qué pasa                                                  | Tiempo                             |
|-------------------|-----------------------------------------------------------|------------------------------------|
| Entre pantallas   | Lo que sale se apaga; lo que entra aparece y recorre 8 px | 90 ms y 180 ms, con 70 de desfase  |
| Fila de botones   | Cambia el texto. No se mueve                              | igual                              |
| Continuar         | La mascota se hace a un lado y vuelve (`pose.Launch`)     | 720 ms, como hoy **\[C\]**         |
| Elegir color      | Todo cambia de color a la vez; la mascota asiente         | 240 ms                             |
| **Instalar**      | La mascota se encoge y viaja al centro del anillo         | 420 ms, suave al salir y al llegar |
| Aparece el anillo | Cuando la mascota casi llegó, de 120 a 112 de radio       | desde 260 ms, dura 180             |
| Avance            | El arco se desliza al valor nuevo                         | 280 ms, como `GlowRing` **\[C\]**  |
| 100 %             | Se queda completo                                         | 450 ms                             |
| **Final**         | El anillo se apaga y la mascota crece                     | 160 y 420 ms                       |

La mascota se mueve entera, sin estirarse, como piden sus propias reglas **\[C\]**. Son dos momentos en toda la instalación, por eso aquí sí cabe una transición más larga que en la barra.

### Con menos movimiento

`SystemParameters.ClientAreaAnimation` apagado:

- Las pantallas cambian de golpe. Ni desplazamiento ni fundido.
- La mascota ya está dentro del anillo cuando aparece el avance.
- El arco salta al valor nuevo.
- Sin luz de entrega.
- Donde giraría el arco queda quieto, y la etapa se escribe con puntos suspensivos.

### Otros modos

| Modo                         | Cómo queda                                                                                                                              |
|------------------------------|-----------------------------------------------------------------------------------------------------------------------------------------|
| Contraste alto               | Colores de `SystemColors` en fondo, texto y botones, con borde. Hoy solo se quitan los brillos: el resto conserva sus colores **\[C\]** |
| Texto de Windows hasta 225 % | Sigue `ScoutAccessibility` **\[C\]**. Los botones crecen con él y se conserva la fila                                                   |
| Sin tarjeta gráfica          | Se ve igual. Todo es pincel                                                                                                             |
| Lector de pantalla           | Nombre en cada mascota de color, y la etapa como región viva: anuncia el cambio de etapa, no cada porcentaje                            |

## Las piezas nuevas en el código

**La mascota y el anillo van en el mismo lienzo,** para que crezcan juntos cuando cambia el tamaño de la ventana:

``` xml
<Viewbox x:Name="MascotArea" Grid.Column="0" Stretch="Uniform" IsHitTestVisible="False">
  <Canvas Width="540" Height="690">
    <Border x:Name="ProgressRingHost" Canvas.Left="106" Canvas.Top="212" Opacity="0" />
    <Viewbox Canvas.Left="-104" Canvas.Top="92" Width="600" Height="600" RenderTransformOrigin="0.5,0.5">
      <Viewbox.RenderTransform><TransformGroup>
        <ScaleTransform x:Name="AreaScale" /><TranslateTransform x:Name="AreaMove" />
      </TransformGroup></Viewbox.RenderTransform>
      <!-- MascotRig, sin tocar -->
    </Viewbox>
  </Canvas>
</Viewbox>
```

``` csharp
// 600 → 142 y de (196, 392) a (250, 356)
void PlaceMascot(bool inRing, bool animate)
{
    double size = inRing ? 142.0 / 600 : 1;
    Glide(Get<ScaleTransform>("AreaScale"), ScaleTransform.ScaleXProperty, size, animate);
    Glide(Get<ScaleTransform>("AreaScale"), ScaleTransform.ScaleYProperty, size, animate);
    Glide(Get<TranslateTransform>("AreaMove"), TranslateTransform.XProperty, inRing ? 54 : 0, animate);
    Glide(Get<TranslateTransform>("AreaMove"), TranslateTransform.YProperty, inRing ? -36 : 0, animate);
}
static void Glide(Animatable target, DependencyProperty property, double to, bool animate)
{
    if (!animate || !SystemParameters.ClientAreaAnimation) { target.BeginAnimation(property, null); target.SetValue(property, to); return; }
    target.BeginAnimation(property, new DoubleAnimation(to, TimeSpan.FromMilliseconds(420)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } });
}
```

`MascotPoseLayer` no se entera: mide el ratón sobre `MascotRig`, que sigue siendo el mismo objeto con su propia transformación. **Este código no está compilado ni probado.**

### Qué archivo cambia

| Archivo                              | Cambio                                                                                                                                                                                                                                                |
|--------------------------------------|-------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|
| `ScoutInstaller.xaml`                | Fondo, columnas, estilos de botón, foco, orden de Personaliza, idioma arriba, avance con una mascota, Cerrar al fallar, panel de detalles                                                                                                             |
| `ScoutUninstaller.xaml`              | Fondo, tarjetas, casilla dentro, anillo                                                                                                                                                                                                               |
| `VisualComponents.cs`                | Se van las variantes claras, `GlassPolishOverlay`, `GlassRimTop` y los bordes. Entran el piso y los blancos. Contraste alto con colores del sistema                                                                                                   |
| `InstallerController.cs`             | `colors`: el acento pasa a ser el quinto tono y se añade el del piso. Deja de revisar el tema de Windows cada 1.3 s; el tamaño del texto se sigue revisando. `PlaceMascot`, pausa en 100 %, `Show` con menos movimiento, `--update` directo al avance |
| `UninstallerController.cs`           | Color guardado, `Danger` fuera, piso gris al borrar, título según lo que encontró Reparar                                                                                                                                                             |
| `GlowRing.cs`                        | Una opción para girar sin medida                                                                                                                                                                                                                      |
| `translations.json` y `UiStrings.cs` | «Actualizando Scout», «Qué falta», «Abrir sitio», el título de Reparar con archivos dañados, y los dos textos de NTFS                                                                                                                                 |
| `tests/Scout.Setup.Ui.Checks`        | Pide los cuatro acentos viejos y botones de 50 o más: pasan a los tonos nuevos y a 44. Lo del anillo se cumple igual                                                                                                                                  |

**Un estilo compartido:** los botones están escritos dos veces, uno por ventana **\[C\]**. Pásalos a un `SetupStyles.xaml` que carguen las dos, igual que ya hacen con `ScoutBrand.xaml`.

## Lo que cuesta

| Cosa                  | Costo                                                                                           |
|-----------------------|-------------------------------------------------------------------------------------------------|
| En reposo             | Nada nuevo. Hay menos que hoy: se van tres diagonales, un brillo y las líneas de luz            |
| Las dos transiciones  | 420 ms cada una, redibujando la mascota. Sin tarjeta gráfica puede verse menos fluida **\[E\]** |
| El anillo             | Se redibuja al cambiar el porcentaje, como ya hace                                              |
| Tamaño del instalador | Igual: ninguna imagen ni letra nueva                                                            |
| Para probar           | Una versión en lugar de dos                                                                     |

## Orden para implementarlo

Cada paso se puede publicar solo.

1.  **Acentos y letra oscura** en los botones, foco, Intro y Esc. Arregla lo que hoy no se lee.
2.  **Textos de NTFS**, Cerrar al fallar y `--update` directo al avance.
3.  **El piso,** las esquinas y los botones en cápsula, con el estilo compartido.
4.  **Columnas fijas y una sola mascota** en el avance.
5.  **Personaliza** en su orden nuevo, idioma arriba.
6.  **Movimiento:** cambio de pantalla, viaje al anillo, pausa en 100 % y luz de entrega.
7.  **Desinstalador.**
8.  **Panel de detalles** y contraste alto.

Los pasos 1 y 2 arreglan lo que hoy falla y pueden ir antes que el rediseño.

## Cómo comprobarlo

- Con cada uno de los cuatro colores, la letra del botón principal pasa de 4.5:1.
- En ninguna pantalla se ven dos mascotas grandes ni dos botones con color. La del encabezado no cuenta.
- Pasa de Bienvenida a Personaliza y regresa: la mascota y la fila de botones no se mueven de lugar.
- Recorre todo solo con Tab, Intro y Esc. Siempre se ve dónde estás.
- Pon Windows en modo claro, también con el instalador abierto: nada cambia.
- Instala, cancela a la mitad y vuelve a intentar.
- Quita .NET del equipo de prueba, o usa un paquete sin él: sale la pantalla de pendiente con su botón.
- Actualiza desde Scout: nunca aparece «Bienvenido».
- Apaga los efectos de animación en Windows: nada se desliza y se entiende igual.
- Pon el texto de Windows al 150 y al 225 %. Los botones siguen visibles.
- En Windows 11 hay una sola curva en cada esquina. En Windows 10 son rectas, y está bien.

## Lo que no se comprobó

- **Nada de esto se probó dentro de Scout.** No compilé el código ni abrí el instalador.
- «Hoy» está redibujado leyendo el XAML; puede variar unos píxeles frente a la ventana real.
- Los nombres de archivo, los tamaños y los porcentajes de las imágenes son de ejemplo.
- El comportamiento sin tarjeta gráfica y los pesos de la letra hay que verlos en Windows.
