# 流光织羽丝线（`mako.silken-light-threads`）

基于 SDK 2.10 `VisualLayer.BehindLine`（`visuals.ribbon`、`visuals.mesh2d`、`visuals.layers.extended`）的纯后景丝线氛围效果。

- 彻底剥离侵入式入退场与文字缩放接管，仅在每行文字正后方绘制多缕柔羽化正弦光丝并随行尾收拢。
- 通过 `DrawRibbon` 与羽化三角丝带网格实现主辅双色柔和流动感，100% 透明安全且可与任意入退场、唱字强调特效无冲突叠用。
