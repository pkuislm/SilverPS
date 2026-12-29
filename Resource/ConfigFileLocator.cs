namespace SilverPalace.Resource;

public static class ConfigFileLocator
{
    public static string? TryResolve(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            return null;

        var local = Path.Combine(AppContext.BaseDirectory, "config", fileName);
        if (File.Exists(local))
            return local;

        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            var direct = Path.Combine(dir.FullName, "config", fileName);
            if (File.Exists(direct))
                return direct;

            var serverConfig = Path.Combine(dir.FullName, "SPServer", "config", fileName);
            if (File.Exists(serverConfig))
                return serverConfig;
        }

        return null;
    }
}
