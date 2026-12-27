# 棱镜狭缝摄影 (`mako.prism-slit-scan`)

基于 SDK 2.10 `RequestReplacement` 与 `Mesh.FragmentsPadded` 的狭缝扫描 / 卷帘棱镜摄影效果：
- 将每行文字沿水平方向切分为高密度纵向光学狭缝（默认 28 × 1，带 `paddingPx` 留边保留外发光与粗描边）；
- 与真实演唱播放头同步的局部卷帘波峰扫过狭缝，对波峰处狭缝施加纵向正弦起伏与横向呼吸压缩（保持安全非零缩放下限），未唱与已唱文字依然清晰锐利；
- 同步通过 `DrawMesh2D` + `TextSurface` 在 `VisualLayer.BehindText` 绘制青色与品红色棱镜色散侧影条纹。
