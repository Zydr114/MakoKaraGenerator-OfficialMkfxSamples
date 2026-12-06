# MakoKaraGenerator-OfficialMkfxSamples

> [!NOTE]
> 本仓库目前正在进行全面重构，将转型为 **MakoKaraGenerator 官方 MKFX 效果市场仓库**（面向浏览器的在线静态展示页 + 面向主程序 App 的静态市场索引与分发源）。

## 重构说明

- **开发者工具链与 Skill 已独立拆分**：`.mkfx` 编译检查、Vulkan 真机渲染验收、预览视频生成、确定性打包及 AI Agent 编写 Skill 均已迁至 [`MakoKaraGenerator-MkfxDevKit`](https://github.com/Zydr114/MakoKaraGenerator-MkfxDevKit)，本仓库不再维护独立脚本与验证器。
- **旧版示例包已临时归档**：原 31 个早期试验性示例源码暂存于 [`archive/legacy-packages/`](archive/legacy-packages/) 供重写阶段对照参考，旧版预打包 `.mkfx` 已清空；首批 8 个核心官方效果包将基于 `mkfx` 工具链全新重写并逐一完成人工验证。
- **新版市场站点技术选型**：采用纯 **Astro 7**（无 Starlight）静态站点 + 主程序同源 **Material Design 3**（`@material/material-color-utilities`，种子色 `#019BFE`）+ 轻量原生 TypeScript 交互，构建期结合 `mkfx inspect --json` 与 `mkfx preview` 同步产出展示网页与版本化静态 JSON 目录，供 `MakoKaraGenerator-App` 直接接入。

## 当前目录结构

```text
.
├── archive/
│   └── legacy-packages/   # 旧版 31 个示例包源码临时归档（待新版完成后清理）
├── LICENSE
└── README.md
```

## 相关仓库

- 主程序：[`Zydr114/MakoKaraGenerator-App`](https://github.com/Zydr114/MakoKaraGenerator-App)
- 开发者工具链与 Skill：[`Zydr114/MakoKaraGenerator-MkfxDevKit`](https://github.com/Zydr114/MakoKaraGenerator-MkfxDevKit)
- 官方文档站：[`Zydr114/MakoKaraGenerator-Page`](https://github.com/Zydr114/MakoKaraGenerator-Page)
