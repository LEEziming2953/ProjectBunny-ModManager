# 01 · 百万槽位描述符堆硬上限与 `descriptor_mirror` 根因复盘

> **核心结论**：在 NVIDIA 显卡（包括 RTX 5080 Blackwell / Tier 3）上运行《绝区零》DX12 时，主渲染 shader-visible CBV/SRV/UAV 堆为 `1,000,000` 槽，**无法通过 `reserve_direct_draw_slots = 1` 扩出尾槽**，DirectDraw 原位直绑实际命中率为 **0%**，因此 **`descriptor_mirror = 1` 是 NVIDIA 平台下动态 `ps-tN` 贴图替换与 RabbitFX 正常显示的必要前提**。

---

## 一、两次跨期实证（2026-12-08 首证 + 2026-12-19 再证）

### 1. 首次实证（2026-12-08）
原始归档：`D:\ProjectBunny-Test\dx12-port\DX12-Mod框架重设计\阶段D\T3堆诊断-20261208-202913\堆诊断结论.md` & `阶段D\T3轻量直绑实机-20261208-200017\轻量直绑验收.md`

- 游戏申请原生 shader-visible CBV/SRV/UAV 堆容量为 **`1,000,000`**。
- 代理尝试扩展 64 槽（`1,000,064`），驱动返回 **`0x80070057 (E_INVALIDARG)`**。
- 代理静默回退按 `1,000,000` 原容量建堆，预留槽数为 `0`；后续直绑路径查无预留标记（`0x887A0002`）直接记录 `heap_not_reserved` 退出。
- **独立 D3D12 最小复现程序在本机 RTX 5080 实测**：创建 `1,000,000` 槽成功，创建 `1,000,064` 槽返回 `0x80070057`。
- 同进程另一个 `262,144` 槽堆成功扩至 `262,208`（+64 槽），但主渲染绘制并不绑定该堆。

### 2. 二次实证（2026-12-19，Wave 4 + `DIRECT_DRAW_DIAG`）
我们在 `DX12DirectDrawSrv.cpp` / `DX12IaReplacement.h` / `DX12Mcp.cpp` 中加入零开销 `DIRECT_DRAW_DIAG` 管道诊断命令，在占卜屋（PID `17012`，31 套 v3 Mod）采集 1.5 秒稳态数据：
```json
{
  "direct_batches": 0,
  "direct_derived_batches": 0,
  "direct_scoped_attempts": 6888,
  "direct_scoped_success": 0,
  "legacy_ordered_calls": 11656,
  "indep_cache": {
    "hits": 5480,
    "stores": 0,
    "valid_fails": 0,
    "rebind_fails": 0,
    "blocked": 246,
    "last_block_line": 6989
  },
  "rejections": []
}
```
同时对照游戏启动日志 `d3d12_log.txt` 第 136–141 行：
- 第 136 行：`DX12DirectDrawHeap, heap=0000026A50894620, logical=262144, physical=262208`（扩堆成功）
- 第 141 行：`heap_create, heap=0000026A50895F10, type=0, numDescriptors=1000000, flags=0x1`（**无 `DX12DirectDrawHeap` 记录**——扩堆 `1,000,064` 失败回退！）

---

## 二、为什么关掉 `descriptor_mirror = 0` 会出现“全身 50x 白黄强发光”

1. **DX12 硬件铁律**：
   - 单次 Draw 只能绑定一个 shader-visible CBV/SRV/UAV 描述符堆；
   - 游戏角色着色器同时读取 Mod 替换的 `ps-t3..t7` 与游戏原生的 `b0/b1/t0/t1/t2/光照/阴影` 等未改动槽位；
   - D3D12 规范禁止 CPU 从 `SHADER_VISIBLE` 堆调用 `CopyDescriptors` 读出原描述符。
2. **因果链**：
   - 因 1M 主堆扩堆失败，`cbvSrvUavHeapHasReservedSlots == false` -> **`DX12DirectDrawSrv` 从未执行（`direct_batches = 0`）**；
   - 全部 135 次/帧动态 `ps-tN` 替换（含叶瞬光衣服贴图及 `RFXCaptureGlow` 的 `ps-t3 = Resource\PB\RFXGlowTex`）100% 走 `ModDrawSrvLegacy`；
   - `ModDrawSrvLegacy` 依赖 `DX12DescriptorHeapShadowUtils::CopyReadableDescriptors`（检查 `DX12StageGates::CompleteMirror()`）；
   - 关闭 `descriptor_mirror = 0`（或单独关闭 `mod_draw_srv_legacy = 0`）后，所有 `ps-tN` 替换静默失效 -> `pb_rfx_glow_capture.hlsl` 采到游戏原版高亮 `t3` 漫反射，再由 `RFXGlowComposite` 乘以 `brightness = 50`（Body）/ `7`（Legs），导致角色身体变成白黄强发光（2026-12-19 实机 A/B 测试已 100% 复现并可按 F10 即时恢复）。

---

## 三、为什么不能“从 1,000,000 槽里偷尾槽”
- Unity DX12 后端按自身常量管理 1,000,000 槽动态环/自由表（2026-12-08 实测单次绘制就已使用到堆索引 `640,687`），并不保证读取 `heap->GetDesc().NumDescriptors` 来约束分配上界。
- 若强行截断或占用 `[999000..999999]`，在长时间游玩或战斗环绕写入尾部时必然与游戏原生描述符互相踩踏，造成不可控花屏或 GPU Hang。

---

## 四、正确架构方向（已在 Wave 5 落地）
既然 NVIDIA 上无法安全绕开 1M 堆限制，就不必再与驱动硬上限对抗，而是把火力集中在两条 **100% 安全、收益极高** 的路线上：
1. **把 `ModDrawSrvLegacy` 做到极致轻量**（Wave 5 Track 1）：去掉 `!trackBindings` 下的 `DX12BindingTracker` 独占锁风暴、去掉 60KB 快照拷贝、去掉根签名 vector 深拷贝、去掉无效 `DirectDraw` 预检、扩容 `recentPlans` 至 16×16。
2. **把 `descriptor_mirror` 写入路径瘦身到极致**（Wave 5 Track 4）：`DX12CpuDescriptorPages` 元数据 16MB -> 1MB + 跳过重复 `TagShadow` 脏写 + 新增 `nativeTex2DSrvBits` 64 位位图彻底消除 `CopyStagingNativeTexture2DSrvRangeRaw` 每槽 `shared_ptr` 原子拷贝和空槽独占锁 + 8 槽 `bigMru` 与同堆内联复用。
3. **注**：AMD 显卡若驱动支持 `> 1,000,000` shader-visible 堆，现有 `reserve_direct_draw_slots = 1` + Wave 3/4 的 `DerivedCallerPsoSnapshot` / 3 态槽检查仍会自动生效，无需删改。
