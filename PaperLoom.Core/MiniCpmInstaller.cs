using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace PaperLoom.Core;

public sealed class MiniCpmInstaller(string root, MemoryGuard? memoryGuard = null)
{
    internal MemoryGuard Memory { get; } = memoryGuard ?? new();
    public const string Runtime = "2026.5.1.0";
    internal const string Revision = "88bb70805ff03fd3e7d35128903b8859ff87682d";
    internal const string Mirror = "https://modelscope.cn/models/OpenVINO/MiniCPM5-2B-int4-gq-ov/resolve/" + Revision + "/";
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    { Timeout = Timeout.InfiniteTimeSpan };
    private readonly EngineInstaller _engine = new(root);
    private readonly string _runtime = Path.Combine(root, "npu", "ov-" + Runtime);
    public string Model { get; } = Path.Combine(root, "npu", "models", "MiniCPM5-2B-" + Revision[..8]);
    public string Python => Path.Combine(_runtime, "Scripts", "python.exe");
    private string Ready => Path.Combine(_runtime, Revision + ".ready");
    public bool Installed => File.Exists(Python) && File.Exists(Ready) && Downloaded;
    public bool Downloaded => Files.All(f =>
        new FileInfo(Path.Combine(Model, f.Name)) is { Exists: true } file && file.Length == f.Size);

    // OpenVINO/MiniCPM5-2B-int4-gq-ov, upstream f609cd6cdc040f08fcc0860ec23897b7b6a9f495.
    // Never accept an executable, download code from the model repository, or trust a remote checksum.
    internal static readonly (string Name, long Size, string Hash)[] Files =
    [
        ("config.json", 748, "763b99d3556ae669d0fd871e43bdc2c484c5797b756d9d2d78d7b2bfdb67d37b"),
        ("generation_config.json", 214, "7ef9f1e7b35662e4c8d343cc8aaf2e8907001248659c47b129e42c2066032828"),
        ("openvino_config.json", 518, "e5d4d153dce8e04febe437971df4fd3fb69a65fac200720f5afd032caf89f81a"),
        ("chat_template.jinja", 9060, "cc945752db555d60949b16989df4ccfeb52a313d6b4b5c5229dd786e2e9fcf1c"),
        ("tokenizer_config.json", 435, "b89503c3e5070c6b6d33daf2e20cb4a5c88537c1670d9b7e0cfb4506a61448a9"),
        ("tokenizer.json", 9894271, "3e065a558a034185fe299917b398685c1facd0169a9eea1e629eb30c171fed81"),
        ("openvino_detokenizer.xml", 17804, "641bb0c08d85c9551c6f6a5601028be8703cfeb69380c805478da21e1eb194f5"),
        ("openvino_detokenizer.bin", 1913996, "013bc70782900d1f27b064e3752270def60a0f034149e990e0f9f0af9dc61202"),
        ("openvino_tokenizer.xml", 36296, "8885d4930e3c4b80ee353e766f3ae24b7aadc37e5fe3dd8ba5a0c7a478eb16c4"),
        ("openvino_tokenizer.bin", 4876421, "5f1242e02d067430271ecfc830e4500883439604427332b1262a99abd7fb598b"),
        ("openvino_model.xml", 3467469, "152ea42920107072a43344a7c57832d064ff78d8135c1ed2360461cd7d43a126"),
        ("openvino_model.bin", 1558124128, "f79f49dfd190b1ac46051501942c8b674d172b7095e0d5e6963d8b10f9df8d6f")
    ];

    public async Task InstallAsync(IProgress<string> progress, CancellationToken token)
    {
        bool prepared = File.Exists(Python) && File.Exists(Path.Combine(_runtime, ".runtime-ok"));
        if (!prepared)
            await _engine.PrepareEnvironmentAsync(_runtime, "openvino-genai==" + Runtime, progress, token).ConfigureAwait(false);
        progress.Report("正在检测 OpenVINO 和 Intel NPU");
        if (await ChildProcess.RunAsync(Python, _runtime, ["-I", "-X", "utf8", "-c",
            "import openvino, openvino_genai, sys; sys.exit(0 if 'NPU' in openvino.Core().available_devices else 1)"],
            token).ConfigureAwait(false) != 0)
        {
            File.Delete(Path.Combine(_runtime, ".runtime-ok"));
            throw new IOException("未检测到可用的 Intel NPU，请检查驱动和 OpenVINO 环境。");
        }
        await File.WriteAllTextAsync(Path.Combine(_runtime, ".runtime-ok"), Runtime, token).ConfigureAwait(false);
        Directory.CreateDirectory(Model);
        var total = Files.Sum(x => x.Size);
        long done = 0;
        foreach (var (name, size, hash) in Files)
        {
            await FetchAsync(Http, Path.Combine(Model, name), size, hash, bytes =>
                progress.Report($"魔搭镜像 · {(done + bytes) / 1e6:0} / {total / 1e6:0} MB · {name}"), token).ConfigureAwait(false);
            done += size;
        }
        var memory = Memory.Read();
        if (!memory.CanLoadModel())
            throw new IOException("模型已下载并校验。" + memory.ModelMemoryMessage + "内存恢复后点击「重新验证」，无需重复下载。");
        progress.Report("正在验证 MiniCPM5-2B 的 NPU 推理，首次编译可能需要几分钟");
        await using var worker = new NpuWorker(this);
        await worker.StartAsync(token).ConfigureAwait(false);
        var sample = await worker.ExtractAsync("A neural network uses gradient descent.", "zh", token).ConfigureAwait(false);
        if (sample == "[]") throw new IOException("模型未能提取测试术语，请重新验证。");
        await File.WriteAllTextAsync(Ready, Revision, token).ConfigureAwait(false);
    }

    private static async Task<bool> MatchesAsync(string path, long size, string hash, CancellationToken token)
    {
        if (!File.Exists(path) || new FileInfo(path).Length != size) return false;
        await using var stream = File.OpenRead(path);
        var actual = await SHA256.HashDataAsync(stream, token).ConfigureAwait(false);
        return Convert.ToHexString(actual).Equals(hash, StringComparison.OrdinalIgnoreCase);
    }

    internal static async Task FetchAsync(HttpClient client, string path, long size, string hash,
        Action<long> report, CancellationToken token)
    {
        if (await MatchesAsync(path, size, hash, token).ConfigureAwait(false)) return;
        string part = path + ".part";
        long offset = File.Exists(part) ? new FileInfo(part).Length : 0;
        if (offset >= size) offset = 0;
        var url = new Uri(Mirror + Path.GetFileName(path));
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(token);
        try
        {
            for (int redirect = 0; redirect <= 6; redirect++)
            {
                if (url.Scheme != "https" || !url.IsDefaultPort || url.UserInfo != "" ||
                    !(url.Host == "modelscope.cn" || url.Host.EndsWith(".modelscope.cn", StringComparison.OrdinalIgnoreCase)))
                    throw new IOException("模型镜像返回了不受支持的地址。");
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.UserAgent.ParseAdd("PaperLoom/0.4.0");
                if (offset > 0) request.Headers.Range = new RangeHeaderValue(offset, null);
                stall.CancelAfter(TimeSpan.FromMinutes(2));
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stall.Token)
                    .ConfigureAwait(false);
                if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } next)
                {
                    url = new Uri(url, next);
                    continue;
                }
                if (response.StatusCode == HttpStatusCode.OK) offset = 0;
                else if (response.StatusCode != HttpStatusCode.PartialContent ||
                         response.Content.Headers.ContentRange?.From != offset ||
                         response.Content.Headers.ContentRange?.Length != size)
                    throw new IOException($"魔搭镜像响应异常（{(int)response.StatusCode}），请稍后重试。");
                if (response.Content.Headers.ContentLength is long length && length != size - offset)
                    throw new IOException("镜像文件大小与清单不符，请稍后重试。");
                await using var input = await response.Content.ReadAsStreamAsync(stall.Token).ConfigureAwait(false);
                await using (var output = new FileStream(part, offset == 0 ? FileMode.Create : FileMode.Append,
                    FileAccess.Write, FileShare.None, 131072, true))
                {
                    byte[] buffer = new byte[131072];
                    long reported = -1000000;
                    while (offset < size)
                    {
                        stall.CancelAfter(TimeSpan.FromMinutes(2));
                        int n = await input.ReadAsync(buffer, stall.Token).ConfigureAwait(false);
                        if (n == 0 || offset + n > size) throw new IOException("模型下载中断，请重试续传。");
                        await output.WriteAsync(buffer.AsMemory(0, n), token).ConfigureAwait(false);
                        offset += n;
                        if (offset - reported >= 1000000) { report(offset); reported = offset; }
                    }
                }
                if (!await MatchesAsync(part, size, hash, token).ConfigureAwait(false))
                {
                    File.Delete(part);
                    throw new IOException("MiniCPM5 文件 SHA-256 不匹配，已丢弃本次下载。");
                }
                File.Move(part, path, true);
                return;
            }
            throw new IOException("模型下载重定向过多。");
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new IOException("魔搭镜像连接超时，请重试续传。"); }
    }
}
