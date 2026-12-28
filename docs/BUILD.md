# 构建与测试指南

本文说明如何从源码构建、运行测试与打包 Project Bunny DX12 Mod Manager。
按本文从零走一遍，预计 15–30 分钟。

> 适用：`main` 分支（当前单元测试 433 个）。仅支持 Windows x64（桌面端为 WPF）。

## 1. 环境要求

| 组件 | 要求 | 说明 |
| --- | --- | --- |
| 操作系统 | Windows 10 / 11 x64 | 桌面端基于 WPF |
| .NET SDK | 8.0.x（**SDK，不是 Runtime**） | `dotnet --list-sdks` 能看到 `8.0.x` |
| Git | 任意较新版本 | |
| 编辑器（可选） | VS Code + C# 扩展 | |

安装后**重开一个终端**验证：

```powershell
git --version
dotnet --list-sdks
```

## 2. 获取源码

```powershell
git clone https://github.com/lsCoding666/ProjectBunny-ModManager.git
cd ProjectBunny-ModManager
```

建议路径不含中文和空格，例如 `D:\Code\ProjectBunny-ModManager`。

## 3. 准备 DXC 运行时（首次运行测试前必做）

单元测试会用 `dxcompiler.dll` 把 HLSL 编译成 DXIL 并校验。仓库不包含这些二进制文件
（`.gitignore` 忽略了 `runtime/*.dll`），因此**全新克隆后直接 `dotnet test` 会有 21 个用例失败**，报错：

```
dxcompiler.dll not found in candidate runtime directories
```

### 做法 A（推荐）

1. 打开 [Releases](https://github.com/lsCoding666/ProjectBunny-ModManager/releases/latest)，下载
   `ProjectBunny-ModManager-*-win-x64.zip`；
2. 解压后把其中的 `runtime/` 目录复制到仓库根目录：

```
<repo>/runtime/d3d12.dll
<repo>/runtime/dxcompiler.dll
<repo>/runtime/dxil.dll
```

### 做法 B（已有 DXC 时）

把 `dxcompiler.dll`、`dxil.dll` 放进 `<repo>/runtime/`，或设置环境变量 `PBMM_DXC_DIR`：

```powershell
$env:PBMM_DXC_DIR = "D:\path\to\dxc"
```

### 查找顺序

`DxcCompilerInterop` 依次在下列位置寻找 `dxcompiler.dll`：

1. 环境变量 `PBMM_DXC_DIR`
2. `<测试输出目录>/runtime/`、`<测试输出目录>/`
3. 从测试输出目录 / 当前目录向上最多 7 层，每层的 `publish/runtime/` 与 `runtime/`

## 4. 运行测试

```powershell
dotnet test ProjectBunnyModManager.sln
```

首次运行会还原 NuGet 依赖，可能需要数分钟。成功时最后一行类似：

```
已通过! - 失败: 0，通过: 433，已跳过: 0，总计: 433
```

## 5. 运行 CLI

```powershell
dotnet run --project src/ProjectBunny.Cli/ProjectBunny.Cli.csproj -- --help
```

## 6. 发布

```powershell
dotnet publish src/ProjectBunny.Cli/ProjectBunny.Cli.csproj -c Release -o publish --no-self-contained
dotnet publish src/ProjectBunny.App/ProjectBunny.App.csproj -c Release -o publish --no-self-contained
```

产物输出到 `publish/`。`--no-self-contained` 产物需要目标机器安装 .NET 8 Desktop Runtime。

## 7. 仓库结构

| 路径 | 内容 |
| --- | --- |
| `src/ProjectBunny.Core/` | 核心库：转换器（V3 / V4）、配置解析、诊断 |
| `src/ProjectBunny.Cli/` | `pbmm.exe` 命令行入口 |
| `src/ProjectBunny.App/` | WPF 桌面管理器 |
| `tests/ProjectBunny.Core.Tests/` | xUnit 单元测试 |
| `docs/` | 文档（见 [README.md](README.md)） |

## 8. 常见问题

| 现象 | 原因 / 解决 |
| --- | --- |
| 21 个测试失败，`dxcompiler.dll not found...` | 未做第 3 步 |
| `dotnet` 不是内部或外部命令 | 没有重开终端；或装的是 Runtime 不是 SDK |
| `git` 不是内部或外部命令 | 安装后未重开终端 / 未重启 |
| `dotnet restore` 卡住 | 网络问题，重试或使用代理 |
| 路径报错、找不到文件 | 仓库路径含中文或空格 |

> 提交代码时请勿用 `git add .`：`runtime/` 下的 `LICENSE.txt`、`runtime-meta.json` 等文件未被忽略，会被误加入。
