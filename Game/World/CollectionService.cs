using Pb.Network;
using Pb.Resource;
using SilverPalace.Diagnostics.Replay;
using SilverPalace.Game.Player;
using SilverPalace.Game.Quests;
using SilverPalace.Game.Systems;
using SilverPalace.Resource;
using Cmd = Pb.Network.EClientServerCmds;

namespace SilverPalace.Game.World;

public sealed class CollectionService
{
    public const int ResultSuccess = 0;
    public const int ResultNotExists = 1050;
    public const int ResultInvalidOp = 1051;
    public const int ResultInvalidState = 1052;

    private readonly ITableManager _tables;
    private readonly DropService _drops;
    private readonly TimeProvider _clock;
    private readonly RegionProgressService? _regions;
    private readonly Dictionary<ulong, List<P_WorldCollectObjTable>> _byBlockId = [];
    private readonly Dictionary<ulong, List<P_WorldCollectObjTable>> _byUnlockStep = [];
    private readonly Dictionary<ulong, List<P_WorldCollectObjTable>> _byUnlockBattleOrPoi = [];
    private readonly Dictionary<uint, List<P_WorldCollectObjTable>> _byUnlockLockPick = [];
    private readonly Dictionary<ulong, (uint QuestId, int StepIndex)> _poiStepToQuest = [];
    private readonly Dictionary<uint, uint> _battleRewardGroup = [];
    private readonly Dictionary<uint, List<(uint WorldLevelLower, uint ChestCollectionId)>> _rewardGroupChests = [];

    public CollectionService(ITableManager tables, DropService drops, TimeProvider clock,
        RegionProgressService? regions = null)
    {
        _tables = tables;
        _drops = drops;
        _clock = clock;
        _regions = regions;

        if (tables.TryGet("P_WorldCollectObjTable", out _))
        {
            foreach (var row in tables.Rows<P_WorldCollectObjTable>())
            {
                AddTo(_byBlockId, row.BlockID, row);
                if (row.ClientBlockID != 0 && row.ClientBlockID != row.BlockID)
                    AddTo(_byBlockId, row.ClientBlockID, row);

                switch (row.CollectUnlockType)
                {
                    case 1:
                        foreach (var p in row.UnlockParam)
                            if (p != 0) AddTo(_byUnlockBattleOrPoi, p, row);
                        break;
                    case 2:
                        foreach (var p in row.UnlockParam)
                            if (p != 0) AddTo(_byUnlockStep, p, row);
                        break;
                    case 3:
                        foreach (var p in row.UnlockParam)
                            if (p != 0) AddTo(_byUnlockLockPick, (uint)p, row);
                        break;
                }
            }
        }

        if (tables.TryGet("P_TasksList_POIQuest", out _))
        {
            foreach (var quest in tables.Rows<P_TasksList_POIQuest>())
            {
                for (var i = 0; i < quest.Steps.Count; i++)
                    _poiStepToQuest.TryAdd(quest.Steps[i], (quest.ID, i));
            }
        }

        if (tables.TryGet("P_BattleFieldRewardTable", out var bfrTable))
        {
            foreach (var row in bfrTable.Rows)
            {
                var id = ReadUInt32(row, "ID");
                var groupId = ReadUInt32(row, "RewardGroupID");
                if (id != 0 && groupId != 0)
                    _battleRewardGroup[id] = groupId;
            }
        }

        if (tables.TryGet("P_BattleFieldRewardGroupTable", out var bfrgTable))
        {
            foreach (var row in bfrgTable.Rows)
            {
                var groupId = ReadUInt32(row, "RewardGroupID");
                var chestId = ReadUInt32(row, "ChestCollectionID");
                var wlLower = ReadUInt32(row, "WorldLevelLowerLimit");
                if (groupId == 0 || chestId == 0) continue;
                if (!_rewardGroupChests.TryGetValue(groupId, out var list))
                    _rewardGroupChests[groupId] = list = [];
                list.Add((wlLower, chestId));
            }
            foreach (var list in _rewardGroupChests.Values)
                list.Sort(static (a, b) => a.WorldLevelLower.CompareTo(b.WorldLevelLower));
        }
    }

    private static uint ReadUInt32(TableRow row, string col) =>
        row.TryGet<uint>(col, out var u) ? u :
        row.TryGet<int>(col, out var i) && i >= 0 ? (uint)i : 0u;

    private static void AddTo<TKey>(Dictionary<TKey, List<P_WorldCollectObjTable>> map, TKey key,
        P_WorldCollectObjTable row) where TKey : notnull
    {
        if (!map.TryGetValue(key, out var list))
            map[key] = list = [];
        list.Add(row);
    }

    public bool IsUnlocked(GameplayState state, P_WorldCollectObjTable row)
    {
        if (row.CollectUnlockType == 0) return true;
        if (state.UnlockedWorldObjects.Contains(row.ID)) return true;

        switch (row.CollectUnlockType)
        {
            case 1:
                foreach (var p in row.UnlockParam)
                {
                    var id = (uint)p;
                    if (state.Quests.Finished.Contains(new(2, id)) || state.Quests.Finished.Contains(new(1, id)))
                        return true;
                }
                return false;
            case 2:
                foreach (var p in row.UnlockParam)
                {
                    if (!_poiStepToQuest.TryGetValue(p, out var info)) continue;
                    if (state.Quests.Finished.Contains(new(2, info.QuestId))) return true;
                    var active = state.Quests.Active.Find(t => t.Key == new QuestKey(2, info.QuestId));
                    if (active != null && _tables.TryGet<P_TasksList_POIQuest>(info.QuestId, out var q))
                    {
                        var curIdx = q.Steps.IndexOf(active.Step);
                        if (curIdx > info.StepIndex) return true;
                    }
                }
                return false;
            case 3:
                foreach (var p in row.UnlockParam)
                    if (state.UnlockedLockInstances.Contains((uint)p)) return true;
                return false;
            default:
                return false;
        }
    }

    public void OnQuestProgress(GameplayContext ctx, QuestKey key, ulong completedStepId, bool questFinished)
    {
        var unlocked = new List<P_WorldCollectObjTable>();
        if (_byUnlockStep.TryGetValue(completedStepId, out var byStep))
            unlocked.AddRange(byStep);
        if (questFinished && _byUnlockBattleOrPoi.TryGetValue(key.Id, out var byQuest))
            unlocked.AddRange(byQuest);
        if (unlocked.Count == 0) return;

        PushUnlocked(ctx, unlocked);
    }

    public void OnLockPicked(GameplayContext ctx, uint lockInstanceId)
    {
        ctx.State.UnlockedLockInstances.Add(lockInstanceId);
        if (_byUnlockLockPick.TryGetValue(lockInstanceId, out var rows))
            PushUnlocked(ctx, rows);
    }

    private static void PushUnlocked(GameplayContext ctx, IEnumerable<P_WorldCollectObjTable> rows)
    {
        SC_Collection_Data_Ntf? ntf = null;
        foreach (var row in rows)
        {
            if (ctx.State.CollectedWorldObjects.ContainsKey(row.ID)) continue;
            if (!ctx.State.UnlockedWorldObjects.Add(row.ID)) continue;
            ntf ??= new SC_Collection_Data_Ntf();
            ntf.NtfList.Add(BuildData(row, EnmCollectionStatus.EcsCanCollect));
        }
        if (ntf != null)
            ctx.Notify(Cmd.ScCollectionDataNtf, ntf);
    }

    public SC_Collection_Get_List GetList(GameplayContext ctx, CS_Collection_Get_List req)
    {
        var rsp = new SC_Collection_Get_List();
        if (req.BlockList.Count == 0) return rsp;
        var seen = new HashSet<ulong>();
        foreach (var blockId in req.BlockList.Distinct())
        {
            if (_byBlockId.TryGetValue(blockId, out var rows))
            {
                foreach (var row in rows)
                {
                    if (!seen.Add(row.ID)) continue;
                    if (ctx.State.CollectedWorldObjects.TryGetValue(row.ID, out var savedStatus))
                        rsp.ItemList.Add(BuildData(row, (EnmCollectionStatus)savedStatus));
                    else if (row.CollectUnlockType != 0 && IsUnlocked(ctx.State, row))
                        rsp.ItemList.Add(BuildData(row, EnmCollectionStatus.EcsCanCollect));
                }
            }
            foreach (var dyn in ctx.State.DynamicCollections.Values)
            {
                if (dyn.BlockId != blockId || dyn.Status != (int)EnmCollectionStatus.EcsCanCollect) continue;
                if (!seen.Add(dyn.UniqId)) continue;
                rsp.ItemList.Add(BuildDynamicData(dyn, EnmCollectionStatus.EcsCanCollect));
            }
        }
        return rsp;
    }

    public SC_Collection_Operate Operate(GameplayContext ctx, CS_Collection_Operate req)
    {
        if (ctx.State.DynamicCollections.TryGetValue(req.UniqId, out var dyn))
            return OperateDynamic(ctx, req, dyn);

        if (!_tables.TryGet<P_WorldCollectObjTable>(req.UniqId, out var objRow))
        {
            ctx.SessionOnly = true;
            return new SC_Collection_Operate
            {
                Result = ResultNotExists,
                CollectionItem = new OneCollectionData { UniqId = req.UniqId }
            };
        }

        if (req.Op is not (ENU_COLLECTION_OP.EnCollectionOpCollect or ENU_COLLECTION_OP.EnCollectionOpDestroy))
        {
            ctx.SessionOnly = true;
            return new SC_Collection_Operate
            {
                Result = ResultInvalidOp,
                CollectionItem = BuildData(objRow, EnmCollectionStatus.EcsCanCollect)
            };
        }

        if (ctx.State.CollectedWorldObjects.TryGetValue(req.UniqId, out var existing))
        {
            ctx.SessionOnly = true;
            return new SC_Collection_Operate
            {
                Result = ResultInvalidState,
                CollectionItem = BuildData(objRow, (EnmCollectionStatus)existing)
            };
        }

        ctx.State.UnlockedWorldObjects.Add(req.UniqId);
        var hasTpl = _tables.TryGet<P_CollectionTable>(objRow.TemplateID, out var tpl);
        var targetStatus = req.Op == ENU_COLLECTION_OP.EnCollectionOpDestroy || (hasTpl && tpl!.AutoDestroy)
            ? EnmCollectionStatus.EcsDestroyed
            : EnmCollectionStatus.EcsCollected;
        ctx.State.CollectedWorldObjects[req.UniqId] = (int)targetStatus;

        if (req.Op == ENU_COLLECTION_OP.EnCollectionOpCollect && hasTpl && tpl != null)
        {
            var resolved = _drops.ResolveCollectionTemplate(tpl);
            var reason = tpl.StaminaCost > 0
                ? EnmItemReason.EnmItemChangeCollectStamina
                : EnmItemReason.EnmItemChangeCollect;
            foreach (var (itemId, count) in resolved)
                _drops.GrantItem(ctx, itemId, count, reason);
            DropService.PushAwardShow(ctx, resolved, reason);

            if (tpl.CollectionDropID != 0)
                SpawnChildCollections(ctx, objRow, tpl.CollectionDropID);
        }

        _regions?.OnCollectionOperated(ctx, objRow);

        var now = (uint)_clock.GetUtcNow().ToUnixTimeSeconds();
        return new SC_Collection_Operate
        {
            Result = ResultSuccess,
            CollectionItem = BuildData(objRow, targetStatus, now)
        };
    }

    private SC_Collection_Operate OperateDynamic(GameplayContext ctx, CS_Collection_Operate req, SavedDynamicCollection dyn)
    {
        if (req.Op is not (ENU_COLLECTION_OP.EnCollectionOpCollect or ENU_COLLECTION_OP.EnCollectionOpDestroy))
        {
            ctx.SessionOnly = true;
            return new SC_Collection_Operate
            {
                Result = ResultInvalidOp,
                CollectionItem = BuildDynamicData(dyn, (EnmCollectionStatus)dyn.Status)
            };
        }

        if (dyn.Status >= (int)EnmCollectionStatus.EcsCollected)
        {
            ctx.SessionOnly = true;
            return new SC_Collection_Operate
            {
                Result = ResultInvalidState,
                CollectionItem = BuildDynamicData(dyn, (EnmCollectionStatus)dyn.Status)
            };
        }

        var hasTpl = _tables.TryGet<P_CollectionTable>(dyn.CfgId, out var tpl);
        var targetStatus = req.Op == ENU_COLLECTION_OP.EnCollectionOpDestroy || (hasTpl && tpl!.AutoDestroy)
            ? EnmCollectionStatus.EcsDestroyed
            : EnmCollectionStatus.EcsCollected;
        dyn.Status = (int)targetStatus;

        if (req.Op == ENU_COLLECTION_OP.EnCollectionOpCollect && hasTpl && tpl != null)
        {
            var resolved = _drops.ResolveCollectionTemplate(tpl);
            var reason = tpl.StaminaCost > 0
                ? EnmItemReason.EnmItemChangeCollectStamina
                : EnmItemReason.EnmItemChangeCollect;
            foreach (var (itemId, count) in resolved)
                _drops.GrantItem(ctx, itemId, count, reason);
            DropService.PushAwardShow(ctx, resolved, reason);
        }

        var now = (uint)_clock.GetUtcNow().ToUnixTimeSeconds();
        return new SC_Collection_Operate
        {
            Result = ResultSuccess,
            CollectionItem = BuildDynamicData(dyn, targetStatus, now)
        };
    }

    private void SpawnChildCollections(GameplayContext ctx, P_WorldCollectObjTable parent, uint collectionDropId)
    {
        var ntf = new SC_Collection_Data_Ntf();
        if (ReplayRngContext.Current?.TryTakeSpawnedCollections(
                EnmCollectionFromType.EcollectFromCollection, parent.ID, out var synced) == true)
        {
            foreach (var item in synced)
            {
                var uniqId = item.UniqId != 0 ? item.UniqId : ++ctx.State.NextDynamicCollectionId;
                if (uniqId > ctx.State.NextDynamicCollectionId)
                    ctx.State.NextDynamicCollectionId = uniqId;
                var saved = new SavedDynamicCollection
                {
                    UniqId = uniqId,
                    CfgId = item.CfgId,
                    Status = (int)EnmCollectionStatus.EcsCanCollect,
                    BlockId = item.BlockId != 0 ? item.BlockId : parent.BlockID,
                    FromType = (int)EnmCollectionFromType.EcollectFromCollection,
                    FromId = parent.ID,
                    X = item.Location?.X ?? (int)Math.Round(parent.PosX),
                    Y = item.Location?.Y ?? (int)Math.Round(parent.PosY),
                    Z = item.Location?.Z ?? (int)Math.Round(parent.PosZ)
                };
                ctx.State.DynamicCollections[uniqId] = saved;
                ntf.NtfList.Add(BuildDynamicData(saved, EnmCollectionStatus.EcsCanCollect));
            }
        }
        else
        {
            var chosenTemplates = _drops.RollCollectionDropTemplates(collectionDropId);
            foreach (var cfgId in chosenTemplates)
            {
                var uniqId = ++ctx.State.NextDynamicCollectionId;
                var saved = new SavedDynamicCollection
                {
                    UniqId = uniqId,
                    CfgId = cfgId,
                    Status = (int)EnmCollectionStatus.EcsCanCollect,
                    BlockId = parent.BlockID,
                    FromType = (int)EnmCollectionFromType.EcollectFromCollection,
                    FromId = parent.ID,
                    X = (int)Math.Round(parent.PosX),
                    Y = (int)Math.Round(parent.PosY),
                    Z = (int)Math.Round(parent.PosZ)
                };
                ctx.State.DynamicCollections[uniqId] = saved;
                ntf.NtfList.Add(BuildDynamicData(saved, EnmCollectionStatus.EcsCanCollect));
            }
        }

        if (ntf.NtfList.Count > 0)
            ctx.Notify(Cmd.ScCollectionDataNtf, ntf);
    }

    public bool OnBattleLeft(GameplayContext ctx, CS_Leave_Battle req)
    {
        if (req.BattleResult != EBattleResultType.EnmBattleResultTypeSuccess)
            return false;

        var ntf = new SC_Collection_Data_Ntf();
        if (ReplayRngContext.Current?.TryTakeSpawnedCollections(
                EnmCollectionFromType.EcollectFromBattle, req.BattleFieldId, out var synced) == true)
        {
            foreach (var item in synced)
            {
                var uniqId = item.UniqId != 0 ? item.UniqId : ++ctx.State.NextDynamicCollectionId;
                if (uniqId > ctx.State.NextDynamicCollectionId)
                    ctx.State.NextDynamicCollectionId = uniqId;
                var saved = new SavedDynamicCollection
                {
                    UniqId = uniqId,
                    CfgId = item.CfgId,
                    Status = (int)EnmCollectionStatus.EcsCanCollect,
                    BlockId = item.BlockId != 0 ? item.BlockId : (req.BattleEndInfo?.BlockId ?? ctx.Map?.Id ?? 0),
                    FromType = (int)EnmCollectionFromType.EcollectFromBattle,
                    FromId = item.FromId != 0 ? item.FromId : req.BattleFieldId,
                    X = item.Location?.X ?? req.BattleEndInfo?.Vector3?.X ?? 0,
                    Y = item.Location?.Y ?? req.BattleEndInfo?.Vector3?.Y ?? 0,
                    Z = item.Location?.Z ?? req.BattleEndInfo?.Vector3?.Z ?? 0
                };
                ctx.State.DynamicCollections[uniqId] = saved;
                ntf.NtfList.Add(BuildDynamicData(saved, EnmCollectionStatus.EcsCanCollect));
            }
        }
        else if (_battleRewardGroup.TryGetValue(req.BattleFieldId, out var groupId) &&
                 _rewardGroupChests.TryGetValue(groupId, out var tiers) && tiers.Count > 0)
        {
            var wl = Math.Max(1u, ctx.State.WorldLevel);
            var chestCfgId = tiers[0].ChestCollectionId;
            foreach (var (lower, cfg) in tiers)
            {
                if (lower <= wl) chestCfgId = cfg;
            }
            var uniqId = ++ctx.State.NextDynamicCollectionId;
            var saved = new SavedDynamicCollection
            {
                UniqId = uniqId,
                CfgId = chestCfgId,
                Status = (int)EnmCollectionStatus.EcsCanCollect,
                BlockId = req.BattleEndInfo?.BlockId ?? ctx.Map?.Id ?? 0,
                FromType = (int)EnmCollectionFromType.EcollectFromBattle,
                FromId = req.BattleFieldId,
                X = req.BattleEndInfo?.Vector3?.X ?? 0,
                Y = req.BattleEndInfo?.Vector3?.Y ?? 0,
                Z = req.BattleEndInfo?.Vector3?.Z ?? 0
            };
            ctx.State.DynamicCollections[uniqId] = saved;
            ntf.NtfList.Add(BuildDynamicData(saved, EnmCollectionStatus.EcsCanCollect));
        }

        if (ntf.NtfList.Count == 0) return false;
        ctx.Notify(Cmd.ScCollectionDataNtf, ntf);
        return true;
    }

    private static OneCollectionData BuildDynamicData(SavedDynamicCollection dyn, EnmCollectionStatus status, uint statusTime = 0)
    {
        var location = new Vector3Int { X = dyn.X, Y = dyn.Y, Z = dyn.Z };
        return new OneCollectionData
        {
            UniqId = dyn.UniqId,
            CfgId = dyn.CfgId,
            Status = status,
            StatusTime = statusTime,
            BlockId = dyn.BlockId,
            Location = location,
            FromType = (EnmCollectionFromType)dyn.FromType,
            FromId = dyn.FromId,
            FromLocation = location.Clone()
        };
    }

    public static OneCollectionData BuildData(P_WorldCollectObjTable row, EnmCollectionStatus status, uint statusTime = 0)
    {
        var location = new Vector3Int
        {
            X = (int)Math.Round(row.PosX),
            Y = (int)Math.Round(row.PosY),
            Z = (int)Math.Round(row.PosZ)
        };
        return new OneCollectionData
        {
            UniqId = row.ID,
            CfgId = row.TemplateID,
            Status = status,
            StatusTime = statusTime,
            BlockId = row.BlockID,
            Location = location,
            Rotation = new Rotator
            {
                Pitch = (int)Math.Round(row.Pitch),
                Yaw = (int)Math.Round(row.Direction),
                Roll = (int)Math.Round(row.Roll)
            },
            FromType = EnmCollectionFromType.EcollectFromTable,
            FromLocation = location.Clone()
        };
    }
}
