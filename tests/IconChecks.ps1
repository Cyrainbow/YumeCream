#requires -Version 7.0
<#
.SYNOPSIS
  Compare Cream Cloud 01 against the HICON returned by Windows at every bundled size.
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
    // approved artwork. Work in premultiplied BGRA, including alpha.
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
        // Cross both the bright crown and the shaded fold vertically.
        // The cloud must be opaque and warmer than the dark blue plate.
        int At(int y)=>4*(n*y+n/2);
        int G(int y)=>icon[At(y)+1];
        int top=n/8,mid=n/2,bottom=n-1-top;
        if(icon[At(mid)+3]!=255 || icon[At(mid)+2]<=icon[At(mid)] ||
           icon[At(top)]-icon[At(top)+2]<30 || icon[At(bottom)]-icon[At(bottom)+2]<30)
            throw new InvalidDataException("Expected an opaque cream cloud on a midnight blue tile");
        double contrast=G(mid)-(G(top)+G(bottom))/2.0;
        int upper=0,lower=0;
        for(int y=top;y<mid;y++) upper=Math.Max(upper,G(y+1)-G(y));
        for(int y=mid;y<bottom;y++) lower=Math.Max(lower,G(y)-G(y+1));
        var edge=Math.Min(upper,lower);
        string report=$"MAE={error:F2} alphaCoverage={coverage:P1} softPixels={soft} contrast={contrast:F0} edge={edge}";
        // Reject a different mark, halo or softened edges.
        double maxError=n<=32 ? 6 : n<=96 ? 4 : 1.8;
        if (coverage<.72||coverage>.82||soft<n||error>maxError||contrast<150||edge<70)
            throw new InvalidDataException("Cloud 01 similarity, alpha or edge check failed: "+report);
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

$master=(Get-Item -LiteralPath (Join-Path $PSScriptRoot '../src/Art/YumeCream-Cloud01.png')).FullName
if ((Get-FileHash -LiteralPath $master -Algorithm SHA256).Hash -ne '1282941BE883C5D5F23B35E2DD33CA6EF46E44F1EF8CBE591FE7BE36119EBF7A') {
    throw 'Unexpected Cream Cloud artwork. Check the design original before updating this fingerprint.'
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
Write-Output ("PASS {0} Cloud 01 sizes x {1} executables. Matching RT_ICON bytes and Windows pixels." -f $count,($files.Count-1))
