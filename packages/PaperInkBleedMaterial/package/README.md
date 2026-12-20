# 宣纸洇墨（Paper Ink Bleed）

模拟浓墨在生宣纸上毛细印染的纯材质包（零 C#）。同时读取 `TargetRegionCoverage` 与 `GlyphCoverage` 距离场，将字形轮廓与描边区域自然雕蚀为**不规则宣纸纤维墨边、毛细微刺渗点、边缘积墨环（Coffee-ring）与半透明淡墨水晕**。

## 使用建议
- 推荐同时挂载到 `unsungFill`、`sungFill` 与 `stroke` 槽位：外圈描边会化作从字芯自然向外渗开的参差墨晕，彻底消除硬矢量边线。
- 亦可单独挂载到 `sungFill` 作为已唱墨色填充，或将 `inkColor`/`washColor` 改为黛青、朱砂、松烟等色彩适配深色舞台。

## 主要参数
- `inkColor`：浓墨主色
- `washColor`：外缘淡墨水晕色
- `bleedExtent`：洇染扩散范围（0–1）
- `edgeRoughness`：墨边不规则与毛刺程度（0–1）
- `fiberScale`：宣纸纤维纹理尺度（0.4–2.4）
- `poolRing`：边缘积墨环深浅（0–1）
- `waterHalo`：毛细水晕强度（0–1）
- `soakSpeed`：实时毛细呼吸速率（0–2）
