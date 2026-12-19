# 霜冻凝结（Frost Creep）

树枝状 Voronoi 冰霜结晶蔓延凝结与冰屑崩散出入场效果包：

- **入场**：双尺度冰晶枝蔓自左侧与边缘推进蔓延，冰青色明亮冻结锋面过后迅速化作清透锐利文字。
- **演唱中**：静止帧完全跳过着色器绑定（Δ0px 零损耗）。
- **退场**：霜纹先在笔画上绽开覆冰，随即碎裂为闪烁的微小冰片飘落淡出。
- **透明安全**：冰霜锋面与晶界反光严格受采样文字 Alpha 与紧凑描边掩码限制，不污染透明背景。

## 核心参数

- `enterEnabled`：是否启用霜冻凝结入场
- `enterDuration` / `exitDuration`：入场与退场时长
- `crystalScalePx`：冰晶细胞尺度（px）
- `frontierWidth`：冻结锋面光带宽度
- `shatterPx`：退场冰屑飘落位移（px）
- `glintStrength`：冰晶闪烁高光强度
- `frostColor`：冰霜青蓝色调
- `iceCoreColor`：冻结锋面高亮冰白
- `motionCurve`：过渡缓动曲线
