// devhost: a minimal Win32 window around libghostty for testing the core
// on Windows (or under Wine). It is NOT the Windows app; that lives in
// windows/ as a WinUI 3 project. This exists so the core can be driven
// interactively with nothing but a C compiler.
//
// Build (from the repo root, after building libghostty for Windows):
//
//   zig build -Dapp-runtime=none -Dtarget=x86_64-windows-gnu -Demit-macos-app=false
//   zig cc -target x86_64-windows-gnu -Izig-out/include \
//     windows/devhost/devhost.c zig-out/lib/ghostty.lib \
//     -luser32 -lgdi32 -o zig-out/lib/devhost.exe
//
// Then run zig-out/lib/devhost.exe (it needs ghostty.dll next to it).
//
// It renders by taking CPU frames from ghostty_surface_take_frame and
// blitting them with GDI. Input is forwarded with the Windows scancode as
// the native keycode and text from ToUnicode.

#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <stdarg.h>
#include <stdio.h>
#include <string.h>

#include "ghostty.h"

#define WM_GHOSTTY_WAKEUP (WM_APP + 1)
#define WM_GHOSTTY_CLIPBOARD_READ (WM_APP + 2)
#define WM_GHOSTTY_CLOSE (WM_APP + 3)

static HWND g_hwnd;
static ghostty_app_t g_app;
static ghostty_surface_t g_surface;
static ghostty_surface_frame_s g_frame;
static volatile LONG g_wakeup_pending;

// A pending clipboard read, completed from the message loop.
static void* g_clip_state;

static void log_msg(const char* fmt, ...) {
  va_list ap;
  va_start(ap, fmt);
  vfprintf(stdout, fmt, ap);
  va_end(ap);
  fflush(stdout);
}

// ---------------------------------------------------------------------------
// Runtime callbacks

// Called from any thread. Coalesce wakeups into one posted message.
static void on_wakeup(void* ud) {
  (void)ud;
  if (InterlockedExchange(&g_wakeup_pending, 1) == 0)
    PostMessageW(g_hwnd, WM_GHOSTTY_WAKEUP, 0, 0);
}

static bool on_action(ghostty_app_t app, ghostty_target_s target, ghostty_action_s action) {
  (void)app;
  (void)target;
  switch (action.tag) {
    case GHOSTTY_ACTION_RENDER:
      InvalidateRect(g_hwnd, NULL, FALSE);
      return true;

    case GHOSTTY_ACTION_SET_TITLE: {
      const char* t = action.action.set_title.title;
      if (!t) return true;
      int n = MultiByteToWideChar(CP_UTF8, 0, t, -1, NULL, 0);
      WCHAR* w = (WCHAR*)HeapAlloc(GetProcessHeap(), 0, n * sizeof(WCHAR));
      if (w) {
        MultiByteToWideChar(CP_UTF8, 0, t, -1, w, n);
        SetWindowTextW(g_hwnd, w);
        HeapFree(GetProcessHeap(), 0, w);
      }
      return true;
    }

    case GHOSTTY_ACTION_QUIT:
    case GHOSTTY_ACTION_CLOSE_WINDOW:
      PostMessageW(g_hwnd, WM_GHOSTTY_CLOSE, 0, 0);
      return true;

    default:
      return false;
  }
}

static ghostty_clipboard_read_result_e on_read_clipboard(void* ud,
                                                         ghostty_clipboard_e clipboard,
                                                         void* state,
                                                         const char* const* mimes,
                                                         size_t mimes_len,
                                                         bool confirm) {
  (void)ud;
  (void)mimes;
  (void)mimes_len;
  (void)confirm;
  if (clipboard != GHOSTTY_CLIPBOARD_STANDARD) return GHOSTTY_CLIPBOARD_READ_UNSUPPORTED;
  // Complete after returning, from the message loop.
  g_clip_state = state;
  PostMessageW(g_hwnd, WM_GHOSTTY_CLIPBOARD_READ, 0, 0);
  return GHOSTTY_CLIPBOARD_READ_STARTED;
}

static void complete_clipboard_read(void) {
  void* state = g_clip_state;
  g_clip_state = NULL;
  if (!state) return;

  char* utf8 = NULL;
  int utf8_len = 0;
  if (OpenClipboard(g_hwnd)) {
    HANDLE h = GetClipboardData(CF_UNICODETEXT);
    const WCHAR* w = h ? (const WCHAR*)GlobalLock(h) : NULL;
    if (w) {
      utf8_len = WideCharToMultiByte(CP_UTF8, 0, w, -1, NULL, 0, NULL, NULL);
      utf8 = (char*)HeapAlloc(GetProcessHeap(), 0, utf8_len);
      if (utf8) WideCharToMultiByte(CP_UTF8, 0, w, -1, utf8, utf8_len, NULL, NULL);
      GlobalUnlock(h);
    }
    CloseClipboard();
  }

  ghostty_clipboard_content_s content = {
      .mime = "text/plain",
      .data = utf8 ? utf8 : "",
      .len = utf8 && utf8_len > 0 ? (size_t)(utf8_len - 1) : 0,
  };
  ghostty_clipboard_complete_s complete = {0};
  complete.contents = &content;
  complete.contents_len = 1;
  complete.confirmed = true;
  ghostty_surface_complete_clipboard_request(g_surface, &complete, state);
  if (utf8) HeapFree(GetProcessHeap(), 0, utf8);
}

static void on_confirm_read_clipboard(void* ud,
                                      const ghostty_clipboard_confirm_s* s,
                                      void* state,
                                      ghostty_clipboard_request_e req) {
  (void)ud;
  (void)s;
  (void)state;
  (void)req;
}

static void on_write_clipboard(void* ud,
                               ghostty_clipboard_e clipboard,
                               const ghostty_clipboard_content_s* contents,
                               size_t len,
                               bool confirm) {
  (void)ud;
  (void)confirm;
  if (clipboard != GHOSTTY_CLIPBOARD_STANDARD || len == 0) return;
  const ghostty_clipboard_content_s* c = &contents[0];
  int n = MultiByteToWideChar(CP_UTF8, 0, c->data, (int)c->len, NULL, 0);
  HGLOBAL mem = GlobalAlloc(GMEM_MOVEABLE, (n + 1) * sizeof(WCHAR));
  if (!mem) return;
  WCHAR* w = (WCHAR*)GlobalLock(mem);
  MultiByteToWideChar(CP_UTF8, 0, c->data, (int)c->len, w, n);
  w[n] = 0;
  GlobalUnlock(mem);
  if (OpenClipboard(g_hwnd)) {
    EmptyClipboard();
    if (!SetClipboardData(CF_UNICODETEXT, mem)) GlobalFree(mem);
    CloseClipboard();
  } else {
    GlobalFree(mem);
  }
}

static void on_close_surface(void* ud, bool process_alive) {
  (void)ud;
  (void)process_alive;
  PostMessageW(g_hwnd, WM_GHOSTTY_CLOSE, 0, 0);
}

// ---------------------------------------------------------------------------
// Input

static ghostty_input_mods_e current_mods(void) {
  int m = GHOSTTY_MODS_NONE;
  if (GetKeyState(VK_SHIFT) & 0x8000) m |= GHOSTTY_MODS_SHIFT;
  if (GetKeyState(VK_CONTROL) & 0x8000) m |= GHOSTTY_MODS_CTRL;
  if (GetKeyState(VK_MENU) & 0x8000) m |= GHOSTTY_MODS_ALT;
  if ((GetKeyState(VK_LWIN) | GetKeyState(VK_RWIN)) & 0x8000) m |= GHOSTTY_MODS_SUPER;
  if (GetKeyState(VK_CAPITAL) & 1) m |= GHOSTTY_MODS_CAPS;
  if (GetKeyState(VK_NUMLOCK) & 1) m |= GHOSTTY_MODS_NUM;
  if (GetKeyState(VK_RSHIFT) & 0x8000) m |= GHOSTTY_MODS_SHIFT_RIGHT;
  if (GetKeyState(VK_RCONTROL) & 0x8000) m |= GHOSTTY_MODS_CTRL_RIGHT;
  if (GetKeyState(VK_RMENU) & 0x8000) m |= GHOSTTY_MODS_ALT_RIGHT;
  if (GetKeyState(VK_RWIN) & 0x8000) m |= GHOSTTY_MODS_SUPER_RIGHT;
  return (ghostty_input_mods_e)m;
}

// Text a key produces with the given keyboard state, as UTF-8.
static int key_text(UINT vk, UINT scancode, const BYTE state[256], char out[16]) {
  WCHAR buf[8];
  // Flag 4: don't change the keyboard (dead key) state.
  int n = ToUnicode(vk, scancode, state, buf, 8, 4);
  if (n <= 0) return 0;
  return WideCharToMultiByte(CP_UTF8, 0, buf, n, out, 15, NULL, NULL);
}

static void handle_key(WPARAM wparam, LPARAM lparam, bool down) {
  UINT vk = (UINT)wparam;
  UINT scancode = (lparam >> 16) & 0xff;
  bool extended = (lparam >> 24) & 1;
  bool repeat = down && ((lparam >> 30) & 1);

  ghostty_input_key_s key = {0};
  key.action = !down ? GHOSTTY_ACTION_RELEASE : repeat ? GHOSTTY_ACTION_REPEAT : GHOSTTY_ACTION_PRESS;
  key.mods = current_mods();
  key.keycode = extended ? (0xe000 | scancode) : scancode;

  char text[16] = {0};
  if (down) {
    BYTE state[256];
    GetKeyboardState(state);

    // Ghostty encodes control sequences itself from the key and mods, so
    // only pass printable text: compute it without Ctrl held.
    BYTE nostate[256];
    memcpy(nostate, state, sizeof(nostate));
    nostate[VK_CONTROL] = nostate[VK_LCONTROL] = nostate[VK_RCONTROL] = 0;
    int n = key_text(vk, scancode, nostate, text);
    if (n > 0 && (unsigned char)text[0] >= 0x20 && text[0] != 0x7f) {
      text[n] = 0;
      key.text = text;
      // Shift is "consumed" when it changed the text.
      if (key.mods & GHOSTTY_MODS_SHIFT) key.consumed_mods = GHOSTTY_MODS_SHIFT;
    }

    // The codepoint with no modifiers, used for keybindings.
    BYTE empty[256] = {0};
    WCHAR u[4];
    int un = ToUnicode(vk, scancode, empty, u, 4, 4);
    if (un == 1) key.unshifted_codepoint = u[0];
  }

  ghostty_surface_key(g_surface, key);
}

static void mouse_button(UINT msg) {
  ghostty_input_mouse_state_e state = GHOSTTY_MOUSE_PRESS;
  ghostty_input_mouse_button_e button = GHOSTTY_MOUSE_LEFT;
  switch (msg) {
    case WM_LBUTTONUP: state = GHOSTTY_MOUSE_RELEASE; /* fallthrough */
    case WM_LBUTTONDOWN: button = GHOSTTY_MOUSE_LEFT; break;
    case WM_RBUTTONUP: state = GHOSTTY_MOUSE_RELEASE; /* fallthrough */
    case WM_RBUTTONDOWN: button = GHOSTTY_MOUSE_RIGHT; break;
    case WM_MBUTTONUP: state = GHOSTTY_MOUSE_RELEASE; /* fallthrough */
    case WM_MBUTTONDOWN: button = GHOSTTY_MOUSE_MIDDLE; break;
  }
  if (state == GHOSTTY_MOUSE_PRESS) SetCapture(g_hwnd);
  else ReleaseCapture();
  ghostty_surface_mouse_button(g_surface, state, button, current_mods());
}

// ---------------------------------------------------------------------------
// Painting

static void paint(HWND hwnd) {
  ghostty_surface_frame_s f;
  if (g_surface && ghostty_surface_take_frame(g_surface, &f)) {
    if (g_frame.internal) ghostty_surface_frame_free(&g_frame);
    g_frame = f;
  }

  PAINTSTRUCT ps;
  HDC dc = BeginPaint(hwnd, &ps);
  if (g_frame.pixels) {
    BITMAPINFO bmi = {0};
    bmi.bmiHeader.biSize = sizeof(bmi.bmiHeader);
    bmi.bmiHeader.biWidth = (LONG)g_frame.width;
    bmi.bmiHeader.biHeight = -(LONG)g_frame.height;  // top-down
    bmi.bmiHeader.biPlanes = 1;
    bmi.bmiHeader.biBitCount = 32;
    bmi.bmiHeader.biCompression = BI_RGB;
    SetDIBitsToDevice(dc, 0, 0, g_frame.width, g_frame.height, 0, 0, 0, g_frame.height,
                      g_frame.pixels, &bmi, DIB_RGB_COLORS);
  }
  EndPaint(hwnd, &ps);
}

// ---------------------------------------------------------------------------
// Window

static LRESULT CALLBACK wnd_proc(HWND hwnd, UINT msg, WPARAM wparam, LPARAM lparam) {
  switch (msg) {
    case WM_GHOSTTY_WAKEUP:
      InterlockedExchange(&g_wakeup_pending, 0);
      if (g_app) ghostty_app_tick(g_app);
      return 0;

    case WM_GHOSTTY_CLIPBOARD_READ:
      complete_clipboard_read();
      return 0;

    case WM_GHOSTTY_CLOSE:
      DestroyWindow(hwnd);
      return 0;

    case WM_PAINT:
      paint(hwnd);
      return 0;

    case WM_ERASEBKGND:
      return 1;  // We paint the whole client area.

    case WM_SIZE:
      if (g_surface && LOWORD(lparam) > 0 && HIWORD(lparam) > 0)
        ghostty_surface_set_size(g_surface, LOWORD(lparam), HIWORD(lparam));
      return 0;

    case WM_SETFOCUS:
      if (g_surface) ghostty_surface_set_focus(g_surface, true);
      return 0;

    case WM_KILLFOCUS:
      if (g_surface) ghostty_surface_set_focus(g_surface, false);
      return 0;

    case WM_KEYDOWN:
    case WM_SYSKEYDOWN:
      // Let Alt+F4 close the window.
      if (msg == WM_SYSKEYDOWN && wparam == VK_F4) break;
      if (g_surface) handle_key(wparam, lparam, true);
      return 0;

    case WM_KEYUP:
    case WM_SYSKEYUP:
      if (g_surface) handle_key(wparam, lparam, false);
      return 0;

    case WM_MOUSEMOVE:
      if (g_surface)
        ghostty_surface_mouse_pos(g_surface, (short)LOWORD(lparam), (short)HIWORD(lparam),
                                  current_mods());
      return 0;

    case WM_LBUTTONDOWN:
    case WM_LBUTTONUP:
    case WM_RBUTTONDOWN:
    case WM_RBUTTONUP:
    case WM_MBUTTONDOWN:
    case WM_MBUTTONUP:
      if (g_surface) mouse_button(msg);
      return 0;

    case WM_MOUSEWHEEL:
      if (g_surface)
        ghostty_surface_mouse_scroll(g_surface, 0,
                                     (double)GET_WHEEL_DELTA_WPARAM(wparam) / WHEEL_DELTA, 0);
      return 0;

    case WM_DESTROY:
      PostQuitMessage(0);
      return 0;
  }
  return DefWindowProcW(hwnd, msg, wparam, lparam);
}

int main(int argc, char** argv) {
  if (ghostty_init((uintptr_t)argc, argv) != 0) {
    log_msg("ghostty_init failed\n");
    return 1;
  }

  ghostty_config_t config = ghostty_config_new();
  ghostty_config_load_default_files(config);
  ghostty_config_finalize(config);

  HINSTANCE instance = GetModuleHandleW(NULL);
  WNDCLASSEXW wc = {0};
  wc.cbSize = sizeof(wc);
  wc.lpfnWndProc = wnd_proc;
  wc.hInstance = instance;
  wc.hCursor = LoadCursorW(NULL, (LPCWSTR)IDC_IBEAM);
  wc.lpszClassName = L"GhosttyDevHost";
  RegisterClassExW(&wc);

  g_hwnd = CreateWindowExW(0, wc.lpszClassName, L"Ghostty (devhost)", WS_OVERLAPPEDWINDOW,
                           CW_USEDEFAULT, CW_USEDEFAULT, 1000, 640, NULL, NULL, instance, NULL);
  if (!g_hwnd) {
    log_msg("CreateWindowExW failed: %lu\n", GetLastError());
    return 1;
  }

  ghostty_runtime_config_s rt = {0};
  rt.wakeup_cb = on_wakeup;
  rt.action_cb = on_action;
  rt.read_clipboard_cb = on_read_clipboard;
  rt.confirm_read_clipboard_cb = on_confirm_read_clipboard;
  rt.write_clipboard_cb = on_write_clipboard;
  rt.close_surface_cb = on_close_surface;
  g_app = ghostty_app_new(&rt, config);
  if (!g_app) {
    log_msg("ghostty_app_new failed\n");
    return 1;
  }

  ghostty_surface_config_s sc = ghostty_surface_config_new();
  sc.platform_tag = GHOSTTY_PLATFORM_WINDOWS;
  sc.platform.windows.hwnd = g_hwnd;
  sc.scale_factor = 1.0;
  g_surface = ghostty_surface_new(g_app, &sc);
  if (!g_surface) {
    log_msg("ghostty_surface_new failed\n");
    return 1;
  }

  RECT rc;
  GetClientRect(g_hwnd, &rc);
  ghostty_surface_set_size(g_surface, rc.right - rc.left, rc.bottom - rc.top);

  ShowWindow(g_hwnd, SW_SHOW);
  SetFocus(g_hwnd);

  MSG msg;
  while (GetMessageW(&msg, NULL, 0, 0) > 0) {
    // No TranslateMessage: key text comes from ToUnicode in handle_key.
    DispatchMessageW(&msg);
  }

  // Skip ghostty_surface_free/ghostty_app_free for now: surface teardown
  // currently hangs on Windows. The OS reclaims everything on exit.
  ExitProcess(0);
}
