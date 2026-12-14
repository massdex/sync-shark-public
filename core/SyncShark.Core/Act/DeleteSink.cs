using System.Runtime.InteropServices;
using SyncShark.Core.LocalFeed;

namespace SyncShark.Core.Act;

[ComVisible(true), ClassInterface(ClassInterfaceType.None)]
internal sealed class DeleteSink(string path) : IFileOperationProgressSink
{
    // shobjidl_core.h TSF_DELETE_RECYCLE_IF_POSSIBLE; winerror.h S_OK and E_ABORT.
    private const int S_OK = 0;
    private const int E_ABORT = unchecked((int)0x80004004);
    private const uint TSF_DELETE_RECYCLE_IF_POSSIBLE = 0x0080;

    /// <summary>The definite pre-effect refusal cause, or null when the shell was allowed to act.</summary>
    private TextKey? vetoCause;
    internal bool Succeeded(int operationResult)
    {
        if (vetoCause is {} cause) throw new ItemFailedException(path, cause, null);
        if (ItemResult >= 0 && operationResult >= 0 && FinishResult >= 0) return true;
        foreach (var hr in new[] { ItemResult, operationResult, FinishResult })
            if (InsufficientSpaceException.IsDiskFull(hr)) throw new COMException(path, hr);
        return false;
    }
    /// <summary>The first specific per-item failing HRESULT the sink saw, or zero.</summary>
    public int ItemResult { get; private set; }
    /// <summary>The generic FinishOperations failure, or zero; never replaces <see cref="ItemResult"/>.</summary>
    public int FinishResult { get; private set; }
    /// <summary>Whether the shell reported a recycled item.</summary>
    public bool Received { get; private set; }
    int IFileOperationProgressSink.PreDeleteItem(uint flags, IntPtr item)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if ((flags & TSF_DELETE_RECYCLE_IF_POSSIBLE) != 0) return S_OK;
        vetoCause = TextKey.RecycleUnavailable;
        return E_ABORT;
    }

    int IFileOperationProgressSink.PostDeleteItem(uint flags, IntPtr item, int result, IntPtr created)
    {
        if (result < 0 && ItemResult == 0) ItemResult = result;
        if (created != IntPtr.Zero) Received = true;
        return S_OK;
    }

    int IFileOperationProgressSink.FinishOperations(int result)
    {
        if (result < 0) FinishResult = result;
        return S_OK;
    }

    int IFileOperationProgressSink.StartOperations() => S_OK;
    int IFileOperationProgressSink.PreRenameItem(uint flags, IntPtr item, string name) => S_OK;
    int IFileOperationProgressSink.PostRenameItem(uint flags, IntPtr item, string name,
        int result, IntPtr created) => S_OK;
    int IFileOperationProgressSink.PreMoveItem(uint flags, IntPtr item, IntPtr destination, string name) => S_OK;
    int IFileOperationProgressSink.PostMoveItem(uint flags, IntPtr item, IntPtr destination, string name,
        int result, IntPtr created) => S_OK;
    int IFileOperationProgressSink.PreCopyItem(uint flags, IntPtr item, IntPtr destination, string name) => S_OK;
    int IFileOperationProgressSink.PostCopyItem(uint flags, IntPtr item, IntPtr destination, string name,
        int result, IntPtr created) => S_OK;
    int IFileOperationProgressSink.PreNewItem(uint flags, IntPtr destination, string name) => S_OK;
    int IFileOperationProgressSink.PostNewItem(uint flags, IntPtr destination, string name, string template,
        uint attributes, int result, IntPtr created) => S_OK;
    int IFileOperationProgressSink.UpdateProgress(uint total, uint completed) => S_OK;
    int IFileOperationProgressSink.ResetTimer() => S_OK;
    int IFileOperationProgressSink.PauseTimer() => S_OK;
    int IFileOperationProgressSink.ResumeTimer() => S_OK;
}
