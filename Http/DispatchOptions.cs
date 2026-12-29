namespace SilverPalace.Http;

public sealed class DispatchOptions
{
    public const string SectionName = "Dispatch";

    public bool Enabled { get; set; } = true;
    public bool AutoCreateAccount { get; set; } = true;
    public bool RequireTokenForServerInfo { get; set; }
    public int ServerId { get; set; } = 669;
    public uint WorldId { get; set; } = 975;
    public string ServerName { get; set; } = "prod_official_cn";
    public string DisplayServerName { get; set; } = "官方服";
    public string PublicHost { get; set; } = "";
    public int SilverPort { get; set; } = 30028;
    public string Branch { get; set; } = "1.0";
    public string Tag { get; set; } = "Release";
    public string EnvName { get; set; } = "Pd-Release-CN";
    public string LysKeyFile { get; set; } = "";
    public string LysPrivateKeyPem { get; set; } = "";
    public string CubeAppId { get; set; } = "484055296239488632";
    public string CubeKeyId { get; set; } = "4394fc7a-cf63-4ab4-9f2f-2357e795c19d";
    public string CubeKey { get; set; } = "c118fbadd5414681";
    public bool HotUpdateProxyEnabled { get; set; } = true;
    public string OfficialHotUpdateUrl { get; set; } = "https://pd-release-cn-hotupdate.happyelement.com.cn";
    public int HotUpdateCacheTtlSeconds { get; set; } = 60;
    public int HotUpdateProxyTimeoutSeconds { get; set; } = 15;
    public string HotUpdateCacheDirectory { get; set; } = "";
    public string OfficialHotUpdateHeiToken { get; set; } = "";
    public string OfficialHotUpdateChannelToken { get; set; } = "";
    public string OfficialHotUpdateChannelName { get; set; } = "mobile";
    public string OfficialHotUpdateAppId { get; set; } = "silver";
    public string OfficialHotUpdateAuthVer { get; set; } = "V3";
}
