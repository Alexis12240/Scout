# Efectos puntuales

De tus siete imágenes salen cuatro efectos que le sirven a Scout y tres que no. Todos siguen una regla: **un efecto tiene que decir algo que está pasando**. Si no pasa nada, no hay luz.

**En una frase:** el resplandor no es una luz nueva. Es el arco de abajo, el que ya tiene el cristal, que se enciende cuando escribes, busca o responde.

> **Imagen de terceros no incluida.** Tus referencias: el anillo que ilumina la tarjeta, el texto que se disuelve y la luz que corre por la orilla.

## Pruébalo aquí

Escribe en la barra. Es la misma cuenta que está más abajo, dibujada en vivo en la página.

> La demostración interactiva solo está en la página original. Las fórmulas que usa están en «El código», más abajo.

El contador mide esta página en tu equipo, no Scout. Sirve para ver lo que más importa: **en reposo son cero cuadros**.

![Al escribir y al buscar, quietas. Dibujadas con el código de la demostración.](img/g04-escribir-buscar.jpg)

*Al escribir y al buscar, quietas. Dibujadas con el código de la demostración.*

La mascota de la prueba es una versión sencilla: mira y se vuelve puntos. La de Scout conserva todas sus animaciones.

## El resplandor de la orilla

Es la imagen que más te gustó, la tarjeta con la luz roja y blanca. La medí **\[M\]**:

- La línea mide cerca de 1.3 pt y es blanca en el origen: 254, 234, 235.
- Se vuelve de color en los primeros 40 pt y se apaga a los 95, por los dos lados de la esquina.
- El halo tiene dos partes: una corta y fuerte, que cae a un tercio en 3 pt, y una larga y tenue que llega a unos 40.
- Vive en la orilla. El centro de la tarjeta sigue negro.

### 1. Al escribir

La luz aparece en la orilla de abajo, justo bajo el cursor, y se apaga sola. Es lo más cercano a lo que describiste.

| Valor           | Cantidad                                           |
|-----------------|----------------------------------------------------|
| Aparece         | en el mismo cuadro de la tecla                     |
| Se apaga        | a la mitad en 110 ms, del todo en 0.6 s            |
| Ancho           | nace de 34 px y se abre hasta 86 mientras se apaga |
| Color           | línea casi blanca, halo en el acento               |
| Teclas seguidas | no se suman: suben hasta 1 y ahí se quedan         |

**Qué dice:** «te escuché». Sirve sobre todo cuando la búsqueda tarda en contestar.

### 2. Al buscar

La luz recorre el contorno, como en tu imagen. **Solo aparece si la búsqueda pasa de 250 ms.** Por debajo de eso, los resultados llegan antes que la luz y sobraría.

| Valor            | Cantidad                                              |
|------------------|-------------------------------------------------------|
| Una vuelta       | 1.5 s                                                 |
| Largo de la cola | 150 px; hacia delante, 34                             |
| Empieza          | bajo el cursor                                        |
| Termina          | se apaga en 0.3 s donde esté, sin completar la vuelta |
| Tope             | a los 8 s deja de girar y queda quieta                |

**Qué dice:** «sigo buscando». Si algún día hay un porcentaje real, la posición de la luz tiene que ser ese porcentaje, no una vuelta.

### 3. Al responder

Elegiste **la orilla**. Ocurre en la barra y en la fila donde Scout contesta hoy; no necesita una ventana de chat.

![Arriba, mientras trabaja. Abajo, al entregar la respuesta.](img/g09-responder-orilla.jpg)

*Arriba, mientras trabaja. Abajo, al entregar la respuesta.*

**Se llena y entrega.** Es la orilla que ya te gusta, pero en vez de dar vueltas avanza de la mascota hacia la derecha según lo que lleva hecho. Al terminar, la luz cae al panel, cruza el hueco y baja por la primera fila, justo donde quedó la respuesta.

| Valor                      | Cantidad                                                  |
|----------------------------|-----------------------------------------------------------|
| Avance                     | real: documentos leídos entre documentos por leer         |
| Punta                      | blanca, con 46 px de cola en acento                       |
| Entrega                    | 430 ms, de la orilla de la barra a 60 px dentro del panel |
| Si no hay avance que medir | se salta el recorrido y solo hace la entrega              |

**Qué dice:** «ya está, y está aquí».

**Lo que hay que saber del código **\[C\]**:** casi todas las órdenes de hoy se cumplen al instante, sin nada que esperar. Ahí solo se ve la entrega. El recorrido sale cuando la respuesta pasa de 250 ms, como en la búsqueda dentro de documentos.

La luz que salía de la mascota y el texto que entraba en azul quedan descartados, igual que la banda blanca de la primera versión.

### Cómo se combinan

Entran las tres: al escribir, al buscar y al responder. Nunca dos luces a la vez: si coinciden, gana la de responder, luego la de buscar. La mascota ya avisa que está buscando con sus tres puntos, así que la luz de buscar solo aparece si tarda.

## Cómo convive con lo demás

- **Con los dos arcos de luz.** Mientras hay resplandor, el arco de abajo baja a 40 %. La luz total no crece: se mueve.
- **Con la apertura.** Al abrir Scout no hay resplandor. La entrada son 130 ms y ya tiene su recorrido de luz.
- **Con el texto.** Todo queda por debajo de los 59 px de la barra. La letra nunca tiene brillo detrás.
- **Con los tintes.** El resplandor cuenta como acento. Mientras esté, el botón principal del panel no se anima.
- **Con fondos claros.** Aclarar algo claro no se ve. Por eso primero oscurece 60 % alrededor y luego pone la luz, igual que la orilla oscura de Apple.

## El código

Va dentro del sombreador de la barra, después del tinte y de la orilla. Está pensado para `ps_3_0`, traducido de la demostración. **No está compilado ni probado en Scout.**

``` hlsl
float4 Pulso;   // x: posición del cursor desde el centro, y: energía 0 a 1
float4 Corre;   // x: posición 0 a 1 en el contorno, y: energía
float4 Resp;    // x: energía, z: avance 0 a 1
float4 Entrega; // x: energía, y: caída 0 a 1. Va en el sombreador del panel
float3 Acento;

float3 Luz(float3 c, float3 l) { return 1 - (1 - c) * (1 - saturate(l)); }

// 1. al escribir. p desde el centro, dep hacia adentro, en píxeles independientes
float w = 34 + 52 * (1 - Pulso.y);
float g = exp(-pow((p.x - Pulso.x) / w, 2)) * Pulso.y * step(0, p.y);
c *= 1 - 0.6 * g * exp(-dep / 16);
c = Luz(c, g * (lerp(Acento, 1, 0.8) * exp(-pow(dep - 0.8, 2))
              + Acento * (0.62 * exp(-dep / 7) + 0.24 * exp(-dep / 20))));

// 2. al buscar. s: distancia recorrida en el contorno; P: contorno completo
float ds = fmod(Corre.x * P - s + P, P);
float t  = min(ds / 150, (P - ds) / 34);
float k  = pow(saturate(1 - t), 1.8) * Corre.y;
float3 co = lerp(1, Acento, smoothstep(0, 0.45, t));
c *= 1 - 0.6 * k * exp(-dep / 14);
c = Luz(c, k * (co * exp(-pow(dep - 0.8, 2)) + Acento * (0.66 * exp(-dep / 6) + 0.26 * exp(-dep / 18))));

// 3. al responder. n: normal hacia afuera
float ca = lerp(-halfSize.x + 30, halfSize.x - 24, Resp.z), ex = p.x - ca;
float ll = smoothstep(5, -5, ex) * pow(saturate(n.y), 0.7);
float pt = exp(-pow(ex / (ex > 0 ? 8 : 46), 2)) * step(0, p.y);
c *= 1 - 0.6 * max(ll * 0.6, pt) * Resp.x * exp(-dep / 14);
c = Luz(c, Resp.x * (ll * (lerp(Acento, 1, 0.25) * 0.85 * exp(-pow(dep - 0.8, 2)) + Acento * 0.30 * exp(-dep / 6))
                   + pt * (exp(-pow((dep - 0.8) / 1.1, 2)) + Acento * 0.5 * exp(-dep / 9))));

// la entrega, en el panel. yt: distancia a su orilla de arriba
c = Luz(c, Entrega.x * Acento * 0.34 * exp(-pow((yt - Entrega.y * 60) / 11, 2)) * (1 - 0.7 * Entrega.y));

c += (Ruido(posicion) - 0.5) / 255;   // evita escalones en el negro
```

Para que quepa, usa **una variante de sombreador por efecto** y ponla solo mientras dura. En reposo sigue el sombreador normal, sin una instrucción de más.

La posición en el contorno, válida para cápsula y para esquina de 19:

``` hlsl
float Contorno(float2 p, float2 hs, float r) {
    float2 q = hs - r; float a = 1.5707963 * r;
    if (p.x >  q.x) { if (p.y < -q.y) return 2*q.x + r * atan2(p.x - q.x, -(p.y + q.y));
                      if (p.y <= q.y) return 2*q.x + a + p.y + q.y;
                      return 2*q.x + a + 2*q.y + r * atan2(p.y - q.y, p.x - q.x); }
    if (p.x < -q.x) { if (p.y >  q.y) return 4*q.x + 2*a + 2*q.y + r * atan2(-(p.x + q.x), p.y - q.y);
                      if (p.y >= -q.y) return 4*q.x + 3*a + 3*q.y - p.y;
                      return 4*q.x + 3*a + 4*q.y + r * atan2(-(p.y + q.y), -(p.x + q.x)); }
    return p.y < 0 ? p.x + q.x : 2*q.x + 2*a + 2*q.y + q.x - p.x;
}
// contorno completo: 4*(q.x + q.y) + 2*pi*r
```

Quién la enciende:

``` csharp
// una sola pieza decide; nadie más escribe energía
void OnKey(double caretX) { x = caretX; pulse = Math.Min(1, pulse * 0.6 + 0.72); Wake(); }
void Tick(double dt)
{
    pulse *= Math.Exp(-dt / 0.16);
    if (pulse < 0.02) pulse = 0;
    run  += ((searchingMs > 250 && searchingMs < 8000 ? 1 : 0) - run) * (1 - Math.Exp(-dt / 0.10));
    if (run < 0.004) run = 0;
    if (pulse == 0 && run == 0 && answer == 0) Sleep();   // suelta CompositionTarget.Rendering
}
```

`SearchTiming` ya sabe cuándo empezó cada búsqueda **\[C\]**. No inventes otro reloj.

**El límite de la ventana.** El margen de Scout es de 10 px (`Stage`). El halo de afuera tiene que morir antes; en la demostración se corta ahí. Por eso casi toda la luz va hacia adentro.

## Los otros tres que sí

### El anillo que ilumina la tarjeta

![El mismo anillo en el instalador, el actualizador y Almacenamiento. Calculado; los porcentajes son de ejemplo.](img/g08-anillo-avance.jpg)

*El mismo anillo en el instalador, el actualizador y Almacenamiento. Calculado; los porcentajes son de ejemplo.*

De tus dos primeras imágenes: la cápsula con 67 %. Lo que la hace buena no es el anillo, es que **el color se derrama sobre lo oscuro** a su alrededor.

- **Dónde:** el avance del **instalador**, con la mascota adentro; la descarga del actualizador, y el disco en uso en Almacenamiento.
- **Dónde no:** alrededor de la mascota en la barra. El avance del índice semántico no lleva este anillo. **Decidido:** el halo que Scout ya dibuja ahí (`ActivityHalo`) se queda como está **\[C\]**.
- **En el instalador:** 112 px de radio y trazo de 16, en el color elegido, con la mascota grande encogida adentro y el porcentaje a un lado, en 64. En ventana chica, 74 y 11. Está completo en [Instalador](23-instalador.md).
- **Valores en lo demás:** trazo de 6 a 8 px según el tamaño, puntas redondas, riel del mismo color al 35 %. Halo de acento al 20 %, de 1.5 veces el trazo de ancho hacia los dos lados.
- **Cómo:** un `RadialGradientBrush` congelado detrás del arco. No uses `BlurEffect` ni `DropShadowEffect`.
- **Costo:** ninguno en reposo. Se redibuja solo cuando cambia el porcentaje, y nunca más de 10 veces por segundo.

### El texto que se enfoca

De «Showreel 2026»: letras que aparecen por degradado y desenfoque. Apple hace lo mismo con la respuesta de Siri **\[M, 101, 43:37\]**.

- **Dónde:** el título de Novedades. Nunca en resultados de búsqueda.
- **Valores:** cada renglón pasa de 0 a 1 de opacidad en 180 ms, con una máscara que baja de arriba a abajo. 60 ms entre renglones. Se animan los primeros ocho; el resto aparece de una vez.
- **Cómo:** `OpacityMask` con un degradado que se desplaza. El desenfoque, de 4 a 0 px, solo en el título y una vez.
- **Cuidado:** `BlurEffect` sobre un párrafo es lo más caro de esta lista. No lo uses ahí.

### El grano contra las rayas

De los catálogos, lo más útil es lo menos vistoso. Un degradado negro largo se ve **a rayas** en muchas pantallas de 8 bits. Una pizca de ruido, de medio nivel, lo quita.

- **Dónde:** el degradado de la barra y de la ventana de widgets. Siempre.
- **Costo:** casi nulo. Es la última línea del código de arriba.
- **Ojo:** en WPF, sin el sombreador, no se puede. Es otra razón para pasar el degradado a HLSL en la etapa 3.

## Los que no conviene usar

| Efecto                                | De dónde          | Por qué no                                                                                     |
|---------------------------------------|-------------------|------------------------------------------------------------------------------------------------|
| Aurora detrás de la barra             | React Bits        | Tapa el escritorio, que es lo que el cristal quiere enseñar. Además se mueve sin que pase nada |
| Agua, tramas y vidrio acanalado       | Paper Shaders     | Son para imágenes propias. Aquí lo de atrás es la ventana de otro programa                     |
| Mallas, humo y rayos                  | Craftwork         | Compiten con los iconos y gastan todo el tiempo                                                |
| Contorno de colores girando sin parar | Muchos asistentes | Cansa, y dice «hay IA» en vez de decir qué está haciendo                                       |

**La bienvenida del instalador tampoco la lleva.** Quedó anotada como posible; al dibujarla, el [piso de color](23-instalador.md) hace ese papel sin moverse.

## Las licencias

Scout es un repositorio con licencia Apache 2.0 **\[C\]**, así que cualquiera puede copiar su código. Eso decide qué se puede traer.

| Catálogo                                                                   | Licencia               | ¿Traer código a Scout?                                                                                                                                           |
|----------------------------------------------------------------------------|------------------------|------------------------------------------------------------------------------------------------------------------------------------------------------------------|
| [Paper Shaders](https://github.com/paper-design/shaders)                   | Apache 2.0             | **Sí**, conservando sus archivos LICENSE y NOTICE y diciendo qué cambió                                                                                          |
| [React Bits](https://github.com/DavidHDev/react-bits/blob/main/LICENSE.md) | MIT con Commons Clause | **Solo la idea.** Deja usarlo dentro de un producto, pero no redistribuir los componentes «ni como versión traducida», y un repositorio abierto los redistribuye |
| [Craftwork Shaders](https://craftwork.design/license)                      | Licencia propia        | **Solo la idea.** No deja compartir el código de su estudio. Los de Paper que incluye siguen siendo Apache 2.0 y conviene tomarlos del original                  |

Leí estas páginas hoy; no soy abogado y pueden cambiar. **Nada de esta guía usa código de los tres.** Las fórmulas salen de medir tus imágenes y los videos.

## Cuánto cuesta a 144 Hz

Cada cuadro dispone de 6.9 ms. Todo es estimación hasta medirlo **\[E\]**:

| Efecto              | Tarjeta gráfica                | Procesador        | Cuánto dura              |
|---------------------|--------------------------------|-------------------|--------------------------|
| Al escribir         | menos de 0.1 ms                | 0.1 ms            | 0.6 s por tecla          |
| Al buscar           | menos de 0.1 ms                | 0.1 ms            | lo que tarde, máximo 8 s |
| Al responder        | menos de 0.1 ms                | 0.1 ms            | lo que tarde             |
| Anillo              | nada                           | 0.1 ms por cambio | 10 cambios por segundo   |
| Texto que se enfoca | 0.2 a 0.6 ms por el desenfoque | 0.3 ms            | medio segundo            |
| Grano               | menos de 0.02 ms               | nada              | siempre que se dibuje    |

**Lo caro no es la luz, es despertar.** En reposo Scout no dibuja nada. Un efecto encendido obliga a WPF a presentar la ventana 144 veces por segundo, y eso cuesta cerca de 1 ms cada vez aunque la luz sea gratis. De ahí salen tres reglas:

1.  Los de responder van a **60 cuadros**, no a 144. Se mueven despacio y no se nota.
2.  Ningún efecto sigue vivo sin un hecho detrás.
3.  Todos tienen un tope de tiempo.

## Cuándo se apaga

| Situación                   | Al escribir           | Al buscar                                 | Al responder            |
|-----------------------------|-----------------------|-------------------------------------------|-------------------------|
| Menos movimiento en Windows | apagado               | la orilla queda en acento al 35 %, quieta | igual, quieta           |
| Ahorro de batería           | apagado               | quieta                                    | quieta                  |
| Con batería, sin ahorro     | 60 cuadros            | 60 cuadros                                | 30 cuadros              |
| Transparencia apagada       | apagado               | línea de acento de 2 px                   | línea de acento de 2 px |
| Contraste alto              | apagado               | texto «Buscando»                          | texto                   |
| Escritorio remoto           | apagado               | texto                                     | texto                   |
| Arrastrando la ventana      | en pausa              | en pausa                                  | en pausa                |
| Ventana oculta              | se cancela            | se cancela                                | se cancela              |
| El equipo va lento          | apagado tras 3 avisos | quieta                                    | quieta                  |

En los modos quietos la luz se dibuja **dos veces**: al encender y al apagar. Scout ya distingue casi todas estas situaciones para el cristal; usa las mismas señales.

El estado nunca depende solo de la luz: siempre hay un texto corto para quien no la ve o usa lector de pantalla.

## Cómo saber qué tal rinde

Para ver «cómo va rindiendo», no basta con sentirlo fluido. Tres números por efecto:

``` csharp
sealed class EffectMeter
{
    long last; int frames, late; readonly double budget;      // 6.9 ms a 144 Hz
    public EffectMeter(double hz) => budget = 1000.0 / hz;
    public void Frame()                                        // en CompositionTarget.Rendering
    {
        long now = Stopwatch.GetTimestamp();
        if (last != 0) { frames++; if ((now - last) * 1000.0 / Stopwatch.Frequency > budget * 1.5) late++; }
        last = now;
    }
    public (int Frames, double LatePercent) Stop()
    { var r = (frames, frames == 0 ? 0 : late * 100.0 / frames); last = 0; frames = late = 0; return r; }
}
```

| Número                         | Cómo se saca                      | Pasa si                            |
|--------------------------------|-----------------------------------|------------------------------------|
| Cuadros tarde                  | `EffectMeter`, mientras dura      | menos de 5 %                       |
| Diferencia con y sin el efecto | misma búsqueda, 20 veces cada una | menos de 0.5 ms en el percentil 95 |
| Cuadros en reposo              | 10 s después de la última tecla   | 0                                  |
| Tiempo hasta ver la letra      | grabación de pantalla             | igual que sin el efecto            |
| Gasto con batería              | 10 min escribiendo, con y sin     | menos de 2 % de diferencia         |

**El freno automático:** si tres veces seguidas pasa de 10 % de cuadros tarde, Scout apaga el efecto en esa sesión y lo anota en Diagnóstico. No preguntes ni avises; es un adorno.

`CompositionTarget.Rendering` avisa cuando WPF prepara un cuadro, no cuando llega a la pantalla. Para estar seguro, compara una vez con una traza de Windows, como explica el [anexo técnico](16-tecnico.md).

## Orden para implementarlo

1.  El grano, junto con el degradado en HLSL.
2.  `EffectMeter` y su línea en Diagnóstico. Antes que cualquier efecto.
3.  Al escribir, detrás de un ajuste, y úsalo una semana.
4.  Al buscar, cuando pase de 250 ms.
5.  El anillo con halo, primero en el actualizador; después Almacenamiento y el instalador.
6.  Al responder: primero la entrega, después el recorrido con avance real.
7.  El texto que se enfoca.

## Cómo comprobarlo

- Escribe rápido 30 segundos: la luz no parpadea ni se queda encendida.
- Detente: a los 0.6 s no hay luz y a los 2 s no hay cuadros.
- Con una ventana blanca detrás, la luz se distingue y el texto sigue a 4.5:1.
- Activa «Efectos de animación: no» en Windows: nada se mueve y se sigue entendiendo qué pasa.
- Enséñaselo a alguien sin explicar nada. Si pregunta «¿por qué brilla?», sobra.
