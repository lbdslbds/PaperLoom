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
4. 设置 **全局每秒最大请求数 (QPS)**，可用 **测试连接** 发送一条简短请求，服务商可能计费。点击 **保存设置**。
5. 拖入 PDF 或点击 **添加 PDF**，选择翻译语言、输出内容和保存位置，点击 **开始翻译**。完成后可逐篇打开结果目录。

<details>
<summary>查看引擎安装、模型与全局限速设置截图</summary>

![PaperLoom 设置窗口](docs/settings.png)

</details>

## 全局限速与自动排队

- **全局上限**。新安装默认 4 QPS，可填写 1–1000 的整数。设置为 10 时，所有论文、术语提取、重试和连接测试在任意连续一秒内合计最多发起 10 次模型请求。主页显示最近一秒的用量和排队篇数。模型服务另设的每分钟或 Token 配额仍然适用。
- **自动并行**。取消了固定篇数上限。有剩余额度时，系统逐篇启动引擎，两次扩容之间至少观察 3 秒。调低 QPS 会立即限制后续请求，已经发出的请求会继续完成。额度用满时，新论文留在队列中，不中断已启动的论文。
- **内存保护**。启动前检查 Windows 可用物理内存和可提交内存，给系统预留约八分之一物理内存（最低 768 MiB，最高 4 GiB）。为新任务和最近 10 秒内启动的每个引擎各预留 768 MiB。内存紧张时暂停启动新任务，恢复后自动继续。这是启动前的估计，单个复杂 PDF 仍可能使用更多内存。
- **接口限流**。遇到 HTTP 429，所有任务共同等待服务端指定的 `Retry-After`。若服务端未给出有效等待时间，应用从 2 秒开始指数退避，最长 60 秒。恢复后会暂时降低请求速率，连续 30 秒没有再次限流后恢复设置值。
- **从 v0.1 升级**。自动沿用已安装的引擎和同一 Windows 用户的模型配置。旧设置按「并行篇数 × 每篇每秒请求数」换算为全局上限。保存新的 QPS 对当前队列立即生效。

## 任务与文件

- 运行期间可以继续添加文档。再次点击 **开始翻译** 将新文档排入同一队列。模型和输出选项在入队时确定，后续修改不会切换已入队任务所用的模型。关闭窗口前会提示取消未完成任务。
- 默认在各自原文件旁创建独立的结果目录。同名论文互不覆盖。移除任务或清除已完成记录会保留原文与译文。队列仅保留到本次退出。

## 数据与网络

| 项目 | 处理方式 |
| --- | --- |
| 便携包 | 不包含 BabelDOC、Python、uv、模型、API 密钥或个人配置。首次启动不会自动安装引擎。 |
| 引擎 | 在设置中操作后从 PyPI 获取 uv 并核对 SHA-256，由 uv 管理独立环境。安装位置为 `%LOCALAPPDATA%\PaperLoom\engine`，不更改系统 PATH。 |
| 配置 | 保存至 `%LOCALAPPDATA%\PaperLoom\settings.json`。密钥通过 Windows DPAPI 按当前用户加密。更换服务地址需要重新填写密钥。 |
| 本机转发 | 仅在任务运行时监听 `127.0.0.1` 的动态端口。每篇论文使用单独的临时令牌，任务结束后失效。应用统一向模型服务发起请求，真实密钥留在应用内。 |
| 翻译内容 | BabelDOC 在本地处理 PDF 版面，将提取的文字发送至用户配置的模型服务。请先确认论文允许发送给该服务。 |
| 缓存 | BabelDOC 可能在 `%USERPROFILE%\.cache\babeldoc` 保存字体、模型、原文片段和翻译缓存。其他使用 BabelDOC 的软件也可能共享此目录。 |

## 构建与验证

[Windows portable](https://github.com/lbdslbds/PaperLoom/actions/workflows/portable.yml) 使用 GitHub Actions 的 Windows x64 环境，按 `global.json` 选择 .NET 11 SDK。工作流运行核心测试、发布 WinUI 3 Native AOT 程序、检查 ZIP 文件清单、计算校验值，并连续启动两次验证单实例行为。可在 Actions 页面手动运行。

[Engine integration](https://github.com/lbdslbds/PaperLoom/actions/workflows/engine.yml) 使用 Native AOT 测试程序在临时环境安装引擎，并行翻译两篇自动生成的 PDF。本机模拟服务主动返回一次 HTTP 429，测试程序检查等待时间、合计请求速率和四份输出中的译文。测试无需用户密钥，测试引擎不会进入发布包。

发布时，在 `main` 上手动运行 [Publish portable release](https://github.com/lbdslbds/PaperLoom/actions/workflows/release.yml)。它会检查同一次提交的两条工作流均已成功，下载 Windows 构建产物并复核 SHA-256，再按项目版本号和 `docs/releases/v版本号.md` 中的说明发布便携包与校验文件。

WinUI 依赖使用稳定版本，由 Dependabot 定期检查。独立引擎使用 [BabelDOC 0.8.2](https://pypi.org/project/babeldoc/0.8.2/) 和 [uv 0.14.0](https://pypi.org/project/uv/0.14.0/)，Python 选择上游支持的 3.14 系列，配套包由 uv 解析为兼容的稳定版本。引擎和相关资源遵循[上游项目](https://github.com/funstory-ai/BabelDOC)各自的许可。
