using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Diagnostics;
using Microsoft.Data.Sqlite;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls("http://127.0.0.1:8000");
builder.Services.AddSingleton<OfficeStore>();
builder.Services.AddSingleton<SocketHub>();
builder.Services.DecorateEventHandler();
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.WithOrigins("http://localhost:3000", "http://127.0.0.1:3000").AllowAnyHeader().AllowAnyMethod()));
var app = builder.Build();
app.Services.GetRequiredService<OfficeStore>().Initialize();
app.UseCors();
app.UseWebSockets();
app.MapGet("/health", () => new { status = "ok" });
app.MapGet("/api/v1/status", () => new { aiSummaryEnabled = false });
app.MapGet("/api/v1/sessions", (OfficeStore db) => db.Sessions());
app.MapGet("/api/v1/preferences", (OfficeStore db) => db.Preferences());
app.MapPut("/api/v1/preferences/{key}", (string key, JsonObject body, OfficeStore db) => { db.SetPreference(key, body["value"]?.GetValue<string>() ?? ""); return Results.Ok(); });
app.MapGet("/api/v1/floors", () => new { buildingName = "Building", floors = Array.Empty<object>() });
app.MapPost("/api/v1/events", async (JsonObject body, IEventHandler handler) => {
    var id = body["session_id"]?.GetValue<string>(); var type = body["event_type"]?.GetValue<string>();
    if (string.IsNullOrEmpty(id) || id.Length > 128 || !id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') || string.IsNullOrWhiteSpace(type)) return Results.BadRequest();
    await handler.HandleAsync(id, type, body); return Results.Ok(new { status = "ok" });
});
app.Map("/ws/{sessionId}", async (HttpContext ctx, string sessionId, SocketHub hub, OfficeStore db) => {
    if (!ctx.WebSockets.IsWebSocketRequest) { ctx.Response.StatusCode = 400; return; }
    using var socket = await ctx.WebSockets.AcceptWebSocketAsync();
    await hub.WatchAsync(sessionId, socket, db.State(sessionId), ctx.RequestAborted);
});
var bundledStaticRoot = Path.Combine(app.Environment.ContentRootPath, "wwwroot");
var staticRoot = Directory.Exists(bundledStaticRoot)
    ? bundledStaticRoot
    : Path.GetFullPath(Path.Combine(app.Environment.ContentRootPath, "..", "frontend", "out"));
if (Directory.Exists(staticRoot)) {
    var provider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(staticRoot);
    app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = provider });
    app.UseStaticFiles(new StaticFileOptions { FileProvider = provider });
}
if (args.Contains("--open-browser")) {
    app.Lifetime.ApplicationStarted.Register(() => {
        try { Process.Start(new ProcessStartInfo("http://127.0.0.1:8000/") { UseShellExecute = true }); }
        catch (Exception ex) { app.Logger.LogWarning(ex, "Could not open browser"); }
    });
}
app.Run();

public interface IEventHandler { Task HandleAsync(string sessionId, string eventType, JsonObject eventBody); }
public sealed class EventHandler(OfficeStore store, SocketHub hub) : IEventHandler {
    public async Task HandleAsync(string sessionId, string eventType, JsonObject body) {
        var state = store.RecordEvent(sessionId, eventType, body);
        await hub.PublishAsync(sessionId, new { type = "event", @event = new { type = eventType, agentId = body["data"]?["agent_id"]?.GetValue<string>() ?? "boss", timestamp = DateTimeOffset.UtcNow, detail = body["data"]?.DeepClone() } });
        await hub.PublishAsync(sessionId, new { type = "state_update", state });
    }
}
public sealed class LoggingEventHandler(IEventHandler inner, ILogger<LoggingEventHandler> log) : IEventHandler {
    public async Task HandleAsync(string sessionId, string eventType, JsonObject body) {
        var start = System.Diagnostics.Stopwatch.StartNew();
        try { await inner.HandleAsync(sessionId, eventType, body); }
        finally { log.LogInformation("{Type} {Session} {Elapsed}ms", eventType, sessionId, start.ElapsedMilliseconds); }
    }
}
public static class ServiceRegistration {
    public static IServiceCollection DecorateEventHandler(this IServiceCollection services) {
        services.AddSingleton<IEventHandler>(sp => new LoggingEventHandler(new EventHandler(sp.GetRequiredService<OfficeStore>(), sp.GetRequiredService<SocketHub>()), sp.GetRequiredService<ILogger<LoggingEventHandler>>()));
        return services;
    }
}
public sealed class OfficeStore {
    private readonly string connectionString;
    private readonly object gate = new();
    public OfficeStore(IHostEnvironment env) { var dir = Path.Combine(env.ContentRootPath, "data"); Directory.CreateDirectory(dir); connectionString = new SqliteConnectionStringBuilder { DataSource = Path.Combine(dir, "office.db") }.ToString(); }
    private SqliteConnection Open() { var db = new SqliteConnection(connectionString); db.Open(); return db; }
    public void Initialize() { using var db = Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "CREATE TABLE IF NOT EXISTS sessions(id TEXT PRIMARY KEY, project_name TEXT, created_at TEXT, updated_at TEXT, status TEXT, event_count INTEGER, state_json TEXT); CREATE TABLE IF NOT EXISTS events(id INTEGER PRIMARY KEY, session_id TEXT, event_type TEXT, payload TEXT); CREATE TABLE IF NOT EXISTS preferences(key TEXT PRIMARY KEY, value TEXT);"; cmd.ExecuteNonQuery(); }
    public object[] Sessions() { lock (gate) { using var db = Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT id,project_name,created_at,updated_at,status,event_count FROM sessions ORDER BY updated_at DESC"; using var r = cmd.ExecuteReader(); var items = new List<object>(); while (r.Read()) items.Add(new { id = r.GetString(0), label = (string?)null, displayName = (string?)null, projectName = r.IsDBNull(1) ? null : r.GetString(1), projectRoot = (string?)null, createdAt = r.GetString(2), updatedAt = r.GetString(3), status = r.GetString(4), eventCount = r.GetInt32(5), floorId = (string?)null, roomId = (string?)null }); return items.ToArray(); } }
    public Dictionary<string,string> Preferences() { lock (gate) { using var db = Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT key,value FROM preferences"; using var r = cmd.ExecuteReader(); var result = new Dictionary<string,string>(); while (r.Read()) result[r.GetString(0)] = r.GetString(1); return result; } }
    public void SetPreference(string key, string value) { lock (gate) { using var db = Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "INSERT INTO preferences(key,value) VALUES($k,$v) ON CONFLICT(key) DO UPDATE SET value=$v"; cmd.Parameters.AddWithValue("$k",key); cmd.Parameters.AddWithValue("$v",value); cmd.ExecuteNonQuery(); } }
    public JsonObject State(string id) { lock (gate) { using var db = Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT state_json FROM sessions WHERE id=$id"; cmd.Parameters.AddWithValue("$id",id); var text = cmd.ExecuteScalar() as string; return text is null ? NewState(id) : JsonNode.Parse(text)!.AsObject(); } }
    public JsonObject RecordEvent(string id, string type, JsonObject body) { lock (gate) { var state = State(id); var boss = state["boss"]!.AsObject(); var office = state["office"]!.AsObject(); var data = body["data"] as JsonObject;
        boss["state"] = type switch { "pre_tool_use" => "working", "permission_request" => "waiting_permission", "subagent_start" => "delegating", "stop" or "session_end" => "idle", _ => boss["state"]?.GetValue<string>() ?? "idle" };
        if (type == "pre_tool_use") office["toolUsesSinceCompaction"] = (office["toolUsesSinceCompaction"]?.GetValue<int>() ?? 0) + 1;
        if (type == "context_compaction") office["toolUsesSinceCompaction"] = 0;
        var agents = state["agents"]!.AsArray(); var agentId = data?["agent_id"]?.GetValue<string>();
        if (!string.IsNullOrEmpty(agentId) && type == "subagent_start" && !agents.Any(a => a?["id"]?.GetValue<string>() == agentId)) agents.Add(new JsonObject { ["id"] = agentId, ["color"] = "#6699bb", ["number"] = agents.Count + 1, ["state"] = "working", ["desk"] = agents.Count + 1, ["position"] = new JsonObject { ["x"] = 0, ["y"] = 0 } });
        if (!string.IsNullOrEmpty(agentId) && type == "subagent_stop") { var agent = agents.FirstOrDefault(a => a?["id"]?.GetValue<string>() == agentId); if (agent is not null) agents.Remove(agent); }
        var now = DateTimeOffset.UtcNow.ToString("O"); state["lastUpdated"] = now;
        using var db = Open(); using var tx = db.BeginTransaction(); using var cmd = db.CreateCommand(); cmd.Transaction = tx;
        cmd.CommandText = "INSERT INTO sessions(id,project_name,created_at,updated_at,status,event_count,state_json) VALUES($id,$name,$now,$now,$status,1,$state) ON CONFLICT(id) DO UPDATE SET updated_at=$now,status=$status,event_count=event_count+1,state_json=$state";
        cmd.Parameters.AddWithValue("$id",id); cmd.Parameters.AddWithValue("$name",(object?)data?["project_name"]?.GetValue<string>() ?? DBNull.Value); cmd.Parameters.AddWithValue("$now",now); cmd.Parameters.AddWithValue("$status",type == "session_end" ? "ended" : "active"); cmd.Parameters.AddWithValue("$state",state.ToJsonString()); cmd.ExecuteNonQuery();
        cmd.Parameters.Clear(); cmd.CommandText = "INSERT INTO events(session_id,event_type,payload) VALUES($id,$type,$body)"; cmd.Parameters.AddWithValue("$id",id); cmd.Parameters.AddWithValue("$type",type); cmd.Parameters.AddWithValue("$body",body.ToJsonString()); cmd.ExecuteNonQuery(); tx.Commit(); return state;
    } }
    private static JsonObject NewState(string id) => new() { ["sessionId"] = id, ["boss"] = new JsonObject { ["state"] = "idle", ["position"] = new JsonObject { ["x"] = 640, ["y"] = 830 } }, ["agents"] = new JsonArray(), ["office"] = new JsonObject { ["deskCount"] = 8, ["elevatorState"] = "closed", ["phoneState"] = "idle", ["contextUtilization"] = 0, ["toolUsesSinceCompaction"] = 0 }, ["lastUpdated"] = DateTimeOffset.UtcNow.ToString("O"), ["history"] = new JsonArray(), ["todos"] = new JsonArray(), ["arrivalQueue"] = new JsonArray(), ["departureQueue"] = new JsonArray(), ["whiteboardData"] = new JsonObject(), ["conversation"] = new JsonArray() };
}
public sealed class SocketHub {
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<Guid,WebSocket>> clients = new();
    public async Task WatchAsync(string id, WebSocket socket, JsonObject state, CancellationToken token) { var group = clients.GetOrAdd(id,_=>new()); var key = Guid.NewGuid(); group[key] = socket; try { await Send(socket,new { type = "state_update", state },token); var buffer = new byte[256]; while (socket.State == WebSocketState.Open) { var result = await socket.ReceiveAsync(buffer,token); if (result.MessageType == WebSocketMessageType.Close) break; } } catch (OperationCanceledException) { } catch (WebSocketException) { } finally { group.TryRemove(key,out _); } }
    public async Task PublishAsync(string id,object payload) { if (!clients.TryGetValue(id,out var group)) return; foreach (var socket in group.Values) if (socket.State == WebSocketState.Open) try { await Send(socket,payload,CancellationToken.None); } catch (WebSocketException) { } }
    private static Task Send(WebSocket socket,object payload,CancellationToken token) => socket.SendAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload)),WebSocketMessageType.Text,true,token);
}
