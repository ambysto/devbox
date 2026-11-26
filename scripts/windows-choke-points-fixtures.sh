#!/usr/bin/env bash
# Self-tests for scripts/windows-choke-points.sh using synthetic pass/fail fixtures.

set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "$0")" && pwd)"
CHECKER="$SCRIPT_DIR/windows-choke-points.sh"

TMP="$(mktemp -d)"
trap 'rm -rf "$TMP"' EXIT

make_valid_tree() {
  local base="$1"
  rm -rf "$base"
  mkdir -p \
    "$base/Ambysto.DevBox.Core/Stop" \
    "$base/Ambysto.DevBox.Core/Containers" \
    "$base/Ambysto.DevBox.Core/Licensing" \
    "$base/Ambysto.DevBox.Core/Suite" \
    "$base/Ambysto.DevBox.App"

  cat > "$base/Ambysto.DevBox.Core/Stop/Stopper.cs" <<'EOF'
namespace Ambysto.DevBox.Core.Stop;
public sealed class Stopper
{
    private const uint WM_CLOSE = 0x0010;
    public void StopConsole() => GenerateConsoleCtrlEvent(1, 100);
    private static void GenerateConsoleCtrlEvent(uint e, uint p) { }
}
EOF

  cat > "$base/Ambysto.DevBox.Core/Stop/AppQuitter.cs" <<'EOF'
namespace Ambysto.DevBox.Core.Stop;
public sealed class AppQuitter
{
    private const uint WM_CLOSE = 0x0010;
    public void Quit(nint hwnd) => PostMessageW(hwnd, WM_CLOSE, 0, 0);
    private static bool PostMessageW(nint h, uint m, nint w, nint l) => true;
}
EOF

  cat > "$base/Ambysto.DevBox.Core/Containers/ContainerActions.cs" <<'EOF'
using System.Diagnostics;
namespace Ambysto.DevBox.Core.Containers;
public sealed class ContainerActions
{
    public ProcessStartInfo Build() => new("docker.exe");
}
EOF

  cat > "$base/Ambysto.DevBox.App/SystemLauncher.cs" <<'EOF'
namespace Ambysto.DevBox.App;
public static class SystemLauncher
{
    public static void Open() => Windows.System.Launcher.LaunchUriAsync(null!);
}
EOF

  cat > "$base/Ambysto.DevBox.Core/Licensing/LoginItem.cs" <<'EOF'
using Microsoft.Win32;
namespace Ambysto.DevBox.Core.Licensing;
public sealed class LoginItem
{
    public void Write(RegistryKey k)
    {
        using var sub = k.OpenSubKey("Run", writable: true);
        sub?.SetValue("Ambysto DevBox", "\"C:\\app.exe\"");
        sub?.DeleteValue("Ambysto DevBox", false);
    }
}
EOF

  cat > "$base/Ambysto.DevBox.Core/Suite/SuiteFolderArgument.cs" <<'EOF'
namespace Ambysto.DevBox.Core.Suite;
public static class SuiteFolderArgument
{
    public const string FlagName = "--suite-folder";
}
EOF
}

# The third argument "module" runs the checker the way scripts/windows-choke-points-pro.sh does (the private Pro module).
run_checker() {
  local dir="$1"
  local mode="${2:-public}"
  if [ "$mode" = module ]; then
    DEVBOX_TRIPWIRE_MODULE=1 "$CHECKER" "$dir"
  else
    "$CHECKER" "$dir"
  fi
}

expect_pass() {
  local label="$1"
  local dir="$2"
  local mode="${3:-public}"
  if ! run_checker "$dir" "$mode" >/dev/null 2>&1; then
    echo "FAIL: expected pass for fixture '$label'" >&2
    run_checker "$dir" "$mode" || true
    exit 1
  fi
}

expect_fail() {
  local label="$1"
  local dir="$2"
  local mode="${3:-public}"
  if run_checker "$dir" "$mode" >/dev/null 2>&1; then
    echo "FAIL: expected failure for fixture '$label', but checker passed" >&2
    exit 1
  fi
}

# The private module's tree: only its history store, which may call DeleteFileW.
make_module_tree() {
  local base="$1"
  rm -rf "$base"
  mkdir -p "$base/Ambysto.DevBox.Pro"
  cat > "$base/Ambysto.DevBox.Pro/HistoryStore.cs" <<'EOF'
namespace Ambysto.DevBox.Core.Pro;
public sealed class HistoryStore
{
    public void Prune(string p) => DeleteFileW(p);
    private static bool DeleteFileW(string p) => true;
}
EOF
}

# 1. Valid baseline tree passes
make_valid_tree "$TMP/valid"
expect_pass "valid-baseline" "$TMP/valid"

# 2. TerminateProcess anywhere fails (CP1)
make_valid_tree "$TMP/bad-terminate"
echo 'class Bad { void M() { TerminateProcess(0, 1); } }' > "$TMP/bad-terminate/Ambysto.DevBox.App/Bad.cs"
expect_fail "TerminateProcess" "$TMP/bad-terminate"

# 3. Process.Kill anywhere fails (CP1)
make_valid_tree "$TMP/bad-kill"
echo 'class Bad { void M(System.Diagnostics.Process p) { p.Kill(); } }' > "$TMP/bad-kill/Ambysto.DevBox.App/Bad.cs"
expect_fail "Process.Kill" "$TMP/bad-kill"

# 4. Forbidden Docker flag "--volumes" or "system prune" fails (CP1)
make_valid_tree "$TMP/bad-docker-flag"
echo 'class Bad { string F = "--volumes"; }' > "$TMP/bad-docker-flag/Ambysto.DevBox.Core/Containers/Bad.cs"
expect_fail "docker-volumes-flag" "$TMP/bad-docker-flag"

make_valid_tree "$TMP/bad-system-prune"
echo 'class Bad { string F = "docker system prune"; }' > "$TMP/bad-system-prune/Ambysto.DevBox.Core/Containers/Bad.cs"
expect_fail "docker-system-prune" "$TMP/bad-system-prune"

# 5. File.Delete / FileInfo anywhere fails (CP1)
make_valid_tree "$TMP/bad-file-delete"
echo 'class Bad { void M() { System.IO.File.Delete("x"); } }' > "$TMP/bad-file-delete/Ambysto.DevBox.App/Bad.cs"
expect_fail "File.Delete" "$TMP/bad-file-delete"

make_valid_tree "$TMP/bad-fileinfo"
echo 'class Bad { void M() { var f = new System.IO.FileInfo("x"); } }' > "$TMP/bad-fileinfo/Ambysto.DevBox.App/Bad.cs"
expect_fail "FileInfo" "$TMP/bad-fileinfo"

# 6. GenerateConsoleCtrlEvent outside Stopper.cs fails (CP2)
make_valid_tree "$TMP/bad-ctrl-event"
echo 'class Bad { void M() { GenerateConsoleCtrlEvent(0, 0); } }' > "$TMP/bad-ctrl-event/Ambysto.DevBox.App/Bad.cs"
expect_fail "GenerateConsoleCtrlEvent-outside-Stopper" "$TMP/bad-ctrl-event"

# 7. PostMessageW outside AppQuitter.cs/Stopper.cs fails (CP3)
make_valid_tree "$TMP/bad-postmessage"
echo 'class Bad { void M() { PostMessageW(0, 0, 0, 0); } }' > "$TMP/bad-postmessage/Ambysto.DevBox.App/Bad.cs"
expect_fail "PostMessageW-outside-AppQuitter" "$TMP/bad-postmessage"

# 7b. A nested copy of an allowed path is not the allowed file: the allow patterns are anchored to the tree root.
make_valid_tree "$TMP/bad-nested-copy"
mkdir -p "$TMP/bad-nested-copy/Ambysto.DevBox.App/Nested/Ambysto.DevBox.Core/Stop"
echo 'class Bad { void M() { PostMessageW(0, 0, 0, 0); } }' > "$TMP/bad-nested-copy/Ambysto.DevBox.App/Nested/Ambysto.DevBox.Core/Stop/AppQuitter.cs"
expect_fail "PostMessageW-in-a-nested-copy" "$TMP/bad-nested-copy"

# 8. DeleteFileW fails in the public tree wherever it is, the old HistoryStore path included (CP4)
make_valid_tree "$TMP/bad-deletefilew"
echo 'class Bad { void M() { DeleteFileW("a"); } }' > "$TMP/bad-deletefilew/Ambysto.DevBox.App/Bad.cs"
expect_fail "DeleteFileW-in-public-tree" "$TMP/bad-deletefilew"

make_valid_tree "$TMP/bad-old-history-path"
mkdir -p "$TMP/bad-old-history-path/Ambysto.DevBox.Core/Pro" "$TMP/bad-old-history-path/Ambysto.DevBox.Pro"
echo 'class Bad { void M() { DeleteFileW("a"); } }' > "$TMP/bad-old-history-path/Ambysto.DevBox.Core/Pro/HistoryStore.cs"
expect_fail "DeleteFileW-at-the-old-HistoryStore-path" "$TMP/bad-old-history-path"
echo 'class Bad { void M() { DeleteFileW("a"); } }' > "$TMP/bad-old-history-path/Ambysto.DevBox.Pro/HistoryStore.cs"
rm -rf "$TMP/bad-old-history-path/Ambysto.DevBox.Core/Pro"
expect_fail "DeleteFileW-at-the-module-path-in-the-public-run" "$TMP/bad-old-history-path"

# 8b. The module tree: its history store may call DeleteFileW, nothing else in it may
make_module_tree "$TMP/module-ok"
expect_pass "module-history-store" "$TMP/module-ok" module
make_module_tree "$TMP/module-bad-delete"
echo 'class Bad { void M() { DeleteFileW("a"); } }' > "$TMP/module-bad-delete/Ambysto.DevBox.Pro/Other.cs"
expect_fail "module-DeleteFileW-outside-HistoryStore" "$TMP/module-bad-delete" module
make_module_tree "$TMP/module-nested"
mkdir -p "$TMP/module-nested/Ambysto.DevBox.Pro/Ambysto.DevBox.Core/Containers"
echo 'class Bad { void M() { System.Diagnostics.Process.Start("cmd.exe"); } }' > "$TMP/module-nested/Ambysto.DevBox.Pro/Ambysto.DevBox.Core/Containers/ContainerActions.cs"
expect_fail "module-nested-copy-of-a-choke-point-path" "$TMP/module-nested" module
make_module_tree "$TMP/module-bad-kill"
echo 'class Bad { void M(System.Diagnostics.Process p) { p.Kill(); } }' > "$TMP/module-bad-kill/Ambysto.DevBox.Pro/Other.cs"
expect_fail "module-Process.Kill" "$TMP/module-bad-kill" module

# 9. Process.Start outside ContainerActions.cs fails (CP5)
make_valid_tree "$TMP/bad-process-start"
echo 'class Bad { void M() { System.Diagnostics.Process.Start("cmd.exe"); } }' > "$TMP/bad-process-start/Ambysto.DevBox.App/Bad.cs"
expect_fail "Process.Start-outside-ContainerActions" "$TMP/bad-process-start"

# 10. Launcher outside SystemLauncher.cs fails (CP6)
make_valid_tree "$TMP/bad-launcher"
echo 'class Bad { void M() { Windows.System.Launcher.LaunchUriAsync(null!); } }' > "$TMP/bad-launcher/Ambysto.DevBox.App/Bad.cs"
expect_fail "Launcher-outside-SystemLauncher" "$TMP/bad-launcher"

# 11. Registry SetValue outside LoginItem.cs fails (CP7)
make_valid_tree "$TMP/bad-reg-write"
echo 'class Bad { void M(Microsoft.Win32.RegistryKey k) { k.SetValue("a", "b"); } }' > "$TMP/bad-reg-write/Ambysto.DevBox.App/Bad.cs"
expect_fail "Registry-SetValue-outside-LoginItem" "$TMP/bad-reg-write"

# 12. "--suite-folder" outside SuiteFolderArgument.cs fails (CP8)
make_valid_tree "$TMP/bad-suite-flag"
echo 'class Bad { string S = "--suite-folder"; }' > "$TMP/bad-suite-flag/Ambysto.DevBox.App/Bad.cs"
expect_fail "suite-folder-outside-SuiteFolderArgument" "$TMP/bad-suite-flag"

echo "PASS: all windows-choke-points fixture self-tests succeeded"
