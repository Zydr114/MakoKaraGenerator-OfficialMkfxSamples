# 菱阵点纹衬底（`mako.diamond-loom-backdrop`）

基于 SDK 2.10 `VisualLayer.BehindLine`（`visuals.polyline`、`visuals.instances`、`visuals.mesh2d`、`visuals.layers.extended`）的纯后景几何衬底效果。

- 使用 `DrawPolyline` 绘制菱形外框、`DrawMesh2D` 绘制半透明连锁菱阵与延伸导引线，并采用预建 `Mesh.Circle` + `DrawInstances` 在 `BehindLine` 层绘制两侧渐隐点阵。
- 100% 透明安全、不依赖背景媒体、不接管文字入退场或缩放，适合作为都市电子、流行或舞台字幕的静谧几何背景。
