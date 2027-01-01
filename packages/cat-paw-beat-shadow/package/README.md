# 猫爪背后虚影 · Cat Paw Beat Shadow

面向 **MakoKaraGenerator SDK 2.10.0**（`sdk.api.2.10.r1`）创作的软萌节奏装饰控制器：

- **纯背后层绘制**：通过 `VisualLayer.BehindText`（`OverlayLayer.BehindText`）与 `DrawAttachedVector` 将猫爪印精确锚定在每个字词的正背后，绝不遮挡前景字幕笔画。
- **柔雾半透明肉垫**：矢量猫爪采用径向柔雾渐变构建 1 枚圆润掌心肉垫与 4 枚扇形小肉趾，自然呈现柔和虚影质感，普通背景与透明通道下均无硬边黑块。
- **起唱按压与节拍共振**：起唱瞬间按压微弹并略微偏向左/右随机小倾角，随后缓缓扩散消散；支持仅起唱或叠加 `Audio.Rhythm` / `BeatClock` 强拍触发二次轻盈爪印。
