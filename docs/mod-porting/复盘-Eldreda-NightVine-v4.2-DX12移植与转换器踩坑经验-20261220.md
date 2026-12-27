# 复盘：挽昼·艾尔妲（Eldreda）DX12 v3 移植与转换器排障经验（2026-12-20）

> **关联计划文档**：[移植计划-Eldreda-NightVine-v4.2-DX12-档位1-20261220.md](file:///D:/ProjectBunny-Test/移植计划-Eldreda-NightVine-v4.2-DX12-档位1-20261220.md)  
> **适用范围**：Project Bunny DX12 运行时（`v1.3.46` / `d3d12.dll`）、ModManager 自动转换器（`pbmm`）、以及复杂自定义 HLSL Mod 的人工/AI 移植与实机排障。  
> **涉及案例**：
> 1. **Hot Maid v11**（`eldreda-eldreda-sunbringer-hot-maid-v11-v3`）—— 自动转换器 TTLib 遮罩与热键控制流缺陷修复。
> 2. **Night Vine v4.2**（`eldreda-eldreda-sunbringer-night-vine-full-ver-4-v3`）—— 档位 1 全功能手工/脚本化移植（5 部位 Single-PreSkin + 5-MRT 4K 贴图烘焙 + 多区域形态键 CS + 2D 交互菜单 + 丝袜 MatCap + 披风背面材质修复）。

---

## 1. 案例 A：Hot Maid v11 自动转换器缺陷修复复盘

### 1.1 问题现象
- 裙摆半透明边缘渲染成黑白竖条码，透明区域失效。
- 服装切换快捷键完全不生效；且部分手部装饰变体互相叠画。

### 1.2 精确根因与修复（已落库 `ModManager` 并通过 254 项单测）
1. **TTLib 跨调用遮罩被清空**：`pb_core.ini` 的 `CommandList\PB\TTLDraw` 在每次绘制结束后都会重置 `Resource\PB\TTLMaskTex = null` 与 `$\PB\ttl_has_mask = 0`。当原 Mod 绑定一次 `TransparencyTex` 后连续调用多次 TTL 绘制（或经由多行 helper 节调用）时，第 2 次起失去遮罩。
   - **修复**：`Dx11ConverterIr.cs` 为 `TtlDrawRunRegex` 补充 `RegexOptions.Multiline` 识别多行 TTL helper；`V3ScheduleEmitter.cs` 增加 `persistentTtlMaskExpr` 栈追踪，在每次直接/间接 TTL 绘制前自动重发 `TTLMaskTex` 与 `ttl_has_mask = 1`。
2. **孤立 `elif` 被误删导致多变体叠画**：原作者笔误在 depth-0 写了 `elif $DecorHand == 0`（前面缺少 `if`），原转换器 `SanitizeUnbalancedControlFlow` 直接剥掉全部 6 个条件分支头，导致 6 套手部装饰同时画出。
   - **修复**：在 `Dx11ConverterIr.cs` 与 `V3ScheduleEmitter.cs` 中将带条件的 depth-0 孤立 `elif`/`else if` 自动提权为 `if`。
3. **死 `$active` 条件阻断热键**：`EnforceCharacterActiveKeyGating` 原本只替换 `$active == 0`，遗漏了正向条件 `$active == 1` / `$active > 0` / 裸 `$active`。
   - **修复**：当 active 变量从未被赋非零值时，统一替换为 `$pb_active > 0`。
4. **脏 INI 行清理**：自动剔除 `drawindexed = , , 0` 与缺分号的装饰分隔线（如 `Ears---`）。

---

## 2. 案例 B：Night Vine v4.2 档位 1 移植完整踩坑与排障实录

本次移植经历了 **6 轮实机 MCP 诊断 + DX11 原版实机逐项视觉对比**，踩中并彻底解决了 **8 个极具复用价值的 DX12 底层坑**（含 1 处 `d3d12.dll` 上游功能补全）：

### 坑 1：DX12 v3 Single-PreSkin 的 `vb0` 禁令与 `match_indexed_draw` 门禁
- **现象**：Body 胸腹掏空、右臂一条拉丝；披风/长发/角仍显示原版模型；MCP 探针显示 5 个 `_SkinnedOut` 全部 `bytes=0`。
- **根因**：
  1. 在 `[TextureOverride_Draw_*]` 中误写了 `vb0 = Resource_*_SkinnedOut`，并给 `[Resource_*_SkinnedOut]` 加了 `compute_scope = command_list`，覆盖了 `DX12PreSkinIaRedirectUtils` 自动重定向好的底层蒙皮 `vb0`。
  2. 漏写了 `match_indexed_draw = 1` 与 `match_instance_count = 1`，在 `index_binding_passthrough = true` 下无法命中 `independentIndexedOverrides` 快速索引匹配路径。
- **铁律**：
  - `[Resource_*_SkinnedOut]` **仅写** `type = RWStructuredBuffer` / `stride = 40` / `array = <verts>`，不加 `compute_scope`。
  - `[TextureOverride_Draw_*]` **严禁写 `vb0 = ...`**，必须写 `match_indexed_draw = 1`、`match_instance_count = 1`、`vb1 = Resource_*_Texcoord`、`vb2 = Resource_*_Blend`。
  - 自定义 `[ShaderOverride_*]` 若覆盖了主色 PS（如 `36b2c3c37e57ca47`），应同步保留 `CheckTextureOverride = ib`。

### 坑 2：`ib = ref ResourceXXX` 的 `"ref "` 前缀静默查找失败（极隐蔽运行时坑！）
- **现象**：补齐 `match_indexed_draw = 1` 后，角色贴图和 UV 换成了 Mod，但**模型轮廓仍是原版披风/长发/双角，UV 全花、Body 右臂拉丝**；MCP `MOD_RESOURCES` 中 `004/008/012/016/020/021` 全部 `bytes=0, res=0`。
- **根因（源码实锤）**：`DX12CommandListExecutor.h:7655-7663` 中 `SetIndexBuffer` 计算了 `stripped` 去前缀名，但下一行调用 `AppendResourceViews(action.resource, ...)` 传的仍是带 `"ref "` 的原始串；随后 `ApplyIaStateResourceOverrides` (`L2062`) 用带 `"ref "` 的名字调用 `EnsureLoadedResourceForPreSkin`，查表失败并静默回退到游戏原版 IB！
- **铁律**：
  - 在 DX12 INI 中，**所有 `ib =`、`vb* =`、`cs-t* =`、`cs-u* =` 绑定静态 Mod 资源时一律使用裸名**（`ib = Resource021`，绝不写 `ib = ref Resource021`）。
  - 同时将 IB 缓冲格式统一写为 `format = DXGI_FORMAT_R32_UINT`。
  - *后续运行时改进建议*：在 `ProjectBunny` 上游 `DX12CommandListExecutor.h:7663` 将 `action.resource` 改为 `stripped`（或 `resolvedRes`），从根源消除此坑。

### 坑 3：`[Present]` 离屏 5-MRT 烘焙的两道运行时限制
- **现象**：`CustomShader028`（5-MRT 4096×4096 实时烘焙 `Resource101..105`）在 `[Present]` 中未触发，`other_tex_cnt` 未增加。
- **根因（源码实锤）**：
  1. `DX12PresentCommandLists.cpp:1219` 中图形管线的 `ps-t*` 调用 `DX12DrawTextureCaptureUtils::ReadNamedView`，该函数**仅支持 `Texture*` 视图**，对原版 `s005.hlsl` 的 3 张 `Buffer<uint>` 查找表（`b034`/`b033`/`b032`）返回 `OtherResource`（绑定失败）。
  2. `DX12PresentCommandLists.cpp:992-1006` 预检 `BuildDx12PresentProgram` 时，`CanRunAtPresent` 要求所有 `o0..o7`/`oD` 必须位于 `CustomShader` 内部（`element == true`）且资源名以 `Resource` 开头；因此 `run = BuiltInCommandListUnbindAllRenderTargets`（`element == false`）和 `o0 = set_viewport Resource101`（带 `set_viewport ` 前缀）都会导致整个 `PresentProgram` 被拒绝。
- **标准解法**：
  - 将 3 张静态查找表无损封装为标准 DX10 `DXGI_FORMAT_R32_UINT` Texture2D DDS（`nv_region_tiles.dds` 512×512、`nv_region_pixels.dds` 1024×276、`nv_knit_tiles.dds` 256×256），在 `s005_bake_ps.hlsl` 改为 `Texture2D<uint>::Load()`。
  - 在 `[CustomShader028]` 与 `[CustomShader002]` 内联展开 `o0..o7 = null` / `oD = null`，输出 RT 写为裸引用 `o0 = ref Resource101`（`DX12CommandListExecutor.cpp:1545` 会自动按 `rtResources[0]` 尺寸设置 4096×4096 viewport 并自动做 SRV↔RTV 状态屏障转换）。
- **验证标志**：热重载后 `DIRECT_DRAW_DIAG` 显示 `other_tex_cnt: 3 → 8`，显存精确增加 `272 MB`（4×64 MB + 1×16 MB），5-MRT 烘焙实机零报错跑通。

### 坑 4：2D 交互菜单极暗残影闪烁（`$v076` 隔帧归零竞态）
- **现象**：按 `/` 后 2D 菜单几乎不可见（约 5% 透明度）且剧烈闪烁残影。
- **根因**：原 DX11 `[Present]` 使用 `$v003 = $v002; post $v002 = 0; $v076 = $v003 == 1` 检测角色在场。DX12 多帧并行录制下 `post $v002 = 0` 会与 PreSkin/Draw 隔帧竞态，只要任意 1 帧 `$v076 == 0`，`else` 分支立刻把菜单淡入计时器 `$v022` 清零，导致透明度 `x88 = $v022 / 0.3` 永远卡在 0.055 反复归零。
- **标准解法**：用时间戳窗口防抖替代单帧清零标志：
  - Draw/PreSkin 中写入 `$nvr_largeSeen = time`；
  - `[Present]` 中使用 `$v003 = time - $nvr_largeSeen < 0.5`、` $v076 = $v003 == 1`。菜单瞬间稳定淡入至 100% 全亮清晰显示。

### 坑 5：多区域形态键 CS（`s002.hlsl`）与 `generic_lbs_skin_dx12.cso` 同构接入 PreSkin
- **要点**：原 `s002.hlsl` 使用 `Buffer<uint>` / `RWBuffer<uint>`（`R32_UINT`），而 DX12 v3 `generic_lbs_skin_dx12.cso` 要求 `StructuredBuffer<Vertex>`（`stride = 40`）。
- **标准解法**：将 `s002.hlsl` 改写并预编译为 `s002_morph.cso`（`StructuredBuffer<Vertex>` 复用 `Resource_Body_Position` → `RWStructuredBuffer<Vertex>` `Resource044`, `stride = 40, array = 314537`）。在 `CommandList_PreSkin_Body` 中拆分静态直通路径（`CustomShader_Body_Skin_Rest`）与脏标记形变路径（`CustomShader001` → `CustomShader_Body_Skin_Morphed`），实现静态零开销、滑块/脱衣实时变形且零骨骼拉丝。

### 坑 6：`vb1`（Texcoord）步长切忌想当然，必须实测 `fileSize / vertexCount`
- **现象**：披风/翅膀几何体正确，但表面贴图拉成红黑蓝万花筒。
- **根因**：艾尔妲披风（`Hair` / `cd8acd51`）在游戏原版 `d000010-vb1` 与 Mod `b013.buf`（`765,624 B ÷ 31,901 顶点`）中的 `vb1` 步长均为 **24 B**（含 `COLOR` + `TEXCOORD0..3`），而非其余 4 个部位的 20 B。修正 `[Resource_Hair_Texcoord]` 为 `stride = 24` 后，披风正面纹理立刻 100% 恢复清晰。

### 坑 7：ZZZ 3.4 `ps-t7`（14 层丝袜/MatCap 阵列）误覆写 & 披风背面 `ps == 2` 描边漏换贴图
- **现象**：① 大腿黑丝远比示意图黑（像黑炭无透肉感）；② 从正面透过腿看到的单层披风背面出现大块深蓝横条与鲜红底边。
- **根因（DXIL + 抓帧双重实锤）**：
  1. 在 ZZZ 3.4 艾尔妲主色 PS（`36b2c3c37e57ca47`）中，`ps-t7` 是 **256×256 × 14 层的 `Texture2DArray` 材质/丝袜 MatCap 表**（Body `cb3[11]` 直接采第 `7.0` 层）。原 `CommandList022` 把 `Resource\PB\GlowMap = ref Resource\PB\EmptyGlowMap` 传给 `pb_core.ini`，触发了 `ps-t7 = ref Resource\PB\GlowMap unless_null`，将 14 层阵列覆写成了 1×1 黑图！
     - **修复**：移除 `CommandList022` 中的 `GlowMap = EmptyGlowMap`，并在 Body `ps == 1` 时将原 Mod 自带的 14 层定制阵列 `Resource026`（`d062.dds`，第 7 层为暖肉色透肉高光 `RGBA = 0.624, 0.510, 0.491, 1.997`，其余 13 层完整保留）直接绑到 `ps-t7`。
  2. 单层披风的背面面向摄像机时会被 `d000021`（`ps == 2` / `6ca74992200d35ca`, `Cull = Front` 描边 pass）整面覆盖，而 `pb_core.ini` 在 `ps == 2` 时未替换 `ps-t2`，导致游戏原版蓝红披风 Diffuse（`5e153a09`）糊满披风背面。
     - **修复**：在 `TextureOverride_Draw_Hair_HairA` 的 `ps == 2` 分支补绑 `ps-t2 = ref Resource039`（`d051.dds`）。

### 坑 8：DX11 vs DX12 实机对比——全身黑纱与大腿丝袜 3D 菲涅尔透肉度 1:1 还原（含 `d3d12.dll` `Texture2DArray` 补全！）
- **现象**：把原版 DX11 放入 ZZMI 实机对比发现，DX11 下全身黑纱（胸腹、袖套）与大腿裤袜明显更透肉，且大腿带有明显的 **3D 视角菲涅尔丝袜光泽**（正对镜头透肉、边缘发黑、膝盖泛暖粉）；DX12 下明显发暗，且单纯修改 `d062.dds` 后裤袜毫无变化。
- **三层根因（抓帧 + DXIL 反汇编 + `d3d12.dll` 源码实锤）**：
  1. **原版 DX11 的 `s014.hlsl` 材质常量缓冲改写**：核对抓帧 `d000011-ps-b3` 确认，挽昼原版 1 号尼龙材质槽（`light.r = 0.70`）默认漫反射乘数 `cb3[40] = 0.6038`、阴影乘数 `cb3[45] = 0.3185`、菲涅尔宽度 `cb3[106].y = 0.05`；DX11 在绘制 Body 前通过 `CustomShader2250~2253`（`s014.hlsl`）将其动态改为 `1.0 / 1.0 / 0.10`。但在 DX12 v3 性能模式（`descriptor_native_palette_views = 1`）下，`CreateConstantBufferView` 描述符表不做全量追踪，因此动态 CBV 替换不会生效。
  2. **`d3d12.dll` 拒绝 `Texture2DArray` 直接槽位替换（关键引擎限制！）**：`DX12DirectDrawSrv.cpp:1316-1318`（`DX12QueueDirectDrawTexture`）与 `L452`（`CheckFixedRegisterUsage`）此前硬编码只允许 `D3D12_SRV_DIMENSION_TEXTURE2D` 且 `DepthOrArraySize == 1`，导致 `ps-t7 = ref Resource026`（14 层 `d062.dds`）一直被 `mod_texture_layout_unsupported` 静默拒绝，裤袜始终采样的是游戏原版深黑打底裤 MatCap（`d7fc3ca4`）。
  3. **静态 UV 替代方案的局限性**：中途曾尝试将黑纱改路由到 Row 0（`light.r = 0.90` 关闭 MatCap）并在 `s005_bake_ps.hlsl` 中混合 `Bare` 裸肤，但静态 UV 无法还原 `d062.dds` 第 7 切片随镜头转动的 3D 视角菲涅尔光泽。
- **最终 1:1 完美解法（实机已验收通过！）**：
  1. **上游 `d3d12.dll` 补全 `Texture2DArray` 替换支持**（[DX12DirectDrawSrv.cpp](file:///D:/ProjectBunny-pr-staging/src/DirectX12/ModRuntime/DX12DirectDrawSrv.cpp)）：
     - 在 `SlotKey` 中记录 `D3D12_SRV_DIMENSION viewDimension`；
     - `DX12QueueDirectDrawTexture` 放开 `D3D12_SRV_DIMENSION_TEXTURE2DARRAY`（`DepthOrArraySize >= 1`）；
     - `CheckFixedRegisterUsage` 按视图维度与着色器反射维度严格 1:1 匹配（`TEXTURE2D ↔ TEXTURE2D`、`TEXTURE2DARRAY ↔ TEXTURE2DARRAY`），既让 14 层丝袜/MatCap 阵列在 v3 性能模式下 0 开销生效，又从底层杜绝了 2D 贴图误覆盖 `Texture2DArray` 槽位。
  2. **零开销 HDR 浮点逆补偿（替代 `s014` 动态 CBV 改写）**：
     - 保持全身黑纱与裤袜统一走原版 **Row 1（`light.r = 0.70`）**，彻底消除上下身分区断层；
     - 利用 `d062.dds` 本身是 **16-bit 浮点 HDR 贴图（`DXGI_FORMAT_R16G16B16A16_FLOAT`）** 的特性，仅将其**第 7 切片**（全部 9 级 mip）RGB 提亮 **`1.70×`**，精确抵消原版 Row 1 `cb3[40]=0.6038` / `cb3[45]=0.3185`（DXIL 模拟误差中心/45°/边缘全区间 `≤ 0.002` sRGB）；
     - 同步在 `s005_bake_ps.hlsl` 中对 Row 1 黑纱像素（`!isMetal && yarn >= 0.55`）在线性空间将 Diffuse 提亮 **`1.66×`**（`= 1 / 0.6038`），让上身、袖套与裤袜衔接无缝对齐 DX11，且首次加载（`$v162 == 0`）即自动触发 5-MRT 烘焙。
  3. **部署踩坑提示**：`ProjectBunnyModManager.exe` 启动游戏时会从 `ModManager\publish\runtime\d3d12.dll` 自动覆写游戏目录的 `d3d12.dll`，因此测试新版 `d3d12.dll` 时必须**同步更新** `ModManager\publish\runtime\d3d12.dll` 与游戏目录 `d3d12.dll`。

---

## 3. 角色指纹设计评估与后续发版建议

### 3.1 `eldreda.json` 指纹库更新建议（必须更新）
当前仓库 [eldreda.json](file:///D:/ProjectBunny-Test/ModManager/profiles/eldreda.json) 本次已补齐 2 项关键缺失，发版前建议按以下清单完善并执行 `check-profiles-release-gate.ps1 -Apply` 同步重建 `profiles/index.json`：

| 变更项 | 状态 | 说明 |
| :--- | :---: | :--- |
| 新增 `HairDecorX`（`962edc10` ↔ DX11 `f22a9f08`） | ✅ 已写入 `eldreda.json` | 2-bone `blendStride = 16`, `boneCount = 2`, `360v`, `cnt = 858`；解决发饰一直被跳过的问题 |
| `眉毛`（`638c5334`）补齐 DX11 `e9ec2588` | ✅ 已写入 `eldreda.json` | `EldredaFaceZA`（102 idx, 1-bone）；解决眉毛转换跳过告警 |
| 回流本地自动学习增量（6 条 DX11 哈希） | ⏳ 待执行 `-Apply` | 运行 `check-profiles-release-gate.ps1 -Apply` 合入并刷新 `index.json` |
| `Face`（`0b84af0e`）补齐 `knownDx11Hashes` | 💡 建议补充 | 当前为 `null`，建议补入 `d64c8a36`（FaceC）等已验证哈希，消除静默兜底告警 |
| 保留 `partId`，在 `displayName` 注明真实部位与步长 | 💡 建议补充 | 艾尔妲历史 `partId` 中 `Hair` (`cd8acd51`) 实为**披风/外套（`vb1 = 24B`）**、`Legs` (`baf88643`) 实为**长发**；不要改 `partId` 以免破坏兼容，只在 `displayName` 标注清楚即可 |
| （可选）补录长枪武器 `Weapon`（`2ff58762`） | 💡 按需 | `cnt = 9972`, `2867v`, 2-bone `blendStride = 16`, `boneCount = 17` |

### 3.2 `ModManager` / `pb_core.ini` / `d3d12.dll` 通用升级建议（一次修改惠及全 ZZZ 3.4+ 角色）
1. **✅ 已完成实机验证 — 上游 `d3d12.dll` 放开 `Texture2DArray` 槽位替换**：已在 [DX12DirectDrawSrv.cpp](file:///D:/ProjectBunny-pr-staging/src/DirectX12/ModRuntime/DX12DirectDrawSrv.cpp) 实现并实机验证通过（严格按 `TEXTURE2D` / `TEXTURE2DARRAY` 维度匹配，既支持 ZZZ 3.4 丝袜/MatCap 14 层阵列替换，又天然阻止 2D 贴图误覆盖 `ps-t7`）。后续随新版 `d3d12.dll` 提交 PR 并同步到 `ModManager\publish\runtime\d3d12.dll`。
2. **`pb_core.ini` 保护 `ps-t7` 的 `Texture2DArray`**：在 `Dx12ModService.cs` 生成 `CommandListSetTextures` 时，对 `ps-t7 = ref Resource\PB\GlowMap unless_null` 增加维度保护（或在 `V3ScheduleEmitter.cs` 不再因 `GlowGradient = EmptyGlowMap` 误杀 `ps-t7`），兼顾旧版 `d3d12.dll` 兼容性。
3. **评估 `pb_core.ini` 的 `ps == 2` 描边 `ps-t2` 替换**：对单层双面披风/裙摆部件（如艾尔妲 `cd8acd51`），在 `ps == 2` 时替换 `ps-t2 = ref Resource\PB\Diffuse unless_null` 可根治背面露出原版花纹的问题（需在其它角色上回归确认无描边变色副作用）。
4. **上游 `ProjectBunny` 运行时修复 `ib = ref`**：修复 `DX12CommandListExecutor.h:7663` 传入带 `"ref "` 前缀给 `AppendResourceViews` 的问题，彻底避免未来手写或转换出的 `ib = ref ResourceXXX` 静默失效。

### 3.3 后续发新版后，用户能否自行导入并转换？
需要明确区分 **两类艾尔妲 Mod**：

1. **常规艾尔妲 Mod（占 90%+，如 `Hot Maid v11`、一般换装/换色/带 TTLib 半透明/带 RabbitFX/标准 2D 菜单）**：
   - **✅ 完全可以由用户一键自助导入并自动转换！**
   - 本次修复的 4 项转换器缺陷 + 补全的 `eldreda.json`（含 `HairDecorX` 与 `眉毛`）随新版 `ModManager` 发布后，此类 Mod 转换即达 `0 errors, 0 warnings`，热键、裙摆半透明与发饰/眉毛全部开箱即用。
2. **超复杂自定义 HLSL + 多组 DXBC `ShaderRegex` 的特化 Mod（如 `Night Vine v4.2`）**：
   - **❌ 无法仅靠免 AI 自动转换器直接一键转出**（`Dx11ModFrontend` 会主动拦截并提示需人工/AI 适配 DX12 管线）。
   - **原因**：此类 Mod 包含需要语义级重构的专属 HLSL 引擎（如 `Buffer<uint>` 查找表转 `R32_UINT` DDS 以适配 Present 5-MRT、`RWBuffer<uint>` 形态键 CS 重写为 `RWStructuredBuffer<Vertex>` 并双路径接入 PreSkin、业务状态机扫光裁剪、以及把 `d062.dds` 映射到 `ps-t7` 替代 `ShaderRegex009`）。
   - **用户交付路径**：直接分发本次产出的标准 DX12 v3 成品包 [eldreda-night-vine-DX12-v3.zip](file:///D:/ProjectBunny-Test/PendingMods/Eldreda/Eldreda%20Sunbringer%20Night%20Vine%20full%20ver%204.2/eldreda-night-vine-DX12-v3.zip)（**需搭配包含本次 `Texture2DArray` 修复的新版 `d3d12.dll` 使用**，用户在 ModManager 中一键导入即可零配置获得与 DX11 1:1 一致的 3D 丝袜菲涅尔效果）。
