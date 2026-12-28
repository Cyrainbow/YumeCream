using System.Diagnostics;
using AnimeDesk;

internal static class PlaybackClaimChecks
{
    internal static void Run(string tmp,Action<bool,string> check)
    {
        var path=Path.Combine(tmp,"Show","Episode 12.mkv");
        var selected=new MediaFile{Path=path,Fingerprint="active"};
        var current=new Episode{Files=[selected]};
        var other=new Episode();
        var season=new Season{Episodes=[current,other]};
        var state=new LibraryState{Seasons=[season]};
        string alias=Path.Combine(tmp,"Show","discard","..","Episode 12.mkv").Replace('\\','/').ToUpperInvariant();
        void Verify(bool expected,string operation)
        {
            var result=MediaPathClaims.IsConflicted(state,selected);
            var full=new MediaPathClaims(state).Conflicted(selected.Path);
            check(result==expected&&result==full,$"playback ownership {operation} expected={expected} actual={result} full={full}");
        }
        Verify(false,"first lookup");
        other.Files.Add(new(){Path=alias});
        Verify(true,"alias added while awaiting");
        check(selected.Problem==""&&other.Files[0].Problem=="","preflight must not write conflict flags");
        other.Files.Clear();
        Verify(false,"alias removed");
        state.IgnoredPaths.Add(@"\\?\"+path);
        Verify(true,"ignored via extended spelling");
        state.IgnoredPaths.Clear();
        Verify(false,"no longer ignored");
        var previous=new MediaFile{Path=alias,Fingerprint="old"};
        other.DetachedVersions=[new(previous,true)];
        Verify(true,"unconfirmed parked version");
        selected.ConfirmedReplacementPath=@"\\?\"+path;
        Verify(false,"confirmed replacement");
        previous.Fingerprint="";
        Verify(true,"unknown parked content");
        previous.Fingerprint=selected.Fingerprint;
        Verify(true,"same parked content");
        previous.Fingerprint="old";
        selected.Pending=true;
        selected.PendingReplacement=new(alias,"active");
        Verify(false,"valid pending replacement");
        selected.PendingReplacement=new(alias,"old");
        Verify(true,"stale replacement evidence");
        selected.PendingReplacement=null;
        selected.Reason=MediaPathClaims.Replacement;
        Verify(false,"legacy pending row");
        other.DetachedVersions.Add(new(new(){Path=path,Fingerprint="old-2"},false));
        Verify(true,"second parked version");
        previous.ExcludedDuplicate=true;
        Verify(false,"rejected duplicate excluded");
        other.DetachedVersions=[new(new(){Path="",Overwritten=new(path,"")},false)];
        selected.Pending=false;
        selected.ConfirmedReplacementPath=null;
        other.Files.AddRange([new(){Path=path+"1"},new(){Path=path+"1"}]);
        Verify(false,"unrelated conflict and dormant overwrite");
        check(other.Files.All(f=>f.Problem==""),"unrelated conflicts must remain untouched");
        state.IgnoredPaths.Add(path);
        current.Files.Clear();
        Verify(false,"path conflict guard does not infer a missing owner");
        Aliases(check);

        var (small,last)=Library(1200);
        for(int i=0;i<3;i++)Pair(small,last);
        long before=GC.GetAllocatedBytesForCurrentThread();
        for(int i=0;i<4;i++)Pair(small,last);
        long bytes=GC.GetAllocatedBytesForCurrentThread()-before;
        check(bytes<64*1024,$"four playback pre/post pairs on 1,200 files must allocate under 64 KiB, actual={bytes} bytes");
        if(Environment.GetEnvironmentVariable("YUMECREAM_CLAIM_BENCH")=="1"){
            Benchmark(true);
            Benchmark(false);
        }
    }

    static void Aliases(Action<bool,string> check)
    {
        // Purely lexical. No device or network path is opened here.
        string[] forms=[@"D:\Show\12.mkv",@"\\?\d:\show\12.mkv",@"D:/Show/./12.mkv",
            @"D:\wrong\..\Show\12.mkv",@"D:\Show\12.mkv\child\..",@"D:\Show\12.mkv\.",
            @"D:\Show\\12.mkv",@"D:\Show\12.mkv\",@"D:\Other\12.mkv",@"D:\Show\13.mkv",
            @"D:\a\..\..\Show\12.mkv",@"D:\Show\12.mkv\foo\bar\..\..\.",
            @"\\storage\share\Show\12.mkv",@"\\?\UNC\STORAGE\share\Show\12.mkv",
            @"\\storage\share\..\Show\12.mkv",@"//STORAGE/share/Show//12.mkv",
            @"\\?\D:\Show\..\Show\12.mkv",@"\\?\D:\Show \12.mkv",
            @"\\?\D:\Show.\12.mkv",@"D:\Show.\12.mkv",@"\\.\pipe\12.mkv","", "relative"];
        var first=new MediaFile();
        var other=new MediaFile();
        var state=new LibraryState{Seasons=[new(){Episodes=[new(){Files=[first,other]}]}]};
        for(int i=0;i<forms.Length;i++)
        for(int j=0;j<forms.Length;j++){
            first.Path=forms[i];other.Path=forms[j];
            bool reference=new MediaPathClaims(state).Conflicted(first.Path);
            bool result=MediaPathClaims.IsConflicted(state,first);
            check(reference==result,$"path forms {i}/{j} expected={reference} actual={result}");
        }
    }

    // Equal episode names across different series are intentional. A portion
    // of the library uses old path spellings, ignore rules and parked versions.
    static (LibraryState,MediaFile) Library(int files)
    {
        var state=new LibraryState();
        for(int i=0;i<files/12;i++){
            var season=new Season();
            state.Seasons.Add(season);
            string dir=$@"D:\Animation\Series-{i:D5}";
            if(i%16==1)dir=@"\\?\"+dir;
            else if(i%31==2)dir+=@"\old\..";
            if(i%5==0)state.IgnoredPaths.Add(dir+@"\Extras\12.mkv");
            for(int n=1;n<=12;n++){
                var ep=new Episode{Number=n,Files=[new(){Path=$@"{dir}\{n:D2}.mkv"}]};
                if(n==1&&i%7==0)ep.DetachedVersions=[new(new(){Path=dir+@"\Older\12.mkv",Fingerprint="parked"},false)];
                season.Episodes.Add(ep);
            }
        }
        return (state,state.Seasons[^1].Episodes[^1].Files[0]);
    }

    static void Pair(LibraryState state,MediaFile selected)
    {
        if(MediaPathClaims.IsConflicted(state,selected)||MediaPathClaims.IsConflicted(state,selected))
            throw new InvalidOperationException("unexpected synthetic ownership conflict");
    }

    // Set YUMECREAM_CLAIM_BENCH=1 in a Release build. Replay the former
    // three full passes alongside today's two non-mutating lookups.
    static void Benchmark(bool full)
    {
        foreach(int files in new[]{1200,12000,60000}){
            var (state,selected)=Library(files);
            void Play(){
                if(!full){Pair(state,selected);return;}
                MediaPathClaims.MarkConflicts(state);
                if(new MediaPathClaims(state).Conflicted(selected.Path)||new MediaPathClaims(state).Conflicted(selected.Path))
                    throw new InvalidOperationException("unexpected synthetic ownership conflict");
            }
            Play();Play();
            var times=new double[3];
            var bytes=new long[3];
            for(int i=0;i<times.Length;i++){
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                long start=GC.GetAllocatedBytesForCurrentThread();
                long ticks=Stopwatch.GetTimestamp();
                Play();
                times[i]=Stopwatch.GetElapsedTime(ticks).TotalMilliseconds;
                bytes[i]=GC.GetAllocatedBytesForCurrentThread()-start;
            }
            Console.WriteLine($"Playback claims files={files} full={full} milliseconds={string.Join(",",times)} " +
                $"bytes={string.Join(",",bytes)} medians={times.Order().ElementAt(1):F4} ms {bytes.Order().ElementAt(1)} bytes");
        }
    }
}
