# 轮廓扫字微震弹跳

基于 SDK 2.3 `frame.Shapes.TryGetOutline` 与 `frame.Sweep.Get(...).GetInkSpans(unit)` 实时探测扫字前沿与真实字形笔画的交集，在多笔画密集交点按笔画密度触发细腻笔触微震与轻盈上抬，字孔空白处自动静默，入场前与 `ExitReplica` 零干扰透传。
