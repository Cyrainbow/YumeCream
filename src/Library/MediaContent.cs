using System.Buffers;
using System.IO;
using System.Security.Cryptography;

namespace AnimeDesk;

// An immutable observation for one open. The caller retains the read handle
// until the decoder is done, including the gap between verification and load.
internal readonly record struct MediaContent(string Path,long Size,string Fingerprint)
{
    internal static MediaContent Of(MediaFile file)=>new(file.Path,file.Size,file.Fingerprint);

    // A matching path and file length alone cannot prove identity.
    internal bool Matches(string sample,long length)=>
        !string.IsNullOrWhiteSpace(Fingerprint)&&Fingerprint==sample&&(Size<=0||Size==length);

    internal async Task<IDisposable> AcquireAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(!FolderBindings.CanUse(Path)||string.IsNullOrWhiteSpace(Fingerprint))
            throw new InvalidOperationException("请先重新扫描，核对视频路径和版本。");
        var opening=Task.Run(Open,token);
        try{return await opening.WaitAsync(TimeSpan.FromSeconds(5),token).ConfigureAwait(false);}
        catch(Exception ex){
            // A disconnected drive can outlive the caller's timeout.
            _=opening.ContinueWith(t=>{
                if(t.IsCompletedSuccessfully)t.Result.Dispose();
                else _=t.Exception;
            },CancellationToken.None,TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
            if(ex is IOException or TimeoutException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                throw new InvalidOperationException("暂时无法读取视频，请检查磁盘连接或等待写入完成后再试。");
            throw;
        }
    }

    FileStream Open()
    {
        var input=Read(Path);
        try{
            var length=input.Length;
            if(length==0)throw new IOException();
            if(!Matches(Sample(input,length),length))
                throw new InvalidOperationException("视频内容已变化，请重新扫描或重新添加文件。原进度已保留。");
            return input;
        }catch{input.Dispose();throw;}
    }

    internal static FileStream Read(string path)=>
        new(path,FileMode.Open,FileAccess.Read,FileShare.Read,1,FileOptions.RandomAccess);

    internal static string Sample(Stream input,long size)
    {
        // Read at most 192 KiB from each new video. A sampled signature alone
        // never resolves a one-to-many conflict.
        const int chunk=65536;
        int count=(int)Math.Min(size,chunk*3);
        var rented=ArrayPool<byte>.Shared.Rent(count);
        try{
            var bytes=rented.AsSpan(0,count);
            if(size<=count)input.ReadExactly(bytes);
            else{
                input.ReadExactly(bytes[..chunk]);
                input.Position=size/2-chunk/2;input.ReadExactly(bytes.Slice(chunk,chunk));
                input.Position=size-chunk;input.ReadExactly(bytes[(chunk*2)..]);
            }
            return size+"-"+Convert.ToHexString(SHA256.HashData(bytes));
        }finally{ArrayPool<byte>.Shared.Return(rented,clearArray:true);}
    }
}
