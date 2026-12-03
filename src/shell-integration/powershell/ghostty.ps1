# Ghostty shell integration for PowerShell: Windows PowerShell 5.1 and
# PowerShell 7 and later.
#
# Ghostty loads this automatically (see the shell-integration option). To
# load it yourself, for example from your profile:
#
#   if ($env:GHOSTTY_RESOURCES_DIR) {
#     . (Join-Path $env:GHOSTTY_RESOURCES_DIR 'shell-integration\powershell\ghostty.ps1')
#   }
#
# It reports the working directory (OSC 7), so new tabs and splits open in
# the same place; marks prompts and command output (OSC 133), for jumping
# between prompts and selecting output; and sets the title and cursor
# shape, as the other shells' integrations do.

if ($global:__ghostty_integration) { return }
$global:__ghostty_integration = $true

$global:__ghostty_features = "$env:GHOSTTY_SHELL_FEATURES" -split ','
$global:__ghostty_original_prompt = $function:prompt
$global:__ghostty_executing = $false

function global:__ghostty_clean([string] $s) {
    # Control characters (like ESC or BEL in a directory name) could end
    # our sequences early and start others.
    $s -replace '[\x00-\x1f\x7f]', ''
}

function global:prompt {
    # First, before anything below changes them.
    $succeeded = $global:?
    $exit_code = $global:LASTEXITCODE

    $e = [char]27
    $bel = [char]7
    $out = ''

    if ($global:__ghostty_executing) {
        # End of the command's output, with its status.
        $status = 0
        if (-not $succeeded) { $status = 1 }
        $out += "$e]133;D;$status$bel"
        $global:__ghostty_executing = $false
    }

    $location = $executionContext.SessionState.Path.CurrentLocation
    if ($location.Provider.Name -eq 'FileSystem') {
        $path = __ghostty_clean $location.ProviderPath
        # Drive paths only: kitty-shell-cwd://HOST/C:/Users/me
        if ($path -match '^[A-Za-z]:\\') {
            $url_path = $path -replace '\\', '/'
            $out += "$e]7;kitty-shell-cwd://$(__ghostty_clean $env:COMPUTERNAME)/$url_path$bel"
        }
        if ($global:__ghostty_features -contains 'title') {
            $title = $path
            if ($HOME -and $path.StartsWith($HOME, [StringComparison]::OrdinalIgnoreCase)) {
                $title = '~' + $path.Substring($HOME.Length)
            }
            $out += "$e]2;$title$bel"
        }
    }

    $cursor = $global:__ghostty_features | Where-Object { $_ -like 'cursor*' }
    if ($cursor) {
        # A bar, blinking unless cursor:steady.
        if ($cursor -eq 'cursor:steady') { $out += "$e[6 q" } else { $out += "$e[5 q" }
    }

    # Start of the prompt, then the prompt itself, then start of input.
    # PowerShell doesn't redraw its prompt when the terminal resizes, so
    # Ghostty mustn't clear it (redraw=0). Clicks in the command line can
    # move the cursor with the arrow keys (cl=line).
    $out += "$e]133;A;redraw=0;cl=line;aid=$PID$bel"
    if ($global:__ghostty_original_prompt) {
        $out += & $global:__ghostty_original_prompt
    } else {
        $out += "PS $($location)$('>' * ($nestedPromptLevel + 1)) "
    }
    $out += "$e]133;B$bel"

    # The original prompt may have run commands of its own.
    $global:LASTEXITCODE = $exit_code
    $out
}

# PSReadLine reads each command line; wrap it to mark where the command's
# output starts.
if (Get-Command PSConsoleHostReadLine -ErrorAction SilentlyContinue) {
    $global:__ghostty_original_readline = $function:PSConsoleHostReadLine

    function global:PSConsoleHostReadLine {
        $line = & $global:__ghostty_original_readline
        if (-not "$line".Trim()) { return $line }

        $e = [char]27
        $bel = [char]7
        $out = ''
        if ($global:__ghostty_features | Where-Object { $_ -like 'cursor*' }) {
            $out += "$e[0 q"
        }
        if ($global:__ghostty_features -contains 'title') {
            $out += "$e]2;$(__ghostty_clean $line)$bel"
        }
        $out += "$e]133;C$bel"
        [Console]::Write($out)

        $global:__ghostty_executing = $true
        $line
    }
}
