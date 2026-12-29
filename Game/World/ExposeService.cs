using Google.Protobuf;
using Pb.Network;
using SilverPalace.Resource;
using SilverPalace.Serialization;

namespace SilverPalace.Game.World;

public sealed class ExposeService
{
    public sealed class ExposeDefaultsDocument
    {
        public string Source { get; set; } = "";
        public Dictionary<string, string> MonsterListBySubregionB64 { get; set; } = new(StringComparer.Ordinal);
        public string LineDataB64 { get; set; } = "";
        public string RegionCountB64 { get; set; } = "";
    }

    private readonly Dictionary<ulong, SC_Expose_Get_Monster_List> _monsterLists = [];
    private readonly SC_Expose_Get_Line_Data _lineData;
    private readonly SC_Expose_Get_Region_Count _regionCount;

    public int SubregionCount => _monsterLists.Count;

    public ExposeService(string? configPath = null)
    {
        var lineData = new SC_Expose_Get_Line_Data();
        var regionCount = new SC_Expose_Get_Region_Count();

        var path = configPath ?? ConfigFileLocator.TryResolve("expose-defaults.json");
        if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
        {
            var doc = AotJson.Deserialize<ExposeDefaultsDocument>(File.ReadAllText(path), AotJson.Exact);
            if (doc != null)
            {
                foreach (var (srText, b64) in doc.MonsterListBySubregionB64)
                {
                    if (!ulong.TryParse(srText, out var sr) || string.IsNullOrEmpty(b64)) continue;
                    try
                    {
                        var bytes = Convert.FromBase64String(b64);
                        var parsed = SC_Expose_Get_Monster_List.Parser.ParseFrom(bytes);
                        parsed.Result = 0;
                        parsed.Subregion = sr;
                        _monsterLists[sr] = parsed;
                    }
                    catch { }
                }
                if (!string.IsNullOrEmpty(doc.LineDataB64))
                {
                    try
                    {
                        lineData = SC_Expose_Get_Line_Data.Parser.ParseFrom(Convert.FromBase64String(doc.LineDataB64));
                        lineData.Ret = 0;
                    }
                    catch { }
                }
                if (!string.IsNullOrEmpty(doc.RegionCountB64))
                {
                    try
                    {
                        regionCount = SC_Expose_Get_Region_Count.Parser.ParseFrom(Convert.FromBase64String(doc.RegionCountB64));
                        regionCount.Ret = 0;
                    }
                    catch { }
                }
            }
        }

        _lineData = lineData;
        _regionCount = regionCount;
    }

    public SC_Expose_Get_Monster_List GetMonsterList(ulong subregion)
    {
        if (_monsterLists.TryGetValue(subregion, out var cached))
            return cached.Clone();
        return new SC_Expose_Get_Monster_List { Result = 0, Subregion = subregion };
    }

    public SC_Expose_Get_Line_Data GetLineData() => _lineData.Clone();

    public SC_Expose_Get_Region_Count GetRegionCount() => _regionCount.Clone();
}
