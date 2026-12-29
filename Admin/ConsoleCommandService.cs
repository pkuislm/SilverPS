using Microsoft.Extensions.Hosting;
using SilverPalace.Logging;

namespace SilverPalace.Admin;

public sealed class ConsoleCommandService(AdminCommands commands) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (Console.IsInputRedirected)
            return Task.CompletedTask;

        return Task.Run(async () =>
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                string? line;
                try
                {
                    line = await Console.In.ReadLineAsync(stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    SpLogger.Warn($"Console input stopped: {ex.Message}", "Console");
                    break;
                }

                if (line is null)
                    break;
                if (string.IsNullOrWhiteSpace(line))
                    continue;

                var (ok, output) = await commands.ExecuteAsync(line, "console");
                if (ok)
                    SpLogger.Info(output, "Console");
                else
                    SpLogger.Warn(output, "Console");
            }
        }, stoppingToken);
    }
}
