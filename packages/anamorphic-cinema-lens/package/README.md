# 变形宽银幕镜头 (`anamorphic-cinema-lens`)

基于 SDK 2.6 `RGBA16F` 浮点管线（`graph.surface.float`、`graph.nodes.v2`、`graph.space.local`、`shader.stdlib.v1`）的宽银幕光学特效：
- 串联 `ExtractBrightness` -> 柔和预处理 `Blur` -> 双级水平 `DirectionalBlur`（`angleDeg: 0`）-> `ChromaticAberration` -> `Bloom` -> `Vignette`；
- 通过 `RuntimeShader` 将冷青镀膜与琥珀暖斑色散拉丝耀斑叠加到已唱高光区域，同时保护字形核心锐利清晰。
