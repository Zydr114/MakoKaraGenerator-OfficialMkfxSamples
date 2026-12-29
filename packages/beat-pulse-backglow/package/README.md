# 拍点节奏底辉（`mako.beat-pulse-backglow`）

基于 SDK 2.10 `VisualLayer.BehindLine`（`audio.spectrum`、`audio.rhythm`、`visuals.mesh2d`、`visuals.layers.extended`）的音频律动衬底辉光特效。

- 实时读取主音轨低频能量（`Audio.Mix.Band`）与节拍事件（`Audio.Rhythm.Beats`），在歌词正后方生成平滑径向渐隐的低饱和椭圆底辉。
- 无音轨或静音片段自动平滑切换为基于 `fallbackBpm` 的确定性律动呼吸，100% 透明安全且不侵入文字本体。
