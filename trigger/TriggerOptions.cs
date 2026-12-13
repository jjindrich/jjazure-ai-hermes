namespace JJai.EmailTrigger;

public sealed class TriggerOptions
{
    public const int MaxPdfBytes = 4 * 1024 * 1024;
    public const int MaxBodyChars = 8_000;
    public const int MaxPdfTextChars = 12_000;
    public const int MaxProcessedIds = 500;
    public const string FenceTag = "untrusted_email_data";

    public string HermesHome { get; init; } = "/opt/data";
    public string Workspace { get; init; } = "/opt/data/workspace";
    public string HermesBin { get; init; } = "/opt/hermes/.venv/bin/hermes";
    public string EmailSkill { get; init; } = "electricity-billing";
    public string ChatUserId { get; init; } = "uid:10000";
    public int HermesMaxTurns { get; init; } = 12;
    public int HermesRunBudget { get; init; } = 180;
    public bool TriggerSync { get; init; }
    public string ListenUrl { get; init; } = "http://0.0.0.0:9121";
    public string FontDir { get; init; } = "/usr/share/fonts/truetype/dejavu";

    public string InboxDir => Path.Combine(Workspace, "inbox");
    public string ProcessedFile => Path.Combine(InboxDir, ".processed.json");
    public string LogFile => Path.Combine(HermesHome, "logs", "email-trigger.log");
    public string StateDbPath => Path.Combine(HermesHome, "state.db");

    public static TriggerOptions FromEnvironment()
    {
        var hermesHome = Environment.GetEnvironmentVariable("HERMES_HOME");
        if (string.IsNullOrWhiteSpace(hermesHome))
            hermesHome = "/opt/data";

        var workspace = Environment.GetEnvironmentVariable("JJAI_WORKSPACE");
        if (string.IsNullOrWhiteSpace(workspace))
            workspace = Path.Combine(hermesHome, "workspace");

        return new TriggerOptions
        {
            HermesHome = hermesHome,
            Workspace = workspace,
            HermesBin = EnvOr("JJAI_HERMES_BIN", "/opt/hermes/.venv/bin/hermes"),
            EmailSkill = EnvOr("JJAI_EMAIL_SKILL", "electricity-billing"),
            ChatUserId = EnvOr("JJAI_CHAT_USER_ID", "uid:10000"),
            HermesMaxTurns = EnvInt("JJAI_HERMES_MAX_TURNS", 12),
            HermesRunBudget = EnvInt("JJAI_HERMES_RUN_BUDGET", 180),
            TriggerSync = Environment.GetEnvironmentVariable("JJAI_TRIGGER_SYNC") == "1",
            ListenUrl = EnvOr("JJAI_LISTEN_URL", "http://0.0.0.0:9121"),
            FontDir = EnvOr("JJAI_FONT_DIR", "/usr/share/fonts/truetype/dejavu"),
        };
    }

    private static string EnvOr(string key, string fallback)
    {
        var value = Environment.GetEnvironmentVariable(key);
        return string.IsNullOrWhiteSpace(value) ? fallback : value;
    }

    private static int EnvInt(string key, int fallback) =>
        int.TryParse(Environment.GetEnvironmentVariable(key), out var parsed) && parsed > 0 ? parsed : fallback;
}
