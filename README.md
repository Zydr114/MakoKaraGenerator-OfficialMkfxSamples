# MakoKaraGenerator-OfficialMkfxSamples

**MakoKaraGenerator 官方 MKFX 效果市场仓库**：同时提供面向浏览器的**在线静态展示站**（Astro 7 + 主程序同源 Material Design 3）与面向桌面客户端 `MakoKaraGenerator-App` 的**静态只读市场 API**（`/api/v1/catalog.json`）。

> [!NOTE]
> 市场基础骨架与静态 API 契约已搭建完成；首批 8 个官方核心效果包将基于 [`MakoKaraGenerator-MkfxDevKit`](https://github.com/Zydr114/MakoKaraGenerator-MkfxDevKit) 逐一全新重写并通过人工验收后陆续上架。旧版 31 个早期示例源码暂存于 [`archive/legacy-packages/`](archive/legacy-packages/) 供重写对照。

---

## 仓库结构

```text
.
├── data/                          # 受控词表与策划选集（taxonomy.json、collections.json）
├── packages/<PackageDir>/         # 官方效果包源码（package/、market.json、verify.json）
├── published/<slug>/              # 本地 mkfx 真机验收后产出的可分发产物
│   ├── <slug>.mkfx                # 确定性打包归档
│   ├── inspect.json               # mkfx inspect --json 导出的技术元数据
│   ├── cover.webp                 # 静态封面图
│   ├── preview.webm               # 循环预览视频（深色舞台）
│   └── preview-transparent.webm   # 可选透明通道循环预览视频
├── schemas/
│   ├── market.schema.json         # packages/<Dir>/market.json 规范
│   ├── taxonomy.schema.json       # data/taxonomy.json 规范
│   ├── collections.schema.json    # data/collections.json 规范
│   └── catalog-v1.schema.json     # /api/v1/catalog.json 响应契约
├── scripts/
│   ├── publish-package.mjs        # 封装本地 mkfx CLI 的一键验收/打包/预览导出脚本
│   ├── sync-published-assets.mjs  # 构建前同步已验收产物至 public/files/
│   └── verify-market.mjs          # 校验词表、选集、检索回归样本与构建产物
├── tests/fixtures/
│   └── query-cases.json           # 与主程序共享的检索与筛选回归样本
├── src/                           # Astro 7 + MD3 静态站点与 /api/v1/ 端点源码
├── public/                        # 站点静态图标与 Cloudflare Pages CORS 头（_headers）
└── archive/legacy-packages/       # 旧版示例临时归档（待首批核心包完成后移除）
```

---

## 本地开发与构建

需要 Node.js 22+ 与 pnpm：

```bash
pnpm install
pnpm run dev            # 本地启动静态展示站（自动同步 published/ 产物）
pnpm run check          # Astro + TypeScript 严格类型检查
pnpm run build          # 默认构建（根路径 /，适用于 Cloudflare Pages 与自定义域名）
pnpm run build:gh-pages # 按 GitHub Pages 项目子路径构建
pnpm run test:market    # 校验词表、选集、检索回归样本与 dist 最终产物
```

### 多站点部署

- **Cloudflare Pages**：直接运行 `pnpm run build`，输出目录为 `dist`；按需配置环境变量 `SITE_URL=https://<你的域名>`（默认 `BASE_PATH=/`），[`public/_headers`](public/_headers) 会自动为 `/api/v1/*` 与 `/files/*` 附加 CORS 响应头。
- **GitHub Pages**：推送至 `main` 时由 [`.github/workflows/deploy-github-pages.yml`](.github/workflows/deploy-github-pages.yml) 自动构建部署，可通过仓库 Variables `GH_PAGES_SITE_URL` / `GH_PAGES_BASE_PATH` 覆写域名与路径。

---

## 新效果包上架流程

开发者工具链（`mkfx` CLI）与 AI Agent Skill 由 [`MakoKaraGenerator-MkfxDevKit`](https://github.com/Zydr114/MakoKaraGenerator-MkfxDevKit) 独立维护。向本市场新增效果包的标准流程如下：

1. 在 `packages/<PackageDir>/` 下编写效果包源码，并补充符合 [`schemas/market.schema.json`](schemas/market.schema.json) 的 `market.json`（初期可将 `"verified": false`）。
2. 运行本地发布流水线（自动执行 `mkfx verify --workshop --strict`、`mkfx pack --refresh --strict`、`mkfx inspect --json`、`mkfx preview`）：
   ```bash
   pnpm run publish:pkg <PackageDir>
   # 若需同时生成透明通道预览视频：
   pnpm run publish:pkg <PackageDir> --with-transparent
   ```
3. 人工检查 `published/<slug>/cover.webp` 与 `preview.webm` 并在主程序中验证效果满意后，将 `packages/<PackageDir>/market.json` 的 `"verified"` 设为 `true` 并填写 `verifiedAt`。
4. 运行 `pnpm run check && pnpm run build`，确认首页卡片、详情页与 `dist/api/v1/catalog.json` 正常生成后提交推送。

---

## App 市场接入契约（API v1）

静态站每次构建都会基于同一份数据源产出以下只读 JSON 接口（完整 Schema 见 [`schemas/catalog-v1.schema.json`](schemas/catalog-v1.schema.json)）：

| 端点 | 用途 |
| --- | --- |
| `GET /api/v1/catalog.json` | 官方市场总索引：含市场元信息、分类定义、可选增量 `taxonomy` / `collections`、所有已验收包的摘要（含 `uses` / `looks`）、预览媒体 URL、`.mkfx` 下载地址与 `archive.sha256` 校验值 |
| `GET /api/v1/packages/<slug>.json` | 单包完整详情：除摘要字段外，额外包含完整 `parameters`、`exports`、`emitters`、`files` 与 `readmeMarkdown` |

### SDK 和必需能力

SDK 2.10.x 中使用增量 API（例如 `BeatClock` 或 `SectionMap<T>`）的效果包，在 `package/manifest.json` 顶层的 `requires` 中加入 `sdk.api.2.10.r1`，同时保留实际绘制所需的能力。只用原有 API 的旧包无需追加标记。该标记表示最低 API 要求，不能替代输出授权。

发布脚本与站点构建会核对源码清单、`mkfx inspect <归档> --json` 的顶层 `requires` 和归档 SHA-256。市场摘要与详情按检查结果原样保留每项必需能力，未知名称也会保留。详情页在下载前提示 SDK API 要求，最终兼容性由 App 校验。无需修改 `market.json` 或静态 API v1 字段。

### 维护词表与策划选集

- **受控词表**：[`data/taxonomy.json`](data/taxonomy.json) 按 `uses`（创作用途）与 `looks`（视觉特征）分组，以稳定英文 ID 为键，维护中文展示名 `label` 与搜索别名 `aliases`。改名保留 ID，禁止别名歧义。
- **主题选集**：[`data/collections.json`](data/collections.json) 为有序数组，每组含 `id`、`title`、`summary`、`slugs`（首项为初始预览成员，仅引用已验收上架包）。
- **包标注**：每个官方已上架包在 `packages/<Dir>/market.json` 中填写 `uses`（至少 1 项，首项为主用途）、`looks` 与显式布尔值 `transparentSafe`。修改后运行 `pnpm run build && pnpm run test:market` 验证。

### 预留深链协议（`makokara://`）

网页端详情页预留「在 App 中安装」按钮，唤起如下自定义协议：

```text
makokara://market/install?catalog=<encodedCatalogUrl>&packageId=<encodedPackageId>&slug=<encodedSlug>
```

App 端注册该协议后，可根据 `catalog` 参数拉取权威索引、比对 `archive.sha256` 并安全完成下载导入。

---

## 相关仓库

- 主程序：[`Zydr114/MakoKaraGenerator-App`](https://github.com/Zydr114/MakoKaraGenerator-App)
- 开发者工具链与 Skill：[`Zydr114/MakoKaraGenerator-MkfxDevKit`](https://github.com/Zydr114/MakoKaraGenerator-MkfxDevKit)
- 官方文档站：[`Zydr114/MakoKaraGenerator-Page`](https://github.com/Zydr114/MakoKaraGenerator-Page)

---

## 致谢

本仓库中部分特效包在设计或实现上参考了以下作品与开发者的创意及部分代码，特此致谢：

- [Bilibili 视频 BV1cp4y187Hv](https://www.bilibili.com/video/BV1cp4y187Hv/)
- [`Xuan-cc`](https://github.com/Xuan-cc)
