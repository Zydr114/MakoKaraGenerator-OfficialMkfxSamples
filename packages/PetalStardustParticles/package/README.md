# 花瓣与星屑·双态粒子（DivergenceDualParticles）

为『divergence ―ゆめみるふたり―』打造的双形态 SVG 图集粒子系统与流光拖尾效果包。

## 特性
- **双 SVG 图集资源**（`mako-svg-static-1`，显式 `gradientUnits="objectBoundingBox"`，64/128 双档 mipmap）：
  - `sakura-petal`：透光樱花花瓣（柔缓飘落与摇曳）
  - `prism-shard`：切面镂空菱晶（轻盈上扬与闪烁）
- **演唱者分色 API 联动**：按 `SourceOrder % 2` 切换主喷形态与物理轨迹，合唱行（`IsChorus`）同时混喷花瓣与菱晶，全部使用白底透明精灵 + 演唱者色动态染色。
- **零分配流光尾迹**：播放头连续发射粒子并基于 `Segment` 结构体绘制渐细流光尾迹，全部图层位于字形背后（`OverlayLayer.BehindText`）不遮挡歌词，通过 `mkfx check --compile --strict` 零警告。
