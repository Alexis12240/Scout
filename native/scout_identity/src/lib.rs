//! Metadata-only identity on an already authorized Windows handle.
//! No paths, file contents, handle ownership, database or network cross this ABI.
#![cfg_attr(not(test), no_std)]
use core::ffi::c_void;
mod hashing;
mod lens;
mod ntfs;
mod scoring;
pub use hashing::scout_xxh3_128_hash;
pub use lens::{
    scout_lens_offsets7, scout_lens_render6, scout_lens_steady7, scout_lens_tile11,
    scout_lens_tile_map9, scout_lens_warp14,
};
pub use scoring::{scout_rms_f32, scout_score_block_f32, scout_score_block_i8, scout_scoring_simd_level};

#[repr(C)]
#[derive(Default, Debug, PartialEq)]
pub struct Identity {
    volume: u64,
    low: u64,
    high: u64,
    created: u64,
    written: u64,
    bytes: u64,
}

#[repr(C)]
#[derive(Default)]
struct FileId { volume: u64, low: u64, high: u64 }

#[repr(C)]
#[derive(Default)]
struct HandleInfo {
    attributes: u32, created_low: u32, created_high: u32,
    access_low: u32, access_high: u32, write_low: u32, write_high: u32,
    volume: u32, size_high: u32, size_low: u32, links: u32,
    index_high: u32, index_low: u32,
}

#[link(name = "kernel32", kind = "raw-dylib")]
unsafe extern "system" {
    fn GetFileInformationByHandleEx(handle: *mut c_void, kind: i32, info: *mut FileId, size: u32) -> i32;
    fn GetFileInformationByHandle(handle: *mut c_void, info: *mut HandleInfo) -> i32;
    #[cfg(not(test))]
    fn ExitProcess(code: u32) -> !;
}

// This module has no allocation, indexing, unwinding or DLL initialization.
// An unexpected internal panic is fatal, as with panic=abort in the release profile.
#[cfg(not(test))]
#[panic_handler]
fn panic(_: &core::panic::PanicInfo<'_>) -> ! { unsafe { ExitProcess(0xC0000409) } }

fn combine(high: u32, low: u32) -> u64 { (u64::from(high) << 32) | u64::from(low) }

#[unsafe(no_mangle)]
pub extern "C" fn scout_identity_abi_version() -> u32 { 1 }

/// Returns 0 on success, 1 for an invalid argument, 2 if Windows cannot read metadata.
/// # Safety
/// `output` must point to a writable, aligned Identity for `size` bytes. The caller
/// must hold `handle` open throughout the call. The handle remains caller-owned.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn scout_identity_read(handle: *mut c_void, output: *mut Identity, size: u32) -> i32 {
    if output.is_null() || !output.is_aligned() || size as usize != size_of::<Identity>() { return 1; }
    // SAFETY: output was validated as non-null, aligned, and matching Identity size.
    unsafe { output.write(Identity::default()); }
    if handle.is_null() || handle as isize == -1 { return 1; }
    let mut id = FileId::default();
    let mut info = HandleInfo::default();
    // SAFETY: both stack buffers have the Win32 layouts and live through each call.
    if unsafe { GetFileInformationByHandleEx(handle, 18, &mut id, size_of::<FileId>() as u32) } == 0
        || unsafe { GetFileInformationByHandle(handle, &mut info) } == 0 { return 2; }
    unsafe { output.write(Identity {
        volume: id.volume, low: id.low, high: id.high,
        created: combine(info.created_high, info.created_low),
        written: combine(info.write_high, info.write_low),
        bytes: combine(info.size_high, info.size_low),
    }); }
    0
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn windows_layouts() {
        assert_eq!(size_of::<Identity>(), 48);
        assert_eq!(size_of::<FileId>(), 24);
        assert_eq!(size_of::<HandleInfo>(), 52);
        assert_eq!(combine(1, 2), 4_294_967_298);
    }
    #[test]
    fn invalid_arguments_do_not_publish_identity() {
        let mut output = Identity { bytes: 99, ..Default::default() };
        assert_eq!(unsafe { scout_identity_read(std::ptr::null_mut(), &mut output, 48) }, 1);
        assert_eq!(output, Identity::default());
        assert_eq!(unsafe { scout_identity_read(std::ptr::null_mut(), std::ptr::null_mut(), 48) }, 1);
        assert_eq!(unsafe { scout_identity_read(std::ptr::null_mut(), &mut output, 1) }, 1);
    }
    #[test]
    fn unaligned_output_is_rejected() {
        #[repr(C, align(8))]
        struct Aligned([u8; 64]);
        let mut buffer = Aligned([0xAA; 64]);
        let unaligned = unsafe { buffer.0.as_mut_ptr().add(1).cast::<Identity>() };
        assert_eq!(unsafe { scout_identity_read(std::ptr::null_mut(), unaligned, size_of::<Identity>() as u32) }, 1);
        assert!(buffer.0.iter().all(|&byte| byte == 0xAA));
    }
}
