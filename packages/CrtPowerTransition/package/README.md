# 显像启闭（CRT Power）

经典复古 CRT 显像管电视开关机出入场效果包：

- **精准逐行中心**：在 `Declare` 阶段通过 `source.Indexes.Layout.GetBaseAt` 读取每行真实包围盒中心，确保每行始终精确向**自身中心**启闭。
- **两段式启闭**：
  - 入场：荧光核心点迅速拉展为炽热水平光束，随后纵向弹开并伴随扫描线闪烁与 RGB 收敛还原为清晰文字。
  - 退场：先纵向压扁为高亮荧光横线，再横向收束成即将熄灭的中心亮点并归零隐藏。
- **防裁切架构**：几何水平/纵向收束由 `Affine2` 执行（零裁切、零越界），扫描线、RGB 色差汇聚与荧光爆闪由 SkSL 着色器叠加（透明安全）。
- **演唱中**：静止帧完全跳过着色器与变换（Δ0px 零损耗）。

## 核心参数

- `enterEnabled`：是否启用开机展开入场
- `enterDuration` / `exitDuration`：入场与退场时长
- `phosphorColor`：荧光束辉光色调
- `scanlineStrength`：扫描线暗纹强度
- `rgbSplitPx`：RGB 水平汇聚色差（px）
- `beamGlow`：压缩光束辉光增益
- `motionCurve`：过渡缓动曲线
