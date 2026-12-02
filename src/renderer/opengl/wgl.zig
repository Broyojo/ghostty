//! Minimal WGL (Windows OpenGL) context management.
//!
//! On Windows we have no EGL, so each renderer gets its own hidden
//! window whose device context we use to create an OpenGL core
//! profile context. The window is never shown: the renderer draws to
//! an offscreen framebuffer and the frame is handed to the apprt as
//! CPU pixels (see `OpenGL.present`), so the context only needs a DC
//! to be made current against.
const std = @import("std");
const windows = std.os.windows;

const log = std.log.scoped(.wgl);

const BOOL = windows.BOOL;
const HWND = *opaque {};
const HDC = *opaque {};
const HGLRC = *opaque {};
const HINSTANCE = windows.HINSTANCE;
const LPCWSTR = [*:0]const u16;
const WPARAM = usize;
const LPARAM = isize;
const LRESULT = isize;
const WNDPROC = *const fn (HWND, c_uint, WPARAM, LPARAM) callconv(.winapi) LRESULT;
const PROC = *const fn () callconv(.winapi) isize;

const WNDCLASSEXW = extern struct {
    cbSize: c_uint = @sizeOf(WNDCLASSEXW),
    style: c_uint = 0,
    lpfnWndProc: WNDPROC,
    cbClsExtra: c_int = 0,
    cbWndExtra: c_int = 0,
    hInstance: ?HINSTANCE,
    hIcon: ?*anyopaque = null,
    hCursor: ?*anyopaque = null,
    hbrBackground: ?*anyopaque = null,
    lpszMenuName: ?LPCWSTR = null,
    lpszClassName: LPCWSTR,
    hIconSm: ?*anyopaque = null,
};

const PIXELFORMATDESCRIPTOR = extern struct {
    nSize: u16 = @sizeOf(PIXELFORMATDESCRIPTOR),
    nVersion: u16 = 1,
    dwFlags: u32 = 0,
    iPixelType: u8 = 0,
    cColorBits: u8 = 0,
    cRedBits: u8 = 0,
    cRedShift: u8 = 0,
    cGreenBits: u8 = 0,
    cGreenShift: u8 = 0,
    cBlueBits: u8 = 0,
    cBlueShift: u8 = 0,
    cAlphaBits: u8 = 0,
    cAlphaShift: u8 = 0,
    cAccumBits: u8 = 0,
    cAccumRedBits: u8 = 0,
    cAccumGreenBits: u8 = 0,
    cAccumBlueBits: u8 = 0,
    cAccumAlphaBits: u8 = 0,
    cDepthBits: u8 = 0,
    cStencilBits: u8 = 0,
    cAuxBuffers: u8 = 0,
    iLayerType: u8 = 0,
    bReserved: u8 = 0,
    dwLayerMask: u32 = 0,
    dwVisibleMask: u32 = 0,
    dwDamageMask: u32 = 0,
};

const PFD_DRAW_TO_WINDOW = 0x00000004;
const PFD_SUPPORT_OPENGL = 0x00000020;
const PFD_DOUBLEBUFFER = 0x00000001;
const PFD_TYPE_RGBA = 0;
const PFD_MAIN_PLANE = 0;
const CS_OWNDC = 0x0020;
const WS_OVERLAPPEDWINDOW = 0x00CF0000;
const CW_USEDEFAULT: c_int = @bitCast(@as(c_uint, 0x80000000));

const WGL_CONTEXT_MAJOR_VERSION_ARB = 0x2091;
const WGL_CONTEXT_MINOR_VERSION_ARB = 0x2092;
const WGL_CONTEXT_PROFILE_MASK_ARB = 0x9126;
const WGL_CONTEXT_CORE_PROFILE_BIT_ARB = 0x00000001;

const wglCreateContextAttribsARB_t = *const fn (
    HDC,
    ?HGLRC,
    [*:0]const c_int,
) callconv(.winapi) ?HGLRC;

extern "kernel32" fn GetModuleHandleW(?LPCWSTR) callconv(.winapi) ?HINSTANCE;
extern "user32" fn RegisterClassExW(*const WNDCLASSEXW) callconv(.winapi) u16;
extern "user32" fn CreateWindowExW(
    ex_style: u32,
    class_name: LPCWSTR,
    window_name: LPCWSTR,
    style: u32,
    x: c_int,
    y: c_int,
    width: c_int,
    height: c_int,
    parent: ?HWND,
    menu: ?*anyopaque,
    instance: ?HINSTANCE,
    param: ?*anyopaque,
) callconv(.winapi) ?HWND;
extern "user32" fn DestroyWindow(HWND) callconv(.winapi) BOOL;
extern "user32" fn DefWindowProcW(HWND, c_uint, WPARAM, LPARAM) callconv(.winapi) LRESULT;
extern "user32" fn GetDC(?HWND) callconv(.winapi) ?HDC;
extern "user32" fn ReleaseDC(?HWND, HDC) callconv(.winapi) c_int;
extern "gdi32" fn ChoosePixelFormat(HDC, *const PIXELFORMATDESCRIPTOR) callconv(.winapi) c_int;
extern "gdi32" fn SetPixelFormat(HDC, c_int, *const PIXELFORMATDESCRIPTOR) callconv(.winapi) BOOL;
extern "opengl32" fn wglCreateContext(HDC) callconv(.winapi) ?HGLRC;
extern "opengl32" fn wglDeleteContext(HGLRC) callconv(.winapi) BOOL;
extern "opengl32" fn wglMakeCurrent(?HDC, ?HGLRC) callconv(.winapi) BOOL;
extern "opengl32" fn wglGetProcAddress([*:0]const u8) callconv(.winapi) ?PROC;

const class_name = std.unicode.utf8ToUtf16LeStringLiteral("GhosttyWGLDummy");

/// Registering a class twice fails, so do it once per process.
var class_registered: std.atomic.Value(bool) = .init(false);

fn ensureClass(instance: ?HINSTANCE) !void {
    if (class_registered.load(.acquire)) return;
    const wc: WNDCLASSEXW = .{
        .style = CS_OWNDC,
        .lpfnWndProc = &DefWindowProcW,
        .hInstance = instance,
        .lpszClassName = class_name,
    };
    // A failure here can mean another thread registered it first, in
    // which case CreateWindowExW below still works; if it doesn't, that
    // call reports the error.
    _ = RegisterClassExW(&wc);
    class_registered.store(true, .release);
}

/// A hidden window plus an OpenGL core profile context on its DC.
pub const Context = struct {
    hwnd: HWND,
    hdc: HDC,
    hglrc: HGLRC,

    pub fn create(major: c_int, minor: c_int) !Context {
        const instance = GetModuleHandleW(null);
        try ensureClass(instance);

        const hwnd = CreateWindowExW(
            0,
            class_name,
            class_name,
            WS_OVERLAPPEDWINDOW,
            CW_USEDEFAULT,
            CW_USEDEFAULT,
            1,
            1,
            null,
            null,
            instance,
            null,
        ) orelse {
            log.warn("CreateWindowExW failed err={}", .{windows.GetLastError()});
            return error.WGLWindowFailed;
        };
        errdefer _ = DestroyWindow(hwnd);

        const hdc = GetDC(hwnd) orelse return error.WGLWindowFailed;
        errdefer _ = ReleaseDC(hwnd, hdc);

        const pfd: PIXELFORMATDESCRIPTOR = .{
            .dwFlags = PFD_DRAW_TO_WINDOW | PFD_SUPPORT_OPENGL | PFD_DOUBLEBUFFER,
            .iPixelType = PFD_TYPE_RGBA,
            .cColorBits = 32,
            .cAlphaBits = 8,
            .iLayerType = PFD_MAIN_PLANE,
        };
        const format = ChoosePixelFormat(hdc, &pfd);
        if (format == 0 or SetPixelFormat(hdc, format, &pfd) == .FALSE) {
            log.warn("failed to set pixel format err={}", .{windows.GetLastError()});
            return error.WGLPixelFormatFailed;
        }

        // A legacy context must be current to look up the extension
        // function that creates a core profile context.
        const legacy = wglCreateContext(hdc) orelse {
            log.warn("wglCreateContext failed err={}", .{windows.GetLastError()});
            return error.WGLContextFailed;
        };
        defer _ = wglDeleteContext(legacy);
        if (wglMakeCurrent(hdc, legacy) == .FALSE) return error.WGLContextFailed;
        defer _ = wglMakeCurrent(null, null);

        const create_attribs: wglCreateContextAttribsARB_t = @ptrCast(
            wglGetProcAddress("wglCreateContextAttribsARB") orelse {
                log.warn("driver lacks wglCreateContextAttribsARB", .{});
                return error.WGLContextFailed;
            },
        );

        const attribs = [_:0]c_int{
            WGL_CONTEXT_MAJOR_VERSION_ARB, major,
            WGL_CONTEXT_MINOR_VERSION_ARB, minor,
            WGL_CONTEXT_PROFILE_MASK_ARB,  WGL_CONTEXT_CORE_PROFILE_BIT_ARB,
        };
        const hglrc = create_attribs(hdc, null, &attribs) orelse {
            log.warn(
                "failed to create OpenGL {}.{} core context err={}",
                .{ major, minor, windows.GetLastError() },
            );
            return error.WGLContextFailed;
        };

        return .{ .hwnd = hwnd, .hdc = hdc, .hglrc = hglrc };
    }

    pub fn destroy(self: Context) void {
        _ = wglMakeCurrent(null, null);
        _ = wglDeleteContext(self.hglrc);
        _ = ReleaseDC(self.hwnd, self.hdc);
        _ = DestroyWindow(self.hwnd);
    }

    pub fn makeCurrent(self: Context) !void {
        if (wglMakeCurrent(self.hdc, self.hglrc) == .FALSE) {
            log.warn("wglMakeCurrent failed err={}", .{windows.GetLastError()});
            return error.WGLMakeCurrentFailed;
        }
    }

    pub fn releaseCurrent() void {
        _ = wglMakeCurrent(null, null);
    }
};
