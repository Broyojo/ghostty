# Ghostty for Windows (unofficial)

A native Windows app for [Ghostty](https://ghostty.org), built the way the
macOS app is: a platform-native UI (here C# and WinUI 3, the Windows App SDK)
around `libghostty`, the shared core written in Zig.

This lives in a fork. Ghostty's maintainers don't support Windows, so please
don't report problems with this app to the Ghostty project.

## Status

Working:

- Rendering with Direct3D 11, straight to the screen like Metal on macOS; it
  falls back to Direct3D's software renderer where there's no GPU driver
- Tabs in the title bar, splits (with draggable dividers, zoom, equalize and
  dimmed unfocused splits), multiple windows
- The command palette (Ctrl+Shift+P), find (Ctrl+Shift+F), the right-click menu
- The quick terminal on a global hotkey, e.g.
  `keybind = global:ctrl+grave_accent=toggle_quick_terminal`
- Themes, system fonts, config reload (Ctrl+Shift+,), `window-theme`,
  `background-opacity` (see-through, or acrylic with `background-blur`),
  high DPI
- Clipboard with Ghostty's paste protection, desktop notifications (OSC 9 and
  777) as toasts, progress reports (OSC 9;4) on the taskbar button, the
  bell, link previews, mouse hiding while typing
- Input methods (IMEs) for Japanese, Chinese, Korean and others, and dead
  keys
- PowerShell 7 (or Windows PowerShell) as the default shell, run through
  Windows Terminal's console host (OpenConsole), which is faster and more
  up to date than the one in Windows
- Restoring windows, tabs and splits (`window-save-state`): `always`
  restores them at every start; `default` only after Windows restarts
  Ghostty following an update or restart
- Dropping files on a terminal (inserts their paths), pasting files copied in
  Explorer, a scrollbar
- A shell menu next to the new-tab button, like Windows Terminal's: PowerShell,
  Command Prompt, Git Bash and each WSL distribution, also in the command
  palette as "New Tab: …"; splits run the same shell as the pane they split
- Shell integration for PowerShell, loaded automatically: new tabs and
  splits open in the current directory, prompts are marked (jump between
  them, no close confirmation at a prompt), and the title follows the
  directory and the running command
- Undo closing a terminal, tab or window (Ctrl+Shift+Z, redo with
  Ctrl+Shift+Y) for `undo-timeout` (5 seconds): it comes back with its
  processes still running
- Dragging a tab out of the tab strip into a new window, or onto another
  window's tabs, splits and running programs included
- The terminal inspector (Ctrl+Shift+I), drawn with Direct3D 11 below the
  terminal, like the macOS app's


## Installing

Download `GhosttyWindows-*-Setup.exe` from this fork's
[Releases](https://github.com/Broyojo/ghostty/releases) and run it. It installs
for your user only (no administrator rights needed), adds Ghostty to the Start
menu, and keeps it up to date: see `auto-update` and `auto-update-channel` in
the [config docs](https://ghostty.org/docs/config). The `Portable` zip runs
from any folder instead, without updates.

The downloads aren't code-signed yet, so Windows SmartScreen warns before the
first run: choose **More info**, then **Run anyway**.

Releases come in two channels: tagged versions (stable), and `windows-tip`,
rebuilt from every change to the `windows` branch.

## Building

You need [Zig](https://ziglang.org) 0.17.x (on any OS) and the
[.NET 10 SDK](https://dotnet.microsoft.com) on Windows.

1. Build `libghostty` for Windows. This works from Windows, macOS or Linux;
   from macOS or Linux it also installs the themes:

   ```sh
   zig build -Dapp-runtime=none -Dtarget=x86_64-windows-gnu -Doptimize=ReleaseFast
   ```

   This puts `ghostty.dll` in `zig-out/lib` and the resources (themes, shell
   integration, terminfo) in `zig-out/share`.

2. Build the app on Windows:

   ```sh
   dotnet publish windows/Ghostty/Ghostty.csproj -c Release -o publish
   ```

   `publish/GhosttyWindows.exe` is a self-contained app: copy the folder
   anywhere and run it. Debug builds (`dotnet build`) need the .NET runtime
   installed instead.

CI builds the same thing on every push: see
[`.github/workflows/windows-app.yml`](../.github/workflows/windows-app.yml).
The app is in each run's `Ghostty-windows-x64` artifact.

## Configuration

Ghostty reads its config from `%LOCALAPPDATA%\ghostty\config.ghostty`. The
shell is PowerShell unless `command` says otherwise, for example
`command = wsl.exe ~` or `command = "C:\Program Files\Git\bin\bash.exe" --login -i`
(quote paths with spaces). Every
option is documented at [ghostty.org/docs/config](https://ghostty.org/docs/config);
keybindings use Ctrl+Shift where macOS uses Cmd.

## Layout

- `Ghostty/`: the app
  - `GhosttyRuntime.cs`: the libghostty app, its callbacks and actions
  - `MainWindow.xaml(.cs)`: a window with tabs; also the quick terminal
  - `SplitPanel.cs`: a tab's split tree and its layout
  - `TerminalView.cs`: one terminal surface (rendering and input)
  - `CommandPalette.cs`, `SearchBar.cs`, `QuickTerminal.cs`, `GlobalKeys.cs`
  - `Interop/`: bindings to `ghostty.h` and the few Win32 calls needed
- `devhost/`: small C test programs for libghostty on Windows
