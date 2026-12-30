using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PaperLoom.Core;

public sealed record Preferences
{
    public string Endpoint { get; init; } = "";
    public string Model { get; init; } = "";
    public string ProtectedKey { get; init; } = "";
    public int GlobalQps { get; init; } = 4;
    public MemorySettings Memory { get; init; } = MemorySettings.Automatic;
    public bool LocalTerms { get; init; }
    public bool ShareGlossary { get; init; }
    public bool ExportGlossary { get; init; }
    public string Theme { get; init; } = "system";
    public string Output { get; init; } = "";
    public string Source { get; init; } = "en";
    public string Target { get; init; } = "zh";
    public string Format { get; init; } = "both";

    public bool IsConfigured() => Endpoint.Length != 0 && Model.Length != 0 && ProtectedKey.Length != 0;

    public Preferences WithConnection(string address, string model, string key)
    {
        address = address.Trim().TrimEnd('/');
        model = model.Trim();
        key = key.Trim();
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Host.Length == 0 ||
            (uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)) ||
            uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0 || address.Contains('\\'))
            throw new ArgumentException("请使用 HTTPS 基础地址，不能包含用户名、查询参数或片段。本机接口也可使用 HTTP。");
        if (uri.AbsolutePath.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("请填写基础地址，去掉末尾的 /chat/completions。");
        if (string.IsNullOrWhiteSpace(model) || model.Any(char.IsControl))
            throw new ArgumentException("请填写有效的模型名称。");
        if (key.Length == 0 || key.Any(char.IsWhiteSpace) || key.Any(char.IsControl))
            throw new ArgumentException("请填写有效的 API 密钥。");
        byte[] secret = Encoding.UTF8.GetBytes(key);
        try
        {
            var encrypted = ProtectedData.Protect(secret, null, DataProtectionScope.CurrentUser);
            return this with { Endpoint = uri.AbsoluteUri.TrimEnd('/'), Model = model, ProtectedKey = Convert.ToBase64String(encrypted) };
        }
        finally { CryptographicOperations.ZeroMemory(secret); }
    }

    public string ReadKey()
    {
        if (ProtectedKey.Length == 0) return "";
        byte[] secret = ProtectedData.Unprotect(Convert.FromBase64String(ProtectedKey), null, DataProtectionScope.CurrentUser);
        try { return Encoding.UTF8.GetString(secret); }
        finally { CryptographicOperations.ZeroMemory(secret); }
    }
}

public sealed class SettingsStore(string root)
{
    private readonly string _file = Path.Combine(root, "settings.json");

    public Preferences Load()
    {
        if (!File.Exists(_file)) return new();
        using var document = JsonDocument.Parse(File.ReadAllBytes(_file));
        var rootElement = document.RootElement;
        var p = rootElement.Deserialize(AppJson.Default.Preferences)
            ?? throw new InvalidDataException("设置为空。");
        // Preserve the old aggregate allowance without keeping a document limit.
        if (!rootElement.TryGetProperty(nameof(Preferences.GlobalQps), out _) &&
            rootElement.TryGetProperty("Parallelism", out var count) &&
            rootElement.TryGetProperty("Qps", out var perFile) &&
            count.GetInt32() is >= 1 and <= 4 && perFile.GetInt32() is >= 1 and <= 10)
            p = p with { GlobalQps = count.GetInt32() * perFile.GetInt32() };
        if (p.Endpoint is null || p.Model is null || p.ProtectedKey is null || p.Output is null ||
            p.GlobalQps is < 1 or > RequestBudget.MaxQps)
            throw new InvalidDataException("设置格式错误。");
        if (p.Memory is null or { SystemMiB: <= 0 } or { PaperMiB: <= 0 } or { ModelMiB: <= 0 })
            p = p with { Memory = MemorySettings.Automatic };
        if (p.Theme is not ("system" or "light" or "dark"))
            p = p with { Theme = "system" };
        return p;
    }

    public void Save(Preferences value)
    {
        Directory.CreateDirectory(root);
        string temp = _file + ".tmp";
        File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(value, AppJson.Default.Preferences));
        File.Move(temp, _file, overwrite: true);
    }
}

[JsonSerializable(typeof(Preferences))]
[JsonSerializable(typeof(EngineRequest))]
[JsonSerializable(typeof(TermPrompt))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(TermPair[]))]
internal partial class AppJson : JsonSerializerContext;
