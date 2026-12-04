# Fundamentos matemáticos

Principio: antes de acelerar un cálculo, demostrar que no hace falta hacerlo. Primero soluciones analíticas, cotas demostrables y estimadores simples; después código nativo.

## M1. Top-k exacto con poda certificada

**Poda por grupos.** Para un grupo con centroide `c` y radio `r = max ‖x − c‖`, por Cauchy-Schwarz `q·x ≤ q·c + ‖q‖·r`. Los grupos se recorren en orden descendente de esa cota y se descartan solo si quedan estrictamente por debajo del k-ésimo puntaje exacto.

**Poda por cuantización.** Si `y` es la reconstrucción cuantizada y `e = ‖x − y‖`, el puntaje real está en `[q·y − ‖q‖e, q·y + ‖q‖e]`. Se conservan los candidatos cuya cota superior alcanza la k-ésima cota inferior y solo esos se puntúan en exacto.

En aritmética real ambas son exactas. En producción faltan cotas de punto flotante conservadoras, una política de empates, manejo de ceros y NaN, y consistencia con la versión del índice. Exactitud respecto al índice no significa relevancia.

### Benchmark sintético

```
python -I docs/experimental/intelligence-lab/math/bounds_bench.py
```

N = 60,181, d = 256, k = 10, 128 grupos, 40 consultas, semilla 20261203, NumPy 2.3.5, float64, un hilo, Linux x86_64.

| Datos | Método | p50 ms | p95 ms | Vectores puntuados en exacto | Recall@10 mín. |
|---|---|---:|---:|---:|---:|
| Agrupados | Escaneo completo | 4.41 | 9.16 | 60,181 | 1 |
| Agrupados | Poda por grupos | 0.22 | 0.34 | 470 | 1 |
| Agrupados | Poda cuantizada | 4.68 | 24.67 | 53 * | 1 |
| Isotrópicos | Escaneo completo | 4.23 | 4.50 | 60,181 | 1 |
| Isotrópicos | Poda por grupos | 12.65 | 38.31 | 60,181 | 1 |
| Isotrópicos | Poda cuantizada | 4.61 | 24.63 | 23 * | 1 |

\* Además de estos, recorre los 60,181 vectores en forma aproximada.

**Lectura:**
- La poda por grupos solo sirve si los embeddings forman grupos. Con datos dispersos visita todo y es más lenta que el escaneo completo, así que necesita volver al escaneo cuando la poda no descarta nada.
- La poda cuantizada aquí no ahorra tiempo porque reconstruye en FP64; necesita un kernel INT8 real.
- Los grupos son etiquetas conocidas de antemano y no se mide el costo de construirlos.

**Siguiente paso:** repetir con embeddings reales de Scout, en Windows, contra el kernel SIMD FP32 actual.

## M2. Planificador por selectividad

Aplicar primero los filtros explícitos; la intersección de bitmaps con popcount da el número `m` de candidatos que quedan. Elegir entre escaneo exacto (`a + b·m·d`) e índice aproximado con coeficientes medidos por microbenchmark. Si el escaneo exacto es más barato, se usa ese.

## M3. Resolución progresiva

Probar prefijos Matryoshka, PCA y cuantización. Las cotas se calculan con la norma del residuo en el espacio original; renormalizar un prefijo cambia el puntaje y se trata aparte.

Tamaño de solo los vectores para 60,181 fragmentos (la cifra de fragmentos viene de una medición anterior):

| Dimensiones | FP32 | FP16 | INT8 | 1 bit |
|---:|---:|---:|---:|---:|
| 768 | 176.3 MiB | 88.2 MiB | 44.1 MiB | 5.5 MiB |
| 256 | 58.8 MiB | 29.4 MiB | 14.7 MiB | 1.8 MiB |

Pasar de 32 a 1 bit reduce el tamaño 32×, no el tiempo. Candidatos: [RaBitQ](https://github.com/VectorDB-NTU/RaBitQ-Library) (cotas de error) y TurboQuant ([turbovec](https://github.com/ryancodrai/turbovec), Rust). La búsqueda comprimida necesita reordenar con los vectores originales.

## M4. Parada calibrada

Decidir el siguiente paso según la ganancia esperada menos el costo medido, a partir del top-k actual, márgenes, cotas, filtros, plazo y carga. Comparar umbrales fijos con una regresión calibrada simple. Si se acaba el plazo, devolver resultados parciales marcados como tales; el modo exacto no termina sin certificado.

## M5. Léxico y fusión

Listas invertidas, prefijos con FST y cotas por bloque (WAND/BMW) donde el motor las soporte; no asumir que FTS5 las implementa. Fusión monótona con umbrales seguros cuando se cumplan sus supuestos.

## M6. Índices vectoriales

Comparar SIMD exacto, poda certificada, [USearch](https://github.com/unum-cloud/usearch) HNSW, [sqlite-vec](https://github.com/asg017/sqlite-vec), [DiskANN](https://github.com/microsoft/DiskANN) y LEANN con 10k, 60k, 250k y 1M vectores. Con 60k no hay que suponer que HNSW gana. Medir también inserción, borrado, filtros y reinicio.

## M7. Código nativo

Amdahl: `aceleración = 1 / ((1 − p) + p/s)`. Si un kernel es el 10 % del tiempo total y se vuelve 10× más rápido, el total mejora solo 1.10×; si es el 80 %, 3.57×.

Roofline: `rendimiento ≤ min(pico de cómputo, ancho de banda × intensidad aritmética)`. Mover menos datos rinde más que ajustar instrucciones.

Orden de trabajo: perfilar → mejorar algoritmo y layout → autovectorización e intrinsics de Rust (`std::arch`) → revisar el ensamblador generado → ensamblador a mano solo en hotspots demostrados. Kernels candidatos: producto punto FP32/FMA, INT8 (VNNI), Hamming con popcount, intersección de bitmaps, top-k y diferencias de píxeles. Siempre con detección de CPU, respaldo escalar y pruebas contra una referencia de alta precisión.

## Referencias

[DARTH](https://arxiv.org/abs/2505.19001) · [Quake](https://www.usenix.org/conference/osdi25/presentation/mohoney) · [ACORN](https://doi.org/10.1145/3654923) · [Faiss: elegir índice](https://github.com/facebookresearch/faiss/wiki/Guidelines-to-choose-an-index) · [WAND/BMW](https://doi.org/10.1145/3077136.3080780) · [Threshold Algorithm](https://research.ibm.com/publications/optimal-aggregation-algorithms-for-middleware) · [Predicción conforme](https://doi.org/10.1145/3736575)
