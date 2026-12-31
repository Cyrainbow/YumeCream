using System.IO;
using System.Runtime.InteropServices;

namespace AnimeDesk;

// IFileOperation can succeed while individual items are skipped. Require a
// per-file receipt pointing to the recycled item before the archive commits.
internal static class GalleryRecycle
{
    internal static void Send(string path)
    {
        const uint RecycleOnDelete=0x80000, EarlyFailure=0x100000, NoErrorUI=0x400,
            Silent=4, NoConfirmation=16, NoRecursion=0x1000, NoConnectedElements=0x2000;
        var type=Type.GetTypeFromCLSID(new("3AD05575-8857-4850-9277-11B85BDB8E09"),true)!;
        var operation=(IFileOperation)Activator.CreateInstance(type)!;
        nint item=0;
        try{
            Guid shellItem=new("43826D1E-E718-42EE-BC55-A1E261C37BFE");
            Marshal.ThrowExceptionForHR(SHCreateItemFromParsingName(path,0,ref shellItem,out item));
            var receipt=new Receipt();
            operation.SetOperationFlags(RecycleOnDelete|EarlyFailure|NoErrorUI|Silent|NoConfirmation|NoRecursion|NoConnectedElements);
            operation.DeleteItem(item,receipt);
            operation.PerformOperations();
            operation.GetAnyOperationsAborted(out bool aborted);
            if(aborted||!receipt.Recycled)throw new IOException("回收站不可用，已停止删除。");
        }catch(COMException e){
            throw new IOException("无法将图片移入回收站。请检查文件是否被占用以及磁盘是否支持回收站。",e);
        }finally{
            if(item!=0)Marshal.Release(item);
            Marshal.FinalReleaseComObject(operation);
        }
    }

    [DllImport("shell32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int SHCreateItemFromParsingName(string path,nint context,ref Guid interfaceId,out nint item);

    [ComImport,Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFileOperation
    {
        void Advise(nint sink,out uint cookie);
        void Unadvise(uint cookie);
        void SetOperationFlags(uint flags);
        void SetProgressMessage(nint message);
        void SetProgressDialog(nint dialog);
        void SetProperties(nint properties);
        void SetOwnerWindow(nint handle);
        void ApplyPropertiesToItem(nint item);
        void ApplyPropertiesToItems(nint items);
        void RenameItem(nint item,nint name,nint sink);
        void RenameItems(nint items,nint name);
        void MoveItem(nint item,nint dest,nint name,nint sink);
        void MoveItems(nint items,nint dest);
        void CopyItem(nint item,nint dest,nint name,nint sink);
        void CopyItems(nint items,nint dest);
        void DeleteItem(nint item,[MarshalAs(UnmanagedType.Interface)] IProgressSink sink);
        void DeleteItems(nint items);
        void NewItem(nint dest,uint attrs,nint name,nint template,nint sink);
        void PerformOperations();
        void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }

    [ComVisible(true),Guid("04B0F1A7-9490-44BC-96E1-4296A31252E2"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IProgressSink
    {
        void StartOperations();
        void FinishOperations(int hr);
        void PreRenameItem(uint flags,nint item,nint name);
        void PostRenameItem(uint flags,nint item,nint name,int hr,nint created);
        void PreMoveItem(uint flags,nint item,nint dest,nint name);
        void PostMoveItem(uint flags,nint item,nint dest,nint name,int hr,nint created);
        void PreCopyItem(uint flags,nint item,nint dest,nint name);
        void PostCopyItem(uint flags,nint item,nint dest,nint name,int hr,nint created);
        [PreserveSig]int PreDeleteItem(uint flags,nint item);
        void PostDeleteItem(uint flags,nint item,int hr,nint recycled);
        void PreNewItem(uint flags,nint dest,nint name);
        void PostNewItem(uint flags,nint dest,nint name,nint template,uint attrs,int hr,nint created);
        void UpdateProgress(uint total,uint done);
        void ResetTimer();
        void PauseTimer();
        void ResumeTimer();
    }

    [ComVisible(true),ClassInterface(ClassInterfaceType.None)]
    sealed class Receipt:IProgressSink
    {
        internal bool Recycled {get;private set;}
        public int PreDeleteItem(uint flags,nint item)=>(flags&0x80)!=0?0:unchecked((int)0x80004004); // TSF_DELETE_RECYCLE_IF_POSSIBLE or E_ABORT
        public void PostDeleteItem(uint flags,nint item,int hr,nint recycled)=>Recycled=hr>=0&&recycled!=0;
        public void StartOperations(){}
        public void FinishOperations(int hr){}
        public void PreRenameItem(uint flags,nint item,nint name){}
        public void PostRenameItem(uint flags,nint item,nint name,int hr,nint created){}
        public void PreMoveItem(uint flags,nint item,nint dest,nint name){}
        public void PostMoveItem(uint flags,nint item,nint dest,nint name,int hr,nint created){}
        public void PreCopyItem(uint flags,nint item,nint dest,nint name){}
        public void PostCopyItem(uint flags,nint item,nint dest,nint name,int hr,nint created){}
        public void PreNewItem(uint flags,nint dest,nint name){}
        public void PostNewItem(uint flags,nint dest,nint name,nint template,uint attrs,int hr,nint created){}
        public void UpdateProgress(uint total,uint done){}
        public void ResetTimer(){}
        public void PauseTimer(){}
        public void ResumeTimer(){}
    }
}
