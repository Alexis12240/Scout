//! `#![no_std]` SIMD batch dot-product scoring kernel for SemanticStore blocks.
//! Computes dot products over contiguous `[count * dim]` f32 vectors against `query[dim]`,
//! optionally skipping rows masked out by `doc_allowed[documents[i]] == 0`.
//! Zero allocations, zero CRT dependencies, runtime CPUID + OSXSAVE/XGETBV dispatch.

use core::sync::atomic::{AtomicU8, Ordering};

// MSVC ABI requires `_fltused` when a `/NODEFAULTLIB` binary uses floating-point instructions.
#[cfg(all(not(test), target_env = "msvc"))]
#[used]
#[unsafe(no_mangle)]
pub static _fltused: i32 = 0;

#[cfg(not(target_arch = "x86_64"))]
const LEVEL_SCALAR: u8 = 0;
const LEVEL_SSE2: u8 = 1;
const LEVEL_AVX2: u8 = 2;
const LEVEL_AVX2_FMA: u8 = 3;

// Stored as `level + 1` so 0 stays in zero-initialized `.bss` (unprobed).
static CACHED_SIMD_LEVEL: AtomicU8 = AtomicU8::new(0);

#[cfg(target_arch = "x86_64")]
#[target_feature(enable = "xsave")]
unsafe fn read_xcr0() -> u64 {
    unsafe { core::arch::x86_64::_xgetbv(0) }
}

#[cfg(target_arch = "x86_64")]
fn detect_simd_level() -> u8 {
    use core::arch::x86_64::{__cpuid, __cpuid_count};
    let leaf0 = __cpuid(0);
    if leaf0.eax < 7 {
        return LEVEL_SSE2;
    }
    let leaf1 = __cpuid(1);
    let has_osxsave = (leaf1.ecx & (1 << 27)) != 0;
    let has_avx = (leaf1.ecx & (1 << 28)) != 0;
    if !has_osxsave || !has_avx {
        return LEVEL_SSE2;
    }
    // SAFETY: OSXSAVE confirms XGETBV is enabled by the OS.
    let xcr0 = unsafe { read_xcr0() };
    // Require OS state saving for both XMM (bit 1) and YMM (bit 2) registers.
    if (xcr0 & 0x6) != 0x6 {
        return LEVEL_SSE2;
    }
    let leaf7 = __cpuid_count(7, 0);
    let has_avx2 = (leaf7.ebx & (1 << 5)) != 0;
    if !has_avx2 {
        return LEVEL_SSE2;
    }
    let has_fma = (leaf1.ecx & (1 << 12)) != 0;
    if has_fma {
        LEVEL_AVX2_FMA
    } else {
        LEVEL_AVX2
    }
}

#[cfg(not(target_arch = "x86_64"))]
fn detect_simd_level() -> u8 {
    LEVEL_SCALAR
}

#[inline]
fn simd_level() -> u8 {
    let cached = CACHED_SIMD_LEVEL.load(Ordering::Relaxed);
    if cached != 0 {
        return cached - 1;
    }
    let detected = detect_simd_level();
    CACHED_SIMD_LEVEL.store(detected + 1, Ordering::Relaxed);
    detected
}

/// Returns the detected SIMD tier: 0 = scalar, 1 = SSE2, 2 = AVX2, 3 = AVX2+FMA.
#[unsafe(no_mangle)]
pub extern "C" fn scout_scoring_simd_level() -> u32 {
    u32::from(simd_level())
}

#[inline(always)]
unsafe fn is_row_allowed(documents: *const i32, doc_allowed: *const u8, doc_count: usize, row: usize) -> bool {
    let doc = unsafe { *documents.add(row) };
    if doc < 0 {
        return false;
    }
    let doc_idx = doc as usize;
    if doc_idx >= doc_count {
        return false;
    }
    unsafe { *doc_allowed.add(doc_idx) != 0 }
}

// ---------- Portable scalar kernel ----------

#[cfg(any(test, not(target_arch = "x86_64")))]
#[inline(always)]
unsafe fn dot_scalar(a: *const f32, b: *const f32, dim: usize) -> f32 {
    let mut sum0 = 0.0f32;
    let mut sum1 = 0.0f32;
    let mut sum2 = 0.0f32;
    let mut sum3 = 0.0f32;
    let mut i = 0usize;
    while i + 4 <= dim {
        unsafe {
            sum0 += *a.add(i) * *b.add(i);
            sum1 += *a.add(i + 1) * *b.add(i + 1);
            sum2 += *a.add(i + 2) * *b.add(i + 2);
            sum3 += *a.add(i + 3) * *b.add(i + 3);
        }
        i += 4;
    }
    let mut total = (sum0 + sum1) + (sum2 + sum3);
    while i < dim {
        unsafe {
            total += *a.add(i) * *b.add(i);
        }
        i += 1;
    }
    total
}

#[cfg(any(test, not(target_arch = "x86_64")))]
unsafe fn score_block_scalar(
    vectors: *const f32,
    query: *const f32,
    count: usize,
    dim: usize,
    documents: *const i32,
    doc_allowed: *const u8,
    doc_count: usize,
    out_scores: *mut f32,
) {
    if documents.is_null() {
        for row in 0..count {
            let v = unsafe { vectors.add(row * dim) };
            let score = unsafe { dot_scalar(query, v, dim) };
            unsafe { *out_scores.add(row) = score };
        }
    } else {
        for row in 0..count {
            if !unsafe { is_row_allowed(documents, doc_allowed, doc_count, row) } {
                unsafe { *out_scores.add(row) = f32::NEG_INFINITY };
                continue;
            }
            let v = unsafe { vectors.add(row * dim) };
            let score = unsafe { dot_scalar(query, v, dim) };
            unsafe { *out_scores.add(row) = score };
        }
    }
}

// ---------- x86_64 SSE2 baseline kernel ----------

#[cfg(target_arch = "x86_64")]
#[inline(always)]
unsafe fn hsum_sse2(v: core::arch::x86_64::__m128) -> f32 {
    use core::arch::x86_64::*;
    unsafe {
        let hi64 = _mm_shuffle_ps(v, v, 0b_01_00_11_10);
        let sum64 = _mm_add_ps(v, hi64);
        let hi32 = _mm_shuffle_ps(sum64, sum64, 0b_00_00_00_01);
        let sum32 = _mm_add_ss(sum64, hi32);
        _mm_cvtss_f32(sum32)
    }
}

#[cfg(target_arch = "x86_64")]
#[inline(always)]
unsafe fn dot_sse2(query: *const f32, vec: *const f32, dim: usize) -> f32 {
    use core::arch::x86_64::*;
    unsafe {
        let mut i = 0usize;
        let mut acc0 = _mm_setzero_ps();
        let mut acc1 = _mm_setzero_ps();
        let mut acc2 = _mm_setzero_ps();
        let mut acc3 = _mm_setzero_ps();

        while i + 16 <= dim {
            acc0 = _mm_add_ps(acc0, _mm_mul_ps(_mm_loadu_ps(query.add(i)), _mm_loadu_ps(vec.add(i))));
            acc1 = _mm_add_ps(acc1, _mm_mul_ps(_mm_loadu_ps(query.add(i + 4)), _mm_loadu_ps(vec.add(i + 4))));
            acc2 = _mm_add_ps(acc2, _mm_mul_ps(_mm_loadu_ps(query.add(i + 8)), _mm_loadu_ps(vec.add(i + 8))));
            acc3 = _mm_add_ps(acc3, _mm_mul_ps(_mm_loadu_ps(query.add(i + 12)), _mm_loadu_ps(vec.add(i + 12))));
            i += 16;
        }
        acc0 = _mm_add_ps(_mm_add_ps(acc0, acc1), _mm_add_ps(acc2, acc3));

        while i + 4 <= dim {
            acc0 = _mm_add_ps(acc0, _mm_mul_ps(_mm_loadu_ps(query.add(i)), _mm_loadu_ps(vec.add(i))));
            i += 4;
        }

        let mut total = hsum_sse2(acc0);
        while i < dim {
            total += *query.add(i) * *vec.add(i);
            i += 1;
        }
        total
    }
}

#[cfg(target_arch = "x86_64")]
#[inline(always)]
unsafe fn dot2_sse2(query: *const f32, v0: *const f32, v1: *const f32, dim: usize) -> (f32, f32) {
    use core::arch::x86_64::*;
    unsafe {
        let mut i = 0usize;
        let mut a0 = _mm_setzero_ps();
        let mut a1 = _mm_setzero_ps();
        let mut a2 = _mm_setzero_ps();
        let mut a3 = _mm_setzero_ps();
        let mut b0 = _mm_setzero_ps();
        let mut b1 = _mm_setzero_ps();
        let mut b2 = _mm_setzero_ps();
        let mut b3 = _mm_setzero_ps();

        while i + 16 <= dim {
            let q0 = _mm_loadu_ps(query.add(i));
            a0 = _mm_add_ps(a0, _mm_mul_ps(q0, _mm_loadu_ps(v0.add(i))));
            b0 = _mm_add_ps(b0, _mm_mul_ps(q0, _mm_loadu_ps(v1.add(i))));

            let q1 = _mm_loadu_ps(query.add(i + 4));
            a1 = _mm_add_ps(a1, _mm_mul_ps(q1, _mm_loadu_ps(v0.add(i + 4))));
            b1 = _mm_add_ps(b1, _mm_mul_ps(q1, _mm_loadu_ps(v1.add(i + 4))));

            let q2 = _mm_loadu_ps(query.add(i + 8));
            a2 = _mm_add_ps(a2, _mm_mul_ps(q2, _mm_loadu_ps(v0.add(i + 8))));
            b2 = _mm_add_ps(b2, _mm_mul_ps(q2, _mm_loadu_ps(v1.add(i + 8))));

            let q3 = _mm_loadu_ps(query.add(i + 12));
            a3 = _mm_add_ps(a3, _mm_mul_ps(q3, _mm_loadu_ps(v0.add(i + 12))));
            b3 = _mm_add_ps(b3, _mm_mul_ps(q3, _mm_loadu_ps(v1.add(i + 12))));

            i += 16;
        }
        a0 = _mm_add_ps(_mm_add_ps(a0, a1), _mm_add_ps(a2, a3));
        b0 = _mm_add_ps(_mm_add_ps(b0, b1), _mm_add_ps(b2, b3));

        while i + 4 <= dim {
            let q = _mm_loadu_ps(query.add(i));
            a0 = _mm_add_ps(a0, _mm_mul_ps(q, _mm_loadu_ps(v0.add(i))));
            b0 = _mm_add_ps(b0, _mm_mul_ps(q, _mm_loadu_ps(v1.add(i))));
            i += 4;
        }

        let mut ta = hsum_sse2(a0);
        let mut tb = hsum_sse2(b0);
        while i < dim {
            let q = *query.add(i);
            ta += q * *v0.add(i);
            tb += q * *v1.add(i);
            i += 1;
        }
        (ta, tb)
    }
}

#[cfg(target_arch = "x86_64")]
unsafe fn score_block_sse2(
    vectors: *const f32,
    query: *const f32,
    count: usize,
    dim: usize,
    documents: *const i32,
    doc_allowed: *const u8,
    doc_count: usize,
    out_scores: *mut f32,
) {
    let mut row = 0usize;
    if documents.is_null() {
        while row + 2 <= count {
            let v0 = unsafe { vectors.add(row * dim) };
            let v1 = unsafe { vectors.add((row + 1) * dim) };
            let (s0, s1) = unsafe { dot2_sse2(query, v0, v1, dim) };
            unsafe {
                *out_scores.add(row) = s0;
                *out_scores.add(row + 1) = s1;
            }
            row += 2;
        }
        if row < count {
            let v = unsafe { vectors.add(row * dim) };
            unsafe { *out_scores.add(row) = dot_sse2(query, v, dim) };
        }
    } else {
        while row < count {
            let ok0 = unsafe { is_row_allowed(documents, doc_allowed, doc_count, row) };
            if !ok0 {
                unsafe { *out_scores.add(row) = f32::NEG_INFINITY };
                row += 1;
                continue;
            }
            if row + 1 < count && unsafe { is_row_allowed(documents, doc_allowed, doc_count, row + 1) } {
                let v0 = unsafe { vectors.add(row * dim) };
                let v1 = unsafe { vectors.add((row + 1) * dim) };
                let (s0, s1) = unsafe { dot2_sse2(query, v0, v1, dim) };
                unsafe {
                    *out_scores.add(row) = s0;
                    *out_scores.add(row + 1) = s1;
                }
                row += 2;
            } else {
                let v = unsafe { vectors.add(row * dim) };
                unsafe { *out_scores.add(row) = dot_sse2(query, v, dim) };
                row += 1;
            }
        }
    }
}

// ---------- x86_64 AVX2 (no FMA) kernel ----------

#[cfg(target_arch = "x86_64")]
#[target_feature(enable = "avx2")]
unsafe fn hsum_avx(v: core::arch::x86_64::__m256) -> core::arch::x86_64::__m128 {
    use core::arch::x86_64::*;
    let lo = _mm256_castps256_ps128(v);
    let hi = _mm256_extractf128_ps(v, 1);
    _mm_add_ps(lo, hi)
}

#[cfg(target_arch = "x86_64")]
#[target_feature(enable = "avx2")]
unsafe fn hsum128_sse3(v: core::arch::x86_64::__m128) -> f32 {
    use core::arch::x86_64::*;
    let shuf = _mm_movehdup_ps(v);
    let sums = _mm_add_ps(v, shuf);
    let shuf2 = _mm_movehl_ps(sums, sums);
    let sums2 = _mm_add_ss(sums, shuf2);
    _mm_cvtss_f32(sums2)
}

#[cfg(target_arch = "x86_64")]
#[target_feature(enable = "avx2")]
unsafe fn dot_avx2(query: *const f32, vec: *const f32, dim: usize) -> f32 {
    use core::arch::x86_64::*;
    unsafe {
        let mut i = 0usize;
        let mut acc0 = _mm256_setzero_ps();
        let mut acc1 = _mm256_setzero_ps();
        let mut acc2 = _mm256_setzero_ps();
        let mut acc3 = _mm256_setzero_ps();

        while i + 32 <= dim {
            acc0 = _mm256_add_ps(acc0, _mm256_mul_ps(_mm256_loadu_ps(query.add(i)), _mm256_loadu_ps(vec.add(i))));
            acc1 = _mm256_add_ps(acc1, _mm256_mul_ps(_mm256_loadu_ps(query.add(i + 8)), _mm256_loadu_ps(vec.add(i + 8))));
            acc2 = _mm256_add_ps(acc2, _mm256_mul_ps(_mm256_loadu_ps(query.add(i + 16)), _mm256_loadu_ps(vec.add(i + 16))));
            acc3 = _mm256_add_ps(acc3, _mm256_mul_ps(_mm256_loadu_ps(query.add(i + 24)), _mm256_loadu_ps(vec.add(i + 24))));
            i += 32;
        }
        acc0 = _mm256_add_ps(_mm256_add_ps(acc0, acc1), _mm256_add_ps(acc2, acc3));

        while i + 8 <= dim {
            acc0 = _mm256_add_ps(acc0, _mm256_mul_ps(_mm256_loadu_ps(query.add(i)), _mm256_loadu_ps(vec.add(i))));
            i += 8;
        }

        let mut sum128 = hsum_avx(acc0);
        if i + 4 <= dim {
            sum128 = _mm_add_ps(sum128, _mm_mul_ps(_mm_loadu_ps(query.add(i)), _mm_loadu_ps(vec.add(i))));
            i += 4;
        }
        let mut total = hsum128_sse3(sum128);
        while i < dim {
            total += *query.add(i) * *vec.add(i);
            i += 1;
        }
        total
    }
}

#[cfg(target_arch = "x86_64")]
#[target_feature(enable = "avx2")]
unsafe fn dot2_avx2(query: *const f32, v0: *const f32, v1: *const f32, dim: usize) -> (f32, f32) {
    use core::arch::x86_64::*;
    unsafe {
        let mut i = 0usize;
        let mut a0 = _mm256_setzero_ps();
        let mut a1 = _mm256_setzero_ps();
        let mut a2 = _mm256_setzero_ps();
        let mut a3 = _mm256_setzero_ps();
        let mut b0 = _mm256_setzero_ps();
        let mut b1 = _mm256_setzero_ps();
        let mut b2 = _mm256_setzero_ps();
        let mut b3 = _mm256_setzero_ps();

        while i + 32 <= dim {
            let q0 = _mm256_loadu_ps(query.add(i));
            a0 = _mm256_add_ps(a0, _mm256_mul_ps(q0, _mm256_loadu_ps(v0.add(i))));
            b0 = _mm256_add_ps(b0, _mm256_mul_ps(q0, _mm256_loadu_ps(v1.add(i))));

            let q1 = _mm256_loadu_ps(query.add(i + 8));
            a1 = _mm256_add_ps(a1, _mm256_mul_ps(q1, _mm256_loadu_ps(v0.add(i + 8))));
            b1 = _mm256_add_ps(b1, _mm256_mul_ps(q1, _mm256_loadu_ps(v1.add(i + 8))));

            let q2 = _mm256_loadu_ps(query.add(i + 16));
            a2 = _mm256_add_ps(a2, _mm256_mul_ps(q2, _mm256_loadu_ps(v0.add(i + 16))));
            b2 = _mm256_add_ps(b2, _mm256_mul_ps(q2, _mm256_loadu_ps(v1.add(i + 16))));

            let q3 = _mm256_loadu_ps(query.add(i + 24));
            a3 = _mm256_add_ps(a3, _mm256_mul_ps(q3, _mm256_loadu_ps(v0.add(i + 24))));
            b3 = _mm256_add_ps(b3, _mm256_mul_ps(q3, _mm256_loadu_ps(v1.add(i + 24))));

            i += 32;
        }
        a0 = _mm256_add_ps(_mm256_add_ps(a0, a1), _mm256_add_ps(a2, a3));
        b0 = _mm256_add_ps(_mm256_add_ps(b0, b1), _mm256_add_ps(b2, b3));

        while i + 8 <= dim {
            let q = _mm256_loadu_ps(query.add(i));
            a0 = _mm256_add_ps(a0, _mm256_mul_ps(q, _mm256_loadu_ps(v0.add(i))));
            b0 = _mm256_add_ps(b0, _mm256_mul_ps(q, _mm256_loadu_ps(v1.add(i))));
            i += 8;
        }

        let mut sa = hsum_avx(a0);
        let mut sb = hsum_avx(b0);
        if i + 4 <= dim {
            let q = _mm_loadu_ps(query.add(i));
            sa = _mm_add_ps(sa, _mm_mul_ps(q, _mm_loadu_ps(v0.add(i))));
            sb = _mm_add_ps(sb, _mm_mul_ps(q, _mm_loadu_ps(v1.add(i))));
            i += 4;
        }
        let mut ta = hsum128_sse3(sa);
        let mut tb = hsum128_sse3(sb);
        while i < dim {
            let q = *query.add(i);
            ta += q * *v0.add(i);
            tb += q * *v1.add(i);
            i += 1;
        }
        (ta, tb)
    }
}

#[cfg(target_arch = "x86_64")]
#[target_feature(enable = "avx2")]
unsafe fn score_block_avx2(
    vectors: *const f32,
    query: *const f32,
    count: usize,
    dim: usize,
    documents: *const i32,
    doc_allowed: *const u8,
    doc_count: usize,
    out_scores: *mut f32,
) {
    let mut row = 0usize;
    if documents.is_null() {
        while row + 2 <= count {
            let v0 = unsafe { vectors.add(row * dim) };
            let v1 = unsafe { vectors.add((row + 1) * dim) };
            let (s0, s1) = unsafe { dot2_avx2(query, v0, v1, dim) };
            unsafe {
                *out_scores.add(row) = s0;
                *out_scores.add(row + 1) = s1;
            }
            row += 2;
        }
        if row < count {
            let v = unsafe { vectors.add(row * dim) };
            unsafe { *out_scores.add(row) = dot_avx2(query, v, dim) };
        }
    } else {
        while row < count {
            if !unsafe { is_row_allowed(documents, doc_allowed, doc_count, row) } {
                unsafe { *out_scores.add(row) = f32::NEG_INFINITY };
                row += 1;
                continue;
            }
            if row + 1 < count && unsafe { is_row_allowed(documents, doc_allowed, doc_count, row + 1) } {
                let v0 = unsafe { vectors.add(row * dim) };
                let v1 = unsafe { vectors.add((row + 1) * dim) };
                let (s0, s1) = unsafe { dot2_avx2(query, v0, v1, dim) };
                unsafe {
                    *out_scores.add(row) = s0;
                    *out_scores.add(row + 1) = s1;
                }
                row += 2;
            } else {
                let v = unsafe { vectors.add(row * dim) };
                unsafe { *out_scores.add(row) = dot_avx2(query, v, dim) };
                row += 1;
            }
        }
    }
}

// ---------- x86_64 AVX2 + FMA kernel ----------

#[cfg(target_arch = "x86_64")]
#[target_feature(enable = "avx2,fma")]
unsafe fn dot_avx2_fma(query: *const f32, vec: *const f32, dim: usize) -> f32 {
    use core::arch::x86_64::*;
    unsafe {
        let mut i = 0usize;
        let mut acc0 = _mm256_setzero_ps();
        let mut acc1 = _mm256_setzero_ps();
        let mut acc2 = _mm256_setzero_ps();
        let mut acc3 = _mm256_setzero_ps();

        while i + 32 <= dim {
            acc0 = _mm256_fmadd_ps(_mm256_loadu_ps(query.add(i)), _mm256_loadu_ps(vec.add(i)), acc0);
            acc1 = _mm256_fmadd_ps(_mm256_loadu_ps(query.add(i + 8)), _mm256_loadu_ps(vec.add(i + 8)), acc1);
            acc2 = _mm256_fmadd_ps(_mm256_loadu_ps(query.add(i + 16)), _mm256_loadu_ps(vec.add(i + 16)), acc2);
            acc3 = _mm256_fmadd_ps(_mm256_loadu_ps(query.add(i + 24)), _mm256_loadu_ps(vec.add(i + 24)), acc3);
            i += 32;
        }
        acc0 = _mm256_add_ps(_mm256_add_ps(acc0, acc1), _mm256_add_ps(acc2, acc3));

        while i + 8 <= dim {
            acc0 = _mm256_fmadd_ps(_mm256_loadu_ps(query.add(i)), _mm256_loadu_ps(vec.add(i)), acc0);
            i += 8;
        }

        let mut sum128 = hsum_avx(acc0);
        if i + 4 <= dim {
            sum128 = _mm_fmadd_ps(_mm_loadu_ps(query.add(i)), _mm_loadu_ps(vec.add(i)), sum128);
            i += 4;
        }
        let mut total = hsum128_sse3(sum128);
        while i < dim {
            total += *query.add(i) * *vec.add(i);
            i += 1;
        }
        total
    }
}

#[cfg(target_arch = "x86_64")]
#[target_feature(enable = "avx2,fma")]
unsafe fn dot2_avx2_fma(query: *const f32, v0: *const f32, v1: *const f32, dim: usize) -> (f32, f32) {
    use core::arch::x86_64::*;
    unsafe {
        let mut i = 0usize;
        let mut a0 = _mm256_setzero_ps();
        let mut a1 = _mm256_setzero_ps();
        let mut a2 = _mm256_setzero_ps();
        let mut a3 = _mm256_setzero_ps();
        let mut b0 = _mm256_setzero_ps();
        let mut b1 = _mm256_setzero_ps();
        let mut b2 = _mm256_setzero_ps();
        let mut b3 = _mm256_setzero_ps();

        // Two rows in lockstep halve query L1 loads and keep 8 independent FMA chains
        // in flight (11 live YMM registers total, zero spills), while preserving the exact
        // bit-for-bit accumulation order of `dot_avx2_fma` for each row.
        while i + 32 <= dim {
            let q0 = _mm256_loadu_ps(query.add(i));
            a0 = _mm256_fmadd_ps(q0, _mm256_loadu_ps(v0.add(i)), a0);
            b0 = _mm256_fmadd_ps(q0, _mm256_loadu_ps(v1.add(i)), b0);

            let q1 = _mm256_loadu_ps(query.add(i + 8));
            a1 = _mm256_fmadd_ps(q1, _mm256_loadu_ps(v0.add(i + 8)), a1);
            b1 = _mm256_fmadd_ps(q1, _mm256_loadu_ps(v1.add(i + 8)), b1);

            let q2 = _mm256_loadu_ps(query.add(i + 16));
            a2 = _mm256_fmadd_ps(q2, _mm256_loadu_ps(v0.add(i + 16)), a2);
            b2 = _mm256_fmadd_ps(q2, _mm256_loadu_ps(v1.add(i + 16)), b2);

            let q3 = _mm256_loadu_ps(query.add(i + 24));
            a3 = _mm256_fmadd_ps(q3, _mm256_loadu_ps(v0.add(i + 24)), a3);
            b3 = _mm256_fmadd_ps(q3, _mm256_loadu_ps(v1.add(i + 24)), b3);

            i += 32;
        }
        a0 = _mm256_add_ps(_mm256_add_ps(a0, a1), _mm256_add_ps(a2, a3));
        b0 = _mm256_add_ps(_mm256_add_ps(b0, b1), _mm256_add_ps(b2, b3));

        while i + 8 <= dim {
            let q = _mm256_loadu_ps(query.add(i));
            a0 = _mm256_fmadd_ps(q, _mm256_loadu_ps(v0.add(i)), a0);
            b0 = _mm256_fmadd_ps(q, _mm256_loadu_ps(v1.add(i)), b0);
            i += 8;
        }

        let mut sa = hsum_avx(a0);
        let mut sb = hsum_avx(b0);
        if i + 4 <= dim {
            let q = _mm_loadu_ps(query.add(i));
            sa = _mm_fmadd_ps(q, _mm_loadu_ps(v0.add(i)), sa);
            sb = _mm_fmadd_ps(q, _mm_loadu_ps(v1.add(i)), sb);
            i += 4;
        }
        let mut ta = hsum128_sse3(sa);
        let mut tb = hsum128_sse3(sb);
        while i < dim {
            let q = *query.add(i);
            ta += q * *v0.add(i);
            tb += q * *v1.add(i);
            i += 1;
        }
        (ta, tb)
    }
}

#[cfg(target_arch = "x86_64")]
#[target_feature(enable = "avx2,fma")]
unsafe fn score_block_avx2_fma(
    vectors: *const f32,
    query: *const f32,
    count: usize,
    dim: usize,
    documents: *const i32,
    doc_allowed: *const u8,
    doc_count: usize,
    out_scores: *mut f32,
) {
    let mut row = 0usize;
    if documents.is_null() {
        while row + 2 <= count {
            let v0 = unsafe { vectors.add(row * dim) };
            let v1 = unsafe { vectors.add((row + 1) * dim) };
            let (s0, s1) = unsafe { dot2_avx2_fma(query, v0, v1, dim) };
            unsafe {
                *out_scores.add(row) = s0;
                *out_scores.add(row + 1) = s1;
            }
            row += 2;
        }
        if row < count {
            let v = unsafe { vectors.add(row * dim) };
            unsafe { *out_scores.add(row) = dot_avx2_fma(query, v, dim) };
        }
    } else {
        while row < count {
            if !unsafe { is_row_allowed(documents, doc_allowed, doc_count, row) } {
                unsafe { *out_scores.add(row) = f32::NEG_INFINITY };
                row += 1;
                continue;
            }
            if row + 1 < count && unsafe { is_row_allowed(documents, doc_allowed, doc_count, row + 1) } {
                let v0 = unsafe { vectors.add(row * dim) };
                let v1 = unsafe { vectors.add((row + 1) * dim) };
                let (s0, s1) = unsafe { dot2_avx2_fma(query, v0, v1, dim) };
                unsafe {
                    *out_scores.add(row) = s0;
                    *out_scores.add(row + 1) = s1;
                }
                row += 2;
            } else {
                let v = unsafe { vectors.add(row * dim) };
                unsafe { *out_scores.add(row) = dot_avx2_fma(query, v, dim) };
                row += 1;
            }
        }
    }
}

/// Computes dot products for `count` contiguous `f32` vectors of length `dim` against
/// `query[dim]`, writing each score into `out_scores[count]`.
///
/// If both `documents` and `doc_allowed` are non-null, any row whose `doc = documents[i]`
/// is negative, `>= doc_count`, or has `doc_allowed[doc] == 0` is skipped and receives
/// `f32::NEG_INFINITY`. If both are null, every row is scored.
///
/// Returns `0` on success, `1` on invalid arguments.
///
/// # Safety
/// - When `count > 0`, `out_scores` must be writable and aligned for `count` `f32` values.
/// - When `count > 0 && dim > 0`, `vectors` must be readable and aligned for `count * dim`
///   `f32` values, and `query` must be readable and aligned for `dim` `f32` values.
/// - When `documents` and `doc_allowed` are non-null, `documents` must be readable and
///   aligned for `count` `i32` values and `doc_allowed` must be readable for `doc_count` bytes.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn scout_score_block_f32(
    vectors: *const f32,
    query: *const f32,
    count: u32,
    dim: u32,
    documents: *const i32,
    doc_allowed: *const u8,
    doc_count: u32,
    out_scores: *mut f32,
) -> i32 {
    if documents.is_null() != doc_allowed.is_null() {
        return 1;
    }
    let count_usize = count as usize;
    if count_usize == 0 {
        return 0;
    }
    if out_scores.is_null() || !out_scores.is_aligned() {
        return 1;
    }
    if !documents.is_null() && !documents.is_aligned() {
        return 1;
    }
    if count_usize
        .checked_mul(size_of::<f32>())
        .is_none_or(|bytes| bytes > isize::MAX as usize)
    {
        return 1;
    }

    let dim_usize = dim as usize;
    let doc_count_usize = doc_count as usize;
    if dim_usize == 0 {
        for row in 0..count_usize {
            let score = if documents.is_null()
                || unsafe { is_row_allowed(documents, doc_allowed, doc_count_usize, row) }
            {
                0.0f32
            } else {
                f32::NEG_INFINITY
            };
            // write_volatile prevents LLVM loop-idiom recognition from emitting a CRT `memset` call.
            unsafe { out_scores.add(row).write_volatile(score) };
        }
        return 0;
    }

    if vectors.is_null() || query.is_null() || !vectors.is_aligned() || !query.is_aligned() {
        return 1;
    }
    if count_usize
        .checked_mul(dim_usize)
        .and_then(|elems| elems.checked_mul(size_of::<f32>()))
        .is_none_or(|bytes| bytes > isize::MAX as usize)
    {
        return 1;
    }

    #[cfg(target_arch = "x86_64")]
    match simd_level() {
        LEVEL_AVX2_FMA => unsafe {
            score_block_avx2_fma(
                vectors,
                query,
                count_usize,
                dim_usize,
                documents,
                doc_allowed,
                doc_count_usize,
                out_scores,
            );
        },
        LEVEL_AVX2 => unsafe {
            score_block_avx2(
                vectors,
                query,
                count_usize,
                dim_usize,
                documents,
                doc_allowed,
                doc_count_usize,
                out_scores,
            );
        },
        _ => unsafe {
            score_block_sse2(
                vectors,
                query,
                count_usize,
                dim_usize,
                documents,
                doc_allowed,
                doc_count_usize,
                out_scores,
            );
        },
    }

    #[cfg(not(target_arch = "x86_64"))]
    unsafe {
        score_block_scalar(
            vectors,
            query,
            count_usize,
            dim_usize,
            documents,
            doc_allowed,
            doc_count_usize,
            out_scores,
        );
    }

    0
}

#[cfg(test)]
mod tests {
    use super::*;

    fn next_f32(state: &mut u64) -> f32 {
        *state = state.wrapping_mul(6364136223846793005).wrapping_add(1442695040888963407);
        let bits = ((*state >> 40) as u32) as f32 / ((1u32 << 24) as f32);
        bits * 2.0 - 1.0
    }

    fn make_unit(dim: usize, state: &mut u64) -> std::vec::Vec<f32> {
        let mut v: std::vec::Vec<f32> = (0..dim).map(|_| next_f32(state)).collect();
        let norm: f64 = v.iter().map(|&x| (x as f64) * (x as f64)).sum::<f64>().sqrt();
        for x in &mut v {
            *x = (*x as f64 / norm) as f32;
        }
        v
    }

    fn dot_f64_oracle(a: &[f32], b: &[f32]) -> f32 {
        let mut s = 0.0f64;
        for (&x, &y) in a.iter().zip(b.iter()) {
            s += (x as f64) * (y as f64);
        }
        s as f32
    }

    #[test]
    fn invalid_arguments_are_rejected() {
        let q = [1.0f32; 4];
        let v = [1.0f32; 4];
        let docs = [0i32; 1];
        let allowed = [1u8; 1];
        let mut out = [42.0f32; 1];

        // Half-null mask pointers
        assert_eq!(unsafe { scout_score_block_f32(v.as_ptr(), q.as_ptr(), 1, 4, docs.as_ptr(), core::ptr::null(), 1, out.as_mut_ptr()) }, 1);
        assert_eq!(unsafe { scout_score_block_f32(v.as_ptr(), q.as_ptr(), 1, 4, core::ptr::null(), allowed.as_ptr(), 1, out.as_mut_ptr()) }, 1);
        // Null vectors / query / output
        assert_eq!(unsafe { scout_score_block_f32(core::ptr::null(), q.as_ptr(), 1, 4, core::ptr::null(), core::ptr::null(), 0, out.as_mut_ptr()) }, 1);
        assert_eq!(unsafe { scout_score_block_f32(v.as_ptr(), core::ptr::null(), 1, 4, core::ptr::null(), core::ptr::null(), 0, out.as_mut_ptr()) }, 1);
        assert_eq!(unsafe { scout_score_block_f32(v.as_ptr(), q.as_ptr(), 1, 4, core::ptr::null(), core::ptr::null(), 0, core::ptr::null_mut()) }, 1);
        assert_eq!(out[0], 42.0f32);

        // Unaligned pointer
        #[repr(C, align(8))]
        struct Buf([u8; 32]);
        let buf = Buf([0u8; 32]);
        let unaligned = unsafe { buf.0.as_ptr().add(1).cast::<f32>() };
        assert_eq!(unsafe { scout_score_block_f32(unaligned, q.as_ptr(), 1, 4, core::ptr::null(), core::ptr::null(), 0, out.as_mut_ptr()) }, 1);

        // Zero count succeeds cleanly
        assert_eq!(unsafe { scout_score_block_f32(core::ptr::null(), core::ptr::null(), 0, 256, core::ptr::null(), core::ptr::null(), 0, core::ptr::null_mut()) }, 0);
        // Zero dim yields 0.0 for allowed and -inf for masked
        let docs2 = [0i32, 1, -1, 5];
        let allowed2 = [1u8, 0];
        let mut out2 = [99.0f32; 4];
        assert_eq!(unsafe { scout_score_block_f32(core::ptr::null(), core::ptr::null(), 4, 0, docs2.as_ptr(), allowed2.as_ptr(), 2, out2.as_mut_ptr()) }, 0);
        assert_eq!(out2, [0.0, f32::NEG_INFINITY, f32::NEG_INFINITY, f32::NEG_INFINITY]);
    }

    #[test]
    fn block_scoring_matches_f64_oracle_across_dimensions_and_masks() {
        let mut rng = 0x5C00_7E57_1234_5678u64;
        for &dim in &[1usize, 3, 4, 7, 8, 15, 16, 31, 32, 33, 63, 64, 255, 256, 257, 768] {
            let count = 37usize;
            let q = make_unit(dim, &mut rng);
            let mut vectors = std::vec::Vec::with_capacity(count * dim);
            for _ in 0..count {
                vectors.extend_from_slice(&make_unit(dim, &mut rng));
            }
            let doc_count = 12usize;
            let allowed: std::vec::Vec<u8> = (0..doc_count).map(|d| if d % 3 == 0 { 0 } else { 1 }).collect();
            let docs: std::vec::Vec<i32> = (0..count)
                .map(|i| match i {
                    2 => -1,
                    5 => doc_count as i32,
                    19 => 999,
                    _ => (i % doc_count) as i32,
                })
                .collect();

            let mut out_unmasked = std::vec![0.0f32; count];
            let mut out_masked = std::vec![0.0f32; count];
            assert_eq!(unsafe {
                scout_score_block_f32(vectors.as_ptr(), q.as_ptr(), count as u32, dim as u32, core::ptr::null(), core::ptr::null(), 0, out_unmasked.as_mut_ptr())
            }, 0);
            assert_eq!(unsafe {
                scout_score_block_f32(vectors.as_ptr(), q.as_ptr(), count as u32, dim as u32, docs.as_ptr(), allowed.as_ptr(), doc_count as u32, out_masked.as_mut_ptr())
            }, 0);

            for i in 0..count {
                let row = &vectors[i * dim..(i + 1) * dim];
                let expected = dot_f64_oracle(&q, row);
                assert!(
                    (out_unmasked[i] - expected).abs() < 1e-5,
                    "dim={dim} row={i} actual={} expected={}",
                    out_unmasked[i],
                    expected
                );

                // Single-row invocation must match batch bit-for-bit (guarantees streaming == resident).
                let mut single = 0.0f32;
                assert_eq!(unsafe {
                    scout_score_block_f32(row.as_ptr(), q.as_ptr(), 1, dim as u32, core::ptr::null(), core::ptr::null(), 0, &mut single)
                }, 0);
                assert_eq!(out_unmasked[i].to_bits(), single.to_bits(), "dim={dim} row={i} batch vs single bit mismatch");

                let d = docs[i];
                let row_allowed = d >= 0 && (d as usize) < doc_count && allowed[d as usize] != 0;
                if row_allowed {
                    assert_eq!(out_masked[i].to_bits(), out_unmasked[i].to_bits(), "dim={dim} row={i} masked vs unmasked bit mismatch");
                } else {
                    assert_eq!(out_masked[i], f32::NEG_INFINITY, "dim={dim} row={i} masked row must be -inf");
                }
            }
        }
    }

    #[test]
    fn all_supported_simd_tiers_agree() {
        let mut rng = 0xA11_51D0_BEEFu64;
        let dim = 256usize;
        let count = 19usize;
        let q = make_unit(dim, &mut rng);
        let mut vectors = std::vec::Vec::with_capacity(count * dim);
        for _ in 0..count {
            vectors.extend_from_slice(&make_unit(dim, &mut rng));
        }

        let mut scalar_out = std::vec![0.0f32; count];
        unsafe { score_block_scalar(vectors.as_ptr(), q.as_ptr(), count, dim, core::ptr::null(), core::ptr::null(), 0, scalar_out.as_mut_ptr()) };

        #[cfg(target_arch = "x86_64")]
        {
            let mut sse2_out = std::vec![0.0f32; count];
            unsafe { score_block_sse2(vectors.as_ptr(), q.as_ptr(), count, dim, core::ptr::null(), core::ptr::null(), 0, sse2_out.as_mut_ptr()) };
            for i in 0..count {
                assert!((scalar_out[i] - sse2_out[i]).abs() < 1e-6);
            }

            let level = simd_level();
            if level >= LEVEL_AVX2 {
                let mut avx2_out = std::vec![0.0f32; count];
                unsafe { score_block_avx2(vectors.as_ptr(), q.as_ptr(), count, dim, core::ptr::null(), core::ptr::null(), 0, avx2_out.as_mut_ptr()) };
                for i in 0..count {
                    assert!((scalar_out[i] - avx2_out[i]).abs() < 1e-6);
                }
            }
            if level >= LEVEL_AVX2_FMA {
                let mut fma_out = std::vec![0.0f32; count];
                unsafe { score_block_avx2_fma(vectors.as_ptr(), q.as_ptr(), count, dim, core::ptr::null(), core::ptr::null(), 0, fma_out.as_mut_ptr()) };
                for i in 0..count {
                    assert!((scalar_out[i] - fma_out[i]).abs() < 1e-6);
                }
            }
        }
    }
}
