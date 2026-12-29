using Pb.Network;
using SilverPalace.Game.Motives;
using Cmd = Pb.Network.EClientServerCmds;

namespace SilverPalace.Network;

public sealed partial class CommandRouter
{
    private void RegisterMotives(MotiveService service)
    {
        Gameplay<CS_Motive_Query, SC_Motive_Query>(Cmd.CsMotiveQuery, Cmd.ScMotiveQuery,
            false, service.Query, (r, e) => new() { Result = e, PageCur = r.Page });
        Gameplay<CS_Motive_Equip, SC_Motive_Equip>(Cmd.CsMotiveEquip, Cmd.ScMotiveEquip, true,
            service.Equip, (r, e) => new() { Result = e, InstId = r.InstId, MotiveUniqId = r.MotiveUniqId });
        Gameplay<CS_Motive_Unequip, SC_Motive_Unequip>(Cmd.CsMotiveUnequip, Cmd.ScMotiveUnequip, true,
            service.Unequip, (r, e) => new() { Result = e, InstId = r.InstId, MotiveUniqId = r.MotiveUniqId });
        Gameplay<CS_Motive_Lock, SC_Motive_Lock>(Cmd.CsMotiveLock, Cmd.ScMotiveLock,
            true, service.Lock, (r, e) => new() { Result = e, MotiveUniqId = r.MotiveUniqId });
        Gameplay<CS_Motive_LevelUp, SC_Motive_LevelUp>(Cmd.CsMotiveLeveup, Cmd.ScMotiveLeveup,
            true, service.LevelUp, (r, e) => new() { Result = e, MotiveUniqId = r.MotiveUniqId });
        Gameplay<CS_Motive_Break, SC_Motive_Break>(Cmd.CsMotiveBreak, Cmd.ScMotiveBreak,
            true, service.Break, (r, e) => new() { Result = e, MotiveUniqId = r.MotiveUniqId });
        Gameplay<CS_Motive_RefineUp, SC_Motive_RefineUp>(Cmd.CsMotiveRefineup, Cmd.ScMotiveRefineup,
            true, service.Refine, (r, e) => new() { Result = e, MotiveUniqId = r.MotiveUniqId });
        Gameplay<CS_Motive_Decompose, SC_Motive_Decompose>(Cmd.CsMotiveDecompose, Cmd.ScMotiveDecompose, true,
            (ctx, r) => new() { RecycleItems = { service.Decompose(ctx, r.MotiveUniqIds) } }, (_, e) => new() { Result = e });
        Gameplay<CS_Decompose_Motive, SC_Decompose_Motive>(Cmd.CsDecomposeMotive, Cmd.ScDecomposeMotive, true,
            (ctx, r) => new() { RewardItems = { service.Decompose(ctx, r.MotiveUniqIds) } }, (_, e) => new() { Result = e });
        Gameplay<CS_Motive_Change_Skin_Req, SC_Motive_Change_Skin_Rsp>(Cmd.CsMotiveChangeSkinReq,
            Cmd.ScMotiveChangeSkinRsp, true, service.Skin,
            (r, e) => new() { Result = e, MotiveUniqId = r.MotiveUniqId, SkinId = r.SkinId });
    }
}
