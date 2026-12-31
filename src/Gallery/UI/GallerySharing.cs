using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace AnimeDesk;

internal sealed class GallerySharing(GalleryArchive catalog,Func<GalleryItem,string> resolve,
    Func<bool> privacy,Action<string> notify)
{
    string Current(GalleryItem item)
    {
        if(!catalog.IsCurrent(item)||resolve(item) is not {Length:>0} path||!File.Exists(path))
            throw new IOException("找不到图片，请重新定位。");
        return path;
    }

    internal void Locate(GalleryItem item)
    {
        var explorer=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe");
        var start=new ProcessStartInfo(explorer){UseShellExecute=false,Arguments="/select,\""+Current(item)+"\""};
        Process.Start(start)?.Dispose();
    }

    internal async Task Copy(GalleryItem item,CancellationToken token)
    {
        try{
            string path=Current(item);
            var image=await Task.Run(()=>{
                using var stream=File.OpenRead(path);
                return GalleryBitmap.Read(stream);
            },token);
            if(token.IsCancellationRequested||Current(item)!=path)return;
            Clipboard.SetImage(image.Pixels);
            notify("已复制图片");
        }catch(Exception){if(!token.IsCancellationRequested)notify("未能复制，请检查原图和剪贴板");}
    }

    internal void SaveAs(GalleryItem item)
    {
        var save=new SaveFileDialog{OverwritePrompt=false,FileName=Path.GetFileName(item.Path),Filter="原始图片|*.*",AddToRecent=!privacy()};
        if(save.ShowDialog()!=true)return;
        try{
            if(File.Exists(save.FileName)){notify("请选择新文件名，已有文件不会被覆盖。");return;}
            if(!CaptureExport.Copy(Current(item),save.FileName,overwrite:false))notify("原图已在这里");
            else notify("已另存原图");
        }catch(Exception){notify("请检查存储位置并使用新文件名，避免覆盖已有文件。");}
    }

    internal Task Export(IReadOnlyList<GalleryItem> items,string folder,CancellationToken token)
    {
        catalog.RequireCurrent(items);
        return Task.Run(()=>{
            foreach(var item in items){
                token.ThrowIfCancellationRequested();
                string path=resolve(item);
                if(!File.Exists(path))throw new IOException("部分图片已失联，已完成的导出会保留。");
                string dest=Path.Combine(folder,Path.GetFileName(path));
                for(int index=2;File.Exists(dest);index++)
                    dest=Path.Combine(folder,$"{Path.GetFileNameWithoutExtension(path)} ({index}){Path.GetExtension(path)}");
                CaptureExport.Copy(path,dest,overwrite:false);
            }
        },token);
    }
}
