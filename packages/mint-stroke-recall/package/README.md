# 薄荷回笔真轮廓 (Mint Stroke Recall)

基于 SDK 2.10 `geometry.outline`（`frame.Shapes.TryGetOutline`）、`sweep.ink`（`frame.Sweep.Get`）与 `material.glyphSdf`（`mako.glyphDistance`）实现的薄荷青空心真轮廓出入场效果。

- **入场**：沿真实字形轮廓（含内孔）描出薄荷青空心笔画，随后渐变填白显影；局部 `BindGraph` 附带全画布 `fit` 变换防裁切。
- **演唱**：清透纯白底字配合薄荷至青薄荷 Oklch 渐变扫字。
- **退场**（`lineExit: 1100ms`）：先褪去内部填色保留空心轮廓，再逆向回笔擦除收束至完全透明。
