//! `#![no_std]` SIMD XXH3-128 non-cryptographic hashing kernel.
//! Zero allocations, zero CRT dependencies, runtime CPUID dispatch via `scoring::simd_level()`.

use crate::scoring::{simd_level, LEVEL_AVX2, LEVEL_SSE2};

const XXH_PRIME32_1: u64 = 0x9E3779B1;
const XXH_PRIME32_2: u64 = 0x85EBCA77;
const XXH_PRIME32_3: u64 = 0xC2B2AE3D;
const XXH_PRIME64_1: u64 = 0x9E3779B185EBCA87;
const XXH_PRIME64_2: u64 = 0xC2B2AE3D27D4EB4F;
const XXH_PRIME64_3: u64 = 0x165667B19E3779F9;
const XXH_PRIME64_4: u64 = 0x85EBCA77C2B2AE63;
const XXH_PRIME64_5: u64 = 0x27D4EB2F165667C5;
const XXH_PRIME_MX1: u64 = 0x165667919E3779F9;
const XXH_PRIME_MX2: u64 = 0x9FB21C651E98DF25;

const XXH3_SECRET: [u8; 192] = [
    0xb8, 0xfe, 0x6c, 0x39, 0x23, 0xa4, 0x4b, 0xbe, 0x7c, 0x01, 0x81, 0x2c, 0xf7, 0x21, 0xad, 0x1c,
    0xde, 0xd4, 0x6d, 0xe9, 0x83, 0x90, 0x97, 0xdb, 0x72, 0x40, 0xa4, 0xa4, 0xb7, 0xb3, 0x67, 0x1f,
    0xcb, 0x79, 0xe6, 0x4e, 0xcc, 0xc0, 0xe5, 0x78, 0x82, 0x5a, 0xd0, 0x7d, 0xcc, 0xff, 0x72, 0x21,
    0xb8, 0x08, 0x46, 0x74, 0xf7, 0x43, 0x24, 0x8e, 0xe0, 0x35, 0x90, 0xe6, 0x81, 0x3a, 0x26, 0x4c,
    0x3c, 0x28, 0x52, 0xbb, 0x91, 0xc3, 0x00, 0xcb, 0x88, 0xd0, 0x65, 0x8b, 0x1b, 0x53, 0x2e, 0xa3,
    0x71, 0x64, 0x48, 0x97, 0xa2, 0x0d, 0xf9, 0x4e, 0x38, 0x19, 0xef, 0x46, 0xa9, 0xde, 0xac, 0xd8,
    0xa8, 0xfa, 0x76, 0x3f, 0xe3, 0x9c, 0x34, 0x3f, 0xf9, 0xdc, 0xbb, 0xc7, 0xc7, 0x0b, 0x4f, 0x1d,
    0x8a, 0x51, 0xe0, 0x4b, 0xcd, 0xb4, 0x59, 0x31, 0xc8, 0x9f, 0x7e, 0xc9, 0xd9, 0x78, 0x73, 0x64,
    0xea, 0xc5, 0xac, 0x83, 0x34, 0xd3, 0xeb, 0xc3, 0xc5, 0x81, 0xa0, 0xff, 0xfa, 0x13, 0x63, 0xeb,
    0x17, 0x0d, 0xdd, 0x51, 0xb7, 0xf0, 0xda, 0x49, 0xd3, 0x16, 0x55, 0x26, 0x29, 0xd4, 0x68, 0x9e,
    0x2b, 0x16, 0xbe, 0x58, 0x7d, 0x47, 0xa1, 0xfc, 0x8f, 0xf8, 0xb8, 0xd1, 0x7a, 0xd0, 0x31, 0xce,
    0x45, 0xcb, 0x3a, 0x8f, 0x95, 0x16, 0x04, 0x28, 0xaf, 0xd7, 0xfb, 0xca, 0xbb, 0x4b, 0x40, 0x7e,
];

#[inline(always)]
fn read_le32(slice: &[u8], offset: usize) -> u32 {
    u32::from_le_bytes([slice[offset], slice[offset + 1], slice[offset + 2], slice[offset + 3]])
}

#[inline(always)]
fn read_le64(slice: &[u8], offset: usize) -> u64 {
    u64::from_le_bytes([
        slice[offset], slice[offset + 1], slice[offset + 2], slice[offset + 3],
        slice[offset + 4], slice[offset + 5], slice[offset + 6], slice[offset + 7],
    ])
}

#[inline(always)]
fn xxh3_avalanche(mut x: u64) -> u64 {
    x ^= x >> 37;
    x = x.wrapping_mul(XXH_PRIME_MX1);
    x ^= x >> 32;
    x
}

#[inline(always)]
fn xxh64_avalanche(mut x: u64) -> u64 {
    x ^= x >> 33;
    x = x.wrapping_mul(XXH_PRIME64_2);
    x ^= x >> 29;
    x = x.wrapping_mul(XXH_PRIME64_3);
    x ^= x >> 32;
    x
}

#[inline(always)]
fn xxh3_mix16b(input: &[u8], input_off: usize, secret_off: usize, seed: u64) -> u64 {
    let i0 = read_le64(input, input_off);
    let i1 = read_le64(input, input_off + 8);
    let s0 = read_le64(&XXH3_SECRET, secret_off);
    let s1 = read_le64(&XXH3_SECRET, secret_off + 8);
    let mul = (u128::from(i0 ^ s0.wrapping_add(seed))).wrapping_mul(u128::from(i1 ^ s1.wrapping_sub(seed)));
    (mul as u64) ^ ((mul >> 64) as u64)
}

#[inline(always)]
fn xxh3_mix32b(acc: &mut [u64; 2], input: &[u8], off1: usize, off2: usize, sec_off: usize, seed: u64) {
    let i1_0 = read_le64(input, off1);
    let i1_1 = read_le64(input, off1 + 8);
    let i2_0 = read_le64(input, off2);
    let i2_1 = read_le64(input, off2 + 8);
    acc[0] = acc[0].wrapping_add(xxh3_mix16b(input, off1, sec_off, seed));
    acc[1] = acc[1].wrapping_add(xxh3_mix16b(input, off2, sec_off + 16, seed));
    acc[0] ^= i2_0.wrapping_add(i2_1);
    acc[1] ^= i1_0.wrapping_add(i1_1);
}

#[inline(always)]
fn xxh3_finalize_medium(acc: [u64; 2], len: u64) -> (u64, u64) {
    let low = acc[0].wrapping_add(acc[1]);
    let high = acc[0]
        .wrapping_mul(XXH_PRIME64_1)
        .wrapping_add(acc[1].wrapping_mul(XXH_PRIME64_4))
        .wrapping_add(len.wrapping_mul(XXH_PRIME64_2));
    (xxh3_avalanche(low), xxh3_avalanche(high).wrapping_neg())
}

fn xxh3_128_0() -> (u64, u64) {
    let s0 = read_le64(&XXH3_SECRET, 64);
    let s1 = read_le64(&XXH3_SECRET, 72);
    let s2 = read_le64(&XXH3_SECRET, 80);
    let s3 = read_le64(&XXH3_SECRET, 88);
    (xxh64_avalanche(s0 ^ s1), xxh64_avalanche(s2 ^ s3))
}

fn xxh3_128_1to3(input: &[u8]) -> (u64, u64) {
    let c1 = input[0] as u32;
    let c2 = input[input.len() >> 1] as u32;
    let c3 = input[input.len() - 1] as u32;
    let combined = c3 | ((input.len() as u32) << 8) | (c1 << 16) | (c2 << 24);
    let s0 = read_le32(&XXH3_SECRET, 0);
    let s1 = read_le32(&XXH3_SECRET, 4);
    let s2 = read_le32(&XXH3_SECRET, 8);
    let s3 = read_le32(&XXH3_SECRET, 12);
    let low = u64::from(s0 ^ s1) ^ u64::from(combined);
    let high = u64::from(s2 ^ s3) ^ u64::from(combined.swap_bytes().rotate_left(13));
    (xxh64_avalanche(low), xxh64_avalanche(high))
}

fn xxh3_128_4to8(input: &[u8]) -> (u64, u64) {
    let first = read_le32(input, 0) as u64;
    let last = read_le32(input, input.len() - 4) as u64;
    let combined = first | (last << 32);
    let s0 = read_le64(&XXH3_SECRET, 16);
    let s1 = read_le64(&XXH3_SECRET, 24);
    let lhs = (s0 ^ s1) ^ combined;
    let rhs = XXH_PRIME64_1.wrapping_add((input.len() as u64) << 2);
    let mul = u128::from(lhs).wrapping_mul(u128::from(rhs));
    let mut high = (mul >> 64) as u64;
    let mut low = mul as u64;
    high = high.wrapping_add(low << 1);
    low ^= high >> 3;
    low ^= low >> 35;
    low = low.wrapping_mul(XXH_PRIME_MX2);
    low ^= low >> 28;
    high = xxh3_avalanche(high);
    (low, high)
}

fn xxh3_128_9to16(input: &[u8]) -> (u64, u64) {
    let first = read_le64(input, 0);
    let last = read_le64(input, input.len() - 8);
    let s0 = read_le64(&XXH3_SECRET, 32);
    let s1 = read_le64(&XXH3_SECRET, 40);
    let s2 = read_le64(&XXH3_SECRET, 48);
    let s3 = read_le64(&XXH3_SECRET, 56);
    let val1 = (s0 ^ s1) ^ first ^ last;
    let val2 = (s2 ^ s3) ^ last;
    let mul = u128::from(val1).wrapping_mul(u128::from(XXH_PRIME64_1));
    let low = (mul as u64).wrapping_add(((input.len() - 1) as u64) << 54);
    let high = ((mul >> 64) as u64)
        .wrapping_add((val2 >> 32) << 32)
        .wrapping_add((val2 as u32 as u64).wrapping_mul(XXH_PRIME32_2));
    let low = low ^ high.swap_bytes();
    let combined = u128::from(low) | (u128::from(high) << 64);
    let q = combined.wrapping_mul(u128::from(XXH_PRIME64_2));
    (xxh3_avalanche(q as u64), xxh3_avalanche((q >> 64) as u64))
}

fn xxh3_128_17to128(input: &[u8]) -> (u64, u64) {
    let len = input.len();
    let mut acc = [(len as u64).wrapping_mul(XXH_PRIME64_1), 0u64];
    if len > 32 {
        if len > 64 {
            if len > 96 {
                xxh3_mix32b(&mut acc, input, 48, len - 64, 96, 0);
            }
            xxh3_mix32b(&mut acc, input, 32, len - 48, 64, 0);
        }
        xxh3_mix32b(&mut acc, input, 16, len - 32, 32, 0);
    }
    xxh3_mix32b(&mut acc, input, 0, len - 16, 0, 0);
    xxh3_finalize_medium(acc, len as u64)
}

fn xxh3_128_129to240(input: &[u8]) -> (u64, u64) {
    let len = input.len();
    let mut acc = [(len as u64).wrapping_mul(XXH_PRIME64_1), 0u64];
    let mut i = 0usize;
    while i < 4 {
        xxh3_mix32b(&mut acc, input, i * 32, i * 32 + 16, i * 32, 0);
        i += 1;
    }
    acc[0] = xxh3_avalanche(acc[0]);
    acc[1] = xxh3_avalanche(acc[1]);
    let nb_rounds = len / 32;
    let mut j = 4usize;
    while j < nb_rounds {
        xxh3_mix32b(&mut acc, input, j * 32, j * 32 + 16, (j - 4) * 32 + 3, 0);
        j += 1;
    }
    xxh3_mix32b(&mut acc, input, len - 16, len - 32, 103, 0);
    xxh3_finalize_medium(acc, len as u64)
}

#[inline(always)]
fn xxh3_accumulate_512_scalar(acc: &mut [u64; 8], stripe: &[u8], secret: &[u8]) {
    let mut i = 0usize;
    while i < 8 {
        let data_val = read_le64(stripe, i * 8);
        let data_key = data_val ^ read_le64(secret, i * 8);
        acc[i ^ 1] = acc[i ^ 1].wrapping_add(data_val);
        acc[i] = acc[i].wrapping_add((data_key as u32 as u64).wrapping_mul(data_key >> 32));
        i += 1;
    }
}

#[cfg(target_arch = "x86_64")]
#[target_feature(enable = "sse2")]
unsafe fn xxh3_accumulate_512_sse2(acc: &mut [u64; 8], stripe: &[u8], secret: &[u8]) {
    use core::arch::x86_64::*;
    let acc_ptr = acc.as_mut_ptr().cast::<__m128i>();
    let stripe_ptr = stripe.as_ptr().cast::<__m128i>();
    let secret_ptr = secret.as_ptr().cast::<__m128i>();
    let mut i = 0usize;
    while i < 4 {
        unsafe {
            let mut a = _mm_loadu_si128(acc_ptr.add(i));
            let s = _mm_loadu_si128(stripe_ptr.add(i));
            let k = _mm_loadu_si128(secret_ptr.add(i));
            let v = _mm_xor_si128(s, k);
            let s_swap = _mm_shuffle_epi32::<0b01_00_11_10>(s);
            a = _mm_add_epi64(a, s_swap);
            let v_hi = _mm_srli_epi64::<32>(v);
            let prod = _mm_mul_epu32(v, v_hi);
            a = _mm_add_epi64(a, prod);
            _mm_storeu_si128(acc_ptr.add(i), a);
        }
        i += 1;
    }
}

#[cfg(target_arch = "x86_64")]
#[target_feature(enable = "avx2")]
unsafe fn xxh3_accumulate_512_avx2(acc: &mut [u64; 8], stripe: &[u8], secret: &[u8]) {
    use core::arch::x86_64::*;
    let acc_ptr = acc.as_mut_ptr().cast::<__m256i>();
    let stripe_ptr = stripe.as_ptr().cast::<__m256i>();
    let secret_ptr = secret.as_ptr().cast::<__m256i>();
    let mut i = 0usize;
    while i < 2 {
        unsafe {
            let mut a = _mm256_loadu_si256(acc_ptr.add(i));
            let s = _mm256_loadu_si256(stripe_ptr.add(i));
            let k = _mm256_loadu_si256(secret_ptr.add(i));
            let v = _mm256_xor_si256(s, k);
            let s_swap = _mm256_shuffle_epi32::<0b01_00_11_10>(s);
            a = _mm256_add_epi64(a, s_swap);
            let v_hi = _mm256_srli_epi64::<32>(v);
            let prod = _mm256_mul_epu32(v, v_hi);
            a = _mm256_add_epi64(a, prod);
            _mm256_storeu_si256(acc_ptr.add(i), a);
        }
        i += 1;
    }
}

#[inline(always)]
fn xxh3_scramble_acc(acc: &mut [u64; 8]) {
    let mut i = 0usize;
    while i < 8 {
        let key64 = read_le64(&XXH3_SECRET, 128 + i * 8);
        let mut a = acc[i];
        a ^= a >> 47;
        a ^= key64;
        a = a.wrapping_mul(XXH_PRIME32_1);
        acc[i] = a;
        i += 1;
    }
}

#[inline(always)]
fn xxh3_merge_accs(acc: &[u64; 8], secret_off: usize, init: u64) -> u64 {
    let mut result = init;
    let mut i = 0usize;
    while i < 4 {
        let sa = read_le64(&XXH3_SECRET, secret_off + i * 16);
        let sb = read_le64(&XXH3_SECRET, secret_off + i * 16 + 8);
        let mul = u128::from(acc[i * 2] ^ sa).wrapping_mul(u128::from(acc[i * 2 + 1] ^ sb));
        result = result.wrapping_add((mul as u64) ^ ((mul >> 64) as u64));
        i += 1;
    }
    xxh3_avalanche(result)
}

fn xxh3_128_long(input: &[u8], level: u8) -> (u64, u64) {
    let mut acc: [u64; 8] = [
        XXH_PRIME32_3, XXH_PRIME64_1, XXH_PRIME64_2, XXH_PRIME64_3,
        XXH_PRIME64_4, XXH_PRIME32_2, XXH_PRIME64_5, XXH_PRIME32_1,
    ];
    let nb_stripes_per_block = (XXH3_SECRET.len() - 64) / 8; // 16
    let block_len = 64 * nb_stripes_per_block; // 1024
    let nb_blocks = (input.len() - 1) / block_len;

    let mut b = 0usize;
    while b < nb_blocks {
        let block_start = b * block_len;
        let mut n = 0usize;
        while n < nb_stripes_per_block {
            let stripe = &input[block_start + n * 64..block_start + (n + 1) * 64];
            let sec = &XXH3_SECRET[n * 8..n * 8 + 64];
            #[cfg(target_arch = "x86_64")]
            {
                if level >= LEVEL_AVX2 {
                    unsafe { xxh3_accumulate_512_avx2(&mut acc, stripe, sec); }
                } else if level >= LEVEL_SSE2 {
                    unsafe { xxh3_accumulate_512_sse2(&mut acc, stripe, sec); }
                } else {
                    xxh3_accumulate_512_scalar(&mut acc, stripe, sec);
                }
            }
            #[cfg(not(target_arch = "x86_64"))]
            {
                let _ = level;
                xxh3_accumulate_512_scalar(&mut acc, stripe, sec);
            }
            n += 1;
        }
        xxh3_scramble_acc(&mut acc);
        b += 1;
    }

    let last_block_start = nb_blocks * block_len;
    let last_block_len = input.len() - last_block_start;
    let nb_stripes = (last_block_len - 1) / 64;
    let mut n = 0usize;
    while n < nb_stripes {
        let stripe = &input[last_block_start + n * 64..last_block_start + (n + 1) * 64];
        let sec = &XXH3_SECRET[n * 8..n * 8 + 64];
        #[cfg(target_arch = "x86_64")]
        {
            if level >= LEVEL_AVX2 {
                unsafe { xxh3_accumulate_512_avx2(&mut acc, stripe, sec); }
            } else if level >= LEVEL_SSE2 {
                unsafe { xxh3_accumulate_512_sse2(&mut acc, stripe, sec); }
            } else {
                xxh3_accumulate_512_scalar(&mut acc, stripe, sec);
            }
        }
        #[cfg(not(target_arch = "x86_64"))]
        xxh3_accumulate_512_scalar(&mut acc, stripe, sec);
        n += 1;
    }

    let last_stripe = &input[input.len() - 64..];
    let last_sec = &XXH3_SECRET[XXH3_SECRET.len() - 71..XXH3_SECRET.len() - 7];
    #[cfg(target_arch = "x86_64")]
    {
        if level >= LEVEL_AVX2 {
            unsafe { xxh3_accumulate_512_avx2(&mut acc, last_stripe, last_sec); }
        } else if level >= LEVEL_SSE2 {
            unsafe { xxh3_accumulate_512_sse2(&mut acc, last_stripe, last_sec); }
        } else {
            xxh3_accumulate_512_scalar(&mut acc, last_stripe, last_sec);
        }
    }
    #[cfg(not(target_arch = "x86_64"))]
    xxh3_accumulate_512_scalar(&mut acc, last_stripe, last_sec);

    let len64 = input.len() as u64;
    let low = xxh3_merge_accs(&acc, 11, len64.wrapping_mul(XXH_PRIME64_1));
    let high = xxh3_merge_accs(&acc, XXH3_SECRET.len() - 75, !(len64.wrapping_mul(XXH_PRIME64_2)));
    (low, high)
}

pub fn xxh3_128_with_level(input: &[u8], level: u8) -> (u64, u64) {
    match input.len() {
        0 => xxh3_128_0(),
        1..=3 => xxh3_128_1to3(input),
        4..=8 => xxh3_128_4to8(input),
        9..=16 => xxh3_128_9to16(input),
        17..=128 => xxh3_128_17to128(input),
        129..=240 => xxh3_128_129to240(input),
        _ => xxh3_128_long(input, level),
    }
}

/// Computes XXH3-128 over `data[..len]` into `out_16[..16]` (low64 LE followed by high64 LE).
/// Returns 0 on success, 1 on invalid pointer arguments.
/// # Safety
/// `out_16` must be valid for 16 writable bytes. When `len > 0`, `data` must be valid for `len` readable bytes.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn scout_xxh3_128_hash(data: *const u8, len: usize, out_16: *mut u8) -> i32 {
    if out_16.is_null() || (len > 0 && data.is_null()) {
        return 1;
    }
    let slice = if len == 0 { &[] } else { unsafe { core::slice::from_raw_parts(data, len) } };
    let (low, high) = xxh3_128_with_level(slice, simd_level());
    let lo = low.to_le_bytes();
    let hi = high.to_le_bytes();
    let mut i = 0usize;
    while i < 8 {
        unsafe {
            out_16.add(i).write(lo[i]);
            out_16.add(8 + i).write(hi[i]);
        }
        i += 1;
    }
    0
}

#[cfg(test)]
mod tests {
    use super::*;

    fn pattern_251(len: usize) -> std::vec::Vec<u8> {
        (0..len).map(|i| (i % 251) as u8).collect()
    }

    #[test]
    fn xxh3_128_official_vectors_and_simd_parity() {
        let to_u128 = |pair: (u64, u64)| (u128::from(pair.1) << 64) | u128::from(pair.0);
        assert_eq!(to_u128(xxh3_128_with_level(b"", 0)), 0x99aa_06d3_0147_98d8_6001_c324_468d_497f);
        assert_eq!(to_u128(xxh3_128_with_level(b"abc", 0)), 0x06b0_5ab6_733a_6185_78af_5f94_892f_3950);

        let cases: &[(usize, u128)] = &[
            (1, 0xa6cd_5e93_9200_0f6a_c44b_dff4_074e_ecdb),
            (3, 0xe3b5_5f57_945a_17cf_5f42_99fc_161c_9cbb),
            (4, 0xeb70_bf5f_c779_e9e6_a611_1d53_e80a_3db5),
            (8, 0xe1e4_432a_6221_7fe4_cfd5_0c61_c8bb_98c1),
            (9, 0x16c7_69d8_3e4a_ebce_9079_3197_9dca_3746),
            (16, 0x7295_0631_8276_07e2_8428_12cc_870d_cae2),
            (17, 0x685b_c458_b37d_057f_c06e_233d_f772_9217),
            (128, 0x1479_2fc3_af88_dc6c_0532_1a0b_64d6_7b41),
            (129, 0xdd5e_74ac_6b45_f54e_bc30_b633_82b0_9a3b),
            (240, 0x65b5_be86_da55_40e7_c92b_68e1_6f83_bbb6),
            (241, 0x1da1_cb61_bcb8_a2a1_02e8_cd95_421c_6d02),
            (1024, 0xd0ac_1f7b_93bf_57b9_e5d7_8baf_a45b_2aa5),
            (10240, 0x4f63_75cc_a7ec_e1e1_bcd6_3266_df6e_2244),
        ];
        for &(len, expected) in cases {
            let buf = pattern_251(len);
            assert_eq!(to_u128(xxh3_128_with_level(&buf, 0)), expected, "scalar XXH3-128 mismatch len={len}");
            assert_eq!(to_u128(xxh3_128_with_level(&buf, LEVEL_SSE2)), expected, "SSE2 XXH3-128 mismatch len={len}");
            assert_eq!(to_u128(xxh3_128_with_level(&buf, simd_level())), expected, "AVX2 XXH3-128 mismatch len={len}");
        }
    }
}
