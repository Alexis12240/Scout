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
pub(crate) const LEVEL_SCALAR: u8 = 0;
pub(crate) const LEVEL_SSE2: u8 = 1;
pub(crate) const LEVEL_AVX2: u8 = 2;
pub(crate) const LEVEL_AVX2_FMA: u8 = 3;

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
pub(crate) fn simd_level() -> u8 {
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
#[inline]
#[target_feature(enable = "avx2")]
unsafe fn hsum_avx(v: core::arch::x86_64::__m256) -> core::arch::x86_64::__m128 {
    use core::arch::x86_64::*;
    let lo = _mm256_castps256_ps128(v);
    let hi = _mm256_extractf128_ps(v, 1);
    _mm_add_ps(lo, hi)
}

#[cfg(target_arch = "x86_64")]
#[inline]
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
#[inline]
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
#[inline]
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
    let mut v_ptr = vectors;
    let stride2 = dim * 2;
    if documents.is_null() {
        while row + 2 <= count {
            unsafe {
                let (s0, s1) = dot2_avx2_fma(query, v_ptr, v_ptr.add(dim), dim);
                *out_scores.add(row) = s0;
                *out_scores.add(row + 1) = s1;
                v_ptr = v_ptr.add(stride2);
            }
            row += 2;
        }
        if row < count {
            unsafe { *out_scores.add(row) = dot_avx2_fma(query, v_ptr, dim) };
        }
    } else {
        while row < count {
            if !unsafe { is_row_allowed(documents, doc_allowed, doc_count, row) } {
                unsafe {
                    *out_scores.add(row) = f32::NEG_INFINITY;
                    v_ptr = v_ptr.add(dim);
                }
                row += 1;
                continue;
            }
            if row + 1 < count && unsafe { is_row_allowed(documents, doc_allowed, doc_count, row + 1) } {
                unsafe {
                    let (s0, s1) = dot2_avx2_fma(query, v_ptr, v_ptr.add(dim), dim);
                    *out_scores.add(row) = s0;
                    *out_scores.add(row + 1) = s1;
                    v_ptr = v_ptr.add(stride2);
                }
                row += 2;
            } else {
                unsafe {
                    *out_scores.add(row) = dot_avx2_fma(query, v_ptr, dim);
                    v_ptr = v_ptr.add(dim);
                }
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

// ---------- Int8 (SQ8) batch dot-product kernels ----------

#[cfg(any(test, not(target_arch = "x86_64")))]
#[inline(always)]
unsafe fn dot_i8_scalar(a: *const i8, b: *const i8, dim: usize) -> i32 {
    let mut sum0 = 0i32;
    let mut sum1 = 0i32;
    let mut sum2 = 0i32;
    let mut sum3 = 0i32;
    let mut i = 0usize;
    while i + 4 <= dim {
        unsafe {
            sum0 += (*a.add(i) as i32) * (*b.add(i) as i32);
            sum1 += (*a.add(i + 1) as i32) * (*b.add(i + 1) as i32);
            sum2 += (*a.add(i + 2) as i32) * (*b.add(i + 2) as i32);
            sum3 += (*a.add(i + 3) as i32) * (*b.add(i + 3) as i32);
        }
        i += 4;
    }
    let mut total = (sum0 + sum1) + (sum2 + sum3);
    while i < dim {
        unsafe {
            total += (*a.add(i) as i32) * (*b.add(i) as i32);
        }
        i += 1;
    }
    total
}

#[cfg(any(test, not(target_arch = "x86_64")))]
unsafe fn score_block_i8_scalar(
    query_i8: *const i8,
    query_scale: f32,
    vectors_i8: *const i8,
    vector_scales_f32: *const f32,
    documents: *const i32,
    doc_allowed: *const u8,
    doc_count: usize,
    row_count: usize,
    dim: usize,
    out_scores: *mut f32,
) {
    if documents.is_null() {
        for row in 0..row_count {
            let v = unsafe { vectors_i8.add(row * dim) };
            let dot = unsafe { dot_i8_scalar(query_i8, v, dim) };
            let scale = unsafe { *vector_scales_f32.add(row) };
            unsafe { *out_scores.add(row) = (dot as f32) * query_scale * scale };
        }
    } else {
        for row in 0..row_count {
            if !unsafe { is_row_allowed(documents, doc_allowed, doc_count, row) } {
                unsafe { *out_scores.add(row) = f32::NEG_INFINITY };
                continue;
            }
            let v = unsafe { vectors_i8.add(row * dim) };
            let dot = unsafe { dot_i8_scalar(query_i8, v, dim) };
            let scale = unsafe { *vector_scales_f32.add(row) };
            unsafe { *out_scores.add(row) = (dot as f32) * query_scale * scale };
        }
    }
}

#[cfg(target_arch = "x86_64")]
#[inline(always)]
unsafe fn hsum_i32_sse2(v: core::arch::x86_64::__m128i) -> i32 {
    use core::arch::x86_64::*;
    unsafe {
        let hi64 = _mm_unpackhi_epi64(v, v);
        let sum64 = _mm_add_epi32(v, hi64);
        let hi32 = _mm_shuffle_epi32(sum64, 0b_00_00_00_01);
        let sum32 = _mm_add_epi32(sum64, hi32);
        _mm_cvtsi128_si32(sum32)
    }
}

#[cfg(target_arch = "x86_64")]
#[inline(always)]
unsafe fn dot_i8_sse2(query: *const i8, vec: *const i8, dim: usize) -> i32 {
    use core::arch::x86_64::*;
    unsafe {
        let zero = _mm_setzero_si128();
        let mut acc0 = _mm_setzero_si128();
        let mut acc1 = _mm_setzero_si128();
        let mut i = 0usize;
        while i + 16 <= dim {
            let q = _mm_loadu_si128(query.add(i) as *const __m128i);
            let v = _mm_loadu_si128(vec.add(i) as *const __m128i);
            let q_sign = _mm_cmpgt_epi8(zero, q);
            let v_sign = _mm_cmpgt_epi8(zero, v);
            acc0 = _mm_add_epi32(acc0, _mm_madd_epi16(_mm_unpacklo_epi8(q, q_sign), _mm_unpacklo_epi8(v, v_sign)));
            acc1 = _mm_add_epi32(acc1, _mm_madd_epi16(_mm_unpackhi_epi8(q, q_sign), _mm_unpackhi_epi8(v, v_sign)));
            i += 16;
        }
        let mut total = hsum_i32_sse2(_mm_add_epi32(acc0, acc1));
        while i < dim {
            total += (*query.add(i) as i32) * (*vec.add(i) as i32);
            i += 1;
        }
        total
    }
}

#[cfg(target_arch = "x86_64")]
#[inline(always)]
unsafe fn dot2_i8_sse2(query: *const i8, v0: *const i8, v1: *const i8, dim: usize) -> (i32, i32) {
    use core::arch::x86_64::*;
    unsafe {
        let zero = _mm_setzero_si128();
        let mut a0 = _mm_setzero_si128();
        let mut a1 = _mm_setzero_si128();
        let mut b0 = _mm_setzero_si128();
        let mut b1 = _mm_setzero_si128();
        let mut i = 0usize;
        while i + 16 <= dim {
            let q = _mm_loadu_si128(query.add(i) as *const __m128i);
            let q_sign = _mm_cmpgt_epi8(zero, q);
            let q_lo = _mm_unpacklo_epi8(q, q_sign);
            let q_hi = _mm_unpackhi_epi8(q, q_sign);

            let r0 = _mm_loadu_si128(v0.add(i) as *const __m128i);
            let r0_sign = _mm_cmpgt_epi8(zero, r0);
            a0 = _mm_add_epi32(a0, _mm_madd_epi16(q_lo, _mm_unpacklo_epi8(r0, r0_sign)));
            a1 = _mm_add_epi32(a1, _mm_madd_epi16(q_hi, _mm_unpackhi_epi8(r0, r0_sign)));

            let r1 = _mm_loadu_si128(v1.add(i) as *const __m128i);
            let r1_sign = _mm_cmpgt_epi8(zero, r1);
            b0 = _mm_add_epi32(b0, _mm_madd_epi16(q_lo, _mm_unpacklo_epi8(r1, r1_sign)));
            b1 = _mm_add_epi32(b1, _mm_madd_epi16(q_hi, _mm_unpackhi_epi8(r1, r1_sign)));

            i += 16;
        }
        let mut ta = hsum_i32_sse2(_mm_add_epi32(a0, a1));
        let mut tb = hsum_i32_sse2(_mm_add_epi32(b0, b1));
        while i < dim {
            let q = *query.add(i) as i32;
            ta += q * (*v0.add(i) as i32);
            tb += q * (*v1.add(i) as i32);
            i += 1;
        }
        (ta, tb)
    }
}

#[cfg(target_arch = "x86_64")]
unsafe fn score_block_i8_sse2(
    query_i8: *const i8,
    query_scale: f32,
    vectors_i8: *const i8,
    vector_scales_f32: *const f32,
    documents: *const i32,
    doc_allowed: *const u8,
    doc_count: usize,
    row_count: usize,
    dim: usize,
    out_scores: *mut f32,
) {
    let mut row = 0usize;
    if documents.is_null() {
        while row + 2 <= row_count {
            let v0 = unsafe { vectors_i8.add(row * dim) };
            let v1 = unsafe { vectors_i8.add((row + 1) * dim) };
            let (d0, d1) = unsafe { dot2_i8_sse2(query_i8, v0, v1, dim) };
            unsafe {
                *out_scores.add(row) = (d0 as f32) * query_scale * *vector_scales_f32.add(row);
                *out_scores.add(row + 1) = (d1 as f32) * query_scale * *vector_scales_f32.add(row + 1);
            }
            row += 2;
        }
        if row < row_count {
            let v = unsafe { vectors_i8.add(row * dim) };
            let d = unsafe { dot_i8_sse2(query_i8, v, dim) };
            unsafe { *out_scores.add(row) = (d as f32) * query_scale * *vector_scales_f32.add(row) };
        }
    } else {
        while row < row_count {
            if !unsafe { is_row_allowed(documents, doc_allowed, doc_count, row) } {
                unsafe { *out_scores.add(row) = f32::NEG_INFINITY };
                row += 1;
                continue;
            }
            if row + 1 < row_count && unsafe { is_row_allowed(documents, doc_allowed, doc_count, row + 1) } {
                let v0 = unsafe { vectors_i8.add(row * dim) };
                let v1 = unsafe { vectors_i8.add((row + 1) * dim) };
                let (d0, d1) = unsafe { dot2_i8_sse2(query_i8, v0, v1, dim) };
                unsafe {
                    *out_scores.add(row) = (d0 as f32) * query_scale * *vector_scales_f32.add(row);
                    *out_scores.add(row + 1) = (d1 as f32) * query_scale * *vector_scales_f32.add(row + 1);
                }
                row += 2;
            } else {
                let v = unsafe { vectors_i8.add(row * dim) };
                let d = unsafe { dot_i8_sse2(query_i8, v, dim) };
                unsafe { *out_scores.add(row) = (d as f32) * query_scale * *vector_scales_f32.add(row) };
                row += 1;
            }
        }
    }
}

#[cfg(target_arch = "x86_64")]
#[inline]
#[target_feature(enable = "avx2")]
unsafe fn hsum_i32_avx2(v: core::arch::x86_64::__m256i) -> i32 {
    use core::arch::x86_64::*;
    let lo = _mm256_castsi256_si128(v);
    let hi = _mm256_extracti128_si256(v, 1);
    unsafe { hsum_i32_sse2(_mm_add_epi32(lo, hi)) }
}

#[cfg(target_arch = "x86_64")]
#[target_feature(enable = "avx2")]
unsafe fn dot_i8_avx2(query: *const i8, vec: *const i8, dim: usize) -> i32 {
    use core::arch::x86_64::*;
    unsafe {
        let mut acc0 = _mm256_setzero_si256();
        let mut acc1 = _mm256_setzero_si256();
        let mut i = 0usize;
        while i + 32 <= dim {
            let q0 = _mm256_cvtepi8_epi16(_mm_loadu_si128(query.add(i) as *const __m128i));
            let v0 = _mm256_cvtepi8_epi16(_mm_loadu_si128(vec.add(i) as *const __m128i));
            acc0 = _mm256_add_epi32(acc0, _mm256_madd_epi16(q0, v0));

            let q1 = _mm256_cvtepi8_epi16(_mm_loadu_si128(query.add(i + 16) as *const __m128i));
            let v1 = _mm256_cvtepi8_epi16(_mm_loadu_si128(vec.add(i + 16) as *const __m128i));
            acc1 = _mm256_add_epi32(acc1, _mm256_madd_epi16(q1, v1));

            i += 32;
        }
        acc0 = _mm256_add_epi32(acc0, acc1);
        if i + 16 <= dim {
            let q0 = _mm256_cvtepi8_epi16(_mm_loadu_si128(query.add(i) as *const __m128i));
            let v0 = _mm256_cvtepi8_epi16(_mm_loadu_si128(vec.add(i) as *const __m128i));
            acc0 = _mm256_add_epi32(acc0, _mm256_madd_epi16(q0, v0));
            i += 16;
        }
        let mut total = hsum_i32_avx2(acc0);
        while i < dim {
            total += (*query.add(i) as i32) * (*vec.add(i) as i32);
            i += 1;
        }
        total
    }
}

#[cfg(target_arch = "x86_64")]
#[target_feature(enable = "avx2")]
unsafe fn dot2_i8_avx2(query: *const i8, v0: *const i8, v1: *const i8, dim: usize) -> (i32, i32) {
    use core::arch::x86_64::*;
    unsafe {
        let mut a0 = _mm256_setzero_si256();
        let mut a1 = _mm256_setzero_si256();
        let mut b0 = _mm256_setzero_si256();
        let mut b1 = _mm256_setzero_si256();
        let mut i = 0usize;
        while i + 32 <= dim {
            let q0 = _mm256_cvtepi8_epi16(_mm_loadu_si128(query.add(i) as *const __m128i));
            let r0a = _mm256_cvtepi8_epi16(_mm_loadu_si128(v0.add(i) as *const __m128i));
            let r1a = _mm256_cvtepi8_epi16(_mm_loadu_si128(v1.add(i) as *const __m128i));
            a0 = _mm256_add_epi32(a0, _mm256_madd_epi16(q0, r0a));
            b0 = _mm256_add_epi32(b0, _mm256_madd_epi16(q0, r1a));

            let q1 = _mm256_cvtepi8_epi16(_mm_loadu_si128(query.add(i + 16) as *const __m128i));
            let r0b = _mm256_cvtepi8_epi16(_mm_loadu_si128(v0.add(i + 16) as *const __m128i));
            let r1b = _mm256_cvtepi8_epi16(_mm_loadu_si128(v1.add(i + 16) as *const __m128i));
            a1 = _mm256_add_epi32(a1, _mm256_madd_epi16(q1, r0b));
            b1 = _mm256_add_epi32(b1, _mm256_madd_epi16(q1, r1b));

            i += 32;
        }
        a0 = _mm256_add_epi32(a0, a1);
        b0 = _mm256_add_epi32(b0, b1);
        if i + 16 <= dim {
            let q0 = _mm256_cvtepi8_epi16(_mm_loadu_si128(query.add(i) as *const __m128i));
            let r0 = _mm256_cvtepi8_epi16(_mm_loadu_si128(v0.add(i) as *const __m128i));
            let r1 = _mm256_cvtepi8_epi16(_mm_loadu_si128(v1.add(i) as *const __m128i));
            a0 = _mm256_add_epi32(a0, _mm256_madd_epi16(q0, r0));
            b0 = _mm256_add_epi32(b0, _mm256_madd_epi16(q0, r1));
            i += 16;
        }
        let mut ta = hsum_i32_avx2(a0);
        let mut tb = hsum_i32_avx2(b0);
        while i < dim {
            let q = *query.add(i) as i32;
            ta += q * (*v0.add(i) as i32);
            tb += q * (*v1.add(i) as i32);
            i += 1;
        }
        (ta, tb)
    }
}

#[cfg(target_arch = "x86_64")]
const PREWIDENED_QUERY_MAX_DIM: usize = 512;

#[cfg(target_arch = "x86_64")]
#[repr(C, align(32))]
struct AlignedQueryI16([core::mem::MaybeUninit<i16>; PREWIDENED_QUERY_MAX_DIM]);

#[cfg(target_arch = "x86_64")]
#[inline]
#[target_feature(enable = "avx2")]
unsafe fn hsum4_i32_avx2(
    a: core::arch::x86_64::__m256i,
    b: core::arch::x86_64::__m256i,
    c: core::arch::x86_64::__m256i,
    d: core::arch::x86_64::__m256i,
) -> core::arch::x86_64::__m128i {
    use core::arch::x86_64::*;
    let ab = _mm256_hadd_epi32(a, b);
    let cd = _mm256_hadd_epi32(c, d);
    let abcd = _mm256_hadd_epi32(ab, cd);
    let lo = _mm256_castsi256_si128(abcd);
    let hi = _mm256_extracti128_si256::<1>(abcd);
    _mm_add_epi32(lo, hi)
}

#[cfg(target_arch = "x86_64")]
#[inline]
#[target_feature(enable = "avx2")]
unsafe fn dot4_i8_prewidened_avx2(
    q16: *const i16,
    v0: *const i8,
    v1: *const i8,
    v2: *const i8,
    v3: *const i8,
    dim: usize,
) -> core::arch::x86_64::__m128i {
    use core::arch::x86_64::*;
    unsafe {
        let mut a0 = _mm256_setzero_si256();
        let mut a1 = _mm256_setzero_si256();
        let mut b0 = _mm256_setzero_si256();
        let mut b1 = _mm256_setzero_si256();
        let mut c0 = _mm256_setzero_si256();
        let mut c1 = _mm256_setzero_si256();
        let mut d0 = _mm256_setzero_si256();
        let mut d1 = _mm256_setzero_si256();
        let mut i = 0usize;
        while i + 32 <= dim {
            let q0 = _mm256_load_si256(q16.add(i) as *const __m256i);
            a0 = _mm256_add_epi32(a0, _mm256_madd_epi16(q0, _mm256_cvtepi8_epi16(_mm_loadu_si128(v0.add(i) as *const __m128i))));
            b0 = _mm256_add_epi32(b0, _mm256_madd_epi16(q0, _mm256_cvtepi8_epi16(_mm_loadu_si128(v1.add(i) as *const __m128i))));
            c0 = _mm256_add_epi32(c0, _mm256_madd_epi16(q0, _mm256_cvtepi8_epi16(_mm_loadu_si128(v2.add(i) as *const __m128i))));
            d0 = _mm256_add_epi32(d0, _mm256_madd_epi16(q0, _mm256_cvtepi8_epi16(_mm_loadu_si128(v3.add(i) as *const __m128i))));

            let q1 = _mm256_load_si256(q16.add(i + 16) as *const __m256i);
            a1 = _mm256_add_epi32(a1, _mm256_madd_epi16(q1, _mm256_cvtepi8_epi16(_mm_loadu_si128(v0.add(i + 16) as *const __m128i))));
            b1 = _mm256_add_epi32(b1, _mm256_madd_epi16(q1, _mm256_cvtepi8_epi16(_mm_loadu_si128(v1.add(i + 16) as *const __m128i))));
            c1 = _mm256_add_epi32(c1, _mm256_madd_epi16(q1, _mm256_cvtepi8_epi16(_mm_loadu_si128(v2.add(i + 16) as *const __m128i))));
            d1 = _mm256_add_epi32(d1, _mm256_madd_epi16(q1, _mm256_cvtepi8_epi16(_mm_loadu_si128(v3.add(i + 16) as *const __m128i))));

            i += 32;
        }
        a0 = _mm256_add_epi32(a0, a1);
        b0 = _mm256_add_epi32(b0, b1);
        c0 = _mm256_add_epi32(c0, c1);
        d0 = _mm256_add_epi32(d0, d1);
        if i + 16 <= dim {
            let q0 = _mm256_load_si256(q16.add(i) as *const __m256i);
            a0 = _mm256_add_epi32(a0, _mm256_madd_epi16(q0, _mm256_cvtepi8_epi16(_mm_loadu_si128(v0.add(i) as *const __m128i))));
            b0 = _mm256_add_epi32(b0, _mm256_madd_epi16(q0, _mm256_cvtepi8_epi16(_mm_loadu_si128(v1.add(i) as *const __m128i))));
            c0 = _mm256_add_epi32(c0, _mm256_madd_epi16(q0, _mm256_cvtepi8_epi16(_mm_loadu_si128(v2.add(i) as *const __m128i))));
            d0 = _mm256_add_epi32(d0, _mm256_madd_epi16(q0, _mm256_cvtepi8_epi16(_mm_loadu_si128(v3.add(i) as *const __m128i))));
            i += 16;
        }
        let mut dots4 = hsum4_i32_avx2(a0, b0, c0, d0);
        if i < dim {
            let mut ta = 0i32;
            let mut tb = 0i32;
            let mut tc = 0i32;
            let mut td = 0i32;
            while i < dim {
                let q = *q16.add(i) as i32;
                ta += q * (*v0.add(i) as i32);
                tb += q * (*v1.add(i) as i32);
                tc += q * (*v2.add(i) as i32);
                td += q * (*v3.add(i) as i32);
                i += 1;
            }
            dots4 = _mm_add_epi32(dots4, _mm_set_epi32(td, tc, tb, ta));
        }
        dots4
    }
}

#[cfg(target_arch = "x86_64")]
#[inline]
#[target_feature(enable = "avx2")]
unsafe fn dot2_i8_prewidened_avx2(q16: *const i16, v0: *const i8, v1: *const i8, dim: usize) -> (i32, i32) {
    use core::arch::x86_64::*;
    unsafe {
        let mut a0 = _mm256_setzero_si256();
        let mut a1 = _mm256_setzero_si256();
        let mut b0 = _mm256_setzero_si256();
        let mut b1 = _mm256_setzero_si256();
        let mut i = 0usize;
        while i + 32 <= dim {
            let q0 = _mm256_load_si256(q16.add(i) as *const __m256i);
            a0 = _mm256_add_epi32(a0, _mm256_madd_epi16(q0, _mm256_cvtepi8_epi16(_mm_loadu_si128(v0.add(i) as *const __m128i))));
            b0 = _mm256_add_epi32(b0, _mm256_madd_epi16(q0, _mm256_cvtepi8_epi16(_mm_loadu_si128(v1.add(i) as *const __m128i))));

            let q1 = _mm256_load_si256(q16.add(i + 16) as *const __m256i);
            a1 = _mm256_add_epi32(a1, _mm256_madd_epi16(q1, _mm256_cvtepi8_epi16(_mm_loadu_si128(v0.add(i + 16) as *const __m128i))));
            b1 = _mm256_add_epi32(b1, _mm256_madd_epi16(q1, _mm256_cvtepi8_epi16(_mm_loadu_si128(v1.add(i + 16) as *const __m128i))));

            i += 32;
        }
        a0 = _mm256_add_epi32(a0, a1);
        b0 = _mm256_add_epi32(b0, b1);
        if i + 16 <= dim {
            let q0 = _mm256_load_si256(q16.add(i) as *const __m256i);
            a0 = _mm256_add_epi32(a0, _mm256_madd_epi16(q0, _mm256_cvtepi8_epi16(_mm_loadu_si128(v0.add(i) as *const __m128i))));
            b0 = _mm256_add_epi32(b0, _mm256_madd_epi16(q0, _mm256_cvtepi8_epi16(_mm_loadu_si128(v1.add(i) as *const __m128i))));
            i += 16;
        }
        let mut ta = hsum_i32_avx2(a0);
        let mut tb = hsum_i32_avx2(b0);
        while i < dim {
            let q = *q16.add(i) as i32;
            ta += q * (*v0.add(i) as i32);
            tb += q * (*v1.add(i) as i32);
            i += 1;
        }
        (ta, tb)
    }
}

#[cfg(target_arch = "x86_64")]
#[inline]
#[target_feature(enable = "avx2")]
unsafe fn dot_i8_prewidened_avx2(q16: *const i16, vec: *const i8, dim: usize) -> i32 {
    use core::arch::x86_64::*;
    unsafe {
        let mut acc0 = _mm256_setzero_si256();
        let mut acc1 = _mm256_setzero_si256();
        let mut i = 0usize;
        while i + 32 <= dim {
            let q0 = _mm256_load_si256(q16.add(i) as *const __m256i);
            acc0 = _mm256_add_epi32(acc0, _mm256_madd_epi16(q0, _mm256_cvtepi8_epi16(_mm_loadu_si128(vec.add(i) as *const __m128i))));
            let q1 = _mm256_load_si256(q16.add(i + 16) as *const __m256i);
            acc1 = _mm256_add_epi32(acc1, _mm256_madd_epi16(q1, _mm256_cvtepi8_epi16(_mm_loadu_si128(vec.add(i + 16) as *const __m128i))));
            i += 32;
        }
        acc0 = _mm256_add_epi32(acc0, acc1);
        if i + 16 <= dim {
            let q0 = _mm256_load_si256(q16.add(i) as *const __m256i);
            acc0 = _mm256_add_epi32(acc0, _mm256_madd_epi16(q0, _mm256_cvtepi8_epi16(_mm_loadu_si128(vec.add(i) as *const __m128i))));
            i += 16;
        }
        let mut total = hsum_i32_avx2(acc0);
        while i < dim {
            total += (*q16.add(i) as i32) * (*vec.add(i) as i32);
            i += 1;
        }
        total
    }
}

#[cfg(target_arch = "x86_64")]
#[repr(C, align(32))]
struct AlignedQueryI8([core::mem::MaybeUninit<i8>; PREWIDENED_QUERY_MAX_DIM]);

#[cfg(target_arch = "x86_64")]
#[inline]
#[target_feature(enable = "avx2")]
unsafe fn dot4_i8_maddubs_avx2(
    q_raw: *const i8,
    q_abs: *const u8,
    v0: *const i8,
    v1: *const i8,
    v2: *const i8,
    v3: *const i8,
    dim: usize,
) -> (core::arch::x86_64::__m128i, bool) {
    use core::arch::x86_64::*;
    unsafe {
        let ones = _mm256_set1_epi16(1);
        let mut min_v = _mm256_set1_epi8(127);
        let mut a = _mm256_setzero_si256();
        let mut b = _mm256_setzero_si256();
        let mut c = _mm256_setzero_si256();
        let mut d = _mm256_setzero_si256();
        let mut i = 0usize;
        while i + 32 <= dim {
            let q = _mm256_loadu_si256(q_raw.add(i) as *const __m256i);
            let aq = _mm256_load_si256(q_abs.add(i) as *const __m256i);

            let r0 = _mm256_loadu_si256(v0.add(i) as *const __m256i);
            let r1 = _mm256_loadu_si256(v1.add(i) as *const __m256i);
            let r2 = _mm256_loadu_si256(v2.add(i) as *const __m256i);
            let r3 = _mm256_loadu_si256(v3.add(i) as *const __m256i);
            let min01 = _mm256_min_epi8(r0, r1);
            let min23 = _mm256_min_epi8(r2, r3);
            min_v = _mm256_min_epi8(min_v, _mm256_min_epi8(min01, min23));

            a = _mm256_add_epi32(a, _mm256_madd_epi16(_mm256_maddubs_epi16(aq, _mm256_sign_epi8(r0, q)), ones));
            b = _mm256_add_epi32(b, _mm256_madd_epi16(_mm256_maddubs_epi16(aq, _mm256_sign_epi8(r1, q)), ones));
            c = _mm256_add_epi32(c, _mm256_madd_epi16(_mm256_maddubs_epi16(aq, _mm256_sign_epi8(r2, q)), ones));
            d = _mm256_add_epi32(d, _mm256_madd_epi16(_mm256_maddubs_epi16(aq, _mm256_sign_epi8(r3, q)), ones));

            i += 32;
        }
        // Check if any lane across all 4 rows hit -128 (which would wrap in vpsignb).
        let neg128 = _mm256_set1_epi8(-128);
        let hit_neg128 = _mm256_movemask_epi8(_mm256_cmpeq_epi8(min_v, neg128)) != 0;
        if hit_neg128 {
            return (_mm_setzero_si128(), false);
        }

        let mut dots4 = hsum4_i32_avx2(a, b, c, d);
        if i < dim {
            let mut ta = 0i32;
            let mut tb = 0i32;
            let mut tc = 0i32;
            let mut td = 0i32;
            while i < dim {
                let q = *q_raw.add(i) as i32;
                ta += q * (*v0.add(i) as i32);
                tb += q * (*v1.add(i) as i32);
                tc += q * (*v2.add(i) as i32);
                td += q * (*v3.add(i) as i32);
                i += 1;
            }
            dots4 = _mm_add_epi32(dots4, _mm_set_epi32(td, tc, tb, ta));
        }
        (dots4, true)
    }
}

#[cfg(target_arch = "x86_64")]
#[target_feature(enable = "avx2")]
unsafe fn score_block_i8_avx2(
    query_i8: *const i8,
    query_scale: f32,
    vectors_i8: *const i8,
    vector_scales_f32: *const f32,
    documents: *const i32,
    doc_allowed: *const u8,
    doc_count: usize,
    row_count: usize,
    dim: usize,
    out_scores: *mut f32,
) {
    use core::arch::x86_64::*;
    if dim <= PREWIDENED_QUERY_MAX_DIM {
        // Pre-widen query_i8 -> i16 once per block into a 32-byte aligned 1 KiB stack buffer,
        // and when dim >= 32 and query has no -128 entries, also prepare 32-byte aligned
        // q_raw / q_abs buffers for the 32B/step vpmaddubsw fast path.
        let mut q16_buf = core::mem::MaybeUninit::<AlignedQueryI16>::uninit();
        let q16_ptr = q16_buf.as_mut_ptr().cast::<i16>();
        let mut q_abs_buf = core::mem::MaybeUninit::<AlignedQueryI8>::uninit();
        let q_abs_ptr = q_abs_buf.as_mut_ptr().cast::<u8>();
        let mut use_maddubs = dim >= 32;
        unsafe {
            let mut j = 0usize;
            if use_maddubs {
                let mut q_min = _mm256_set1_epi8(127);
                while j + 32 <= dim {
                    let qv = _mm256_loadu_si256(query_i8.add(j) as *const __m256i);
                    q_min = _mm256_min_epi8(q_min, qv);
                    _mm256_store_si256(q_abs_ptr.add(j) as *mut __m256i, _mm256_abs_epi8(qv));
                    let qw0 = _mm256_cvtepi8_epi16(_mm256_castsi256_si128(qv));
                    let qw1 = _mm256_cvtepi8_epi16(_mm256_extracti128_si256::<1>(qv));
                    _mm256_store_si256(q16_ptr.add(j) as *mut __m256i, qw0);
                    _mm256_store_si256(q16_ptr.add(j + 16) as *mut __m256i, qw1);
                    j += 32;
                }
                if _mm256_movemask_epi8(_mm256_cmpeq_epi8(q_min, _mm256_set1_epi8(-128))) != 0 {
                    use_maddubs = false;
                }
            }
            while j + 16 <= dim {
                let q128 = _mm_loadu_si128(query_i8.add(j) as *const __m128i);
                let qw = _mm256_cvtepi8_epi16(q128);
                _mm256_store_si256(q16_ptr.add(j) as *mut __m256i, qw);
                j += 16;
            }
            while j < dim {
                *q16_ptr.add(j) = *query_i8.add(j) as i16;
                j += 1;
            }
        }

        let q_scale_v = _mm_set1_ps(query_scale);
        let mut row = 0usize;
        let mut v_ptr = vectors_i8;
        let stride2 = dim * 2;
        let stride3 = dim * 3;
        let stride4 = dim * 4;
        if documents.is_null() {
            if use_maddubs {
                while row + 4 <= row_count {
                    unsafe {
                        let (mut dots4, exact) = dot4_i8_maddubs_avx2(
                            query_i8,
                            q_abs_ptr,
                            v_ptr,
                            v_ptr.add(dim),
                            v_ptr.add(stride2),
                            v_ptr.add(stride3),
                            dim,
                        );
                        if !exact {
                            dots4 = dot4_i8_prewidened_avx2(
                                q16_ptr,
                                v_ptr,
                                v_ptr.add(dim),
                                v_ptr.add(stride2),
                                v_ptr.add(stride3),
                                dim,
                            );
                        }
                        let fdots = _mm_cvtepi32_ps(dots4);
                        let scales = _mm_loadu_ps(vector_scales_f32.add(row));
                        let scaled = _mm_mul_ps(_mm_mul_ps(fdots, q_scale_v), scales);
                        _mm_storeu_ps(out_scores.add(row), scaled);
                        v_ptr = v_ptr.add(stride4);
                    }
                    row += 4;
                }
            } else {
                while row + 4 <= row_count {
                    unsafe {
                        let dots4 = dot4_i8_prewidened_avx2(
                            q16_ptr,
                            v_ptr,
                            v_ptr.add(dim),
                            v_ptr.add(stride2),
                            v_ptr.add(stride3),
                            dim,
                        );
                        let fdots = _mm_cvtepi32_ps(dots4);
                        let scales = _mm_loadu_ps(vector_scales_f32.add(row));
                        let scaled = _mm_mul_ps(_mm_mul_ps(fdots, q_scale_v), scales);
                        _mm_storeu_ps(out_scores.add(row), scaled);
                        v_ptr = v_ptr.add(stride4);
                    }
                    row += 4;
                }
            }
            if row + 2 <= row_count {
                unsafe {
                    let (d0, d1) = dot2_i8_prewidened_avx2(q16_ptr, v_ptr, v_ptr.add(dim), dim);
                    *out_scores.add(row) = (d0 as f32) * query_scale * *vector_scales_f32.add(row);
                    *out_scores.add(row + 1) = (d1 as f32) * query_scale * *vector_scales_f32.add(row + 1);
                    v_ptr = v_ptr.add(stride2);
                }
                row += 2;
            }
            if row < row_count {
                unsafe {
                    let d = dot_i8_prewidened_avx2(q16_ptr, v_ptr, dim);
                    *out_scores.add(row) = (d as f32) * query_scale * *vector_scales_f32.add(row);
                }
            }
        } else {
            while row < row_count {
                if !unsafe { is_row_allowed(documents, doc_allowed, doc_count, row) } {
                    unsafe {
                        *out_scores.add(row) = f32::NEG_INFINITY;
                        v_ptr = v_ptr.add(dim);
                    }
                    row += 1;
                    continue;
                }
                if row + 3 < row_count
                    && unsafe { is_row_allowed(documents, doc_allowed, doc_count, row + 1) }
                    && unsafe { is_row_allowed(documents, doc_allowed, doc_count, row + 2) }
                    && unsafe { is_row_allowed(documents, doc_allowed, doc_count, row + 3) }
                {
                    unsafe {
                        let dots4 = if use_maddubs {
                            let (d4, exact) = dot4_i8_maddubs_avx2(
                                query_i8,
                                q_abs_ptr,
                                v_ptr,
                                v_ptr.add(dim),
                                v_ptr.add(stride2),
                                v_ptr.add(stride3),
                                dim,
                            );
                            if exact {
                                d4
                            } else {
                                dot4_i8_prewidened_avx2(
                                    q16_ptr,
                                    v_ptr,
                                    v_ptr.add(dim),
                                    v_ptr.add(stride2),
                                    v_ptr.add(stride3),
                                    dim,
                                )
                            }
                        } else {
                            dot4_i8_prewidened_avx2(
                                q16_ptr,
                                v_ptr,
                                v_ptr.add(dim),
                                v_ptr.add(stride2),
                                v_ptr.add(stride3),
                                dim,
                            )
                        };
                        let fdots = _mm_cvtepi32_ps(dots4);
                        let scales = _mm_loadu_ps(vector_scales_f32.add(row));
                        let scaled = _mm_mul_ps(_mm_mul_ps(fdots, q_scale_v), scales);
                        _mm_storeu_ps(out_scores.add(row), scaled);
                        v_ptr = v_ptr.add(stride4);
                    }
                    row += 4;
                } else if row + 1 < row_count && unsafe { is_row_allowed(documents, doc_allowed, doc_count, row + 1) } {
                    unsafe {
                        let (d0, d1) = dot2_i8_prewidened_avx2(q16_ptr, v_ptr, v_ptr.add(dim), dim);
                        *out_scores.add(row) = (d0 as f32) * query_scale * *vector_scales_f32.add(row);
                        *out_scores.add(row + 1) = (d1 as f32) * query_scale * *vector_scales_f32.add(row + 1);
                        v_ptr = v_ptr.add(stride2);
                    }
                    row += 2;
                } else {
                    unsafe {
                        let d = dot_i8_prewidened_avx2(q16_ptr, v_ptr, dim);
                        *out_scores.add(row) = (d as f32) * query_scale * *vector_scales_f32.add(row);
                        v_ptr = v_ptr.add(dim);
                    }
                    row += 1;
                }
            }
        }
        return;
    }

    let mut row = 0usize;
    if documents.is_null() {
        while row + 2 <= row_count {
            let v0 = unsafe { vectors_i8.add(row * dim) };
            let v1 = unsafe { vectors_i8.add((row + 1) * dim) };
            let (d0, d1) = unsafe { dot2_i8_avx2(query_i8, v0, v1, dim) };
            unsafe {
                *out_scores.add(row) = (d0 as f32) * query_scale * *vector_scales_f32.add(row);
                *out_scores.add(row + 1) = (d1 as f32) * query_scale * *vector_scales_f32.add(row + 1);
            }
            row += 2;
        }
        if row < row_count {
            let v = unsafe { vectors_i8.add(row * dim) };
            let d = unsafe { dot_i8_avx2(query_i8, v, dim) };
            unsafe { *out_scores.add(row) = (d as f32) * query_scale * *vector_scales_f32.add(row) };
        }
    } else {
        while row < row_count {
            if !unsafe { is_row_allowed(documents, doc_allowed, doc_count, row) } {
                unsafe { *out_scores.add(row) = f32::NEG_INFINITY };
                row += 1;
                continue;
            }
            if row + 1 < row_count && unsafe { is_row_allowed(documents, doc_allowed, doc_count, row + 1) } {
                let v0 = unsafe { vectors_i8.add(row * dim) };
                let v1 = unsafe { vectors_i8.add((row + 1) * dim) };
                let (d0, d1) = unsafe { dot2_i8_avx2(query_i8, v0, v1, dim) };
                unsafe {
                    *out_scores.add(row) = (d0 as f32) * query_scale * *vector_scales_f32.add(row);
                    *out_scores.add(row + 1) = (d1 as f32) * query_scale * *vector_scales_f32.add(row + 1);
                }
                row += 2;
            } else {
                let v = unsafe { vectors_i8.add(row * dim) };
                let d = unsafe { dot_i8_avx2(query_i8, v, dim) };
                unsafe { *out_scores.add(row) = (d as f32) * query_scale * *vector_scales_f32.add(row) };
                row += 1;
            }
        }
    }
}

/// Computes scaled `i8` dot products for `row_count` contiguous `i8` vectors of length `dim`
/// against `query_i8[dim]`: `out_scores[i] = (sum_j query_i8[j] * vectors_i8[i*dim+j]) * query_scale * vector_scales_f32[i]`.
///
/// If both `documents` and `doc_allowed` are non-null, any row whose `doc = documents[i]`
/// is negative, `>= doc_count`, or has `doc_allowed[doc] == 0` is skipped and receives
/// `f32::NEG_INFINITY`. If both are null, every row is scored.
///
/// Returns `0` on success, `1` on invalid arguments.
///
/// # Safety
/// - When `row_count > 0`, `out_scores` must be writable and aligned for `row_count` `f32` values.
/// - When `row_count > 0 && dim > 0`, `vectors_i8` must be readable for `row_count * dim` `i8` values,
///   `vector_scales_f32` must be readable and aligned for `row_count` `f32` values, and `query_i8`
///   must be readable for `dim` `i8` values.
/// - When `documents` and `doc_allowed` are non-null, `documents` must be readable and
///   aligned for `row_count` `i32` values and `doc_allowed` must be readable for `doc_count` bytes.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn scout_score_block_i8(
    query_i8: *const i8,
    query_scale: f32,
    vectors_i8: *const i8,
    vector_scales_f32: *const f32,
    documents: *const i32,
    doc_allowed: *const u8,
    doc_count: u32,
    row_count: u32,
    dim: u32,
    out_scores: *mut f32,
) -> i32 {
    if documents.is_null() != doc_allowed.is_null() {
        return 1;
    }
    let count_usize = row_count as usize;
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
            unsafe { out_scores.add(row).write_volatile(score) };
        }
        return 0;
    }

    if query_i8.is_null()
        || vectors_i8.is_null()
        || vector_scales_f32.is_null()
        || !vector_scales_f32.is_aligned()
    {
        return 1;
    }
    if count_usize
        .checked_mul(dim_usize)
        .is_none_or(|bytes| bytes > isize::MAX as usize)
    {
        return 1;
    }

    #[cfg(target_arch = "x86_64")]
    match simd_level() {
        LEVEL_AVX2_FMA | LEVEL_AVX2 => unsafe {
            score_block_i8_avx2(
                query_i8,
                query_scale,
                vectors_i8,
                vector_scales_f32,
                documents,
                doc_allowed,
                doc_count_usize,
                count_usize,
                dim_usize,
                out_scores,
            );
        },
        _ => unsafe {
            score_block_i8_sse2(
                query_i8,
                query_scale,
                vectors_i8,
                vector_scales_f32,
                documents,
                doc_allowed,
                doc_count_usize,
                count_usize,
                dim_usize,
                out_scores,
            );
        },
    }

    #[cfg(not(target_arch = "x86_64"))]
    unsafe {
        score_block_i8_scalar(
            query_i8,
            query_scale,
            vectors_i8,
            vector_scales_f32,
            documents,
            doc_allowed,
            doc_count_usize,
            count_usize,
            dim_usize,
            out_scores,
        );
    }

    0
}

// ---------- Audio DSP: SIMD RMS energy kernel ----------

#[cfg(target_arch = "x86_64")]
#[inline]
#[target_feature(enable = "avx2,fma")]
unsafe fn sum_sq_avx2_fma(samples: *const f32, count: usize) -> f32 {
    use core::arch::x86_64::*;
    unsafe {
        let mut i = 0usize;
        let mut acc0 = _mm256_setzero_ps();
        let mut acc1 = _mm256_setzero_ps();
        let mut acc2 = _mm256_setzero_ps();
        let mut acc3 = _mm256_setzero_ps();
        while i + 32 <= count {
            let x0 = _mm256_loadu_ps(samples.add(i));
            let x1 = _mm256_loadu_ps(samples.add(i + 8));
            let x2 = _mm256_loadu_ps(samples.add(i + 16));
            let x3 = _mm256_loadu_ps(samples.add(i + 24));
            acc0 = _mm256_fmadd_ps(x0, x0, acc0);
            acc1 = _mm256_fmadd_ps(x1, x1, acc1);
            acc2 = _mm256_fmadd_ps(x2, x2, acc2);
            acc3 = _mm256_fmadd_ps(x3, x3, acc3);
            i += 32;
        }
        acc0 = _mm256_add_ps(_mm256_add_ps(acc0, acc1), _mm256_add_ps(acc2, acc3));
        while i + 8 <= count {
            let x = _mm256_loadu_ps(samples.add(i));
            acc0 = _mm256_fmadd_ps(x, x, acc0);
            i += 8;
        }
        let mut sum128 = hsum_avx(acc0);
        if i + 4 <= count {
            let x = _mm_loadu_ps(samples.add(i));
            sum128 = _mm_fmadd_ps(x, x, sum128);
            i += 4;
        }
        let mut total = hsum128_sse3(sum128);
        while i < count {
            let x = *samples.add(i);
            total += x * x;
            i += 1;
        }
        total
    }
}

#[cfg(target_arch = "x86_64")]
#[inline]
#[target_feature(enable = "avx2")]
unsafe fn sum_sq_avx2(samples: *const f32, count: usize) -> f32 {
    use core::arch::x86_64::*;
    unsafe {
        let mut i = 0usize;
        let mut acc0 = _mm256_setzero_ps();
        let mut acc1 = _mm256_setzero_ps();
        let mut acc2 = _mm256_setzero_ps();
        let mut acc3 = _mm256_setzero_ps();
        while i + 32 <= count {
            let x0 = _mm256_loadu_ps(samples.add(i));
            let x1 = _mm256_loadu_ps(samples.add(i + 8));
            let x2 = _mm256_loadu_ps(samples.add(i + 16));
            let x3 = _mm256_loadu_ps(samples.add(i + 24));
            acc0 = _mm256_add_ps(acc0, _mm256_mul_ps(x0, x0));
            acc1 = _mm256_add_ps(acc1, _mm256_mul_ps(x1, x1));
            acc2 = _mm256_add_ps(acc2, _mm256_mul_ps(x2, x2));
            acc3 = _mm256_add_ps(acc3, _mm256_mul_ps(x3, x3));
            i += 32;
        }
        acc0 = _mm256_add_ps(_mm256_add_ps(acc0, acc1), _mm256_add_ps(acc2, acc3));
        while i + 8 <= count {
            let x = _mm256_loadu_ps(samples.add(i));
            acc0 = _mm256_add_ps(acc0, _mm256_mul_ps(x, x));
            i += 8;
        }
        let mut sum128 = hsum_avx(acc0);
        if i + 4 <= count {
            let x = _mm_loadu_ps(samples.add(i));
            sum128 = _mm_add_ps(sum128, _mm_mul_ps(x, x));
            i += 4;
        }
        let mut total = hsum128_sse3(sum128);
        while i < count {
            let x = *samples.add(i);
            total += x * x;
            i += 1;
        }
        total
    }
}

#[cfg(target_arch = "x86_64")]
#[inline(always)]
unsafe fn sum_sq_sse2(samples: *const f32, count: usize) -> f32 {
    use core::arch::x86_64::*;
    unsafe {
        let mut i = 0usize;
        let mut acc0 = _mm_setzero_ps();
        let mut acc1 = _mm_setzero_ps();
        let mut acc2 = _mm_setzero_ps();
        let mut acc3 = _mm_setzero_ps();
        while i + 16 <= count {
            let x0 = _mm_loadu_ps(samples.add(i));
            let x1 = _mm_loadu_ps(samples.add(i + 4));
            let x2 = _mm_loadu_ps(samples.add(i + 8));
            let x3 = _mm_loadu_ps(samples.add(i + 12));
            acc0 = _mm_add_ps(acc0, _mm_mul_ps(x0, x0));
            acc1 = _mm_add_ps(acc1, _mm_mul_ps(x1, x1));
            acc2 = _mm_add_ps(acc2, _mm_mul_ps(x2, x2));
            acc3 = _mm_add_ps(acc3, _mm_mul_ps(x3, x3));
            i += 16;
        }
        acc0 = _mm_add_ps(_mm_add_ps(acc0, acc1), _mm_add_ps(acc2, acc3));
        while i + 4 <= count {
            let x = _mm_loadu_ps(samples.add(i));
            acc0 = _mm_add_ps(acc0, _mm_mul_ps(x, x));
            i += 4;
        }
        let mut total = hsum_sse2(acc0);
        while i < count {
            let x = *samples.add(i);
            total += x * x;
            i += 1;
        }
        total
    }
}

#[cfg(target_arch = "x86_64")]
#[inline(always)]
fn sqrt_f32_no_std(x: f32) -> f32 {
    use core::arch::x86_64::*;
    unsafe { _mm_cvtss_f32(_mm_sqrt_ss(_mm_set_ss(x))) }
}

#[cfg(not(target_arch = "x86_64"))]
fn sqrt_f32_no_std(x: f32) -> f32 {
    if x <= 0.0 {
        return 0.0;
    }
    let mut g = f32::from_bits((x.to_bits() >> 1) + 0x1fc0_0000);
    g = 0.5 * (g + x / g);
    g = 0.5 * (g + x / g);
    g = 0.5 * (g + x / g);
    g
}

/// Computes the root-mean-square (RMS) energy of `count` contiguous `f32` audio samples
/// using runtime-dispatched AVX2+FMA / AVX2 / SSE2 and hardware `sqrtss` (zero CRT libm).
/// Returns `0` on success, `1` on invalid arguments.
///
/// # Safety
/// - `out_rms` must be non-null, aligned, and writable for one `f32`.
/// - When `count > 0`, `samples` must be non-null, aligned, and readable for `count` `f32` values.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn scout_rms_f32(samples: *const f32, count: u32, out_rms: *mut f32) -> i32 {
    if out_rms.is_null() || !out_rms.is_aligned() {
        return 1;
    }
    let n = count as usize;
    if n == 0 {
        unsafe { *out_rms = 0.0f32 };
        return 0;
    }
    if samples.is_null() || !samples.is_aligned() {
        return 1;
    }
    if n.checked_mul(size_of::<f32>())
        .is_none_or(|bytes| bytes > isize::MAX as usize)
    {
        return 1;
    }

    #[cfg(target_arch = "x86_64")]
    let sum_sq = match simd_level() {
        LEVEL_AVX2_FMA => unsafe { sum_sq_avx2_fma(samples, n) },
        LEVEL_AVX2 => unsafe { sum_sq_avx2(samples, n) },
        _ => unsafe { sum_sq_sse2(samples, n) },
    };

    #[cfg(not(target_arch = "x86_64"))]
    let sum_sq = {
        let mut s = 0.0f32;
        let mut i = 0usize;
        while i < n {
            let x = unsafe { *samples.add(i) };
            s += x * x;
            i += 1;
        }
        s
    };

    unsafe { *out_rms = sqrt_f32_no_std(sum_sq / (n as f32)) };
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
    fn rms_f32_matches_f64_oracle_across_sizes() {
        let mut rng = 0xA0D1_0909_5555_1234u64;
        let mut out = 99.0f32;
        assert_eq!(unsafe { scout_rms_f32(core::ptr::null(), 0, &mut out) }, 0);
        assert_eq!(out, 0.0f32);
        assert_eq!(unsafe { scout_rms_f32(core::ptr::null(), 4, &mut out) }, 1);
        assert_eq!(unsafe { scout_rms_f32(&out, 1, core::ptr::null_mut()) }, 1);

        for &len in &[1usize, 3, 4, 7, 8, 15, 16, 31, 32, 33, 255, 256, 16000] {
            let samples: std::vec::Vec<f32> = (0..len).map(|_| next_f32(&mut rng)).collect();
            let expected = (samples.iter().map(|&x| (x as f64) * (x as f64)).sum::<f64>() / (len as f64)).sqrt() as f32;
            let mut actual = -1.0f32;
            assert_eq!(unsafe { scout_rms_f32(samples.as_ptr(), len as u32, &mut actual) }, 0);
            assert!(
                (actual - expected).abs() <= 1e-6,
                "rms len={len} actual={actual} expected={expected}"
            );
        }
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

    #[test]
    fn i8_block_scoring_matches_scalar_oracle_across_dimensions_and_masks() {
        let mut rng = 0x18_5C00_7E57_9999u64;
        for &dim in &[1usize, 3, 4, 7, 8, 15, 16, 17, 31, 32, 33, 63, 64, 255, 256, 257, 768] {
            let count = 37usize;
            let mut q = std::vec::Vec::with_capacity(dim);
            for j in 0..dim {
                // Include -128 and 127 extremes explicitly to verify no i16 saturation/overflow.
                let v = if j == 0 { -128i8 } else if j == 1 { 127i8 } else { ((next_f32(&mut rng) * 127.0) as i32).clamp(-128, 127) as i8 };
                q.push(v);
            }
            let q_scale = 0.0125f32;
            let mut vectors = std::vec::Vec::with_capacity(count * dim);
            let mut scales = std::vec::Vec::with_capacity(count);
            for r in 0..count {
                for j in 0..dim {
                    let v = if r == 0 && j < 2 { -128i8 } else { ((next_f32(&mut rng) * 127.0) as i32).clamp(-128, 127) as i8 };
                    vectors.push(v);
                }
                scales.push(0.005f32 + (r as f32) * 0.001f32);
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
                scout_score_block_i8(q.as_ptr(), q_scale, vectors.as_ptr(), scales.as_ptr(), core::ptr::null(), core::ptr::null(), 0, count as u32, dim as u32, out_unmasked.as_mut_ptr())
            }, 0);
            assert_eq!(unsafe {
                scout_score_block_i8(q.as_ptr(), q_scale, vectors.as_ptr(), scales.as_ptr(), docs.as_ptr(), allowed.as_ptr(), doc_count as u32, count as u32, dim as u32, out_masked.as_mut_ptr())
            }, 0);

            for i in 0..count {
                let row = &vectors[i * dim..(i + 1) * dim];
                let expected_dot: i32 = q.iter().zip(row.iter()).map(|(&a, &b)| (a as i32) * (b as i32)).sum();
                let expected = (expected_dot as f32) * q_scale * scales[i];
                assert_eq!(out_unmasked[i].to_bits(), expected.to_bits(), "dim={dim} row={i} actual={} expected={}", out_unmasked[i], expected);

                let mut single = 0.0f32;
                assert_eq!(unsafe {
                    scout_score_block_i8(q.as_ptr(), q_scale, row.as_ptr(), &scales[i], core::ptr::null(), core::ptr::null(), 0, 1, dim as u32, &mut single)
                }, 0);
                assert_eq!(out_unmasked[i].to_bits(), single.to_bits(), "dim={dim} row={i} batch vs single bit mismatch");

                let d = docs[i];
                let row_allowed = d >= 0 && (d as usize) < doc_count && allowed[d as usize] != 0;
                if row_allowed {
                    assert_eq!(out_masked[i].to_bits(), out_unmasked[i].to_bits());
                } else {
                    assert_eq!(out_masked[i], f32::NEG_INFINITY);
                }
            }
        }
    }

    #[test]
    fn i8_invalid_arguments_and_tiers_agree() {
        let q = [1i8; 4];
        let v = [1i8; 4];
        let scales = [1.0f32; 1];
        let docs = [0i32; 1];
        let allowed = [1u8; 1];
        let mut out = [42.0f32; 1];

        assert_eq!(unsafe { scout_score_block_i8(q.as_ptr(), 1.0, v.as_ptr(), scales.as_ptr(), docs.as_ptr(), core::ptr::null(), 1, 1, 4, out.as_mut_ptr()) }, 1);
        assert_eq!(unsafe { scout_score_block_i8(q.as_ptr(), 1.0, v.as_ptr(), scales.as_ptr(), core::ptr::null(), allowed.as_ptr(), 1, 1, 4, out.as_mut_ptr()) }, 1);
        assert_eq!(unsafe { scout_score_block_i8(core::ptr::null(), 1.0, v.as_ptr(), scales.as_ptr(), core::ptr::null(), core::ptr::null(), 0, 1, 4, out.as_mut_ptr()) }, 1);
        assert_eq!(unsafe { scout_score_block_i8(q.as_ptr(), 1.0, core::ptr::null(), scales.as_ptr(), core::ptr::null(), core::ptr::null(), 0, 1, 4, out.as_mut_ptr()) }, 1);
        assert_eq!(unsafe { scout_score_block_i8(q.as_ptr(), 1.0, v.as_ptr(), core::ptr::null(), core::ptr::null(), core::ptr::null(), 0, 1, 4, out.as_mut_ptr()) }, 1);
        assert_eq!(unsafe { scout_score_block_i8(q.as_ptr(), 1.0, v.as_ptr(), scales.as_ptr(), core::ptr::null(), core::ptr::null(), 0, 1, 4, core::ptr::null_mut()) }, 1);
        assert_eq!(out[0], 42.0f32);
        assert_eq!(unsafe { scout_score_block_i8(core::ptr::null(), 1.0, core::ptr::null(), core::ptr::null(), core::ptr::null(), core::ptr::null(), 0, 0, 256, core::ptr::null_mut()) }, 0);

        let docs2 = [0i32, 1, -1, 5];
        let allowed2 = [1u8, 0];
        let mut out2 = [99.0f32; 4];
        assert_eq!(unsafe { scout_score_block_i8(core::ptr::null(), 1.0, core::ptr::null(), core::ptr::null(), docs2.as_ptr(), allowed2.as_ptr(), 2, 4, 0, out2.as_mut_ptr()) }, 0);
        assert_eq!(out2, [0.0, f32::NEG_INFINITY, f32::NEG_INFINITY, f32::NEG_INFINITY]);

        #[cfg(target_arch = "x86_64")]
        {
            let mut rng = 0xD00D_1818_BEEFu64;
            let dim = 256usize;
            let count = 19usize;
            let q256: std::vec::Vec<i8> = (0..dim).map(|_| ((next_f32(&mut rng) * 127.0) as i32).clamp(-128, 127) as i8).collect();
            let v256: std::vec::Vec<i8> = (0..count * dim).map(|_| ((next_f32(&mut rng) * 127.0) as i32).clamp(-128, 127) as i8).collect();
            let s256: std::vec::Vec<f32> = (0..count).map(|i| 0.01f32 + (i as f32) * 0.002f32).collect();
            let mut scalar_out = std::vec![0.0f32; count];
            let mut sse2_out = std::vec![0.0f32; count];
            unsafe {
                score_block_i8_scalar(q256.as_ptr(), 0.02f32, v256.as_ptr(), s256.as_ptr(), core::ptr::null(), core::ptr::null(), 0, count, dim, scalar_out.as_mut_ptr());
                score_block_i8_sse2(q256.as_ptr(), 0.02f32, v256.as_ptr(), s256.as_ptr(), core::ptr::null(), core::ptr::null(), 0, count, dim, sse2_out.as_mut_ptr());
            }
            for i in 0..count {
                assert_eq!(scalar_out[i].to_bits(), sse2_out[i].to_bits());
            }
            if simd_level() >= LEVEL_AVX2 {
                let mut avx2_out = std::vec![0.0f32; count];
                unsafe { score_block_i8_avx2(q256.as_ptr(), 0.02f32, v256.as_ptr(), s256.as_ptr(), core::ptr::null(), core::ptr::null(), 0, count, dim, avx2_out.as_mut_ptr()); }
                for i in 0..count {
                    assert_eq!(scalar_out[i].to_bits(), avx2_out[i].to_bits());
                }
            }
        }
    }

    #[test]
    #[ignore]
    fn bench_simd_kernels() {
        use std::time::Instant;
        let mut rng = 0xBEEF_CAFE_1234_5678u64;
        let dim = 256usize;
        let count = 24576usize;
        let iters = 80usize;

        let q_f32 = make_unit(dim, &mut rng);
        let mut v_f32 = std::vec::Vec::with_capacity(count * dim);
        for _ in 0..count {
            v_f32.extend_from_slice(&make_unit(dim, &mut rng));
        }
        let mut out_f32 = std::vec![0.0f32; count];

        let q_i8: std::vec::Vec<i8> = (0..dim).map(|_| ((next_f32(&mut rng) * 127.0) as i32).clamp(-128, 127) as i8).collect();
        let v_i8: std::vec::Vec<i8> = (0..count * dim).map(|_| ((next_f32(&mut rng) * 127.0) as i32).clamp(-128, 127) as i8).collect();
        let scales: std::vec::Vec<f32> = (0..count).map(|i| 0.005f32 + (i as f32) * 1e-6).collect();
        let mut out_i8 = std::vec![0.0f32; count];

        let docs: std::vec::Vec<i32> = (0..count).map(|i| (i % 1024) as i32).collect();
        let allowed: std::vec::Vec<u8> = (0..1024).map(|d| if d % 4 == 0 { 0 } else { 1 }).collect();

        // Warmup
        for _ in 0..5 {
            unsafe {
                scout_score_block_f32(v_f32.as_ptr(), q_f32.as_ptr(), count as u32, dim as u32, core::ptr::null(), core::ptr::null(), 0, out_f32.as_mut_ptr());
                scout_score_block_i8(q_i8.as_ptr(), 0.01f32, v_i8.as_ptr(), scales.as_ptr(), core::ptr::null(), core::ptr::null(), 0, count as u32, dim as u32, out_i8.as_mut_ptr());
            }
        }

        let t0 = Instant::now();
        for _ in 0..iters {
            unsafe {
                scout_score_block_f32(v_f32.as_ptr(), q_f32.as_ptr(), count as u32, dim as u32, core::ptr::null(), core::ptr::null(), 0, out_f32.as_mut_ptr());
            }
            core::hint::black_box(&out_f32);
        }
        let f32_unmasked_ms = t0.elapsed().as_secs_f64() * 1000.0 / (iters as f64);

        let t1 = Instant::now();
        for _ in 0..iters {
            unsafe {
                scout_score_block_f32(v_f32.as_ptr(), q_f32.as_ptr(), count as u32, dim as u32, docs.as_ptr(), allowed.as_ptr(), 1024, out_f32.as_mut_ptr());
            }
            core::hint::black_box(&out_f32);
        }
        let f32_masked_ms = t1.elapsed().as_secs_f64() * 1000.0 / (iters as f64);

        let t2 = Instant::now();
        for _ in 0..iters {
            unsafe {
                scout_score_block_i8(q_i8.as_ptr(), 0.01f32, v_i8.as_ptr(), scales.as_ptr(), core::ptr::null(), core::ptr::null(), 0, count as u32, dim as u32, out_i8.as_mut_ptr());
            }
            core::hint::black_box(&out_i8);
        }
        let i8_unmasked_ms = t2.elapsed().as_secs_f64() * 1000.0 / (iters as f64);

        let t3 = Instant::now();
        for _ in 0..iters {
            unsafe {
                scout_score_block_i8(q_i8.as_ptr(), 0.01f32, v_i8.as_ptr(), scales.as_ptr(), docs.as_ptr(), allowed.as_ptr(), 1024, count as u32, dim as u32, out_i8.as_mut_ptr());
            }
            core::hint::black_box(&out_i8);
        }
        let i8_masked_ms = t3.elapsed().as_secs_f64() * 1000.0 / (iters as f64);

        // XXH3-128 1 MiB benchmark
        let hash_buf: std::vec::Vec<u8> = (0..(1024 * 1024)).map(|i| (i % 251) as u8).collect();
        let mut out_hash = [0u8; 16];
        let hash_iters = 200usize;
        let t4 = Instant::now();
        for _ in 0..hash_iters {
            unsafe { crate::hashing::scout_xxh3_128_hash(hash_buf.as_ptr(), hash_buf.len(), out_hash.as_mut_ptr()); }
            core::hint::black_box(&out_hash);
        }
        let xxh3_1m_us = t4.elapsed().as_secs_f64() * 1_000_000.0 / (hash_iters as f64);
        let xxh3_gbps = (1.0 / (xxh3_1m_us / 1_000_000.0)) / 1024.0;

        let f32_gbps = ((count * dim * 4) as f64 / 1e9) / (f32_unmasked_ms / 1000.0);
        let i8_gbps = ((count * dim) as f64 / 1e9) / (i8_unmasked_ms / 1000.0);

        std::println!(
            "BENCH tier={} | f32_unmasked={:.3}ms ({:.1} GB/s) | f32_masked={:.3}ms | i8_unmasked={:.3}ms ({:.1} GB/s) | i8_masked={:.3}ms | xxh3_1MiB={:.1}us ({:.2} GB/s)",
            simd_level(),
            f32_unmasked_ms, f32_gbps,
            f32_masked_ms,
            i8_unmasked_ms, i8_gbps,
            i8_masked_ms,
            xxh3_1m_us, xxh3_gbps
        );
    }
}
