# MCP 工具

[返回首页](../README.md) · [运行示例](Guide.md)

获取精确参数和枚举时，请让客户端读取 `tools/list` 的 inputSchema。请求参数使用 camelCase。长度、位置单位为 mm，角度为度。模型坐标、草图坐标和图纸坐标分别使用。

| 工具 | 主要用途 |
| --- | --- |
| sw_status | 读取运行版本、模板是否可用、GB 图框和可选库能力。省略活动文档名称及路径 |
| sw_dimension_plan | 保存尺寸依据和待核实项目 |
| sw_build_part | 顺序执行草图、实体或曲面特征，保存新零件 |
| sw_inspect_part | 回读模型包络、实体、圆柱直径、配置、特征和尺寸 |
| sw_plan_assembly | 离线推断组件角色、配合和运动关系 |
| sw_build_assembly | 根据同一规划生成装配体。默认新机械装配建议显式指定 Functional |
| sw_inspect_assembly | 检查配合、干涉、间隙及运动采样。运动需独立只读打开 |
| sw_build_drawing | 从工作区模型生成 GB 工程图和可选预览 |
| sw_inspect_drawing | 检查视图、关联尺寸、明细表、气泡和配置切换 |
| sw_checkpoint_drawing | 为明确指定的当前工程图另存副本，并返回已打开模型 |
| sw_pack_design | 复制装配、图纸、依赖和指定的 PDF，重绑副本引用并打包 |
| sw_toolbox_search | 查询本机已安装的标准、配置与可用规格，默认 GB |
| sw_toolbox_part | 从本机库复制并验证单个标准件，不改写母件 |
| sw_plan_fasteners | 按支承面、孔径和螺纹信息预览选型，并列出跳过原因 |
| sw_smart_fasteners | 创建带原生部件和配合的新装配体，复测连接与间隙 |
| sw_open_smart_fasteners | 打开当前工作区装配的交互面板，后续由用户操作 |

齿轮副只在一侧指定 meshWith。确认齿数、初始相位及转向。使用 motions.drive 和 track 同时测量基座、主动和从动件，检查 signedDeg、displacementMm、verified 与干涉记录。只有专门需要固定展示时才采用 Static。已有明确配合的脚本可采用 Manual。
