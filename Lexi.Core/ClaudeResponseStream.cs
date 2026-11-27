using System.Text;
using System.Text.Json;

namespace Lexi.Core;

// Claude Code streams the response formatter's arguments, then sends the authoritative
// object in result.structured_output. Assistant prose can appear alongside both.
internal sealed class ClaudeResponseStream(Action<string> preview)
{
    private const int MaxContent = 100_000;
    private readonly StringBuilder arguments = new();
    private int? formatterIndex;

    public string? Read(string line)
    {
        if (line.Length > 300_000) throw new InvalidDataException("Claude 返回内容过长。");
        try
        {
            using var doc = JsonDocument.Parse(line);
            var message = doc.RootElement;
            switch (message.GetProperty("type").GetString())
            {
                case "stream_event":
                    ReadEvent(message.GetProperty("event"));
                    break;
                case "result":
                    return ReadResult(message);
            }
            return null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            throw new InvalidDataException("Claude 的响应流格式异常，请重试。", ex);
        }
    }

    private void ReadEvent(JsonElement ev)
    {
        switch (ev.GetProperty("type").GetString())
        {
            case "message_start":
                formatterIndex = null;
                break;
            case "content_block_start":
                var block = ev.GetProperty("content_block");
                if (block.GetProperty("type").GetString() != "tool_use") break;
                if (block.GetProperty("name").GetString() != "StructuredOutput")
                    throw new InvalidDataException("Claude 请求了词典以外的工具，查询已停止。");
                formatterIndex = ev.GetProperty("index").GetInt32();
                arguments.Clear();
                break;
            case "content_block_delta" when formatterIndex != null && ev.GetProperty("index").GetInt32() == formatterIndex:
                var delta = ev.GetProperty("delta");
                if (delta.GetProperty("type").GetString() != "input_json_delta") break;
                arguments.Append(delta.GetProperty("partial_json").GetString());
                if (arguments.Length > MaxContent) throw new InvalidDataException("Claude 返回内容过长。");
                preview(arguments.ToString());
                break;
            case "content_block_stop" when formatterIndex != null && ev.GetProperty("index").GetInt32() == formatterIndex:
                formatterIndex = null;
                break;
        }
    }

    private static string ReadResult(JsonElement message)
    {
        var subtype = message.GetProperty("subtype").GetString();
        if (subtype != "success" || message.GetProperty("is_error").GetBoolean())
        {
            if (subtype == "error_max_structured_output_retries")
                throw new InvalidDataException("Claude 未能按要求返回完整结果，请重试。");
            var detail = message.TryGetProperty("result", out var text) && text.ValueKind == JsonValueKind.String ? text.GetString() ?? "" : "";
            if (detail.Contains("401") || detail.Contains("authenticate", StringComparison.OrdinalIgnoreCase))
                throw new IOException("Claude 登录已失效，请在 Claude Code 中重新登录。");
            throw new IOException("Claude 未完成查询，请检查网络或订阅额度。");
        }
        if (!message.TryGetProperty("structured_output", out var answer) || answer.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Claude 已结束输出，但缺少完整的结构化结果，请重试。");
        var json = answer.GetRawText();
        if (json.Length > MaxContent) throw new InvalidDataException("Claude 返回内容过长。");
        return json;
    }
}
