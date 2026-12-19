# 分歧地平线·入退场（DivergenceHorizonChoreo）

专为双人合唱曲目『divergence ―ゆめみるふたり―』设计的入场、演唱律动与退场编排效果包。

## 特性
- 独占 `token.affine`、`token.opacity`、`line.exit`，不覆盖填充/描边/辉光/扫字，可与材质、粒子、图案绘制包无冲突叠加。
- 读取 SDK v2 演唱者元数据（`PerformerIds`、`IsChorus`、`SamePerformers`）：
  - 两位独唱者分别从左上与右下对角方向斜入、反向漂散退场；
  - 合唱行奇偶字对称合流进入、分向散开退场；
  - 未标注演唱者的工程自动按行序交替兜底，保留完整双边分歧节奏。
- 退场支持带安全行列式保护的 3D 菱折翻页（`ExitReplica` 900ms）。
