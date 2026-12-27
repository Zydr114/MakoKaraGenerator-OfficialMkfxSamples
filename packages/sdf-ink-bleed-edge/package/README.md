# 轮廓水墨晕染渗透（`mako.sdf-ink-bleed-edge`）

基于 SDK 2.10 `RGBA16F` 浮点图、`Blur` 扩散节点、`material.glyphSdf` 与 `shader.stdlib.v1`（`fbm`、`curlNoise`、`rgbToOklch`、`oklchToRgb`）的宣纸水墨渗透效果。

- 在 `lineLocal` 空间对 `mako.glyphDistance` 施加多八度 `fbm` + `curlNoise` 宣纸纤维扰动，受 `mako.sweepAge` 与 `TargetColor.a` 双重门控。
- 演唱波前抵达笔画时湿墨向外渗透并形成真实的宣纸积墨水线，随后微干收束，兼顾深底（`midnight-silk`）与亮底（`washi`）的极佳可读性。
