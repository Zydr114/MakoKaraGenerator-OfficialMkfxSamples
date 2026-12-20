# 星尘瞬凝（Particle Condense）

高爆发星光粒子出入场过渡效果包（`controller` + `IPureVisualEffect` + SkSL `ImageGraph` + SVG 耀斑图集）。

## 动效节奏
1. **入场前段（粒子云涌现蓄力）**：行显现时字形先保持隐身，在整行位置瞬间涌现数百至上千颗冰青白与暖金星光微粒，围绕各字区域闪烁躁动、缓缓蓄力。
2. **瞬间凝结（Snap Condensation）**：进入凝结窗口后，所有粒子以陡峭四次方曲线拖曳光丝瞬间向心坍缩，同步触发 SkSL 微粒点阵闭合、磁吸定格缩放与十字星光耀斑，瞬间凝结成清晰锐利的完整字形。
3. **退场（完全镜像碎散）**：进入 `ExitReplica` 瞬间亮起碎裂闪光，完整字形在百毫秒内瓦解为漫天粒子爆发迸散至行区域周围，随后减速悬浮并如星尘般渐隐熄灭。

## 主要参数
- `enterDuration` / `exitDuration`：入场与退场总时长
- `gatherRatio`：入场前段粒子蓄力悬浮时长占比（越大则最后凝结越迅猛）
- `particlesPerChar`：单字生成的星尘粒子数量（30–240）
- `cloudSpreadPx`：粒子云散布半径
- `primaryColor` / `accentColor`：主辅星光双色（默认冰青白 + 暖金）
- `flareIntensity` / `streakStrength`：瞬凝耀斑强度与高速光丝强度
