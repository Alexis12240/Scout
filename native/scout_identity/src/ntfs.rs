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
    if handle.is_null() || handle as isize == -1 || output.is_null() || returned.is_null() { return 87; }
    unsafe { returned.write(0); }
    if unsafe { DeviceIoControl(handle,code,input,input_size,output,size,returned,core::ptr::null_mut()) } == 0 { unsafe { GetLastError() } } else { 0 }
}

/// # Safety
/// Handle must stay open; output must be writable, aligned and exactly `size` bytes.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn scout_ntfs_query(handle:*mut c_void,output:*mut Journal,size:u32)->u32 {
    if output.is_null() || size as usize != size_of::<Journal>() { return 87; }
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

fn u16at(bytes:&[u8],at:usize)->u16 { u16::from_le_bytes([bytes[at],bytes[at+1]]) }
fn u32at(bytes:&[u8],at:usize)->u32 { u32::from_le_bytes(bytes[at..at+4].try_into().unwrap()) }
fn u64at(bytes:&[u8],at:usize)->u64 { u64::from_le_bytes(bytes[at..at+8].try_into().unwrap()) }
fn decode(bytes:&[u8])->Result<Record,u32> {
    if bytes.len()<60 { return Err(13); }
    let length=u32at(bytes,0) as usize;
    // V3/V4 (128-bit identifiers/range tracking) require a different contract.
    if u16at(bytes,4)!=2 { return Err(50); }
    let offset=u16at(bytes,58) as usize;
    let count=u16at(bytes,56) as usize;
    if length<60 || length>bytes.len() || length%8!=0 || offset<60 || offset%2!=0 || count==0 || count%2!=0 || offset+count>length { return Err(13); }
    Ok(Record { file:u64at(bytes,8),parent:u64at(bytes,16),usn:u64at(bytes,24) as i64,reason:u32at(bytes,40),attributes:u32at(bytes,52),length:length as u32,name_offset:offset as u32,name_bytes:count as u32,reserved:0 })
}

/// # Safety
/// bytes must reference count readable bytes; output must be a writable Record.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn scout_ntfs_record(bytes:*const u8,count:u32,output:*mut Record,size:u32)->u32 {
    if bytes.is_null() || output.is_null() || size as usize!=size_of::<Record>() || count>1024*1024 { return 87; }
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
        bytes[58]=60;bytes[4]=3;assert_eq!(decode(&bytes),Err(50));
    }
}
