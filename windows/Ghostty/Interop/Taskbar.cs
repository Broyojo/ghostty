// Taskbar button progress (OSC 9;4 progress reports), like Windows Terminal.
//
// ITaskbarList3 is called through its vtable rather than a [ComImport]
// interface: with WinRT's global ComWrappers registered, casting the RCW to
// a classic COM interface fails with E_NOINTERFACE.
using System.Runtime.InteropServices;

namespace Ghostty.Interop;

internal static unsafe class Taskbar
{
    private static readonly Guid CLSID_TaskbarList = new("56FDF344-FD6D-11d0-958A-006097C9A090");
    private static readonly Guid IID_ITaskbarList3 = new("ea1afb91-9e28-4b86-90e9-9e9f8a5eee6f");

    // vtable slots: IUnknown (0-2), ITaskbarList (3-7), ITaskbarList2 (8),
    // ITaskbarList3 (9-).
    private const int HrInitSlot = 3, SetProgressValueSlot = 9, SetProgressStateSlot = 10;

    private const uint TBPF_NOPROGRESS = 0, TBPF_INDETERMINATE = 1, TBPF_NORMAL = 2, TBPF_ERROR = 4, TBPF_PAUSED = 8;

    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance(in Guid clsid, nint outer, uint context, in Guid iid, out nint obj);

    [DllImport("ole32.dll")]
    private static extern int CoInitializeEx(nint reserved, uint flags);

    // TaskbarList is apartment-threaded and the XAML thread is an ASTA, so
    // it lives on its own STA thread and calls are queued there.
    private static readonly System.Collections.Concurrent.BlockingCollection<Action<nint>> Queue = new();
    private static Thread? _thread;

    private static void Run(Action<nint> work)
    {
        if (_thread == null)
        {
            _thread = new Thread(Worker) { IsBackground = true, Name = "taskbar" };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
        }
        Queue.Add(work);
    }

    private static void Worker()
    {
        // .NET joins the thread to its STA lazily, on the first managed COM
        // use. Without this the call below runs in the implicit MTA, gets a
        // proxy for TaskbarList, and ITaskbarList3 has no proxy to give.
        const uint COINIT_APARTMENTTHREADED = 2;
        CoInitializeEx(0, COINIT_APARTMENTTHREADED);

        const uint CLSCTX_INPROC_SERVER = 1;
        int hr = CoCreateInstance(CLSID_TaskbarList, 0, CLSCTX_INPROC_SERVER, IID_ITaskbarList3, out nint list);
        if (hr < 0 || list == 0 || Call(list, HrInitSlot) < 0)
        {
            // TODO: explorerframe refuses ITaskbarList3 in this process
            // (E_NOINTERFACE, while ITaskbarList2 works and a plain C test
            // program gets ITaskbarList3 fine). Not yet understood.
            Log.Warn($"taskbar progress unavailable (hr=0x{hr:x8})");
            return;
        }
        foreach (var item in Queue.GetConsumingEnumerable()) item(list);
    }

    private static nint Slot(nint obj, int slot) => (*(nint**)obj)[slot];

    private static int Call(nint obj, int slot) =>
        ((delegate* unmanaged[Stdcall]<nint, int>)Slot(obj, slot))(obj);

    /// <summary>Show a progress report on the window's taskbar button.</summary>
    /// <param name="percent">0-100, or negative if unknown.</param>
    public static void SetProgress(nint hwnd, ProgressState state, int percent) => Run(list =>
    {
        uint flags = state switch
        {
            ProgressState.Set => TBPF_NORMAL,
            ProgressState.Error => TBPF_ERROR,
            ProgressState.Pause => TBPF_PAUSED,
            ProgressState.Indeterminate => TBPF_INDETERMINATE,
            _ => TBPF_NOPROGRESS,
        };
        // A state with no percentage shows as indeterminate, except
        // error and pause, which show a full bar in their color.
        if (percent < 0 && flags is TBPF_NORMAL) flags = TBPF_INDETERMINATE;
        ((delegate* unmanaged[Stdcall]<nint, nint, uint, int>)Slot(list, SetProgressStateSlot))(list, hwnd, flags);
        if (flags is TBPF_NORMAL or TBPF_ERROR or TBPF_PAUSED)
        {
            ulong done = (ulong)(percent < 0 ? 100 : Math.Clamp(percent, 0, 100));
            ((delegate* unmanaged[Stdcall]<nint, nint, ulong, ulong, int>)Slot(list, SetProgressValueSlot))(list, hwnd, done, 100);
        }
    });
}
