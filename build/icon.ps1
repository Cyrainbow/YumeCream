#requires -Version 7.0
# Rebuild the native Windows icon from the approved transparent Cream Cloud artwork.
[CmdletBinding()]
param(
    [string]$Destination=(Join-Path $PSScriptRoot '../src/Art/YumeCream.ico'),
    [string]$WizardDir
)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName WindowsBase,PresentationCore
$master=(Get-Item -LiteralPath (Join-Path $PSScriptRoot '../src/Art/YumeCream-Cloud01.png')).FullName
$original=[Windows.Media.Imaging.BitmapFrame]::Create([uri]$master)
$side=$original.PixelWidth
if($side -ne $original.PixelHeight -or $side -lt 256){throw 'Expected a square, high-resolution RGBA master.'}
$rgba=[Windows.Media.Imaging.FormatConvertedBitmap]::new($original,[Windows.Media.PixelFormats]::Bgra32,$null,0)
$source=[byte[]]::new($side*$side*4)
$rgba.CopyPixels($source,$side*4,0)
if($source[3]){throw 'Expected transparent corners.'}

# Each frame is sampled from the original, never from another icon size.
# Filter premultiplied channels to prevent dark/light fringes at rounded edges.
if(!('YumeCream.IconSampler' -as [type])){
Add-Type -TypeDefinition @"
using System;
namespace YumeCream {
    public static class IconSampler {
        static double Sinc(double x) => Math.Abs(x)<1e-9 ? 1 : Math.Sin(Math.PI*x)/(Math.PI*x);
        static byte Channel(double x) => (byte)Math.Clamp(Math.Round(x),0,255);
        public static byte[] Frame(byte[] bgra,int width,int n) {
            var scale=(double)width/n;
            var values=new double[n*width*4];
            var pixels=new byte[n*n*4];
            // Area-scaled Lanczos 3 with a slight reduction in filter width
            // for small taskbar icons to preserve the highlight on the folded edge.
            double radius=Math.Max(1,scale*(n<=32?.91:1.0));
            var weights=new double[n][];
            var starts=new int[n];
            for(int i=0;i<n;i++){
                double center=(i+.5)*scale-.5;
                int lo=Math.Max(0,(int)Math.Ceiling(center-3*radius));
                int hi=Math.Min(width-1,(int)Math.Floor(center+3*radius));
                var row=weights[i]=new double[hi-lo+1];
                starts[i]=lo;
                double sum=0;
                for(int j=0;j<row.Length;j++){
                    double d=(lo+j-center)/radius;
                    sum+=(row[j]=Sinc(d)*Sinc(d/3));
                }
                for(int j=0;j<row.Length;j++)row[j]/=sum;
            }
            for(int y=0;y<width;y++)for(int x=0;x<n;x++){
                int dst=(y*n+x)*4,src=(y*width+starts[x])*4;
                foreach(double w in weights[x]){
                    double a=w*bgra[src+3];
                    values[dst]+=a*bgra[src]; values[dst+1]+=a*bgra[src+1];
                    values[dst+2]+=a*bgra[src+2]; values[dst+3]+=a;
                    src+=4;
                }
            }
            for(int y=0;y<n;y++)for(int x=0;x<n;x++){
                int dst=(y*n+x)*4,src=(starts[y]*n+x)*4;
                double a=0,b=0,g=0,r=0;
                foreach(double w in weights[y]){
                    b+=w*values[src]; g+=w*values[src+1];
                    r+=w*values[src+2]; a+=w*values[src+3];
                    src+=n*4;
                }
                if(a<.5)continue;
                pixels[dst]=Channel(b/a);pixels[dst+1]=Channel(g/a);
                pixels[dst+2]=Channel(r/a);pixels[dst+3]=Channel(a);
            }
            return pixels;
        }
    }
}
"@
}
function New-IconFrame([int]$Size){
    $data=[YumeCream.IconSampler]::Frame($source,$side,$Size)
    [Windows.Media.Imaging.BitmapSource]::Create($Size,$Size,96,96,[Windows.Media.PixelFormats]::Bgra32,$null,$data,4*$Size)
}
$sizes=16,20,24,28,32,36,40,44,48,56,60,64,72,80,96,128,144,160,192,256
$images=[Collections.Generic.List[byte[]]]::new()
foreach($size in $sizes){
    $encoder=[Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create((New-IconFrame $size)))
    $stream=[IO.MemoryStream]::new()
    try{$encoder.Save($stream); $images.Add($stream.ToArray())}finally{$stream.Dispose()}
}
$buffer=[IO.MemoryStream]::new()
$writer=[IO.BinaryWriter]::new($buffer)
try {
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]$images.Count)
    $offset=6+16*$images.Count
    for($i=0;$i -lt $images.Count;$i++){
        $n=[byte]($sizes[$i]%256)
        $writer.Write($n)
        $writer.Write($n)
        $writer.Write([uint16]0)
        $writer.Write([uint16]1)
        $writer.Write([uint16]32)
        $writer.Write([int]$images[$i].Length)
        $writer.Write([int]$offset)
        $offset+=$images[$i].Length
    }
    foreach($image in $images){$writer.Write($image)}
    $writer.Flush()
    [IO.File]::WriteAllBytes($Destination,$buffer.ToArray())
} finally { $writer.Dispose(); $buffer.Dispose() }

# NSIS welcome and finish pages load a 24-bit Windows bitmap. Render the
# approved icon at twice the design resolution so a scaled wizard stays sharp.
if($WizardDir){
    $visual=[Windows.Media.DrawingVisual]::new()
    $dc=$visual.RenderOpen()
    $paper=[Windows.Media.LinearGradientBrush]::new([Windows.Media.Color]::FromRgb(248,248,249),[Windows.Media.Color]::FromRgb(226,226,231),90)
    $dc.DrawRectangle($paper,$null,[Windows.Rect]::new(0,0,384,820))
    $dc.DrawImage((New-IconFrame 240),[Windows.Rect]::new(72,290,240,240))
    $dc.Close()
    $target=[Windows.Media.Imaging.RenderTargetBitmap]::new(384,820,96,96,[Windows.Media.PixelFormats]::Pbgra32)
    $target.Render($visual)
    $bitmap=[Windows.Media.Imaging.FormatConvertedBitmap]::new($target,[Windows.Media.PixelFormats]::Bgr24,$null,0)
    $encoder=[Windows.Media.Imaging.BmpBitmapEncoder]::new()
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $file=[IO.File]::Create((Join-Path $WizardDir 'wizard.bmp'))
    try{$encoder.Save($file)}finally{$file.Dispose()}
}
