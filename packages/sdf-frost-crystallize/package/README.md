# 字形距离场冰霜凝结（`mako.sdf-frost-crystallize`）

基于 SDK 2.10 `RGBA16F` 浮点图、`material.glyphSdf`（`mako.glyphDistance` / `mako.glyphNormal`）、`line` 局部坐标与 `sweep.ink` 的字形距离场结晶特效。

- 随演唱扫字前沿掠过笔画，沿着真实字形外轮廓（`0 .. +frostReachPx`）凝结出带 3D 晶棱高光的 Voronoi 冰晶与霜刺。
- 外围冰霜严格受 `TargetColor.a` 调制，淡出或未显现字形不会产生透明残留。
- 配合 `Bloom` 与 `Emission` 浮点节点呈现冷冽晶莹高光，同时保持字心锐利清晰。
