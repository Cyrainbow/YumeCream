import ctypes as c
from ctypes import wintypes as w
import os
from pathlib import Path
import shutil
import argparse
import json
import re
import sqlite3
import sys
from time import perf_counter, sleep
from uuid import uuid4
import numpy as np
from PIL import Image

def bind(module, name, result, *args):
    entry=getattr(module,name)
    entry.restype=result
    entry.argtypes=args
    return entry

user=c.WinDLL('user32',use_last_error=True)
gdi=c.WinDLL('gdi32',use_last_error=True)
kernel=c.WinDLL('kernel32',use_last_error=True)
H=w.HANDLE

class Startup(c.Structure):
    _fields_=[('size',w.DWORD),('reserved',w.LPWSTR),('desktop',w.LPWSTR),('title',w.LPWSTR),
              ('x',w.DWORD),('y',w.DWORD),('width',w.DWORD),('height',w.DWORD),
              ('charsX',w.DWORD),('charsY',w.DWORD),('fill',w.DWORD),('flags',w.DWORD),
              ('show',w.WORD),('reserved2',w.WORD),('reserved3',c.c_void_p),('stdin',H),
              ('stdout',H),('stderr',H)]
class Process(c.Structure):
    _fields_=[('handle',H),('thread',H),('pid',w.DWORD),('tid',w.DWORD)]
class BitmapInfo(c.Structure):
    _fields_=[('size',w.DWORD),('width',w.LONG),('height',w.LONG),('planes',w.WORD),
              ('bpp',w.WORD),('compression',w.DWORD),('imageSize',w.DWORD),
              ('pxX',w.LONG),('pxY',w.LONG),('used',w.DWORD),('important',w.DWORD)]

EnumProc=c.WINFUNCTYPE(w.BOOL,w.HWND,w.LPARAM)
EnumWindows=bind(user,'EnumWindows',w.BOOL,EnumProc,w.LPARAM)
GetTitle=bind(user,'GetWindowTextW',c.c_int,w.HWND,w.LPWSTR,c.c_int)
GetPid=bind(user,'GetWindowThreadProcessId',w.DWORD,w.HWND,c.POINTER(w.DWORD))
GetForeground=bind(user,'GetForegroundWindow',w.HWND)
GetRect=bind(user,'GetWindowRect',w.BOOL,w.HWND,c.POINTER(w.RECT))
CreateDesktop=bind(user,'CreateDesktopW',H,w.LPCWSTR,w.LPCWSTR,c.c_void_p,w.DWORD,w.DWORD,c.c_void_p)
SetDesktop=bind(user,'SetThreadDesktop',w.BOOL,H)
SetDpi=bind(user,'SetThreadDpiAwarenessContext',H,H)
CreateProc=bind(kernel,'CreateProcessW',w.BOOL,w.LPCWSTR,w.LPWSTR,c.c_void_p,c.c_void_p,w.BOOL,w.DWORD,
                c.c_void_p,w.LPCWSTR,c.POINTER(Startup),c.POINTER(Process))
PrintWindow=bind(user,'PrintWindow',w.BOOL,w.HWND,w.HDC,w.UINT)
GetDC=bind(user,'GetWindowDC',w.HDC,w.HWND)
ReleaseDC=bind(user,'ReleaseDC',c.c_int,w.HWND,w.HDC)
PostMessage=bind(user,'PostMessageW',w.BOOL,w.HWND,w.UINT,w.WPARAM,w.LPARAM)
CreateDC=bind(gdi,'CreateCompatibleDC',w.HDC,w.HDC)
CreateDib=bind(gdi,'CreateDIBSection',H,w.HDC,c.POINTER(BitmapInfo),w.UINT,c.POINTER(c.c_void_p),H,w.DWORD)
Select=bind(gdi,'SelectObject',H,w.HDC,H)
DeleteObject=bind(gdi,'DeleteObject',w.BOOL,H)
DeleteDC=bind(gdi,'DeleteDC',w.BOOL,w.HDC)
Wait=bind(kernel,'WaitForSingleObject',w.DWORD,H,w.DWORD)
Terminate=bind(kernel,'TerminateProcess',w.BOOL,H,w.UINT)

def checked(value):
    if not value:
        raise c.WinError(c.get_last_error())
    return value

def find(pid):
    found=[]
    @EnumProc
    def visit(hwnd,data):
        process=w.DWORD()
        GetPid(hwnd,c.byref(process))
        if process.value==pid:
            title=c.create_unicode_buffer(256)
            GetTitle(hwnd,title,len(title))
            if title.value=='YumeCream': found.append(hwnd)
        return 1
    EnumWindows(visit,0)
    return found[0] if found else None

def shot(hwnd,flag):
    rect=w.RECT()
    checked(GetRect(hwnd,c.byref(rect)))
    width,height=rect.right-rect.left,rect.bottom-rect.top
    dc=checked(GetDC(hwnd))
    target=checked(CreateDC(dc))
    bits=c.c_void_p()
    info=BitmapInfo(c.sizeof(BitmapInfo),width,-height,1,32)
    bitmap=checked(CreateDib(dc,c.byref(info),0,c.byref(bits),None,0))
    old=checked(Select(target,bitmap))
    try:
        checked(PrintWindow(hwnd,target,flag))
        image=Image.frombytes('RGBA',(width,height),c.string_at(bits,width*height*4),'raw','BGRA')
        return image, [rect.left,rect.top,rect.right,rect.bottom]
    finally:
        Select(target,old)
        DeleteObject(bitmap)
        DeleteDC(target)
        ReleaseDC(hwnd,dc)


IsVisible=bind(user,'IsWindowVisible',w.BOOL,w.HWND)
GetDpi=bind(user,'GetDpiForWindow',w.UINT,w.HWND)
GetLayered=bind(user,'GetLayeredWindowAttributes',w.BOOL,w.HWND,c.POINTER(w.DWORD),c.POINTER(w.BYTE),c.POINTER(w.DWORD))
GetThreadDesktop=bind(user,'GetThreadDesktop',H,w.DWORD)
GetThreadId=bind(kernel,'GetCurrentThreadId',w.DWORD)
CloseDesktop=bind(user,'CloseDesktop',w.BOOL,H)
CloseHandle=bind(kernel,'CloseHandle',w.BOOL,H)
GetExitCode=bind(kernel,'GetExitCodeProcess',w.BOOL,H,c.POINTER(w.DWORD))

def make_copy(src, app):
    names={'YumeCream.exe','YumeCream.deps.json','YumeCream.runtimeconfig.json'}
    if not all((src/name).is_file() for name in names):
        raise ValueError(f'Expected a published .NET executable directory: {src}')
    for path in src.iterdir():
        if path.is_file() and (path.suffix.lower()=='.dll' or path.name in names):
            if not path.is_symlink() and not os.lstat(path).st_file_attributes & 0x400:
                shutil.copy2(path,app/path.name)
    for path in src.iterdir():
        # Copy only language resource DLLs. Existing profiles and links stay outside the copy.
        if (re.fullmatch(r'[a-z]{2}(?:-[A-Za-z]{2,4})?', path.name) and path.is_dir()
                and not os.lstat(path).st_file_attributes & 0x400):
            for dll in path.glob('*.resources.dll'):
                if not dll.is_symlink() and not os.lstat(dll).st_file_attributes & 0x400:
                    (app / path.name).mkdir(exist_ok=True)
                    shutil.copy2(dll, app / path.name / dll.name)
    (app/'portable.flag').touch()

def write_test_preferences(app, args):
    data=app/'Data'
    data.mkdir()
    header={
        'Roots':[],
        'Prefs':{
            'Theme':args.theme,
            'StartupPage':args.startup_page,
            'Offline':True,
            'WatchFolders':False,
            'Maximized':args.maximized
        },
        'FolderRules':[],
        'IgnoredPaths':[]
    }
    with sqlite3.connect(data/'library.sqlite3') as db:
        db.executescript('''
        CREATE TABLE records (
          kind TEXT NOT NULL, id TEXT NOT NULL,
          payload TEXT NOT NULL CHECK(json_valid(payload)), PRIMARY KEY(kind,id)
        );
        PRAGMA user_version=1;''')
        db.execute('INSERT INTO records VALUES (?,?,?)',('library','main',json.dumps(header,ensure_ascii=False)))

def native_window(hwnd):
    rect=w.RECT()
    checked(GetRect(hwnd,c.byref(rect)))
    flags=w.DWORD()
    color=w.DWORD()
    alpha=w.BYTE()
    global_alpha=None
    if GetLayered(hwnd,c.byref(color),c.byref(alpha),c.byref(flags)) and flags.value&2:
        global_alpha=alpha.value
    return {
        'bounds_px':[rect.left,rect.top,rect.right,rect.bottom],
        'layered_global_alpha':global_alpha,
        'hwnd_visible':bool(IsVisible(hwnd))
    }

def compare(frame, reference, max_shift):
    # PrintWindow composites the WPF layered surface on black. Global per-pixel
    # opacity is estimated by scaling the settled reference. Search vertical
    # offsets at physical-pixel resolution, then score each offset after scaling.
    width,height=reference.size
    if frame.size!=reference.size:
        return None,None,None
    rgb=np.asarray(frame)[:,:,:3]
    settled=np.asarray(reference)[:,:,:3]
    margin=max_shift+3
    rows=np.arange(margin,height-margin,3)
    cols=np.arange(margin,width-margin,4)
    expected=settled[rows[:,None],cols].astype(np.float32)
    energy=np.sum(expected*expected)
    best=None
    for offset in range(-max_shift,max_shift+1):
        observed=rgb[(rows+offset)[:,None],cols].astype(np.float32)
        opacity=float(np.sum(observed*expected)/energy)
        mismatch=float(np.mean(np.abs(observed-opacity*expected)))
        score=mismatch+.004*abs(offset)
        if best is None or score<best[0]:
            best=(score,opacity,offset,mismatch)
    _,opacity,offset,mismatch=best
    return round(opacity,3),(offset if opacity>=.035 else None),round(mismatch,3)

def summarize(frames,out,dpi,started,first_window):
    reference=frames[-1][1]
    ref_rgb=np.asarray(reference)[6:-6,6:-6,:3]
    if np.percentile(ref_rgb.max(axis=2),95)<20:
        raise RuntimeError('The settled capture is black. No usable WPF surface was returned.')
    max_shift=max(8,round(10*dpi/96))
    samples=[]
    for native,img in frames:
        opacity,offset,error=compare(img,reference,max_shift)
        rgb=np.asarray(img)[6:-6,6:-6,:3]
        white=np.mean(np.all(rgb>=248,axis=2))
        native.update({
            'relative_image_opacity':opacity,
            'image_vertical_offset_px':offset,
            'matched_mean_rgb_error':error,
            'near_white_pixel_fraction':round(float(white),4),
        })
        samples.append(native)
        if native['first_frame_index']<32:
            img.convert('RGB').save(out/f"startup-{native['first_frame_index']:02d}.png")
    reference.convert('RGB').save(out/'settled-window.png')
    white_flash=any(s['near_white_pixel_fraction']>.89 for s in samples[:-3])
    fading=[s for s in samples if s['relative_image_opacity'] is not None
            and .035<s['relative_image_opacity']<.98 and s['matched_mean_rgb_error']<3]
    shifting=[s for s in fading if (s['image_vertical_offset_px'] or 0)>0]
    visible=[s for s in samples if s['relative_image_opacity'] is not None
             and s['relative_image_opacity']>.035 and s['hwnd_visible']]
    settled=[s for s in samples if s['relative_image_opacity'] is not None
             and s['relative_image_opacity']>=.98 and s['matched_mean_rgb_error']<3]
    consecutive_ended=next((s for i,s in enumerate(samples)
                            if all(item in settled for item in samples[i:])),None)
    whites=[s['near_white_pixel_fraction'] for s in samples]
    return {
        'dpi':dpi,
        'first_main_hwnd_ms':round((first_window-started)*1000,2),
        'first_visible_content_ms':visible[0]['capture_complete_ms'] if visible else None,
        'first_settled_content_ms':consecutive_ended['capture_complete_ms'] if consecutive_ended else None,
        'sampled_fade':bool(fading),
        'sampled_downward_offset':bool(shifting),
        'initial_visible_opacity_estimate':visible[0]['relative_image_opacity'] if visible else None,
        'max_observed_vertical_offset_px':max((s['image_vertical_offset_px'] for s in shifting),default=0),
        'near_white_full_window_frame_observed':white_flash,
        'peak_near_white_pixel_fraction':max(whites),
        'native_window_bounds_changed':len({tuple(s['bounds_px']) for s in samples})>1,
        'capture_method':'PrintWindow(PW_RENDERFULLCONTENT) on an isolated Win32 desktop',
        'limitation':'Image opacity is inferred relative to a settled frame. Timing includes capture latency. The probe cannot detect frames produced between samples.',
        'samples':samples
    }

def run_launch(app,out):
    name='YumeCreamQA'+uuid4().hex
    old=checked(GetThreadDesktop(GetThreadId()))
    desktop=checked(CreateDesktop(name,None,None,0,0x00ff,None))
    process=Process()
    hwnd=None
    try:
        checked(SetDesktop(desktop))
        SetDpi(H(-4))
        si=Startup()
        si.size=c.sizeof(Startup)
        si.desktop=name
        si.flags=1
        si.show=4
        started=perf_counter()
        checked(CreateProc(str(app/'YumeCream.exe'),None,None,None,False,0,None,str(app),c.byref(si),c.byref(process)))
        while perf_counter()-started<10:
            hwnd=find(process.pid)
            if hwnd:
                break
            if Wait(process.handle,0)==0:
                raise RuntimeError('The disposable instance exited before creating its main window.')
            sleep(.004)
        if not hwnd:
            raise TimeoutError('Main window not found on the private desktop.')
        first_window=perf_counter()
        frames=[]
        skipped=[]
        index=0
        first_nonblack=None
        while True:
            begin=perf_counter()
            native=native_window(hwnd)
            if native['hwnd_visible']:
                try:
                    image,_=shot(hwnd,2)
                except OSError as exc:
                    skipped.append({'since_launch_ms':round((perf_counter()-started)*1000,2),'error':str(exc)})
                else:
                    native['capture_start_ms']=round((begin-started)*1000,2)
                    native['capture_complete_ms']=round((perf_counter()-started)*1000,2)
                    native['first_frame_index']=index
                    frames.append((native,image))
                    index+=1
                    if first_nonblack is None and any(
                        max(image.getpixel((image.width*x//4,image.height*y//4))[:3])>16
                        for x,y in ((1,1),(3,1),(2,2),(1,3),(3,3))
                    ):
                        first_nonblack=perf_counter()
            if first_nonblack is not None and perf_counter()-first_nonblack>=.45:
                break
            if perf_counter()-first_window>5:
                raise TimeoutError('No layered WPF surface could be captured.')
            sleep(max(0,.014-(perf_counter()-begin)))
        dpi=GetDpi(hwnd)
        result=summarize(frames,out,dpi,started,first_window)
        result['failed_snapshot_attempts']=skipped
        result['private_desktop_foreground_window']=GetForeground()
        return result
    finally:
        if process.handle:
            if hwnd:
                PostMessage(hwnd,0x10,0,0)
            if Wait(process.handle,3000)!=0:
                Terminate(process.handle,3)
                Wait(process.handle,3000)
            code=w.DWORD()
            if GetExitCode(process.handle,c.byref(code)) and code.value!=0:
                print(f'Test copy exit code: {code.value}',file=sys.stderr)
            CloseHandle(process.handle)
            CloseHandle(process.thread)
        SetDesktop(old)
        CloseDesktop(desktop)

def main():
    parser=argparse.ArgumentParser(description='Capture WPF startup from a private Windows desktop.')
    parser.add_argument('app_dir',type=Path)
    parser.add_argument('--theme',default='浅灰',choices=['浅灰','深灰','跟随系统'])
    parser.add_argument('--startup-page',default='首页',choices=['首页','番剧库'])
    parser.add_argument('--maximized',action='store_true')
    parser.add_argument('--expect-animation',action='store_true')
    args=parser.parse_args()
    base=Path(__file__).resolve().parents[1]/'.work'/'startup-tests'
    base.mkdir(parents=True,exist_ok=True)
    run=base/('startup-'+uuid4().hex[:12])
    run.mkdir()
    app=run/'app'
    app.mkdir()
    print(f'Evidence directory: {run}',flush=True)
    try:
        make_copy(args.app_dir.resolve(strict=True),app)
        write_test_preferences(app,args)
        report=run_launch(app,run)
        report['fixture']={'theme':args.theme,'startup_page':args.startup_page,'maximized':args.maximized}
        report['source']=args.app_dir.resolve().name
        (run/'startup.json').write_text(json.dumps(report,ensure_ascii=False,indent=2),encoding='utf-8')
        print(json.dumps({key:value for key,value in report.items() if key!='samples'},ensure_ascii=False,indent=2))
        if report['near_white_full_window_frame_observed']:
            raise RuntimeError('A near-white full-window frame was observed.')
        if args.expect_animation and not (report['sampled_fade'] and (args.maximized or report['sampled_downward_offset'])):
            raise RuntimeError('Expected startup transition was not visible in the sampled frames.')
    finally:
        # app was created in this invocation under a newly generated run directory.
        # Recheck the full resolved target before deleting any files.
        if app.resolve().parent.parent==base and app.resolve().parent==run and app.name=='app':
            shutil.rmtree(app)

if __name__=='__main__':
    main()

