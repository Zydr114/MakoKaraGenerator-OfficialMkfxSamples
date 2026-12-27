# 激光蚀刻轮廓擦显（`mako.laser-etch-contour`）

基于 SDK 2.10 `geometry.outline`、`sweep.ink`、`particles.sources.v2`（`EmitterSource.GlyphOutline()` 与 `EmitterSource.SweepInk()`）、`VisualLayer.Foreground`（`visuals.layers.extended`）与晚期画布绘制的科幻激光轮廓蚀刻特效。

- 在 `Evaluate` 阶段结合字形真实轮廓与扫字墨迹区段驱动逐字冷却霓虹外轮廓辉光，并在 `ExitReplica` 阶段由深红解构光束逐字擦除归零。
- 在 `EvaluateVisuals` 阶段读取 `GlyphOutline` / `SweepInk` 自定义粒子定位真实笔画交点，从每行上方悬停的光学激光头精准发射多层聚焦激光束，击中轮廓燃起高能焦点与弹道熔融火花。
