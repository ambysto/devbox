#!/usr/bin/env bash
# Self-tests for scripts/windows-packages.sh using synthetic pass/fail fixtures.

set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "$0")" && pwd)"
CHECKER="$SCRIPT_DIR/windows-packages.sh"

TMP="$(mktemp -d)"
trap 'rm -rf "$TMP"' EXIT

make_valid() {
  local base="$1"
  rm -rf "$base"
  mkdir -p "$base/src/Core" "$base/src/App" "$base/tests/Core.Tests" "$base/installer"

  cat > "$base/src/Core/Core.csproj" <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <ItemGroup>
    <PackageReference Include="Ambysto.Kit.License" Version="0.3.0" />
    <PackageReference Include="Ambysto.Kit.Safety" Version="0.3.0" />
    <PackageReference Include="Ambysto.Kit.Process" Version="0.3.0" />
  </ItemGroup>
</Project>
EOF

  cat > "$base/src/App/App.csproj" <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <ItemGroup>
    <PackageReference Include="Microsoft.WindowsAppSDK" Version="2.5.1" />
  </ItemGroup>
</Project>
EOF

  cat > "$base/tests/Core.Tests/Core.Tests.csproj" <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <ItemGroup>
    <PackageReference Include="MSTest" Version="4.4.1" />
  </ItemGroup>
</Project>
EOF

  cat > "$base/installer/Installer.wixproj" <<'EOF'
<Project Sdk="WixToolset.Sdk/5.0.2">
  <ItemGroup>
    <PackageReference Include="WixToolset.UI.wixext" Version="5.0.2" />
  </ItemGroup>
</Project>
EOF
}

make_valid "$TMP/valid"
"$CHECKER" "$TMP/valid" >/dev/null

# Unapproved package in src fails
make_valid "$TMP/bad-pkg"
cat > "$TMP/bad-pkg/src/Core/Core.csproj" <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <ItemGroup>
    <PackageReference Include="Newtonsoft.Json" Version="13.0.3" />
  </ItemGroup>
</Project>
EOF
if "$CHECKER" "$TMP/bad-pkg" >/dev/null 2>&1; then
  echo "FAIL: expected unapproved package to fail" >&2
  exit 1
fi

# Wrong version fails
make_valid "$TMP/bad-ver"
cat > "$TMP/bad-ver/src/Core/Core.csproj" <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <ItemGroup>
    <PackageReference Include="Ambysto.Kit.Process" Version="0.2.0" />
  </ItemGroup>
</Project>
EOF
if "$CHECKER" "$TMP/bad-ver" >/dev/null 2>&1; then
  echo "FAIL: expected wrong package version to fail" >&2
  exit 1
fi

# Floating version fails
make_valid "$TMP/bad-float"
cat > "$TMP/bad-float/src/Core/Core.csproj" <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <ItemGroup>
    <PackageReference Include="Ambysto.Kit.Process" Version="0.3.*" />
  </ItemGroup>
</Project>
EOF
if "$CHECKER" "$TMP/bad-float" >/dev/null 2>&1; then
  echo "FAIL: expected floating version to fail" >&2
  exit 1
fi

# The private module (pro/) is held to the same package set as src/
make_valid "$TMP/pro-ok"
mkdir -p "$TMP/pro-ok/pro/Pro"
cat > "$TMP/pro-ok/pro/Pro/Pro.csproj" <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <ItemGroup>
    <ProjectReference Include="../../src/Core/Core.csproj" />
  </ItemGroup>
</Project>
EOF
if ! "$CHECKER" "$TMP/pro-ok" >/dev/null 2>&1; then
  echo "FAIL: expected a module project without packages to pass" >&2
  exit 1
fi

make_valid "$TMP/pro-bad"
mkdir -p "$TMP/pro-bad/pro/Pro"
cat > "$TMP/pro-bad/pro/Pro/Pro.csproj" <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <ItemGroup>
    <PackageReference Include="Newtonsoft.Json" Version="13.0.3" />
  </ItemGroup>
</Project>
EOF
if "$CHECKER" "$TMP/pro-bad" >/dev/null 2>&1; then
  echo "FAIL: expected an unapproved package in the module to fail" >&2
  exit 1
fi

echo "PASS: all windows-packages fixture self-tests succeeded"
