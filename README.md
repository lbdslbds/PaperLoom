# PaperLoom · 论文翻译

[![Windows portable](https://github.com/lbdslbds/PaperLoom/actions/workflows/portable.yml/badge.svg)](https://github.com/lbdslbds/PaperLoom/actions/workflows/portable.yml)
[![Engine integration](https://github.com/lbdslbds/PaperLoom/actions/workflows/engine.yml/badge.svg)](https://github.com/lbdslbds/PaperLoom/actions/workflows/engine.yml)

在一个 Windows 窗口中并行翻译多篇 PDF，生成双语对照、纯译文或两种版本。支持文件多选、拖放、逐篇取消和重试。再次启动会回到原窗口并提示“应用已在运行”。

**[下载 Windows x64 便携版](https://github.com/lbdslbds/PaperLoom/releases/latest/download/PaperLoom-win-x64.zip)** · [版本说明与 SHA-256](https://github.com/lbdslbds/PaperLoom/releases/latest)

![PaperLoom 论文翻译主窗口，左侧为文档队列，右侧可选择语言、输出格式和保存目录](docs/home.png)

## 首次使用

1. 完整解压 ZIP，保留所有子目录，运行 `PaperLoom.exe`。便携版随附 WinUI 所需的运行文件。无需另装 .NET。
2. 打开 **设置 → 翻译引擎 → 下载并安装**。应用按需下载独立的 Python 环境、BabelDOC、版面模型和字体。首次安装需要联网，建议预留 4 GB 磁盘空间。模型或字体下载中断时，可点击 **下载资源** 重试。
3. 在 **AI 模型** 中填写 OpenAI 兼容接口的基础地址、模型名称和 API 密钥。地址示例为 `https://api.example.com/v1`，应用会补上 `/chat/completions`。本机服务可使用 `http://127.0.0.1:端口/v1`。如果本机服务无需认证，可在密钥栏填写占位值。
4. 可选用 **测试连接** 发送一条简短请求，服务商可能计费。点击 **保存设置**。
5. 拖入 PDF 或点击 **添加 PDF**，选择翻译语言、输出内容和保存位置，点击 **开始翻译**。完成后可逐篇打开结果目录。

<details>
<summary>查看引擎安装、模型与并行数设置截图</summary>

![PaperLoom 设置窗口](docs/settings.png)

</details>

## 并行任务与文件

- 默认同时翻译 2 篇，可在设置中选择 1–4 篇。其余文档排队等待。运行期间添加的论文需再次点击开始翻译。
- 接口频率按单篇计算。并行数为 2、每篇每秒 2 次时，合计约为每秒 4 次。遇到接口限流或内存不足时，可调低这两个值。
- 新任务使用启动时的设置，后续修改不会切换正在运行的任务所使用的模型。关闭窗口前会提示取消未完成任务。
- 默认在各自原文件旁创建独立的结果目录。同名论文互不覆盖。移除任务或清除已完成记录会保留原文与译文。队列仅保留到本次退出。

## 数据与网络

| 项目 | 处理方式 |
| --- | --- |
| 便携包 | 不包含 BabelDOC、Python、uv、模型、API 密钥或个人配置。首次启动不会自动安装引擎。 |
| 引擎 | 在设置中操作后从 PyPI 获取 uv 并核对 SHA-256，由 uv 管理独立环境。安装位置为 `%LOCALAPPDATA%\PaperLoom\engine`，不更改系统 PATH。 |
| 配置 | 保存至 `%LOCALAPPDATA%\PaperLoom\settings.json`。密钥通过 Windows DPAPI 按当前用户加密，翻译时通过子进程标准输入传入。更换服务地址需要重新填写密钥。 |
| 翻译内容 | BabelDOC 在本地处理 PDF 版面，将提取的文字发送至用户配置的模型服务。请先确认论文允许发送给该服务。 |
| 缓存 | BabelDOC 可能在 `%USERPROFILE%\.cache\babeldoc` 保存字体、模型、原文片段和翻译缓存。其他使用 BabelDOC 的软件也可能共享此目录。 |

## 构建与验证

[Windows portable](https://github.com/lbdslbds/PaperLoom/actions/workflows/portable.yml) 使用 GitHub Actions 的 Windows x64 环境，按 `global.json` 选择 .NET 11 SDK。工作流运行核心测试、发布 WinUI 3 Native AOT 程序、检查 ZIP 文件清单、计算校验值，并连续启动两次验证单实例行为。可在 Actions 页面手动运行。

[Engine integration](https://github.com/lbdslbds/PaperLoom/actions/workflows/engine.yml) 在另一个临时环境安装引擎，生成两篇样例 PDF，连接仅监听本机的模拟服务并验证输出。测试不需要用户密钥，也不会把测试引擎加入发布文件。

WinUI 依赖使用稳定版本，由 Dependabot 定期检查。独立引擎使用 [BabelDOC 0.8.2](https://pypi.org/project/babeldoc/0.8.2/) 和 [uv 0.14.0](https://pypi.org/project/uv/0.14.0/)，Python 选择上游支持的 3.14 系列，配套包由 uv 解析为兼容的稳定版本。引擎和相关资源遵循[上游项目](https://github.com/funstory-ai/BabelDOC)各自的许可。
