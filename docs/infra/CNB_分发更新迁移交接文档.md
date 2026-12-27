# ProjectBunny ModManager 切换 CNB 分发与自动更新交接文档

- **编写日期**：2026-12-23
- **目标仓库（本地）**：`D:\ProjectBunny-Test\ModManager`
- **主仓库（GitHub）**：`lsCoding666/ProjectBunny-ModManager`（`origin`）
- **镜像仓库（CNB）**：组织 `lsCoding666`，仓库 `ProjectBunny-ModManager`（已通过 `cnb-init-from` 完成初始化，可见性为**公开**；用户已实测 `/-/git/raw/main/profiles/index.json` 匿名 HEAD 返回 **HTTP 200**）
- **目标 Host**：由用户向接手 Agent 提供或从 CNB 仓库页复制，下文统一记作 `<CNB_HOST>`（不含 `https://` 与尾部斜杠）

---

## 1. 当前本地仓库状态与注意事项（重要）

1. **Git 远程与分支**
   - `origin`：`https://github.com/lsCoding666/ProjectBunny-ModManager.git`
   - 当前分支：`main`
   - 最新提交：`ba0ca36`（`release(v2.2.1): fix V4 multi-INI double namespace flattening, add conflict auto-disable toggle, instant-save settings, warning logging & crash dump collection`）
   - 最新可见 Tag：`v1.12.1`
   - 当前仓库**无** `.cnb.yml`，也**无** `.github/workflows/*.yml`
2. **工作区未提交改动（严禁误改或混入提交）**
   当前有以下 V4 转换器与着色器相关未提交改动，执行 CNB 迁移时**不要修改、不要暂存、不要回滚**：
   - 已修改（10 个）：
     - `src/ProjectBunny.Core/Services/Converter/V3ScheduleEmitter.cs`
     - `src/ProjectBunny.Core/Services/ConverterV4/Emit/V4IniCodeGenerator.cs`
     - `src/ProjectBunny.Core/Services/ConverterV4/Graph/ModExecutionGraph.cs`
     - `src/ProjectBunny.Core/Services/ConverterV4/Graph/OffscreenBakeBuilder.cs`
     - `src/ProjectBunny.Core/Services/ConverterV4/Graph/PreSkinChainBuilder.cs`
     - `src/ProjectBunny.Core/Services/ConverterV4/Graph/UnsupportedEffectPruner.cs`
     - `src/ProjectBunny.Core/Services/ConverterV4/Reflection/HlslReflectionModel.cs`
     - `src/ProjectBunny.Core/Services/ConverterV4/Reflection/HlslSemanticClassifier.cs`
     - `src/ProjectBunny.Core/Services/Dx12ModService.cs`
     - `tests/ProjectBunny.Core.Tests/ConverterV4GraphCompilerTests.cs`
   - 未跟踪新增（6 个）：
     - `bundled-skills/port-dx12-mods/shaders/generic_dx11_bones_to_dx12_palette.{hlsl,cso}`
     - `bundled-skills/port-dx12-mods/shaders/generic_dx12_palette_to_dx11_bones.{hlsl,cso}`
     - `bundled-skills/port-dx12-mods/shaders/generic_lbs_skin_range_dx12.{hlsl,cso}`
3. **之前一轮操作确认**
   - `ProjectBunnyRuntimeService.cs` 曾临时编辑过，但已在同轮完整回滚，当前仓库保持干净可编译状态。

---

## 2. 迁移方案总览（CNB 优先 + GitHub 自动回退）

CNB 公开仓库的 **Release 附件直链**与 **Git Raw 文件直链**支持免登录匿名下载，适合国内用户直连；但 CNB 的 OpenAPI 元数据接口通常需要鉴权 Token，不适合客户端匿名直调。因此采用以下方案：

1. **管理器本体更新（`AppUpdateService.cs`）**：
   - 发版时在 CNB Release 附件中额外附带一个兼容 GitHub Release JSON 结构的 **`latest.json`**（包含 `tag_name`、`name`、`html_url`、`published_at`、`body`、`assets[].name`、`assets[].browser_download_url`）。
   - 默认先请求 `https://<CNB_HOST>/lsCoding666/ProjectBunny-ModManager/-/releases/latest/download/latest.json`。
   - 失败（404、非 2xx、超时、缺少 `tag_name`）时，自动回退到原有的 GitHub Releases API（`https://api.github.com/repos/lsCoding666/ProjectBunny-ModManager/releases/latest`），原有 403/429 网页重定向回退逻辑保持不变。
   - **兼容性**：保留 `CheckForUpdatesAsync(..., releaseApiUrl: ...)` 显式传参时仅请求该单一地址的行为，避免破坏现有单元测试与自定义源配置。
2. **运行时 `d3d12.dll` 在线下载（`AppSettings.cs` + `ProjectBunnyRuntimeService.cs`）**：
   - `DefaultRuntimeDownloadUrl` 切换为固定直链：
     `https://<CNB_HOST>/lsCoding666/ProjectBunny-ModManager/-/releases/latest/download/ProjectBunny-Runtime-win-x64.zip`
   - 保留 `FallbackRuntimeDownloadUrl = "https://api.github.com/repos/lsCoding666/ProjectBunny-ModManager/releases/latest"`。
   - 现有 `ProjectBunnyRuntimeService.DownloadRuntimeToTempAsync` 仅在 `uri.Host == "api.github.com"` 时解析 JSON，其余 URL 直接按 `.dll` / `.zip` 下载并校验 PE 头；只需在外层增加：当 `sourceUrl` 等于 `DefaultRuntimeDownloadUrl` 且下载失败（非取消）时，自动用 `FallbackRuntimeDownloadUrl` 重试。
3. **角色指纹库同步（`AppSettings.cs`）**：
   - `DefaultProfileIndexUrl` 切换为 CNB Raw 直链：
     `https://<CNB_HOST>/lsCoding666/ProjectBunny-ModManager/-/git/raw/main/profiles/index.json`
   - 保留 `FallbackProfileIndexUrl = "https://raw.githubusercontent.com/lsCoding666/ProjectBunny-ModManager/main/profiles/index.json"`。
   - 已核查 `profiles/index.json` 内部仅使用相对文件名（如 `"file": "alexandrina-sebastiane.json"`），切换索引 URL 后所有子 JSON 会自动走 CNB 拉取。
   - **可选增强**：若需同步逻辑也具备自动回退，可查看 `ProfilesViewModel.cs`（第 277 行）与 `MainWindowViewModel.cs`（第 661 行）调用的 `SyncFromRemoteIndexAsync`。

---

## 3. 具体文件改动清单

### 3.1 `src/ProjectBunny.Core/Models/AppSettings.cs`（约第 7–9 行）
- 新增常量：`FallbackRuntimeDownloadUrl`、`FallbackProfileIndexUrl`
- 更新常量：`DefaultRuntimeDownloadUrl`、`DefaultProfileIndexUrl` 指向 CNB 直链（见上节）

### 3.2 `src/ProjectBunny.Core/Services/AppUpdateService.cs`
- 类顶部（约第 34 行）新增：
  - `DefaultCnbLatestManifestUrl`
  - `DefaultCnbReleasesPageUrl`
- 将 `CheckForUpdatesAsync`（第 108–251 行）拆出私有方法 `CheckSingleEndpointAsync(endpoint, fallbackPageUrl, ...)`：
  - 显式传入 `releaseApiUrl` 时：仅请求 `releaseApiUrl`。
  - 未传入 `releaseApiUrl` 时：先请求 `DefaultCnbLatestManifestUrl`；若 `!cnbResult.Success`，回退请求 `DefaultReleaseApiUrl`。
- 保留现有的 `DownloadAndStageUpdateAsync`、`ParseSha256Sums`、`TryCheckViaWebReleaseRedirectAsync` 不变。

### 3.3 `src/ProjectBunny.Core/Services/ProjectBunnyRuntimeService.cs`（约第 226–240 行）
- 保持 `DownloadRuntimeToTempAsync` 公开签名不变。
- 将主体逻辑提取为私有方法 `DownloadRuntimeSingleAsync(Uri uri, string? httpProxy, CancellationToken ct, string? proxyMode)`。
- 外层在 `sourceUrl` 等于 `Models.AppSettings.DefaultRuntimeDownloadUrl` 且发生非 `OperationCanceledException` 异常时，自动回退调用 `FallbackRuntimeDownloadUrl`。

### 3.4 单元测试：`tests/ProjectBunny.Core.Tests/AppUpdateServiceTests.cs`
现有 5 组测试（`IsNewerVersion`、`CheckForUpdatesAsync_DetectsNewReleaseAndDownloadAsset`、`ReportsUpToDateWhenSameVersion`、`HandlesHttpErrorGracefully`、`ParseSha256Sums`、`FallsBackToWebRedirectWhenGitHubApiRateLimited`）。注意：
- **重要检查**：现有测试中调用 `service.CheckForUpdatesAsync(currentVersionOverride: "1.5.0")` 时未传 `releaseApiUrl`！改为 CNB 优先后：
  - `CheckForUpdatesAsync_HandlesHttpErrorGracefully` 会先请求 CNB 返回 403，再回退 GitHub 返回 403（依然返回 403 错误）；
  - `CheckForUpdatesAsync_FallsBackToWebRedirectWhenGitHubApiRateLimited` 会在 CNB 返回 `github.com` 跳转或 403 后走 GitHub 回退；
  - 建议新增 2 个专门测试：
    1. `CheckForUpdatesAsync_PrefersCnbManifestWhenAvailable`（CNB 返回 200 时不再请求 GitHub）
    2. `CheckForUpdatesAsync_FallsBackToGitHubWhenCnbManifestUnavailable`（CNB 返回 404 时成功回退 GitHub）

### 3.5 可选 UI 文案更新
- `src/ProjectBunny.App/Views/SettingsView.xaml`（第 80、83 行 `PlaceholderText`）
- `src/ProjectBunny.App/Localization/Strings.zh-CN.xaml` / `Strings.en-US.xaml`（第 85、142、144 行提示文案）
- `src/ProjectBunny.App/ViewModels/SettingsViewModel.cs`（第 1162–1194 行检查更新状态提示，当前写死了 “GitHub”）
- 若仅做最小改动，可先不动 UI，或在设置页增加「更新源：CNB 优先 / 仅 GitHub」选项。

---

## 4. 自动同步配置（`.cnb.yml`）设计要点

在仓库根目录新建 `.cnb.yml`（并推送至 CNB 或直接在 CNB 网页创建），目标是从 GitHub 公开仓库同步最新 Release 附件、生成 `latest.json` 并发布到 CNB Release：

1. **触发方式**：
   - `web_trigger_sync_github_release`：CNB 页面手动一键触发（方便首次立即同步 `v2.2.1`）。
   - 后续按需增加 `crontab`（如每 6 小时）或由 GitHub Actions 发版时调用 CNB 触发接口。
2. **流水线步骤**：
   - 使用 `alpine:latest` 镜像，安装 `curl jq bash git`。
   - 匿名拉取 `https://api.github.com/repos/lsCoding666/ProjectBunny-ModManager/releases/latest` 至 `/tmp/gh-release.json`（公开仓库无需 GitHub Token）。
   - 下载所有 `.assets[]` 到 `/tmp/assets/`。
   - **若需要支持固定运行时下载链接**：若 Release 中存在 `d3d12.dll` 或含 `runtime` / `d3d12` 的 `.zip`，可顺手复制/重命名一份固定名 `ProjectBunny-Runtime-win-x64.zip` 放入 `/tmp/assets/`（或直接按现有附件名调整 `DefaultRuntimeDownloadUrl`）。
   - 用 `jq` 生成 `/tmp/assets/latest.json`，将 `html_url` 与每个资产的 `browser_download_url` 替换为 `https://<CNB_HOST>/${CNB_REPO_SLUG}/-/releases/...` 形式。
   - 调用 CNB 官方插件 `git:release` 创建/更新对应 `tag` 的 Release，再调用 `cnbcool/attachments:latest` 上传 `/tmp/assets/*`。
   - **执行时注意**：核实 CNB 官方文档中 `git:release` 与 `cnbcool/attachments` 的环境变量跨步骤传递语法（例如 `exports` / `##[set-output]`），跑一次手动触发确认日志绿灯及 `latest.json` 匿名访问返回 200。

---

## 5. 验收清单

1. `dotnet test D:\ProjectBunny-Test\ModManager\tests\ProjectBunny.Core.Tests\ProjectBunny.Core.Tests.csproj` 全部通过（含新增的 CNB 优先 / GitHub 回退用例）。
2. `dotnet build D:\ProjectBunny-Test\ModManager\ProjectBunnyModManager.sln -c Release` 无编译错误。
3. 在 PowerShell 验证以下 3 个匿名 HEAD/GET 均为 HTTP 200（需在 `.cnb.yml` 首次同步跑通后验证后两项）：
   - `https://<CNB_HOST>/lsCoding666/ProjectBunny-ModManager/-/git/raw/main/profiles/index.json`（已确认 200）
   - `https://<CNB_HOST>/lsCoding666/ProjectBunny-ModManager/-/releases/latest/download/latest.json`
   - `https://<CNB_HOST>/lsCoding666/ProjectBunny-ModManager/-/releases/latest/download/ProjectBunny-Runtime-win-x64.zip`（或实际固定文件名）
4. 确认 `git status` 中原有的 10 个 V4 已修改文件与 6 个新增 shader 文件未被误改。
5. **计费提醒**：用户不需要在腾讯云控制台创建「付费组织预算」（免费额度含 100 GiB 仓库存储 + 100 GiB 对象存储 + 160 核时/月构建，足够本项目使用）。定期清理过期历史大包防止撑爆 100 GiB 即可。
