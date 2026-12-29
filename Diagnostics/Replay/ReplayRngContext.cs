using Pb.Network;
using Cmd = Pb.Network.EClientServerCmds;

namespace SilverPalace.Diagnostics.Replay;

/// <summary>
/// AsyncLocal-scoped RNG and minted-UID alignment context for official capture replays.
/// Active only during <c>--replay</c> (unless <c>--no-rng-sync</c> is passed), leaving
/// normal gameplay completely unaffected.
/// </summary>
public sealed class ReplayRngContext
{
    private sealed record CharacterSpawn(uint CharacterId, ulong InstId);
    private sealed record MotiveSpawn(uint MotiveId, ulong UniqId, ulong ClaimTime, bool Locked);

    private sealed class Scope(ReplayRngContext? previous) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            CurrentContext.Value = previous;
        }
    }

    private static readonly AsyncLocal<ReplayRngContext?> CurrentContext = new();
    public static ReplayRngContext? Current => CurrentContext.Value;

    private readonly List<CharacterSpawn> _newCharacters = [];
    private readonly List<MotiveSpawn> _newMotives = [];
    private readonly Queue<uint> _gachaDrawItems = new();
    private readonly List<OneCollectionData> _spawnedCollections = [];
    private readonly List<MailData> _pushedMails = [];
    private readonly Queue<List<(uint ItemId, uint Count)>> _dropItems = new();
    private readonly List<(uint ItemId, uint Count)> _extraRewardItems = [];
    private readonly List<DailyMissionItem> _dailyMissionClaims = [];
    private uint? _blindboxDropId;

    public static IDisposable? Activate(ReplayTransaction tx, bool enabled = true)
    {
        var previous = CurrentContext.Value;
        if (!enabled)
        {
            CurrentContext.Value = null;
            return new Scope(previous);
        }

        var ctx = new ReplayRngContext();
        ctx.Ingest(tx);
        CurrentContext.Value = ctx;
        return new Scope(previous);
    }

    private void Ingest(ReplayTransaction tx)
    {
        var isGacha = tx.Request.CmdId == (uint)Cmd.CsDoGachaReq;
        foreach (var pkt in tx.ExpectedNotifications)
            IngestPacket(pkt, isGacha);
        foreach (var pkt in tx.ExpectedResponses)
            IngestPacket(pkt, isGacha);
    }

    private void IngestPacket(CapturedPacket pkt, bool isGacha)
    {
        try
        {
            switch ((Cmd)pkt.CmdId)
            {
                case Cmd.ScNtfCharacterNewcomer:
                {
                    var ntf = SC_Character_Newcomer_Ntf.Parser.ParseFrom(pkt.Package.Body);
                    if (ntf.Newcomer is { CharacterId: > 0, InstId: > 0 } c)
                        _newCharacters.Add(new CharacterSpawn(c.CharacterId, c.InstId));
                    break;
                }
                case Cmd.ScMotiveAddNtf:
                {
                    var ntf = SC_Motive_Add_Ntf.Parser.ParseFrom(pkt.Package.Body);
                    foreach (var m in ntf.MotiveElems)
                    {
                        if (m.MotiveId != 0 && m.MotiveUniqId != 0)
                            _newMotives.Add(new MotiveSpawn(m.MotiveId, m.MotiveUniqId, m.ClaimTime, m.LockState != 0));
                    }
                    break;
                }
                case Cmd.ScPreciousAwardShowNtf when isGacha:
                {
                    var ntf = SC_Precious_Award_Show_Ntf.Parser.ParseFrom(pkt.Package.Body);
                    foreach (var item in ntf.Items)
                    {
                        if (item.ItemId != 0)
                            _gachaDrawItems.Enqueue(item.ItemId);
                    }
                    break;
                }
                case Cmd.ScBlindboxDrawRsp:
                {
                    var rsp = SC_Blindbox_Draw_Rsp.Parser.ParseFrom(pkt.Package.Body);
                    if (rsp.Result == 0 && rsp.DrawRecord is { DropId: > 0 } rec)
                        _blindboxDropId = rec.DropId;
                    break;
                }
                case Cmd.ScCollectionDataNtf:
                {
                    var ntf = SC_Collection_Data_Ntf.Parser.ParseFrom(pkt.Package.Body);
                    foreach (var ci in ntf.NtfList)
                    {
                        if (ci.FromType is EnmCollectionFromType.EcollectFromCollection or EnmCollectionFromType.EcollectFromBattle)
                            _spawnedCollections.Add(ci.Clone());
                    }
                    break;
                }
                case Cmd.ScAwardShowNtf:
                {
                    var ntf = SC_Award_Show_Ntf.Parser.ParseFrom(pkt.Package.Body);
                    var items = ntf.Items
                        .Where(static i => i.ItemId != 0 && i.ItemCount != 0)
                        .Select(static i => (i.ItemId, i.ItemCount))
                        .ToList();
                    if (items.Count > 0)
                        _dropItems.Enqueue(items);
                    break;
                }
                case Cmd.ScGetReward:
                {
                    var rsp = SC_Get_Reward.Parser.ParseFrom(pkt.Package.Body);
                    if (rsp.Result == 0)
                    {
                        if (rsp.Items.Count > 0)
                        {
                            var items = rsp.Items
                                .Where(static i => i.ItemId != 0 && i.ItemNum != 0)
                                .Select(static i => (i.ItemId, i.ItemNum))
                                .ToList();
                            if (items.Count > 0)
                                _dropItems.Enqueue(items);
                        }
                        foreach (var extra in rsp.ExtraItems)
                        {
                            if (extra.ItemId != 0 && extra.ItemNum != 0)
                                _extraRewardItems.Add((extra.ItemId, extra.ItemNum));
                        }
                    }
                    break;
                }
                case Cmd.ScDailyMissionActivepointClaim:
                {
                    var rsp = SC_Daily_Mission_ActivePoint_Claim.Parser.ParseFrom(pkt.Package.Body);
                    if (rsp.Result == 0 && rsp.MissionItems.Count > 0)
                    {
                        foreach (var mi in rsp.MissionItems)
                            _dailyMissionClaims.Add(mi.Clone());
                    }
                    break;
                }
                case (Cmd)20612:
                {
                    var ntf = SC_Mail_Add_Del_Nft.Parser.ParseFrom(pkt.Package.Body);
                    foreach (var m in ntf.AddMails)
                    {
                        if (m.MailId != 0)
                            _pushedMails.Add(m.Clone());
                    }
                    break;
                }
            }
        }
        catch
        {
            // Ignore malformed packets; diff engine will still report them.
        }
    }

    public bool TryTakeCharacterInstId(uint characterId, out ulong instId)
    {
        for (var i = 0; i < _newCharacters.Count; i++)
        {
            if (_newCharacters[i].CharacterId != characterId) continue;
            instId = _newCharacters[i].InstId;
            _newCharacters.RemoveAt(i);
            return true;
        }
        instId = 0;
        return false;
    }

    public bool TryTakeMotive(uint motiveId, out ulong uniqId, out ulong claimTime, out bool? locked)
    {
        for (var i = 0; i < _newMotives.Count; i++)
        {
            if (_newMotives[i].MotiveId != motiveId) continue;
            var entry = _newMotives[i];
            _newMotives.RemoveAt(i);
            uniqId = entry.UniqId;
            claimTime = entry.ClaimTime;
            locked = entry.Locked;
            return true;
        }
        uniqId = 0;
        claimTime = 0;
        locked = null;
        return false;
    }

    public bool TryTakeGachaDrawItem(out uint itemId) => _gachaDrawItems.TryDequeue(out itemId);

    public bool TryTakeBlindboxDropId(out uint dropId)
    {
        if (_blindboxDropId is uint id)
        {
            _blindboxDropId = null;
            dropId = id;
            return true;
        }
        dropId = 0;
        return false;
    }

    public bool TryTakeSpawnedCollections(
        EnmCollectionFromType fromType,
        ulong fromId,
        out List<OneCollectionData> items)
    {
        items = [];
        for (var i = _spawnedCollections.Count - 1; i >= 0; i--)
        {
            var c = _spawnedCollections[i];
            if (c.FromType == fromType && (fromId == 0 || c.FromId == fromId))
            {
                items.Add(c);
                _spawnedCollections.RemoveAt(i);
            }
        }
        if (items.Count == 0) return false;
        items.Reverse();
        return true;
    }

    public bool TryTakeDropItems(out List<(uint ItemId, uint Count)> items)
    {
        if (_dropItems.TryDequeue(out var list))
        {
            items = list;
            return true;
        }
        items = [];
        return false;
    }

    public bool TryTakePushedMails(out List<MailData> mails)
    {
        if (_pushedMails.Count == 0)
        {
            mails = [];
            return false;
        }
        mails = [.. _pushedMails];
        _pushedMails.Clear();
        return true;
    }

    public bool TryTakeExtraRewardItems(out List<(uint ItemId, uint Count)> items)
    {
        if (_extraRewardItems.Count == 0)
        {
            items = [];
            return false;
        }
        items = [.. _extraRewardItems];
        _extraRewardItems.Clear();
        return true;
    }

    public bool TryTakeDailyMissionClaims(out List<DailyMissionItem> claims)
    {
        if (_dailyMissionClaims.Count == 0)
        {
            claims = [];
            return false;
        }
        claims = [.. _dailyMissionClaims];
        _dailyMissionClaims.Clear();
        return true;
    }
}
