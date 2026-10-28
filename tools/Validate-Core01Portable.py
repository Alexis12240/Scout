"""Reproduce cloud checks with explicit limits; never launches the Windows application."""
import argparse
import datetime
import hashlib
import json
import os
from pathlib import Path
import platform
import subprocess
import sys
import time

ROOT = Path(__file__).resolve().parents[1]
PROJECTS = ("Scout.Calculator.Checks", "Scout.Actions.Checks", "Scout.Filters.Checks", "Scout.QueryAffinity.Checks", "Scout.DocumentInspection.Checks", "Scout.Setup.Checks", "Scout.Distribution.Checks", "Scout.Engine.Checks", "Scout.Hybrid.Checks", "Scout.Retrieval.Checks",
            "Scout.Documents.Checks", "Scout.Batch.Checks", "Scout.TextPlanning.Checks", "Scout.Scheduling.Checks", "Scout.Orchestration.Checks",
            "Scout.SearchCoordinator.Checks", "Scout.Catalog.Checks", "Scout.NativePriority.Checks", "Scout.Maintenance.Checks", "Scout.Health.Checks",
            "Scout.Proof.Checks", "Scout.Hash.Checks", "Scout.Timeline.Checks", "Scout.PdfProcessor.Checks", "Scout.PdfTextCoordinator.Checks", "Scout.MediaPlanning.Checks", "Scout.MediaExecution.Checks", "Scout.Extraction.Checks", "Scout.Recovery.Checks", "Scout.Backend.Checks", "Scout.Pipeline.Checks")


def source_hash():
    digest = hashlib.sha256()
    for folder in ("src", "native", "semantic", "tools", "tests", "installer"):
        for file in sorted((ROOT / folder).rglob("*")):
            relative = file.relative_to(ROOT)
            if not file.is_file() or set(relative.parts) & {"bin", "obj", "target", "__pycache__"}:
                continue
            digest.update(relative.as_posix().encode("utf-8") + b"\0")
            digest.update(hashlib.sha256(file.read_bytes()).digest())
    return digest.hexdigest()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--dotnet", default="dotnet")
    parser.add_argument("--cross-native", action="store_true", help="Also cross-compile the Windows Rust DLL; requires its installed target")
    parser.add_argument("--cargo", default="cargo")
    parser.add_argument("--rustc", default="rustc")
    parser.add_argument("--output", type=Path, default=ROOT / ".evaluation/portable-validation")
    args = parser.parse_args()
    output = args.output.absolute()
    output.mkdir(parents=True, exist_ok=True)
    cases = [("runtime-python", [sys.executable, "-m", "unittest", "discover", "-s", "tests", "-p", "test_runtime_bundle.py", "-v"])]
    for project in PROJECTS:
        command = [args.dotnet, "run", "--project", f"tests/{project}", "-c", "Release", "-p:ScoutNativeEnabled=false"]
        if project == "Scout.Backend.Checks":
            command += ["--", "--managed-only"]
        cases.append((project, command))
    cases += [("setup-panel-build", [args.dotnet, "build", "src/Scout.Setup/Scout.Setup.csproj", "-c", "Release", "-p:EnableWindowsTargeting=true"]),
              ("package-tool-build", [args.dotnet, "build", "tools/Scout.Package/Scout.Package.csproj", "-c", "Release"]),
              ("ntfs-component-build", [args.dotnet, "build", "src/Scout.Ntfs.Service/Scout.Ntfs.Service.csproj", "-c", "Release", "-p:ScoutNativeEnabled=false", "-p:EnableWindowsTargeting=true"]),
              ("app-build", [args.dotnet, "build", "src/Scout.App/Scout.App.csproj", "-c", "Release", "-p:ScoutNativeEnabled=false"]),
              ("multimodal-build", [args.dotnet, "build", "tests/Scout.Multimodal.Checks", "-c", "Release", "-p:ScoutNativeEnabled=false", "-p:EnableWindowsTargeting=true"]),
              ("navigation-build", [args.dotnet, "build", "tests/Scout.Navigation.Checks", "-c", "Release", "-p:ScoutNativeEnabled=false", "-p:EnableWindowsTargeting=true"])]
    cases.append(("startup-build", [args.dotnet, "build", "tests/Scout.Startup.Checks", "-c", "Release", "-p:ScoutNativeEnabled=false", "-p:EnableWindowsTargeting=true"]))
    native_versions = None
    if args.cross_native:
        sysroot = Path(subprocess.check_output([args.rustc, "--print", "sysroot"], text=True).strip())
        verbose = subprocess.check_output([args.rustc, "-vV"], text=True)
        host = next(line.removeprefix("host: ") for line in verbose.splitlines() if line.startswith("host: "))
        linker = sysroot / "lib/rustlib" / host / "bin" / ("rust-lld.exe" if platform.system() == "Windows" else "rust-lld")
        if not linker.is_file():
            raise FileNotFoundError(linker)
        native_versions = dict(Rustc=subprocess.check_output([args.rustc, "--version"], text=True).strip(),
                               Cargo=subprocess.check_output([args.cargo, "--version"], text=True).strip(),
                               Target="x86_64-pc-windows-msvc")
        cases.append(("native-windows-cross-build", [args.cargo, "rustc", "--manifest-path", "native/scout_identity/Cargo.toml",
                      "--target", "x86_64-pc-windows-msvc", "--target-dir", str(output / "native-cross"),
                      "--release", "--offline", "--locked", "--", "-C", "linker=" + str(linker),
                      "-C", "link-arg=/NOENTRY", "-C", "link-arg=/NODEFAULTLIB"]))
    report = dict(CapturedAt=datetime.datetime.now(datetime.timezone.utc).isoformat(), SourceSha256=source_hash(),
                  Platform=platform.platform(), Python=platform.python_version(),
                  Dotnet=subprocess.check_output([args.dotnet, "--version"], text=True).strip(), NativeCrossBuild=native_versions, Checks=[],
                  Limits=["Synthetic temporary corpora; no personal library, GGUF inference or GPU acceptance.",
                          "Windows app and multimedia projects are compiled only; no WPF screen is executed.",
                          "Backend.Checks explicitly runs --managed-only: its native decoder and live NTFS probe are excluded, not passed.",
                          "Live NTFS/USN, native content identity and visual acceptance require Windows; installation is outside this implementation stage.",
                          "The CORE01 integration suite is excluded: its strong identity assertion requires Windows and also fails on the original snapshot under Linux."])
    try:
        for name, command in cases:
            started = time.monotonic()
            with (output / f"{name}.log").open("w", encoding="utf-8") as log:
                try:
                    environment = dict(os.environ, RUSTC=args.rustc) if name == "native-windows-cross-build" else None
                    completed = subprocess.run(command, cwd=ROOT, stdout=log, stderr=subprocess.STDOUT, timeout=300, env=environment)
                    status = completed.returncode
                except subprocess.TimeoutExpired:
                    status = -1
                    log.write("\nValidation timed out after 300 seconds.\n")
            report["Checks"].append(dict(Name=name, ExitCode=status, Seconds=round(time.monotonic() - started, 3), Log=f"{name}.log"))
            print(f"{'PASS' if status == 0 else 'FAIL'} {name}", flush=True)
    finally:
        report["EndingSourceSha256"] = source_hash()
        report["SourceUnchangedDuringValidation"] = report["SourceSha256"] == report["EndingSourceSha256"]
        report["PortableChecksPassed"] = (report["SourceUnchangedDuringValidation"] and len(report["Checks"]) == len(cases)
                                          and all(case["ExitCode"] == 0 for case in report["Checks"]))
        report["CORE01Accepted"] = False
        (output / "report.json").write_text(json.dumps(report, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    return 0 if report["PortableChecksPassed"] else 1


if __name__ == "__main__":
    sys.exit(main())
