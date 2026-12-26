# Tintes en botones y controles

El tinte de la superficie está en [Tinte y color](05-tinte.md). Esta guía es sobre lo que va encima: botones, filas, interruptores, avisos y todo lo que podría llevar color.

**En una frase:** en cada vista, un solo control lleva el color de acento, y es el que haría la mayoría de la gente. Todo lo demás es blanco sobre cristal.

![A la izquierda, la regla aplicada. A la derecha, lo mismo con color en todo.](img/g03-tintes-si-no.jpg)

*A la izquierda, la regla aplicada. A la derecha, lo mismo con color en todo.*

## Lo que dice Apple

De las guías de Color y de Botones, y de las sesiones 251 y 269 **\[A\]**:

- El cristal **no tiene color propio**. Se colorea solo para dar énfasis: un estado o la acción principal.
- Se colorea **el fondo del control**. El símbolo y el texto quedan en blanco o negro.
- **Uno o dos botones prominentes por vista**, como mucho. Para el resto se cambia el estilo, no el tamaño.
- Si varios controles llevan color, ninguno destaca.
- Un botón que destruye algo **nunca es el principal**, aunque sea lo que la persona vino a hacer.
- El botón de cancelar es secundario; el de confirmar dice qué va a pasar, no «Aceptar».
- Al presionar siempre hay una respuesta visible.
- Sobre contenido muy colorido, los controles van en un solo tono.

## Los cinco niveles

Todo control de Scout cae en uno de estos. Si dudas, usa el de abajo.

| Nivel            | Cómo se ve                                   | Cuándo                                                   |
|------------------|----------------------------------------------|----------------------------------------------------------|
| **1. Principal** | Relleno de acento, letra oscura              | Una vez por vista: Abrir, Confirmar, Actualizar          |
| **2. Encendido** | Acento solo en la parte que indica el estado | Interruptor activo, tramo lleno de un deslizador, avance |
| **3. Neutro**    | Blanco al 13 %, letra blanca                 | Los demás botones con forma                              |
| **4. Callado**   | Sin relleno; blanco al 10 % al pasar encima  | Iconos de la barra, pasos secundarios                    |
| **5. Aviso**     | Icono con color, palabra en blanco           | Eliminar, error, advertencia                             |

El nivel 2 puede repetirse, porque no pide atención: informa. El nivel 1 no.

## Valores

Sobre la barra, el panel y la ventana de widgets, que son siempre oscuros:

| Pieza             | Reposo      | Encima                    | Presionado               | Sin poder usarse              |
|-------------------|-------------|---------------------------|--------------------------|-------------------------------|
| Principal         | acento      | acento con 12 % de blanco | acento con 12 % de negro | blanco al 10 %, letra al 45 % |
| Neutro            | blanco 13 % | blanco 19 %               | blanco 25 %              | relleno 7 %, letra al 45 %    |
| Callado           | nada        | blanco 10 %               | blanco 16 %              | letra al 40 %                 |
| Fila de lista     | nada        | blanco 8 %                | blanco 20 %              | letra al 45 %                 |
| Fila seleccionada | blanco 16 % | blanco 19 %               | blanco 24 %              | no aplica                     |
| Riel apagado      | blanco 22 % | blanco 28 %               | no aplica                | blanco 12 %                   |
| Línea divisoria   | blanco 18 % | no aplica                 | no aplica                | no aplica                     |

En las ventanas sólidas con tema claro, cambia blanco por negro y usa la mitad de cada porcentaje **\[E\]**.

**Con un botón neutro sobre lo peor posible**, una ventana blanca detrás del panel, la letra blanca queda en 5.4:1. La fila seleccionada queda en 5.0:1 **\[M\]**.

## El color de acento de Scout

Scout tiene seis. Contraste de la letra encima del relleno **\[M\]**:

| Acento                     | Letra oscura `#14141B` | Letra blanca | Como letra sobre el panel, en el peor caso |
|----------------------------|------------------------|--------------|--------------------------------------------|
| Cian de Scout `#429CFF`    | 6.5                    | 2.8          | 2.7                                        |
| Violeta de Scout `#8C79FF` | 5.5                    | 3.3          | 2.3                                        |
| Cian `#46D9EE`             | 10.8                   | 1.7          | 4.5                                        |
| Violeta `#B98AFF`          | 7.1                    | 2.6          | 2.9                                        |
| Ámbar `#FFC05A`            | 11.3                   | 1.6          | 4.7                                        |
| Coral `#FF887E`            | 7.9                    | 2.3          | 3.3                                        |

Dos conclusiones:

1.  **La letra sobre el acento va oscura en los seis.** `AccentTheme` ya lo hace bien **\[C\]**. El instalador no: usa letra blanca con su propio morado, y ahí se salva porque ese morado es más oscuro (`#793DF0`).
2.  **El acento no sirve como color de letra sobre cristal.** Cuatro de seis bajan de 3.4:1. Un enlace o un encabezado en acento va solo en ventanas sólidas o en la zona negra de la barra.

### El relleno también es cristal, pero apenas

``` hlsl
float l = dot(fondo, float3(0.2126, 0.7152, 0.0722));
c = acento * (0.92 + 0.08 * l);
```

En la primera versión de estas guías la mezcla iba de 0.70 a 1.00, como el botón del video de 2025. **La corrijo:** con 0.70, el violeta de Scout y la letra oscura quedan en 3.0:1. Con 0.92 quedan en 4.7:1 y todavía se nota que el color vive con lo de atrás.

Fuera de las islas usa el color liso. Un botón chico en una ventana de ajustes no gana nada con este cálculo.

## Pieza por pieza

### Fila seleccionada

Hoy `SelectionBrush` es una mezcla opaca: 20 % de acento sobre `SurfaceBrush` **\[C\]**. Sobre cristal se ve como un parche pintado que tapa el fondo. Lo mismo pasa con `HoverBrush`, al 8 %, que además usa la lista, los botones y los menús.

``` csharp
// solo para las islas y los menús de cristal
Put("GlassHover",    Color.FromArgb(20, 255, 255, 255));   //  8 %
Put("GlassSelected", Color.FromArgb(41, 255, 255, 255));   // 16 %
Put("GlassPressed",  Color.FromArgb(51, 255, 255, 255));   // 20 %
Put("GlassNeutral",  Color.FromArgb(33, 255, 255, 255));   // 13 %
Put("GlassLine",     Color.FromArgb(46, 255, 255, 255));   // 18 %
```

Deja `HoverBrush` y `SelectionBrush` como están para las ventanas sólidas. Es el cambio con mejor relación entre trabajo y resultado de toda esta guía.

El borde de acento que hoy rodea la fila elegida se quita: el relleno basta. **Se conserva solo si el foco llegó con Tab.**

### Interruptor

- **Encendido:** riel de acento, perilla blanca.
- **Apagado:** riel blanco al 22 %, no `#687080` sólido.
- La perilla de cristal que ya tiene `LiquidThumb` se queda igual.
- El estado no depende solo del color: la posición de la perilla lo dice.

### Deslizador y avance

Tramo lleno en acento, el resto en blanco al 22 %. El avance del reproductor va **en blanco**, no en acento: cambia todo el tiempo y no pide nada.

### Botones de icono

Sin color. Un icono activo, como el micrófono grabando, se marca con relleno blanco al 25 %. El rojo se reserva para grabar, porque ahí sí avisa de algo que la persona debe saber.

### Eliminar y avisos

| Dónde                        | Cómo                                                                                  |
|------------------------------|---------------------------------------------------------------------------------------|
| Dentro de un menú de cristal | Icono `#FF827C`, palabra en blanco, al final y separado por una línea                 |
| En el diálogo que confirma   | Botón neutro con la palabra en `#FF827C`; el principal es Cancelar o no hay principal |
| Error                        | Icono rojo y texto blanco. Nunca un panel rojo                                        |
| Advertencia                  | `WarningBrush` en el icono, texto normal                                              |

Apple pone la palabra en rojo. Sobre nuestro panel, con blanco detrás, ese rojo queda en 3.2:1; por eso pasa al icono. En ventanas sólidas da 6.8:1 y sí puede ir en la palabra **\[M\]**.

### Etiquetas y teclas

`KeyChip` usa `RaisedBrush`, un gris sólido **\[C\]**. Sobre cristal: blanco al 10 %, sin borde, letra blanca al 75 %.

### Color que viene del contenido

Las portadas, los iconos de los programas y las miniaturas ya traen color. **Son la razón para que el resto no lo lleve.** Donde haya portada, como en el reproductor, el acento desaparece y los controles son blancos.

## Cuánto color cabe

Una prueba rápida: entrecierra los ojos frente a la captura.

- Si ves **una** mancha de color además de los iconos, está bien.
- Si ves dos, una sobra.
- Si no ves ninguna, falta saber qué hace Intro. Está permitido solo en la barra vacía.

## Lo que nunca se tiñe

- La barra, el panel y la ventana de widgets completos.
- El texto de la respuesta.
- Los encabezados de grupo.
- Dos botones juntos.
- Un control que no se puede usar.

## Orden para implementarlo

1.  Los cinco pinceles `Glass…` y su uso en la lista de resultados y en el panel de acciones.
2.  Riel apagado y teclas.
3.  Un solo principal por vista, con el [mapa](21-mapa.md) en la mano.
4.  Eliminar y avisos.
5.  El relleno que responde al fondo, solo en el botón Abrir.

## Cómo comprobarlo

- Con cada uno de los seis acentos, la letra del botón principal pasa de 4.5:1.
- En una captura de cada pantalla hay como máximo un relleno de acento con forma de botón.
- Con una ventana blanca detrás, la fila seleccionada se distingue de las demás en al menos 20 niveles de luz.
- En contraste alto, los pinceles `Glass…` se cambian por los colores del sistema, igual que hoy hace `AccentTheme`.
