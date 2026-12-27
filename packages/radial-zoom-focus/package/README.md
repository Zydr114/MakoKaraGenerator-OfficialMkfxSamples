# 变焦推镜脉冲 (`mako.radial-zoom-focus`)

纯 SDK 2.6 `RGBA16F` 浮点光学变焦脉冲图效果：
- 使用 `ExtractBrightness` + `ZoomBlur`（居中 `[0.5, 0.5]`，`radiusPx: 40`）+ `ChromaticAberration`（`offsetPx: [10, 3]`）+ `Blur` 柔和光晕；
- 在 `line` 空间的 `RGBA16F` `RuntimeShader` 中结合 `mako.sweepAge` 与 `mako.sweepProgress`，于当前演唱前沿后方迸发外扩射线，同时保护字形核心锐利清晰；
- 末尾串联 `Emission` 节点输出高动态光辉，并在图与节点上严格声明 `expandPx` / `maxExpandPx` / `maxSampleOffsetPx` 防止射线裁切。
