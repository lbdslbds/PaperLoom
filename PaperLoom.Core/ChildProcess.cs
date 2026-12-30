using System.Diagnostics;
using System.Text;

namespace PaperLoom.Core;

internal static class ChildProcess
{
    internal static ProcessStartInfo Create(string file, string folder, IEnumerable<string> arguments,
        Dictionary<string, string>? environment = null)
    {
        var info = new ProcessStartInfo(file)
        {
            WorkingDirectory = folder,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var arg in arguments) info.ArgumentList.Add(arg);
        foreach (var key in info.Environment.Keys.ToArray())
            if (key.StartsWith("UV_", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("PIP_", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("OPENAI_", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("PYTHON", StringComparison.OrdinalIgnoreCase))
                info.Environment.Remove(key);
        if (environment is not null)
            foreach (var (key, value) in environment) info.Environment[key] = value;
        return info;
    }

    public static async Task<int> RunAsync(string file, string folder, IEnumerable<string> arguments,
        CancellationToken token, Action<string>? output = null, byte[]? input = null,
        Dictionary<string, string>? environment = null)
    {
        var info = Create(file, folder, arguments, environment);
        token.ThrowIfCancellationRequested();
        using var child = Process.Start(info) ?? throw new IOException("无法启动子进程。");
        using var registration = token.Register(() =>
        {
            try { child.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        });
        var stdout = ReadLines(child.StandardOutput, output);
        // Never show raw engine diagnostics, which can contain the key or the source paper.
        var stderr = child.StandardError.BaseStream.CopyToAsync(Stream.Null);
        try
        {
            if (input is not null)
                await child.StandardInput.BaseStream.WriteAsync(input, token).ConfigureAwait(false);
        }
        catch (IOException) { /* The child can quit before reading stdin. Check its result below. */ }
        finally { child.StandardInput.Close(); }
        await Task.WhenAll(stdout, stderr, child.WaitForExitAsync()).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return child.ExitCode;
    }

    private static async Task ReadLines(StreamReader reader, Action<string>? output)
    {
        while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
            output?.Invoke(line);
    }
}
