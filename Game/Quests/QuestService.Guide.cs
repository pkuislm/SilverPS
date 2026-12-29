using System.Globalization;
using Pb.Resource;
using SilverPalace.Game.Player;
using SilverPalace.Resource;

namespace SilverPalace.Game.Quests;

public sealed partial class QuestService
{
    private readonly uint _guidePool = GuideConstant(tables, "TaskPool");
    private readonly uint _guideItem = GuideConstant(tables, "TaskItemId");

    internal uint GuidePoolId => _guidePool;
    internal uint GuideItemId => _guideItem;

    private static uint GuideConstant(ITableManager tables, string key) =>
        uint.Parse(tables.Rows<S_GachaConst>().Single(r => r.Key.ToStringUtf8() == key).Value.ToStringUtf8(),
            NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);

    // TaskStepId in S_GachaConst is stale. Match the pending server-side item objective.
    internal bool CanDrawGuide(GameplayContext ctx) =>
        !ctx.State.Characters.GuideDrawn && ctx.State.Quests.Active.Any(task => task.Activated &&
            _config.Step(task).Actions.Any(a => a.Server == 3 && a.Argument == _guideItem && a.Max == 1 &&
                (a.World == 0 || a.World == ctx.Map?.WorldId) && !task.Actions.ContainsKey(a.Id) && !ServerReady(ctx, a, false)));

    internal void CompleteGuideDraw(GameplayContext ctx)
    {
        var before = Pending(ctx.State);
        ctx.State.Characters.GuideDrawn = true;
        Resolve(ctx);
        OfferChanges(ctx, before);
    }
}
