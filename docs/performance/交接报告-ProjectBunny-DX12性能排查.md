# Project Bunny DX12 性能排查交接

记录日期为 2026 年 12 月 7 日。测试环境为《绝区零》3.4.0、Windows x64、RTX 5080。游戏以 `-use-d3d12` 启动，在大世界固定地点和镜头下使用 4K、开启光追、关闭帧生成。

## 交接目标

定位加载 Project Bunny DX12 后的额外帧时间，优先追踪设备和命令列表包装、全局描述符与资源状态跟踪，再区分启用角色 Mod 后新增的绘制和蒙皮开销。接手产出应指出具体调用路径、触发条件、为什么会影响大量绘制，以及哪些路径可以缩短或按需启用。

**可直接开始源码排查。** 原版、同 DLL 空 Mod、单 Mod、双 Mod和诊断开关的对照已完成。接手时直接使用现有日志、CSV 和代码，无需重启游戏、重跑基准或重新验证 38 FPS 的现象。

## 已完成的对照

### 原版与 Project Bunny，用同一个 PresentMon 采样

使用本机 PresentMon 2.3.1，按游戏 PID 采集主交换链，每档约 12 秒。Project Bunny 档在重启前采样，两套 Mod 启用，后台计时已关闭。原版档把本地 `d3d12.dll` 移出加载路径，再从游戏 EXE 冷启动。用户回到原地点和镜头后采样。

| 配置 | 平均 FPS | 中位帧时间 | P95 帧时间 | GPU 活跃时间中位数 |
| --- | ---: | ---: | ---: | ---: |
| 原版 DX12 | 99.81 | 9.93 ms | 11.32 ms | 9.84 ms |
| Project Bunny + 挽昼 + 蕾米埃尔，后台计时关闭 | 42.70 | 23.05 ms | 26.43 ms | 11.25 ms |

原版采样的 GPU 占用中位数为 99%，功耗中位数为 313 W。两档均为 `Hardware Composed: Independent Flip`，采样的主交换链均无丢弃帧。PresentMon 报告的 GPU 活跃时间只相差约 1.4 ms，而中位 Present 间隔相差约 13.1 ms。应先查 GPU 两帧之间的命令供给、CPU 提交和等待；现有数据尚不足以把这 13.1 ms 指给某个具体函数。 [PresentMon 汇总](dx12-port/验证/4k光追-20261207-002320/native/comparison.json)

### 同 DLL 热切换对照

以下数据通过 Project Bunny 的 Present 计数或诊断版帧日志取得。关掉后台计时后，改用 MCP 的 Present 计数差计算平均 FPS。它们与上表属于不同采样窗口，适合比较趋势，避免把 `57.98` 和 `99.81` 直接换算成某个包装函数的单帧耗时。

| 配置 | 平均 FPS | 说明 |
| --- | ---: | --- |
| 双 Mod，后台计时开启 | 38.42；复测 37.45 | 最早复现窗口，GPU 占用中位数约 42% |
| 双 Mod，后台计时关闭 | 46.25；复测 46.21 | 同一轮只切诊断采样，确认后台计时有可见开销 |
| 仅蕾米埃尔，后台计时关闭 | 46.02 | 挽昼停用 |
| 仅挽昼，后台计时关闭 | 48.21 | 蕾米埃尔停用 |
| 空 Mod，同一 DLL，后台计时关闭 | 57.98 | 两套角色 Mod 均不加载，Project Bunny 的包装仍在 |
| 双 Mod，临时关绘制期 SRV 替换 | 49.76 | 同轮基线 48.95，恢复基线 49.18 |
| 双 Mod，临时关裙摆自定义计算 | 47.48 | 同轮基线 48.95，恢复基线 49.18 |

旧 `TextureOverrideTimingProbe` 的有无也已测过。双 Mod 分别为 38.42 和 38.44 FPS，未见可区分的影响。单独关闭材质槽替换或裙摆计算也未带来明显回升。单 Mod 与双 Mod 的差距远小于空 Mod 与单 Mod 的差距，值得优先检查启用任一 Mod 即触发的公共路径。最终已把 `timing_background` 写成 `0`，双 Mod 即时复测为 49.06 FPS。 [首轮数据](dx12-port/验证/4k光追-20261207-002320/measurements.jsonl) · [单 Mod 与计时开关](dx12-port/验证/4k光追-20261207-002320/phase2-counter/measurements.jsonl) · [路径开关对照](dx12-port/验证/4k光追-20261207-002320/phase3-gates/measurements.jsonl)

## 接手所需资源

| 资源 | 用途 |
| --- | --- |
| [PresentMon 原版 CSV](dx12-port/验证/4k光追-20261207-002320/native/native-same-tool.csv) 和 [双 Mod CSV](dx12-port/验证/4k光追-20261207-002320/native/projectbunny-same-tool.csv) | 逐帧查看 `msBetweenPresents`、`msInPresentAPI`、`msGPUActive`、显示模式和丢帧 |
| [原版 GPU 样本](dx12-port/验证/4k光追-20261207-002320/native/native-gpu.csv) 和 [汇总脚本](dx12-port/验证/4k光追-20261207-002320/native/summarize.py) | 对照占用、功耗、显存与温度，从既有 CSV 重算指标 |
| [已保留的诊断日志](<D:/Program Files/miHoYo Launcher/games/ZenlessZoneZero Game/d3d12_log.txt>) | 旧进程 22032 的日志。约 623 MB，按 JSONL 里各档的 `first`、`last` 帧号定位 `DX12FrameTimeline`、`DX12CpuStageTiming`、`DX12HotPathTiming` 和等待记录 |
| [试验前主配置](dx12-port/验证/4k光追-20261207-002320/d3dx.original.ini) 和 [计时关闭记录](dx12-port/验证/4k光追-20261207-002320/applied.json) | 核对 Include、诊断选项与主配置 SHA-256。已关闭后台采样，DLL 仍是带 TIMING 编译选项的 Release |
| [Project Bunny 源码目录](D:/ProjectBunny-preskin-pr) 和 [构建缓存](D:/ProjectBunny-preskin-pr/build/pr-audit/CMakeCache.txt:321) | 源码基线为 `2a99245`，工作树包含尚未提交的冷启动、PreSkin 与重载相关改动。构建为 Release，`DX12_RELEASE_TIMING=ON` |
| [蕾米埃尔配置](D:/ProjectBunny-Test/发布包/Remielle-Race-Queen-DX12/port.ini) 和 [挽昼配置](<D:/Program Files/miHoYo Launcher/games/ZenlessZoneZero Game/DX12ModManager/mods/mod-e3e0e1dddd75281e0695/port.ini>) | 确定两套 Mod 共有的 PreSkin 和绘制替换需求，追查启用任一套后激活的全局开关 |

测试 DLL 的 SHA-256 为 `F2EDA1303D1DB70796A97804B4B14DC66A2E06FFC4DACC7F82870CA475A4488D`。原版测试结束时，游戏仍在原版 DX12 进程 29016 中运行。游戏目录中的代理 DLL 改名为 [d3d12.projectbunny-perf-backup-20261207.dll](<D:/Program Files/miHoYo Launcher/games/ZenlessZoneZero Game/d3d12.projectbunny-perf-backup-20261207.dll>)。主配置仍保留两套 Mod 的 Include，后台计时保持关闭。接手做源码分析可沿用当前状态。

## 直接从这些代码开始

1. **先审空 Mod 状态的公共路径。** 从 [D3D12Proxy](D:/ProjectBunny-preskin-pr/src/DirectX12/Proxy/D3D12Proxy.cpp:163) 和 [运行时初始化](D:/ProjectBunny-preskin-pr/src/DirectX12/Resources/DX12RuntimeControl.h:126) 区分原版与 Project Bunny 在设备、队列和命令列表上的包装。沿 [命令列表包装](D:/ProjectBunny-preskin-pr/src/DirectX12/Presentation/DX12CommandListWrapper.h:653) 查看 Draw、Dispatch、ResourceBarrier 和根描述符表调用。核对无 Mod 时仍发生的锁、影子表更新、状态跟踪与每次调用的诊断分支。
2. **再查由一套 Mod 激活的全局工作。** 从 [热路径状态判定](D:/ProjectBunny-preskin-pr/src/DirectX12/Core/HotPath/DX12HotPathState.h:201) 追踪 `NeedsHeavyTracking`、`NeedsModDrawWork` 和录制需求。对照 [阶段开关及依赖](D:/ProjectBunny-preskin-pr/src/DirectX12/Core/DX12StageGates.h:13) 与 [Dispatch/PreSkin 路径](D:/ProjectBunny-preskin-pr/src/DirectX12/Hooks/DX12DispatchHookFlow.h:1333)，找出哪些工作在尚未匹配到目标角色时也发生、哪些能等到确实命中才执行。保留此前按需跟踪纹理哈希的修复行为。
3. **用已有帧段收敛。** 对照诊断日志中的提交、资源屏障、描述符和等待记录，区分每帧主路径、调用发生次数及多线程累加时间。空 Mod 对照是在同一进程里热切换取得，可能保留已建的跟踪状态。后台采样关闭也仍是 TIMING 构建。这两点应作为源码分析时的条件。结论写到实际触发的函数与条件，继续沿用现有样本即可。
