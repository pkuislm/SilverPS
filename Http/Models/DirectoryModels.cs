using System.Text.Json;
using System.Text.Json.Serialization;

namespace SilverPalace.Http.Models;

public sealed class ServerInfoResponse
{
    [JsonPropertyName("Code")] public int Code { get; set; } = 200;
    [JsonPropertyName("ErrorMsg")] public string ErrorMsg { get; set; } = "";
    [JsonPropertyName("server_info")] public List<ServerInfoEntry> ServerInfo { get; set; } = [];
    [JsonPropertyName("auth_info")] public ServerAuthInfo AuthInfo { get; set; } = new();
}

public sealed class ServerInfoEntry
{
    [JsonPropertyName("id")] public int Id { get; set; } = 669;
    [JsonPropertyName("world_id")] public uint WorldId { get; set; } = 975;
    [JsonPropertyName("name")] public string Name { get; set; } = "prod_official_cn";
    [JsonPropertyName("addr")] public ServerEndpointAddr Addr { get; set; } = new();
    [JsonPropertyName("addrs")] public List<ServerEndpointAddr> Addrs { get; set; } = [];
    [JsonPropertyName("branch")] public string Branch { get; set; } = "1.0";
    [JsonPropertyName("private")] public int Private { get; set; }
    [JsonPropertyName("tag")] public string Tag { get; set; } = "Release";
    [JsonPropertyName("status")] public int Status { get; set; } = 1;
}

public sealed class ServerEndpointAddr
{
    [JsonPropertyName("ip")] public string Ip { get; set; } = "127.0.0.1";
    [JsonPropertyName("port")] public int Port { get; set; } = 30028;
}

public sealed class ServerAuthInfo
{
    [JsonPropertyName("phone")] public string Phone { get; set; } = "";
    [JsonPropertyName("mail")] public string Mail { get; set; } = "";
}

public sealed class QueryClientUrlResponse
{
    [JsonPropertyName("ReqResult")] public string ReqResult { get; set; } = "OK";
    [JsonPropertyName("ErrorCode")] public string ErrorCode { get; set; } = "";
    [JsonPropertyName("Ext")] public string Ext { get; set; } = "";
    [JsonPropertyName("Data")] public ClientUrlData Data { get; set; } = new();
}

public sealed class ClientUrlData
{
    [JsonPropertyName("configured")] public bool Configured { get; set; } = true;
    [JsonPropertyName("audit")] public bool Audit { get; set; }
    [JsonPropertyName("ea")] public bool Ea { get; set; }
    [JsonPropertyName("area")] public string Area { get; set; } = "CN";
    [JsonPropertyName("region")] public string Region { get; set; } = "cn_release";
    [JsonPropertyName("urls")] public Dictionary<string, RegionUrlEntry> Urls { get; set; } = new();
}

public sealed class RegionUrlEntry
{
    [JsonPropertyName("urls")] public RegionServiceUrls Urls { get; set; } = new();
    [JsonPropertyName("worlds")] public List<RegionWorldEntry> Worlds { get; set; } = [];
}

public sealed class RegionServiceUrls
{
    [JsonPropertyName("AnnouncementUrl")] public string AnnouncementUrl { get; set; } = "";
    [JsonPropertyName("GachaRecordUrl")] public string GachaRecordUrl { get; set; } = "";
    [JsonPropertyName("HotUpdateUrl")] public string HotUpdateUrl { get; set; } = "";
    [JsonPropertyName("ServerUrl")] public string ServerUrl { get; set; } = "";
}

public sealed class RegionWorldEntry
{
    [JsonPropertyName("world")] public uint World { get; set; }
    [JsonPropertyName("name")] public string Name { get; set; } = "";
}

public sealed class QueryVersionResResponse
{
    [JsonPropertyName("ReqResult")] public string ReqResult { get; set; } = "OK";
    [JsonPropertyName("ErrorCode")] public string ErrorCode { get; set; } = "";
    [JsonPropertyName("Ext")] public string Ext { get; set; } = "userid:";
    [JsonPropertyName("Data")] public List<VersionResEntry> Data { get; set; } = [];
}

public sealed class VersionResEntry
{
    [JsonPropertyName("ver")] public string Ver { get; set; } = "1.0.0.0";
    [JsonPropertyName("addr")] public string Addr { get; set; } = "";
    [JsonPropertyName("addrs")] public List<string> Addrs { get; set; } = [];
    [JsonPropertyName("enableAuth")] public bool EnableAuth { get; set; }
    [JsonPropertyName("hot_update")] public bool HotUpdate { get; set; }
    [JsonPropertyName("audit")] public bool Audit { get; set; }
    [JsonPropertyName("hasPreDownload")] public bool HasPreDownload { get; set; }
    [JsonPropertyName("totalsize")] public long TotalSize { get; set; }
    [JsonPropertyName("fileinfo")] public IReadOnlyList<JsonElement> FileInfo { get; set; } = [];
    [JsonPropertyName("zipinfo")] public IReadOnlyList<JsonElement> ZipInfo { get; set; } = [];
}

public sealed class NoticeListResponse
{
    [JsonPropertyName("code")] public int Code { get; set; } = 20000;
    [JsonPropertyName("ret")] public NoticeListRet Ret { get; set; } = new();
}

public sealed class NoticeListRet
{
    [JsonPropertyName("data")] public List<NoticeItem> Data { get; set; } = [];
}

public sealed class NoticeItem
{
    [JsonPropertyName("noticeId")] public int NoticeId { get; set; }
    [JsonPropertyName("contentList")] public List<NoticeContentItem> ContentList { get; set; } = [];
    [JsonPropertyName("noticeType")] public int NoticeType { get; set; } = 1;
    [JsonPropertyName("noticeTimerType")] public int NoticeTimerType { get; set; } = 1;
    [JsonPropertyName("pushTime")] public long PushTime { get; set; }
    [JsonPropertyName("endTimeType")] public int EndTimeType { get; set; } = 1;
    [JsonPropertyName("endTime")] public long EndTime { get; set; }
    [JsonPropertyName("loginForcePopup")] public int LoginForcePopup { get; set; }
    [JsonPropertyName("noticeStatus")] public int NoticeStatus { get; set; }
    [JsonPropertyName("isDelete")] public int IsDelete { get; set; }
    [JsonPropertyName("createTime")] public long CreateTime { get; set; }
    [JsonPropertyName("updateTime")] public long UpdateTime { get; set; }
    [JsonPropertyName("priority")] public int Priority { get; set; } = 10;
    [JsonPropertyName("redDotPush")] public bool RedDotPush { get; set; }
}

public sealed class NoticeContentItem
{
    [JsonPropertyName("languageType")] public string LanguageType { get; set; } = "zh_CN";
    [JsonPropertyName("shortTitle")] public string ShortTitle { get; set; } = "";
    [JsonPropertyName("noticeContent")] public string NoticeContent { get; set; } = "";
}
