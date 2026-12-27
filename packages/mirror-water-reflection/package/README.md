# 水镜倒影涟漪 (`mirror-water-reflection`)

基于 SDK 2.8 `visuals.textSurface`、`visuals.mesh2d` 与 `visuals.segments` 的实时水面倒影特效：
- 捕获每个可见行的 `TextSurface`（`TextSurfaceParts.All`），在基线正下方构建 36×18 细分 `Mesh2D`；
- 翻转 V 坐标形成真实倒影，结合透视张角、随深度渐强的多频正弦波涟漪扭曲与向下指数透明衰减；
- 透明输出完整保留字形内部镂空与透明通道，并在水岸线叠加微光闪烁线段。
