# 瞬态叠色高亮脉冲

基于 SDK 2.6 `AddMaterialLayer` + `SetLayerBlendMode`（`Screen` / `Add` / `SoftLight`）+ `SetLayerOpacity` 实现零冲突瞬态叠色强调：保留用户原本挂载的任意填充与渐变材质，仅在起唱瞬间叠加一层高亮流光染色并随演唱柔和衰减，联动克制微弹，入场前与 `ExitReplica` 零干扰透传。
