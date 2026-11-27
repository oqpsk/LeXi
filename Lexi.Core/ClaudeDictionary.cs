using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace Lexi.Core;

// Claude Code's --settings argument.
internal sealed record ClaudeCliSettings(bool DisableAllHooks, bool FastMode);

public sealed class ClaudeDictionary(string assetFolder, string userRoot) : IDisposable
{
    private const string DictionarySchema = "dictionary.schema.json";
    private const string TranslationSchema = "translation.schema.json";
    private readonly object sync = new();
    private Worker? prepared;
    private bool disposed;
    private string? desiredModel;

    public void Prepare(string model) => Prepare(new AppSettings { Provider = "claude", Model = model });
    public Task<AiEntry> LookupAsync(string query, OnlineEntry? online, string model, CancellationToken token, IProgress<AiEntry>? progress = null) =>
        LookupAsync(query, online, new AppSettings { Provider = "claude", Model = model }, token, progress);
    public Task<TranslationEntry> TranslateAsync(string text, string target, string model, CancellationToken token, IProgress<TranslationEntry>? progress = null) =>
        TranslateAsync(text, target, new AppSettings { Provider = "claude", Model = model }, token, progress);
    public void Prepare(AppSettings settings)
    {
        lock (sync)
        {
            var model = Identity(settings); desiredModel = model;
            if (disposed || prepared?.Model == model && prepared.IsAlive) return;
            prepared?.Dispose(); prepared = null;
            try { prepared = Start(settings, DictionarySchema); }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
    }

    public void ReleasePrepared() { lock (sync) { desiredModel = null; prepared?.Dispose(); prepared = null; } }
    private static string Identity(AppSettings settings) => settings.Model + ":" + InferenceOptions.Identity(settings, LookupModel.Primary(settings));
    private void Replenish(AppSettings settings) { lock (sync) { if (!disposed && desiredModel == Identity(settings)) Prepare(settings); } }

    private Worker Start(AppSettings settings, string schemaFile)
    {
        InferenceOptions.ValidateRequest(settings, userRoot);
        var selected = InferenceOptions.Selected(settings, LookupModel.Primary(settings));
        var tool = ToolLocator.Claude() ?? throw new InvalidOperationException("未找到 Claude Code。请先安装并使用订阅登录。");
        var dir = Path.Combine(userRoot, "claude-work"); Directory.CreateDirectory(dir);
        var info = tool.StartInfo();
        info.UseShellExecute = false; info.CreateNoWindow = true; info.RedirectStandardInput = true;
        info.RedirectStandardOutput = true; info.RedirectStandardError = true; info.WorkingDirectory = dir;
        info.StandardInputEncoding = new UTF8Encoding(false); info.StandardOutputEncoding = Encoding.UTF8; info.StandardErrorEncoding = Encoding.UTF8;
        var instructions = File.ReadAllText(Path.Combine(assetFolder, "dictionary.instructions.txt"));
        var schema = File.ReadAllText(Path.Combine(assetFolder, schemaFile));
        foreach (var arg in new[] { "-p", "--model", settings.Model, "--tools", "", "--strict-mcp-config", "--mcp-config", "{\"mcpServers\":{}}",
            "--setting-sources", "", "--settings", JsonSerializer.Serialize(new ClaudeCliSettings(true, selected.Speed is "fast" or "priority"), Json.Options),
            "--no-chrome", "--no-session-persistence", "--output-format", "stream-json", "--verbose", "--include-partial-messages",
            "--json-schema", schema, "--system-prompt", instructions +
                "\nDeliver the object directly using the StructuredOutput response formatter. Do not draft or repeat the answer in a text message. All other tools are disabled." }) info.ArgumentList.Add(arg);
        // Only the official CLI handles subscription credentials. Lexi never reads or copies tokens.
        foreach (var key in ProviderConnection.ClaudeClearedVariables) info.Environment.Remove(key);
        info.Environment.Remove("MAX_THINKING_TOKENS"); info.Environment.Remove("CLAUDE_CODE_EFFORT_LEVEL");
        if (selected.Effort != "") { info.ArgumentList.Add("--effort"); info.ArgumentList.Add(selected.Effort); }
        return new Worker(info, Identity(settings));
    }

    public async Task<AiEntry> LookupAsync(string query, OnlineEntry? online, AppSettings settings, CancellationToken token, IProgress<AiEntry>? progress = null)
    {
        var updates = new StreamingPreview<AiEntry>(text => StreamingEntry.Read(text, query), progress, token);
        var result = await RunAsync(CodexDictionary.DefineRequest(query, online), DictionarySchema, settings, token, updates.Report);
        try { return CodexDictionary.ParseAndValidate(result, query, online, true); }
        catch (Exception ex) when (ex is JsonException or InvalidDataException)
        { throw new InvalidDataException("Claude 返回的词条未通过校验，可重试未完成的查询。", ex); }
    }
    public async Task<TranslationEntry> TranslateAsync(string text, string target, AppSettings settings, CancellationToken token, IProgress<TranslationEntry>? progress = null)
    {
        var updates = new StreamingPreview<TranslationEntry>(json => Translation.Preview(json, text, target), progress, token);
        var result = await RunAsync(Translation.Request(text, target), TranslationSchema, settings, token, updates.Report);
        try { return Translation.Parse(result, text, target); }
        catch (Exception ex) when (ex is JsonException or InvalidDataException)
        { throw new InvalidDataException("Claude 返回的译文未通过校验，请重试。", ex); }
    }

    private async Task<string> RunAsync(string prompt, string schemaFile, AppSettings settings, CancellationToken token, Action<string> preview)
    {
        token.ThrowIfCancellationRequested();
        Worker worker;
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            // The CLI schema is fixed at startup. Only lookups can consume a warmed dictionary worker.
            if (schemaFile == DictionarySchema)
            {
                var model = Identity(settings); desiredModel = model;
                if (prepared is { IsAlive: true } && prepared.Model == model) { worker = prepared; prepared = null; }
                else { prepared?.Dispose(); prepared = null; worker = Start(settings, schemaFile); }
            }
            else worker = Start(settings, schemaFile);
        }
        using (worker)
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(75));
            using var cancel = timeout.Token.Register(worker.Stop);
            var stream = new ClaudeResponseStream(preview);
            try
            {
                token.ThrowIfCancellationRequested();
                await worker.Process.StandardInput.WriteLineAsync(prompt.AsMemory(), timeout.Token);
                worker.Process.StandardInput.Close();
                await foreach (var line in worker.Lines.Reader.ReadAllAsync(timeout.Token))
                {
                    timeout.Token.ThrowIfCancellationRequested();
                    if (stream.Read(line) is { } result) return result;
                }
                timeout.Token.ThrowIfCancellationRequested();
                throw new InvalidDataException("Claude 响应提前结束，请重试。");
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new TimeoutException("Claude 响应超时，请重试。"); }
            finally { if (schemaFile == DictionarySchema) _ = Task.Run(() => Replenish(settings)); }
        }
    }

    public void Dispose() { lock (sync) { disposed = true; prepared?.Dispose(); prepared = null; } }

    private sealed class Worker : IDisposable
    {
        public string Model { get; }
        public Process Process { get; }
        public Channel<string> Lines { get; } = Channel.CreateBounded<string>(512);
        public bool IsAlive { get { try { return !Process.HasExited; } catch (InvalidOperationException) { return false; } } }
        private readonly CancellationTokenSource lifetime = new();
        public Worker(ProcessStartInfo info, string model)
        {
            Model = model; Process = new() { StartInfo = info }; Process.Start();
            var errorReader = Process.StandardError; var outputReader = Process.StandardOutput; var token = lifetime.Token;
            _ = Task.Run(async () =>
            {
                try { while (await errorReader.ReadLineAsync(token) != null) { } }
                catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException) { }
            });
            _ = Task.Run(async () =>
            {
                try { while (await outputReader.ReadLineAsync(token) is { } line) await Lines.Writer.WriteAsync(line, token); }
                catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException) { }
                finally { Lines.Writer.TryComplete(); }
            });
        }
        public void Stop() { try { if (!Process.HasExited) Process.Kill(true); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { } }
        public void Dispose() { lifetime.Cancel(); Stop(); Process.Dispose(); lifetime.Dispose(); }
    }
}
