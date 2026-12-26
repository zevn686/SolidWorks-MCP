# 安装与操作

[返回首页](../README.md) · [版本与排错](Compatibility.md)

## 选择环境

从解压后的根目录运行。双击 Install.bat 可交互选择。也可在 PowerShell 中使用下列方式之一。

~~~powershell
.\scripts\install.ps1 -Year 2024
.\scripts\install.ps1 -InstallDir $swDir -Workspace $workDir
.\scripts\install.ps1 -Year 2024 -Templates $gbTemplates -Formats $gbFormats -Toolbox $toolboxDir
.\scripts\install.ps1 -Year 2024 -ProcessId $swProcessId
~~~

路径变量替换为本机的目录，进程号使用当前会话中所选实例的实际 PID。安装目录必须直接包含 SLDWORKS.exe。各选项可组合，只设置需要覆盖的项。带空格的路径用引号括起。重复安装会生成新的本机程序路径并更新 .local/mcp.json，工作区中的已有图纸会保留，重新安装时请再次提供自定义选项。

| 选项 | 用途 |
| --- | --- |
| `-Year` | 从检测到的安装版本中选择年份 |
| `-InstallDir` | 手动指定安装目录，优先于自动发现 |
| `-Workspace` | 本地可写的独立工作区，默认 .local/workspace |
| `-Templates` | 含 GB 零件、装配及工程图模板的目录 |
| `-Formats` | 含 GB 图纸格式的目录 |
| `-Toolbox` | 标准件库根目录或数据库所在语言目录 |
| `-ProcessId` | 多实例时锁定会话。进程重启后 PID 会改变 |
| `-Experimental` | 允许为候选年份尝试编译 |

## MCP

项目只使用 stdio。安装后使用本机生成的配置。仓库中的 [通用结构示例](../config/mcp.example.json) 只有占位符。支持直接指定命令和参数的客户端可将数组元素逐项填入，保留每个路径的完整内容。大型装配可将客户端超时调长。安装器不读取其他客户端的密钥或账户配置。

## 从零件到打包

1. 检查 `sw_status` 的版本、模板及图框状态。用 `sw_dimension_plan` 记录已知和待定尺寸。影响配合的尺寸先核实。
2. 分别将 [轴套](../examples/bushing.json) 和 [轴](../examples/shaft.json) 传给 `sw_build_part`，记下两个返回值 `artifact`。用 `sw_inspect_part` 回读实体和尺寸。
3. 用实际路径替换 [装配参数](../examples/assembly.json) 中的两处路径。依次用相同参数调用 `sw_plan_assembly`、`sw_build_assembly`。功能模式只固定基座，通过圆柱面同心和轴向定位保留转轴的旋转自由度。
4. 对保存后关闭的装配调用 `sw_inspect_assembly`。用原生实例名称指定驱动和跟踪对象，核对角度、位移及各采样位置的干涉。完整调用见 [真机测试](../tests/live.ps1)。
5. 将 [出图参数](../examples/drawing.json) 中的 model 换成轴套的真实路径，调用 `sw_build_drawing`。选用 `preview` 或 `pdf` 时传入布尔值 true。原生图纸与图片、PDF 分别检查。按模型实际范围布置视图，预留图框和标题栏。
6. 用 `sw_inspect_drawing` 重开确认 GB 标准、第一角投影、视图引用和尺寸。最后用 `sw_pack_design` 收集模型和依赖，再重开包内副本。分享模型时检查自定义属性、签名和外部引用。

## 数据存放

每次建模在工作区的 artifacts/cases 下建立独立目录。生成的参数 JSON、检查记录和模型都有可能含本机路径。保留本机 .local 目录的私密性。需要发布源码时只使用打包程序生成并核验过的源码 ZIP。不要将整个工作目录交给其他人。
