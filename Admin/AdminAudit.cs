using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace SilverPalace.Admin;

public sealed record AdminAuditEntry(
    DateTimeOffset Time,
    string Action,
    string Target,
    string Detail,
    bool Ok);

public sealed class AdminAudit
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly object _gate = new();
    private readonly string _path;

    public AdminAudit(AdminOptions options)
        : this(ResolveDataDir(options))
    {
    }

    public AdminAudit(string adminDataDir)
    {
        var dir = Path.GetFullPath(adminDataDir);
        Directory.CreateDirectory(dir);
        _path = Path.Combine(dir, "audit.jsonl");
    }

    public string FilePath => _path;

    public void Record(string action, string target, string detail = "", bool ok = true)
    {
        var entry = new AdminAuditEntry(
            DateTimeOffset.Now,
            action ?? "",
            target ?? "",
            detail.Length > 2000 ? detail[..2000] + "…" : detail,
            ok);
        var line = SilverPalace.Serialization.AotJson.Serialize(entry, SilverPalace.Serialization.AotJson.Camel) + Environment.NewLine;

        lock (_gate)
        {
            try
            {
                var dir = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);
                File.AppendAllText(_path, line, Utf8NoBom);
            }
            catch
            {
                // Audit logging should not crash the admin request handler.
            }
        }
    }

    public AdminAuditEntry[] Recent(int limit = 200)
    {
        var clamped = Math.Clamp(limit, 1, 1000);
        lock (_gate)
        {
            if (!File.Exists(_path))
                return [];

            string[] lines;
            try
            {
                lines = File.ReadAllLines(_path, Utf8NoBom);
            }
            catch
            {
                return [];
            }

            var result = new List<AdminAuditEntry>(Math.Min(clamped, lines.Length));
            for (var i = lines.Length - 1; i >= 0 && result.Count < clamped; i--)
            {
                var line = lines[i];
                if (string.IsNullOrWhiteSpace(line))
                    continue;
                try
                {
                    var entry = SilverPalace.Serialization.AotJson.Deserialize<AdminAuditEntry>(line, SilverPalace.Serialization.AotJson.Camel);
                    if (entry is not null)
                        result.Add(entry);
                }
                catch (JsonException)
                {
                    // Skip malformed lines.
                }
            }
            return result.ToArray();
        }
    }

    private static string ResolveDataDir(AdminOptions options) =>
        string.IsNullOrWhiteSpace(options.DataDirectory)
            ? Path.Combine(AppContext.BaseDirectory, "run", "admin")
            : options.DataDirectory;
}
