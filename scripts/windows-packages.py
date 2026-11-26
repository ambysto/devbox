#!/usr/bin/env python3
"""Verify NuGet PackageReference and Sdk entries under windows/ match the approved allowlist."""

from __future__ import annotations

import pathlib
import sys
import xml.etree.ElementTree as ET

APPROVED_SRC_PACKAGES: dict[str, set[str]] = {
    "Microsoft.WindowsAppSDK": {"2.5.1"},
    "Ambysto.Kit.License": {"0.3.0"},
    "Ambysto.Kit.Safety": {"0.3.0"},
    "Ambysto.Kit.Process": {"0.3.0"},
}

APPROVED_TEST_PACKAGES: dict[str, set[str]] = {
    "MSTest": {"4.4.1"},
}

APPROVED_INSTALLER_PACKAGES: dict[str, set[str]] = {
    "WixToolset.UI.wixext": {"5.0.2"},
}

APPROVED_WIX_SDKS: dict[str, set[str]] = {
    "WixToolset.Sdk": {"5.0.2"},
}


def check_root(root: pathlib.Path) -> int:
    if not root.is_dir():
        print(f"FAIL: windows directory not found: {root}", file=sys.stderr)
        return 1

    project_files = sorted(
        p
        for p in root.rglob("*.*proj")
        if "obj" not in p.parts and "bin" not in p.parts
    )
    if not project_files:
        print(f"FAIL: no project files found under {root}", file=sys.stderr)
        return 1

    failures: list[str] = []

    for proj in project_files:
        rel = proj.relative_to(root).as_posix()
        try:
            tree = ET.parse(proj)
        except ET.ParseError as exc:
            failures.append(f"{rel}: XML parse error: {exc}")
            continue

        xml_root = tree.getroot()
        sdk_attr = xml_root.attrib.get("Sdk", "")

        if rel.startswith("src/") or rel.startswith("pro/"):   # the private module is held to the src package set
            allowed = APPROVED_SRC_PACKAGES
        elif rel.startswith("tests/"):
            allowed = APPROVED_TEST_PACKAGES
        elif rel.startswith("installer/"):
            allowed = APPROVED_INSTALLER_PACKAGES
            if "/" in sdk_attr:
                sdk_name, sdk_ver = sdk_attr.split("/", 1)
                if sdk_name not in APPROVED_WIX_SDKS or sdk_ver not in APPROVED_WIX_SDKS[sdk_name]:
                    failures.append(f"{rel}: unapproved Sdk '{sdk_attr}'")
            else:
                failures.append(f"{rel}: installer project must pin WixToolset.Sdk/<version>")
        else:
            failures.append(f"{rel}: project in unexpected directory")
            continue

        for elem in xml_root.iter():
            tag = elem.tag.split("}")[-1]
            if tag == "PackageReference":
                pkg = elem.attrib.get("Include") or elem.attrib.get("Update") or ""
                ver = elem.attrib.get("Version")
                if ver is None:
                    ver_child = elem.find("Version")
                    if ver_child is not None and ver_child.text:
                        ver = ver_child.text.strip()
                if not pkg:
                    failures.append(f"{rel}: PackageReference missing Include")
                    continue
                if not ver:
                    failures.append(f"{rel}: PackageReference '{pkg}' missing explicit Version")
                    continue
                if "*" in ver:
                    failures.append(f"{rel}: PackageReference '{pkg}' uses floating version '{ver}'")
                    continue
                if pkg not in allowed:
                    failures.append(f"{rel}: unapproved package '{pkg}' (version '{ver}')")
                elif ver not in allowed[pkg]:
                    failures.append(
                        f"{rel}: package '{pkg}' version '{ver}' not in approved versions {sorted(allowed[pkg])}"
                    )

    if failures:
        for f in failures:
            print(f"FAIL [packages]: {f}", file=sys.stderr)
        return 1

    print(f"PASS: all NuGet packages and SDKs under {root} are on the approved list")
    return 0


if __name__ == "__main__":
    default_root = pathlib.Path(__file__).resolve().parent.parent / "windows"
    target = pathlib.Path(sys.argv[1]) if len(sys.argv) > 1 else default_root
    sys.exit(check_root(target))
