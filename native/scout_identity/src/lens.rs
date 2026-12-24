//! Portable x64 `#![no_std]` fixed-point liquid glass refraction & chromatic dispersion kernel.
//! Zero allocations, zero CRT dependencies (`/NOENTRY /NODEFAULTLIB`), no `target-cpu=native` lock-in.

use core::slice;

#[inline(always)]
fn sqrt_f64(x: f64) -> f64 {
    if !(x > 0.0) {
        return 0.0;
    }
    #[cfg(target_arch = "x86_64")]
    {
        // SSE2 is architectural baseline on x86_64; emits hardware `sqrtsd` with zero CRT call.
        use core::arch::x86_64::{_mm_cvtsd_f64, _mm_set_sd, _mm_setzero_pd, _mm_sqrt_sd};
        unsafe { _mm_cvtsd_f64(_mm_sqrt_sd(_mm_setzero_pd(), _mm_set_sd(x))) }
    }
    #[cfg(not(target_arch = "x86_64"))]
    {
        // Portable Newton-Raphson fallback for non-x86_64 targets.
        let mut g = f64::from_bits((x.to_bits() >> 1) + (0x3ff0_0000_0000_0000u64 >> 1));
        let mut iter = 0;
        while iter < 6 {
            g = 0.5 * (g + x / g);
            iter += 1;
        }
        g
    }
}

#[inline(always)]
fn ceil_non_negative_usize(x: f64) -> usize {
    if !(x > 0.0) {
        return 0;
    }
    let trunc = x as usize;
    if (trunc as f64) < x {
        trunc + 1
    } else {
        trunc
    }
}

#[inline(always)]
fn mix(a: u32, b: u32, t: u32) -> u32 {
    let rb = (((a & 0x00ff_00ff) * (16 - t) + (b & 0x00ff_00ff) * t) >> 4) & 0x00ff_00ff;
    let g = (((a & 0x0000_ff00) * (16 - t) + (b & 0x0000_ff00) * t) >> 4) & 0x0000_ff00;
    rb | g
}

#[inline(always)]
fn apply_highlight_tint(c: u32) -> u32 {
    let l = ((c >> 16) & 255) + 2 * ((c >> 8) & 255) + (c & 255);
    if l > 560 {
        mix(c, 0, (l - 560) / 80)
    } else {
        c
    }
}

/// Generates a packed Q4 subpixel refraction displacement map for a `w * h` BGRA surface.
///
/// # Safety
/// `dst` must point to a writable buffer of at least `w * h` `u32` elements when `w > 0 && h > 0`.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn scout_lens_warp14(_src: *const u32, dst: *mut u32, w: i32, h: i32, gain: f64) {
    if dst.is_null() || w <= 0 || h <= 0 {
        return;
    }
    let Some(len) = (w as usize).checked_mul(h as usize) else {
        return;
    };
    let out = unsafe { slice::from_raw_parts_mut(dst, len) };
    let r = (0.39 * h as f64).min(0.056 * w as f64);
    let clamped_gain = gain.clamp(0.0, 1.0);
    let max_i = (w - 1) * 16;
    let max_j = (h - 1) * 16;

    for y in 0..h {
        let row_base = (y as usize) * (w as usize);
        let dist_y = y.min(h - 1 - y) as f64;
        let v = (r - dist_y).max(0.0);
        let dir_y = if y < h / 2 { 1 } else { -1 };

        for x in 0..w {
            let dist_x = x.min(w - 1 - x) as f64;
            let u = (r - dist_x).max(0.0);
            let t = if r > 0.0 {
                (sqrt_f64(u * u + v * v) / r).min(1.0)
            } else {
                0.0
            };
            let k = 1.17 * clamped_gain * t * (1.65 - 0.65 * t);
            let dir_x = if x < w / 2 { 1 } else { -1 };
            let i = (x * 16 + dir_x * ((16.0 * u * k + 0.5) as i32)).clamp(0, max_i);
            let j = (y * 16 + dir_y * ((16.0 * v * k + 0.5) as i32)).clamp(0, max_j);
            out[row_base + x as usize] =
                ((((j / 16) * w + i / 16) as u32) << 8) | (((j % 16) as u32) << 4) | ((i % 16) as u32);
        }
    }
}

/// Fixed-point subpixel refraction pass with animated blend (`0..=16`) and chromatic dispersion.
///
/// # Safety
/// `source`, `output`, and `field` must point to valid buffers of at least `w * h` `u32` elements.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn scout_lens_render6(
    source: *const u32,
    output: *mut u32,
    field: *const u32,
    w: usize,
    h: usize,
    blend: i32,
    dispersion: i32,
) {
    if source.is_null() || output.is_null() || field.is_null() || w == 0 || h == 0 {
        return;
    }
    let Some(len) = w.checked_mul(h) else {
        return;
    };
    let src = unsafe { slice::from_raw_parts(source, len) };
    let dst = unsafe { slice::from_raw_parts_mut(output, len) };
    let map = unsafe { slice::from_raw_parts(field, len) };
    let blend = blend.clamp(0, 16);
    let max_fx = ((w - 1) as i32) * 16;
    let max_fy = ((h - 1) as i32) * 16;

    for n in 0..len {
        let m = map[n] as usize;
        let mut i = m >> 8;
        if i >= len {
            dst[n] = apply_highlight_tint(src[n]);
            continue;
        }
        let mut c = src[i];
        if i != n || (m & 255) != 0 {
            let x = (n % w) as i32;
            let y = (n / w) as i32;
            let dx = ((i % w) as i32 - x) * 16 + (m & 15) as i32;
            let dy = ((i / w) as i32 - y) * 16 + ((m >> 4) & 15) as i32;
            let fx = (x * 16 + dx * (16 - blend) / 16).clamp(0, max_fx);
            let fy = (y * 16 + dy * (16 - blend) / 16).clamp(0, max_fy);
            i = (fy as usize / 16) * w + (fx as usize / 16);
            c = src[i];
            if i + w + 1 < len && (i % w) < w - 1 {
                let a = (fx & 15) as u32;
                c = mix(
                    mix(c, src[i + 1], a),
                    mix(src[i + w], src[i + w + 1], a),
                    (fy & 15) as u32,
                );
            }
            if dispersion > 0 {
                let ox = (dx * (16 - blend) / 16 / 96).clamp(-dispersion, dispersion);
                let oy = (dy * (16 - blend) / 16 / 96).clamp(-dispersion, dispersion);
                let off = oy * w as i32 + ox;
                let abs_ox = ox.unsigned_abs() as usize;
                let abs_off = off.unsigned_abs() as usize;
                if off != 0
                    && (i % w) >= abs_ox
                    && (i % w) + abs_ox < w
                    && i >= abs_off
                    && i + abs_off < len
                {
                    let plus = (i as isize + off as isize) as usize;
                    let minus = (i as isize - off as isize) as usize;
                    let rgb = (src[plus] & 0x00ff_0000) | (c & 0x0000_ff00) | (src[minus] & 255);
                    c = mix(c, rgb, 11);
                }
            }
        }
        dst[n] = apply_highlight_tint(c);
    }
}

/// Precomputes per-pixel chromatic channel offsets while the lens dimensions and DPI are steady.
///
/// # Safety
/// `field` and `out` must point to valid buffers of at least `w * h` elements.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn scout_lens_offsets7(
    field: *const u32,
    out: *mut i32,
    w: usize,
    h: usize,
    spread: i32,
) {
    if field.is_null() || out.is_null() || w == 0 || h == 0 {
        return;
    }
    let Some(len) = w.checked_mul(h) else {
        return;
    };
    let map = unsafe { slice::from_raw_parts(field, len) };
    let offsets = unsafe { slice::from_raw_parts_mut(out, len) };
    let spread = spread.max(0);

    for (n, &packed) in map.iter().enumerate() {
        let i = (packed >> 8) as usize;
        if i == n || i >= len {
            offsets[n] = 0;
            continue;
        }
        let x = i % w;
        let y = i / w;
        let dx = (x as i32 - (n % w) as i32) * 16 + (packed & 15) as i32;
        let dy = (y as i32 - (n / w) as i32) * 16 + ((packed >> 4) & 15) as i32;
        let ox = (dx / 96).clamp(-spread, spread);
        let oy = (dy / 96).clamp(-spread, spread);
        let ax = ox.unsigned_abs() as usize;
        let ay = oy.unsigned_abs() as usize;
        offsets[n] = if x >= ax && x + ax < w && y >= ay && y + ay < h {
            oy * w as i32 + ox
        } else {
            0
        };
    }
}

/// Steady-state fixed-point refraction pass using precomputed `field` and chromatic `offsets`.
///
/// # Safety
/// `source`, `output`, `field` must point to at least `w * h` elements.
/// When `prism != 0`, `offsets` must point to at least `w * h` elements (or null to skip prism).
#[unsafe(no_mangle)]
pub unsafe extern "C" fn scout_lens_steady7(
    source: *const u32,
    output: *mut u32,
    field: *const u32,
    offsets: *const i32,
    w: usize,
    h: usize,
    prism: i32,
) {
    if source.is_null() || output.is_null() || field.is_null() || w == 0 || h == 0 {
        return;
    }
    let Some(len) = w.checked_mul(h) else {
        return;
    };
    let src = unsafe { slice::from_raw_parts(source, len) };
    let dst = unsafe { slice::from_raw_parts_mut(output, len) };
    let map = unsafe { slice::from_raw_parts(field, len) };
    let use_prism = prism != 0 && !offsets.is_null();
    let shift = if use_prism {
        unsafe { slice::from_raw_parts(offsets, len) }
    } else {
        &[]
    };

    for n in 0..len {
        let m = map[n];
        let i = (m >> 8) as usize;
        if i >= len {
            dst[n] = apply_highlight_tint(src[n]);
            continue;
        }
        let mut c = src[i];
        if (m & 255) != 0 && i + w + 1 < len {
            let f = m & 15;
            c = mix(
                mix(c, src[i + 1], f),
                mix(src[i + w], src[i + w + 1], f),
                (m >> 4) & 15,
            );
        }
        if use_prism {
            let off = shift[n];
            if off != 0 {
                let plus = i as isize + off as isize;
                let minus = i as isize - off as isize;
                if plus >= 0 && (plus as usize) < len && minus >= 0 && (minus as usize) < len {
                    let rgb = (src[plus as usize] & 0x00ff_0000)
                        | (c & 0x0000_ff00)
                        | (src[minus as usize] & 255);
                    c = mix(c, rgb, 11);
                }
            }
        }
        dst[n] = apply_highlight_tint(c);
    }
}

/// Converts dense `field` + `offsets` into a strided tile lookup table (`2 * w * h` `i32` entries).
///
/// # Safety
/// `field` and `offsets` must point to at least `w * h` elements; `out` must point to at least `2 * w * h` elements.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn scout_lens_tile_map9(
    field: *const u32,
    offsets: *const i32,
    out: *mut i32,
    w: usize,
    h: usize,
    stride: usize,
) {
    if field.is_null() || offsets.is_null() || out.is_null() || w == 0 || h == 0 || stride < w {
        return;
    }
    let Some(len) = w.checked_mul(h) else {
        return;
    };
    let Some(out_len) = len.checked_mul(2) else {
        return;
    };
    let src = unsafe { slice::from_raw_parts(field, len) };
    let delta = unsafe { slice::from_raw_parts(offsets, len) };
    let table = unsafe { slice::from_raw_parts_mut(out, out_len) };

    for n in 0..len {
        let i = ((src[n] >> 8) as usize).min(len - 1);
        let j = (i as isize + delta[n] as isize).clamp(0, (len - 1) as isize) as usize;
        let base = (i / w) * stride + (i % w);
        table[2 * n] = base as i32;
        table[2 * n + 1] = ((j / w) * stride + (j % w)) as i32 - base as i32;
    }
}

/// Renders a visible lens directly from a padded capture tile into `output` (or a locked `WriteableBitmap` back buffer).
///
/// # Safety
/// `source` must hold `capacity` elements, `output` and `field` must hold `len` elements, and `table` must hold `2 * len` elements.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn scout_lens_tile11(
    source: *const u32,
    output: *mut u32,
    field: *const u32,
    table: *const i32,
    len: usize,
    capacity: usize,
    start: usize,
    stride: usize,
    prism: i32,
    w: usize,
) {
    if source.is_null()
        || output.is_null()
        || field.is_null()
        || table.is_null()
        || w == 0
        || len == 0
        || (len % w) != 0
        || stride < w
    {
        return;
    }
    let Some(table_len) = len.checked_mul(2) else {
        return;
    };
    let h = len / w;
    let Some(last_row_end) = (h - 1)
        .checked_mul(stride)
        .and_then(|v| v.checked_add(start))
        .and_then(|v| v.checked_add(w))
    else {
        return;
    };
    if last_row_end > capacity {
        return;
    }

    let src = unsafe { slice::from_raw_parts(source, capacity) };
    let dst = unsafe { slice::from_raw_parts_mut(output, len) };
    let map = unsafe { slice::from_raw_parts(field, len) };
    let table = unsafe { slice::from_raw_parts(table, table_len) };

    // Only the rounded perimeter needs a gather. In the flat centre,
    // contiguous input/output slices allow LLVM to vectorize the tint.
    let radius = ceil_non_negative_usize((0.39 * h as f64).min(0.056 * w as f64));

    for row in 0..h {
        let base = row * w;
        let border = if row >= radius && row + radius < h && 2 * radius < w {
            radius
        } else {
            w
        };
        if border < w {
            let offset = start + row * stride + border;
            let middle = &src[offset..offset + w - 2 * border];
            let dest = &mut dst[base + border..base + w - border];
            for (out, &c) in dest.iter_mut().zip(middle.iter()) {
                *out = apply_highlight_tint(c);
            }
        }
        let right = if border == w { w } else { w - border };
        for n in (base..base + border).chain(base + right..base + w) {
            let entry = table[2 * n];
            if entry < 0 {
                continue;
            }
            let i = start + entry as usize;
            if i >= capacity {
                continue;
            }
            let m = map[n];
            let mut c = src[i];
            if (m & 255) != 0 && i + stride + 1 < capacity {
                let f = m & 15;
                c = mix(
                    mix(c, src[i + 1], f),
                    mix(src[i + stride], src[i + stride + 1], f),
                    (m >> 4) & 15,
                );
            }
            let off = table[2 * n + 1];
            if prism != 0 && off != 0 {
                let plus = i as isize + off as isize;
                let minus = i as isize - off as isize;
                if plus >= 0
                    && (plus as usize) < capacity
                    && minus >= 0
                    && (minus as usize) < capacity
                {
                    let rgb = (src[plus as usize] & 0x00ff_0000)
                        | (c & 0x0000_ff00)
                        | (src[minus as usize] & 255);
                    c = mix(c, rgb, 11);
                }
            }
            dst[n] = apply_highlight_tint(c);
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn frost_is_identity() {
        let w = 710i32;
        let h = 68i32;
        let mut map = vec![0u32; (w * h) as usize];
        unsafe {
            scout_lens_warp14(core::ptr::null(), map.as_mut_ptr(), w, h, 0.0);
        }
        for (i, m) in map.iter().enumerate() {
            assert_eq!(*m, (i as u32) << 8);
        }
    }

    #[test]
    fn tile_matches_standalone_lens() {
        for (w, h, pad) in [
            (70usize, 68usize, 192usize),
            (710, 68, 256),
            (410, 64, 192),
            (1065, 654, 192),
            (1420, 136, 256),
            (711, 425, 192),
        ] {
            let n = w * h;
            let stride = w + 2 * pad;
            let capacity = stride * (h + 192);
            let src: Vec<u32> = (0..capacity)
                .map(|i| (i as u32).wrapping_mul(0x395f641))
                .collect();
            let mut flat = vec![0u32; n];
            let mut map = vec![0u32; n];
            let mut shift = vec![0i32; n];
            let mut table = vec![0i32; n * 2];
            let mut a = vec![0u32; n];
            let mut b = vec![0u32; n];
            unsafe {
                scout_lens_warp14(flat.as_ptr(), map.as_mut_ptr(), w as i32, h as i32, 0.9);
            }
            for spread in [0, 3, 5] {
                unsafe {
                    scout_lens_offsets7(map.as_ptr(), shift.as_mut_ptr(), w, h, spread);
                    scout_lens_tile_map9(map.as_ptr(), shift.as_ptr(), table.as_mut_ptr(), w, h, stride);
                }
                for start in [0, pad + 96 * stride, 2 * pad + 192 * stride] {
                    for row in 0..h {
                        let i = start + row * stride;
                        flat[row * w..row * w + w].copy_from_slice(&src[i..i + w]);
                    }
                    unsafe {
                        scout_lens_steady7(
                            flat.as_ptr(),
                            a.as_mut_ptr(),
                            map.as_ptr(),
                            shift.as_ptr(),
                            w,
                            h,
                            spread,
                        );
                        scout_lens_tile11(
                            src.as_ptr(),
                            b.as_mut_ptr(),
                            map.as_ptr(),
                            table.as_ptr(),
                            n,
                            capacity,
                            start,
                            stride,
                            spread,
                            w,
                        );
                    }
                    assert!(a == b, "w={w} h={h} spread={spread} start={start}");
                }
            }
        }
    }

    #[test]
    fn render6_zero_blend_matches_steady7() {
        let w = 160usize;
        let h = 64usize;
        let n = w * h;
        let src: Vec<u32> = (0..n).map(|i| (i as u32).wrapping_mul(0x0101_0103)).collect();
        let mut map = vec![0u32; n];
        let mut shift = vec![0i32; n];
        let mut out_steady = vec![0u32; n];
        let mut out_render = vec![0u32; n];
        unsafe {
            scout_lens_warp14(src.as_ptr(), map.as_mut_ptr(), w as i32, h as i32, 0.85);
            scout_lens_offsets7(map.as_ptr(), shift.as_mut_ptr(), w, h, 3);
            scout_lens_steady7(
                src.as_ptr(),
                out_steady.as_mut_ptr(),
                map.as_ptr(),
                shift.as_ptr(),
                w,
                h,
                3,
            );
            scout_lens_render6(
                src.as_ptr(),
                out_render.as_mut_ptr(),
                map.as_ptr(),
                w,
                h,
                0,
                3,
            );
        }
        assert_eq!(out_steady, out_render);
    }

    #[test]
    fn render6_full_blend_removes_displacement() {
        let w = 96usize;
        let h = 48usize;
        let n = w * h;
        let src: Vec<u32> = (0..n).map(|i| (i as u32 * 7) & 0x007f_7f7f).collect();
        let mut map = vec![0u32; n];
        let mut out = vec![0u32; n];
        unsafe {
            scout_lens_warp14(src.as_ptr(), map.as_mut_ptr(), w as i32, h as i32, 0.9);
            scout_lens_render6(src.as_ptr(), out.as_mut_ptr(), map.as_ptr(), w, h, 16, 4);
        }
        assert_eq!(src, out);
    }

    #[test]
    fn null_and_degenerate_inputs_are_safe() {
        unsafe {
            scout_lens_warp14(core::ptr::null(), core::ptr::null_mut(), 10, 10, 0.5);
            scout_lens_render6(core::ptr::null(), core::ptr::null_mut(), core::ptr::null(), 0, 0, 0, 0);
            scout_lens_offsets7(core::ptr::null(), core::ptr::null_mut(), 0, 0, -3);
            scout_lens_steady7(
                core::ptr::null(),
                core::ptr::null_mut(),
                core::ptr::null(),
                core::ptr::null(),
                0,
                0,
                1,
            );
            scout_lens_tile_map9(core::ptr::null(), core::ptr::null(), core::ptr::null_mut(), 0, 0, 0);
            scout_lens_tile11(
                core::ptr::null(),
                core::ptr::null_mut(),
                core::ptr::null(),
                core::ptr::null(),
                0,
                0,
                0,
                0,
                0,
                0,
            );
        }
        // 1x1 tiny surface must not panic or overflow.
        let src = [0x0020_4060u32];
        let mut map = [0u32];
        let mut out = [0u32];
        let mut shift = [0i32];
        let mut table = [0i32; 2];
        unsafe {
            scout_lens_warp14(src.as_ptr(), map.as_mut_ptr(), 1, 1, 1.0);
            scout_lens_offsets7(map.as_ptr(), shift.as_mut_ptr(), 1, 1, -1);
            scout_lens_steady7(src.as_ptr(), out.as_mut_ptr(), map.as_ptr(), core::ptr::null(), 1, 1, 1);
            scout_lens_tile_map9(map.as_ptr(), shift.as_ptr(), table.as_mut_ptr(), 1, 1, 1);
            scout_lens_tile11(src.as_ptr(), out.as_mut_ptr(), map.as_ptr(), table.as_ptr(), 1, 1, 0, 1, 1, 1);
        }
        assert_eq!(out[0], src[0]);
    }
}
