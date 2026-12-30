using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using SilverPalace.Admin;

namespace SilverPalace.Logging;

public sealed class LogOptions
{
    public const string SectionName = "LogOptions";

    public bool Packets { get; set; } = true;
    public bool PacketWarnings { get; set; } = true;
    public bool PacketBodies { get; set; } = false;
    public bool PacketPing { get; set; } = false;
    public bool HttpRequests { get; set; } = true;
}

public static partial class SpLogger
{
    private const string Reset = "\x1b[0m";
    private const string InfoColor = "\x1b[38;2;3;252;206m";      // #03fcce
    private const string WarnColor = "\x1b[38;2;255;145;0m";      // #ff9100
    private const string ErrorColor = "\x1b[38;2;235;64;52m";     // #eb4034
    private const string DebugColor = "\x1b[38;2;122;162;247m";   // #7aa2f7
    private const string SourceColor = "\x1b[38;2;153;153;153m";  // #999999
    private const string NameColor = "\x1b[38;2;224;255;255m";    // #e0ffff
    private const string ErrorTextColor = "\x1b[38;2;145;126;126m"; // #917e7e
    private const string DimColor = "\x1b[38;2;140;150;165m";

    private static readonly object FileGate = new();
    private static readonly object ConsoleGate = new();
    private static StreamWriter? _logWriter;
    private static bool _ansiEnabled;

    public static LogOptions Options { get; set; } = new();
    public static string? LogFilePath { get; private set; }

    [GeneratedRegex(@"\x1b\[[0-9;]*m", RegexOptions.Compiled)]
    private static partial Regex AnsiRegex();

    public static void Initialize(string? logPath = null)
    {
        TryEnableVirtualTerminal();
        _ansiEnabled = !Console.IsOutputRedirected || Environment.GetEnvironmentVariable("FORCE_COLOR") == "1";

        if (string.IsNullOrWhiteSpace(logPath))
            logPath = Path.Combine(AppContext.BaseDirectory, "latest.log");

        lock (FileGate)
        {
            _logWriter?.Dispose();
            var dir = Path.GetDirectoryName(logPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            _logWriter = new StreamWriter(new FileStream(logPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite),
                new UTF8Encoding(false))
            {
                AutoFlush = true
            };
            LogFilePath = logPath;
        }
    }

    public static void Close()
    {
        lock (FileGate)
        {
            _logWriter?.Dispose();
            _logWriter = null;
        }
    }

    public static string StripAnsi(string text) => AnsiRegex().Replace(text, "");

    private static string Color(string text, string ansi) => _ansiEnabled ? $"{ansi}{text}{Reset}" : text;
    private static string ColorAlways(string text, string ansi) => $"{ansi}{text}{Reset}";

    public static void Info(string text, string? source = null, [CallerFilePath] string sourceFile = "") =>
        Emit("INFO", source ?? ShortSource(sourceFile), text, InfoColor, text);

    public static void Warn(string text, string? source = null, [CallerFilePath] string sourceFile = "") =>
        Emit("WARN", source ?? ShortSource(sourceFile), text, WarnColor, text);

    public static void Error(string text, string? source = null, [CallerFilePath] string sourceFile = "") =>
        Emit("ERROR", source ?? ShortSource(sourceFile), text, ErrorColor, ColorAlways(text, ErrorTextColor));

    public static void Debug(string text, string? source = null, [CallerFilePath] string sourceFile = "") =>
        Emit("DEBUG", source ?? ShortSource(sourceFile), text, DebugColor, ColorAlways(text, DimColor));

    public static void Packet(bool incoming, uint cmdId, string cmdName, ReadOnlySpan<byte> body,
        ulong connectionId, long? roleId, string source = "SilverGateway")
    {
        var opts = Options;
        if (!opts.Packets) return;
        var isPing = cmdId is 1 or 2 or 3 or 4 or 10035 or 10036 or 20002;
        if (isPing && !opts.PacketPing) return;

        var direction = incoming ? "Received" : "Sent";
        var coloredName = ColorAlways(cmdName, NameColor);
        var uidTag = roleId is long rid && rid > 0 ? $" [uid:{rid}]" : $" [conn:{connectionId}]";
        var text = $"{direction}: {coloredName} Id: {cmdId} with {body.Length} Bytes{ColorAlways(uidTag, DimColor)}";
        if (opts.PacketBodies && body.Length > 0)
        {
            var limit = Math.Min(body.Length, 256);
            var hex = Convert.ToHexString(body[..limit]);
            if (body.Length > limit) hex += "…";
            text += $", Body: {hex}";
        }
        Emit("INFO", source, text, InfoColor, text);
    }

    public static void ForbiddenPacket(uint cmdId, string? knownName, long? roleId, string source = "CommandRouter")
    {
        if (!Options.PacketWarnings) return;
        var label = string.IsNullOrWhiteSpace(knownName) ? "UNKNOWN" : knownName;
        var uidTag = roleId is long rid && rid > 0 ? $" [uid:{rid}]" : "";
        var text = $"Unhandled: {ColorAlways(label, WarnColor)} Id: {cmdId} -> SC_Forbidden_Cmd_Response (121){uidTag}";
        Emit("WARN", source, text, WarnColor, text);
    }

    public static void HttpDispatch(string method, string path, int statusCode, double elapsedMs, string source = "Dispatch")
    {
        if (!Options.HttpRequests) return;
        if (path == "/health" || path.StartsWith("/favicon", StringComparison.OrdinalIgnoreCase)) return;

        var statusColor = statusCode >= 500 ? ErrorColor : statusCode >= 400 ? WarnColor : InfoColor;
        var level = statusCode >= 500 ? "ERROR" : statusCode >= 400 ? "WARN" : "INFO";
        var levelColor = statusCode >= 500 ? ErrorColor : statusCode >= 400 ? WarnColor : InfoColor;
        var text = $"{ColorAlways(method, NameColor)} {path} -> {ColorAlways(statusCode.ToString(), statusColor)} ({elapsedMs:F1} ms)";
        Emit(level, source, text, levelColor, text);
    }

    private static void Emit(string level, string source, string rawForBuffer, string levelAnsi, string consoleText)
    {
        // Keep ANSI sequences inside AdminLog so Admin/Web/logs.js renders terminal colors cleanly.
        AdminLog.Add(level, source, rawForBuffer);

        var plain = StripAnsi(rawForBuffer);
        WriteFile(level, source, plain);

        var line = _ansiEnabled
            ? $"<{levelAnsi}{level}{Reset}:{SourceColor}{source}{Reset}> {consoleText}"
            : $"<{level}:{source}> {plain}";
        lock (ConsoleGate)
        {
            Console.WriteLine(line);
        }
    }

    private static void WriteFile(string level, string source, string plain)
    {
        lock (FileGate)
        {
            if (_logWriter is null) return;
            try
            {
                _logWriter.WriteLine($"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}:{source}] {plain}");
            }
            catch
            {
                // Ignore transient log file write failures.
            }
        }
    }

    private static string ShortSource(string sourceFile) => Path.GetFileNameWithoutExtension(sourceFile);

    private static void TryEnableVirtualTerminal()
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            var handle = GetStdHandle(-11); // STD_OUTPUT_HANDLE
            if (handle == IntPtr.Zero || handle == new IntPtr(-1)) return;
            if (GetConsoleMode(handle, out var mode))
                SetConsoleMode(handle, mode | 0x0004); // ENABLE_VIRTUAL_TERMINAL_PROCESSING
        }
        catch
        {
            // Console handle may not exist in detached/redirected mode.
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetStdHandle(int nStdHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetConsoleMode(IntPtr hConsoleHandle, out uint lpMode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetConsoleMode(IntPtr hConsoleHandle, uint dwMode);
}

public sealed class SpLoggerProvider(LogLevel minimumLevel = LogLevel.Information) : ILoggerProvider
{
    public ILogger CreateLogger(string categoryName) => new SpCategoryLogger(categoryName, minimumLevel);
    public void Dispose() { }

    private sealed class SpCategoryLogger(string categoryName, LogLevel minimumLevel) : ILogger
    {
        private readonly string _source = SimplifyCategory(categoryName);

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel)
        {
            if (logLevel < minimumLevel || logLevel == LogLevel.None) return false;
            if (categoryName.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal) ||
                categoryName.StartsWith("Microsoft.Hosting", StringComparison.Ordinal) ||
                categoryName.StartsWith("Microsoft.Extensions", StringComparison.Ordinal))
                return logLevel >= LogLevel.Warning;
            return true;
        }

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            var message = formatter(state, exception);
            if (exception is not null)
                message = string.IsNullOrEmpty(message) ? exception.Message : $"{message} ({exception.GetType().Name}: {exception.Message})";
            if (string.IsNullOrWhiteSpace(message)) return;

            switch (logLevel)
            {
                case LogLevel.Critical:
                case LogLevel.Error:
                    SpLogger.Error(message, _source);
                    break;
                case LogLevel.Warning:
                    SpLogger.Warn(message, _source);
                    break;
                case LogLevel.Debug:
                case LogLevel.Trace:
                    SpLogger.Debug(message, _source);
                    break;
                default:
                    SpLogger.Info(message, _source);
                    break;
            }
        }

        private static string SimplifyCategory(string category)
        {
            var dot = category.LastIndexOf('.');
            return dot >= 0 && dot + 1 < category.Length ? category[(dot + 1)..] : category;
        }
    }
}
