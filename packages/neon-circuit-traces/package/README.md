# 赛博电路走线 (`mako.neon-circuit-traces`)

基于 SDK 2.10 `visuals.segments`、`visuals.ribbon`、`visuals.instances` 与 `visuals.layers.extended` 打造的电路板走线背景与前景光效：

- **PCB 折线与焊盘过孔**：根据歌词行几何自动生成 45°/90° 折角电路走线及圆环过孔焊盘，避免遮挡文字可读性。
- **数据光脉穿梭**：亮色数据脉冲沿走线随演唱进度高速巡游，行尾同步渐隐断电退场。
- **核心参数**：可调走线延伸长度、走线线宽、脉冲行进倍率、电路走线主色、数据脉冲亮色与焊盘过孔半径。
