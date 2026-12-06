using System.IO;
using System.Runtime.InteropServices;

namespace ImageViewer.Services;

public sealed record DeleteResult(IReadOnlyList<string> Deleted, IReadOnlyList<MoveFailure> Failed);

public static class RecycleBinService
{
    public static Task<DeleteResult> DeleteAsync(IEnumerable<string> paths)
    {
        var sources = paths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var completion = new TaskCompletionSource<DeleteResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        // Shell operations require an STA, and must not block the WPF dispatcher.
        var thread = new Thread(() =>
        {
            var deleted = new List<string>();
            var failed = new List<MoveFailure>();
            foreach (var path in sources)
            {
                try
                {
                    Recycle(path);
                    deleted.Add(path);
                }
                catch (Exception ex)
                {
                    failed.Add(new MoveFailure(path, ex.Message));
                }
            }
            completion.SetResult(new DeleteResult(deleted, failed));
        }) { IsBackground = true, Name = "Recycle files" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    private static void Recycle(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.Directory) != 0)
            throw new IOException("Видалення папок не підтримується.");
        IFileOperation? operation = null;
        IntPtr item = IntPtr.Zero;
        try
        {
            operation = (IFileOperation)Activator.CreateInstance(
                Type.GetTypeFromCLSID(new Guid("3AD05575-8857-4850-9277-11B85BDB8E09"), true)!)!;
            // RECYCLEONDELETE + EARLYFAILURE: do not fall back to permanent deletion.
            operation.SetOperationFlags(0x00080000 | 0x00100000 | 0x00000400 | 0x00000010 | 0x00000004);
            var iid = new Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE");
            Marshal.ThrowExceptionForHR(SHCreateItemFromParsingName(Path.GetFullPath(path), IntPtr.Zero, ref iid, out item));
            operation.DeleteItem(item, IntPtr.Zero);
            operation.PerformOperations();
            operation.GetAnyOperationsAborted(out bool aborted);
            if (aborted || File.Exists(path))
                throw new IOException("Не вдалося перемістити файл у Кошик.");
        }
        finally
        {
            if (item != IntPtr.Zero) Marshal.Release(item);
            if (operation is not null) Marshal.ReleaseComObject(operation);
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr context, ref Guid iid, out IntPtr item);

    [ComImport, Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        void Advise(IntPtr sink, out uint cookie);
        void Unadvise(uint cookie);
        void SetOperationFlags(uint flags);
        void SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string message);
        void SetProgressDialog(IntPtr dialog);
        void SetProperties(IntPtr properties);
        void SetOwnerWindow(uint owner);
        void ApplyPropertiesToItem(IntPtr item);
        void ApplyPropertiesToItems(IntPtr items);
        void RenameItem(IntPtr item, [MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr sink);
        void RenameItems(IntPtr items, [MarshalAs(UnmanagedType.LPWStr)] string name);
        void MoveItem(IntPtr item, IntPtr destination, [MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr sink);
        void MoveItems(IntPtr items, IntPtr destination);
        void CopyItem(IntPtr item, IntPtr destination, [MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr sink);
        void CopyItems(IntPtr items, IntPtr destination);
        void DeleteItem(IntPtr item, IntPtr sink);
        void DeleteItems(IntPtr items);
        void NewItem(IntPtr destination, uint attributes, [MarshalAs(UnmanagedType.LPWStr)] string name,
            [MarshalAs(UnmanagedType.LPWStr)] string template, IntPtr sink);
        void PerformOperations();
        void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }
}
