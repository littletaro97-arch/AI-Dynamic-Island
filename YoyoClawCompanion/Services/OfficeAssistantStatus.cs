using System.IO;

namespace YoyoClawCompanion.Services;

// Lifecycle signals only. Never project a conversation ID, title, message, or account identifier.
internal sealed record OfficeAssistantStatus(bool running, int processCount, bool foreground,
    int? conversations = null, int? recentStreams = null, long? lastActivityUnix = null,
    int? scheduledRuns = null, int? failedRuns = null)
{
    public bool busy => recentStreams > 0;
}

internal sealed class OfficeAssistantReader
{
    private readonly string database = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "QwenWorkCN", "data", "agents.db");
    private (long File, long Wal, long Size) stamp;
    private OfficeAssistantStatus? cached;
    private DateTimeOffset nextCheck;

    internal OfficeAssistantStatus ReadQwen(ApplicationLocator.ProviderPresence presence)
    {
        var current = new OfficeAssistantStatus(presence.QwenProcesses > 0, presence.QwenProcesses, presence.QwenForeground);
        if (!current.running) { cached = null; return current; }
        try
        {
            var file = new FileInfo(database);
            if (!file.Exists) return current;
            var wal = new FileInfo(database + "-wal");
            var now = DateTimeOffset.UtcNow;
            var revision = (file.LastWriteTimeUtc.Ticks, wal.LastWriteTimeUtc.Ticks, wal.Exists ? wal.Length : 0L);
            if (cached == null || revision != stamp || now >= nextCheck)
            {
                using var db = new ReadOnlySqlite(database);
                cached = ReadMetadata(db, now.ToUnixTimeSeconds());
                stamp = revision;
                nextCheck = now.AddSeconds(cached.busy ? 3 : 20);
            }
            return cached with { processCount = current.processCount, foreground = current.foreground };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        { cached = null; return current; }
    }

    internal static OfficeAssistantStatus ReadMetadata(ReadOnlySqlite db, long now)
    {
        var chats = db.Query("SELECT count(*),max(updated_at) FROM chats WHERE archived_at IS NULL AND deleted_at IS NULL")[0];
        var streams = db.Query("SELECT count(*) FROM sub_chats s JOIN chats c ON c.id=s.chat_id " +
            "WHERE c.archived_at IS NULL AND c.deleted_at IS NULL AND s.stream_id IS NOT NULL AND s.stream_id<>'' " +
            "AND s.updated_at BETWEEN ? AND ?", now - 90, now + 5)[0];
        int? runs = null, failed = null;
        try
        {
            var row = db.Query("SELECT count(*),count(CASE WHEN status IN ('failed','error') THEN 1 END) " +
                "FROM task_run_logs WHERE run_at BETWEEN ? AND ?", now - 86400, now)[0];
            runs = int.TryParse(row[0], out var total) ? total : null;
            failed = int.TryParse(row[1], out var errors) ? errors : null;
        }
        catch (InvalidOperationException) { } // Older clients may lack scheduling.
        return new(true, 0, false, int.TryParse(chats[0], out var count) ? count : null,
            int.TryParse(streams[0], out var active) ? active : null,
            long.TryParse(chats[1], out var last) ? last : null, runs, failed);
    }
}
