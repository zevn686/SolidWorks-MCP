# SolidWorks MCP

**用本机 SOLIDWORKS 建立可编辑的零件、功能装配和关联工程图。** 通过 MCP stdio 提供 16 个工具。默认使用中国 GB 制图标准、毫米和第一角投影。

[English](README_EN.md) · [安装与使用](docs/Guide.md) · [工具清单](docs/Tools.md) · [版本与排错](docs/Compatibility.md)

## 💎 特别鸣谢赞助商 [归真AI代充平台](https://gzmyai.com/)

### 🚀 GPT、Gemini会员代充 · AI 订阅服务 · 一站式 AI 服务

**感谢 [归真 AI 服务平台](https://gzmyai.com/) 对本开源项目的大力支持！**

### 🔥 [**点击访问赞助商官网，了解 AI 代充服务 →**](https://gzmyai.com/)

### 🌐 官方网站：`https://gzmyai.com/`

---
## 开始使用

准备 Windows x64、[.NET 10 SDK x64](https://dotnet.microsoft.com/download/dotnet/10.0)、已安装并可运行的 SOLIDWORKS 桌面版及本机 GB 模板。使用支持本地 MCP stdio 的AI客户端。日常使用无需 Python、Git 或 Visual Studio。

1. 将源码完整解压到可写的本地文件夹。检查脚本内容后，双击 **Install.bat**。安装程序查找本机接口文件并编译。多版本并存时按提示选择。
2. 打开所选 SOLIDWORKS，关闭欢迎对话框，双击 **Check.bat**。检查连接、模板、图框和可选的 GB Toolbox。
3. 在AI客户端添加本地 stdio 服务。将安装生成的 **.local/mcp.json** 中的 `command` 和 `args` 填入对应字段。客户端支持 `mcpServers` 时也可合并其中的 `solidworks` 条目。保留其他已有服务。
4. 重新加载客户端，先调用 `sw_status`。之后可尝试下面的请求。

> 请用 SOLIDWORKS 创建一个轴套，外径 40 mm，内径 16 mm，长 18 mm。使用同心圆草图、直径尺寸和拉伸，保存并重开测量。再生成 GB A4 竖版工程图，标出内外径并复核尺寸关联。

默认工作区为 `.local/workspace`。生成的模型、图纸及参数保存在工作区的 `artifacts/cases` 子目录。换目录时请重新运行安装并更新客户端条目。工作区建议专用，卸载前先备份图纸。

## 支持范围

| 功能 | 使用方式 |
| --- | --- |
| 零件 | 草图和约束、拉伸、旋转、孔、镜像、阵列、曲面放样与加厚 |
| 装配 | 预览安装关系、建立配合、运动采样、间隙与干涉检查 |
| 工程图 | GB A4 竖版或 A3 横版、关联视图、标注、剖视、明细表、气泡 |
| 成套文件 | 复制依赖、重绑引用、打包 ZIP |
| 标准件 | 已验证的 2024 GB Toolbox 可选，库缺失时仍可普通建模 |

当前候选版以 SOLIDWORKS 2024 为验证基线。2022、2023、2025、2026 仅提供实验性本机编译入口。版本选择、成功编译与真机功能兼容分别验证。见 [兼容性说明](docs/Compatibility.md)。

## 数据边界

服务使用本机标准输入输出，不启动网络监听，不要求模型密钥。AI 客户端可接收工具参数、结果、文件路径及错误信息，其数据处理取决于客户端。请只向受信任的客户端开放专用工作区，并检查模型外部引用。程序从本机读取 SOLIDWORKS 接口和模板。源码包不包含这些第三方文件。

安装只在本目录创建本地配置和编译缓存，另可指定工作区。不会改写全局客户端配置。执行 `Uninstall.bat` 可移除本地连接配置，客户端条目需自行移除。保留工作区、图纸和缓存。

## 验证

- `Check.bat -Offline` 检查协议握手、工具清单和装配规划。
- `tests/offline.ps1` 检查输入边界及版本选择逻辑。
- `tests/live.ps1 -Preview -AlsoA3` 需要单独打开并且没有活动文档的 SOLIDWORKS。测试会创建示例模型、验证旋转副、生成两张图，并重开打包副本。
- `tests/environment.ps1` 在空闲实例中验证指定进程、缺失模板和无 Toolbox 情况。
- `scripts/package.ps1 -VerifyOnly` 核对发布白名单并扫描敏感内容。省略参数则在 `.local/dist` 生成经逐文件校验的源码 ZIP。脚本只做本地打包。

## 许可

本项目代码采用 [MIT](LICENSE)。使用者自行安装并授权 SOLIDWORKS。本项目为独立开发的自动化工具。示例用于验证接口，实际加工前请按任务复核尺寸、公差、材料和工艺。
