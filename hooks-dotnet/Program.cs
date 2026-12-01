using System.Net.Http.Json;
using System.Text.Json;

// Claude hooks must never print into the conversation or block a Claude action.
try {
    if (args.Length == 0) return;
    var raw = await Console.In.ReadToEndAsync();
    using var document = JsonDocument.Parse(raw);
    var input = document.RootElement;
    var session = Read(input, "session_id");
    if (string.IsNullOrEmpty(session)) return;
    var type = args[0] == "pre_compact" ? "context_compaction" : args[0];
    var cwd = Read(input, "cwd");
    var data = new Dictionary<string, object?> {
        ["project_name"] = string.IsNullOrEmpty(cwd) ? "unknown" : Path.GetFileName(cwd.TrimEnd(Path.DirectorySeparatorChar)),
        ["project_dir"] = cwd,
        ["tool_name"] = Read(input, "tool_name"),
        ["agent_id"] = Read(input, "agent_id"),
        ["task_description"] = Read(input, "description"),
        ["message"] = Read(input, "message"),
        ["summary"] = type,
    };
    var endpoint = Environment.GetEnvironmentVariable("CLAUDE_OFFICE_API_URL") ?? "http://127.0.0.1:8000";
    if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) ||
        uri.Scheme != Uri.UriSchemeHttp || !uri.IsLoopback) return;
    if (!uri.AbsolutePath.EndsWith("/api/v1/events", StringComparison.Ordinal)) uri = new Uri(uri, "/api/v1/events");
    using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(1.5) };
    var key = Environment.GetEnvironmentVariable("CLAUDE_OFFICE_API_KEY");
    if (!string.IsNullOrWhiteSpace(key)) client.DefaultRequestHeaders.Add("X-API-Key", key);
    await client.PostAsJsonAsync(uri, new { event_type = type, session_id = session, timestamp = DateTimeOffset.UtcNow, data });
} catch { /* A visualizer failure must never interrupt Claude Code. */ }

static string? Read(JsonElement input, string key) => input.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
