# Project Bunny DX12 Mod Manager 文档导航

本目录收录随仓库版本管理的所有**用户文档、架构设计、排障知识库、历史复盘交接、性能分析与基线语料数据**。

> [!NOTE]
> `mod-porting/`、`performance/`、`infra/` 中的部分历史交接与实机复盘记录保留了当时的本机实验路径（如 `D:\ProjectBunny-Test\PendingMods`、`elev_build.ps1` 等），仅用于还原取证背景；仓库内的跨文档引用均已改为相对路径，克隆到任意路径均可正常阅读。

---

## 一、面向玩家（使用说明）

- [使用说明文档（简体中文）](USER_GUIDE.md)
- [User Guide (English)](USER_GUIDE.en.md)
- `screenshots/` — `README.md` 引用的界面与实机效果图

---

## 二、核心架构与转换器开发（根目录主文档）

- [CONVERTER_PIPELINE.md](CONVERTER_PIPELINE.md) — 转换器管线总览与排障速查
- [CONVERTER_V3_VS_V4.md](CONVERTER_V3_VS_V4.md) — V3 与 V4 技术路线对比
- [CONVERTER_V4_ARCHITECTURE.md](CONVERTER_V4_ARCHITECTURE.md) — Converter V4 图编译器主架构设计（原工作区影子摘要已合并去重）
- [CONVERTER_V4_PURE_IR_ARCHITECTURE_PLAN.md](CONVERTER_V4_PURE_IR_ARCHITECTURE_PLAN.md) — 纯 IR 架构规划
- [CONVERTER_V4_PURE_IR_RETROSPECTIVE.md](CONVERTER_V4_PURE_IR_RETROSPECTIVE.md) — 纯 IR 重构中期复盘
- [CONVERTER_V4_2_5_OVERHAUL_SUMMARY.md](CONVERTER_V4_2_5_OVERHAUL_SUMMARY.md) — v2.4.0 → v2.5.0 重构与百套 Mod 验收总结
- [CONVERTER_V4_MULTI_PART_SKELETON_ASSEMBLY_PLAN.md](CONVERTER_V4_MULTI_PART_SKELETON_ASSEMBLY_PLAN.md) — 多部件骨架组装方案
- [CONVERTER_V4_POSTSKIN_AND_SAVERESTORE_PLAN.md](CONVERTER_V4_POSTSKIN_AND_SAVERESTORE_PLAN.md) — PostSkin 与 Save/Restore 方案
- [CONVERTER_V4_PROGRESS.md](CONVERTER_V4_PROGRESS.md) — V4 实施进展记录
- [CONVERTER_V4_RETROSPECTIVE.md](CONVERTER_V4_RETROSPECTIVE.md) — V4 阶段复盘
- [MOD_FIX_KNOWLEDGE_BASE.md](MOD_FIX_KNOWLEDGE_BASE.md) — **实机排障与通用修复知识库（KB-001 ~ KB-055）**
- [DX12_SHEER_STOCKINGS_DEBUG_RETROSPECTIVE.md](DX12_SHEER_STOCKINGS_DEBUG_RETROSPECTIVE.md) — 大世界透纱黑丝排查复盘
- [DX12_REMAINING_GAPS_AND_XXMI_FORK_ANALYSIS.md](DX12_REMAINING_GAPS_AND_XXMI_FORK_ANALYSIS.md) — DX12 剩余缺口与 XXMI Fork 对比分析
- [FINGERPRINT_ARCHITECTURE_AND_FINGERPRINT_FREE_FEASIBILITY.md](FINGERPRINT_ARCHITECTURE_AND_FINGERPRINT_FREE_FEASIBILITY.md) — 角色指纹架构与免指纹可行性分析
- [RABBITFX_PIPELINE_PLAN.md](RABBITFX_PIPELINE_PLAN.md) — RabbitFX 管线规划
- [ZZMI_PARITY_ROADMAP.md](ZZMI_PARITY_ROADMAP.md) — ZZMI 功能对齐路线图

---

## 三、Mod 移植复盘、交接与语料基线（`mod-porting/`）

- [交接文档-DX11转DX12移植.md](mod-porting/交接文档-DX11转DX12移植.md)
- [交接报告-DX12移植-挽昼与蕾米埃尔.md](mod-porting/交接报告-DX12移植-挽昼与蕾米埃尔.md)
- [进度报告-DX12原生2.0与V4图编译器实施进展-20261221.md](mod-porting/进度报告-DX12原生2.0与V4图编译器实施进展-20261221.md)
- [复盘-ConverterV4图编译器实机联调与通用改动总结-20261221.md](mod-porting/复盘-ConverterV4图编译器实机联调与通用改动总结-20261221.md)
- [复盘-ConverterV4实机联调-mod8全量排查与核心修复-20261225.md](mod-porting/复盘-ConverterV4实机联调-mod8全量排查与核心修复-20261225.md)
- [复盘-Eldreda-NightVine-v4.2-DX12移植与转换器踩坑经验-20261220.md](mod-porting/复盘-Eldreda-NightVine-v4.2-DX12移植与转换器踩坑经验-20261220.md)
- [移植计划-Eldreda-NightVine-v4.2-DX12-档位1-20261220.md](mod-porting/移植计划-Eldreda-NightVine-v4.2-DX12-档位1-20261220.md)
- [复盘-DX12通用反虚化与隐藏UID适配经验-20261222.md](mod-porting/复盘-DX12通用反虚化与隐藏UID适配经验-20261222.md)
- [复盘与规划-DX12静态UI贴图Mod运行时打通与V4自动转换设计-20261222.md](mod-porting/复盘与规划-DX12静态UI贴图Mod运行时打通与V4自动转换设计-20261222.md)
- [排查记录与架构笔记-DX12动态UI贴图运行时链路与取证日志方案-20261222.md](mod-porting/排查记录与架构笔记-DX12动态UI贴图运行时链路与取证日志方案-20261222.md)
- `benchmarks/` — 语料审计基线 JSON：
  - [corpus-audit-v4-baseline-20261220.json](mod-porting/benchmarks/corpus-audit-v4-baseline-20261220.json)
  - [corpus-compare-v3-v4-20261221.json](mod-porting/benchmarks/corpus-compare-v3-v4-20261221.json)

---

## 四、DX12 性能排查与分析（`performance/`）

- [DX12-占卜屋CPU单线程瓶颈根因与优化方案-20261219.md](performance/DX12-占卜屋CPU单线程瓶颈根因与优化方案-20261219.md)
- [交接报告-DX12占卜屋性能优化复盘与下一阶段架构方案-20261219.md](performance/交接报告-DX12占卜屋性能优化复盘与下一阶段架构方案-20261219.md)
- [交接报告-ProjectBunny-DX12性能排查.md](performance/交接报告-ProjectBunny-DX12性能排查.md)

---

## 五、分发更新与上游跟踪（`infra/`）

- [CNB_分发更新迁移交接文档.md](infra/CNB_分发更新迁移交接文档.md)
- [交接报告-ProjectBunny上游更新检查.md](infra/交接报告-ProjectBunny上游更新检查.md)
