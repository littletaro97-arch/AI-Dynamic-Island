using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using YoyoClawCompanion.Services;

internal static class Program
{
    private static int checks;
    private static readonly string Root = Path.Combine(AppContext.BaseDirectory, "fixtures", Guid.NewGuid().ToString("N"));
    private static readonly long Now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    private static string User(string text) => JsonSerializer.Serialize(new { content = new[] { new { type = "input_text", text } } });
    private static string Question(string title) => JsonSerializer.Serialize(new { phase = "final_answer", questions = new[] { new { title } } });
    private static string Reply(string id, int index = 0) => User("<send_user_message_question_reply>" + JsonSerializer.Serialize(new[] {
        new { questionItemId = JsonSerializer.Serialize(new object[] { "request_user_input_async", id, index }), answer = "yes" } }) + "</send_user_message_question_reply>");
    private static string Final(string text) => JsonSerializer.Serialize(new { phase = "final_answer", text });
    private static void Check(bool condition, string label)
    { if (!condition) throw new Exception(label); checks++; Console.WriteLine("PASS " + label); }
    private static void Schema(string root, bool revisions = true)
    {
        Directory.CreateDirectory(root);
        using var state = new FixtureDatabase(Path.Combine(root, "state_5.sqlite"));
        state.Execute("CREATE TABLE threads (id TEXT PRIMARY KEY, history_mode TEXT, archived INTEGER, thread_source TEXT, updated_at INTEGER)");
        state.Execute("INSERT INTO threads VALUES ('thread','paginated',0,'user',?)", Now / 1000);
        using var history = new FixtureDatabase(Path.Combine(root, "thread_history_1.sqlite"));
        history.Execute("CREATE TABLE thread_turns (thread_id TEXT,turn_id TEXT,status TEXT)");
        history.Execute("INSERT INTO thread_turns VALUES ('thread','turn','inProgress')");
        history.Execute("CREATE TABLE thread_items (thread_id TEXT,turn_id TEXT,item_id TEXT,created_at_ms INTEGER,item_type TEXT,item_json TEXT" +
            (revisions ? ",updated_at_ordinal INTEGER NOT NULL DEFAULT 0" : "") + ",PRIMARY KEY(thread_id,turn_id,item_id))");
    }
    private static void Item(string root, string id, string type, string json, long at = 0, string thread = "thread", string turn = "turn")
    {
        using var db = new FixtureDatabase(Path.Combine(root, "thread_history_1.sqlite"));
        db.Execute("INSERT OR REPLACE INTO thread_items(thread_id,turn_id,item_id,created_at_ms,item_type,item_json) VALUES (?,?,?,?,?,?)", thread, turn, id, at == 0 ? Now : at, type, json);
    }
    private static void Update(string root, string id, string json, long revision)
    {
        using var db = new FixtureDatabase(Path.Combine(root, "thread_history_1.sqlite"));
        db.Execute("UPDATE thread_items SET item_json=?,updated_at_ordinal=? WHERE item_id=?", json, revision, id);
    }
    private static void Main(string[] args)
    {
        if (args.FirstOrDefault() == "--benchmark") { Benchmark(args[1]); return; }
        Schema(Root);
        var observer = new PaginatedCodexObserver(Root);
        Check(observer.Read().Pending is null, "empty database has no pending question");
        Item(Root, "q", "agentMessage", Question("First prompt"));
        var pending = observer.Read();
        Check(pending.Pending?.Prompt == "First prompt" && pending.Completions.Count == 0, "question card is pending, not completion");
        Check(observer.Read().Pending?.Prompt == "First prompt", "unchanged poll retains pending question");
        Update(Root, "q", Question("Other prompt"), 1);
        Check(observer.Read().Pending?.Prompt == "Other prompt", "same item and timestamp with changed revision refreshes prompt");
        Item(Root, "a", "userMessage", Reply("q"), Now + 1);
        Check(observer.Read().Pending is null, "user reply clears matching pending question");
        Item(Root, "finish", "agentMessage", Final("done"), DateTimeOffset.UtcNow.AddSeconds(1).ToUnixTimeMilliseconds());
        Check(observer.Read().Completions.Single().Text == "done", "new final response is delivered");
        Check(observer.Read().Completions.Count == 0, "unchanged final response is not delivered twice");
        Item(Root, "next", "agentMessage", Question("Next question"), Now + 2);
        using (var db = new FixtureDatabase(Path.Combine(Root, "thread_history_1.sqlite"))) db.Execute("UPDATE thread_turns SET status='completed'");
        Check(observer.Read().Pending is null && observer.ActiveTurns == 0, "turn ending clears a cached unanswered question");
        var old = Path.Combine(Root, "old-schema"); Schema(old, false);
        Item(old, "old", "agentMessage", Question("Legacy schema"));
        Check(new PaginatedCodexObserver(old).Read().Pending?.Prompt == "Legacy schema", "schema without revision column remains readable");
        ExtraChecks(observer);
        Console.WriteLine($"{checks} paginated checks passed; only synthetic databases were written.");
    }
    private static void ExtraChecks(PaginatedCodexObserver observer)
    {
#if OPTIMIZED_OBSERVER
        observer.Read();
        Check(observer.PayloadsParsedLastRead == 0, "unchanged revisions marshal and parse no history payloads");
        observer.ClearCache(); observer.Read();
        Check(observer.PayloadsParsedLastRead > 0 && observer.Read().Completions.Count == 0, "manual cache reset rereads without redelivering completion");

        string Case(string name) { var path = Path.Combine(Root, name); Schema(path); return path; }
        var indexed = Case("indexed");
        using (var db = new FixtureDatabase(Path.Combine(indexed,"thread_history_1.sqlite")))
        {
            db.Execute("ALTER TABLE thread_items ADD COLUMN rollout_ordinal INTEGER NOT NULL DEFAULT 0");
            db.Execute("CREATE INDEX idx_thread_items_page ON thread_items(thread_id,rollout_ordinal)");
            db.Execute("INSERT INTO thread_items VALUES ('thread','turn','old',0,'agentMessage','{}',1,500)");
        }
        var fast = new PaginatedCodexObserver(indexed);
        fast.Read();
        Item(indexed,"ask","agentMessage",Question("Late import"));
        Check(fast.Read().Pending?.Prompt=="Late import" && fast.UsedWindow,"indexed poll includes a new row with an older ordinal");
        Update(indexed,"ask",Question("Edited"),2);
        Check(fast.Read().Pending?.Prompt=="Edited","indexed poll follows revisions");
        Item(indexed,"reply","userMessage",Reply("ask"));
        Check(fast.Read().Pending==null,"indexed poll observes reply");
        var indexedClock = new TestClock(DateTimeOffset.UtcNow);
        var timedIndex = new PaginatedCodexObserver(indexed,indexedClock);
        timedIndex.Read();
        using (var db = new FixtureDatabase(Path.Combine(indexed,"thread_history_1.sqlite")))
            db.Execute("DELETE FROM thread_items WHERE item_id='reply'");
        Check(timedIndex.Read().Pending?.Prompt=="Edited" && timedIndex.UsedWindow,"indexed poll observes deletion of a reply");
        indexedClock.Advance(TimeSpan.FromSeconds(12));
        Check(timedIndex.Read().Pending?.Prompt=="Edited" && !timedIndex.UsedWindow,"range reset after twelve seconds");
        timedIndex.ClearCache();
        Check(timedIndex.Read().Pending!=null && !timedIndex.UsedWindow,"manual reset discards ordinal ranges");
        var partial = Case("partial");
        Item(partial, "multi", "agentMessage", JsonSerializer.Serialize(new { phase = "final_answer", questions = new[] { new { title = "One" }, new { title = "Two" } } }));
        var multi = new PaginatedCodexObserver(partial);
        Check(multi.Read().Pending?.Prompt == "One\nTwo", "multiple question prompts preserve their count");
        Item(partial, "answer-0", "userMessage", Reply("multi", 0), Now + 1);
        Check(multi.Read().Pending is not null, "partial reply does not clear remaining questions");
        Item(partial, "answer-1", "userMessage", Reply("multi", 1), Now + 2);
        Check(multi.Read().Pending is null && multi.PayloadsParsedLastRead == 1, "last reply clears question and parses just the new row");
        Item(partial, "bad", "agentMessage", "{", Now + 3);
        Item(partial, "good", "agentMessage", Question("Still valid"), Now + 4);
        Check(multi.Read().Pending?.Prompt == "Still valid", "malformed neighboring JSON cannot suppress valid pending state");
        Item(partial, "ordinary", "userMessage", User("quoted reply <send_user_message_question_reply> is not an actual answer"), Now + 5);
        Check(multi.Read().Pending is not null, "ordinary text mentioning reply markup cannot clear a question");

        var noise = Case("unrelated-traffic");
        Item(noise, "retained", "agentMessage", Question("Do not crowd me out"));
        for (var i = 0; i < 520; i++) Item(noise, "noise-" + i, "userMessage", User("unrelated"), Now + 1 + i, "other-thread");
        var filtered = new PaginatedCodexObserver(noise);
        Check(filtered.Read().Pending?.Prompt == "Do not crowd me out" && filtered.PayloadsParsedLastRead == 1, "eligible threads are filtered before the 512-row limit");
        using (var state = new FixtureDatabase(Path.Combine(noise, "state_5.sqlite"))) state.Execute("UPDATE threads SET archived=1");
        Check(filtered.Read().Pending is null && filtered.CacheEntryCount == 0 && filtered.ActiveTurns == 0, "archived threads release cached payloads and busy state");

        var quoted = Case("bound-ids");
        const string special = "thread'quoted";
        using (var state = new FixtureDatabase(Path.Combine(quoted, "state_5.sqlite"))) state.Execute("UPDATE threads SET id=?", special);
        using (var history = new FixtureDatabase(Path.Combine(quoted, "thread_history_1.sqlite"))) history.Execute("UPDATE thread_turns SET thread_id=?", special);
        Item(quoted, "quoted", "agentMessage", Question("Bound safely"), thread: special);
        Check(new PaginatedCodexObserver(quoted).Read().Pending?.Prompt == "Bound safely", "thread IDs are bound as SQL parameters");

        var concurrent = Case("parallel-threads");
        using (var state = new FixtureDatabase(Path.Combine(concurrent, "state_5.sqlite"))) state.Execute("INSERT INTO threads VALUES ('second','paginated',0,'user',?)", Now / 1000);
        using (var history = new FixtureDatabase(Path.Combine(concurrent, "thread_history_1.sqlite"))) history.Execute("INSERT INTO thread_turns VALUES ('second','turn','inProgress')");
        Item(concurrent, "same", "agentMessage", Question("First thread"));
        Item(concurrent, "same", "agentMessage", Question("Second thread"), Now + 1, "second");
        var parallel = new PaginatedCodexObserver(concurrent);
        Check(parallel.Read().Pending?.Prompt == "First thread" && parallel.QuestionCount == 2 && parallel.ActiveTurns == 2, "parallel threads retain independent pending state");
        Item(concurrent, "reply", "userMessage", Reply("same"), Now + 2);
        Check(parallel.Read().Pending?.Prompt == "Second thread" && parallel.QuestionCount == 1, "one thread reply does not clear the other");

        var completionRoot = Case("same-item-id-different-turns");
        var completions = new PaginatedCodexObserver(completionRoot);
        var future = DateTimeOffset.UtcNow.AddSeconds(1).ToUnixTimeMilliseconds();
        Item(completionRoot, "same-id", "agentMessage", Final("First completion"), future);
        Item(completionRoot, "same-id", "agentMessage", Final("Second completion"), future + 1, turn: "another-turn");
        Check(completions.Read().Completions.Count == 2 && completions.Read().Completions.Count == 0, "completion identity includes the turn and remains deduplicated");
        Item(completionRoot, "streaming", "agentMessage", Final(""), future + 2);
        Check(completions.Read().Completions.Count == 0, "empty streaming final is not delivered");
        Update(completionRoot, "streaming", Final("Now complete"), 1);
        Check(completions.Read().Completions.Single().Text == "Now complete", "revised streaming final is delivered once text exists");
        var previousRoot = Case("pre-start-completion");
        Item(previousRoot, "old-final", "agentMessage", Final(new string('旧', 50000)), Now - 10000);
        var previous = new PaginatedCodexObserver(previousRoot);
        Check(previous.Read().Completions.Count == 0 && previous.CachedTextBytes < 1000, "pre-start completion text is neither delivered nor retained");
        var burstRoot = Case("completion-burst");
        var burst = new PaginatedCodexObserver(burstRoot);
        for (var i = 0; i < 512; i++) Item(burstRoot, "completion-" + i, "agentMessage", Final("Done " + i), future + i);
        Check(burst.Read().Completions.Count == 512 && burst.Read().Completions.Count == 0 && burst.Read().Completions.Count == 0,
            "a full completion scan window cannot churn the deduplication queue");

        var replacement = Case("replacement");
        Item(replacement, "q", "agentMessage", Question("Original"));
        var reopened = new PaginatedCodexObserver(replacement); reopened.Read();
        var other = Case("new-generation"); Item(other, "q", "agentMessage", Question("Replacement"));
        var historyPath = Path.Combine(replacement, "thread_history_1.sqlite");
        File.Move(historyPath, historyPath + ".old"); File.Move(Path.Combine(other, "thread_history_1.sqlite"), historyPath);
        Check(reopened.Read().Pending?.Prompt == "Replacement" && reopened.PayloadsParsedLastRead == 1, "database replacement invalidates colliding item revisions");
        File.Move(historyPath, historyPath + ".temporarily-unavailable");
        Check(reopened.Read().Pending is null && reopened.CacheEntryCount == 0 && reopened.ActiveTurns == 0, "missing database clears stale cached state");
        File.Move(historyPath + ".temporarily-unavailable", historyPath);
        Check(reopened.Read().Pending?.Prompt == "Replacement", "database reappearance recovers automatically");

        var timed = Case("revalidation"); Item(timed, "q", "agentMessage", Question("Before"));
        var time = new TestClock(DateTimeOffset.UtcNow);
        var revalidate = new PaginatedCodexObserver(timed, time); revalidate.Read();
        Update(timed, "q", Question("After!"), 0); time.Advance(TimeSpan.FromSeconds(61));
        Check(revalidate.Read().Pending?.Prompt == "After!", "periodic bounded revalidation covers a writer that fails to revise its ordinal");
        time.Advance(TimeSpan.FromHours(2));
        Check(revalidate.Read().Pending is null && revalidate.CacheEntryCount == 0, "two-hour window expiry releases cached questions without new writes");

        var bounded = Case("bounded-cache");
        for (var i = 0; i < 540; i++) Item(bounded, "normal-" + i, "userMessage", User(new string('测', 1000)), Now + i);
        var capped = new PaginatedCodexObserver(bounded); capped.Read();
        Check(capped.CacheEntryCount == 512 && capped.PayloadsParsedLastRead == 512, "row count remains bounded under message floods");
        Check(capped.CachedTextBytes < 100000, "ordinary user message bodies are not retained in the parsed cache");
        for (var i = 0; i < 80; i++) Item(bounded, "large-" + i, "agentMessage", Question(new string('问', 9000)), Now + 1000 + i);
        capped.Read();
        Check(capped.CachedTextBytes <= PaginatedCodexObserver.MaximumCachedTextBytes && capped.CacheEntryCount <= 512, "large prompts obey both byte and entry cache limits");
#endif
    }
#if OPTIMIZED_OBSERVER
    private sealed class TestClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
        internal void Advance(TimeSpan delta) => now += delta;
    }
#endif
    private static void Benchmark(string output)
    {
        Schema(Root);
        for (var i = 0; i < 128; i++) Item(Root, "item-" + i, i % 5 == 0 ? "agentMessage" : "userMessage",
            i % 5 == 0 ? Final(new string('x', 300)) : User(new string('测', i % 31 == 0 ? 40000 : 2000)), Now - 2000 + i);
        var observer = new PaginatedCodexObserver(Root);
        observer.Read(); observer.Read();
        using var process = Process.GetCurrentProcess();
        var measurements = new List<object>();
        foreach (var changing in new[] { false, true })
        {
            var before = GC.GetAllocatedBytesForCurrentThread(); var cpu = process.TotalProcessorTime;
            var watch = Stopwatch.StartNew();
            for (var i = 0; i < 40; i++)
            {
                if (changing) Update(Root, "item-0", Final("changed " + i), i + 1);
                observer.Read();
            }
            watch.Stop(); process.Refresh();
            var info = GC.GetGCMemoryInfo();
            measurements.Add(new { mode = changing ? "one-revised-item-per-poll" : "unchanged", polls = 40,
                allocatedBytesPerPoll = (GC.GetAllocatedBytesForCurrentThread() - before) / 40,
                millisecondsPerPoll = watch.Elapsed.TotalMilliseconds / 40,
                cpuMilliseconds = (process.TotalProcessorTime - cpu).TotalMilliseconds,
                privateMiB = process.PrivateMemorySize64 / 1048576d, gcCommittedMiB = info.TotalCommittedBytes / 1048576d,
                cachedEntries = Value(observer, "CacheEntryCount"), cachedTextBytes = Value(observer, "CachedTextBytes"),
                payloadsParsedLastRead = Value(observer, "PayloadsParsedLastRead") });
        }
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        File.WriteAllText(output, JsonSerializer.Serialize(new { configuration = "Release", runtime = Environment.Version.ToString(),
            rows = 128, source = "synthetic only", forcedGc = false, measurements }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine(File.ReadAllText(output));
    }
    private static object? Value(object target, string name) => target.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(target);
}
