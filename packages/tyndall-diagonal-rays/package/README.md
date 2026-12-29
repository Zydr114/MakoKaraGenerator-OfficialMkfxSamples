# 丁达尔斜射微光（`mako.tyndall-diagonal-rays`）

基于 SDK 2.10 `RGBA16F` 浮点图（`graph.surface.float`、`graph.nodes.v2`、`graph.space.local`、`shader.stdlib.v1`）的体积光束后处理特效。

- 使用 `ExtractBrightness`、`Blur`、`DirectionalBlur` 与 `Bloom` 构建柔化光源，再在 `RuntimeShader` 中沿着可调入射角反向步进采样并叠加垂直光柱条纹，形成从斜上方穿透歌词笔画间隙投下的丁达尔体积光束。
- 严格保留字芯清晰度（`GlyphCoverage` 核心保护）与透明通道安全，不依赖背景媒体，可与任意入退场及材质自由叠用。
