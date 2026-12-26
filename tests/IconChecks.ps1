#requires -Version 7.0
<#
.SYNOPSIS
  Compare A4 against the actual HICON returned by Windows at every bundled size.
  All PE files are read as data only. No installation, launch or shell cache changes.
.EXAMPLE
  pwsh -File tests/IconChecks.ps1 -Ico src/Art/YumeCream.ico -Exe dist/YumeCream/YumeCream.exe -Setup dist/YumeCream-0.2.8-Setup.exe
#>
[CmdletBinding()]
param(
    [string] $Ico = (Join-Path $PSScriptRoot '../src/Art/YumeCream.ico'),
    [Parameter(Mandatory)] [string] $Exe,
    [string] $Setup,
    [string] $Uninstaller
)
$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw 'Run on Windows.' }
Add-Type -AssemblyName WindowsBase,PresentationCore
if (!('YumeIconProbe' -as [type])) {
Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Runtime.InteropServices;
public static class YumeIconProbe {
    [DllImport("user32.dll", CharSet=CharSet.Unicode)]
    static extern uint PrivateExtractIcons(string path,int index,int width,int height,out IntPtr icon,out uint id,uint count,uint flags);
    [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr icon);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern IntPtr LoadLibraryEx(string path,IntPtr file,uint flags);
    [DllImport("kernel32.dll")] static extern bool FreeLibrary(IntPtr module);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern IntPtr FindResource(IntPtr module,IntPtr name,IntPtr type);
    [DllImport("kernel32.dll")] static extern uint SizeofResource(IntPtr module,IntPtr resource);
    [DllImport("kernel32.dll")] static extern IntPtr LoadResource(IntPtr module,IntPtr resource);
    [DllImport("kernel32.dll")] static extern IntPtr LockResource(IntPtr data);

    // Index zero is the image used by plain shell shortcuts. Confirm that
    // Windows actually selected the intended RT_ICON, not a resized fallback.
    public static IntPtr Extract(string path,int n,byte[] expected) {
        if (PrivateExtractIcons(path,0,n,n,out var icon,out var id,1,0)!=1 || icon==IntPtr.Zero)
            throw new InvalidDataException("No HICON");
        if (expected==null) return icon;  // A standalone ICO has no resource ID.
        try {
            var module=LoadLibraryEx(path,IntPtr.Zero,0x22); // DATAFILE | IMAGE_RESOURCE
            if (module==IntPtr.Zero) throw new InvalidDataException("PE unreadable");
            try {
                if (id>65535) throw new InvalidDataException("No resource ID");
                var r=FindResource(module,(IntPtr)id,(IntPtr)3); // RT_ICON
                if (r==IntPtr.Zero) throw new InvalidDataException("RT_ICON missing");
                uint size=SizeofResource(module,r);
                if (size!=expected.Length) throw new InvalidDataException($"RT_ICON {id} is {size} bytes, expected {expected.Length}");
                var p=LockResource(LoadResource(module,r));
                if (p==IntPtr.Zero) throw new InvalidDataException("RT_ICON unreadable");
                var bytes=new byte[size];
                Marshal.Copy(p,bytes,0,bytes.Length);
                if (!bytes.AsSpan().SequenceEqual(expected)) throw new InvalidDataException($"RT_ICON {id} differs from ICO");
            } finally { FreeLibrary(module); }
            return icon;
        } catch { DestroyIcon(icon); throw; }
    }

    // Compare the displayed pixels with an independent box average of the
    // original A4 artwork. Work in premultiplied BGRA, including alpha.
    public static string Measure(byte[] original,int width,byte[] icon,int n) {
        double error=0,coverage=0;
        int soft=0;
        var bins=new double[n*n*4];
        for (int y=0;y<width;y++)
        for (int x=0;x<width;x++) {
            int ix=Math.Min(n-1,(2*x+1)*n/(2*width)),iy=Math.Min(n-1,(2*y+1)*n/(2*width));
            int start=4*(iy*n+ix);
            for (int c=0;c<4;c++) bins[start+c]+=original[4*(y*width+x)+c];
        }
        int Boundary(int i) => (2*i*width+n-1)/(2*n);
        for (int y=0;y<n;y++)
        for (int x=0;x<n;x++) {
            int k=4*(y*n+x);
            int area=(Boundary(x+1)-Boundary(x))*(Boundary(y+1)-Boundary(y));
            for (int c=0;c<4;c++) error+=Math.Abs(bins[k+c]/area-icon[k+c]);
            byte alpha=icon[k+3];
            coverage+=alpha/255.0;
            if (alpha>0 && alpha<255) soft++;
            if ((x==0||x==n-1) && (y==0||y==n-1) && alpha>4)
                throw new InvalidDataException("Opaque corner");
        }
        coverage/=n*n;
        error/=n*n*4;
        // Check the stem's contrast and its sharpest single-pixel transition
        // on each side. An image enlarged from a tiny frame loses these edges.
        int row=4*n*(int)(n*.70);
        int G(int x)=>icon[row+4*x+1];
        double contrast=(G(n/2-1)+G(n/2)-G(n/4)-G(3*n/4))/2.0;
        int left=0,right=0;
        for(int x=n/4;x<n/2;x++) left=Math.Max(left,G(x+1)-G(x));
        for(int x=n/2;x<3*n/4;x++) right=Math.Max(right,G(x)-G(x+1));
        var edge=Math.Min(left,right);
        string report=$"MAE={error:F2} alphaCoverage={coverage:P1} softPixels={soft} contrast={contrast:F0} edge={edge}";
        // Allow normal resampling differences, especially when the Y spans
        // only a few pixels. Reject a different mark, halo or softened edges.
        double maxError=n<=32 ? 6 : n<=96 ? 4 : 1.8;
        if (coverage<.72||coverage>.82||soft<n||error>maxError||contrast<150||edge<70)
            throw new InvalidDataException("A4 similarity, alpha or edge check failed: "+report);
        return report;
    }
    public static bool SamePixels(byte[] a,byte[] b)=>a!=null && a.AsSpan().SequenceEqual(b);
}
'@
}

function Get-IconPixels([Windows.Media.Imaging.BitmapSource]$Image, [int]$Size) {
    if ($Image.PixelWidth -ne $Size -or $Image.PixelHeight -ne $Size) { throw "Expected a $Size px square" }
    $converted=[Windows.Media.Imaging.FormatConvertedBitmap]::new($Image,[Windows.Media.PixelFormats]::Pbgra32,$null,0)
    $pixels=[byte[]]::new(4*$Size*$Size)
    $converted.CopyPixels($pixels,4*$Size,0)
    return ,$pixels
}

$master=(Get-Item -LiteralPath (Join-Path $PSScriptRoot '../src/Art/YumeCream-A4.png')).FullName
if ((Get-FileHash -LiteralPath $master -Algorithm SHA256).Hash -ne 'A57E0CDE60DB8BE8C7517F8A54BEF3B3F79D1AA5B609FB36866AE65ECCDD9247') {
    throw 'Unexpected A4 artwork. Check the design original before updating this fingerprint.'
}
$source=[Windows.Media.Imaging.BitmapFrame]::Create([uri]$master)
$original=Get-IconPixels $source $source.PixelWidth

$files=@($Ico,$Exe,$Setup,$Uninstaller) | Where-Object {$_} | ForEach-Object {(Get-Item -LiteralPath $_).FullName}
$icoBytes=[IO.File]::ReadAllBytes($files[0])
$count=[BitConverter]::ToUInt16($icoBytes,4)
if ([BitConverter]::ToUInt32($icoBytes,0) -ne 65536 -or 6+16*$count -gt $icoBytes.Length) { throw 'Invalid ICO header.' }
$frames=@{}
for ($i=0;$i -lt $count;$i++) {
    $p=6+16*$i
    $size=[int]$icoBytes[$p]
    if ($icoBytes[$p+1] -ne $size -or [BitConverter]::ToUInt16($icoBytes,$p+6) -ne 32) { throw "Invalid ICO entry $i" }
    if (!$size) {$size=256}
    if ($frames.ContainsKey($size)) { throw "Duplicate ICO entry $size" }
    $length=[BitConverter]::ToInt32($icoBytes,$p+8)
    $offset=[BitConverter]::ToInt32($icoBytes,$p+12)
    if ($offset -lt 6+16*$count -or $length -lt 1 -or $length -gt $icoBytes.Length-$offset) { throw "Invalid ICO offset $offset" }
    $frame=[byte[]]::new($length)
    [Array]::Copy($icoBytes,$offset,$frame,0,$length)
    $frames[$size]=$frame
}
foreach ($size in 16,20,24,28,32,36,40,44,48,56,60,64,72,80,96,128,144,160,192,256) {
    if (!$frames.ContainsKey($size)) { throw "Missing required $size px image" }
}

Write-Output ('Windows icon index 0: '+(($files|ForEach-Object {[IO.Path]::GetFileName($_)}) -join ', '))
$errors=[Collections.Generic.List[string]]::new()
foreach ($size in ($frames.Keys|Sort-Object)) {
    $reference=$null
    $report=''
    for ($index=0;$index -lt $files.Count;$index++) {
        $path=$files[$index]
        try {
            $bytes=$null
            if ($index) { $bytes=$frames[$size] }
            $h=[YumeIconProbe]::Extract($path,$size,$bytes)
            try {
                $image=[Windows.Interop.Imaging]::CreateBitmapSourceFromHIcon($h,[Windows.Int32Rect]::Empty,[Windows.Media.Imaging.BitmapSizeOptions]::FromEmptyOptions())
                $pixels=Get-IconPixels $image $size
            } finally { [void][YumeIconProbe]::DestroyIcon($h) }
            if (!$index) {
                $reference=$pixels
                $report=[YumeIconProbe]::Measure($original,$source.PixelWidth,$pixels,$size)
            } elseif (![YumeIconProbe]::SamePixels($reference,$pixels)) { throw 'HICON pixels differ from ICO' }
        } catch {
            $errors.Add(('{0} {1}px - {2}' -f [IO.Path]::GetFileName($path),$size,$_.Exception.GetBaseException().Message))
        }
    }
    if ($report) { Write-Output ("{0,3}px {1}" -f $size,$report) }
}
if ($errors.Count) { throw ($errors -join [Environment]::NewLine) }
Write-Output ("PASS {0} A4 sizes x {1} executables. Matching RT_ICON bytes and Windows pixels." -f $count,($files.Count-1))
