using Pb.Network;
using SilverPalace.Game.Player;

namespace SilverPalace.Game.Systems;

public sealed class SubModesService
{
    // Hunt
    public SC_Hunt_Book_Query_Rsp GetHuntBook(GameplayContext ctx)
    {
        var book = new HuntBook();
        foreach (var hid in ctx.State.Hunt.AcceptedEntries.Order())
            book.HuntEntries.Add(new HuntEntry { HuntId = hid, Status = EnmHuntStatus.Accepted, StageId = 1 });
        foreach (var hid in ctx.State.Hunt.CompletedEntries.Order())
            book.HuntEntries.Add(new HuntEntry { HuntId = hid, Status = EnmHuntStatus.Completed, StageId = 1 });
        book.CurHuntId = ctx.State.Hunt.AcceptedEntries.FirstOrDefault();
        return new SC_Hunt_Book_Query_Rsp { Result = 0, Book = book };
    }

    public SC_Hunt_Board_Query_Rsp GetHuntBoard(GameplayContext ctx, CS_Hunt_Board_Query_Req req) =>
        new() { Result = 0, Board = new HuntBoard { BoardId = req.BoardId } };

    public SC_Hunt_Accept_Rsp AcceptHunt(GameplayContext ctx, CS_Hunt_Accept_Req req)
    {
        ctx.State.Hunt.AcceptedEntries.Add(req.HuntId);
        return new SC_Hunt_Accept_Rsp
        {
            Result = 0,
            HuntId = req.HuntId,
            AcceptType = req.AcceptType,
            BoardId = req.BoardId,
            CurHuntId = req.HuntId,
            Entry = new HuntEntry { HuntId = req.HuntId, Status = EnmHuntStatus.Accepted, StageId = 1 }
        };
    }

    public SC_Hunt_Activate_Rsp ActivateHunt(GameplayContext ctx, CS_Hunt_Activate_Req req)
    {
        ctx.State.Hunt.AcceptedEntries.Add(req.HuntId);
        return new SC_Hunt_Activate_Rsp { Result = 0, HuntId = req.HuntId };
    }

    public SC_Hunt_GiveUp_Rsp GiveUpHunt(GameplayContext ctx, CS_Hunt_GiveUp_Req req)
    {
        ctx.State.Hunt.AcceptedEntries.Remove(req.HuntId);
        return new SC_Hunt_GiveUp_Rsp { Result = 0, HuntId = req.HuntId };
    }

    public SC_Hunt_Board_Column_SpeedUp_Rsp SpeedUpHuntColumn(GameplayContext ctx, CS_Hunt_Board_Column_SpeedUp_Req req) =>
        new()
        {
            Result = 0,
            BoardId = req.BoardId,
            Column = new HuntBoardColumn { ColumnIndex = req.ColumnIndex }
        };

    public SC_Hunt_Unlock_Stage_Rsp UnlockHuntStage(GameplayContext ctx, CS_Hunt_Unlock_Stage_Req req)
    {
        ctx.State.Hunt.UnlockedStages.Add(req.StageId);
        return new SC_Hunt_Unlock_Stage_Rsp
        {
            Result = 0,
            Entry = new HuntEntry { HuntId = req.HuntId, StageId = req.StageId, Status = EnmHuntStatus.Accepted }
        };
    }

    // Silver Creatures
    public SC_Silver_Creature_Rsp GetSilverCreatures(GameplayContext ctx) =>
        new()
        {
            Result = 0,
            InstituteInfo = new SliverCreatureInstituteInfo
            {
                Level = Math.Max(1u, ctx.State.SilverCreatures.InstituteLevel)
            }
        };
}
