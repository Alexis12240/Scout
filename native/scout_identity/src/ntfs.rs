//! Bounded NTFS metadata ABI. Handles and buffers remain owned by the caller.
use core::ffi::c_void;

#[repr(C)]
#[derive(Default)]
pub struct Journal { pub id: u64, pub first: i64, pub next: i64, pub lowest: i64, pub maximum: i64, pub max_size: u64, pub delta: u64 }
#[repr(C)]
struct Enumeration { start: u64, low: i64, high: i64 }
#[repr(C)]
struct Read { start: i64, reason: u32, close_only: u32, timeout: u64, wait_bytes: u64, journal: u64 }
#[repr(C)]
#[derive(Default, Debug, PartialEq)]
pub struct Record { pub file: u64, pub parent: u64, pub usn: i64, pub reason: u32, pub attributes: u32, pub length: u32, pub name_offset: u32, pub name_bytes: u32, pub reserved: u32 }

#[link(name="kernel32", kind="raw-dylib")]
unsafe extern "system" {
    fn DeviceIoControl(handle:*mut c_void, code:u32, input:*const c_void, input_size:u32, output:*mut c_void, output_size:u32, returned:*mut u32, overlapped:*mut c_void)->i32;
    fn GetLastError()->u32;
}

unsafe fn control(handle:*mut c_void,code:u32,input:*const c_void,input_size:u32,output:*mut c_void,size:u32,returned:*mut u32)->u32 {
    if handle.is_null() || handle as isize == -1 || output.is_null() || returned.is_null() || !returned.is_aligned() { return 87; }
    unsafe { returned.write(0); }
    if unsafe { DeviceIoControl(handle,code,input,input_size,output,size,returned,core::ptr::null_mut()) } == 0 { unsafe { GetLastError() } } else { 0 }
}

/// # Safety
/// Handle must stay open; output must be writable, aligned and exactly `size` bytes.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn scout_ntfs_query(handle:*mut c_void,output:*mut Journal,size:u32)->u32 {
    if output.is_null() || !output.is_aligned() || size as usize != size_of::<Journal>() { return 87; }
    unsafe { output.write(Journal::default()); }
    let mut returned=0;
    let error=unsafe { control(handle,0x000900f4,core::ptr::null(),0,output.cast(),size,&mut returned) };
    if error==0 && returned<size { 13 } else { error }
}

/// # Safety
/// Caller owns the open volume handle, output buffer and returned byte count.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn scout_ntfs_enum(handle:*mut c_void,start:u64,high:i64,output:*mut u8,size:u32,returned:*mut u32)->u32 {
    if size<4096 || size>1024*1024 || high<0 { return 87; }
    let input=Enumeration { start,low:0,high };
    unsafe { control(handle,0x000900b3,(&input as *const Enumeration).cast(),size_of::<Enumeration>() as u32,output.cast(),size,returned) }
}

/// Nonblocking read: no kernel wait for future USNs. No journal creation/deletion.
/// # Safety
/// Same ownership requirements as scout_ntfs_enum.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn scout_ntfs_read(handle:*mut c_void,start:i64,journal:u64,output:*mut u8,size:u32,returned:*mut u32)->u32 {
    if size<4096 || size>1024*1024 || start<0 { return 87; }
    let input=Read { start,reason:u32::MAX,close_only:0,timeout:0,wait_bytes:0,journal };
    unsafe { control(handle,0x000900bb,(&input as *const Read).cast(),size_of::<Read>() as u32,output.cast(),size,returned) }
}

// Bounds-checked little-endian readers without panic/unwrap paths for no_std FFI.
fn read_u16(bytes:&[u8],at:usize)->Option<u16> {
    let end=at.checked_add(2)?;
    let raw:[u8;2]=bytes.get(at..end)?.try_into().ok()?;
    Some(u16::from_le_bytes(raw))
}
fn read_u32(bytes:&[u8],at:usize)->Option<u32> {
    let end=at.checked_add(4)?;
    let raw:[u8;4]=bytes.get(at..end)?.try_into().ok()?;
    Some(u32::from_le_bytes(raw))
}
fn read_u64(bytes:&[u8],at:usize)->Option<u64> {
    let end=at.checked_add(8)?;
    let raw:[u8;8]=bytes.get(at..end)?.try_into().ok()?;
    Some(u64::from_le_bytes(raw))
}
fn decode(bytes:&[u8])->Result<Record,u32> {
    if bytes.len()<60 { return Err(13); }
    let length=read_u32(bytes,0).ok_or(13u32)? as usize;
    // V3/V4 (128-bit identifiers/range tracking) require a different contract.
    if read_u16(bytes,4).ok_or(13u32)?!=2 { return Err(50); }
    let offset=read_u16(bytes,58).ok_or(13u32)? as usize;
    let count=read_u16(bytes,56).ok_or(13u32)? as usize;
    if length<60 || length>bytes.len() || length%8!=0 || offset<60 || offset%2!=0 || count==0 || count%2!=0 || offset.checked_add(count).is_none_or(|end| end>length) { return Err(13); }
    Ok(Record {
        file:read_u64(bytes,8).ok_or(13u32)?,
        parent:read_u64(bytes,16).ok_or(13u32)?,
        usn:read_u64(bytes,24).ok_or(13u32)? as i64,
        reason:read_u32(bytes,40).ok_or(13u32)?,
        attributes:read_u32(bytes,52).ok_or(13u32)?,
        length:length as u32,
        name_offset:offset as u32,
        name_bytes:count as u32,
        reserved:0,
    })
}

/// # Safety
/// bytes must reference count readable bytes; output must be a writable, aligned Record.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn scout_ntfs_record(bytes:*const u8,count:u32,output:*mut Record,size:u32)->u32 {
    if bytes.is_null() || output.is_null() || !output.is_aligned() || size as usize!=size_of::<Record>() || count>1024*1024 { return 87; }
    unsafe { output.write(Record::default()); }
    match decode(unsafe { core::slice::from_raw_parts(bytes,count as usize) }) {
        Ok(record)=> { unsafe { output.write(record); } 0 }, Err(error)=>error
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test] fn layouts() { assert_eq!(size_of::<Journal>(),56);assert_eq!(size_of::<Read>(),40);assert_eq!(size_of::<Enumeration>(),24);assert_eq!(size_of::<Record>(),48); }
    #[test] fn malformed_records() {
        let mut bytes=[0u8;64];bytes[0]=64;bytes[4]=2;bytes[56]=2;bytes[58]=60;
        assert!(decode(&bytes).is_ok());
        for n in 0..64 { assert_eq!(decode(&bytes[..n]),Err(13)); }
        bytes[58]=63;assert_eq!(decode(&bytes),Err(13));
        bytes[58]=60;bytes[56]=0;assert_eq!(decode(&bytes),Err(13));
        bytes[56]=3;assert_eq!(decode(&bytes),Err(13));
        bytes[56]=2;bytes[4]=3;assert_eq!(decode(&bytes),Err(50));
    }
    #[test] fn valid_record_ffi_decodes_fields() {
        let mut bytes=[0u8;72];
        bytes[0..4].copy_from_slice(&72u32.to_le_bytes());
        bytes[4..6].copy_from_slice(&2u16.to_le_bytes());
        bytes[8..16].copy_from_slice(&0x1122_3344_5566_7788u64.to_le_bytes());
        bytes[16..24].copy_from_slice(&0x8877_6655_4433_2211u64.to_le_bytes());
        bytes[24..32].copy_from_slice(&4096i64.to_le_bytes());
        bytes[40..44].copy_from_slice(&0x8000_0100u32.to_le_bytes());
        bytes[52..56].copy_from_slice(&0x20u32.to_le_bytes());
        bytes[56..58].copy_from_slice(&8u16.to_le_bytes());
        bytes[58..60].copy_from_slice(&60u16.to_le_bytes());
        let mut output=Record::default();
        assert_eq!(unsafe { scout_ntfs_record(bytes.as_ptr(),bytes.len() as u32,&mut output,size_of::<Record>() as u32) },0);
        assert_eq!(output,Record { file:0x1122_3344_5566_7788,parent:0x8877_6655_4433_2211,usn:4096,reason:0x8000_0100,attributes:0x20,length:72,name_offset:60,name_bytes:8,reserved:0 });
    }
    #[test] fn unaligned_outputs_are_rejected() {
        #[repr(C, align(8))]
        struct Aligned([u8; 80]);
        let mut buf=Aligned([0x55; 80]);
        let unaligned_journal=unsafe { buf.0.as_mut_ptr().add(1).cast::<Journal>() };
        assert_eq!(unsafe { scout_ntfs_query(core::ptr::null_mut(),unaligned_journal,size_of::<Journal>() as u32) },87);
        let unaligned_record=unsafe { buf.0.as_mut_ptr().add(1).cast::<Record>() };
        let valid=[0u8; 64];
        assert_eq!(unsafe { scout_ntfs_record(valid.as_ptr(),valid.len() as u32,unaligned_record,size_of::<Record>() as u32) },87);
        let unaligned_u32=unsafe { buf.0.as_mut_ptr().add(1).cast::<u32>() };
        let mut scratch=[0u8; 4096];
        let dummy_handle=1usize as *mut c_void;
        assert_eq!(unsafe { scout_ntfs_enum(dummy_handle,0,0,scratch.as_mut_ptr(),scratch.len() as u32,unaligned_u32) },87);
        assert_eq!(unsafe { scout_ntfs_read(dummy_handle,0,0,scratch.as_mut_ptr(),scratch.len() as u32,unaligned_u32) },87);
        assert!(buf.0.iter().all(|&byte| byte==0x55));
    }
}
