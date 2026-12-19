# AGENTS.md — 仓库开发与 MKFX 效果包上架指南

本仓库是 **MakoKaraGenerator 官方 MKFX 效果市场**（Astro 7 + Material Design 3 静态展示站 + 面向主程序 App 的 `/api/v1/` 静态只读市场源）。

---

## 1. 协作与提交规范

- **日常提交（维护者）**：在仓库中完成开发、修改并验证通过后，默认直接提交并推送到远端；提交信息使用一句简短的 `[类型]：做了什么`（例如 `[新增]：新增 xxx 官方核心效果包`、`[优化]：调整效果卡片预览交互`）。
- **外部 PR 贡献**：通过 Pull Request 提交的新效果包，提交时保持 `packages/<DirName>/market.json` 中 `"verified": false`，待维护者完成真机效果复核后再标记为 `true` 上架。
- **方案对齐优先**：编写新效果包前，若存在审美风格、动画节奏、参数取舍或技术架构分歧，先向维护者确认方案再编码。

---

## 2. 新增 / 重写 MKFX 效果包完整流程（结合 `mkfx` 工具链）

开发者工具链（`mkfx` 单文件 CLI）与 SDK v2 编写 Skill 独立维护于 [`MakoKaraGenerator-MkfxDevKit`](https://github.com/Zydr114/MakoKaraGenerator-MkfxDevKit)。

### 2.1 前置环境与 Skill 加载

1. **先读开发 Skill**：编写任何 SDK v2 效果包前，先阅读 `mkfx-v2-authoring` Skill（同级目录存在 `../MakoKaraGenerator-MkfxDevKit/skills/mkfx-v2-authoring/SKILL.md` 时直接读取；否则按 DevKit 仓库说明安装并拉取）。
2. **定位 `mkfx` CLI**：优先使用全局 `PATH` 中的 `mkfx`，或同级构建产物 `../MakoKaraGenerator-MkfxDevKit/release/linux-x64/mkfx`（`scripts/publish-package.mjs` 会自动按 `--mkfx` → `MKFX_BIN` → 同级 release 路径 → `PATH` 顺序探测）。
3. **首次环境体检**：
   ```bash
   mkfx doctor --json
   ```
   确认 `vulkanReady: true`、`scriptSdk.ready: true`、`embeddedFont.ready: true`。受限沙盒或 CI 环境可通过 `MKFX_CACHE_DIR=./.mkfx-cache` 隔离缓存。

### 2.2 严格隔离目录结构（硬性约束）

`mkfx` 对 `manifest.json` 所在目录执行严格文件闭包检查，任何未在 `manifest.json` 的 `files` 中声明的文件都会触发 `PackageFileUndeclared`。**每个效果包必须使用 `mkfx init` 默认生成的隔离目录结构**：

```text
packages/<DirName>/               # 例如 packages/UtopiaEmphasis/
├── package/                      # 【仅此目录打入 .mkfx】
│   ├── manifest.json             # 纯 SDK v2 清单，禁止混入市场字段
│   ├── README.md                 # 效果说明（会同步渲染在市场详情页）
│   ├── src/                      # C# 控制器脚本
│   ├── graphs/                   # ImageGraph（可选）
│   ├── shaders/                  # SkSL 着色器（可选）
│   └── assets/ & resources/      # SVG 等资源（可选）
├── verify.json                   # 外层：mkfx verify / preview 验收与预览配置
└── market.json                   # 外层：市场展示元数据（符合 schemas/market.schema.json）
```

> 切勿将 `market.json` 或 `verify.json` 放进 `package/` 目录内，也不要将 `manifest.json` 直接平铺到 `packages/<DirName>/` 根目录与 `market.json` 混放。
> `archive/legacy-packages/` 仅保存早期试验性代码供思路参考，所有新版核心效果包均须全新高质量编写。

### 2.3 初始化与 `market.json`

```bash
mkfx init packages/<DirName> \
  --template <controller|visual|graph|material|hybrid> \
  --id makokara.official.<slug> \
  --name "<中文名>"
```

在 `packages/<DirName>/market.json` 中填写市场展示元数据（字段规范见 `schemas/market.schema.json`），**开发与待审阶段必须保持 `"verified": false`**：

```json
{
  "slug": "<kebab-case-slug>",
  "packageId": "makokara.official.<slug>",
  "title": "<展示主标题>",
  "subtitle": "<英文副标题>",
  "summary": "<一句话亮点介绍>",
  "category": "controller",
  "tags": ["逐字强调", "透明安全"],
  "uses": ["emphasis"],
  "looks": ["scale", "bounce"],
  "author": { "name": "MakoKara Official" },
  "license": "MIT",
  "featured": true,
  "featuredOrder": 1,
  "verified": false,
  "transparentSafe": true,
  "recommendedFor": ["流行主歌", "副歌高潮"]
}
```

- `packageId` 必须与 `package/manifest.json` 完全一致；
- 技术元数据（`version`、`sdkVersion`、`shaderProfile`、`revision`、`archiveSha256`、`parameters`、`exports`、`requires`、`readme`）均由 `mkfx inspect --json` 自动提取，无需在 `market.json` 中重复填写。

### 2.4 编码与真机拼图自检

每次修改 `package/` 下源码或资源后执行：

```bash
mkfx refresh packages/<DirName>
mkfx check packages/<DirName> --compile --strict --json
mkfx verify packages/<DirName> --focus-sheet --json
```

- 完善 `packages/<DirName>/verify.json` 中的采样时间点 `timesMs`、背景（如 `dark-stage`）、Ruby/音频变体与 `preview` 时间段（参考 DevKit Skill 中的 `references/10-cli-and-verify-schema.md`）。
- **必须目视检查** `out/<DirName>/*-contact-sheet.png` 与 `*-focus-sheet.png`，确认普通背景与透明通道下无裁切、无支点偏移、无残影伪影，且分段/未分段 Ruby 行为自然。

### 2.5 生成发布产物并交由人工验收

自检通过后运行仓库内封装的发布脚本：

```bash
pnpm run publish:pkg <DirName>
# 若效果包适合在详情页提供深色/透明通道双视频切换，追加 --with-transparent：
pnpm run publish:pkg <DirName> --with-transparent
```

脚本会自动串联以下步骤，并将最终产物写入 `published/<slug>/`：
1. `mkfx verify --workshop --strict`（720 帧官方工坊严苛验收：360 普通 + 360 透明）
2. `mkfx pack --refresh --strict`（确定性打包与往返一致性校验，输出 `<slug>.mkfx`）
3. `mkfx inspect <slug>.mkfx --json`（剔除本机绝对路径后写入 `inspect.json`）
4. `mkfx preview --format webm --size 640x360 --fps 30`（输出 `preview.webm` 与 `cover.webp`，带 `--with-transparent` 时额外输出 `preview-transparent.webm`）

完成后，将 `out/<DirName>/*-focus-sheet.png`、`published/<slug>/cover.webp`、`published/<slug>/preview.webm` 以及参数列表汇报给维护者进行人工审阅与实机测试。

### 2.6 审核通过后正式上架

仅在维护者**明确确认验收通过**后：
1. 将 `packages/<DirName>/market.json` 的 `"verified"` 改为 `true`，并填写 `"verifiedAt": "YYYY-MM-DD"`；
2. 运行静态站点类型检查与构建验证：
   ```bash
   pnpm run check
   pnpm run build
   ```
3. 确认 `dist/api/v1/catalog.json`、`dist/api/v1/packages/<slug>.json` 与 `dist/effects/<slug>/index.html` 正常生成；
4. 提交源码 `packages/<DirName>/` 与验收产物 `published/<slug>/`（不要提交 `out/`、`dist/` 或 `public/files/`）。

---

## 3. 市场站点与静态 API 开发约定

- **技术栈**：纯 Astro 7（不引入 Starlight）+ 主程序同源 Material Design 3（`@material/material-color-utilities`，种子 `#019BFE`、`SchemeTonalSpot`，见 `src/theme/md3.ts`）+ 轻量原生 TypeScript 交互。
- **单一数据源**：`src/lib/catalog.ts` 聚合 `packages/*/market.json` 与 `published/*/inspect.json`，同时驱动网页与 `/api/v1/` 静态 JSON；`public/files/` 由 `scripts/sync-published-assets.mjs` 在 `dev`/`check`/`build` 前自动镜像生成，不入 Git。
- **路径与部署兼容**：所有站内链接与静态资源必须通过 `src/lib/paths.ts` 的 `withBase()` / `toAbsoluteUrl()` 生成，保证同时兼容 Cloudflare Pages 根路径（`/`）与 GitHub Pages 子路径（`/MakoKaraGenerator-OfficialMkfxSamples`）。
- **API v1 契约稳定性**：修改 `/api/v1/catalog.json` 或 `/api/v1/packages/<slug>.json` 字段时，需同步更新 `src/lib/types.ts`、`schemas/catalog-v1.schema.json` 与 `README.md`，避免破坏 `MakoKaraGenerator-App` 客户端兼容性。
- **必过校验**：修改站点代码或配置后，必须运行 `pnpm run check`、`pnpm run build`、`pnpm run test:market`（如涉及路径变更另测 `pnpm run build:gh-pages && pnpm run test:market`）确认零错误。
