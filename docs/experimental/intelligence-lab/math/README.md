# Mathematical Foundations — Phase 1
Status: research prototype, 2026-12-03. No production changes.
## Principle
Minimize measured computation, latency, memory and energy subject to relevance and correctness requirements. Prefer analytical solutions, provable bounds and simple estimators before learned controllers, fuzzy systems or evolutionary tuning. Takagi-Sugeno/ANFIS and genetic algorithms remain optional comparison baselines, not required dependencies.
## M01: certified top-k pruning
For group centroid c and r=max ||x-c||, upper bound U=q·c+||q||r by Cauchy-Schwarz. Visit groups in descending U; prune only if U is strictly below kth exact score. For quantized reconstruction y, error e=||x-y|| gives interval [q·y-||q||e,q·y+||q||e]. Let tau be kth largest lower bound; retain all candidates with upper bound >= tau and rerank exactly. These are exact in real arithmetic for the given stored vectors; production needs conservative floating point bounds, tie policy, zero/NaN handling, and index-version consistency. Guarantees do not imply semantic relevance.
Run: python docs/experimental/intelligence-lab/math/bounds_bench.py (NumPy required in isolated research environment, no runtime dependency).
Observed: Linux x86_64, NumPy 2.3.5, float64, one BLAS thread, seed 20261203, N=60181,d=256,k=10,128 groups,40 queries per distribution.
| Distribution | method | p50 ms | p95 ms | mean exact vectors | min recall@10 |
|---|---|---:|---:|---:|---:|
| clustered | flat | 4.413 | 9.159 | 60181 | 1 |
| clustered | cluster_bound | 0.220 | 0.344 | 470.1 | 1 |
| clustered | quant_bound | 4.682 | 24.674 | 52.6 | 1 |
| isotropic | flat | 4.227 | 4.497 | 60181 | 1 |
| isotropic | cluster_bound | 12.654 | 38.308 | 60181 | 1 |
| isotropic | quant_bound | 4.606 | 24.626 | 23.1 | 1 |
Caveats: synthetic known group labels, no clustering construction cost included, fixed order/timing variability, no Windows or real embeddings, no optimized INT8 kernel; quantized scan reconstructs FP64 and still scores all rows approximately. No production speedup claim. Repeat on real embeddings and native SIMD FP32 baseline, randomized test order, varying dimensions and cluster overlap, query distributions, insert/delete, cold/warm cache and memory footprint. Include index build time, quantization scales/errors and original vectors in storage.
## M02: selectivity-aware planner
Apply hard filters first if user explicitly requests them; bitmap intersection/popcount estimates remaining count m. Compare measured flat scan cost a+b*m*d against ANN/partition traversal cost including random memory access, filter selectivity and overhead. Learn coefficients by microbenchmark, not fuzzy rules. Fall back to exact scan where cheaper. Never equate a predicted recall with certified exactness.
## M03: progressive resolution
Test Matryoshka prefixes, orthogonal projections, PCA and quantization. Use residual norms to derive rigorous score intervals in the ORIGINAL space; prefix renormalization changes scoring and requires separate treatment. Distinguish reducing index work from reducing model inference. Store only useful levels; measure memory bandwidth and cache locality. Compare exact SIMD, group bounds, partial dot product, HNSW and quantized candidate generation.
## M04: calibrated stopping
State includes current top-k, margins, bounds, filter size, available deadline and resource load. Choose next operation by expected gain minus measured cost. Compare deterministic thresholds and simple calibrated regression; optional conformal risk control only with explicit assumptions and held-out calibration. Hard deadline returns labeled partial results; exact mode must not terminate without certificate.
## M05: lexical and fusion
Use inverted postings, prefix FST, block upper bounds (WAND/BMW) when supported by the selected engine, and monotonic fusion with safe threshold bounds where assumptions hold. Do not assume SQLite FTS5 implements BMW. Cache prefix states, incremental file metadata and query computations; reranking only when it adds value.
## M06: graph and predictive context
Bound traversal by hops/work; sparse adjacency, incremental updates, compare local Personalized PageRank/residual propagation against direct co-occurrence, with relevance and permissions. Graph links are soft evidence, not proof; never remove results solely on uncertain inferred context.
## M07: benchmark and deployment
Measure p50/p95/p99 per stage and end-to-end, memory, power, index size/build/update cost, relevance and error. Select minimal Pareto configuration for hardware. Implement native kernels only if measurements support them; do not ship Python research harness or unrelated projects in production.
## Research references
- DARTH: https://arxiv.org/abs/2505.19001
- Quake: https://www.usenix.org/conference/osdi25/presentation/mohoney
- ACORN: https://doi.org/10.1145/3654923
- Faiss index tradeoffs: https://github.com/facebookresearch/faiss/wiki/Guidelines-to-choose-an-index
- WAND/BMW: https://doi.org/10.1145/3077136.3080780
- Threshold Algorithm: https://research.ibm.com/publications/optimal-aggregation-algorithms-for-middleware
- Conformal prediction survey: https://doi.org/10.1145/3736575
