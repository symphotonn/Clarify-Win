#!/usr/bin/env bash
# Driver for the Clarify Windows app (WPF / .NET 8), run FROM WSL against the Windows host.
#
# WPF is Windows-only — it cannot run under Linux/xvfb. So this driver does NOT launch a
# Linux process; it drives the real Windows host from WSL using the Windows .NET SDK
# (dotnet.exe), taskkill.exe, cmd.exe, and PowerShell for screenshots / hotkey injection.
#
# Usage:
#   ./driver.sh build            # stop running instance, then build the solution (Debug)
#   ./driver.sh test             # run the xUnit suite
#   ./driver.sh run              # launch the app (tray icon; no main window)
#   ./driver.sh stop             # kill all running instances
#   ./driver.sh shot [out.png]   # screenshot the primary Windows screen -> PNG
#   ./driver.sh trigger [out.png]# fire the global hotkey to pop the overlay, then screenshot
#   ./driver.sh all              # build + test + run + shot   (the smoke path)
#
# Env overrides:
#   DOTNET   path to Windows dotnet.exe (default: /mnt/c/Program Files/dotnet/dotnet.exe)
set -uo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
# Skill lives at <unit>/.claude/skills/run-clarify-windows/ ; unit root is three levels up.
UNIT_ROOT="$(cd "$SCRIPT_DIR/../../.." && pwd)"

DOTNET="${DOTNET:-/mnt/c/Program Files/dotnet/dotnet.exe}"
SLN_WIN="$(wslpath -w "$UNIT_ROOT/Clarify.sln")"
EXE_WSL="$UNIT_ROOT/Clarify/bin/Debug/net8.0-windows/Clarify.exe"
EXE_WIN="$(wslpath -w "$EXE_WSL" 2>/dev/null || echo "")"

log() { printf '\n==> %s\n' "$*"; }

stop_app() {
  # A running instance LOCKS the output exe -> build fails with MSB3027/MSB3021.
  taskkill.exe /F /IM Clarify.exe >/dev/null 2>&1 || true
  sleep 2
}

cmd_build() {
  log "Stopping any running instance (it locks the .exe)"
  stop_app
  log "Building $SLN_WIN (Debug)"
  "$DOTNET" build "$SLN_WIN" -c Debug
}

cmd_test() {
  log "Running tests"
  "$DOTNET" test "$SLN_WIN" -c Debug
}

cmd_run() {
  if [ ! -f "$EXE_WSL" ]; then
    echo "Build first: $EXE_WSL not found" >&2; return 1
  fi
  log "Launching Clarify (tray app — look for the tray icon, no window opens)"
  cmd.exe /c start "" "$EXE_WIN"
  sleep 4
  tasklist.exe 2>/dev/null | grep -i clarify || echo "(Clarify not visible in tasklist)"
}

cmd_stop() {
  log "Stopping Clarify"
  stop_app
  echo "stopped"
}

cmd_shot() {
  local out="${1:-$UNIT_ROOT/tmp_screenshot.png}"
  local out_win; out_win="$(wslpath -w "$out")"
  log "Screenshot -> $out"
  powershell.exe -NoProfile -Command "Add-Type -AssemblyName System.Windows.Forms,System.Drawing; \$b=[System.Windows.Forms.Screen]::PrimaryScreen.Bounds; \$bmp=New-Object System.Drawing.Bitmap \$b.Width,\$b.Height; \$g=[System.Drawing.Graphics]::FromImage(\$bmp); \$g.CopyFromScreen(\$b.Location,[System.Drawing.Point]::Empty,\$b.Size); \$bmp.Save('${out_win//\\/\\\\}'); Write-Output ('saved ' + \$b.Width + 'x' + \$b.Height)"
}

cmd_trigger() {
  # Opens Notepad with sample text, selects it, fires the global hotkey (Ctrl+Shift+Space) via
  # keybd_event, waits for the overlay to open + stream, then screenshots.
  # NOTE: needs a single running instance with "Hotkeys registered: True" (see Gotchas),
  # and a configured API key for a real explanation to stream.
  local out="${1:-$UNIT_ROOT/tmp_overlay.png}"
  local out_win; out_win="$(wslpath -w "$out")"
  log "Triggering overlay -> $out"
  powershell.exe -NoProfile -ExecutionPolicy Bypass -Command "
Add-Type -AssemblyName System.Windows.Forms,System.Drawing;
\$sig = '[DllImport(\"user32.dll\")] public static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, System.UIntPtr dwExtraInfo);';
\$k = Add-Type -MemberDefinition \$sig -Name Kbd -Namespace Win32 -PassThru;
\$ws = New-Object -ComObject WScript.Shell;
Start-Process notepad; Start-Sleep -Milliseconds 1200;
\$ws.AppActivate('Notepad') | Out-Null; Start-Sleep -Milliseconds 400;
\$ws.SendKeys('Photosynthesis is the process plants use to convert light into energy.'); Start-Sleep -Milliseconds 400;
\$ws.SendKeys('^a'); Start-Sleep -Milliseconds 400;
\$k::keybd_event(0x11,0,0,[System.UIntPtr]::Zero);   # Ctrl down
\$k::keybd_event(0x10,0,0,[System.UIntPtr]::Zero);   # Shift down
\$k::keybd_event(0x20,0,0,[System.UIntPtr]::Zero); Start-Sleep -Milliseconds 60;  # Space down
\$k::keybd_event(0x20,0,2,[System.UIntPtr]::Zero);   # Space up
\$k::keybd_event(0x10,0,2,[System.UIntPtr]::Zero);   # Shift up
\$k::keybd_event(0x11,0,2,[System.UIntPtr]::Zero);   # Ctrl up
Start-Sleep -Seconds 4;
\$b=[System.Windows.Forms.Screen]::PrimaryScreen.Bounds;
\$bmp=New-Object System.Drawing.Bitmap \$b.Width,\$b.Height;
\$g=[System.Drawing.Graphics]::FromImage(\$bmp);
\$g.CopyFromScreen(\$b.Location,[System.Drawing.Point]::Empty,\$b.Size);
\$bmp.Save('${out_win//\\/\\\\}'); Write-Output 'captured';
"
}

case "${1:-}" in
  build)   cmd_build ;;
  test)    cmd_test ;;
  run)     cmd_run ;;
  stop)    cmd_stop ;;
  shot)    shift; cmd_shot "${1:-}" ;;
  trigger) shift; cmd_trigger "${1:-}" ;;
  all)     cmd_build && cmd_test && cmd_run && cmd_shot ;;
  *) echo "usage: $0 {build|test|run|stop|shot [out.png]|trigger [out.png]|all}" >&2; exit 2 ;;
esac
