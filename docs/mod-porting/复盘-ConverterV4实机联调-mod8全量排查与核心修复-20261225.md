# 复盘：Converter V4 实机联调 —— `mod8` 全量排查与核心修复（2026-12-25）

## 1. 背景与测试对象总览

本次集中对 `D:\ProjectBunny-Test\待测试mod\mod8` 下的 **8 个 DX11 Mod**（首批 7 个 + 后续追加 1 个 `知更鸟.zip`）进行了 V4 预检、转换、实机 DX12/DX11 对照验证与转换器根因修复。

| # | Mod 名称 | 角色 / 皮肤 | 初始状态 | 最终状态与关键处理 |
| :-: | :--- | :--- | :--- | :--- |
| 1 | `维琳娜-金天（以前版本能转，这版本反而转不进去）.7z` | 维琳娜·艾嘉德 / 默认 | ✅ V4 直接通过 | 9 网格零错误转换并已导入启用 |
| 2 | `部件-伊德海莉-粉色触手.7z` | 伊德海莉 / 默认 | ✅ V4 直接通过 | 3 处纯贴图覆盖零错误转换并已导入启用 |
| 3 | `挽昼 德蕾琪娜-HC（菜单出不来.7z` | 德蕾琪娜 / 默认 | ⚠️ 菜单无显示 | 通过新增 **`PrintTextOverlayPass`** 自动离线渲染 DDS 菜单，`Ctrl+Alt+3` 正常弹出 |
| 4 | `挽昼 林德薇恩-HC（实战里的光效，还有裙底不对，菜单也不出来.7z` | 林德薇恩 / 默认 | ⚠️ 专武爆亮 + 裙底品红 + 无菜单 | 修复 **`WengineFX` 映射** + **`BodyC` `skipPbSlots: ["LightMap"]`** + **`PrintTextOverlayPass`**，实机发光、裙底半透明与 `Ctrl+Alt+2` 菜单全通 |
| 5 | `挽昼 艾尔妲-[HC] Eldreda - OG，（菜单出不来，披风有个切换有问题.7z` | 挽昼·艾尔妲 / 默认 | ⚠️ 缺披风 `WengineFX` + 无菜单 | 自动补齐 `EldredaCloakAWengineFX` 映射与 `Ctrl+Alt+1` 2D 菜单；披风 `$cloak == 2` 为原作者 TTLib 半透明档位 |
| 6 | `部件-蕾米埃尔-隐藏武器的翅膀` | 蕾米埃尔 / 默认 | ❌ 未命中战斗指纹 + 缺喷气 PS + 热键失效 | 同步 5 个战斗武器 IB 指纹到仓库 + 修复纯 Skip `$pb_active = 1` + 设为 `Utility` 与皮肤共存 + 通过 FrameAnalysis 隐藏站立喷气 4 个 DX12 PS（飞行喷气需单独补抓） |
| 7 | `部件-伊德海莉-七彩触手` | 伊德海莉 / 默认 | ❌ `$\Time\DeltaTime` 拦截 | 通过新增 **`LowerExternalDeltaTime`** 自动转译为内置 `time` 驱动的 `$pb_v4_dt`，现已零错误通过 V4 自检 |
| 8 | `知更鸟.zip`（伊德海莉彩绘 + 后跟精修 + 碧海星泪妆） | 知更鸟 / 默认 | ❌ `MuleSpring.hlsl` 耦合 `vs-t0` | ✅ **满血鞋跟弹簧物理版已移植并实机验收通过**：`MuleSpring` 对接 `Resource_Body_LivePalette` + `MulePose` 输出 40B `RWStructuredBuffer` 挂载于 `CommandList_PreSkin_Body`，零错误通过 |

---

## 2. 核心技术根因与源码修复沉淀

### 2.1 `Resource\ZZMI\WengineFX` / `GlowGradient` 漏放行（林德薇恩肩膀爆亮、艾尔妲披风缺光效）
- **根因**：`DrawLoweringPass.TryMapSemanticToPbSlotResource` 虽已映射 `WengineFx*` / `GlowGradient` → `Resource\PB\GlowMap`，但入口正则 `ZzmiSlotTargetRegex` 仅包含 `(Diffuse|NormalMap|LightMap|MaterialMap|GlowMap)`，导致所有自定义专武发光贴图被静默丢弃，游戏实战沿用原版 UV 的发光遮罩错贴到新模型肩膀与裙底。
- **修复**：
  - [DrawLoweringPass.cs](file:///d:/ProjectBunny-Test/ModManager/src/ProjectBunny.Core/Services/ConverterV4/Graph/DrawLoweringPass.cs#L130-L132)：扩展 `ZzmiSlotTargetRegex` 放行 `GlowMap\d*|GlowGradient|WengineFx\d*`。
  - [Dx11ConverterIr.cs](file:///d:/ProjectBunny-Test/ModManager/src/ProjectBunny.Core/Services/Converter/Dx11ConverterIr.cs#L389-L420)：修正 `ResolveTextureSlot` 与 `CollectBoundPsSlots`，将其正确映射至 `ps-t7`。

### 2.2 特殊半透明子网格 `ps-t5` 槽位差异（林德薇恩 `BodyC` 裙底背面纯品红 `#FF00FF`）
- **实机 DX11/DX12 四象限对照取证**：
  - 仅绑 `Diffuse` → 不变品红，但失去半透明变成实心灰；
  - `Diffuse + Normal + Light + Glow`（无 `MaterialMap`）→ 无半透明且背面品红；
  - `Diffuse + Normal + Light + Material + Glow`（`censor=0`）→ 正面有半透明，但背面纯品红；
  - `Diffuse + Normal + Material + Glow`（**不覆写 `LightMap` / `ps-t5`**）→ 正面半透明、背面无品红、大腿环镂空全部正常。
- **修复**：
  - [CharacterProfileModels.cs](file:///d:/ProjectBunny-Test/ModManager/src/ProjectBunny.Core/Models/CharacterProfileModels.cs#L7-L14) & [profiles/lindverne.json](file:///d:/ProjectBunny-Test/ModManager/profiles/lindverne.json#L43-L53)：为 `PartDrawRange` 新增数据驱动字段 `skipPbSlots`，给林德薇恩 `BodyC` 配置 `["LightMap"]`。
  - [DrawLoweringPass.cs](file:///d:/ProjectBunny-Test/ModManager/src/ProjectBunny.Core/Services/ConverterV4/Graph/DrawLoweringPass.cs#L1860-L1875)：在 `EmitSemanticTextureBinding` 跳过当前 range 的 `SkipPbSlots`。
  - [CharacterProfileService.cs](file:///d:/ProjectBunny-Test/ModManager/src/ProjectBunny.Core/Services/CharacterProfileService.cs#L1422-L1443)：`MergePartPreservingHistory` 合并云端/本地档案时自动保留已有 range 的 `SkipPbSlots`。
  - [Dx12ModService.cs](file:///d:/ProjectBunny-Test/ModManager/src/ProjectBunny.Core/Services/Dx12ModService.cs#L850-L860)：收紧 `pb_core.ini` `if $pb_is_color_pass == 0` 3 槽位兜底分支条件，要求 `ps-t2` 为正方形 2D sRGB 贴图（`width >= 64 && width == height && array == 1 && format in (99,72,78,29)`），防止误覆非标准材质。

### 2.3 `CommandList\ZZMIv1\PrintText` 纯文本菜单自动离线渲染为 DX12 2D 叠加
- **根因**：HammyCatte 等作者的 HC 系列 Mod 没有菜单图片，而是调用 DX11 ZZMI 专属插件 `CommandList\ZZMIv1\PrintText` 打印 `.buf` 纯文本，并将几乎全部细节热键锁在 `condition = $active == 1 && $help == 1` 下。
- **修复**：
  - 新增 [PrintTextOverlayPass.cs](file:///d:/ProjectBunny-Test/ModManager/src/ProjectBunny.Core/Services/ConverterV4/Graph/PrintTextOverlayPass.cs)：解析 `Resource\ZZMIv1\Text`（`.buf`/内联文本）与 `Resource\ZZMIv1\TextParams`（NDC 矩形坐标、前景/背景色、边距），通过零依赖 Win32 GDI32 抗锯齿渲染（纯白掩码混合避开 GDI32 Alpha 清零坑）输出 Top-Down `R8G8B8A8_UNORM` DDS 菜单图，并生成 `[CustomShader_V4_PrintText_N]` 调用 `shaders\generic_draw_2d_dx12.hlsl` 绘制。
  - 接线至 [ModExecutionGraph.cs](file:///d:/ProjectBunny-Test/ModManager/src/ProjectBunny.Core/Services/ConverterV4/Graph/ModExecutionGraph.cs)、[V4ConverterService.cs](file:///d:/ProjectBunny-Test/ModManager/src/ProjectBunny.Core/Services/ConverterV4/V4ConverterService.cs)、[PreSkinPlanAssemblyPass.cs](file:///d:/ProjectBunny-Test/ModManager/src/ProjectBunny.Core/Services/ConverterV4/Graph/PreSkinPlanAssemblyPass.cs) 与 [V4AssetPackager.cs](file:///d:/ProjectBunny-Test/ModManager/src/ProjectBunny.Core/Services/ConverterV4/Emit/V4AssetPackager.cs)（注意合成贴图必须在 `LiveResourceNames` 循环之前物化，防止 `UnsupportedEffectPruner` 重建 `meg.Resources` 后被 `alreadyEmittedRes` 短路跳过）。

### 2.4 纯 Skip 隐藏包热键失效 & 抓帧合并顶占原部位名
- **根因**：
  1. `V4DrawEmitter` 在纯 `[TextureOverride_*_Skip_*]` 段漏写了 `$pb_active = 1`，导致 `condition = $pb_active > 0` 的切换键（如 `Alt+9`）恒不触发。
  2. 补抓蕾米埃尔战斗武器部件入库时，新 IB `726db024` 顶点数排前被自动命名为 `Hair`，在 `MergeSkinPreservingHistory` 中按 `PartId` 抢占了原有 `Hair (06cbb285)`，导致原 `Hair / Wings / Face / EyeBrows` 全被顺延为 `Part4 / Part5 / Part6 / Part11`。
- **修复**：
  - [V4DrawEmitter.cs](file:///d:/ProjectBunny-Test/ModManager/src/ProjectBunny.Core/Services/ConverterV4/Emit/V4DrawEmitter.cs#L450-L470)：在纯 Skip 段按需注入 `$pb_active = 1`。
  - [CharacterProfileService.cs](file:///d:/ProjectBunny-Test/ModManager/src/ProjectBunny.Core/Services/CharacterProfileService.cs#L1216-L1275)：同版本合并禁止新 IB 抢占已在 `updated` 中出现的老 IB，强制保留已有 IB 的策展语义部位名，并将冲突的新增 IB 顺延改名为 `PartN`。
  - 已将蕾米埃尔 5 个战斗部件（`CombatWings` `726db024`、`Part7` `6937c998`、`Part8` `b13588db`、`Part9` `509896cd`、`Part10` `c94a29e2`）同步入库至 [profiles/remielle.json](file:///d:/ProjectBunny-Test/ModManager/profiles/remielle.json)。

### 2.5 DX11 外部时间变量 `$\Time\DeltaTime` 自动降级
- **根因**：彩虹循环等时间动画 Mod 在 `[Present]` 中引用 `$\Time\DeltaTime`，在 DX12 下因跨命名空间未定义被诊断阻断。
- **修复**：在 [PrintTextOverlayPass.cs](file:///d:/ProjectBunny-Test/ModManager/src/ProjectBunny.Core/Services/ConverterV4/Graph/PrintTextOverlayPass.cs#L105-L215) 新增 `LowerExternalDeltaTime`，自动声明 `global $pb_v4_prev_time = 0` / `global $pb_v4_dt = 0.0167`，在首个 `[Present]` 顶部用内置 `time` 计算带 `[0, 0.25]` 钳位的帧差 `$pb_v4_dt`，并替换全部 `$\Time\DeltaTime` 引用。

### 2.6 知更鸟穆勒鞋后跟弹簧物理满血移植（`vs-t0` → `Resource_Body_LivePalette`）
- **根因**：`知更鸟.zip` 通过 `CustomShaderMuleSpring`（`cs-t1 = ref vs-t0`）从 DX11 实时骨骼调色板解算左右脚鞋跟抬起角度与弹簧速度写入持久 `ResourceMuleState`，再由 `CustomShaderMulePose` 旋转后跟顶点输出 `ResourceMulePosition`。
- **移植方案**：
  - 将 `MuleSpring.hlsl` 改写为 DX12 SM6，直接读取 64 字节列主序 `StructuredBuffer<Bone64>`（`Resource_Body_LivePalette`）并按列转行还原 `float3x4`，零拷贝替代 `vs-t0`；
  - 将 `MulePose.hlsl` 改写为 40 字节 `StructuredBuffer<Vertex>` → `RWStructuredBuffer<Vertex>`，输出 `ResourceMulePosition` 启用 `compute_scope = command_list` + `compute_full_write = 1`，跨帧 `ResourceMuleState` 保持持久；
  - 通过 `DxcCompilerInterop` 预编译为零售签名 `mule_spring_dx12.cso`（9,084 B）与 `mule_pose_dx12.cso`（4,620 B），在 `[CommandList_PreSkin_Body]` 按 `MuleSpring → MulePose → Body_Skin` 串行执行；
  - 成品包输出至 [知更鸟-伊德海莉彩绘-后跟弹簧物理-DX12.zip](file:///d:/ProjectBunny-Test/待测试mod/mod8/知更鸟-伊德海莉彩绘-后跟弹簧物理-DX12.zip)，安装 ID `robin-paint-mule-physics-dx12`，`pbmm diagnose` 0 错误 0 警告，实机跑跳抬脚验收通过。

---

## 3. 蕾米埃尔战斗喷气尾焰取证记录

- 抓帧目录：`FrameAnalysis-2026-12-25-213256/log.jsonl`（共 339 Draws）
- 确认站立亮翅帧内紧随战斗文字（`ic=888`, `c94a29e2`）后的透明尾焰 Pass（`draw 197..260`）由 4 个 DX12 Pixel Shader 构成：
  - `fec5ae21ee766b6d`、`714cb25bf9a22167`、`d2141b102c90ca4f`、`2b64cde5d68c2668`
- 已在已装 `remielle-2cabfd-v4\port_v2.ini` 中用 `$remielle_combat_wings_active == 1` 作用域守卫跳过上述 4 个 PS，实机确认**站立喷气尾焰已完全隐藏**；**飞行状态喷气尾焰**属于另一组 PS，后续如需彻底清除可在飞行状态再补抓 1 帧。

---

## 4. 验证与回归测试

- 新增 3 组自动化单元测试于 [V4Phase5StaticSlotTruthTests.cs](file:///d:/ProjectBunny-Test/ModManager/tests/ProjectBunny.Core.Tests/V4Phase5StaticSlotTruthTests.cs)：
  - `V4_PrintTextOverlay_AndWengineFx_SynthesizesDdsAndMapsGlowMap`
  - `MergeSkinPreservingHistory_PreservesCuratedPartIds_AndShiftsNewCollidingIbToPartN`
  - `V4_ExternalDeltaTime_AndBodyCSkipLightMap_LowerCleanly`
- 回归执行：`V4Phase5StaticSlotTruthTests | CharacterProfileTests | Dx11AutoConverterTests` **45/45 全通过**，新版 CLI 已发布至 [ModManager/publish/pbmm.exe](file:///d:/ProjectBunny-Test/ModManager/publish/pbmm.exe)。

---

## 补充批次（2026-12-25 晚间追加）

### 9. 仪玄 `Yixuan Divine Bird` 3 包独立导入（`mod8\yixuan`）
- **结构关系**：主体包（`simple_toggle`：`Body`+`Part3`+`Face`+隐藏 `HULU1/HULU2/铜钱`）+ 独立头发包（`Hair`+隐藏发影）+ `skiphulu.zip`（隐藏 `Part5 / HULU3`）纯互补共存；`remove_hair_shadow.zip` 为 DX11 专属 Shader hash 跳过，DX12 跳过不导。
- **发现并修复的 2 个指纹缺失（KB-045）**：
  1. [yixuan.json](file:///d:/ProjectBunny-Test/ModManager/profiles/yixuan.json) 默认皮肤补全 `Body`/`Hair`/`Part3` 的 `knownDx11TextureHashes`，解决 DBMT Hash 贴图无法自动绑定的问题；
  2. 实机 `skin-probe` 锁定后腰黑色半椭圆残留为静态网格 `ceb9021f`（`0+66`, `preSkin: null`），作为 `HuluInner` 收录进 `yixuan.json` 并映射 `0fdae851` / `0219df6e`（`HULU1`/`HULU2`）。重转后 3 包独立导入 0 错误 / 0 警告、后腰零残留。

### 10. 艾尔妲 `Eldreda Sunbringer Night Vine full ver 4.2.zip` 角色/战斗界面头发鲜红描边（KB-046）
- **根因**：`CommandList231A` 中的原始槽位恢复 `ps-t3 = ref Resource231T3` 被 [DrawLoweringPass.cs](file:///d:/ProjectBunny-Test/ModManager/src/ProjectBunny.Core/Services/ConverterV4/Graph/DrawLoweringPass.cs) 误晋升为 `Resource\PB\Diffuse = ref Resource231T3`；在角色/战斗界面描边 Pass（`ps == 2`）中 `ps-t3` 实为原版 LightMap（红通道高亮），经 `pb_core.ini` 写入 `ps-t2`（描边 Diffuse）导致 2 个 Mod 发型前发描边变鲜红。
- **通用修复**：新增 `BuildSavedRawPsSlotResources`，同一槽位的原始保存/恢复保持 `ps-tN = ref ResourceX` 直出，不晋升为 `Resource\PB\*`；新增单测 `V4_SavedRawPsSlotRestore_DoesNotPromoteToPbDiffuse`，重转实机验证红线彻底消除。

### 11. 星见雅 `daisymeow_miyabi_elegant_gown_-_simple_toggle_bc85d.zip` 上身爆模拉丝（KB-047）
- **根因**：源 `Miyabi.ini` 上身 `[TextureOverrideMiyabiBodyA]` 无 `drawindexed`、仅做 `ResourceBodyVB = copy vb0`，由下身 `[TextureOverrideMiyabiLegsA]` 中段借用绘制；[Dx11ProfileMatcher.cs](file:///d:/ProjectBunny-Test/ModManager/src/ProjectBunny.Core/Services/Converter/Dx11ProfileMatcher.cs) 未扫描 IB 段（含 `IsNullIb` 生产者）内的 `copy|ref vb0` 别名，导致漏生成 `[TextureOverride_PreSkin_Hair]`、上身错读下身顶点。
- **通用修复**：在 `RedirectPureSo0BorrowedDrawsToProducerPart` 补充扫描 IB 段 `ResourceX = copy|ref vb0|so0` 别名；新增单测 `V4_IbSectionCopyVb0Producer_EmitsPreSkinAndCrossPartBorrow`，`46/46` 全通过，实机验证正常。

### 12. 爱芮 `Aria皮肤上有黑圈.zip` & 三套皮肤双形态指纹入库（KB-049）
- **根因**：[aria.json](file:///d:/ProjectBunny-Test/ModManager/profiles/aria.json) 默认皮肤缺失 `Body`/`Hair` 4 个 DX11 `LightMap` 哈希（`ab389fa7`/`f575fc9d`、`34c4faaa`/`34583b2b`），导致 `AT5S`/`AT5X` 光照图未绑定、回退原版光照图产生黑圈。
- **修复与入库**：补全贴图哈希后黑圈彻底消除；通过 `pbmm skin-probe` 补齐爱芮三套皮肤全量双形态：`default`（12 部件）、`萌力加载中`（6 部件，形态 2 与默认皮共用）、`不和谐音`（11 部件，含独有形态 2 配件 `Form2Extra / 24d64b25`）。

### 13. 德蕾琪娜 `sunbringerdracaenechristmas_gb_base.7z`（KB-048）
- **根因**：子 INI 声明 `namespace = ZZMI\SheerStockings` 扁平化为 `CommandList_ns_ZZMI_*`，被 [PreSkinPlanAssemblyPass.cs](file:///d:/ProjectBunny-Test/ModManager/src/ProjectBunny.Core/Services/ConverterV4/Graph/PreSkinPlanAssemblyPass.cs) `!sec.Name.Contains("ZZMI")` 误过滤。
- **通用修复**：改为 `!sec.Name.Contains(@"\ZZMI")`，新增单测 `V4_ModDefinedNamespacedZzmiCommandList_IsPreservedInReachabilityClosure`，`47/47` 全通过，实机 0 错误导入。

### 14. 艾尔妲 `cowdreda_elkini_final_by_fexsc.zip` 满血物理版（KB-049）
- **移植范式**：Fexsc `Motion.hlsl`（`copy vb0->Region(0, 640)` 采样前 16 个已蒙皮顶点驱动软体/尾巴/牛耳/丝带/牛铃物理）改为 `StructuredBuffer` 预编译签名 SM6 `motion_dx12.cso`，在 `[CommandList_PreSkin_Body]` 蒙皮后零拷贝直读 `Resource_Body_SkinnedOut` 写回持久 `Resource_Body_Position`，实机贴图与全套物理正常（[Cowdreda_Elkini_FINAL_满血物理版-DX12.zip](file:///D:/ProjectBunny-Test/待测试mod/mod8/Cowdreda_Elkini_FINAL_满血物理版-DX12.zip)）。
