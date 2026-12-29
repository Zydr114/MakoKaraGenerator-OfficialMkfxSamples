# 唱字切片错位脉冲 (Chromatic Slice Pulse)

仅在每个音节起唱瞬间的 120~200ms 内对当前字元申请 `RequestReplacement`，通过 `Mesh.FragmentsPadded` 横向切分为 4~8 条带留边水平切片并施加确定性短促错位抖动与迅速合拢；静止时段保持零接管。
