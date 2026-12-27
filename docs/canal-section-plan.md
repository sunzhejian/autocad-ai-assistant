# 从测点 CSV 绘制渠道横断面

[返回首页](../README.md) · **简体中文** · [English](canal-section-plan.en.md)

## 试画带高埂的断面

示例中间有一道高埂。在同一水面高程下，左、右两侧各有一段水线。[下载测点 CSV](../examples/canal-section.csv) 或[直接使用绘图计划](../examples/canal-section.json)。打开 GitHub 文件页，点击 **Download raw file** 保存。

![水面高程 2.5 米。两段水线分别长 8 米和 4 米。](assets/canal-section.svg)

1. 新建空白毫米图。输入 `AIPLAN`，粘贴 `canal-section.json` 的完整路径。公开安装包 v1.6.4 也能运行此计划。
2. 若已安装 v1.6.12 或更新版本和 Python 3，在另一张空白毫米图中输入 `AICANALSECTION`，选取 `canal-section.csv`，水面高程输入 `2.5`。
3. 两种方式都应生成 1 条含 7 个顶点的开放多段线和 2 条水平线。用 `DIST` 核对长度，按 `U` 可一次撤销本批图元。

| 水线 | 起止横距 | 模型空间端点，单位 mm | 模型长度 |
| --- | --- | --- | --- |
| 左侧 | 1–9 m | (1000, 2500) → (9000, 2500) | 8,000 mm |
| 右侧 | 11–15 m | (11000, 2500) → (15000, 2500) | 4,000 mm |

横距 10 m 处的高程为 3.5 m，比水面高 1 m。相邻测点间按直线插值，水面分别在 9 m 和 11 m 处与两侧坡面相交。横距 9–11 m 之间留空。蓝色区域、圆点和读数只用于讲解，示例文件使用模拟数据。

## 换成自己的测点

在 AutoCAD 2024 中使用 v1.6.12 或更新版本，点击“AI 制图”选项卡上的“导入渠道断面”，或输入 `AICANALSECTION`。选择 UTF-8 测点 CSV，然后输入同一高程基准下的水位（米）。直接回车只画断面。插件会生成一条开放多段线，并在有正水深的横距区间内画原生水平线。一批导入可用 `U` 撤销。

使用空图或毫米制图形。已有图元且单位为米、英寸或未定义时，命令会在读取 CSV 前提示检查单位。文件对话框关闭时可直接输入文件路径。安装包自带转换脚本，需要本机 Python 3（建议 3.9 或更新），仅用标准库，多个解释器可用 `CADAI_PYTHON` 指定 python.exe。整个导入在本地完成。

准备 UTF-8 CSV（可带 BOM），两列的单位均为米。下面的四点示例只有一条水线，便于手动验算。

    station_m,elevation_m
    0,3
    2,1
    5,1
    7,3

第一列是沿横断面的累计距离，应严格递增。第二列是按原高程基准记录的地形高程。允许负数。程序按原顺序和实际比例作图。

将四点示例保存为 `survey.csv`，在仓库根目录运行以下命令即可生成可复用的计划。

    python tools/canal_section_plan.py survey.csv --output section.json --water-level-m 2

在 AutoCAD 2024 的空白毫米图里执行 `AIPLAN`，粘贴 `section.json` 的完整路径并回车。计划按米声明源坐标，插件本地换算为毫米。断面用开放多段线表示；给定水位时，只画与地形线性插值后有正水深的水平线段。示例水面从横距 1 m 到 6 m；不向测量范围外推，遇到高于水面的地形会断开。不加水位参数就只画断面，已有输出文件不会被覆盖。

这里只把测点画成剖面，并以给定高程叠加水面。它不会计算流量、水深分布或设计洪水位，也不能证明资料准确或低洼区实际与主槽连通。

## 从仓库复现七点示例

在仓库根目录运行，输出文件名应与已有文件不同。

```powershell
python tools/canal_section_plan.py examples/canal-section.csv --water-level-m 2.5 --output my-canal.json
python -m unittest discover -s tests -p test_canal_section_plan.py -v
```
