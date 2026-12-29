# 字心缩放虚影脉冲 (Echo Pulse Double)

起唱瞬间通过 `AppendTransform3D` 对词元施加轻微 2.5D 深度微仰与缩放弹跳，同时在 `BehindText` 层通过预声明多槽位 `echo-0..7` 调用 `DrawTextSurface` 绘制 1~3 层沿字心径向放大渐隐的真实文字表面虚影，完整保留字孔、渐变、描边与阴影。
