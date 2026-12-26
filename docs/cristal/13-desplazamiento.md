# Bordes al desplazar

La lista se disuelve antes de llegar al borde, para que nada quede cortado a la mitad ni choque con lo que está fijo.

## Lo que hay que lograr

- El velo empieza lejos del control y sube poco a poco **\[M 9:26\]**.
- Difumina además de aclarar. Un velo plano parece una sombra.
- Aparece solo cuando hay algo debajo **\[A 8:52\]**.
- Hay dos estilos: suave para controles que flotan, y duro para encabezados fijos ([sesión 356](https://developer.apple.com/videos/play/wwdc2025/356/)). Uno por vista, nunca los dos.

Medida del borde suave, con el control terminando en el píxel 99 **\[M 9:26\]**:

| Distancia desde arriba, px | 6    | 30   | 53   | 88   | 100  | 111  | 123  | 135 |
|----------------------------|------|------|------|------|------|------|------|-----|
| Fuerza del velo            | 0.90 | 0.79 | 0.74 | 0.46 | 0.30 | 0.20 | 0.11 | 0   |

Termina a 1.36 veces la altura del control.

> **Imagen de terceros no incluida.** El velo bajo un control. WWDC25, sesión 219, minuto 9:26.

## Cómo está en Scout

- `LiquidBrushes.AttachScrollFadeMask` baja la opacidad hasta 75 de 255 en el 4.5 % de arriba y de abajo, y aparece en 12 px de recorrido **\[C\]**. Se usa en Ajustes y en el actualizador.
- **La lista de resultados no lo usa.** Las filas se cortan en seco contra el borde del panel y contra el pie.

![Tres formas de terminar una lista](img/c11-borde-al-desplazar.jpg)

*Tres formas de terminar una lista*

## Cómo debería quedar

**Lista de resultados.** Nada flota encima: arriba está el borde del panel y abajo el pie con su línea.

- Arriba: borde suave de 24 px, solo si hay algo desplazado.
- Abajo: borde suave de 24 px junto al pie. La línea del pie se atenúa a la mitad, porque el borde ya separa.
- Encabezados de grupo: hoy se van con la lista. Si algún día quedan fijos, usan borde duro.

**Ajustes.** El título fijo sobre la lista usa borde duro: fondo al 94 % y una línea 6 % más oscura que el fondo **\[M 8:52\]**.

``` csharp
// v: 0 en el borde, 1 donde termina la franja
double veil = Interp(v, (0, .92), (.25, .86), (.45, .62), (.60, .36), (.75, .14), (1, 0));
double amount = veil * Smooth(offset / 12);        // aparece en 12 px de recorrido
```

**Cómo hacerlo en WPF:**

1.  **Solo máscara.** `OpacityMask` con esas seis paradas. Es barato y ya existe la función: cambia la franja del 4.5 % por 24 px fijos y la curva.
2.  **Máscara y desenfoque.** Una copia de la franja con `BlurEffect`. Con la lista virtualizada y en movimiento, son dos dibujos más por cuadro.

Empieza por la primera. **El desenfoque solo vale si se nota la diferencia lado a lado**, y con filas de 34 px casi no se nota.

Sobre cristal, la máscara deja ver el propio cristal. No pintes un color encima: se vería la franja.

## Casos difíciles

- **Fila seleccionada en la franja.** Queda atenuada justo la que importa. Al mover la selección, desplaza hasta dejar 24 px libres.
- **Barra de desplazamiento.** Fuera de la máscara.
- **Lista corta.** Sin máscara. Ya se hace.
- **Rueda rápida.** La máscara cambia cada cuadro. Redondea su fuerza a 16 pasos, como ya hace la función con enteros.
- **Contraste alto.** Sin máscara; una línea sólida.

## Orden para implementarlo

1.  Franja en píxeles y curva nueva en `AttachScrollFadeMask`.
2.  Usarla en la lista de resultados.
3.  Margen de 24 px al mover la selección.
4.  Borde duro en Ajustes.

## Cómo comprobarlo

- Con la lista arriba del todo, la primera fila se ve al 100 %.
- A medio camino, ninguna letra queda cortada con más de 15 % de contraste contra el fondo.
- Baja con la flecha 30 filas: la seleccionada siempre se ve entera.
- El desplazamiento mantiene los cuadros que tenía antes.
