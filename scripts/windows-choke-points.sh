#!/usr/bin/env bash
# Enforces Ambysto DevBox Windows v1 architectural choke points (CP1-CP8).
# Every sensitive API call must live in its designated file; banned APIs may not appear anywhere in windows/src.

set -euo pipefail

ROOT="${1:-$(cd "$(dirname "$0")/.." && pwd)/windows/src}"

if [ ! -d "$ROOT" ]; then
  echo "FAIL: source root not found: $ROOT" >&2
  exit 1
fi

fail=0

# Strip // line comments and /* */ block comments while preserving line numbers.
strip_comments() {
  python3 -c '
import re, sys

for path in sys.argv[1:]:
    try:
        text = open(path, encoding="utf-8").read()
    except OSError:
        continue
    out = []
    i = 0
    n = len(text)
    in_str = False
    in_verbatim = False
    in_char = False
    in_line = False
    in_block = False
    while i < n:
        c = text[i]
        nxt = text[i + 1] if i + 1 < n else ""
        if in_line:
            if c == "\n":
                in_line = False
                out.append("\n")
            i += 1
        elif in_block:
            if c == "*" and nxt == "/":
                in_block = False
                i += 2
            else:
                if c == "\n":
                    out.append("\n")
                i += 1
        elif in_verbatim:
            out.append(c)
            if c == "\"" and nxt == "\"":
                out.append(nxt)
                i += 2
            elif c == "\"":
                in_verbatim = False
                i += 1
            else:
                i += 1
        elif in_str:
            out.append(c)
            if c == "\\" and i + 1 < n:
                out.append(nxt)
                i += 2
            elif c == "\"":
                in_str = False
                i += 1
            else:
                i += 1
        elif in_char:
            out.append(c)
            if c == "\\" and i + 1 < n:
                out.append(nxt)
                i += 2
            elif c == "\x27":
                in_char = False
                i += 1
            else:
                i += 1
        else:
            if c == "/" and nxt == "/":
                in_line = True
                i += 2
            elif c == "/" and nxt == "*":
                in_block = True
                i += 2
            elif c == "@" and nxt == "\"":
                in_verbatim = True
                out.append(c)
                out.append(nxt)
                i += 2
            elif c == "\"":
                in_str = True
                out.append(c)
                i += 1
            elif c == "\x27":
                in_char = True
                out.append(c)
                i += 1
            else:
                out.append(c)
                i += 1
    cleaned = "".join(out)
    for idx, line in enumerate(cleaned.splitlines(), 1):
        print(f"{path}:{idx}:{line}")
' "$@"
}

mapfile -t CS_FILES < <(find "$ROOT" -type f -name '*.cs' ! -path '*/obj/*' ! -path '*/bin/*' | sort)
if [ "${#CS_FILES[@]}" -eq 0 ]; then
  echo "FAIL: no .cs files found under $ROOT" >&2
  exit 1
fi

CLEANED="$(strip_comments "${CS_FILES[@]}")"

check_only_in() {
  local label="$1"
  local pattern="$2"
  local allowed_regex="$3"
  local hits
  hits="$(printf '%s\n' "$CLEANED" | grep -E "$pattern" || true)"
  if [ -z "$hits" ]; then
    return
  fi
  local bad
  bad="$(printf '%s\n' "$hits" | grep -Ev "^${ROOT}/$allowed_regex" || true)"
  if [ -n "$bad" ]; then
    echo "FAIL [$label]: found outside allowed file ($allowed_regex):" >&2
    printf '%s\n' "$bad" >&2
    fail=1
  fi
}

check_banned_everywhere() {
  local label="$1"
  local pattern="$2"
  local hits
  hits="$(printf '%s\n' "$CLEANED" | grep -E "$pattern" || true)"
  if [ -n "$hits" ]; then
    echo "FAIL [$label]: banned API/token found:" >&2
    printf '%s\n' "$hits" >&2
    fail=1
  fi
}

# CP1: Banned everywhere in windows/src
check_banned_everywhere "CP1-no-TerminateProcess" '\bTerminateProcess\b'
check_banned_everywhere "CP1-no-Process.Kill" '\.Kill\s*\('
check_banned_everywhere "CP1-no-EndTask" '\bEndTask\b'
check_banned_everywhere "CP1-no-WM_QUIT" '\bWM_QUIT\b'
check_banned_everywhere "CP1-no-taskkill" '\btaskkill\b'
check_banned_everywhere "CP1-no-File-or-Directory-Delete" '\b(File|Directory)\.Delete\b'
check_banned_everywhere "CP1-no-FileSystem-Delete" '\bFileSystem\.Delete(File|Directory)\b'
check_banned_everywhere "CP1-no-FileSystemInfo" '\b(FileInfo|DirectoryInfo|FileSystemInfo)\b'
check_banned_everywhere "CP1-no-RemoveDirectory" '\bRemoveDirectory[AW]?\b'
check_banned_everywhere "CP1-no-Shell-file-ops" '\b(SHFileOperation[AW]?|IFileOperation|SHEmptyRecycleBin[AW]?)\b'
check_banned_everywhere "CP1-no-CreateProcess-or-ShellExecute" '\b(CreateProcess[AW]?|ShellExecute(Ex)?[AW]?|WinExec)\b'
check_banned_everywhere "CP1-no-runas" '\brunas\b'
check_banned_everywhere "CP1-no-docker-system-prune" 'system\s+prune'
check_banned_everywhere "CP1-no-forbidden-docker-flags" '"--(all|volumes|force|until)"'

# CP2: Console stop signals only in Stopper.cs
check_only_in "CP2-console-stop-signals" \
  '\b(GenerateConsoleCtrlEvent|AttachConsole|FreeConsole|SetConsoleCtrlHandler)\b' \
  'Ambysto\.DevBox\.Core/Stop/Stopper\.cs:'

# CP3: WM_CLOSE / PostMessageW only in AppQuitter.cs and Stopper.cs
check_only_in "CP3-window-close-message" \
  '\b(PostMessage[AW]?|WM_CLOSE)\b' \
  'Ambysto\.DevBox\.Core/Stop/(AppQuitter|Stopper)\.cs:'

# CP4: the history store's DeleteFileW is the only delete the app does, and it lives in the private Pro module. The public run
# (windows/src) bans DeleteFile everywhere; scripts/windows-choke-points-pro.sh sets DEVBOX_TRIPWIRE_MODULE=1 and then allows it in
# Ambysto.DevBox.Pro/HistoryStore.cs only.
if [ "${DEVBOX_TRIPWIRE_MODULE:-0}" = 1 ]; then
  check_only_in "CP4-history-delete-file" \
    '\bDeleteFile[AW]?\b' \
    'Ambysto\.DevBox\.Pro/HistoryStore\.cs:'
else
  check_banned_everywhere "CP4-no-delete-file-in-public" '\bDeleteFile[AW]?\b'
fi

# CP5: Process.Start / ProcessStartInfo only in ContainerActions.cs
check_only_in "CP5-process-spawn" \
  '\b(Process\.Start|ProcessStartInfo)\b' \
  'Ambysto\.DevBox\.Core/Containers/ContainerActions\.cs:'

# CP6: Windows.System.Launcher only in SystemLauncher.cs
check_only_in "CP6-system-launcher" \
  '\b(Windows\.System\.Launcher|Launcher\.LaunchUriAsync|LaunchUriAsync)\b' \
  'Ambysto\.DevBox\.App/SystemLauncher\.cs:'

# CP7: Registry writes only in LoginItem.cs
check_only_in "CP7-registry-write" \
  '\.(SetValue|CreateSubKey|DeleteValue|DeleteSubKey|DeleteSubKeyTree)\s*\(' \
  'Ambysto\.DevBox\.Core/Licensing/LoginItem\.cs:'

check_only_in "CP7-registry-open-writable" \
  '\.OpenSubKey\s*\([^)]*(true|writable\s*:\s*true|RegistryKeyPermissionCheck\.ReadWriteSubTree|RegistryRights\.Write|RegistryRights\.SetValue)' \
  'Ambysto\.DevBox\.Core/Licensing/LoginItem\.cs:'

# CP8: "--suite-folder" only in SuiteFolderArgument.cs
check_only_in "CP8-suite-folder-flag" \
  '"--suite-folder"' \
  'Ambysto\.DevBox\.Core/Suite/SuiteFolderArgument\.cs:'

# Verify every choke-point file exists so renames cannot silently bypass checks.
if [ "${DEVBOX_TRIPWIRE_MODULE:-0}" = 1 ]; then
  REQUIRED_FILES=("$ROOT/Ambysto.DevBox.Pro/HistoryStore.cs")
else
  REQUIRED_FILES=(
    "$ROOT/Ambysto.DevBox.Core/Stop/Stopper.cs"
    "$ROOT/Ambysto.DevBox.Core/Stop/AppQuitter.cs"
    "$ROOT/Ambysto.DevBox.Core/Containers/ContainerActions.cs"
    "$ROOT/Ambysto.DevBox.App/SystemLauncher.cs"
    "$ROOT/Ambysto.DevBox.Core/Licensing/LoginItem.cs"
    "$ROOT/Ambysto.DevBox.Core/Suite/SuiteFolderArgument.cs"
  )
fi

for req in "${REQUIRED_FILES[@]}"; do
  if [ ! -f "$req" ]; then
    echo "FAIL [missing-choke-point-file]: expected $req to exist" >&2
    fail=1
  fi
done

# The module is flat. The allow patterns above are not anchored, so a nested copy of a choke-point path inside the module would
# match them: in module mode every file must sit directly in Ambysto.DevBox.Pro/.
if [ "${DEVBOX_TRIPWIRE_MODULE:-0}" = 1 ]; then
  for f in "${CS_FILES[@]}"; do
    rel="${f#"$ROOT"/}"
    if [[ ! "$rel" =~ ^Ambysto\.DevBox\.Pro/[^/]+\.cs$ ]]; then
      echo "FAIL [module-not-flat]: $rel is not a file directly in Ambysto.DevBox.Pro/" >&2
      fail=1
    fi
  done
fi

if [ "$fail" -ne 0 ]; then
  exit 1
fi

echo "PASS: all Windows choke-point checks succeeded ($ROOT)"
