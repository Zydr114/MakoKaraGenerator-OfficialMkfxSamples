# 笔画弧光强调

结合 SDK 2.3 `frame.Shapes.TryGetOutline`、`sweep.TryAge` 与 `EmitterSource.SweepInk` 截取扫字笔尖附近弧段，在 `VisualLayer.BetweenStrokeAndFill` 绘制紧贴真实笔画行进的矢量弧光并伴随底字轻盈微浮，绝不向字外扩散同心波纹，入场前与 `ExitReplica` 零干扰透传。
