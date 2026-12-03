// headless: end-to-end check of libghostty on Windows without a UI.
//
// Creates an app and a surface (shell via ConPTY, rendering via WGL),
// types a command, saves the latest rendered frame as frame.bmp, then
// tears everything down, timing each step. Fork-only test tool.
//
// Usage: headless.exe [output-dir] [exit]
//
// With "exit", the shell is told to exit instead and the surface is freed
// after libghostty asks to close it (the child-exited teardown path).
//
// Build (from the repo root, after building libghostty for Windows):
//   zig cc -target x86_64-windows-gnu -Izig-out/include \
//     windows/devhost/headless.c zig-out/lib/ghostty.lib -o zig-out/lib/headless.exe

#include <windows.h>
#include <stdio.h>
#include <string.h>

#include "ghostty.h"

static volatile LONG g_render_count;
static volatile LONG g_close_requested;

static void on_wakeup(void* ud) { (void)ud; }

static bool on_action(ghostty_app_t app, ghostty_target_s target, ghostty_action_s action) {
  (void)app;
  (void)target;
  if (action.tag == GHOSTTY_ACTION_RENDER) {
    InterlockedIncrement(&g_render_count);
    return true;
  }
  return false;
}

static ghostty_clipboard_read_result_e on_read_clipboard(void* ud, ghostty_clipboard_e c, void* st,
                                                         const char* const* mimes, size_t n,
                                                         bool confirm) {
  (void)ud; (void)c; (void)st; (void)mimes; (void)n; (void)confirm;
  return GHOSTTY_CLIPBOARD_READ_UNSUPPORTED;
}

static void on_confirm_read_clipboard(void* ud, const ghostty_clipboard_confirm_s* s, void* st,
                                      ghostty_clipboard_request_e r) {
  (void)ud; (void)s; (void)st; (void)r;
}

static void on_write_clipboard(void* ud, ghostty_clipboard_e c, const ghostty_clipboard_content_s* x,
                               size_t n, bool confirm) {
  (void)ud; (void)c; (void)x; (void)n; (void)confirm;
}

static void on_close_surface(void* ud, bool process_alive) {
  (void)ud;
  printf("close_surface(process_alive=%d)\n", process_alive);
  InterlockedExchange(&g_close_requested, 1);
}

static void write_bmp(const char* path, const ghostty_surface_frame_s* f) {
  FILE* fp = fopen(path, "wb");
  if (!fp) {
    printf("cannot write %s\n", path);
    return;
  }
  uint32_t data = f->width * f->height * 4;
  BITMAPFILEHEADER fh = {0};
  BITMAPINFOHEADER ih = {0};
  fh.bfType = 0x4D42;
  fh.bfOffBits = sizeof(fh) + sizeof(ih);
  fh.bfSize = fh.bfOffBits + data;
  ih.biSize = sizeof(ih);
  ih.biWidth = (LONG)f->width;
  ih.biHeight = -(LONG)f->height;  // top-down
  ih.biPlanes = 1;
  ih.biBitCount = 32;
  ih.biCompression = BI_RGB;
  fwrite(&fh, sizeof(fh), 1, fp);
  fwrite(&ih, sizeof(ih), 1, fp);
  fwrite(f->pixels, 1, data, fp);
  fclose(fp);
}

int main(int argc, char** argv) {
  setvbuf(stdout, NULL, _IONBF, 0);
  const char* out_dir = argc > 1 ? argv[1] : ".";
  bool exit_mode = argc > 2 && strcmp(argv[2], "exit") == 0;

  if (ghostty_init((uintptr_t)argc, argv) != 0) {
    printf("ghostty_init failed\n");
    return 1;
  }
  ghostty_config_t cfg = ghostty_config_new();
  ghostty_config_load_default_files(cfg);
  ghostty_config_finalize(cfg);

  ghostty_runtime_config_s rt = {0};
  rt.wakeup_cb = on_wakeup;
  rt.action_cb = on_action;
  rt.read_clipboard_cb = on_read_clipboard;
  rt.confirm_read_clipboard_cb = on_confirm_read_clipboard;
  rt.write_clipboard_cb = on_write_clipboard;
  rt.close_surface_cb = on_close_surface;
  ghostty_app_t app = ghostty_app_new(&rt, cfg);
  printf("app_new -> %p\n", (void*)app);
  if (!app) return 1;

  ghostty_surface_config_s sc = ghostty_surface_config_new();
  sc.platform_tag = GHOSTTY_PLATFORM_WINDOWS;
  sc.platform.windows.hwnd = NULL;
  sc.scale_factor = 1.0;
  ghostty_surface_t surface = ghostty_surface_new(app, &sc);
  printf("surface_new -> %p\n", (void*)surface);
  if (!surface) return 1;

  ghostty_surface_set_size(surface, 800, 480);
  ghostty_surface_set_focus(surface, true);

  ghostty_surface_frame_s last = {0};
  int frames = 0;
  for (int i = 0; i < 180; i++) {  // ~3s at 16ms
    ghostty_app_tick(app);
    if (exit_mode && g_close_requested) break;
    if (i == 60) {
      const char* cmd = exit_mode ? "exit\r" : "echo hello from ghostty on windows\r";
      ghostty_surface_text(surface, cmd, strlen(cmd));
    }
    ghostty_surface_frame_s f;
    if (ghostty_surface_take_frame(surface, &f)) {
      frames++;
      if (last.internal) ghostty_surface_frame_free(&last);
      last = f;
    }
    Sleep(16);
  }

  ghostty_surface_size_s sz = ghostty_surface_size(surface);
  printf("grid %ux%u, px %ux%u, render actions=%ld, frames taken=%d\n", sz.columns, sz.rows,
         sz.width_px, sz.height_px, g_render_count, frames);
  if (last.internal) {
    char path[MAX_PATH];
    snprintf(path, sizeof(path), "%s\\frame.bmp", out_dir);
    printf("last frame %ux%u -> %s\n", last.width, last.height, path);
    write_bmp(path, &last);
    ghostty_surface_frame_free(&last);
  }

  DWORD t0 = GetTickCount();
  printf("surface_free...\n");
  ghostty_surface_free(surface);
  printf("surface_free done in %lums\n", GetTickCount() - t0);
  t0 = GetTickCount();
  ghostty_app_free(app);
  printf("app_free done in %lums\n", GetTickCount() - t0);
  return 0;
}
