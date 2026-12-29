# 几何织线微环（`mako.geometric-weave-rings`）

基于 SDK 2.10 `VisualLayer.BehindLine`（`audio.rhythm`、`visuals.polyline`、`visuals.mesh2d`、`visuals.layers.extended`）的纯后景节拍几何织线特效。

- 彻底不接管文字本体入退场或字形变换，仅在文字正后方绘制同心几何细线环与五态织线构型（轨环、对分织线、框角、十字游标、双弧轮转）。
- 优先读取主音轨 `Audio.Rhythm.Beats()` 节拍事件，无音轨或静音片段自动回退至可调 `fallbackBpm`，100% 透明安全。
