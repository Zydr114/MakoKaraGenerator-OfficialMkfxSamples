# 棱晶碎合（Prism Shard）

Voronoi 多边形棱镜玻璃碎片出入场过渡效果包：

- **入场**：碎片沿行中心周围带旋转与位移飞入，切面边缘闪现冷白高光与 RGB 棱镜色散，锁定后还原为锐利原字。
- **演唱中**：静止帧完全跳过着色器绑定（Δ0px 零损耗）。
- **退场**：逐碎片错峰沿径向爆裂飞散并旋转分离，伴随色散光边衰减消散。
- **透明安全**：高光与色散严格受原文字 Alpha 遮罩约束，绝不污染透明背景。

## 核心参数

- `enterEnabled`：是否启用棱晶飞入入场
- `enterDuration` / `exitDuration`：入场与退场时长
- `shardSizePx`：Voronoi 玻璃碎片尺寸（px）
- `scatterPx`：碎片位移扩散幅度（px）
- `dispersionPx`：切面 RGB 色散偏移量（px）
- `edgeGlint`：切面高光锋利强度
- `prismColor`：棱镜边锋高光色
- `motionCurve`：过渡缓动曲线
