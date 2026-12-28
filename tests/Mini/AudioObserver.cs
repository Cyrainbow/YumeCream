using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace YumeCream.MiniTests;

// Out-of-process WASAPI check. Never request audio buffers, change device
// settings or write endpoint/session identifiers to the test report.
// Windows SDK mmdeviceapi.h, audioclient.h, audiopolicy.h define these COM slots.
// Raw pointers keep session lifetimes independent between enumeration and callbacks.
[ComVisible(true), Guid("641DD20B-4D41-49CC-ABA3-174B9477BB08"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IAudioSessionNotification
{
    [PreserveSig] int OnSessionCreated(nint p);
}

[ComVisible(true), ClassInterface(ClassInterfaceType.None)]
public sealed class Listener : IAudioSessionNotification
{
    internal readonly ConcurrentQueue<nint> Added = new();
    public int OnSessionCreated(nint p)
    {
        if (p != 0) { Marshal.AddRef(p); Added.Enqueue(p); }
        return 0;
    }
}

internal static unsafe class AudioObserver
{
    [DllImport("ole32")] static extern int CoInitializeEx(nint reserved, uint flags);
    [DllImport("ole32")] static extern void CoUninitialize();
    [DllImport("ole32")] static extern int CoCreateInstance(ref Guid clsid, nint outer, int context, ref Guid iid, out nint value);
    static readonly Guid DevicesClass = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    static readonly Guid DevicesInterface = new("A95664D2-9614-4F35-A746-DE8DB63617E6");
    static readonly Guid SessionManager = new("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");
    static readonly Guid SessionControl2 = new("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D");
    static readonly Guid AudioClient = new("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2");
    static int target;
    static int errorCount, endpointChanges, activeHits, notificationHits, enumerationHits, initialCount, minCount=int.MaxValue, maxCount, polls, rescans;
    static string? errorCode;
    static string? firstErrorStage;
    static bool timedOut;
    static readonly Dictionary<string,nint> managers = new(StringComparer.OrdinalIgnoreCase);
    static readonly HashSet<string> sessions = new(StringComparer.Ordinal);
    static readonly Listener listener = new();
    static nint notification;
    static readonly Stopwatch elapsed = Stopwatch.StartNew();
    static void Check(int status) { if(status<0) Marshal.ThrowExceptionForHR(status); }
    static void Error(Exception e, string stage)
    {
        errorCount++;
        firstErrorStage ??= stage;
        errorCode ??= e.HResult.ToString("X8");
    }
    static void Release(nint p) { if (p!=0) Marshal.Release(p); }
    static nint V(nint p,int slot) => (*(nint**)p)[slot];
    static nint Activate(nint device,Guid id)
    {
        nint result=0;
        Check(((delegate* unmanaged[Stdcall]<nint,Guid*,int,nint,nint*,int>)V(device,3))(device,&id,23,0,&result));
        return result;
    }
    static string GetString(nint obj, int slot)
    {
        nint value=0;
        Check(((delegate* unmanaged[Stdcall]<nint,nint*,int>)V(obj,slot))(obj,&value));
        try { return Marshal.PtrToStringUni(value) ?? throw new InvalidOperationException(); }
        finally { Marshal.FreeCoTaskMem(value); }
    }
    static int GetInt(nint obj, int slot)
    {
        int n=0;
        Check(((delegate* unmanaged[Stdcall]<nint,int*,int>)V(obj,slot))(obj,&n));
        return n;
    }
    static nint At(nint obj, int index)
    {
        nint item=0;
        Check(((delegate* unmanaged[Stdcall]<nint,int,nint*,int>)V(obj,4))(obj,index,&item));
        return item;
    }
    static void Inspect(nint session, bool fromCallback)
    {
        nint detail=0;
        try
        {
            Guid control=SessionControl2;
            Check(Marshal.QueryInterface(session,in control,out detail));
            int pid=GetInt(detail,14); // GetProcessId
            if(pid!=target) return;
            if(fromCallback) notificationHits++; else enumerationHits++;
            sessions.Add(GetString(detail,13)); // Target only. Do not log names or identifiers.
            if(GetInt(detail,3)==1) activeHits++;
        }
        catch(Exception e) { Error(e,"inspect"); }
        finally { Release(detail); Release(session); }
    }
    static void Drain()
    {
        while(listener.Added.TryDequeue(out nint p)) Inspect(p,true);
    }
    static void Scan(nint manager)
    {
        nint list=0;
        Check(((delegate* unmanaged[Stdcall]<nint,nint*,int>)V(manager,5))(manager,&list));
        try
        {
            int count=GetInt(list,3); // arms notifications on first GetCount
            for(int i=0;i<count;i++) Inspect(At(list,i),false);
        }
        finally { Release(list); }
    }
    static void Remove(string id)
    {
        var manager=managers[id];
        managers.Remove(id);
        try { Check(((delegate* unmanaged[Stdcall]<nint,nint,int>)V(manager,7))(manager,notification)); }
        catch(Exception e){ Error(e,"unregister"); }
        finally { Release(manager); }
    }
    static void Refresh(nint devices)
    {
        nint list=0;
        Check(((delegate* unmanaged[Stdcall]<nint,int,uint,nint*,int>)V(devices,3))(devices,0,1,&list));
        try
        {
            var found=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int n=GetInt(list,3);
            for(int i=0;i<n;i++)
            {
                nint dev=0,manager=0;
                try
                {
                    dev=At(list,i);
                    string id=GetString(dev,5);
                    found.Add(id);
                    if(managers.ContainsKey(id)) continue;
                    manager=Activate(dev,SessionManager);
                    Check(((delegate* unmanaged[Stdcall]<nint,nint,int>)V(manager,6))(manager,notification));
                    managers.Add(id,manager);
                    manager=0;
                    if(rescans!=0) endpointChanges++;
                }
                catch(Exception e) { Error(e,"registration"); }
                finally { Release(manager); Release(dev); }
            }
            foreach(string id in managers.Keys.ToArray()) if(!found.Contains(id)) { Remove(id); endpointChanges++; }
            if(rescans++==0) initialCount=managers.Count;
            minCount=Math.Min(minCount,managers.Count);
            maxCount=Math.Max(maxCount,managers.Count);
        }
        finally { Release(list); }
    }
    static void Pass(nint devices,bool refresh)
    {
        if(refresh)
        {
            try { Refresh(devices); }
            catch(Exception e) { Error(e,"endpoints"); }
        }
        foreach(var manager in managers.Values)
        {
            try { Scan(manager); }
            catch(Exception e) { Error(e,"enumeration"); }
        }
        Drain();
        polls++;
    }
    static int Watch(nint devices)
    {
        notification=Marshal.GetComInterfaceForObject(listener,typeof(IAudioSessionNotification));
        try
        {
            Pass(devices,true);
            Console.WriteLine(initialCount==0 ? "unavailable" : errorCount!=0 ? "degraded" : "ready");
            Console.Out.Flush();
            // EOF also releases all registrations when the test runner exits.
            var stop=Task.Run(Console.ReadLine);
            long refreshAt=elapsed.ElapsedMilliseconds+100;
            while(!stop.IsCompleted)
            {
                if(elapsed.Elapsed.TotalMinutes>=3) { timedOut=true; break; }
                Thread.Sleep(30);
                bool refresh=(elapsed.ElapsedMilliseconds>=refreshAt);
                Pass(devices,refresh);
                if(refresh) refreshAt=elapsed.ElapsedMilliseconds+100;
            }
            for(int i=0;i<6;i++) { Thread.Sleep(35); Pass(devices,i==5); }
        }
        finally
        {
            foreach(string id in managers.Keys.ToArray()) Remove(id);
            Thread.Sleep(50);
            Drain();
            Release(notification);
        }
        bool complete=errorCount==0 && minCount>0 && endpointChanges==0 && !timedOut;
        int hits=notificationHits+enumerationHits;
        var result=new {activeEndpointsAtStart=initialCount,minActiveEndpoints=minCount,
            maxActiveEndpoints=maxCount,endpointChanges,polls,rescans,uniqueTargetSessions=sessions.Count,
            notificationHits,enumerationHits,activeHits,errorCount,firstErrorStage,errorCode,timedOut,
            durationMs=elapsed.ElapsedMilliseconds,coverageComplete=complete};
        Console.WriteLine(JsonSerializer.Serialize(result));
        return hits!=0 ? 2 : complete ? 0 : 3;
    }
    // Isolated control: open a nonpersistent shared client. No IAudioClient.Start,
    // no render buffer, no writes, no volume changes.
    static int Positive(nint devices)
    {
        if(Console.ReadLine()!="go")return 11;
        nint dev=0,client=0,format=0;
        try
        {
            Check(((delegate* unmanaged[Stdcall]<nint,int,int,nint*,int>)V(devices,4))(devices,0,0,&dev));
            client=Activate(dev,AudioClient);
            Check(((delegate* unmanaged[Stdcall]<nint,nint*,int>)V(client,8))(client,&format));
            Guid session=Guid.NewGuid();
            Check(((delegate* unmanaged[Stdcall]<nint,int,uint,long,long,nint,Guid*,int>)V(client,3))(client,0,0x80000,0,0,format,&session));
            Thread.Sleep(1200);
            return 0;
        }
        finally { if(format!=0) Marshal.FreeCoTaskMem(format); Release(client); Release(dev); }
    }
    [MTAThread]
    static int Main(string[] args)
    {
        if(!Console.IsInputRedirected || !Console.IsOutputRedirected || args.Length!=1)return 64;
        bool control=args[0]=="--positive";
        if(!control && (!int.TryParse(args[0],out target) || target<1))return 64;
        int status=CoInitializeEx(0,0);
        if(status<0) return 65;
        nint devices=0;
        try
        {
            Guid cl=DevicesClass,iface=DevicesInterface;
            Check(CoCreateInstance(ref cl,0,1,ref iface,out devices));
            return control ? Positive(devices) : Watch(devices);
        }
        catch(Exception ex) { Console.Error.WriteLine("WASAPI observer unavailable: "+ex.HResult.ToString("X8")); return 66; }
        finally { Release(devices); CoUninitialize(); }
    }
}
