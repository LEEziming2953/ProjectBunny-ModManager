# 06 · Wave 10 ETW 深度复盘与 Wave 11 Lock 消融方案（2026-12-20）

> **产物版本**：Wave 10（`a0ef70c4be164c0a1e838158890f75dd84b57d92d20d279b2d037b27164651dd`，9,812,480 字节）
> **验证结论**：0 编译警告/错误、**65 / 65** 可执行 DX12 WARP GPU 审计全绿、三端哈希严格对齐。
> **核心战果**（玲兔女郎高负载场景，`152.2` Legacy 绘制/帧）：
> - 稳态 `All_ON` 帧率从 Wave 9 的 **`~75.0 FPS`** 提升至 **`76.62 – 78.71 FPS`（`12.71 – 13.05 ms`，`+2 ~ +3 FPS`）**；
> - `5_mod_execute = 0` 纯底座上限从 **`92.56 FPS`（`10.80 ms`）升至 `93.52 FPS`（`10.69 ms`，`+0.96 FPS`）**；
> - `5 -> 4` 录制底座开销再降 **`-12%`**（`1.05 ms` Wave 8 → `0.83 ms` Wave 9 → **`0.73 ms` Wave 10**，累计 `-30%`）；
> - `4 -> 3`（`mod_draw_apply` + `mod_keys` + `mod_constants` 匹配/按键/常量）压至 **`~0.00 ms`**；
> - `indep_cache` 稳态命中率 **`97.4%`**（`74.17 命中/帧`，`blocked = 2.00/帧` 仅剩 2 次 `ClearUav`）；
> - **ETW + `dumpbin` 反汇编精准定位了为什么 `d3d12.dll` 仍占 `28.41%`**：绝区零 Unity 高频写入的是 **着色器可见堆（`gpuStart != 0`）**，而 Wave 10 Track 1 仅对 `gpuStart == 0` 启用了跳版本号与 64B 紧凑表，导致 `gpuStart != 0` 堆上仍有 **5 条硬件 `lock` 指令合计吞掉 `1,080` 样本（占渲染线程 `4.3%`！）**。

---

## 一、Wave 10 三轨落地清单

1. **Track 1（描述符底座 + CPU 堆 64B AoS 紧凑表）**：
   - `DX12DescriptorHeapShadowUtils.h`：将 RCU 读者槽改为轻量 `sTlsFastReaderSlot` 内联 TLS 指针 + `DescriptorCopyCallScope` 延迟激活，彻底清零 `CurrentThreadReaderSlot`（`80 -> 0`），`DescriptorCopyCallScope` 下降 `-23%`（`87 -> 67`）。
   - `DX12DescriptorRecords.h` / `DX12DescriptorSlotArray.h` / `DX12ResourceTrackerHooks.cpp` / `DX12DescriptorQuery.cpp`：新增 `NeedsHeapVersion` / `NeedsSlotIdentity` 门控与 64B AoS `NativePaletteBufferRecord`（`alignas(64)`，仅启用在 `gpuStart == 0` 的 CPU-only 堆）及空槽快跳过。
   - `DX12CpuDescriptorPages.h`：`InvalidateWriteVersionRange` 新增 `count == 1` 单页快路径，`DeferConstantBufferViewWithDesc` 融合 `FastBlock` 查找。
2. **Track 2（全局 `DX12DiagProf::LazyScope` + COM 热点缓存）**：
   - `DX12Diag.h`：引入 `__forceinline DX12DiagProf::LazyScope`，全局重构全部 ~260 处 `DX12_PROF_*_SCOPE` 宏，彻底清零 `DX12DiagProf::Scope::Scope`（`42 -> 0`）。
   - `DX12DeviceWrapper.h`：新增每设备 `mDescriptorIncrementCache[4]` 缓存描述符步长，`CopyDescriptors`/`CopyDescriptorsSimple` 改用 `LazyScope`。
   - `DX12ResourceWrappers.h`：`ResourceWrapper::GetGPUVirtualAddress` 缓存不可变 `mRecord.gpuVirtualAddress` 快返。
3. **Track 3（`GpuVa` 零锁 TLS 命中 + PreSkin 重定向内联过滤）**：
   - `DX12BufferResolveCache.h` / `DX12ResourceTrackingCore.cpp` / `DX12ResourceContentHashing.cpp`：拆分 `gBufferResolveDestroyEpochAtomic`（临时缓冲创建不再冲刷正缓存）；将 `gLocalBufferResolveCache` 前置到 `DX12TryResolveFromGpuVaWrapper` 之前（`89 -> 39`，`-56%`）；`GpuVaWrapperShard` 新增原子 `entryCount` 空分片快返；加固 `RecordResource` 对 `identityGeneration == 0` 的检查。
   - `DX12ModState.h` / `DX12PreSkinRuntime.cpp` / `DX12WrapperRuntimeUtils.h`：`DX12ModResolvePreSkinOutputResizeCacheByGpuVaWithSummary` 改用销毁代际 + 共享锁优先扫描（`68 -> 38`，`-44%`）；`PreSkinRedirectPossible` 新增 seqlock 保护的 `[MinVa, MaxVa)` + 64-bit 页布隆过滤，彻底清零 `DX12ModMayNeedPreSkinIaRedirectForViews`（`65 -> 0`）。
   - `DX12ResourceAliasStore.h`：relaxed `mHasAny` 快返 + 栈缓冲透明查找。

---

## 二、Wave 10 实机 6 阶段门控瀑布流（`PID=40152`，`d3dx.ini` 按字节校验还原）

| 阶段 | FPS | 帧时间 (ms) | 阶差分解 |
| :--- | :---: | :---: | :--- |
| `0_All_ON_baseline` | `76.62` | `13.05` | 全量基线（同场景此前采样 `76.94–77.25`） |
| `1_mod_draw_apply=0` | `78.29` | `12.77` | `mod_draw_apply` ≈ `0.00–0.28 ms` |
| `2_mod_draw_cmd=0` | `84.58` | `11.82` | `mod_draw_commands` ≈ **`0.97 ms`**（152 次 Legacy 重放含 GPU） |
| `3_no_drawcmd_disp` | `87.79` | `11.39` | `mod_dispatch` + `mod_present` ≈ **`0.43 ms`** |
| `4_no_match_disp` | `87.60` | `11.42` | 匹配/按键/常量 ≈ **`0.00 ms`** |
| `5_mod_execute=0` | **`93.52`** | **`10.69`** | `5 -> 4` 录制底座 = **`0.73 ms`**（Wave 8: `1.05` → Wave 9: `0.83`） |
| `6_Restored_All_ON` | **`78.21`** | **`12.79`** | 完整还原验证通过（`mod_execute=True`, `descriptor_mirror=True`） |

---

## 三、Wave 10 实机 5 秒 ETW（`wave10_cpu.etl`，`TID=24968`）与 `dumpbin` 铁证

热线程 `TID=24968`（总样本 `25,207`）：`UnityPlayer.dll` `35.15%`、`d3d12.dll(PB)` `28.41%`（`7,161`）、`nvwgf2umx.dll` `17.15%`、`ntdll.dll` `5.85%`（`1,475`）。

### Wave 11 精确狙击清单（`dumpbin` 实锤的 `1,080+` 样本硬件 `lock` 墙）
1. **#1 `DX12DescriptorHeapStateUtils::PublishValue`（`395` 样本，+0x6b 单条指令 `lock inc qword ptr [rax]`）**：
   - 因 `cmp qword ptr [rcx+20h], 0`（`gpuStart != 0`）直接放行，绝区零着色器可见堆上每次 `CreateCBV/SRV/UAV` 都在打一次跨核总线的 `lock inc` 堆版本号！
2. **#2 `ClearNativeTexture2DSrvSlotRaw`（`271` 样本，`0x19c74C` `lock and`）+ `IncrementLiveSlots`（`152` 样本，`lock or`）+ `DecrementLiveSlots`（`144` 样本，`lock and`）+ `HeapVersionCommitSet::CommitAll`（`118` 样本）**：
   - 合计 **`685` 样本**全是逐槽位图/版本的硬件 `lock` 指令；连同 #1 合计 **`1,080` 样本 = 整个渲染线程 `4.3%`（约 `0.55 ms/帧`）**！
3. **#3 着色器可见堆（`gpuStart != 0`）仍走 288B 重型 `chunkedSlots`**：
   - `RecordCreatedConstantBufferViewIfChanged<0>` 桶 `727` 样本 + `std::popcount` 桶 `328` 样本 + `RecordCreatedRootSignature` 桶 `519` 样本。需将 `NativePaletteViews=1` 非抓帧模式下的 Buffer SRV/UAV 64B AoS 紧凑表与 `DX12BindingTracker` 打通，统一覆盖 `gpuStart != 0` 堆。
4. **#4 `ntdll.dll`（`5.85%` = `1,475` 样本）**：
   - `RtlSizeHeap`（`519`）+ `RtlFreeHeap`（`233`）+ `SRWLOCK`（`462`），需结合栈回溯继续清零残留堆分配与共享锁。
