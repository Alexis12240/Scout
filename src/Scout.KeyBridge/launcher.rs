#![no_std]
#![no_main]
use core::{ffi::c_void,ptr};
#[repr(C)]struct StartupInfo{cb:u32,reserved:*mut u16,desktop:*mut u16,title:*mut u16,x:u32,y:u32,xsize:u32,ysize:u32,xchars:u32,ychars:u32,fill:u32,flags:u32,show:u16,reserved_bytes:u16,reserved_ptr:*mut u8,input:*mut c_void,output:*mut c_void,error:*mut c_void}
#[repr(C)]struct ProcessInfo{process:*mut c_void,thread:*mut c_void,pid:u32,tid:u32}
#[link(name="kernel32",kind="raw-dylib")]
unsafe extern "system"{
 fn GetProcessHeap()->*mut c_void;
 fn HeapAlloc(heap:*mut c_void,flags:u32,bytes:usize)->*mut c_void;
 fn HeapFree(heap:*mut c_void,flags:u32,memory:*mut c_void)->i32;
 fn GetWindowsDirectoryW(buffer:*mut u16,size:u32)->u32;
 fn GetModuleFileNameW(module:*mut c_void,buffer:*mut u16,size:u32)->u32;
 fn CreateProcessW(app:*const u16,command:*mut u16,process_security:*mut c_void,thread_security:*mut c_void,inherit:i32,flags:u32,environment:*mut c_void,directory:*const u16,start:*mut StartupInfo,process:*mut ProcessInfo)->i32;
 fn WaitForSingleObject(handle:*mut c_void,millis:u32)->u32;
 fn GetExitCodeProcess(handle:*mut c_void,code:*mut u32)->i32;
 fn CloseHandle(handle:*mut c_void)->i32;
 fn ExitProcess(code:u32)->!;
}
struct HeapBuffer{heap:*mut c_void,ptr:*mut u16,len:usize}
impl HeapBuffer{
 unsafe fn alloc(heap:*mut c_void,len:usize)->Self{
  if heap.is_null(){unsafe{ExitProcess(2);}}
  let bytes=len*core::mem::size_of::<u16>();
  let ptr=unsafe{HeapAlloc(heap,0x00000008,bytes)} as *mut u16;
  if ptr.is_null(){unsafe{ExitProcess(2);}}
  Self{heap,ptr,len}
 }
 fn as_mut_slice(&mut self)->&mut[u16]{unsafe{core::slice::from_raw_parts_mut(self.ptr,self.len)}}
 fn as_ptr(&self)->*const u16{self.ptr}
 fn as_mut_ptr(&mut self)->*mut u16{self.ptr}
}
impl Drop for HeapBuffer{
 fn drop(&mut self){if !self.ptr.is_null(){unsafe{HeapFree(self.heap,0,self.ptr as *mut c_void);}}}
}
#[panic_handler]fn panic(_: &core::panic::PanicInfo)->!{unsafe{ExitProcess(1)}}
fn append(buffer:&mut[u16],at:&mut usize,value:&[u16]){if *at+value.len()>=buffer.len(){unsafe{ExitProcess(2)}}for ch in value{buffer[*at]=*ch;*at+=1;}}
fn ascii(buffer:&mut[u16],at:&mut usize,value:&[u8]){for ch in value{append(buffer,at,&[*ch as u16]);}}
#[unsafe(no_mangle)]pub unsafe extern "C" fn memset(dest:*mut c_void,value:i32,count:usize)->*mut c_void{let d=dest as *mut u8;for i in 0..count{unsafe{ptr::write_volatile(d.add(i),value as u8);}}dest}
#[unsafe(no_mangle)]pub unsafe extern "C" fn memcpy(dest:*mut c_void,source:*const c_void,count:usize)->*mut c_void{let d=dest as *mut u8;let s=source as *const u8;for i in 0..count{unsafe{ptr::write_volatile(d.add(i),ptr::read_volatile(s.add(i)));}}dest}
// Native, no CLR. The fixed protected child gets a fresh environment without
// user-controlled startup hooks, profilers, assembly probing or DLL search paths.
#[unsafe(no_mangle)]pub extern "system" fn mainCRTStartup()->!{unsafe{
 let heap=GetProcessHeap();
 let mut own=HeapBuffer::alloc(heap,32768);
 let length=GetModuleFileNameW(ptr::null_mut(),own.as_mut_ptr(),own.len as u32)as usize;
 if length==0||length>=own.len{ExitProcess(2);}
 let mut parent=length;while parent>0&&own.as_mut_slice()[parent-1]!=92{parent-=1;}if parent==0{ExitProcess(2);}
 let mut directory=HeapBuffer::alloc(heap,32768);
 directory.as_mut_slice()[..parent].copy_from_slice(&own.as_mut_slice()[..parent]);
 let mut at=parent;ascii(own.as_mut_slice(),&mut at,b"Scout.KeyBridge.exe\0");
 let mut command=HeapBuffer::alloc(heap,32768+16);let mut command_at=0;
 ascii(command.as_mut_slice(),&mut command_at,b"\"");
 append(command.as_mut_slice(),&mut command_at,&own.as_mut_slice()[..at-1]);
 ascii(command.as_mut_slice(),&mut command_at,b"\" --run\0");
 let mut windows=HeapBuffer::alloc(heap,32768);
 let windows_len=GetWindowsDirectoryW(windows.as_mut_ptr(),windows.len as u32)as usize;
 if windows_len==0||windows_len>=windows.len{ExitProcess(2);}
 let mut environment=HeapBuffer::alloc(heap,32768);let mut e=0;
 {
  let win_slice=&windows.as_mut_slice()[..windows_len];
  let env_slice=environment.as_mut_slice();
  ascii(env_slice,&mut e,b"CORECLR_ENABLE_PROFILING=0\0DOTNET_EnableDiagnostics=0\0PATH=");append(env_slice,&mut e,win_slice);ascii(env_slice,&mut e,b"\\System32\0SystemRoot=");append(env_slice,&mut e,win_slice);
  ascii(env_slice,&mut e,b"\0TEMP=");append(env_slice,&mut e,win_slice);ascii(env_slice,&mut e,b"\\Temp\0TMP=");append(env_slice,&mut e,win_slice);ascii(env_slice,&mut e,b"\\Temp\0WINDIR=");append(env_slice,&mut e,win_slice);ascii(env_slice,&mut e,b"\0\0");
 }
 let mut startup:StartupInfo=core::mem::zeroed();startup.cb=core::mem::size_of::<StartupInfo>()as u32;
 let mut child:ProcessInfo=core::mem::zeroed();
 let created=CreateProcessW(own.as_ptr(),command.as_mut_ptr(),ptr::null_mut(),ptr::null_mut(),0,0x08000400,environment.as_mut_ptr()as *mut c_void,directory.as_ptr(),&mut startup,&mut child);
 drop(environment);drop(windows);drop(command);drop(directory);drop(own);
 if created==0{ExitProcess(1);}
 // Only a start that fails is reported. Then the helper goes on alone: this one would be a second process waiting for it.
 CloseHandle(child.thread);let going=WaitForSingleObject(child.process,5000)==258;let mut code=1;if going{code=0;}else{GetExitCodeProcess(child.process,&mut code);}CloseHandle(child.process);ExitProcess(code);
}}
#[link(name="ntdll",kind="raw-dylib")]
unsafe extern "system"{fn __chkstk();}
#[used]static KEEP_STACK_PROBE:unsafe extern "system" fn()=__chkstk;
#[link(name="msvcrt",kind="raw-dylib")]
unsafe extern "C"{fn __CxxFrameHandler3(record:*mut c_void,frame:*mut c_void,context:*mut c_void,dispatcher:*mut c_void)->i32;}
#[used]static KEEP_FRAME_HANDLER:unsafe extern "C" fn(*mut c_void,*mut c_void,*mut c_void,*mut c_void)->i32=__CxxFrameHandler3;
#[unsafe(no_mangle)]pub static _fltused:i32=0;
#[unsafe(no_mangle)]pub unsafe extern "C" fn memcmp(a:*const c_void,b:*const c_void,count:usize)->i32{let pa=a as *const u8;let pb=b as *const u8;for i in 0..count{let left=unsafe{ptr::read_volatile(pa.add(i))};let right=unsafe{ptr::read_volatile(pb.add(i))};if left!=right{return left as i32-right as i32;}}0}
