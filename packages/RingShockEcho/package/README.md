# 震波重影（Ring Shock Echo）

结合 `IPureVisualEffect` 晚期矢量绘制与 `ImageGraph` + `SkSL` 双重径向放大字影的复合爆发特效。每个字起唱瞬间，字后迸发双层同心震波圆环、放射短射线与飞散微星火花，同时以字形真实中心向外扩张出两道半透明放大重影。

## 效果特点

- **双层同心震波环 & 微星火花**：使用零分配 `Segment` 与 `Dot` 结构体绘制在文字后方，不遮挡歌词锐度。
- **双重放大字形重影**：`Declare` 阶段通过 `SourceLayoutIndex.GetBaseAt` 预采样各字世界坐标中心，并预建量化 `GraphBindingValue` 查找表，实现以单字为中心的径向放大爆发。
- **冲击弹性缩放**：主字起唱带轻微放大回弹，使震波扩散与文字节拍浑然一体。
- **零分配 & 透明安全**：严格满足 `--strict` 零警告，SkSL 输出预乘 Alpha，全画布 `fit` 节点防止同行字符裁切。

## 主要参数

- `echoScale`：外层字形重影最大放大倍率
- `echoOpacity`：字形重影不透明度
- `ringRadiusPx`：震波环扩张最大半径（px）
- `ringThicknessPx`：震波主环线宽（px）
- `sparkCount`：每个起唱字迸发的微星火花数量
- `punchScale`：主字起唱冲击缩放峰值
- `pulseDuration`：震波与重影完整持续时长（μs）
- `primaryColor` / `secondaryColor`：内环青色与外环暖金双色配合
