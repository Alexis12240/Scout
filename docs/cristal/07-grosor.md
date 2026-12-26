# Tamaño y grosor

Al crecer, el cristal se comporta como una pieza más gruesa: sombra más fuerte, luz más difusa y menos transparencia. Es lo que hace que un menú no parezca un botón estirado.

> **Ajustada para la meta de 2026.** El tinte ya no depende del grosor: lo decide el tipo de superficie. El grosor sigue mandando en la lente, la sombra y el largo del degradado, que es casi fijo.

## Lo que hay que lograr

- El material grande es más marcado que el pequeño **\[A 7:02\]**.
- Sombra: 15 % en un menú y 1 a 2 % en un botón, sobre el mismo fondo **\[M, informe\]**.
- Tinte: 56 % en un menú y 48 % en un botón **\[M, informe\]**.
- Desenfoque: el panel difumina 1.5 % de su alto; el botón casi nada **\[M 15:14 y 6:55\]**.
- La lente no crece sin límite: el panel conserva una franja angosta **\[M 15:14\]**.

> **Imagen de terceros no incluida.** Del disco a la cápsula y al menú. WWDC25, sesión 219, minuto 0:53.

## Cómo está en Scout

El grosor existe por accidente: el bisel crece con el tamaño hasta 39 px en el panel, y cada isla tiene su degradado de tinte **\[C\]**. Desenfoque, sombra y brillo son iguales en todas.

## Una sola variable

En vez de ajustar cada capa por isla, calcula un grosor de 0 a 1 y que todas lo lean:

``` csharp
// h: alto actual en DIP. 64 es una barra; 300, un panel
double thickness = Smooth(Math.Clamp((h - 64.0) / 236.0, 0, 1));
```

| Capa                      | Grosor 0      | Grosor 1 | Mezcla            |
|---------------------------|---------------|----------|-------------------|
| Desenfoque, sigma         | 0.6 o 2 px    | 4 px     | lineal            |
| Alto óptico               | alto real     | 84       | `min(h, 84)`      |
| Largo del degradado negro | 0.70 del alto | 90 px    | `min(0.70·h, 90)` |
| Resplandor                | 0.8           | 1.0      | lineal            |
| Sombra lisa               | 4 %           | 8 %      | lineal            |
| Sombra con texto          | 9 %           | 12 %     | lineal            |

Barra y reproductor quedan en 0.01 y 0. Un menú de 200 de alto, en 0.61. El panel de 420, en 1.

## Mientras crece

El grosor sigue al alto **de ese instante**. Así el panel nace delgado, como la barra de la que sale, y engorda al llegar. Eso resuelve solo la transición, sin otra curva.

Dos cuidados:

- **No uses el rebote.** Si el alto se pasa un 3 %, el grosor también, y la sombra tiembla. Limita el grosor al alto final.
- **Al cerrar, igual.** El panel adelgaza al encoger.

## Casos difíciles

- **Panel con pocos resultados.** De 90 px de alto, debe parecer una barra. La fórmula lo da: 0.03.
- **Resultados que cambian al escribir.** El alto salta entre 90 y 420. Suaviza el grosor en 200 ms, para que la sombra no palpite con cada letra.
- **Ancho.** Un botón ancho no es grueso. Usa el lado corto: `min(ancho, alto)`.
- **Islas unidas.** Mezcla los grosores con el mismo peso con el que `LiquidFusion` mezcla los tintes.

## Orden para implementarlo

1.  La función, con pruebas para 48, 64, 74, 200 y 420.
2.  Sombra y largo del degradado.
3.  Desenfoque, cuando la lente acepte sigma variable.
4.  Los mismos valores en `LiquidFusion`.

## Cómo comprobarlo

- Barra y panel sobre el mismo gris: la sombra del panel es entre 1.5 y 2 veces la de la barra.
- Durante la apertura, la sombra nunca baja de un cuadro al siguiente.
- Al terminar la fusión y mostrarse cada isla por su cuenta, no hay salto: diferencia máxima de 3 niveles en cualquier punto.
