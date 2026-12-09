# 横向拉丝动态模糊 (`makokara.official.horizontal-stretch-blur`)

逐字横向拉伸、纵向压扁并叠加 1D 水平方向动态模糊的入场与退场效果包。支持 `lineExit`（`ExitReplica`）同位交叉接替：上一行左起逐字压扁拉丝淡出的同时，下一行在原位同步展开清晰入场。

## 导出组件

- `horizontal-stretch-blur`（`controller`）：完整的逐字横向压扁拉伸 + 水平动态模糊进退场控制器。
- `horizontal-blur`（`graph`）：可独立复用的字族 1D 横向动态模糊图像图。
