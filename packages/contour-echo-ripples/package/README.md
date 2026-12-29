# 真轮廓等高线波纹 (True Contour Echo Ripples)

利用 SDK 2.10 `geometry.outline`（`TryGetOutline`）与 `sweep.ink`（`GetInkSpans`）测算真实字形轮廓长度与扫字交点密度，经 `AppendGraph` 动态驱动 `RGBA16F` 距离场着色器向字外空间辐射多层同心等高线波纹，字芯完全清晰无遮挡。
