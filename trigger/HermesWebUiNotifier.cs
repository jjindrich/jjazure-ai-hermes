using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace JJai.EmailTrigger;

public interface IWebUiNotifier
{
    string? Notify(string sender, string subject, string receivedAt, IReadOnlyList<SavedPdf> savedPdfs, string output);
}

public sealed partial class HermesWebUiNotifier(
    TriggerOptions options,
    ILogger<HermesWebUiNotifier>? logger = null,
    Func<string>? createSession = null)
    : IWebUiNotifier
{
    public static string StripStatusLine(string output)
    {
        var cleaned = StatusLinePrefix().Replace(output ?? string.Empty, string.Empty, 1).Trim();
        return string.IsNullOrEmpty(cleaned) ? (output ?? string.Empty).Trim() : cleaned;
    }

    public static string BuildChatTitle(string? subject, string output)
    {
        var periodMatch = BillingPeriodPattern().Match(output ?? string.Empty);
        if (periodMatch.Success)
        {
            var period = PeriodDashPattern().Replace(periodMatch.Groups[1].Value, " – ");
            return $"⚡ Faktura elektřina: {period}";
        }

        var cleanSubject = ReplyForwardPrefix().Replace(subject ?? string.Empty, string.Empty);
        cleanSubject = CollapseSpaces().Replace(cleanSubject, " ").Trim();
        if (!string.IsNullOrEmpty(cleanSubject))
        {
            if (cleanSubject.Length > 52)
                cleanSubject = cleanSubject[..49].TrimEnd() + "…";
            return $"⚡ Faktura elektřina: {cleanSubject}";
        }

        return "⚡ Faktura elektřina";
    }

    public static string BuildUserNotice(
        string sender,
        string subject,
        string receivedAt,
        IReadOnlyList<SavedPdf> savedPdfs)
    {
        var pdfs = savedPdfs.Count > 0
            ? string.Join(", ", savedPdfs.Select(p => p.Filename))
            : "žádná PDF příloha";

        return "Automaticky zpracovaný příchozí e-mail z Outlook.com (fakturace elektřiny)\n"
             + $"- **Od:** {(string.IsNullOrEmpty(sender) ? "(neuvedeno)" : sender)}\n"
             + $"- **Předmět:** {(string.IsNullOrEmpty(subject) ? "(bez předmětu)" : subject)}\n"
             + $"- **Doručeno:** {(string.IsNullOrEmpty(receivedAt) ? "(neuvedeno)" : receivedAt)}\n"
             + $"- **PDF přílohy:** {pdfs}";
    }

    /// <summary>
    /// Creates a native session through the gateway, then stores its unread notification in SQLite.
    /// Hermes's SQLite triggers automatically maintain FTS5 indexes, <c>display_order</c>, <c>message_uid</c>,
    /// and <c>sessions_list_revision</c>.
    /// </summary>
    public string? Notify(
        string sender,
        string subject,
        string receivedAt,
        IReadOnlyList<SavedPdf> savedPdfs,
        string output)
    {
        string? sessionId = null;
        try
        {
            var dbPath = options.StateDbPath;
            if (!File.Exists(dbPath))
            {
                logger?.LogWarning("Hermes state database not found at {DbPath}; skipping Web UI notification", dbPath);
                return null;
            }

            sessionId = createSession is null ? HermesGatewaySession.Create(options) : createSession();
            var title = BuildChatTitle(subject, output);
            var userNotice = BuildUserNotice(sender, subject, receivedAt, savedPdfs);
            var assistantBody = StripStatusLine(output);
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;

            var connStr = new SqliteConnectionStringBuilder
            {
                DataSource = dbPath,
                Mode = SqliteOpenMode.ReadWrite,
                DefaultTimeout = 5,
            }.ToString();

            using var conn = new SqliteConnection(connStr);
            conn.Open();

            using (var pragma = conn.CreateCommand())
            {
                pragma.CommandText = "PRAGMA busy_timeout = 5000; PRAGMA foreign_keys = ON;";
                pragma.ExecuteNonQuery();
            }

            using var tx = conn.BeginTransaction();

            using (var findTitle = conn.CreateCommand())
            {
                findTitle.Transaction = tx;
                findTitle.CommandText = "SELECT EXISTS(SELECT 1 FROM sessions WHERE title = $title)";
                var titleParameter = findTitle.Parameters.AddWithValue("$title", title);
                var baseTitle = title;
                for (var suffix = 2; Convert.ToInt64(findTitle.ExecuteScalar()) != 0; suffix++)
                {
                    title = $"{baseTitle} ({suffix})";
                    titleParameter.Value = title;
                }
            }

            using (var updateSession = conn.CreateCommand())
            {
                updateSession.Transaction = tx;
                updateSession.CommandText = """
                    UPDATE sessions
                    SET message_count = 2, title = $title, title_source = 'user',
                        last_activity_at = $lastActivityAt, last_read_at = 0.0
                    WHERE id = $id AND message_count = 0
                        AND NOT EXISTS (SELECT 1 FROM messages WHERE session_id = $id)
                        AND EXISTS (
                            SELECT 1 FROM state_meta
                            WHERE key = 'gateway.local_policy.v1:' || $id
                        );
                    """;
                updateSession.Parameters.AddWithValue("$id", sessionId);
                updateSession.Parameters.AddWithValue("$title", title);
                updateSession.Parameters.AddWithValue("$lastActivityAt", now + 0.02);
                if (updateSession.ExecuteNonQuery() != 1)
                    throw new InvalidOperationException("Native notification session is missing, unbound, or not empty.");
            }

            InsertMessage(conn, tx, sessionId, "user", userNotice, now, finishReason: null);
            InsertMessage(conn, tx, sessionId, "assistant", assistantBody, now + 0.01, finishReason: "stop");

            tx.Commit();
            logger?.LogInformation("Posted Web UI chat notification session={SessionPrefix} title={Title}",
                sessionId[..16], title);
            return sessionId;
        }
        catch (Exception ex)
        {
            logger?.LogWarning("Could not post Web UI chat notification session={SessionId}: {Error}",
                sessionId, ex.Message);
            return null;
        }
    }

    private static void InsertMessage(
        SqliteConnection conn,
        SqliteTransaction tx,
        string sessionId,
        string role,
        string content,
        double timestamp,
        string? finishReason)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO messages (session_id, role, content, timestamp, finish_reason)
            VALUES ($sessionId, $role, $content, $timestamp, $finishReason);
            """;
        cmd.Parameters.AddWithValue("$sessionId", sessionId);
        cmd.Parameters.AddWithValue("$role", role);
        cmd.Parameters.AddWithValue("$content", content);
        cmd.Parameters.AddWithValue("$timestamp", timestamp);
        cmd.Parameters.AddWithValue("$finishReason", (object?)finishReason ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    [GeneratedRegex(@"^\s*STATUS:\s*(?:ELECTRICITY_BILLING|IGNORED)\s*(?:\r?\n)+")]
    private static partial Regex StatusLinePrefix();

    [GeneratedRegex(@"\b(\d{1,2}\.\d{1,2}\.\d{4}\s*[–—-]\s*\d{1,2}\.\d{1,2}\.\d{4})\b")]
    private static partial Regex BillingPeriodPattern();

    [GeneratedRegex(@"\s*[–—-]\s*")]
    private static partial Regex PeriodDashPattern();

    [GeneratedRegex(@"^(?:(?:fw|fwd|re)\s*:\s*)+", RegexOptions.IgnoreCase)]
    private static partial Regex ReplyForwardPrefix();

    [GeneratedRegex(@"\s+")]
    private static partial Regex CollapseSpaces();
}
