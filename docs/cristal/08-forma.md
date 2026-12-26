# Forma y fusión

La forma es una sola función de distancia. De ella salen el recorte, la lente, el borde y la sombra. Cuando dos islas se acercan, sus distancias se mezclan y nace una sola pieza.

> **Ajustada para la meta de 2026.** La barra es una cápsula: los radios pasan a 37 en la barra y 32 en el reproductor, y el hueco entre islas a 12. El resto de la guía no cambia: la fusión ya acepta esas medidas.

## Lo que hay que lograr

- Se atraen y se funden como un líquido, sin costuras **\[M 7:19 e informe\]**.
- Dos cápsulas empiezan a tocarse a 0.28 de su alto, y son una sola pieza unos 400 ms después **\[M, informe\]**.
- Al separarse, el cuello se adelgaza y se rompe antes de 310 ms **\[M, informe\]**.
- Una forma dentro de otra comparte centro: 33 de radio más 35 de margen dan 68 **\[M 1:38\]**.

## Cómo está en Scout

Es la parte mejor resuelta del motor **\[C\]**:

- `LiquidFusion.ps` une barra, reproductor y panel en un solo campo, con cuello, puntas que se retraen y color que pasa de uno a otro.
- `LiquidIslandMotion` da las poses como funciones puras. Abrir y cerrar no son la misma película al revés.
- Cambiar de idea a la mitad no da saltos.

**No la rehagas.** Lo que sigue son ajustes.

## Las piezas del campo

``` hlsl
float join(float a, float b, float k) {       // unión suave cúbica, la de hoy
    float h = max(k - abs(a - b), 0) / max(k, 0.001);
    return min(a, b) - h*h*h*k*0.1666667;
}
```

`k` es la distancia a la que dos formas se sienten. En Scout va de 0 a 40 y solo durante el movimiento. En reposo es 0 y las islas quedan a 8 px sin tocarse. Está bien: a 8 px, con `k` de 24 o más se pegarían.

**Cuánto se atraen según `k`.** Dos lados paralelos se unen cuando el hueco es menor que `k/3`. Para que dos cápsulas de 74 se toquen a 0.28 de su alto, 21 px, hace falta `k` de 62.

## Radios concéntricos

``` csharp
double inner = Math.Max(4.0, outer - margin);
```

| Contenedor       | Radio | Margen | Radio interior |
|------------------|-------|--------|----------------|
| Barra en cápsula | 37    | 8      | 29, o círculo  |
| Barra            | 19    | 8      | 11             |
| Reproductor      | 17    | 8      | 9              |
| Panel            | 23    | 8      | 15             |

- La carátula del reproductor y la fila seleccionada del panel deben seguir la tabla. Un radio fijo de 10 en todos lados se nota en las esquinas.
- Si el margen es distinto en horizontal y vertical, usa el menor.
- Una cápsula cambia menos que un rectángulo: si el elemento está a más de un radio de la esquina, no necesita corresponder.

## Esquinas

Scout usa arcos circulares. Apple usa curvas que entran más despacio. Con radio 19 en una pieza de 74, la diferencia es de 1 px. **No vale la pena ahora:** complica la distancia y obliga a recortar todo el contenido de la misma forma.

## Lo que hay que cambiar en `LiquidFusion`

| Punto               | Hoy                             | Propuesta                                                                                           |
|---------------------|---------------------------------|-----------------------------------------------------------------------------------------------------|
| Lente               | perfil quíntico, 22 px de bisel | la curva de [Lente](02-lente.md) con el alto de la isla que domina                                  |
| Borde               | 0.45 de piso                    | línea oscura y luz abajo, como en [Borde](03-borde.md)                                              |
| Tinte               | un color por isla               | el degradado mide desde la orilla de abajo de **la forma unida**, para que el cuello no quede negro |
| Destello            | sigue al ratón                  | se quita                                                                                            |
| Compresión de luces | siempre                         | se quita                                                                                            |
| Sombra              | 8 px                            | la misma fórmula que en reposo                                                                      |
| Normal              | diferencia de 1 px, piso 0.05   | igual                                                                                               |

El alto óptico de la pieza unida es una mezcla:

``` hlsl
float3 w = exp(-max(own, 0) * 0.15);            // own: distancia a cada isla, ya calculada
float H = dot(w, opticalHeights) / dot(w, 1);
```

## El límite del sombreador

`ps_3_0` permite 512 instrucciones y 224 constantes. `LiquidFusion` evalúa el campo seis veces y ya es largo. Si al añadir la lente nueva no compila, quita primero una de las muestras de neblina, luego la segunda evaluación para la sombra.

## Casos difíciles

- **Cuello con contenido detrás.** El texto del reproductor aparece cuando el cuello ya se retira. Está bien así.
- **Hueco invertido.** Si las islas se enciman, la distancia dentro crece en falso y la franja de lente sale más angosta. Pasa menos de 100 ms.
- **Clics.** El hueco entre islas no deja pasar el clic a la ventana de atrás. Es un problema conocido del proyecto, y no de la forma.
- **Relevo.** Al terminar, cada isla vuelve a dibujar su cristal en 120 ms. Si las fórmulas difieren, ahí se ve. Por eso cada cambio se hace en los dos sombreadores a la vez.

## Orden para implementarlo

1.  Un solo archivo de texto HLSL con las funciones comunes, pegado en los dos sombreadores.
2.  Borde y lente nuevos en la fusión.
3.  Radios concéntricos en carátula y selección.

## Cómo comprobarlo

- Congela la fusión en reposo y compárala con las tres islas separadas: ±3 niveles.
- Abre y cierra diez veces seguidas a la mitad: ningún salto mayor de 2 px entre cuadros.
- En el cuello, recorre la línea central: no debe haber una línea clara donde estaba el borde de la barra.
