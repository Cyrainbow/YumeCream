#requires -Version 7
<#
.SYNOPSIS
    Exercise a private, empty portable copy on an interactive Windows desktop.
    Example: pwsh -File tests/WindowChecks.ps1 -AppDir .\dist\YumeCream
    Only this test process and its solid white backdrop are manipulated.
    Output under .work includes the two actual composed window images.
    -WindowOnly uses PrintWindow on the same test instance if unrelated
    topmost windows prevent an unobstructed desktop capture.
#>
[CmdletBinding()]
param([string] $AppDir = (Join-Path $PSScriptRoot '../dist/YumeCream'),
      [switch] $WindowOnly,
      [switch] $Baseline)
$ErrorActionPreference = 'Stop'
if (!$IsWindows -or ![Environment]::UserInteractive) { throw 'Needs an interactive Windows desktop.' }
$src = (Get-Item -LiteralPath $AppDir).FullName
if (!(Test-Path -LiteralPath (Join-Path $src 'YumeCream.exe'))) { throw 'Supply the published application directory.' }
$base = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../.work'))
$work = (New-Item -ItemType Directory -Path (Join-Path $base ('window-' + [guid]::NewGuid().ToString('N'))) -Force).FullName
Write-Host "Window check: $work"
$app = (New-Item -ItemType Directory -Path (Join-Path $work 'app')).FullName
# Copy only executable components and the standard runtime language packs. Never recurse into Data.
foreach ($f in Get-ChildItem -LiteralPath $src -File) {
    if ($f.LinkType -or $f.Name -notmatch '^(YumeCream\.exe|YumeCream\.(deps|runtimeconfig)\.json|.+\.dll)$') {continue}
    Copy-Item -LiteralPath $f.FullName -Destination $app
}
foreach ($dir in Get-ChildItem -LiteralPath $src -Directory) {
    if ($dir.LinkType -or $dir.Name -cnotmatch '^[a-z]{2}(-[A-Za-z]{2,4})?$') {continue}
    $pack=New-Item -ItemType Directory -Path (Join-Path $app $dir.Name)
    Get-ChildItem -LiteralPath $dir.FullName -Filter '*.resources.dll' -File |
        Where-Object { !$_.LinkType } | Copy-Item -Destination $pack.FullName
}
$null=New-Item -ItemType File -Path (Join-Path $app 'portable.flag')
Add-Type -AssemblyName System.Drawing.Common
if (!('WindowProbe' -as [type])) {
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class WindowProbe {
    public struct ScreenPoint { public int X,Y; }
    public struct Rect {
        public int L,T,R,B;
        public int Width => R-L;
        public int Height => B-T;
        public override string ToString()=> $"{L},{T} {Width}x{Height}";
    }
    [DllImport("user32")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32")] public static extern uint GetDpiForWindow(IntPtr h);
    [DllImport("user32")] static extern bool SystemParametersInfoW(int id,int arg,out Rect r,int flags);
    [DllImport("user32")] static extern bool GetWindowRect(IntPtr h,out Rect r);
    [DllImport("user32")] static extern IntPtr GetWindow(IntPtr h,int what);
    [DllImport("user32")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32")] public static extern bool IsZoomed(IntPtr h);
    [DllImport("user32")] static extern IntPtr WindowFromPoint(ScreenPoint point);
    [DllImport("user32")] static extern IntPtr GetAncestor(IntPtr h,int type);
    [DllImport("user32")] static extern IntPtr SendMessageTimeoutW(IntPtr h,int msg,IntPtr w,IntPtr l,int flags,uint timeout,out IntPtr result);
    [DllImport("user32")] static extern bool SetWindowPos(IntPtr h,IntPtr after,int x,int y,int w,int hgt,int flags);
    [DllImport("user32")] static extern bool PostMessageW(IntPtr h,int msg,IntPtr w,IntPtr l);
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern IntPtr CreateWindowExW(
        int ex,string cls,string name,uint style,int x,int y,int w,int h,IntPtr owner,IntPtr menu,IntPtr inst,IntPtr data);
    [DllImport("user32")] public static extern bool DestroyWindow(IntPtr h);
    [DllImport("user32")] static extern bool UpdateWindow(IntPtr h);
    [DllImport("dwmapi")] static extern int DwmGetWindowAttribute(IntPtr h, int id,out int value,int len);
    [DllImport("dwmapi")] public static extern int DwmFlush();
    [DllImport("user32")] public static extern bool PrintWindow(IntPtr hwnd,IntPtr dc,uint flags);
    public static Rect Area() {
        if(!SystemParametersInfoW(48,0,out Rect r,0)) throw new Exception("Work area unavailable");
        return r;
    }
    public static Rect Bounds(IntPtr h) {
        if(!GetWindowRect(h,out Rect r)) throw new Exception("Window missing");
        return r;
    }
    public static IntPtr Backdrop(int x,int y,int width,int height) {
        // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW. SS_WHITERECT paints a solid, opaque background.
        var h=CreateWindowExW(0x08000080,"STATIC","",0x90000006,x,y,width,height,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero);
        if(h==IntPtr.Zero) throw new Exception("Could not make test backdrop");
        UpdateWindow(h);
        return h;
    }
    public static void Place(IntPtr h,int x,int y,int w,int height) {
        if(!SetWindowPos(h,(IntPtr)(-1),x,y,w,height,16)) throw new Exception("SetWindowPos failed");
        UpdateWindow(h);
    }
    public static void AlignPair(IntPtr app,IntPtr matte) {
        // WPF can reset its z-order after first layout. Put the two test
        // windows next to each other without giving either keyboard focus.
        const int flags=1|2|16;
        if(!SetWindowPos(app,(IntPtr)(-1),0,0,0,0,flags)||
           !SetWindowPos(matte,app,0,0,0,0,flags)) throw new Exception("Could not align test windows.");
    }
    public static void Zoom(IntPtr h,bool zoom) {
        if(!PostMessageW(h,0x112,(IntPtr)(zoom?0xF030:0xF120),IntPtr.Zero)) throw new Exception("Could not request state");
    }
    public static bool Owns(IntPtr h,int x,int y) {
        return GetAncestor(WindowFromPoint(new ScreenPoint{X=x,Y=y}),2)==h;
    }
    public static int Hit(IntPtr h,int x,int y) {
        if(SendMessageTimeoutW(h,0x84,IntPtr.Zero,(IntPtr)(((y&65535)<<16)|(x&65535)),2,1500,out IntPtr result)==IntPtr.Zero)
            throw new Exception("Window unresponsive during hit test");
        return (int)result;
    }
    // Nothing but these two windows may intersect the captured rectangle above the backdrop.
    public static bool Safe(IntPtr h,IntPtr below,int x,int y,int w,int height) {
        var b=Bounds(below);
        if(!IsWindowVisible(h)||!IsWindowVisible(below)||x<b.L||y<b.T||x+w>b.R||y+height>b.B){
            Console.WriteLine($"Invalid bounds. App {Bounds(h)}, test backdrop {b}");return false;
        }
        int n=0; bool found=false;
        for(IntPtr i=GetWindow(below,3);i!=IntPtr.Zero;i=GetWindow(i,3)) {
            if(++n>1024)return false;
            if(i==h){found=true;continue;}
            if(!IsWindowVisible(i)||!GetWindowRect(i,out Rect r)||r.Width<=0||r.Height<=0) continue;
            if(r.L>=x+w || r.T>=y+height || r.R<=x || r.B<=y) continue;
            if(DwmGetWindowAttribute(i,14,out int hidden,4)==0 && hidden!=0) continue;
            Console.WriteLine($"Capture skipped: another layer intersects the frame at {r}");
            return false;
        }
        if(!found) Console.WriteLine("The test backdrop is above the app.");
        return found;
    }
}
'@
}

function Measure-TestFrame([string]$Name) {
    Start-Sleep -Milliseconds 490
    [WindowProbe]::AlignPair($handle,$matte)
    Start-Sleep -Milliseconds 120
    $null=[WindowProbe]::DwmFlush()
    $r=[WindowProbe]::Bounds($handle)
    if($WindowOnly){
        $bmp=[Drawing.Bitmap]::new($r.Width,$r.Height,[Drawing.Imaging.PixelFormat]::Format32bppRgb)
        try {
            $g=[Drawing.Graphics]::FromImage($bmp)
            try {
                $g.Clear([Drawing.Color]::Black)
                $dc=$g.GetHdc()
                try { if(![WindowProbe]::PrintWindow($handle,$dc,2)){throw 'Window capture failed'} }
                finally { $g.ReleaseHdc($dc) }
            } finally { $g.Dispose() }
            $cuts=foreach($i in 0..3){
                $dx=1-2*($i%2);$dy=1-2*[int]($i -ge 2)
                $ax=if($dx -gt 0){0}else{$r.Width-1}
                $ay=if($dy -gt 0){0}else{$r.Height-1}
                $edge=$bmp.GetPixel(($ax+$dx*90),($ay+2*$dy)).GetBrightness()
                if($edge -lt .05){throw 'Blank window capture'}
                $j=0
                while($j -lt 65 -and $bmp.GetPixel(($ax+$dx*$j),($ay+$dy*$j)).GetBrightness() -lt $edge*.5){$j++}
                $j
            }
            $bmp.Save((Join-Path $work "$Name.png"),[Drawing.Imaging.ImageFormat]::Png)
            Write-Host "$Name $r PrintWindow diagonal cut px TL TR BL BR = $cuts"
            if(!$Baseline -and ($cuts | Where-Object {$_ -lt 2 -or $_ -ge 65} | Measure-Object).Count){throw 'Invalid window corner'}
        } finally { $bmp.Dispose() }
        return
    }
    $x=$r.L-$pad; $y=$r.T-$pad; $w=$r.Width+2*$pad; $h=$r.Height+2*$pad
    if(![WindowProbe]::Safe($handle,$matte,$x,$y,$w,$h)) {throw 'Frame obstructed or outside the isolated background. Capture skipped.'}
    $bmp=[Drawing.Bitmap]::new($w,$h)
    try {
        $g=[Drawing.Graphics]::FromImage($bmp)
        try {$g.CopyFromScreen($x,$y,0,0,$bmp.Size,[Drawing.CopyPixelOperation]::SourceCopy)}
        finally {$g.Dispose()}
        if(![WindowProbe]::Safe($handle,$matte,$x,$y,$w,$h)) {throw 'Window z-order changed, discarding frame.'}
        $white=$bmp.GetPixel(0,0)
        if($white.R -lt 235 -or $white.G -lt 235 -or $white.B -lt 235){throw 'Test backdrop did not render.'}
        # Measure how much more of the background is exposed on each 45 degree
        # diagonal than on the adjacent straight edge. This discounts drop shadows.
        # Light theme now has a solid off-white base. Measure against the
        # actual test matte with a 5-level separation instead of assuming a dark image.
        $threshold=$white.GetBrightness()-5.0/255
        $cuts=foreach($i in 0..3) {
            $dx=1-2*($i%2);$dy=1-2*[int]($i -ge 2)
            $ax=if($dx -gt 0){$pad}else{$w-$pad-1}
            $ay=if($dy -gt 0){$pad}else{$h-$pad-1}
            $diag=-1;$edge=-1
            for($j=0;$j -lt 65;$j++) {
                if($diag -lt 0 -and $bmp.GetPixel(($ax+$dx*$j),($ay+$dy*$j)).GetBrightness() -lt $threshold){$diag=$j}
                if($edge -lt 0 -and $bmp.GetPixel(($ax+$dx*90),($ay+$dy*$j)).GetBrightness() -lt $threshold){$edge=$j}
                if($diag -ge 0 -and $edge -ge 0){break}
            }
            if($diag -lt 0 -or $edge -lt 0){throw 'No measurable app edge'}
            $diag-$edge
        }
        $bmp.Save((Join-Path $work "$Name.png"),[Drawing.Imaging.ImageFormat]::Png)
        Write-Host "$Name $r : diagonal cut px TL TR BL BR = $cuts"
        if(!$Baseline -and ($cuts | Measure-Object -Minimum).Minimum -lt 2){throw 'A corner looks square'}
    } finally {$bmp.Dispose()}
}

$process=$null;$matte=[IntPtr]::Zero
$old=[WindowProbe]::SetThreadDpiAwarenessContext([IntPtr](-4))
try {
    $area=[WindowProbe]::Area()
    $exe=Join-Path $app 'YumeCream.exe'
    $process=Start-Process -FilePath $exe -WorkingDirectory $app -WindowStyle Hidden -PassThru
    $null=$process.WaitForInputIdle(6000)
    for($i=0;$i -lt 120;$i++) {
        $process.Refresh()
        if($process.HasExited){throw "Test copy exited: $($process.ExitCode)"}
        if($process.MainWindowTitle -eq 'YumeCream'){break}
        Start-Sleep -Milliseconds 60
    }
    if($process.MainWindowTitle -ne 'YumeCream'){throw 'Main window not found'}
    $handle=$process.MainWindowHandle
    $ratio=[WindowProbe]::GetDpiForWindow($handle)/96.0
    $pad=[int](18*$ratio)
    $width=[Math]::Min([int](1370*$ratio),[int]($area.Width-4*$pad))
    $height=[Math]::Min([int](900*$ratio),[int]($area.Height-4*$pad))
    if($width -lt 840*$ratio -or $height -lt 556*$ratio){throw 'Not enough room for isolated window and background'}
    $px=[int]($area.L+($area.Width-$width)/2);$py=[int]($area.T+($area.Height-$height)/2)
    $matte=[WindowProbe]::Backdrop(($px-$pad),($py-$pad),($width+2*$pad),($height+2*$pad))
    [WindowProbe]::Place($matte,($px-$pad),($py-$pad),($width+2*$pad),($height+2*$pad))
    [WindowProbe]::Place($handle,$px,$py,$width,$height)
    Write-Host "DPI scale $ratio. Work area $area"
    Measure-TestFrame normal
    $midX=[int]($px+$width/2);$midY=[int]($py+$height/2)
    $hits=@([WindowProbe]::Hit($handle,($px+2),$midY),
            [WindowProbe]::Hit($handle,$midX,($py+2)),
            [WindowProbe]::Hit($handle,($px+$width-3),$midY),
            [WindowProbe]::Hit($handle,$midX,($py+$height-3)),
            [WindowProbe]::Hit($handle,$midX,($py+[int](16*$ratio))))
    Write-Host "Hit tests left/top/right/bottom/caption $hits"
    if(!$Baseline -and ($hits -join ',') -ne '10,12,11,15,2'){throw 'One or more resize/drag hit targets are missing'}
    [WindowProbe]::Zoom($handle,$true)
    Start-Sleep -Milliseconds 400
    $max=[WindowProbe]::Bounds($handle)
    if(![WindowProbe]::IsZoomed($handle) -or $max.Width -lt $area.Width-2 -or $max.Height -lt $area.Height-2) {throw "Maximize failed: $max"}
    Write-Host "Maximized $max"
    if(!$Baseline) {
        foreach($edge in @('L','T','R','B')) {
            if([Math]::Abs($max.$edge-$area.$edge) -gt 2){throw "Maximized bounds $max do not match work area $area"}
        }
    }
    foreach($x in @($area.L,($area.R-1))) {
        foreach($y in @($area.T,($area.B-1))) {
            if(![WindowProbe]::Owns($handle,$x,$y)) {throw "Work area corner not covered at $x,$y"}
        }
    }
    [WindowProbe]::Zoom($handle,$false)
    Start-Sleep -Milliseconds 400
    $r=[WindowProbe]::Bounds($handle)
    if([WindowProbe]::IsZoomed($handle) -or [Math]::Abs($r.Width-$width) -gt 2 -or [Math]::Abs($r.Height-$height) -gt 2){throw "Restore failed: $r"}
    Write-Host "Restored $r"
    $smallW=[Math]::Min([int]($width-24),[int](886*$ratio))
    $smallH=[Math]::Min([int]($height-10),[int](608*$ratio))
    [WindowProbe]::Place($handle,($px+24),($py+10),$smallW,$smallH)
    Measure-TestFrame resized
    if([Math]::Abs([WindowProbe]::Bounds($handle).Width-$smallW) -gt 2){throw 'Resize failed'}
}
finally {
    if($matte -ne [IntPtr]::Zero){$null=[WindowProbe]::DestroyWindow($matte)}
    if($old -ne [IntPtr]::Zero){$null=[WindowProbe]::SetThreadDpiAwarenessContext($old)}
    if($process -and !$process.HasExited) {
        $null=$process.CloseMainWindow()
        if(!$process.WaitForExit(5000)){ $process.Kill(); throw 'Test copy did not exit normally.' }
        if($process.ExitCode -ne 0){throw "Exit code $($process.ExitCode)"}
    }
    # Keep the recorded evidence, release only the private copy created above.
    $dir=Get-Item -LiteralPath $app
    if($dir.FullName -eq [IO.Path]::GetFullPath((Join-Path $work 'app')) -and
        !$dir.LinkType -and !$dir.Parent.LinkType -and $dir.Parent.Parent.FullName -eq $base -and
        $dir.Parent.Name -match '^window-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $dir.FullName -Recurse -Force
    }
}
Write-Host 'PASS normal, maximize, restore, resize, exit'
