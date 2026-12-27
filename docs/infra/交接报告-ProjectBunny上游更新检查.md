# Project Bunny 上游更新检查

检查日期为 2026 年 12 月 7 日（北京时间）。上游为 `StarBobis/ProjectBunny`，检查范围从上次记录的基线 `203216f` 到本次获取的 `fe1669fc3954f4e5c964969b83e90150ea28b22b`。该范围内主线前进了 4 步，共引入 9 个提交，变更涉及 14 个文件。[本次完整差异](https://github.com/StarBobis/ProjectBunny/compare/203216f...fe1669f)

## 如何检查更新

在 PowerShell 中运行以下命令。这里 `origin` 已指向原作者仓库。若使用自己的 Fork 且 `origin` 指向 Fork，应把命令中的 `origin` 换成已经配置好的上游远程名，通常是 `upstream`。

```powershell
Set-Location 'D:\ProjectBunny-Source'
git status --short --branch
git remote -v
git fetch --no-tags origin
if ($LASTEXITCODE -ne 0) { throw '获取上游失败，当前远程跟踪分支可能过期' }

# 以后改成上次文档里记录的上游完整提交号。
$previousUpstream = '203216f'
$currentUpstream = git rev-parse origin/main
git merge-base --is-ancestor $previousUpstream $currentUpstream
if ($LASTEXITCODE -ne 0) { throw '旧基线不在新上游历史中，先核对分支和共同祖先' }
$updateRange = "$previousUpstream..${currentUpstream}"

git log --first-parent --reverse --oneline $updateRange
git log --reverse --no-merges --oneline $updateRange
git diff --stat $previousUpstream $currentUpstream
```

若直连失败且本机代理已启动，可用 `git -c http.proxy=http://127.0.0.1:17890 fetch --no-tags origin` 重试。此参数只应用于这条命令。

1. 用主线日志查合并顺序，用展开后的普通提交查维护者是否在 PR 中追加了变更。
2. 用 `git show <提交>` 看普通提交，用 `git diff "<合并提交>^1" "<合并提交>"` 看某次 PR 实际给主线带来的差异，包含合并时保留的代码。
3. 在 GitHub PR 页面确认目标分支为 `main` 且显示已合并。对于保留原提交的合并，可用 `git merge-base --is-ancestor <PR提交> origin/main` 校验，退出码 0 表示已包含。若用了压缩或变基合并，应以 PR 记录的上游提交和最终差异为准。
4. 保存新旧完整提交号、源码变更摘要和验证状态。需要构建时，在新工作树检出记录的提交，避免碰到本地未提交的性能和诊断改动。

本次 `git fetch` 只更新了远程跟踪引用。已有工作树的 `HEAD` 仍为 `203216f`，并保留原有未提交改动。可按以下方式创建独立的复测工作树，目标目录应未被使用。

```powershell
git -C 'D:\ProjectBunny-Source' worktree add --detach 'D:\ProjectBunny-upstream-20261207' fe1669fc3954f4e5c964969b83e90150ea28b22b
```

## 本次上游更新

### 我们提交的三个 PR 已进入主线

| PR | 原提交 | 主线合并提交 | 实际内容 |
| --- | --- | --- | --- |
| [#16 PreSkin 描述符表复用](https://github.com/StarBobis/ProjectBunny/pull/16) | `68a6da0` | `f5b5029` | 复用前核对源表与槽位身份，避免表布局相同但实际输出 UAV 已轮换时仍写入旧输出。与挽昼头发、披风抖动和残影的修复直接相关。 |
| [#17 绑定期 IB/VB 替换](https://github.com/StarBobis/ProjectBunny/pull/17) | `8095f95` | `b0f2e31` | 修正纯 `ib=` 和 `vbN=` 声明进入静态替换表的行为，恢复绑定时的索引和顶点资源替换。 |
| [#18 循环热键回归](https://github.com/StarBobis/ProjectBunny/pull/18) | `bf57647` | `fe1669f` | 新增 WARP 回归，检查 `type = cycle` 后变量和索引绘制分支是否同步，以及按住键是否只进一档。主线保留静态 IA 和热键两个测试入口。 |

### 上游维护者新增的三个提交

| 提交 | 更新内容 | 对当前工作的意义 |
| --- | --- | --- |
| [`98157ec` DX11 抓帧初始化死锁](https://github.com/StarBobis/ProjectBunny/commit/98157ec) | 拆开设备初始化和粉色狩猎着色器的加锁范围。创建着色器资源的锁释放后才获取全局锁，消除与抓帧创建暂存资源的锁序冲突。加入对应回归。 | 影响 DX11 抓帧与初始化，可用作 DX11 对照采集时的基线更新。 |
| [`5df8c2f` PreSkin 物理描述符失效](https://github.com/StarBobis/ProjectBunny/commit/5df8c2f) | 在 #16 中增加物理描述符写入版本和实际替换计划校验。逻辑槽位身份相同、底层由不透明复制改写时，也会使旧表副本失效。回归增加这一场景。 | 值得复测挽昼头发与披风动画，也覆盖蕾米埃尔所依赖的原生 PreSkin 路径。 |
| [`22bd14a` 静态 IA 规则及重载生命周期](https://github.com/StarBobis/ProjectBunny/commit/22bd14a) | 在 #17 中把有绘制条件、副作用或冲突的规则留给绘制期。已录制的命令列表持有静态替换资源，重载后仍可重放。新录制的绘制会撤销旧配置留下的重定向，恢复原生 IA 绑定。回归覆盖重载时的资源保留和释放。 | 与 F10 排查关系最直接。该改动针对静态 IA，本轮蕾米埃尔的自定义裙摆输出、历史顶点和启动设备丢失需要另做验证。 |

## 本地复测范围

本报告仅核对了 Git 历史、PR 与源码差异。当前上游提交还未在本机重新构建或装进游戏。挽昼此前的稳定结果仍以原验收 DLL 和安装包为准。

1. 在独立工作树构建当前主线，分别运行 `dx12_runtime_audit.exe` 的 `--preskin-dispatch`、`--static-ia-bindings`、`--hotkey-draw-branch`。DX11 抓帧初始化锁序回归的入口是 `dx11_upstream_regression.exe --audit-item Frame-analysis-lock-order`。
2. 保持配置与资源不变，只更换 DLL 做冷启动对照。先跑挽昼角色界面和大世界，核对动画、鞋跟、披风和衣装切换。
3. 再用新 DLL 测蕾米埃尔的网格材质对照，确认能多次启动并进大世界，再引入裙摆。F10 单独复测，记录是否出现同样的设备丢失。

[前次移植交接与故障记录](<D:/ProjectBunny-Test/交接报告-DX12移植-挽昼与蕾米埃尔.md>)
