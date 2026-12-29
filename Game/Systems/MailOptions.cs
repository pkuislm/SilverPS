using System.Text.Encodings.Web;
using System.Text.Json;

namespace SilverPalace.Game.Systems;

public sealed class StarterMailItemConfig
{
    public uint ItemId { get; set; }
    public uint Count { get; set; }
}

public sealed class StarterMailConfig
{
    public uint Id { get; set; }
    public bool Important { get; set; }
    public string Language { get; set; } = "zh_CN";
    public string Title { get; set; } = "";
    public string Sender { get; set; } = "";
    public string Content { get; set; } = "";
    public uint SendTime { get; set; }
    public int ExpireDays { get; set; } = 365;
    public List<StarterMailItemConfig> Items { get; set; } = [];
}

public sealed class MailOptions
{
    public const string SectionName = "Mail";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public bool EnableStarterMails { get; set; } = true;
    public string StarterMailsFile { get; set; } = "config/starter-mails.json";
    public List<StarterMailConfig> StarterMails { get; set; } = [];

    public void EnsureFileExists(string baseDirectory)
    {
        if (StarterMails.Count > 0 || string.IsNullOrWhiteSpace(StarterMailsFile)) return;
        var path = Path.IsPathRooted(StarterMailsFile)
            ? StarterMailsFile
            : Path.Combine(baseDirectory, StarterMailsFile);
        if (File.Exists(path)) return;
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(path, SilverPalace.Serialization.AotJson.Serialize(CreateOfficialDefaults(), SilverPalace.Serialization.AotJson.ExactIndented));
    }

    public List<StarterMailConfig> LoadResolvedMails(string baseDirectory)
    {
        if (!EnableStarterMails) return [];
        if (StarterMails.Count > 0) return StarterMails;
        if (string.IsNullOrWhiteSpace(StarterMailsFile)) return CreateOfficialDefaults();
        var path = Path.IsPathRooted(StarterMailsFile)
            ? StarterMailsFile
            : Path.Combine(baseDirectory, StarterMailsFile);
        if (!File.Exists(path))
        {
            EnsureFileExists(baseDirectory);
            return CreateOfficialDefaults();
        }
        var json = File.ReadAllText(path);
        return SilverPalace.Serialization.AotJson.Deserialize<List<StarterMailConfig>>(json, SilverPalace.Serialization.AotJson.ExactIndented) ?? [];
    }

    public static List<StarterMailConfig> CreateOfficialDefaults() =>
    [
        new()
        {
            Id = 1,
            Important = true,
            SendTime = 1797300000,
            ExpireDays = 365,
            Sender = "《白银之城》运营组",
            Title = "致侦探的见面礼（1/3）",
            Content = "亲爱的侦探，\n\n欢迎回到白银城！\n\n大幕方启，《白银之城》的开服庆典也随之拉开帷幕。将这座焕然一新的城市呈现在您面前，是我们一直以来最为期盼的事。在这里既有等待解开的谜题、迷雾重重的疑案，也有值得驻足的风景。希望您能在抽丝剥茧中收获推理的乐趣，也能在街巷间的每一次漫步与邂逅中，书写独属于您的故事。\n另外，我们也陆续收到了很多侦探的建议与反馈。我们将持续关注，并努力在未来为各位侦探提供更优质的体验。\n\n<S_Mail_24>【随信附赠】</>\n<S_Mail_24>· 「审视弹」×10</>\n\n希望这份心意能为您带来更多突破迷雾的契机，结识更多搭档，共同探寻这座城市的真相。",
            Items = [new() { ItemId = 21100002, Count = 10 }]
        },
        new()
        {
            Id = 3,
            Important = false,
            SendTime = 1797386400,
            ExpireDays = 365,
            Sender = "《白银之城》运营组",
            Title = "致侦探的见面礼（2/3）",
            Content = "亲爱的侦探，\n\n《白银之城》开服庆典仍在继续，感谢您一直以来的关注与支持。\n今日的庆典福利已接续送达，请查收这份为您准备的心意。\n\n<S_Mail_24>【随信附赠】</>\n<S_Mail_24>· 「解谜弹」×10</>\n\n愿这份礼物能为您的调查再添助力，陪伴您在白银城中探寻更多未知与真相。",
            Items = [new() { ItemId = 21100005, Count = 10 }]
        },
        new()
        {
            Id = 4,
            Important = false,
            SendTime = 1797669900,
            ExpireDays = 365,
            Sender = "《白银之城》运营组",
            Title = "角色「汀思黎」问题修复补偿",
            Content = "角色「汀思黎」在枪炮形态下，【三发钢弹】子弹数量不足时，未能正常退出枪炮形态的问题已通过线上更新修复。\n对于此次给侦探带来的不便，我们深表歉意。感谢侦探的耐心等待和谅解。\n<S_Mail_24>本次修复的相关补偿已随邮件发放，请您及时查收。</>",
            Items = [new() { ItemId = 770002, Count = 100 }]
        },
        new()
        {
            Id = 5,
            Important = false,
            SendTime = 1797472800,
            ExpireDays = 365,
            Sender = "《白银之城》运营组",
            Title = "致侦探的见面礼（3/3）",
            Content = "亲爱的侦探，\n\n《白银之城》开服庆典仍在继续，感谢您一直以来的关注与支持。\n今日的庆典福利已接续送达，请查收这份为您准备的心意。\n\n<S_Mail_24>【随信附赠】</>\n<S_Mail_24>· 「审视弹」×10</>\n\n愿这份礼物能为您的调查再添助力，陪伴您在白银城中探寻更多未知与真相。",
            Items = [new() { ItemId = 21100002, Count = 10 }]
        },
        new()
        {
            Id = 6,
            Important = false,
            SendTime = 1797422400,
            ExpireDays = 365,
            Sender = "法索",
            Title = "雀鸟邮政：法索的包裹",
            Content = "三年不见，你还是老样子。一遇到案件，作息就令人担忧。\n\n如果是我来劝你，大概只会换来你一句“彼此彼此”的敷衍。但作为你的主治医师，我不能放任患者如此随心所欲。\n\n还有几支多余的稳定剂，清点库存时刚好翻到，送给你了。既然你执意追查到底，至少它们能帮你保持最好的状态。别受伤。\n\n等到一切水落石出，记得按时休息。\n\n法索",
            Items = [new() { ItemId = 21308001, Count = 10 }]
        },
        new()
        {
            Id = 7,
            Important = true,
            SendTime = 1796986800,
            ExpireDays = 365,
            Sender = "《白银之城》运营组",
            Title = "「全球预约里程碑」奖励发放",
            Content = "亲爱的侦探：\n《白银之城》全球预约里程碑、官方社区渠道关注目标现已全部达成。感谢您的关注与支持！\n奖励已通过邮件发放，请您及时领取。\n\n欢迎回到白银城，期待与您在城中相遇。",
            Items =
            [
                new() { ItemId = 11051011, Count = 1 },
                new() { ItemId = 21100001, Count = 20 },
                new() { ItemId = 11201003, Count = 10 },
                new() { ItemId = 1, Count = 80000 }
            ]
        }
    ];
}
