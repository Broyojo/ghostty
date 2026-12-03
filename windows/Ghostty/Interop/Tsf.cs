// Input method (IME) support through the Text Services Framework (TSF).
//
// WinUI only gives TSF a context for its own text controls; a terminal gets
// a disabled one, so IMEs (Japanese, Chinese, Korean, ...) can't compose
// into it. Like Windows Terminal (src/tsf in microsoft/terminal, which this
// follows), we make our own TSF document with one context and focus it
// whenever a terminal gets focus. The IME composes into that context; we
// show the text being composed as Ghostty's preedit and send what's
// finished to the terminal.
//
// The COM objects are plain vtables of unmanaged function pointers, both
// the ones we call and the ones TSF calls back: there's one instance of
// each and they live as long as the process, so there's no reference
// counting to do, and no dependency on any COM interop layer.
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ghostty.Interop;

/// <summary>What TSF needs from the focused terminal.</summary>
internal interface ITsfTarget
{
    /// <summary>The text being composed changed (empty when composition ends).</summary>
    void SetPreedit(string text);

    /// <summary>Text the IME finished composing, to type into the terminal.</summary>
    void CommitText(string text);

    /// <summary>The cursor's rectangle on screen, in pixels, for placing the IME's candidate window.</summary>
    Win32.RECT CursorRect();

    /// <summary>The terminal's rectangle on screen, in pixels.</summary>
    Win32.RECT ViewRect();
}

internal static unsafe class Tsf
{
    private static readonly Guid CLSID_TF_ThreadMgr = new("529a9e6b-6587-4f23-ab9e-9c7d683e3c50");
    private static readonly Guid IID_ITfThreadMgrEx = new("3e90ade3-7594-4cb0-bb58-69628f5f458c");
    private static readonly Guid IID_ITfSource = new("4ea48a35-60ae-446f-8fd6-e6a8d82459f7");
    private static readonly Guid IID_ITfContextOwnerCompositionServices = new("86462810-593b-4916-9764-19c08e9ce110");
    private static readonly Guid IID_IEnumTfPropertyValue = new("8ed8981b-7c10-4d7d-9fb3-ab72e9c75f72");
    private static readonly Guid IID_IUnknown = new("00000000-0000-0000-c000-000000000046");
    private static readonly Guid IID_ITfContextOwner = new("aa80e80c-2021-11d2-93e0-0060b067b86e");
    private static readonly Guid IID_ITfContextOwnerCompositionSink = new("5f20aa40-b57a-4f34-96ab-3576f377cc79");
    private static readonly Guid IID_ITfTextEditSink = new("8127d409-ccd3-4683-967a-b43d5b482bf7");
    private static readonly Guid IID_ITfEditSession = new("aa80e803-2021-11d2-93e0-0060b067b86e");
    private static readonly Guid GUID_PROP_COMPOSING = new("e12ac060-af15-11d2-afc5-00105a2799b5");

    private const int S_OK = 0;
    private const int E_NOINTERFACE = unchecked((int)0x80004002), E_NOTIMPL = unchecked((int)0x80004001);
    private const int E_FAIL = unchecked((int)0x80004005), E_POINTER = unchecked((int)0x80004003);

    // ActivateEx flags, the same as Windows Terminal's (see the long comment
    // in its Implementation.cpp). TF_TMAE_CONSOLE matters most: without it
    // Korean IMEs send each syllable as an "interim character" that they
    // keep rewriting after it's (for us) already been typed.
    private const uint TF_TMAE_NOACTIVATETIP = 0x1, TF_TMAE_NOACTIVATEKEYBOARDLAYOUT = 0x20, TF_TMAE_CONSOLE = 0x40;
    private const uint TF_ES_READWRITE = 0x6, TF_ES_SYNC = 0x1, TF_ES_ASYNC = 0x8;
    private const uint TS_SS_TRANSITORY = 0x4, TS_SS_NOHIDDENTEXT = 0x8;
    private const uint TF_TF_MOVESTART = 0x1;
    private const ushort VT_EMPTY = 0, VT_I4 = 3;

    [StructLayout(LayoutKind.Sequential)]
    private struct TF_HALTCOND
    {
        public nint HaltRange;
        public int HaltPos; // TfAnchor
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential, Size = 24)]
    private struct VARIANT
    {
        public ushort Vt;
        public ushort R1, R2, R3;
        public long Value;
        public long Value2;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TF_PROPERTYVAL
    {
        public Guid Id;
        public VARIANT Value;
    }

    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance(in Guid clsid, nint outer, uint context, in Guid iid, out nint obj);

    [DllImport("oleaut32.dll")]
    private static extern int VariantClear(VARIANT* v);

    // -----------------------------------------------------------------------
    // Calling COM objects through their vtables

    private static nint Slot(nint obj, int slot) => (*(nint**)obj)[slot];

    private static void Release(nint obj)
    {
        if (obj != 0) ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(obj, 2))(obj);
    }

    private static int QueryInterface(nint obj, in Guid iid, out nint result)
    {
        fixed (Guid* g = &iid)
        fixed (nint* r = &result)
            return ((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Slot(obj, 0))(obj, g, r);
    }

    // -----------------------------------------------------------------------
    // State

    private static bool _initialized, _failed;
    private static nint _threadMgr;   // ITfThreadMgrEx
    private static nint _documentMgr; // ITfDocumentMgr
    private static nint _context;     // ITfContext
    private static nint _compositionServices; // ITfContextOwnerCompositionServices, may be 0
    private static uint _clientId;
    private static ITsfTarget? _target;
    private static int _compositions;
    private static bool _editSessionPending;

    // Our COM objects: each is a pointer to a vtable. One "owner" object
    // with three interfaces (one vtable pointer each), and an edit session.
    private static nint* _ownerContextOwner, _ownerCompositionSink, _ownerTextEditSink, _editSession;

    /// <summary>True while the IME is composing: keys belong to it, not the terminal.</summary>
    public static bool HasActiveComposition => _compositions > 0;

    private static bool Initialize()
    {
        if (_initialized) return !_failed;
        _initialized = true;
        _failed = true;
        try
        {
            CreateObjects();

            const uint CLSCTX_INPROC_SERVER = 1;
            int hr = CoCreateInstance(CLSID_TF_ThreadMgr, 0, CLSCTX_INPROC_SERVER, IID_ITfThreadMgrEx, out _threadMgr);
            if (hr < 0) return Fail("create ITfThreadMgrEx", hr);

            uint clientId;
            hr = ((delegate* unmanaged[Stdcall]<nint, uint*, uint, int>)Slot(_threadMgr, 14))(
                _threadMgr, &clientId, TF_TMAE_NOACTIVATETIP | TF_TMAE_NOACTIVATEKEYBOARDLAYOUT | TF_TMAE_CONSOLE);
            if (hr < 0) return Fail("ActivateEx", hr);
            _clientId = clientId;

            nint docMgr;
            hr = ((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(_threadMgr, 5))(_threadMgr, &docMgr);
            if (hr < 0) return Fail("CreateDocumentMgr", hr);
            _documentMgr = docMgr;

            // CreateContext(clientId, flags, punk (our composition sink), &context, &ecTextStore)
            nint context;
            uint ecTextStore;
            hr = ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint, nint*, uint*, int>)Slot(_documentMgr, 3))(
                _documentMgr, _clientId, 0, (nint)_ownerCompositionSink, &context, &ecTextStore);
            if (hr < 0) return Fail("CreateContext", hr);
            _context = context;

            if (QueryInterface(_context, IID_ITfContextOwnerCompositionServices, out var services) >= 0)
                _compositionServices = services;

            if (QueryInterface(_context, IID_ITfSource, out var source) < 0) return Fail("ITfSource", E_NOINTERFACE);
            try
            {
                var advise = (delegate* unmanaged[Stdcall]<nint, Guid*, nint, uint*, int>)Slot(source, 3);
                uint cookie;
                Guid owner = IID_ITfContextOwner, edit = IID_ITfTextEditSink;
                hr = advise(source, &owner, (nint)_ownerContextOwner, &cookie);
                if (hr < 0) return Fail("AdviseSink(ITfContextOwner)", hr);
                hr = advise(source, &edit, (nint)_ownerTextEditSink, &cookie);
                if (hr < 0) return Fail("AdviseSink(ITfTextEditSink)", hr);
            }
            finally
            {
                Release(source);
            }

            hr = ((delegate* unmanaged[Stdcall]<nint, nint, int>)Slot(_documentMgr, 4))(_documentMgr, _context);
            if (hr < 0) return Fail("Push", hr);

            _failed = false;
            return true;
        }
        catch (Exception e)
        {
            Log.Warn($"IME support unavailable: {e.Message}");
            return false;
        }
    }

    private static bool Fail(string what, int hr)
    {
        Log.Warn($"IME support unavailable: {what} failed (hr=0x{hr:x8})");
        return false;
    }

    /// <summary>A terminal got focus: direct the IME to it.</summary>
    public static void Focus(ITsfTarget target)
    {
        if (!Initialize()) return;
        _target = target;
        // ITfThreadMgr::SetFocus(documentMgr)
        int hr = ((delegate* unmanaged[Stdcall]<nint, nint, int>)Slot(_threadMgr, 8))(_threadMgr, _documentMgr);
        if (hr < 0) Log.Warn($"TSF SetFocus failed (hr=0x{hr:x8})");
    }

    /// <summary>A terminal lost focus: finish any composition and forget it.</summary>
    public static void Unfocus(ITsfTarget target)
    {
        if (_target != target) return;
        target.SetPreedit("");
        _target = null;
        if (_compositions > 0 && _compositionServices != 0)
        {
            // TerminateComposition(null): end all compositions.
            ((delegate* unmanaged[Stdcall]<nint, nint, int>)Slot(_compositionServices, 7))(_compositionServices, 0);
        }
    }

    /// <summary>
    /// Deliver text from a composition that just ended, before handling a
    /// key: the IME passes on the key that ended it (Enter, an arrow) and
    /// the text it finished has to reach the terminal first.
    /// </summary>
    public static void FlushPendingComposition()
    {
        if (_compositions > 0 || !_editSessionPending || _context == 0) return;
        int hr;
        ((delegate* unmanaged[Stdcall]<nint, uint, nint, uint, int*, int>)Slot(_context, 3))(
            _context, _clientId, (nint)_editSession, TF_ES_READWRITE | TF_ES_SYNC, &hr);
    }

    private static void RequestUpdate()
    {
        // Ask for an edit session to read the composition. From inside TSF's
        // own callbacks, only an asynchronous one works.
        if (_editSessionPending) return;
        _editSessionPending = true;
        int hr;
        int result = ((delegate* unmanaged[Stdcall]<nint, uint, nint, uint, int*, int>)Slot(_context, 3))(
            _context, _clientId, (nint)_editSession, TF_ES_READWRITE | TF_ES_ASYNC, &hr);
        if (result < 0) _editSessionPending = false;
    }

    // -----------------------------------------------------------------------
    // Reading the composition (inside an edit session)

    private static void UpdateComposition(uint ec)
    {
        // The whole document: [finished text][text being composed].
        nint full = 0, props = 0, ranges = 0;
        var finished = new System.Text.StringBuilder();
        var composing = new System.Text.StringBuilder();
        try
        {
            if (((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Slot(_context, 7))(_context, ec, &full) < 0) return;
            int shifted;
            ((delegate* unmanaged[Stdcall]<nint, uint, int, int*, TF_HALTCOND*, int>)Slot(full, 9))(full, ec, int.MaxValue, &shifted, null);

            // TrackProperties(&GUID_PROP_COMPOSING, 1, null, 0, &props)
            Guid composingProp = GUID_PROP_COMPOSING;
            Guid* propList = &composingProp;
            if (((delegate* unmanaged[Stdcall]<nint, Guid**, uint, Guid**, uint, nint*, int>)Slot(_context, 14))(
                    _context, &propList, 1, null, 0, &props) < 0) return;
            // EnumRanges(ec, &ranges, full)
            if (((delegate* unmanaged[Stdcall]<nint, uint, nint*, nint, int>)Slot(props, 4))(props, ec, &ranges, full) < 0) return;

            bool inComposition = false;
            nint* batch = stackalloc nint[8];
            for (int next = S_OK; next == S_OK;)
            {
                uint count;
                next = ((delegate* unmanaged[Stdcall]<nint, uint, nint*, uint*, int>)Slot(ranges, 4))(ranges, 8, batch, &count);
                for (uint i = 0; i < count; i++)
                {
                    nint range = batch[i];
                    try
                    {
                        inComposition |= IsComposing(props, ec, range);
                        // Text can't be taken back once sent, so only text
                        // before the first composition counts as finished.
                        AppendText(ec, range, inComposition ? composing : finished);
                    }
                    finally
                    {
                        Release(range);
                    }
                }
            }

            if (finished.Length > 0)
            {
                // Remove the finished text from the document.
                nint start;
                if (((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Slot(_context, 7))(_context, ec, &start) >= 0)
                {
                    int cch;
                    ((delegate* unmanaged[Stdcall]<nint, uint, int, int*, TF_HALTCOND*, int>)Slot(start, 9))(start, ec, finished.Length, &cch, null);
                    ((delegate* unmanaged[Stdcall]<nint, uint, uint, char*, int, int>)Slot(start, 4))(start, ec, 0, null, 0);
                    Release(start);
                }
            }
        }
        finally
        {
            Release(ranges);
            Release(props);
            Release(full);
        }

        var target = _target;
        if (target == null) return;
        target.SetPreedit(composing.ToString());
        if (finished.Length > 0) target.CommitText(finished.ToString());
    }

    private static bool IsComposing(nint props, uint ec, nint range)
    {
        VARIANT v = default;
        if (((delegate* unmanaged[Stdcall]<nint, uint, nint, VARIANT*, int>)Slot(props, 5))(props, ec, range, &v) < 0) return false;
        try
        {
            // A tracked property's value is an IEnumTfPropertyValue with
            // one TF_PROPERTYVAL per tracked property.
            const ushort VT_UNKNOWN = 13;
            if (v.Vt != VT_UNKNOWN || v.Value == 0) return false;
            if (QueryInterface((nint)v.Value, IID_IEnumTfPropertyValue, out var values) < 0) return false;
            try
            {
                TF_PROPERTYVAL val = default;
                uint fetched;
                bool composing = false;
                if (((delegate* unmanaged[Stdcall]<nint, uint, TF_PROPERTYVAL*, uint*, int>)Slot(values, 4))(values, 1, &val, &fetched) >= 0 && fetched == 1)
                {
                    composing = val.Id == GUID_PROP_COMPOSING && val.Value.Vt == VT_I4 && (int)val.Value.Value != 0;
                    VariantClear(&val.Value);
                }
                return composing;
            }
            finally
            {
                Release(values);
            }
        }
        finally
        {
            VariantClear(&v);
        }
    }

    private static void AppendText(uint ec, nint range, System.Text.StringBuilder into)
    {
        const int cap = 128;
        char* buf = stackalloc char[cap];
        var getText = (delegate* unmanaged[Stdcall]<nint, uint, uint, char*, uint, uint*, int>)Slot(range, 3);
        while (true)
        {
            uint len;
            if (getText(range, ec, TF_TF_MOVESTART, buf, cap, &len) < 0) return;
            into.Append(buf, (int)len);
            if (len < cap) return;
        }
    }

    // -----------------------------------------------------------------------
    // Our COM objects

    private static nint* Vtable(params nint[] methods)
    {
        var table = (nint*)NativeMemory.Alloc((nuint)(methods.Length * sizeof(nint)));
        for (int i = 0; i < methods.Length; i++) table[i] = methods[i];
        return table;
    }

    /// <summary>An object: a pointer to its vtable pointer.</summary>
    private static nint* Object(nint* vtable)
    {
        var obj = (nint*)NativeMemory.Alloc((nuint)sizeof(nint));
        *obj = (nint)vtable;
        return obj;
    }

    private static void CreateObjects()
    {
        nint qi = (nint)(delegate* unmanaged[Stdcall]<nint*, Guid*, nint*, int>)&OwnerQueryInterface;
        nint addRef = (nint)(delegate* unmanaged[Stdcall]<nint, uint>)&AddRef;
        nint release = (nint)(delegate* unmanaged[Stdcall]<nint, uint>)&ReleaseSelf;

        _ownerContextOwner = Object(Vtable(qi, addRef, release,
            (nint)(delegate* unmanaged[Stdcall]<nint, nint, uint, int*, int>)&GetACPFromPoint,
            (nint)(delegate* unmanaged[Stdcall]<nint, int, int, Win32.RECT*, int*, int>)&GetTextExt,
            (nint)(delegate* unmanaged[Stdcall]<nint, Win32.RECT*, int>)&GetScreenExt,
            (nint)(delegate* unmanaged[Stdcall]<nint, uint*, int>)&GetStatus,
            (nint)(delegate* unmanaged[Stdcall]<nint, nint*, int>)&GetWnd,
            (nint)(delegate* unmanaged[Stdcall]<nint, Guid*, VARIANT*, int>)&GetAttribute));
        _ownerCompositionSink = Object(Vtable(qi, addRef, release,
            (nint)(delegate* unmanaged[Stdcall]<nint, nint, int*, int>)&OnStartComposition,
            (nint)(delegate* unmanaged[Stdcall]<nint, nint, nint, int>)&OnUpdateComposition,
            (nint)(delegate* unmanaged[Stdcall]<nint, nint, int>)&OnEndComposition));
        _ownerTextEditSink = Object(Vtable(qi, addRef, release,
            (nint)(delegate* unmanaged[Stdcall]<nint, nint, uint, nint, int>)&OnEndEdit));
        _editSession = Object(Vtable(
            (nint)(delegate* unmanaged[Stdcall]<nint*, Guid*, nint*, int>)&EditSessionQueryInterface,
            addRef, release,
            (nint)(delegate* unmanaged[Stdcall]<nint, uint, int>)&DoEditSession));
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int OwnerQueryInterface(nint* self, Guid* iid, nint* result)
    {
        if (result == null) return E_POINTER;
        if (*iid == IID_ITfContextOwner || *iid == IID_IUnknown) *result = (nint)_ownerContextOwner;
        else if (*iid == IID_ITfContextOwnerCompositionSink) *result = (nint)_ownerCompositionSink;
        else if (*iid == IID_ITfTextEditSink) *result = (nint)_ownerTextEditSink;
        else
        {
            *result = 0;
            return E_NOINTERFACE;
        }
        return S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int EditSessionQueryInterface(nint* self, Guid* iid, nint* result)
    {
        if (result == null) return E_POINTER;
        if (*iid == IID_ITfEditSession || *iid == IID_IUnknown)
        {
            *result = (nint)self;
            return S_OK;
        }
        *result = 0;
        return E_NOINTERFACE;
    }

    // The objects live forever.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint AddRef(nint self) => 1;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint ReleaseSelf(nint self) => 1;

    // ITfContextOwner

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int GetACPFromPoint(nint self, nint point, uint flags, int* acp) => E_NOTIMPL;

    /// <summary>Where the text is on screen: the IME puts its candidate window here.</summary>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int GetTextExt(nint self, int start, int end, Win32.RECT* rect, int* clipped)
    {
        try
        {
            if (rect != null) *rect = _target?.CursorRect() ?? default;
            if (clipped != null) *clipped = 0;
            return S_OK;
        }
        catch
        {
            return E_FAIL;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int GetScreenExt(nint self, Win32.RECT* rect)
    {
        try
        {
            if (rect != null) *rect = _target?.ViewRect() ?? default;
            return S_OK;
        }
        catch
        {
            return E_FAIL;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int GetStatus(nint self, uint* status)
    {
        // TF_STATUS { dwDynamicFlags, dwStaticFlags }. Transitory: we keep
        // no text once it's finished, it's gone to the terminal. (This also
        // makes TSF emulate IMM32 for the IME, which the terminal needs.)
        if (status != null)
        {
            status[0] = 0;
            status[1] = TS_SS_TRANSITORY | TS_SS_NOHIDDENTEXT;
        }
        return S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int GetWnd(nint self, nint* hwnd)
    {
        // The window with keyboard focus: WinUI's input window inside ours.
        if (hwnd != null) *hwnd = _target != null ? Win32.GetFocus() : 0;
        return S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int GetAttribute(nint self, Guid* attribute, VARIANT* value)
    {
        if (value != null) value->Vt = VT_EMPTY;
        return S_OK;
    }

    // ITfContextOwnerCompositionSink

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int OnStartComposition(nint self, nint view, int* ok)
    {
        _compositions++;
        if (ok != null) *ok = 1;
        return S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int OnUpdateComposition(nint self, nint view, nint range) => S_OK;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int OnEndComposition(nint self, nint view)
    {
        if (_compositions <= 0) return E_FAIL;
        if (--_compositions == 0) SafeRequestUpdate();
        return S_OK;
    }

    // ITfTextEditSink

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int OnEndEdit(nint self, nint context, uint ecReadOnly, nint record)
    {
        if (_compositions == 1) SafeRequestUpdate();
        return S_OK;
    }

    private static void SafeRequestUpdate()
    {
        try
        {
            RequestUpdate();
        }
        catch (Exception e)
        {
            Log.Warn($"TSF: {e.Message}");
        }
    }

    // ITfEditSession

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int DoEditSession(nint self, uint ec)
    {
        _editSessionPending = false;
        try
        {
            UpdateComposition(ec);
            return S_OK;
        }
        catch (Exception e)
        {
            Log.Warn($"TSF: {e.Message}");
            return E_FAIL;
        }
    }
}
