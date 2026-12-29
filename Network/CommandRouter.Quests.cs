using Pb.Network;
using SilverPalace.Game.Quests;
using Cmd = Pb.Network.EClientServerCmds;

namespace SilverPalace.Network;

public sealed partial class CommandRouter
{
    private void RegisterQuests(QuestService quests)
    {
        Gameplay<CS_GameTime_Setup_Req, SC_GameTime_Setup_Res>(Cmd.CsGametimeSetupReq, Cmd.ScGametimeSetupRes,
            true, quests.SetTime, (_, e) => new() { Result = e });
        Gameplay<CS_GameTime_Align_Req, SC_GameTime_Align_Rsp>(Cmd.CsGametimeAlignReq, Cmd.ScGametimeAlignRsp,
            false, (ctx, _) => new() { CurTime = ctx.State.GameMinutes, CurWeather = ctx.State.Weather }, (_, _) => new());
        Gameplay<CS_Task_List, SC_Task_List>(Cmd.CsReqTaskList, Cmd.ScResTaskList, false,
            (ctx, _) => new() { TaskData = quests.Snapshot(ctx) }, (_, e) => new() { Result = e });
        Gameplay<CS_Task_Get_Req, SC_Task_Get_Rsp>(Cmd.CsTaskGetReq, Cmd.ScTaskGetRsp, false,
            quests.Get, (_, e) => new() { Result = e });
        Gameplay<CS_Task_ActionUpdate, SC_Task_ActionUpdate>(Cmd.CsTaskActionUpdate, Cmd.ScTaskActionUpdate, true,
            quests.Advance, (r, e) => new() { Result = e, TaskType = r.TaskType, ActionId = r.ActionId, MaxProgress = 1 });
        Gameplay<CS_Task_Activate_Req, SC_Task_Activate_Rsp>(Cmd.CsTaskActivateReq, Cmd.ScTaskActivateRsp, true,
            quests.Activate, (r, e) => new() { Result = e, TaskType = r.TaskType, TaskId = r.TaskId });
        Gameplay<CS_Task_Reset_Req, SC_Task_Reset_Rsp>(Cmd.CsTaskResetReq, Cmd.ScTaskResetRsp, true,
            quests.Reset, (_, e) => new() { Result = e });
        Gameplay<CS_Task_Accept_Req, SC_Task_Accept_Rsp>(Cmd.CsTaskAcceptReq, Cmd.ScTaskAcceptRsp, true,
            quests.Accept, (r, e) => new() { Result = e, TaskType = r.TaskType, TaskId = r.TaskId });
        Gameplay<CS_Task_Accept_Info_Req, SC_Task_Accept_Info_Rsp>(Cmd.CsTaskAcceptInfoReq, Cmd.ScTaskAcceptInfoRsp,
            false, quests.PendingList, (_, e) => new() { Result = e });
        Gameplay<CS_Task_Accept_Cond_Update_Req, SC_Task_Accept_Cond_Update_Rsp>(
            Cmd.CsTaskAcceptCondUpdateReq, Cmd.ScTaskAcceptCondUpdateRsp, true, quests.Report,
            (r, e) => new() { Result = e, CondId = r.CondId });
        Gameplay<CS_Task_Track_Data_Req, SC_Task_Track_Data_Rsp>(Cmd.CsTaskTrackDataReq, Cmd.ScTaskTrackDataRsp,
            false, quests.Tracked, (_, _) => new());
        Gameplay<CS_Task_Track_Req, SC_Task_Track_Rsp>(Cmd.CsTaskTrackReq, Cmd.ScTaskTrackRsp, true, quests.Track,
            (r, e) => new() { Result = e, Task = r.Task, WorldMapId = r.WorldMapId });
        Gameplay<CS_Task_Cancel_Track_Req, SC_Task_Cancel_Track_Rsp>(Cmd.CsTaskCancelTrackReq,
            Cmd.ScTaskCancelTrackRsp, true, quests.CancelTrack,
            (r, e) => new() { Result = e, Task = r.Task, WorldMapId = r.WorldMapId });
        Gameplay<CS_Task_LocalVar_Update_Req, SC_Task_LocalVar_Update_Rsp>(Cmd.CsTaskLocalVarUpdateReq,
            Cmd.ScTaskLocalVarUpdateRsp, true, quests.SetVariable,
            (r, e) => new() { Result = e, TaskType = r.TaskType, TaskId = r.TaskId, VarId = r.VarId });
        Gameplay<CS_SavePoint_Unlock, SC_SavePoint_Unlock>(Cmd.CsSavepointUnlock, Cmd.ScSavepointUnlock, true,
            quests.UnlockSavepoint, (r, e) => new() { Result = e, SavepointId = r.SavepointId });
        Gameplay<CS_SavePoint_Sync, SC_SavePoint_Sync>(Cmd.CsSavepointSync, Cmd.ScSavepointSync, true,
            quests.SyncSavepoint, (r, e) => new() { Result = e, SavepointId = r.SavepointId });
    }
}
