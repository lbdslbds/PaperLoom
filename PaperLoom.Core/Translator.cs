using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace PaperLoom.Core;

internal sealed record EngineRequest(string File, string Directory, string Endpoint, string Model,
    string Token, string Source, string Target, string Format, bool LocalTerms, bool Export, bool Share, TermPair[] Terms);

public sealed class Translator(EngineInstaller engine, ModelRelay relay, GlossaryStore? glossary = null)
{
    // Thin client of the separately installed public Python API. No document or secret in argv.
    private const string Driver = """
        import asyncio, csv, json, sys
        from pathlib import Path
        from babeldoc.glossary import Glossary, GlossaryEntry
        from babeldoc.format.pdf import high_level
        from babeldoc.format.pdf.translation_config import TranslationConfig
        from babeldoc.docvision.doclayout import DocLayoutModel
        from babeldoc.translator.translator import OpenAITranslator, set_translate_rate_limiter

        def fail(error):
            message = str(error).lower()
            for tag in ('401','403','404','429','timeout','scanned','connection','encrypted'):
                if tag in message:
                    print('PL:ERROR:' + tag, flush=True)
                    break
            raise SystemExit(1)

        async def translate(r):
            high_level.init()
            # The local relay enforces the live global limit. Keep worker pools small even at high QPS.
            set_translate_rate_limiter(1000)
            api = OpenAITranslator(lang_in=r['Source'], lang_out=r['Target'], model=r['Model'],
                                   base_url=r['Endpoint'], api_key=r['Token'], send_temperature=False)
            term_api = api
            if r['LocalTerms']:
                term_api = OpenAITranslator(lang_in=r['Source'], lang_out=r['Target'], model='paperloom-minicpm5',
                    base_url=r['Endpoint'] + '/terms', api_key=r['Token'], ignore_cache=True, send_temperature=False)
                term_api.client = term_api.client.with_options(max_retries=0)
            entries = [GlossaryEntry(t['Source'], t['Target'], r['Target']) for t in r['Terms']]
            layout = DocLayoutModel.load_onnx()
            config = TranslationConfig(
                translator=api, term_extraction_translator=term_api, input_file=r['File'],
                lang_in=r['Source'], lang_out=r['Target'], output_dir=r['Directory'],
                doc_layout_model=layout, no_mono=r['Format']=='dual', no_dual=r['Format']=='mono',
                pool_max_workers=3, term_pool_max_workers=1, report_interval=0.3,
                glossaries=[Glossary("PaperLoom", entries)] if entries else None,
                auto_extract_glossary=True, save_auto_extracted_glossary=r['Export'] or r['Share'])
            if hasattr(layout, 'init_font_mapper'):
                layout.init_font_mapper(config)
            async for event in high_level.async_translate(config):
                if event['type']=='error':
                    fail(event['error'])
                if event['type']=='finish':
                    if r['Share'] or r['Export']:
                        for path in Path(r['Directory']).glob('*.glossary.csv'):
                            with path.open(encoding='utf-8-sig', newline='') as file:
                                pairs = [(t['source'].strip(), t['target'].strip()) for t in csv.DictReader(file)]
                            if r['Share']:
                                for src, tgt in pairs:
                                    print("PL:TERM:" + json.dumps([src, tgt]), flush=True)
                            if not r['Export']:
                                path.unlink()
                            else:
                                # Avoid executing formula-like model output when opened in a spreadsheet.
                                def cell(s):
                                    return "'" + s if s.startswith(('=', '+', '-', '@')) else s
                                with path.open('w', encoding='utf-8-sig', newline='') as file:
                                    writer = csv.writer(file)
                                    writer.writerow(['source','target','tgt_lng'])
                                    writer.writerows((cell(s), cell(t), r['Target']) for s, t in pairs)
                    print('PL:DONE', flush=True)
                    return
                if 'overall_progress' in event:
                    print('PL:PERCENT:' + str(event['overall_progress']), flush=True)
            raise SystemExit(1)

        try:
            asyncio.run(translate(json.load(sys.stdin)))
        except Exception as exc:
            fail(exc)
        """;

    public static string CreateOutputFolder(string file, string destination)
    {
        string parent = destination.Length == 0 ? Path.GetDirectoryName(file)! : destination;
        string stem = Path.GetFileNameWithoutExtension(file);
        if (stem.Length > 56) stem = stem[..56].TrimEnd();
        string suffix = Guid.NewGuid().ToString("N")[..10];
        return Directory.CreateDirectory(Path.Combine(parent, $"{stem} - 译文 {suffix}")).FullName;
    }

    public async Task<string> TranslateAsync(string file, Preferences options, IProgress<int> progress, CancellationToken token)
    {
        if (!engine.Installed) throw new InvalidOperationException("请在设置中安装 BabelDOC。");
        if (!File.Exists(file) || !Path.GetExtension(file).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
            throw new FileNotFoundException("找不到原始 PDF，请重新添加。");
        if (!options.IsConfigured()) throw new InvalidOperationException("请先填写模型设置。");
        if (options.Source == options.Target) throw new ArgumentException("源语言和目标语言相同。");
        token.ThrowIfCancellationRequested();
        var shared = options.ShareGlossary && glossary is not null;
        var terms = shared ? glossary!.Load(options.Source, options.Target) : [];
        List<TermPair> additions = [];
        await using var session = await relay.OpenAsync(options, token).ConfigureAwait(false);
        var folder = CreateOutputFolder(file, options.Output);
        var request = new EngineRequest(file, folder, session.BaseUrl, options.Model, session.Token,
            options.Source, options.Target, options.Format, options.LocalTerms, options.ExportGlossary, shared, terms);
        var payload = JsonSerializer.SerializeToUtf8Bytes(request, AppJson.Default.EngineRequest);
        bool done = false;
        string? error = null;
        try
        {
            int result = await ChildProcess.RunAsync(engine.Python, Path.GetDirectoryName(engine.Python)!,
                ["-I", "-X", "utf8", "-u", "-c", Driver], token, line =>
                {
                    if (line == "PL:DONE") done = true;
                    if (line.StartsWith("PL:TERM:", StringComparison.Ordinal))
                    {
                        using var doc = JsonDocument.Parse(line[8..]);
                        var pair = doc.RootElement;
                        additions.Add(new TermPair(pair[0].GetString()!, pair[1].GetString()!));
                    }
                    if (line.StartsWith("PL:PERCENT:", StringComparison.Ordinal) &&
                        double.TryParse(line.AsSpan(11), NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
                        progress.Report(Math.Clamp((int)value, 0, 99));
                    if (line.StartsWith("PL:ERROR:", StringComparison.Ordinal)) error = line[9..];
                }, payload, new()
                {
                    ["NO_PROXY"] = "127.0.0.1,localhost," + Environment.GetEnvironmentVariable("NO_PROXY")
                }).ConfigureAwait(false);
            if (session.TermFailure) throw new IOException("本地术语提取失败，请重新验证 MiniCPM5 或检查 NPU 内存。");
            if (result != 0 || !done) throw new InvalidOperationException(error switch
            {
                "401" or "403" => "接口认证失败，请检查密钥和模型权限。",
                "404" => "找不到接口或模型，请检查基础地址和模型名。",
                "429" => "服务端持续限流，请降低全局每秒请求上限后重试。",
                "connection" or "timeout" => "模型连接失败或超时，请检查网络。",
                "scanned" => "此文档可能是扫描件，请先进行文字识别。",
                "encrypted" => "文件已加密，请先解密。",
                _ => "引擎未完成翻译，请检查模型、PDF 及版面资源。"
            });
            var pdfs = Directory.EnumerateFiles(folder, "*.pdf").Where(f => new FileInfo(f).Length > 0);
            if (pdfs.Count() < (options.Format == "both" ? 2 : 1)) throw new IOException("未生成所选的全部 PDF 文件。");
            if (shared && additions.Count > 0) glossary!.Merge(options.Source, options.Target, additions);
            return folder;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(payload);
            try { Directory.Delete(folder, recursive: false); } // Only remove an empty, failed job folder.
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
