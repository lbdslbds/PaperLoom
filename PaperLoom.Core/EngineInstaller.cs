using System.IO.Compression;
using System.Security.Cryptography;

namespace PaperLoom.Core;

public sealed class EngineInstaller(string root)
{
    public const string Version = "0.8.2";
    private const string UvVersion = "0.14.0";
    private const string UvHash = "BF2AA77B0798DDC74520593C4A89F37DECA603761EEC08A792587A934F42ECB3";
    private const string UvUrl = $"https://files.pythonhosted.org/packages/bf/58/06a44d31faa6c149eb8ff52b5f8788a1a7ab49a99600d648c49c96d0f53d/uv-{UvVersion}-py3-none-win_amd64.whl";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(8) };
    private readonly string _home = Path.Combine(root, "engine");
    private readonly string _environment = Path.Combine(root, "engine", "v" + Version);
    public string Python => Path.Combine(_environment, "Scripts", "python.exe");
    private string Ready => Path.Combine(_environment, ".ready");
    public bool Installed => File.Exists(Python) && File.Exists(Ready);

    public async Task InstallAsync(IProgress<string> progress, CancellationToken token)
    {
        await PrepareEnvironmentAsync(_environment, $"babeldoc=={Version}", progress, token).ConfigureAwait(false);
        progress.Report("正在验证翻译引擎");
        int check = await ChildProcess.RunAsync(Python, _home,
            ["-I", "-X", "utf8", "-c", $"from babeldoc import main; assert main.__version__ == '{Version}'"],
            token).ConfigureAwait(false);
        if (check != 0) throw new IOException("引擎加载失败，请检查 Windows x64 运行环境和 VC++ 运行库。");
        await File.WriteAllTextAsync(Ready, Version, token).ConfigureAwait(false);
    }

    internal async Task PrepareEnvironmentAsync(string folder, string package, IProgress<string> progress, CancellationToken token)
    {
        var python = Path.Combine(folder, "Scripts", "python.exe");
        Directory.CreateDirectory(_home);
        string work = Directory.CreateTempSubdirectory("PaperLoom-").FullName;
        try
        {
            progress.Report("正在下载并校验 uv " + UvVersion);
            var uv = Path.Combine(work, "uv.exe");
            byte[] wheel = await Http.GetByteArrayAsync(UvUrl, token).ConfigureAwait(false);
            if (!Convert.ToHexString(SHA256.HashData(wheel)).Equals(UvHash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("uv 校验失败，已停止安装。请检查网络后重试。");
            using (var archive = new ZipArchive(new MemoryStream(wheel)))
                archive.Entries.Single(x => x.Name == "uv.exe").ExtractToFile(uv);

            Dictionary<string, string> env = new()
            {
                ["UV_PYTHON_INSTALL_DIR"] = Path.Combine(_home, "python"),
                ["UV_PYTHON_BIN_DIR"] = Path.Combine(_home, "tools"),
                ["UV_CACHE_DIR"] = Path.Combine(_home, "cache"),
                ["UV_HTTP_TIMEOUT"] = "180"
            };
            progress.Report("正在准备独立的 Python 3.14 环境");
            if (!File.Exists(python))
            {
                int result = await ChildProcess.RunAsync(uv, work,
                    ["--no-config", "venv", "--managed-python", "--python", "3.14", "--allow-existing", folder],
                    token, environment: env).ConfigureAwait(false);
                if (result != 0) throw new IOException("Python 3.14 下载失败，请检查对 GitHub Releases 的访问后重试。");
            }

            progress.Report($"正在安装 {package} 和依赖，首次下载需要几分钟");
            int pip = await ChildProcess.RunAsync(uv, work,
                ["--no-config", "pip", "install", "--python", python, "--default-index", "https://pypi.org/simple",
                 "--only-binary", ":all:", "--upgrade", package], token, environment: env).ConfigureAwait(false);
            if (pip != 0) throw new IOException($"{package} 安装失败，请检查 PyPI 连接和可用磁盘空间后重试。");
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    public async Task PrepareAssetsAsync(IProgress<string> progress, CancellationToken token)
    {
        if (!Installed) throw new InvalidOperationException("请先安装 BabelDOC。");
        progress.Report("正在下载并校验版面分析模型、字体和字符映射");
        int exit = await ChildProcess.RunAsync(Python, _home,
            ["-I", "-X", "utf8", "-m", "babeldoc.main", "--warmup"], token).ConfigureAwait(false);
        if (exit != 0) throw new IOException("引擎已安装，部分模型或字体下载失败。请检查网络，重试「下载资源」。");
    }
}
