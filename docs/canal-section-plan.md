# 渠道横断面：测点 CSV 转 CAD 计划

用本地 Python 把同一条渠道或河道横断面的实测点转成 AutoCAD AI 助手可加载的计划。工具不调用模型或网络，不修改 CSV，也不自动操作 CAD。脚本目前在源码仓库中，不在安装包内。

准备 UTF-8 CSV（可带 BOM），两列都是米。以下全是演示数据，不是真实测量：

    station_m,elevation_m
    0,3
    2,1
    5,1
    7,3

第一列是沿横断面的累计距离，不是地图东坐标或经纬度；测点坐标必须按顺序严格递增。第二列是保留原高程基准的高程，不是水深。允许负数，不做断面夸大或自动改正点位。

在仓库根目录运行：

    python tools/canal_section_plan.py survey.csv --output section.json --water-level-m 2

在 AutoCAD 2024 的空白毫米制图形里执行 AIPLAN，选择 section.json。计划按米声明源坐标，插件本地换算为毫米。断面用开放多段线表示；给定水位时，只画与地形线性插值后有正水深的水平线段。示例水面从横距 1 m 到 6 m；不向测量范围外推，遇到高于水面的地形会断开。不加水位参数就只画断面，已有输出文件不会被覆盖。

这里只把测点画成剖面，并以给定高程叠加水面。它不会计算流量、水深分布或设计洪水位，也不能证明资料准确或低洼区实际与主槽连通。

离线回归：

    python -m unittest discover -s tests -p test_canal_section_plan.py -v
