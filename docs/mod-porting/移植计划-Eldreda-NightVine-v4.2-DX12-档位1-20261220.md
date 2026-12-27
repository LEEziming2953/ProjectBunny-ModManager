# Eldreda Sunbringer Night Vine v4.2 — DX12 v3 移植计划（档位 1：90% 核心功能完整复刻）

> **生成日期**：2026-12-20  
> **当前状态**：✅ **已完成实机验收（2026-12-20）**，完整踩坑与通用经验复盘见 [复盘-Eldreda-NightVine-v4.2-DX12移植与转换器踩坑经验-20261220.md](file:///D:/ProjectBunny-Test/复盘-Eldreda-NightVine-v4.2-DX12移植与转换器踩坑经验-20261220.md)  
> **目标运行时**：Project Bunny DX12 `v1.3.46`（上游 `StarBobis/ProjectBunny` `main` @ `43f3be0`，已含 PR #28/#29/#30 及 H7-01～H7-58）

---

## 1. 目标 Mod 与环境信息

| 项目 | 路径 / 标识 |
| :--- | :--- |
| **角色 / 皮肤** | 挽昼·艾尔妲（`eldreda` / `default`，游戏版本 `3.4.0`） |
| **Mod 名称** | `Eldreda Sunbringer Night Vine full ver 4.2` |
| **原版 DX11 压缩包** | `D:\ProjectBunny-Test\PendingMods\Eldreda\Eldreda Sunbringer Night Vine full ver 4.2\Eldreda Sunbringer Night Vine full ver 4.2.zip` |
| **待转换队列目录** | `D:\ProjectBunny-Test\PendingMods\Eldreda\Eldreda Sunbringer Night Vine full ver 4.2` |
| **队列条目 ID** | `Eldreda/Eldreda Sunbringer Night Vine full ver 4.2` |
| **现有皮肤指纹** | `D:\ProjectBunny-Test\ModManager\profiles\eldreda.json` |
| **游戏目录** | `D:\Program Files\miHoYo Launcher\games\ZenlessZoneZero Game` |
| **DX12 运行时源码（同步最新）** | `D:\ProjectBunny-pr-staging` / `D:\ProjectBunny-preskin-pr`（均在 `43f3be0` / `v1.3.46`） |
| **Mod Manager 源码** | `D:\ProjectBunny-Test\ModManager` |
| **相关技能（新会话必读）** | `port-dx12-mods`（`C:\Users\lhwyw\.agents\skills\port-dx12-mods\SKILL.md`） |

---

## 2. 原版 Mod 技术架构拆解（已实测反推完成）

原版包内文件均被混淆命名为 `a.ini`（10,483 行）、`b.ini`（38 行、`namespace = NightVineRoster`）、`hlsl/s001.hlsl`–`s019.hlsl`、`Buffer/`、`dds/`、`res/`。

### 2.1 全量 19 个 HLSL 着色器盘点

| Shader | 调用方 Section | 真实功能 | 是否依赖 DX11 `cb` | 档位 1 处理策略 |
| :--- | :--- | :--- | :---: | :--- |
| `s001.hlsl` | `CustomShader002` | 主 2D 交互菜单（`t100`, `t120`） | 否 | **保留（完整支持）**，由 `Present` 叠加绘制 |
| `s002.hlsl` | `CustomShader001` | **多区域体型/裸腿/腰部形态键 CS**（读 `Rest`/`Deltas`/`Region` + `IniParams[91..92]`，写 `Resource044`） | 否（纯 `t0/t1/t2/t120/u0`） | **必须移植**：接入 `PreSkin_Body` 前置 Compute，输出喂给 `generic_lbs_skin_dx12.cso` |
| `s005.hlsl` + `s015.hlsl` + `s007.hlsl` | `CustomShader028` | **25 贴图 → 5-MRT 实时烘焙引擎**（采样 `t10..t32, t34` 合成输出到 `o0..o4` = `Resource101..105`：`Diffuse / Material / Light / Normal / Coverage`） | 否（纯 `t10..t34/t120`） | **必须移植**：改写/编译为 SM6 DX12 离屏 5-MRT `CustomShader`（这是此前精简版贴图错乱/全黑的头号原因） |
| `s006.hlsl` + `s007.hlsl` | `CustomShader029` | **10 级手工 Mipmap Atlas 降采样链**（将 `Resource101..105` 反复 2x2 降采样拼进 `Resource106..110`） | 否（纯 `t10..t14/t120`） | **按需移植**：若 DX12 `ShaderRegex` 复用其手工 Mip Atlas 则整段移植；若直接使用标准 `Resource101..105` + 硬件 Mip/常规采样则可大幅简化 |
| `s013.hlsl` | `CustomShader003/004/229A/230` | 换装溶解扫光动态 IB 生成 CS（写 `SweepIndices`：`Resource082`/`085` 等） | 否 | **档位 1 跳过动画，保留静止开关**：强制切换过渡完成态（如 `$v091=0` / `$v121=0`），所有 `CommandList037/057/...` 走静止 `ib` 分支，彻底杜绝空 `SweepIndices` |
| `s010/s011/s012.hlsl` | `CustomShader005..027, 229B` | 溶解边缘 GS 火焰/蓝光粒子特效（`vs` + `gs` + `ps`） | 是（`cb0/cb1`） | **档位 1 剥离**（跳过过渡动画，保留静态服装切换） |
| `s003/s004.hlsl` | `CustomShader033/034` | 视角角动量弹簧晃动物理 CS（读 `vs-cb0/vs-cb1`） | 是（`cb0/cb1`） | **档位 1 剥离**（清空 `CommandList099`，保留未晃动静态顶点） |
| `s008/s009.hlsl` | `CustomShader032` | 自定义屏幕空间轮廓线描边 VS/PS | 是（`cb0/cb1`） | **档位 1 剥离**（回退游戏原生描边 pass） |
| `s014/s016..s019.hlsl` | `CustomShader2250..2253` | 拷贝并改写游戏原生材质 `ps-cb3/ps-cb4`（尼龙丝袜反射常数） | 是（硬编码行号 132–172） | **档位 1 剥离**（跳过 CB 复制，直接走 `CommandList081`） |

### 2.2 11 组 DXBC (`ps_5_0`) `ShaderRegex` 清单（核心难点）

原 Mod 依赖 11 组 `ps_5_0` DXBC 正则给游戏角色像素着色器注入高槽位贴图读取与镂空逻辑，DX12 下游戏运行 `ps_6_0` DXIL，必须基于抓帧导出的 DXIL 汇编按需重建：

- **`ShaderRegex001`–`004` + `010`**：读取动态烘焙结果（`Resource101..110` 绑定的高槽位贴图 + `Coverage` 覆盖率通道）与服装分层/手部/腿部渐隐叠加。
- **`ShaderRegex005` / `006` / `008`**：服装/蕾丝镂空裁剪（注入 `t44` Garment、`t45` Coverage、`t46` gate buffer，含 `filter_index = 9257.0625` 的深度裁剪 pass）。
- **`ShaderRegex007` / `009` / `011`**：读取 `t36/t37/t38/t40/t47` 的丝绸/尼龙材质行号覆写（档位 1 视实际效果可先保留核心镂空与分层贴图，材质行微调降级或按需补齐）。

### 2.3 缺失的 2 个网格指纹

在当前 `eldreda.json` 下，以下 2 个 DX11 网格尚未登记（导致之前精简版跳过它们）：
1. `TextureOverride024`（DX11 hash = `f22a9f08`，`a.ini:843`）
2. `TextureOverrideSmallBodySeen`（DX11 hash = `8242fef3`，`b.ini:31`，`match_first_index = 0`, `match_index_count = 16557`，可能是 Eldreda 小体型/附属部件检测）

---

## 3. 分阶段实施路线图（新会话直接按序执行）

### Phase 0：准备与 DX12 完整抓帧（✅ 已完成于 2026-12-20 15:42）

- **抓帧目录**：`D:\Program Files\miHoYo Launcher\games\ZenlessZoneZero Game\FrameAnalysis-2026-12-20-154207`（已切回 `capture-mode off` 满血 v3 配置，重启游戏即生效）
- **已通过 MCP 管道完整导出的 11 个 DXIL 二进制**（位于 `FrameAnalysis-2026-12-20-154207\dxil_shaders\`，均为有效 `DXBC`/DXIL 容器）：
  - **主色 / 轮廓 / 特殊通道 `ps_6_0`（8 个）**：
    - `36b2c3c37e57ca47-ps.dxil`（17,796 B）：Body(`484dc6ff`) / Legs-Hair(`baf88643`) / Mantle(`cd8acd51`) / 角(`be6e500b`) / 耳环(`62aa30cb`) / HairDecorX(`962edc10`) / `2ff58762` 通用主色 PS
    - `6ca74992200d35ca-ps.dxil`（8,756 B）：上述 7 个部位通用轮廓/阴影 PS
    - `bfff786484e2c872-ps.dxil`（17,900 B）与 `bf3b7f0e7c4b31bf-ps.dxil`（3,048 B）：LegsB/HairB（`baf88643`, `first=33363, cnt=7044`）主色与次级通道 PS
    - `2be89314d8642787-ps.dxil`（13,396 B）、`cad3db915e063bfa-ps.dxil`（8,332 B）、`6edb4566066ba8fb-ps.dxil`（13,144 B）：FaceA/B/C(`0b84af0e`) 与 眉毛(`638c5334`) 主色/轮廓/眼口 PS
    - `f1daca099b1e665c-ps.dxil`（1,792 B）：Part4(`8d245267`) PS
  - **PreSkin 蒙皮 `cs_6_0`（3 个）**：`0e413398e86f7c2d-cs.dxil`（4-bone 32B）、`0ddfde86216bfbee-cs.dxil`（2-bone 16B）、`943a90d03368f560-cs.dxil`（1-bone 4B）
- **2.3 节缺失指纹实测定位结果**：
  1. **`f22a9f08`（`TextureOverride024` / `EldredaHairDecorXA`）已命中**：DX12 `ib = 962edc10`（`first = 0, cnt = 858`, `360v`），2-bone PreSkin：`cs = 0ddfde86216bfbee`、`t0 = 999ac3f8`、`t1 = fbf3936e`、`blendStride = 16`、`boneCount = 2`（`d000007`/`d000018`），DX11 VB hashes = `260dbf32 / 949cf282 / 9925c5ac`。
  2. **`8242fef3`（`TextureOverrideSmallBodySeen`）已确认非 Eldreda 部位**：原 `b.ini`（`namespace = NightVineRoster`）中用于检测同屏小体型角色的跨角色联动探针，移植 Eldreda 单体时跳过即可。
  3. **额外顺手确认 2 项**：`眉毛`（`638c5334`, `cnt = 102`）对应 DX11 `e9ec2588`（`EldredaFaceZA`）；另捕获到未入库的 Eldreda 2-bone 部件 `ib = 2ff58762`（`cnt = 9972`, `2867v`, `cs = 0ddfde86216bfbee`, `t0 = 31e80cab`, `t1 = c825a5dc`, `blendStride = 16`, `boneCount = 17`）。

---

### Phase 1：离线验证与移植 5-MRT 贴图烘焙引擎（`CustomShader028` / `029`）（✅ 已完成）

1. **离线 DXC (`dxcompiler.dll`) 全量 SM6 零错误编译验证**：
   - `s001_ui.hlsl` (`vs_6_0` 4,284 B, `ps_6_0` 8,764 B)、`s007_quad_vs.hlsl` (`vs_6_0` 3,884 B)、`s005_bake_ps.hlsl` (`ps_6_0` 11,424 B)、`s002_morph.hlsl` (`cs_6_0` 8,712 B) 全部通过 SM6 编译。
2. **Present 离屏 5-MRT 烘焙适配**：
   - 核实 DX12 运行时 `[Present]` 图形管线的 `ReadNamedView` 仅解析 `Texture*` 视图；已将 3 张查找表（`b034.buf` / `b033.buf` / `b032.buf`）无损转换为标准 DX10 `DXGI_FORMAT_R32_UINT` Texture2D DDS（`nv_region_tiles.dds` 512×512、`nv_region_pixels.dds` 1024×276、`nv_knit_tiles.dds` 256×256），并在 `s005_bake_ps.hlsl` 中改为 `Texture2D<uint>::Load()`。
   - 在 `[Present]` 中按需触发 `CustomShader028` 写入 `Resource101..105`（5-MRT 4096×4096，自动设置 viewport 与 SRV 状态转换），再由 `CommandList089` 直接路由至 `CommandList\PB\SetTextures`。

---

### Phase 2：移植多区域形态键 CS（`CustomShader001` → `s002.hlsl`）接入 PreSkin（✅ 已完成）

- 已将 `s002.hlsl` 重构为 `shaders\s002_morph.hlsl` 并预编译为 `shaders\s002_morph.cso`（`cs_6_0`）：输入 `t0` 改为 `StructuredBuffer<Vertex>`（直接复用 `Resource_Body_Position` 40B stride），输出 `u0` 改为 `RWStructuredBuffer<Vertex>`（`Resource044`, `stride = 40`, `array = 314537`, `compute_full_write = 1`），与 `generic_lbs_skin_dx12.cso` 100% 同构。
- 在 `[CommandList_PreSkin_Body]` 中实现双路径：默认形态直通 `CustomShader_Body_Skin_Rest`（零额外开销）；形态参数变化时按脏标记运行 `CustomShader001` 写入 `Resource044`，再由 `CustomShader_Body_Skin_Morphed` 完成单次骨骼蒙皮。

---

### Phase 3：核心显示逻辑、5 部位 PreSkin、扫光钳位与菜单本地化（✅ 已完成）

- **5 部位完整 Single-PreSkin + 1 部位纯贴图**：Body (`484dc6ff`)、Legs (`baf88643`，实测原版前 10,000 顶点 100% 匹配，LegsB 零拉丝)、Hair (`cd8acd51`)、角 (`be6e500b`，8B→32B rigid 升格)、**HairDecorX (`962edc10`，16B→32B 2-bone 升格，已同步回流 `eldreda.json`)**、FaceC (`0b84af0e`, `first=4158`)。
- **扫光/溶解过渡全面钳位**：`CommandList082` 与 `CommandList093` 全部改为瞬间完成静态切换，彻底移除空 `SweepIndices`（`Resource082`/`085`/`229S`/`230S`）与 GS 粒子。
- **精确通道识别与蕾丝透明**：为 `36b2c3c37e57ca47` / `bfff786484e2c872` 增加 `filter_index = 1` 主色 `ShaderOverride`；蕾丝件 `CommandList071` 接入 `CommandList\PB\TTLDraw`（`Resource039` Alpha 通道遮罩）。
- **2D 交互菜单与 `NightVineRoster` 本地化**：将 `b.ini` 的 `$\NightVineRoster\*` 全部本地化为 `$nvr_*`，保留完整 `CustomShader002`（`s001_ui.hlsl`）及 9 组 `[Key*]` 键鼠交互。

---

### Phase 4：打包、实机验收与回归（✅ 已打包安装并热重载，待游戏内目视验收）

1. **生成并安装最终 DX12 v3 ZIP**：
   - 已输出至 `D:\ProjectBunny-Test\PendingMods\Eldreda\Eldreda Sunbringer Night Vine full ver 4.2\eldreda-night-vine-DX12-v3.zip`（111 文件，129,090,490 B，`port_v2.ini` 2,880 行）。
   - 已停用冲突的 `eldreda-eldreda-sunbringer-hot-maid-v11-v3`，安装启用 `eldreda-eldreda-sunbringer-night-vine-full-ver-4-v3`，`pbmm diagnose` 报告 **`0 errors, 0 warnings`**，已对运行中的游戏（PID 10656）热重载成功（`reload_result: "ok"`）。
2. **游戏内逐项验收清单**：
   - [ ] 初始默认服装：Body / Legs / Hair / 角 / 配件全部完整无缺失、无穿模、无纯黑贴图。
   - [ ] 打开 2D 交互菜单（`/` 或小键盘 `/`）：面板显示正常，鼠标点击切换服装/配件立即生效。
   - [ ] 切换脱衣/裸腿/胸型滑块：`s002.hlsl` 形态键实时生效且骨骼动画无拉丝/爆模。
   - [ ] 贴图与蕾丝边缘：`CustomShader028` 烘焙结果随服装切换实时刷新，蕾丝/透明镂空边缘无黑块/锯齿。
   - [ ] 性能与显存检查：切换 5–10 种服装状态后帧率稳定、无 `d3d12_log.txt` 持续报错、无显存泄漏。

---

## 4. 新会话开场建议提示词

新开对话后，你可以直接把这句话发给新会话：

> 请先阅读 [移植计划-Eldreda-NightVine-v4.2-DX12-档位1-20261220.md](file:///D:/ProjectBunny-Test/移植计划-Eldreda-NightVine-v4.2-DX12-档位1-20261220.md) 和 `port-dx12-mods` 技能。我已经按 Phase 0 开启了抓帧调试模式并重启进入 Eldreda 代理人界面，请开始通过 MCP 抓帧并按计划执行档位 1 移植。
