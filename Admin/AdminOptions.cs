namespace SilverPalace.Admin;

public sealed class AdminOptions
{
    public const string SectionName = "Admin";

    public bool Enabled { get; set; } = true;
    public int Port { get; set; } = 5187;
    public string DataDirectory { get; set; } = "";
    public string ConfigPath { get; set; } = "";
    public int TcpPort { get; set; } = 30028;
    public int DispatchPort { get; set; } = 5186;
}
