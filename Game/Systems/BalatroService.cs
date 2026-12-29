using Google.Protobuf;
using Pb.Network;
using SilverPalace.Game.Player;

namespace SilverPalace.Game.Systems;

public sealed class BalatroService
{
    private static BalatroRunInfo ToRunInfo(SavedBalatroState b) => new()
    {
        RunUid = b.InRun ? 1UL : 0UL,
        RunStatus = b.InRun ? 1u : 0u,
        LevelId = b.LevelId,
        RoundIndex = b.BlindIndex,
        Gold = (int)b.Gold,
        ClientSnapshot = string.IsNullOrEmpty(b.SnapshotJson)
            ? ByteString.Empty
            : ByteString.CopyFrom(Convert.FromBase64String(b.SnapshotJson))
    };

    public SC_Balatro_Query_Rsp Query(GameplayContext ctx)
    {
        var b = ctx.State.Balatro;
        return new SC_Balatro_Query_Rsp
        {
            Result = 0,
            HasRun = b.InRun,
            RunInfo = ToRunInfo(b),
            PassLevels = { b.ClearedLevels.Order() }
        };
    }

    public SC_Balatro_Start_Rsp Start(GameplayContext ctx, CS_Balatro_Start_Req req)
    {
        var b = ctx.State.Balatro;
        b.InRun = true;
        b.LevelId = req.LevelId;
        b.BlindIndex = 1;
        b.Gold = 4;
        b.SnapshotJson = "";
        return new SC_Balatro_Start_Rsp { Result = 0, RunInfo = ToRunInfo(b) };
    }

    public SC_Balatro_BlindStart_Rsp BlindStart(GameplayContext ctx, CS_Balatro_BlindStart_Req req)
    {
        if (!req.ClientSnapshot.IsEmpty)
            ctx.State.Balatro.SnapshotJson = req.ClientSnapshot.ToBase64();
        return new SC_Balatro_BlindStart_Rsp { Result = 0, BlindUid = Math.Max(1u, ctx.State.Balatro.BlindIndex) };
    }

    public SC_Balatro_BlindEnd_Rsp BlindEnd(GameplayContext ctx, CS_Balatro_BlindEnd_Req req)
    {
        var b = ctx.State.Balatro;
        if (req.IsWin) b.BlindIndex++;
        var nextGold = (long)b.Gold + req.GoldDelta;
        b.Gold = (uint)Math.Max(0, nextGold);
        if (!req.ClientSnapshot.IsEmpty)
            b.SnapshotJson = req.ClientSnapshot.ToBase64();
        return new SC_Balatro_BlindEnd_Rsp { Result = 0, RunInfo = ToRunInfo(b) };
    }

    public SC_Balatro_ShopBuy_Rsp ShopBuy(GameplayContext ctx) =>
        new() { Result = 0, RunInfo = ToRunInfo(ctx.State.Balatro) };

    public SC_Balatro_ShopRefresh_Rsp ShopRefresh(GameplayContext ctx) =>
        new() { Result = 0, RunInfo = ToRunInfo(ctx.State.Balatro) };

    public SC_Balatro_UseItem_Rsp UseItem(GameplayContext ctx) =>
        new() { Result = 0, RunInfo = ToRunInfo(ctx.State.Balatro) };

    public SC_Balatro_SellItem_Rsp SellItem(GameplayContext ctx) =>
        new() { Result = 0, RunInfo = ToRunInfo(ctx.State.Balatro) };

    public SC_Balatro_Quit_Rsp Quit(GameplayContext ctx)
    {
        ctx.State.Balatro.InRun = false;
        ctx.State.Balatro.SnapshotJson = "";
        return new SC_Balatro_Quit_Rsp { Result = 0 };
    }

    public SC_Balatro_End_Rsp End(GameplayContext ctx, CS_Balatro_End_Req req)
    {
        var b = ctx.State.Balatro;
        if (req.FailReason == EnmBalatroFailReason.BalatroFailReasonNone)
        {
            if (b.LevelId != 0) b.ClearedLevels.Add(b.LevelId);
            b.PassCount++;
            ctx.State.BalatroPassCount = b.PassCount;
        }
        b.InRun = false;
        b.SnapshotJson = "";
        return new SC_Balatro_End_Rsp { Result = 0 };
    }

    public SC_Balatro_SyncSnapshot_Rsp SyncSnapshot(GameplayContext ctx, CS_Balatro_SyncSnapshot_Req req)
    {
        if (!req.ClientSnapshot.IsEmpty)
            ctx.State.Balatro.SnapshotJson = req.ClientSnapshot.ToBase64();
        return new SC_Balatro_SyncSnapshot_Rsp { Result = 0 };
    }

    public SC_Balatro_HellContinue_Rsp HellContinue(GameplayContext ctx) =>
        new() { Result = 0, RunInfo = ToRunInfo(ctx.State.Balatro) };

    public SC_Balatro_ShopSyncInventory_Rsp SyncInventory(GameplayContext ctx) =>
        new() { Result = 0, RunInfo = ToRunInfo(ctx.State.Balatro) };
}
