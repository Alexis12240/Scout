using System.Text.Json;
using Scout.Core;

static class DiagnosticEventLogChecks
{
    public static async Task Run(Action<bool, string> check)
    {
        string folder = Path.Combine(Path.GetTempPath(), "Scout-DiagLog-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            CheckPrivacyBoundary(folder, check);
            CheckBoundedRotationAndTolerantRead(folder, check);
            await CheckQueuedRecordAndUnusableDirectory(folder, check);
        }
        finally
        {
            try { Directory.Delete(folder, true); } catch (IOException) { }
        }
    }

    static void CheckPrivacyBoundary(string root, Action<bool, string> check)
    {
        string dir = Path.Combine(root, "privacy");
        string secretPath = @"C:\Users\alice\Documentos privados\nómina.pdf";
        string uncPath = @"\\server\share\secreto.docx";
        string secretQuery = "consulta secreta usuario";

        var error = new InvalidOperationException($"Failed reading {secretPath} for {secretQuery}");
        var entry = DiagnosticEventLog.Create(
            origin: secretPath,
            component: "IndexStore",
            transition: secretQuery,
            reasonCode: uncPath,
            error: error,
            elapsedMs: 42,
            processedCount: 10,
            pendingCount: 0,
            retainedCount: 2,
            blockedCount: 1);

        check(DiagnosticEventLog.Append(dir, entry), "DiagnosticEventLog appends structured entry");
        string raw = File.ReadAllText(Path.Combine(dir, DiagnosticEventLog.FileName));
        check(!raw.Contains("alice", StringComparison.OrdinalIgnoreCase)
            && !raw.Contains("nómina", StringComparison.OrdinalIgnoreCase)
            && !raw.Contains("secreto", StringComparison.OrdinalIgnoreCase)
            && !raw.Contains(secretQuery, StringComparison.OrdinalIgnoreCase)
            && !raw.Contains("Failed reading", StringComparison.OrdinalIgnoreCase),
            "DiagnosticEventLog never stores document paths, UNC paths, queries, or exception messages");

        using var doc = JsonDocument.Parse(raw.Trim());
        var rootEl = doc.RootElement;
        check(rootEl.GetProperty("Origin").GetString() == "redacted"
            && rootEl.GetProperty("Component").GetString() == "IndexStore"
            && rootEl.GetProperty("Transition").GetString() == "redacted"
            && rootEl.GetProperty("ReasonCode").GetString() == "redacted"
            && rootEl.GetProperty("ExceptionType").GetString() == typeof(InvalidOperationException).FullName
            && rootEl.GetProperty("ElapsedMs").GetInt64() == 42
            && rootEl.GetProperty("RetainedCount").GetInt32() == 2
            && rootEl.GetProperty("BlockedCount").GetInt32() == 1,
            "DiagnosticEventLog retains sanitized component, exception class, elapsed ms, and counters");

        string summary = DiagnosticEventLog.Summarize(entry);
        check(summary.Contains("IndexStore", StringComparison.Ordinal)
            && summary.Contains(typeof(InvalidOperationException).FullName!, StringComparison.Ordinal)
            && summary.Contains("42 ms", StringComparison.Ordinal)
            && !summary.Contains("alice", StringComparison.OrdinalIgnoreCase),
            "DiagnosticEventLog.Summarize formats structured fields without leaking secrets");
    }

    static void CheckBoundedRotationAndTolerantRead(string root, Action<bool, string> check)
    {
        string dir = Path.Combine(root, "rotation");
        var entry = DiagnosticEventLog.Create(
            "extraction",
            "IndexStore",
            "retained_repair",
            "no_text",
            new IOException("simulated path C:\\secret\\file.pdf"),
            elapsedMs: 123,
            processedCount: 10,
            pendingCount: 0,
            retainedCount: 2,
            blockedCount: 0);

        for (int i = 0; i < 1500; i++)
        {
            DiagnosticEventLog.Append(dir, entry with { CapturedUtc = DateTimeOffset.UtcNow.AddTicks(i) });
        }

        var current = new FileInfo(Path.Combine(dir, DiagnosticEventLog.FileName));
        var previous = new FileInfo(Path.Combine(dir, DiagnosticEventLog.PreviousFileName));
        check(current.Exists && previous.Exists
            && current.Length <= DiagnosticEventLog.MaxFileBytes
            && previous.Length <= DiagnosticEventLog.MaxFileBytes
            && Directory.GetFiles(dir).Length == 2,
            "DiagnosticEventLog rotates cleanly into one previous file within MaxFileBytes");

        File.AppendAllText(current.FullName, "{not valid json\n");
        var recent = DiagnosticEventLog.Recent(dir, 5);
        check(recent.Count == 5 && recent[0].CapturedUtc >= recent[^1].CapturedUtc,
            "DiagnosticEventLog.Recent skips corrupt lines and returns newest first within limit");
    }

    static async Task CheckQueuedRecordAndUnusableDirectory(string root, Action<bool, string> check)
    {
        string blocked = Path.Combine(root, "not-a-directory");
        File.WriteAllText(blocked, "x");
        var entry = DiagnosticEventLog.Create("extraction", "Maintenance", "turn_failed");
        bool okBlocked = await DiagnosticEventLog.Record(entry, () => blocked);
        check(!okBlocked, "DiagnosticEventLog.Record tolerates unusable directory without faulting");

        string dir = Path.Combine(root, "queued");
        bool okQueued = await DiagnosticEventLog.Record(entry, () => dir);
        var recent = DiagnosticEventLog.Recent(dir, 4);
        check(okQueued && recent.Count == 1 && recent[0].Transition == "turn_failed",
            "DiagnosticEventLog.Record asynchronously persists entry to target directory");
    }
}
