#![no_std]
#![no_main]
use core::{ffi::c_void,ptr};
#[repr(C)]struct StartupInfo{cb:u32,reserved:*mut u16,desktop:*mut u16,title:*mut u16,x:u32,y:u32,xsize:u32,ysize:u32,xchars:u32,ychars:u32,fill:u32,flags:u32,show:u16,reserved_bytes:u16,reserved_ptr:*mut u8,input:*mut c_void,output:*mut c_void,error:*mut c_void}
#[repr(C)]struct ProcessInfo{process:*mut c_void,thread:*mut c_void,pid:u32,tid:u32}
#[link(name="kernel32",kind="raw-dylib")]
unsafe extern "system"{
 fn GetWindowsDirectoryW(buffer:*mut u16,size:u32)->u32;
 fn GetModuleFileNameW(module:*mut c_void,buffer:*mut u16,size:u32)->u32;
 fn CreateProcessW(app:*const u16,command:*mut u16,process_security:*mut c_void,thread_security:*mut c_void,inherit:i32,flags:u32,environment:*mut c_void,directory:*const u16,start:*mut StartupInfo,process:*mut ProcessInfo)->i32;
 fn WaitForSingleObject(handle:*mut c_void,millis:u32)->u32;
 fn GetExitCodeProcess(handle:*mut c_void,code:*mut u32)->i32;
 fn CloseHandle(handle:*mut c_void)->i32;
 fn ExitProcess(code:u32)->!;
}
#[panic_handler]fn panic(_: &core::panic::PanicInfo)->!{unsafe{ExitProcess(1)}}
fn append(buffer:&mut[u16],at:&mut usize,value:&[u16]){if *at+value.len()>=buffer.len(){unsafe{ExitProcess(2)}}for ch in value{buffer[*at]=*ch;*at+=1;}}
fn ascii(buffer:&mut[u16],at:&mut usize,value:&[u8]){for ch in value{append(buffer,at,&[*ch as u16]);}}
#[unsafe(no_mangle)]pub unsafe extern "C" fn memset(dest:*mut u8,value:i32,count:usize)->*mut u8{for i in 0..count{unsafe{ptr::write_volatile(dest.add(i),value as u8);}}dest}
#[unsafe(no_mangle)]pub unsafe extern "C" fn memcpy(dest:*mut u8,source:*const u8,count:usize)->*mut u8{for i in 0..count{unsafe{ptr::write_volatile(dest.add(i),ptr::read_volatile(source.add(i)));}}dest}
// Native, no CLR. The fixed protected child gets a fresh environment without
// user-controlled startup hooks, profilers, assembly probing or DLL search paths.
#[unsafe(no_mangle)]pub extern "system" fn mainCRTStartup()->!{unsafe{
 let mut own=[0u16;32768];let length=GetModuleFileNameW(ptr::null_mut(),own.as_mut_ptr(),own.len() as u32)as usize;
 if length==0||length>=own.len(){ExitProcess(2);}
 let mut parent=length;while parent>0&&own[parent-1]!=92{parent-=1;}if parent==0{ExitProcess(2);}
 let mut directory=[0u16;32768];directory[..parent].copy_from_slice(&own[..parent]);
 let mut at=parent;ascii(&mut own,&mut at,b"Scout.KeyBridge.exe\0");
 let mut command=[0u16;32768];let mut command_at=0;ascii(&mut command,&mut command_at,b"\"");append(&mut command,&mut command_at,&own[..at-1]);ascii(&mut command,&mut command_at,b"\" --run\0");
 let mut windows=[0u16;32768];let windows_len=GetWindowsDirectoryW(windows.as_mut_ptr(),windows.len()as u32)as usize;
 if windows_len==0||windows_len>=windows.len(){ExitProcess(2);}
 let windows=&windows[..windows_len];let mut environment=[0u16;32768];let mut e=0;
 ascii(&mut environment,&mut e,b"CORECLR_ENABLE_PROFILING=0\0DOTNET_EnableDiagnostics=0\0PATH=");append(&mut environment,&mut e,windows);ascii(&mut environment,&mut e,b"\\System32\0SystemRoot=");append(&mut environment,&mut e,windows);
 ascii(&mut environment,&mut e,b"\0TEMP=");append(&mut environment,&mut e,windows);ascii(&mut environment,&mut e,b"\\Temp\0TMP=");append(&mut environment,&mut e,windows);ascii(&mut environment,&mut e,b"\\Temp\0WINDIR=");append(&mut environment,&mut e,windows);ascii(&mut environment,&mut e,b"\0\0");
 let mut startup:StartupInfo=core::mem::zeroed();startup.cb=core::mem::size_of::<StartupInfo>()as u32;
 let mut child:ProcessInfo=core::mem::zeroed();
 if CreateProcessW(own.as_ptr(),command.as_mut_ptr(),ptr::null_mut(),ptr::null_mut(),0,0x08000400,environment.as_mut_ptr()as *mut c_void,directory.as_ptr(),&mut startup,&mut child)==0{ExitProcess(1);}
 CloseHandle(child.thread);WaitForSingleObject(child.process,0xffffffff);let mut code=1;GetExitCodeProcess(child.process,&mut code);CloseHandle(child.process);ExitProcess(code);
}}
#[link(name="ntdll",kind="raw-dylib")]
unsafe extern "system"{fn __chkstk();}
#[used]static KEEP_STACK_PROBE:unsafe extern "system" fn()=__chkstk;
#[link(name="msvcrt",kind="raw-dylib")]
unsafe extern "C"{fn __CxxFrameHandler3(record:*mut c_void,frame:*mut c_void,context:*mut c_void,dispatcher:*mut c_void)->i32;}
#[used]static KEEP_FRAME_HANDLER:unsafe extern "C" fn(*mut c_void,*mut c_void,*mut c_void,*mut c_void)->i32=__CxxFrameHandler3;
#[unsafe(no_mangle)]pub static _fltused:i32=0;
#[unsafe(no_mangle)]pub unsafe extern "C" fn memcmp(a:*const u8,b:*const u8,count:usize)->i32{for i in 0..count{let left=unsafe{ptr::read_volatile(a.add(i))};let right=unsafe{ptr::read_volatile(b.add(i))};if left!=right{return left as i32-right as i32;}}0}
