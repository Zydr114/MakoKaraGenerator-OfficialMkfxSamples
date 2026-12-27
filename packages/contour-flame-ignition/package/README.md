# 轮廓烈焰蔓延燃烧 (`mako.contour-flame-ignition`)

综合运用 SDK 2.10 `geometry.outline` 字形轮廓、`sweep.ink` 扫字墨迹探针、`material.layer.transient` 临时余烬材质层以及 `particles.sources.v2` / `particles.attachment` 粒子附着能力的燃系混合特效：

- **沿笔画精准起火**：根据真实字形外轮廓与扫字前缘位置点燃火舌与升腾火星，避免传统包围盒发射脱离笔画的漂浮感。
- **瞬态灼烧材质**：内置 `ember-tint` 熔岩余烬材质层，随演唱进度向字形内部渗透白金至赤红的灼热余烬渐变。
- **核心参数**：可调烈焰升腾高度、余烬灼烧强度、火焰与火星密度、焰心白金颜色与焰尖赤红颜色。
