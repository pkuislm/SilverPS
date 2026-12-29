using Google.Protobuf;
using Pb.Network;
using SilverPalace.Game.Characters;
using SilverPalace.Game.Player;
using SilverPalace.Network.Handlers;
using SilverPalace.Resource;

namespace SilverPalace.Game.Battle;

public sealed class BattleService(ITableManager tables, CharacterService characters, TimeProvider clock)
{
    private long _nextBattleUid = clock.GetUtcNow().ToUnixTimeMilliseconds() << 8;
    private readonly MonsterAttributeCatalog _monsterAttrs = new(tables);

    public SC_Get_Battle_Data_Rsp GetBattleData(GameplayContext ctx, CS_Get_Battle_Data_Req req)
    {
        ctx.SessionOnly = true;
        var response = new SC_Get_Battle_Data_Rsp { BattleKey = req.BattleKey };
        if (req.PlayData != null)
        {
            response.PlayData = new PBBattlePlayData
            {
                Type = req.PlayData.Type,
                Id = req.PlayData.Id,
                Monsters = { req.PlayData.Monsters }
            };
            var roleId = (ulong)ctx.Player.Id;
            var worldLevel = Math.Max(1u, ctx.State.WorldLevel);
            foreach (var attrId in req.PlayData.AttrIds)
            {
                var fields = _monsterAttrs.BuildRow(attrId, worldLevel);
                var payload = BattleDataCipher.EncodeRow(fields);
                var cipher = BattleDataCipher.Encrypt(roleId, GameHandlers.ServerWorldId, attrId, payload);
                response.Data.Add(new PBBattleData
                {
                    AttrId = attrId,
                    Data = ByteString.CopyFrom(cipher)
                });
            }
        }
        return response;
    }

    public SC_Enter_Battle EnterBattle(GameplayContext ctx, CS_Enter_Battle req)
    {
        var battleUid = unchecked((ulong)Interlocked.Increment(ref _nextBattleUid));
        var randomSeed = (uint)Random.Shared.NextInt64(1, uint.MaxValue);
        ctx.SessionOnly = true;
        ctx.AfterCommit(() => ctx.Player.ActiveBattleUid = battleUid);
        return new SC_Enter_Battle
        {
            BattleUid = battleUid,
            BattleType = req.BattleType,
            BattleFieldId = req.BattleFieldId,
            RandomSeed = randomSeed,
            BlackboardGroup = req.BlackboardGroup
        };
    }

    public SC_Start_Battle StartBattle(GameplayContext ctx, CS_Start_Battle req)
    {
        ctx.SessionOnly = true;
        return new SC_Start_Battle
        {
            BattleUid = req.BattleUid,
            BattleType = req.BattleType,
            BattleFieldId = req.BattleFieldId
        };
    }

    public SC_Leave_Battle LeaveBattle(GameplayContext ctx, CS_Leave_Battle req)
    {
        var persistedChanged = false;
        foreach (var info in req.CharacterData)
        {
            OwnedCharacter? target = null;
            var isTrial = false;
            if (ctx.State.Characters.Owned.TryGetValue(info.InstId, out var owned))
                target = owned;
            else if (ctx.Player.TeamSession.Trials.TryGetValue(info.InstId, out var trial))
            {
                target = trial.Character;
                isTrial = true;
            }
            if (target == null) continue;
            if (info.CurrentHp > 0) target.CurrentHp = info.CurrentHp;
            if (info.PermanentLiquid >= 0) target.PermanentLiquid = info.PermanentLiquid;
            characters.NotifyAttributesBefore(ctx, target);
            if (!isTrial) persistedChanged = true;
        }
        foreach (var liq in req.CharacterTemporaryLiquid)
        {
            if (ctx.State.Characters.Owned.TryGetValue(liq.CharaUid, out var owned))
            {
                owned.TemporaryLiquid = liq.Value;
                persistedChanged = true;
            }
            else if (ctx.Player.TeamSession.Trials.TryGetValue(liq.CharaUid, out var trial))
            {
                trial.Character.TemporaryLiquid = liq.Value;
            }
        }
        if (req.BattleResult == EBattleResultType.EnmBattleResultTypeSuccess && ctx.State.MealBuffs.Count > 0)
        {
            foreach (var id in ctx.State.MealBuffs.Keys.ToArray())
            {
                var buff = ctx.State.MealBuffs[id];
                var left = buff.LeftBattle - 1;
                if (left <= 0) ctx.State.MealBuffs.Remove(id);
                else ctx.State.MealBuffs[id] = buff with { LeftBattle = left };
            }
            persistedChanged = true;
        }
        if (!persistedChanged) ctx.SessionOnly = true;
        ctx.AfterCommit(() =>
        {
            if (ctx.Player.ActiveBattleUid == req.BattleUid) ctx.Player.ActiveBattleUid = 0;
        });
        return new SC_Leave_Battle
        {
            BattleUid = req.BattleUid,
            BattleType = req.BattleType,
            BattleFieldId = req.BattleFieldId,
            BattleResult = req.BattleResult
        };
    }

    public SC_Clear_Battle_Data_Rsp ClearBattleData(GameplayContext ctx, CS_Clear_Battle_Data_Req req)
    {
        ctx.SessionOnly = true;
        return new SC_Clear_Battle_Data_Rsp();
    }

    public SC_Pause_Battle PauseBattle(GameplayContext ctx, CS_Pause_Battle req)
    {
        ctx.SessionOnly = true;
        return new SC_Pause_Battle
        {
            Result = 0,
            BattleUid = req.BattleUid,
            BattleType = req.BattleType,
            BattleFieldId = req.BattleFieldId,
            Pause = req.Pause
        };
    }

    public SC_All_Battle_Data_Rsp AllBattleData(GameplayContext ctx, CS_All_Battle_Data_Req req)
    {
        ctx.SessionOnly = true;
        return new SC_All_Battle_Data_Rsp { Result = 0 };
    }

    public SC_Battle_Verify_Switch_Query_Rsp VerifySwitch(GameplayContext ctx, CS_Battle_Verify_Switch_Query_Req req)
    {
        ctx.SessionOnly = true;
        return new SC_Battle_Verify_Switch_Query_Rsp { ReportEnabled = false };
    }

    public SC_Battle_Log_Report LogReport(GameplayContext ctx, CS_Battle_Log_Report req)
    {
        ctx.SessionOnly = true;
        return new SC_Battle_Log_Report { BattleUid = req.BattleUid, SegmentId = req.SegmentId };
    }
}
