# 摇镜高速快门 (`mako.kinetic-shutter-whip`)

专为 SDK 2.9 多采样快门运动模糊设计的横向摇镜快门效果：
- **入场高速甩镜**：基于 `load.RevealTimeUs` 以指数衰减高速切入画框并耦合水平切变（`Affine2` 行列式恒为 1），迅速定格为清晰锐利的可读正文；
- **音拍微震**：每个字起唱瞬间触发 140 ms 短促相机微震与轻微推近冲击；
- **反向甩镜退场**：进入 `ExitReplica` 后向反方向高速甩出画框；
- **高速速度线**：`EvaluateVisuals` 在高速度窗口沿行投影范围在文字后方绘制水平光学速度线（`DrawSegments` / `BehindText`）。
