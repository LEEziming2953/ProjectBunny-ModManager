# Build & Test Guide

This guide explains how to build, test, and publish Project Bunny DX12 Mod Manager from source.
Following it from scratch takes about 15–30 minutes.

> Applies to: `main` (currently 433 unit tests). Windows x64 only (the desktop app is WPF).

## 1. Requirements

| Component | Requirement | Notes |
| --- | --- | --- |
| OS | Windows 10 / 11 x64 | The desktop app is WPF |
| .NET SDK | 8.0.x (**SDK, not the Runtime**) | `dotnet --list-sdks` must list `8.0.x` |
| Git | any recent version | |
| Editor (optional) | VS Code + C# extension | |

Open a **new terminal** after installing and verify:

```powershell
git --version
dotnet --list-sdks
```

## 2. Get the source

```powershell
git clone https://github.com/lsCoding666/ProjectBunny-ModManager.git
cd ProjectBunny-ModManager
```

Avoid Chinese characters and spaces in the path, e.g. `D:\Code\ProjectBunny-ModManager`.

## 3. Prepare the DXC runtime (required before running tests)

The unit tests use `dxcompiler.dll` to compile HLSL to DXIL and validate the output. The repository
does not contain these binaries (`.gitignore` ignores `runtime/*.dll`), so **a fresh clone fails
21 of 433 tests** with:

```
dxcompiler.dll not found in candidate runtime directories
```

### Option A (recommended)

1. Open [Releases](https://github.com/lsCoding666/ProjectBunny-ModManager/releases/latest) and download
   `ProjectBunny-ModManager-*-win-x64.zip`;
2. Copy the `runtime/` folder from the archive to the repository root:

```
<repo>/runtime/d3d12.dll
<repo>/runtime/dxcompiler.dll
<repo>/runtime/dxil.dll
```

### Option B (if you already have DXC)

Put `dxcompiler.dll` and `dxil.dll` into `<repo>/runtime/`, or point the `PBMM_DXC_DIR`
environment variable at their folder:

```powershell
$env:PBMM_DXC_DIR = "D:\path\to\dxc"
```

### Search order

`DxcCompilerInterop` looks for `dxcompiler.dll` in:

1. the `PBMM_DXC_DIR` environment variable;
2. `<test output dir>/runtime/` and `<test output dir>/`;
3. up to 7 levels up from the test output dir / current directory, checking `publish/runtime/` and `runtime/` at each level.

## 4. Run the tests

```powershell
dotnet test ProjectBunnyModManager.sln
```

The first run restores NuGet packages and may take a few minutes. On success the last line looks like:

```
Passed! - Failed: 0, Passed: 433, Skipped: 0, Total: 433
```

## 5. Run the CLI

```powershell
dotnet run --project src/ProjectBunny.Cli/ProjectBunny.Cli.csproj -- --help
```

## 6. Publish

```powershell
dotnet publish src/ProjectBunny.Cli/ProjectBunny.Cli.csproj -c Release -o publish --no-self-contained
dotnet publish src/ProjectBunny.App/ProjectBunny.App.csproj -c Release -o publish --no-self-contained
```

Output goes to `publish/`. `--no-self-contained` builds require the .NET 8 Desktop Runtime on the target machine.

## 7. Repository structure

| Path | Contents |
| --- | --- |
| `src/ProjectBunny.Core/` | Core library: converters (V3 / V4), config parsing, diagnostics |
| `src/ProjectBunny.Cli/` | `pbmm.exe` command-line entry point |
| `src/ProjectBunny.App/` | WPF desktop manager |
| `tests/ProjectBunny.Core.Tests/` | xUnit test suite |
| `docs/` | Documentation (see [README.md](README.md)) |

## 8. Troubleshooting

| Symptom | Cause / fix |
| --- | --- |
| 21 tests fail with `dxcompiler.dll not found...` | Complete step 3 |
| `dotnet` is not recognized | Terminal not reopened; or a Runtime was installed instead of the SDK |
| `git` is not recognized | Terminal not reopened / reboot after installing |
| `dotnet restore` hangs | Network issue; retry or use a proxy |
| File-not-found / path errors | Repository path contains Chinese characters or spaces |

> Do not use `git add .` when committing: files under `runtime/` such as `LICENSE.txt` and
> `runtime-meta.json` are not ignored and would be added by accident.