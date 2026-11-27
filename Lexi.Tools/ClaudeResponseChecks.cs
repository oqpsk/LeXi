using System.Text.Json;
using Lexi.Core;

internal static class ClaudeResponseChecks
{
    public static void Run()
    {
        var previews = new List<string>();
        var reader = new ClaudeResponseStream(previews.Add);
        string? Event(object value) => reader.Read(JsonSerializer.Serialize(new { type = "stream_event", @event = value }));
        void Start(int index, string name) => Event(new { type = "content_block_start", index, content_block = new { type = "tool_use", name } });
        void Delta(int index, string chunk) => Event(new { type = "content_block_delta", index, delta = new { type = "input_json_delta", partial_json = chunk } });
        void Check(bool ok, string name)
        {
            if (!ok) throw new Exception("FAIL: " + name);
            Console.WriteLine("PASS: " + name);
        }
        void Rejected(Action action, string expected)
        {
            try { action(); }
            catch (InvalidDataException ex) when (ex.Message.Contains(expected, StringComparison.Ordinal)) { return; }
            throw new Exception("FAIL: Claude response should have failed with " + expected);
        }

        Event(new { type = "content_block_delta", index = 0, delta = new { type = "text_delta", text = "unstructured prose" } });
        Start(1, "StructuredOutput");
        Delta(0, "wrong block");
        Delta(1, "{\"word\":");
        Delta(1, "\"词\"}");
        Event(new { type = "content_block_stop", index = 1 });
        Delta(1, "late fragment");
        Check(previews.SequenceEqual(["{\"word\":", "{\"word\":\"词\"}"]), "Claude previews only active response arguments and ignores narration");
        Event(new { type = "message_start" });
        Start(0, "StructuredOutput");
        Delta(0, "{\"replacement\":true}");
        Check(previews.Last() == "{\"replacement\":true}", "a new formatter attempt starts a fresh preview");
        // The CLI may declare success with commentary or malformed JSON in result even when
        // the separate, typed object is correct.
        var final = reader.Read("""{"type":"result","subtype":"success","is_error":false,"result":"{}多余文字","structured_output":{"word":"词"}}""");
        Check(final == "{\"word\":\"词\"}", "only the terminal structured object completes the query");
        Rejected(() => Start(2, "Read"), "工具");
        Rejected(() => reader.Read("""{"type":"result","subtype":"success","is_error":false,"result":"{}"}"""), "缺少");
        Rejected(() => reader.Read("""{"type":"result","subtype":"error_max_structured_output_retries","is_error":true}"""), "按要求");
        Rejected(() => reader.Read("{}多余文字"), "响应流");
        Console.WriteLine("PASS: malformed Claude events, missing results and unexpected tools fail without raw payloads");
    }
}
