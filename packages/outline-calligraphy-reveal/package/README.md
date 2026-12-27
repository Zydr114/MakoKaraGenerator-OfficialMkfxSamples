# 轮廓循迹描摹显现 (`mako.outline-calligraphy-reveal`)

融合 SDK 2.10 `geometry.outline` 字形轮廓、`sweep.ink`、`material.glyphSdf` 局部图（`calligraphy-reveal-graph`）与 `particles.sources.v2` 的书法描摹混合特效：

- **真实轮廓循迹描入**：入场阶段沿字形真实外轮廓绘制流动光墨描边与炽亮笔锋游标，随后同步揭开文字本体。
- **笔锋流光粒子**：沿轮廓游走轨迹释放细腻附着光粒，退场阶段收笔淡出不留残影。
- **核心参数**：可调描摹入场时长、轮廓描线宽度、笔尖流光尺寸、扫字辉光半径、描摹光墨颜色与笔锋高光颜色。
