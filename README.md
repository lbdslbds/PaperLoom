# PaperLoom · 论文翻译

[![Windows portable](https://github.com/lbdslbds/PaperLoom/actions/workflows/portable.yml/badge.svg)](https://github.com/lbdslbds/PaperLoom/actions/workflows/portable.yml)
[![Engine integration](https://github.com/lbdslbds/PaperLoom/actions/workflows/engine.yml/badge.svg)](https://github.com/lbdslbds/PaperLoom/actions/workflows/engine.yml)

在一个 Windows 窗口中并行翻译多篇 PDF，生成双语对照、纯译文或两种版本。支持文件多选、拖放、逐篇取消和重试。再次启动会回到原窗口并提示“应用已在运行”。

**[下载 Windows x64 便携版](https://github.com/lbdslbds/PaperLoom/releases/latest/download/PaperLoom-win-x64.zip)** · [版本说明与 SHA-256](https://github.com/lbdslbds/PaperLoom/releases/latest)

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/home-dark.png">
  <img src="docs/home.png" alt="PaperLoom 论文翻译主窗口，左侧为文档队列，右侧可选择语言、输出格式和保存目录">
</picture>

## 首次使用

1. 完整解压 ZIP，保留所有子目录，运行 `PaperLoom.exe`。便携版随附 WinUI 所需的运行文件。无需另装 .NET。
2. 打开 **设置 → 翻译设置 → 翻译引擎 → 下载并安装**。应用按需下载独立的 Python 环境、BabelDOC、版面模型和字体。首次安装需要联网，建议预留 4 GB 磁盘空间。模型或字体下载中断时，可点击 **下载资源** 重试。
3. 在 **AI 模型** 中填写 OpenAI 兼容接口的基础地址、模型名称和 API 密钥。地址示例为 `https://api.example.com/v1`，应用会补上 `/chat/completions`。本机服务可使用 `http://127.0.0.1:端口/v1`。如果本机服务无需认证，可在密钥栏填写占位值。
4. 设置 **全局每秒最大请求数 (QPS)**，可用 **测试连接** 发送一条简短请求，服务商可能计费。点击 **保存设置**。
5. 拖入 PDF 或点击 **添加 PDF**，选择翻译语言、输出内容和保存位置，点击 **开始翻译**。完成后可逐篇打开结果目录。

## 应用主题

在 **设置** 右上方的 **应用主题** 中选择 **跟随系统**、**浅色** 或 **深色**。选择后立即预览，点击 **保存设置** 即可记住选择。直接返回翻译队列会恢复上次保存的主题。首次使用和从旧版升级时默认跟随 Windows 的应用模式。

<details>
<summary>查看深色模式下的翻译队列、翻译设置、术语提取和内存保护</summary>

![PaperLoom 深色模式下的翻译队列](docs/home-dark.png)

![PaperLoom 设置窗口](docs/settings.png)

![PaperLoom 本地术语提取与共享术语表设置](docs/terms.png)

![PaperLoom 内存保护设置与启动所需余量](docs/memory.png)

</details>

## 本地术语提取

默认由正文模型提取术语。可在 **设置 → 术语提取** 中使用 Intel NPU 运行 [MiniCPM5-2B INT4](https://huggingface.co/OpenVINO/MiniCPM5-2B-int4-gq-ov)。首次启动和升级均不会自动下载模型。

1. 点击 **下载并验证**。应用在独立环境中准备 [OpenVINO GenAI 2026.5.1.0](https://github.com/openvinotoolkit/openvino.genai/releases/tag/2026.5.1.0)，检查 Intel NPU 后从[魔搭镜像](https://modelscope.cn/models/OpenVINO/MiniCPM5-2B-int4-gq-ov)下载约 1.58 GB 的文件。建议另预留 4 GB 磁盘空间。下载中断后可重试，已完成的文件会先校验。
2. 应用逐个核对文件大小和 SHA-256，再在 NPU 上提取一段样例的术语。首次编译可能需要几分钟。若验证时内存不足，文件会保留，内存恢复后点击 **重新验证** 即可。验证完成后开启 **使用本地 NPU 提取术语**，点击 **保存设置**。
3. 所有并行论文共享一个模型实例。术语提取独立排队，不计入接口 QPS。首次加载前默认额外预留 4 GiB，任务全部结束后释放模型。若 NPU 不可用，请检查 Intel 驱动或手动关闭本地提取。应用不会自动把本地提取请求改发到云端。

**数据范围**　正文和匹配的术语仍会发送至你配置的翻译服务。术语模型、运行环境和编译缓存保存在 `%LOCALAPPDATA%\PaperLoom\npu`。模型文件与 OpenVINO 环境不进入 Release。模型遵守[发布方许可](https://huggingface.co/openbmb/MiniCPM5-2B)。

### 编辑、保存与复用

- 在主页选择源语言和目标语言，再打开 **术语提取 → 编辑术语表**。每行填写一对，例如 `gradient descent = 梯度下降`。可增删或修改译名，点击 **保存术语表** 写入本机。翻译中暂时不能编辑。
- 勾选 **保存并复用同一语言方向的术语** 并保存设置后，论文启动时读取当前词表，任务完成后合并新词。已有译名优先保留，正在翻译的其他论文会继续使用启动时的版本。词表按语言方向存放在 `%LOCALAPPDATA%\PaperLoom\glossaries`，请复核机器生成的专业译名。
- 勾选 CSV 导出后，可在各篇论文的译文目录中查看 `*.glossary.csv`。导出与跨论文复用可以分别启用。

## 全局限速与自动排队

- **全局上限**。新安装默认 4 QPS，可填写 1–1000 的整数。设置为 10 时，所有论文的正文翻译、远程术语提取、重试和连接测试在任意连续一秒内合计最多发起 10 次模型请求。主页显示最近一秒的用量和排队篇数。模型服务另设的每分钟或 Token 配额仍然适用。
- **自动并行**。取消了固定篇数上限。有剩余额度时，系统逐篇启动引擎，两次扩容之间至少观察 3 秒。调低 QPS 会立即限制后续请求，已经发出的请求会继续完成。额度用满时，新论文留在队列中，不中断已启动的论文。
- **内存保护**。Windows 可用物理内存和可提交余量都达到阈值后，队列才会启动新论文。内存不足时自动等待，恢复后继续。可以在 **设置 → 内存保护** 中调整。
- **接口限流**。遇到 HTTP 429，所有任务共同等待服务端指定的 `Retry-After`。若服务端未给出有效等待时间，应用从 2 秒开始指数退避，最长 60 秒。恢复后会暂时降低请求速率，连续 30 秒没有再次限流后恢复设置值。
- **从 v0.1 升级**。自动沿用已安装的引擎和同一 Windows 用户的模型配置。旧设置按「并行篇数 × 每篇每秒请求数」换算为全局上限。保存新的 QPS 对当前队列立即生效。

## 内存保护

首次使用和从旧版升级时，三项均为 **自动**。取消任意一项的勾选即可填写正整数，单位为 MiB（1024 MiB = 1 GiB）。其他项仍按各自的设置计算。

| 预留项 | 自动值 | 计入时机 |
| --- | --- | --- |
| 系统预留 | 物理内存的 12.5%，最低 768 MiB，最高 4096 MiB | 每次检查都计入一次 |
| 单篇论文预留 | 768 MiB | 新论文和最近 10 秒内启动且仍在运行的每篇论文各计一次 |
| NPU 模型预留 | 4096 MiB | 安装验证或加载 MiniCPM5-2B 时计入，模型已加载后不重复计算 |

设置页会显示当前内存余量，并预览没有其他论文正在启动时的三种需求。单独启动论文需要系统和单篇论文两项，单独加载模型需要系统和模型两项，同时启动论文与模型需要三项之和。这些数值用于启动前检查，复杂 PDF 的实际占用可能更高。调低预留会增加内存不足的风险。

点击 **保存设置** 后，排队中的论文会按新阈值重新检查，已运行的论文继续翻译。勾选某一项的 **自动** 可以单独恢复，点击 **恢复默认值** 可以将三项全部恢复为自动。恢复后也需保存，其他设置不变。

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

[Engine integration](https://github.com/lbdslbds/PaperLoom/actions/workflows/engine.yml) 使用 Native AOT 测试程序临时安装 BabelDOC，并行翻译两篇自动生成的 PDF。测试用模拟的 NPU 和正文服务检查本地队列、术语复用、CSV 导出和四份输出中的译文。正文服务主动返回一次 HTTP 429，以检查重试等待时间和合计请求速率。测试无需用户密钥，测试引擎不会进入发布包。

发布时，在 `main` 上手动运行 [Publish portable release](https://github.com/lbdslbds/PaperLoom/actions/workflows/release.yml)。它会检查同一次提交的两条工作流均已成功，下载 Windows 构建产物并复核 SHA-256，再按项目版本号和 `docs/releases/v版本号.md` 中的说明发布便携包与校验文件。

WinUI 依赖使用稳定版本，由 Dependabot 定期检查。独立引擎使用 [BabelDOC 0.8.2](https://pypi.org/project/babeldoc/0.8.2/) 和 [uv 0.14.0](https://pypi.org/project/uv/0.14.0/)，Python 选择上游支持的 3.14 系列，配套包由 uv 解析为兼容的稳定版本。引擎和相关资源遵循[上游项目](https://github.com/funstory-ai/BabelDOC)各自的许可。
