using System.Text.Json;

namespace PaperLoom.Core;

public sealed record TermPair(string Source, string Target);

/// <summary>Per language pair. A completed paper may add new entries, never replace a reviewed one.</summary>
public sealed class GlossaryStore(string root)
{
    private readonly object _gate = new();
    private readonly string _folder = Path.Combine(root, "glossaries");

    private string Location(string source, string target)
    {
        static bool Valid(string code) => code.Length is > 0 and < 32 && code.All(c => char.IsAsciiLetter(c) || c == '-');
        if (!Valid(source) || !Valid(target)) throw new ArgumentException("语言代码无效。");
        return Path.Combine(_folder, source + "_" + target + ".json");
    }

    public TermPair[] Load(string source, string target)
    {
        lock (_gate)
        {
            string path = Location(source, target);
            if (!File.Exists(path)) return [];
            try
            {
                var terms = JsonSerializer.Deserialize(File.ReadAllBytes(path), AppJson.Default.TermPairArray);
                if (terms is null || terms.Any(x => x is null || !ValidPair(x))) throw new JsonException();
                return terms;
            }
            catch (JsonException) { throw new InvalidDataException("共享术语表损坏，请检查本地文件。"); }
        }
    }

    private static bool ValidPair(TermPair pair) =>
        !string.IsNullOrWhiteSpace(pair.Source) && !string.IsNullOrWhiteSpace(pair.Target) &&
        pair.Source.Length <= 200 && pair.Target.Length <= 400 && !pair.Source.Contains('=') &&
        !pair.Source.Any(char.IsControl) && !pair.Target.Any(char.IsControl);

    public static TermPair[] ParseEditor(string content)
    {
        var pairs = new Dictionary<string, TermPair>(StringComparer.OrdinalIgnoreCase);
        int row = 0;
        foreach (string line in content.ReplaceLineEndings("\n").Split('\n'))
        {
            row++;
            if (string.IsNullOrWhiteSpace(line)) continue;
            int split = line.IndexOf('=');
            var pair = split <= 0 ? null : new TermPair(line[..split].Trim(), line[(split + 1)..].Trim());
            if (pair is null || !ValidPair(pair))
                throw new ArgumentException($"第 {row} 行请填写「原词 = 译名」，原词不超过 200 字，译名不超过 400 字。");
            if (!pairs.TryAdd(pair.Source, pair)) throw new ArgumentException($"第 {row} 行原词重复。");
        }
        return pairs.Values.ToArray();
    }

    public void Save(string source, string target, TermPair[] entries)
    {
        lock (_gate)
        {
            if (entries.Any(p => !ValidPair(p))) throw new ArgumentException("无效的术语条目。");
            string path = Location(source, target);
            Directory.CreateDirectory(_folder);
            File.WriteAllBytes(path + ".tmp", JsonSerializer.SerializeToUtf8Bytes(entries, AppJson.Default.TermPairArray));
            File.Move(path + ".tmp", path, true);
        }
    }

    internal void Merge(string source, string target, IEnumerable<TermPair> additions)
    {
        lock (_gate)
        {
            var terms = new Dictionary<string, TermPair>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in Load(source, target).Concat(additions))
                if (ValidPair(pair)) terms.TryAdd(pair.Source, pair);
            Save(source, target, terms.Values.ToArray());
        }
    }
}
