# 残影重影慢门 (`chrono-afterimage-echo`)

基于 SDK 2.8 `geometry.history`、`visuals.textSurface` 与 `visuals.mesh2d` 的慢门残影特效：
- 在 `Declare` 声明 `DeclareHistory(6, 36_000)`，建立 6 档 36ms 间隔的历史几何回溯窗口；
- 在 `Evaluate` 为入场、演唱脉冲与退场副本赋予流畅的动能横掠与上浮姿态；
- 在 `EvaluateVisuals` 读取 `frame.Geometry.SampleHistory(...)` 与 `frame.TextSurfaces.Get(..., TextSurfaceParts.All)`，在原字背后（`VisualLayer.BehindText`）绘制逐层衰减的青品双色色散残影网格，并在切镜或重载边界自动截断，防止跨句残影泄漏。
