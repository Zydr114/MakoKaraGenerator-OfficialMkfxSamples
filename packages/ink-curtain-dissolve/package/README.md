# 烟墨卷帘消散 (`mako.ink-curtain-dissolve`)

基于 SDK 2.10 `graph.space.local`、`graph.params.dynamic`、`image.graph.weight` 与 `shader.stdlib.v1` 噪声库构建的混合水墨出入场效果：

- **化墨入场 / 烟散退场**：入场时按卷帘方向由分形墨纹凝聚显现，退场时沿噪波流场向上化作青烟墨锋柔和消散。
- **无裁切局部绑定**：控制器与 `ink-curtain` 后处理图协同动态传参，确保透明导出与多行交错显示边缘干净。
- **核心参数**：可调入场化墨时长、退场烟散时长、墨纹噪波密度、卷帘过渡柔度、烟雾上浮距离与烟墨锋芒色。
