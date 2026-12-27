using System.IO;
using System.Text.Json;

namespace YoyoClawCompanion.Services;

internal sealed record CodexSignal(CodexDecision? Pending, List<(string Key, string Text)> Completions);
internal sealed record HistoryItem(string Thread, string Turn, string Id, long CreatedAt, string Type, string Json);

internal sealed class PaginatedCodexObserver
{
    private const int RowLimit = 512;
    internal const long MaximumCachedTextBytes = 512 * 1024;
    private static readonly TimeSpan RevalidateAfter = TimeSpan.FromSeconds(60);
    // Only bound repeated reads when the previous window fit completely. Re-read
    // every recent row (including revised items), plus all subsequent inserts.
    private sealed record Window(DateTimeOffset At, long LastRow, Dictionary<string,long> Floors);
    private Window? window;
    internal bool UsedWindow { get; private set; }
    private readonly string home;
    private readonly TimeProvider clock;
    private readonly DateTimeOffset started;
    private readonly HashSet<string> seenCompletions = [];
    private readonly Queue<string> completionOrder = [];
    private Dictionary<ItemKey, CachedItem> cache = [];
    private Dictionary<ItemKey, CachedItem> nextCache = [];
    private ((uint Volume, ulong Index) State, (uint Volume, ulong Index) History)? identity;

    private readonly record struct ItemKey(string Thread, string Turn, string Id);
    private sealed record ParsedItem(ItemKey Key, long CreatedAt, long Ordinal, string? Question, string? Reply, string? Completion);
    private sealed record CachedItem(long Revision, long CreatedAt, long Ordinal, string Type, DateTimeOffset ParsedAt, ParsedItem Item, long TextBytes);

    internal string Status { get; private set; } = "未读取";
    internal int QuestionCount { get; private set; }
    internal int ActiveTurns { get; private set; }
    internal int PayloadsParsedLastRead { get; private set; }
    internal int CacheEntryCount => cache.Count;
    internal long CachedTextBytes { get; private set; }

    internal PaginatedCodexObserver(string directory, TimeProvider? timeProvider = null)
    { home = directory; clock = timeProvider ?? TimeProvider.System; started = clock.GetUtcNow(); }

    internal void ClearCache()
    {
        cache.Clear(); nextCache.Clear(); identity = null; window = null;
        CachedTextBytes = 0; PayloadsParsedLastRead = 0; QuestionCount = ActiveTurns = 0;
        // A manual refresh must not redeliver completions already shown.
    }

    internal CodexSignal Read()
    {
        UsedWindow = false; PayloadsParsedLastRead = 0;
        var statePath = Path.Combine(home, "state_5.sqlite");
        var historyPath = Path.Combine(home, "thread_history_1.sqlite");
        if (!File.Exists(statePath) || !File.Exists(historyPath))
        { ClearCache(); Status = "没有分页数据库 · 使用 JSONL"; return new(null, []); }
        try
        {
            var now = clock.GetUtcNow();
            var cutoff = now.AddHours(-2);
            using var state = new ReadOnlySqlite(statePath);
            using var history = new ReadOnlySqlite(historyPath);
            var currentIdentity = (state.Identity, history.Identity);
            if (identity != currentIdentity) { ClearCache(); identity = currentIdentity; }
            var eligible = state.Query("SELECT id FROM threads WHERE history_mode='paginated' AND archived=0 AND (thread_source='user' OR thread_source IS NULL) AND updated_at>=? ORDER BY updated_at DESC LIMIT 32",
                cutoff.ToUnixTimeSeconds()).Select(row => row[0]!).ToHashSet(StringComparer.Ordinal);
            // The desktop client indexes by thread_id, not by status. Avoid scanning old turns.
            var turns = eligible.Count == 0 ? new HashSet<(string,string)>() :
                history.Query($"SELECT thread_id,turn_id FROM thread_turns WHERE thread_id IN ({string.Join(",",eligible.Select(_ => "?"))}) AND status='inProgress'",
                    eligible.Cast<object?>().ToArray()).Select(row => (row[0]!, row[1]!)).ToHashSet();
            ActiveTurns = turns.Count;
            var rows = ReadItems(history, eligible, cutoff, now);
            var pending = ReadParsedQuestions(rows, turns);
            QuestionCount = pending.Count;
            var completions = new List<(string, string)>();
            foreach (var row in rows.OrderBy(row => row.CreatedAt).ThenBy(row => row.Ordinal))
            {
                if (row.CreatedAt < started.ToUnixTimeMilliseconds() || string.IsNullOrEmpty(row.Completion)) continue;
                var key = row.Key.Thread + "|" + row.Key.Turn + "|" + row.Key.Id;
                if (!seenCompletions.Add(key)) continue;
                completionOrder.Enqueue(key);
                // Keep at least two complete scan windows; a 256-entry set would
                // redeliver an unchanged burst of 512 completions on every poll.
                if (completionOrder.Count > RowLimit * 2) seenCompletions.Remove(completionOrder.Dequeue());
                completions.Add((key, row.Completion));
            }
            Status = "分页数据库只读 · 提问/答复/终结已关联";
            return new(pending.OrderBy(question => question.CreatedAt).FirstOrDefault(), completions);
        }
        catch (Exception error) when (error is InvalidOperationException or JsonException or IOException or UnauthorizedAccessException)
        { ClearCache(); Status = "分页读取不可用 · " + error.GetType().Name; return new(null, []); }
    }

    private List<ParsedItem> ReadItems(ReadOnlySqlite history, HashSet<string> eligible, DateTimeOffset cutoff, DateTimeOffset now)
    {
        var rows = new List<ParsedItem>();
        nextCache.Clear();
        long retainedBytes = 0;
        if (eligible.Count > 0)
        {
            var schema = history.Query("PRAGMA table_info(thread_items)");
            var columns = schema.Select(row => row[1]).ToHashSet();
            var hasRevision = columns.Contains("updated_at_ordinal");
            var hasOrdinal = columns.Contains("rollout_ordinal");
            var revision = hasRevision ? "updated_at_ordinal" : "0";
            var ordinal = hasOrdinal ? "rollout_ordinal" : "0";
            var parameters = new List<object?>();
            var scope = $"thread_id IN ({string.Join(",",eligible.Select(_ => "?"))})";
            var indexed = hasOrdinal && hasRevision && schema.Any(r => r[1]=="rollout_ordinal" && r[3]=="1")
                && history.Query("PRAGMA index_list(thread_items)")
                .Any(r => r[1] == "idx_thread_items_page") &&
                history.Query("PRAGMA table_list(thread_items)").Any(r => r.Length > 4 && r[4] == "0");
            var prior = window;
            UsedWindow = indexed && prior != null && now >= prior.At && now - prior.At < TimeSpan.FromSeconds(12)
                && eligible.All(prior.Floors.ContainsKey);
            var floors = new Dictionary<string,long>();
            long lastRow = 0;
            if (UsedWindow)
            {
                // Explicit OR ranges let SQLite seek its (thread_id,rollout_ordinal)
                // index. A rowid seek includes late imports with older ordinals.
                var ranges = new List<string>();
                foreach (var id in eligible)
                {
                    ranges.Add("(thread_id=? AND rollout_ordinal>=?)");
                    parameters.Add(id); parameters.Add(prior!.Floors[id]);
                }
                // Unary + disqualifies the redundant thread index for this arm.
                // Otherwise SQLite scans every item in each long-lived thread.
                ranges.Add($"(rowid>? AND +{scope})");
                parameters.Add(prior!.LastRow);
                scope = "(" + string.Join(" OR ",ranges) + ")";
            }
            else if (indexed)
            {
                // Capture before the full query, so concurrent inserts overlap.
                history.ReadRows("SELECT MAX(rowid) FROM thread_items", r => lastRow=r.Integer(0));
                foreach (var id in eligible)
                    history.ReadRows("SELECT MAX(rollout_ordinal) FROM thread_items WHERE thread_id=?",
                        r => floors[id]=r.Integer(0),id);
            }
            parameters.AddRange(eligible);
            parameters.Add(cutoff.ToUnixTimeMilliseconds());
            int read = 0;
            history.ReadRows($"SELECT thread_id,turn_id,item_id,created_at_ms,item_type,{revision},{ordinal} FROM thread_items " +
                $"WHERE {scope} AND created_at_ms>=? AND item_type IN ('agentMessage','userMessage') " +
                $"ORDER BY created_at_ms DESC,{(hasOrdinal ? "rollout_ordinal DESC," : "")}item_id DESC LIMIT {RowLimit}", row =>
            {
                var key = new ItemKey(row.String(0)!, row.String(1)!, row.String(2)!);
                var createdAt = row.Integer(3); var type = row.String(4)!;
                var version = row.Integer(5); var order = row.Integer(6);
                read++;
                if (floors.TryGetValue(key.Thread,out var floor)) floors[key.Thread]=Math.Min(floor,order);
                CachedItem entry;
                if (hasRevision && cache.TryGetValue(key, out var old) && old.Revision == version && old.CreatedAt == createdAt
                    && old.Ordinal == order && old.Type == type && now >= old.ParsedAt && now - old.ParsedAt < RevalidateAfter)
                    entry = old;
                else
                {
                    PayloadsParsedLastRead++;
                    // Keep the large JSON column out of SQLite's sort buffer. The outer
                    // reader pins the same snapshot for the indexed lookup on cache misses.
                    const string lookup = " FROM thread_items WHERE thread_id=? AND turn_id=? AND item_id=? LIMIT 1";
                    // Ordinary user messages cannot resolve a pending question. Avoid copying them
                    // into managed strings. Preserve escaped markers, including escaped ASCII.
                    const string answers = @"SELECT CASE WHEN instr(item_json,'send_user_message_question_reply')>0
                        OR instr(item_json,'\u')>0 THEN item_json END";
                    var payload = history.Query((type == "userMessage" ? answers : "SELECT item_json") + lookup,
                        key.Thread, key.Turn, key.Id).FirstOrDefault()?[0];
                    var parsed = payload == null
                        ? new ParsedItem(key, createdAt, order, null, null, null)
                        : Parse(key, createdAt, order, type, payload, createdAt >= started.ToUnixTimeMilliseconds());
                    // Include both retained key and parsed metadata references. No raw
                    // history JSON or ordinary user message is retained.
                    var bytes = 4L * (key.Thread.Length + key.Turn.Length + key.Id.Length) + 2L *
                        (type.Length + (parsed.Question?.Length ?? 0) + (parsed.Reply?.Length ?? 0) + (parsed.Completion?.Length ?? 0));
                    entry = new(version, createdAt, order, type, now, parsed, bytes);
                }
                if (entry.Item.Question != null || entry.Item.Reply != null || entry.Item.Completion != null)
                    rows.Add(entry.Item);
                if (hasRevision && retainedBytes + entry.TextBytes <= MaximumCachedTextBytes)
                { nextCache[key] = entry; retainedBytes += entry.TextBytes; }
            }, parameters.ToArray());
            if (!indexed || read >= RowLimit) window = null;
            else if (!UsedWindow) window = new(now,lastRow,floors);
        }
        else window = null;
        (cache, nextCache) = (nextCache, cache);
        nextCache.Clear(); // Release evicted/expired records immediately.
        CachedTextBytes = retainedBytes;
        return rows;
    }

    private static ParsedItem Parse(ItemKey key, long createdAt, long ordinal, string type, string json, bool collectCompletion = true)
    {
        string? question = null, reply = null, completion = null;
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (type == "agentMessage" && HasQuestions(root))
            {
                var questions = root.GetProperty("questions").EnumerateArray()
                    .Select(item => new { title = Text(item, "title"), question = Text(item, "question") }).ToArray();
                question = JsonSerializer.Serialize(new { timestamp = DateTimeOffset.FromUnixTimeMilliseconds(createdAt),
                    type = "response_item", payload = new { type = "function_call", name = "request_user_input_async",
                        call_id = key.Id, arguments = JsonSerializer.Serialize(new { questions }) } });
            }
            else if (collectCompletion && type == "agentMessage" && Text(root, "phase") == "final_answer")
            {
                var text = Text(root, "text");
                if (text.Length > 0) completion = text.Length > 2048 ? text[..2048] + "…" : text;
            }
            else if (type == "userMessage" && root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
            {
                const string start = "<send_user_message_question_reply>", end = "</send_user_message_question_reply>";
                var answers = new List<object>();
                foreach (var item in content.EnumerateArray())
                {
                    var text = Text(item, "text");
                    if (!text.AsSpan().TrimStart().StartsWith(start, StringComparison.Ordinal)) continue;
                    var begin = text.IndexOf(start, StringComparison.Ordinal);
                    var close = text.IndexOf(end, begin + start.Length, StringComparison.Ordinal);
                    if (close >= 0) answers.Add(new { type = "input_text", text = text[begin..(close + end.Length)] });
                }
                if (answers.Count > 0) reply = JsonSerializer.Serialize(new { type = "response_item",
                    payload = new { type = "message", role = "user", content = answers } });
            }
        }
        catch (Exception error) when (error is JsonException or ArgumentOutOfRangeException) { }
        return new(key, createdAt, ordinal, question, reply, completion);
    }

    private static List<CodexDecision> ReadParsedQuestions(IEnumerable<ParsedItem> rows, HashSet<(string, string)> activeTurns)
    {
        var readers = new Dictionary<string, CodexDecisionReader>();
        foreach (var row in rows.OrderBy(row => row.CreatedAt).ThenBy(row => row.Ordinal).ThenBy(row => row.Key.Id, StringComparer.Ordinal))
        {
            var record = row.Question is not null && activeTurns.Contains((row.Key.Thread, row.Key.Turn)) ? row.Question : row.Reply;
            if (record is null) continue;
            if (!readers.TryGetValue(row.Key.Thread, out var reader)) readers[row.Key.Thread] = reader = new();
            reader.Apply([record], row.Key.Thread);
        }
        return readers.Values.Select(reader => reader.Current).OfType<CodexDecision>().ToList();
    }

    // Kept for existing fixture consumers; production uses revision-aware rows.
    internal static List<CodexDecision> ReadQuestions(IEnumerable<HistoryItem> rows, HashSet<string> activeTurns)
    {
        var parsed = rows.Select(row => Parse(new(row.Thread, row.Turn, row.Id), row.CreatedAt, 0, row.Type, row.Json)).ToArray();
        var turns = parsed.Where(row => activeTurns.Contains(row.Key.Thread + "|" + row.Key.Turn))
            .Select(row => (row.Key.Thread, row.Key.Turn)).ToHashSet();
        return ReadParsedQuestions(parsed, turns);
    }
    private static bool HasQuestions(JsonElement root) => root.ValueKind == JsonValueKind.Object &&
        root.TryGetProperty("questions", out var questions) && questions.ValueKind == JsonValueKind.Array && questions.GetArrayLength() > 0;
    private static string Text(JsonElement root, string property) => root.ValueKind == JsonValueKind.Object &&
        root.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
}
