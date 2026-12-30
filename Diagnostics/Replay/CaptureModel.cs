using System.Text.Json;
using Google.Protobuf;
using Pb.Network;
using SilverPalace.Resource;
using Cmd = Pb.Network.EClientServerCmds;

namespace SilverPalace.Diagnostics.Replay;

public sealed record CapturedPacket(
    int Index,
    long Seq,
    long TimestampUs,
    bool FromServer,
    uint CmdId,
    CSMsgPkg Package);

public sealed class ReplayTransaction
{
    public required int Index { get; init; }
    public required CapturedPacket Request { get; init; }
    public List<CapturedPacket> ExpectedResponses { get; } = [];
    public List<CapturedPacket> ExpectedNotifications { get; } = [];
    public bool HasExpectedPrimaryResponse => ExpectedResponses.Count > 0;
}

public sealed class LoadedCapture
{
    public required string FilePath { get; init; }
    public string FileName => Path.GetFileName(FilePath);
    public List<CapturedPacket> Packets { get; } = [];
    public List<ReplayTransaction> Transactions { get; } = [];
    public ulong? RecordedRoleId { get; set; }
    public uint RecordedWorldId { get; set; } = 975;
    public string? RecordedAccountId { get; set; }
    public bool CreatesNewRole { get; set; }
    public long StartTimestampUs { get; set; }
}

public sealed class ReplayOptions
{
    public bool SeedState { get; set; } = true;
    public bool RngSync { get; set; } = true;
    public bool StrictMissing { get; set; }
    public int MaxTransactions { get; set; }
    public bool KeepDatabase { get; set; }
    public string? ReportHtmlPath { get; set; }
    public string? ReportJsonlPath { get; set; }
}

public sealed class ReplayTimeProvider : TimeProvider
{
    private DateTimeOffset _now;

    public ReplayTimeProvider(DateTimeOffset? initial = null)
    {
        _now = initial ?? DateTimeOffset.UtcNow;
    }

    public void AdvanceTo(long timestampUs)
    {
        if (timestampUs <= 0) return;
        var ms = timestampUs / 1000;
        if (ms > 0)
            _now = DateTimeOffset.FromUnixTimeMilliseconds(ms);
    }

    public override DateTimeOffset GetUtcNow() => _now;
}

public static class CaptureLoader
{
    private static readonly HashSet<uint> KeepaliveCmds = [1, 2, 3, 4];

    public static LoadedCapture Load(string filePath, ResourceCatalog catalog)
    {
        var fullPath = Path.GetFullPath(filePath);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException($"Capture file not found: {fullPath}", fullPath);

        var capture = new LoadedCapture { FilePath = fullPath };
        var lines = File.ReadLines(fullPath);
        var idx = 0;

        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (line.Length == 0) continue;

            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;

            var fromServer = root.TryGetProperty("dir", out var dirProp)
                ? string.Equals(dirProp.GetString(), "s2c", StringComparison.OrdinalIgnoreCase)
                : root.TryGetProperty("from_server", out var fsProp) && fsProp.GetBoolean();

            var seq = root.TryGetProperty("seq", out var seqProp) && seqProp.ValueKind == JsonValueKind.Number
                ? seqProp.GetInt64()
                : idx + 1;

            long tsUs = 0;
            if (root.TryGetProperty("ts_us", out var tsUsProp) && tsUsProp.ValueKind == JsonValueKind.Number)
                tsUs = tsUsProp.GetInt64();
            else if (root.TryGetProperty("sent_time", out var stProp) && stProp.ValueKind == JsonValueKind.Number)
                tsUs = stProp.GetInt64() * 1000;

            var b64 = root.TryGetProperty("data", out var dataProp) && dataProp.ValueKind == JsonValueKind.String
                ? dataProp.GetString()
                : (root.TryGetProperty("base64", out var b64Prop) && b64Prop.ValueKind == JsonValueKind.String
                    ? b64Prop.GetString()
                    : null);
            if (string.IsNullOrWhiteSpace(b64))
            {
                idx++;
                continue;
            }

            CSMsgPkg pkg;
            try
            {
                pkg = CSMsgPkg.Parser.ParseFrom(Convert.FromBase64String(b64));
            }
            catch
            {
                idx++;
                continue;
            }

            var cmdId = pkg.Head?.Cmd ?? 0;
            if (cmdId == 0)
            {
                if (root.TryGetProperty("cmd", out var cmdProp) && cmdProp.ValueKind == JsonValueKind.Number)
                    cmdId = cmdProp.GetUInt32();
                else if (root.TryGetProperty("cmd_id", out var cidProp) && cidProp.ValueKind == JsonValueKind.Number)
                    cmdId = cidProp.GetUInt32();
            }

            if (cmdId == 0 || KeepaliveCmds.Contains(cmdId))
            {
                idx++;
                continue;
            }

            if (capture.StartTimestampUs == 0 && tsUs > 0)
                capture.StartTimestampUs = tsUs;

            var pkt = new CapturedPacket(idx, seq, tsUs, fromServer, cmdId, pkg);
            capture.Packets.Add(pkt);
            InspectIdentity(capture, pkt);
            idx++;
        }

        CorrelateTransactions(capture, catalog);
        return capture;
    }

    private static void InspectIdentity(LoadedCapture capture, CapturedPacket pkt)
    {
        try
        {
            switch ((Cmd)pkt.CmdId)
            {
                case Cmd.CsAccountLogin when !pkt.FromServer:
                {
                    var req = CS_Account_Login.Parser.ParseFrom(pkt.Package.Body);
                    if (!req.Userid.IsEmpty)
                        capture.RecordedAccountId ??= req.Userid.ToStringUtf8();
                    else if (!req.ChannelUid.IsEmpty)
                        capture.RecordedAccountId ??= req.ChannelUid.ToStringUtf8();
                    else if (!req.Udid.IsEmpty)
                        capture.RecordedAccountId ??= req.Udid.ToStringUtf8();
                    break;
                }
                case Cmd.ScAccountLogin when pkt.FromServer:
                {
                    var rsp = SC_Account_Login.Parser.ParseFrom(pkt.Package.Body);
                    if (rsp.WorldId != 0) capture.RecordedWorldId = rsp.WorldId;
                    if (!rsp.Userid.IsEmpty) capture.RecordedAccountId = rsp.Userid.ToStringUtf8();
                    if (rsp.BriefRole is { RoleId: > 0 } br) capture.RecordedRoleId ??= br.RoleId;
                    break;
                }
                case Cmd.CsCreateRole when !pkt.FromServer:
                    capture.CreatesNewRole = true;
                    break;
                case Cmd.ScCreateRole when pkt.FromServer:
                {
                    var rsp = SC_Create_Role.Parser.ParseFrom(pkt.Package.Body);
                    if (rsp.BriefRole is { RoleId: > 0 } br) capture.RecordedRoleId ??= br.RoleId;
                    break;
                }
                case Cmd.CsRoleLogin when !pkt.FromServer:
                {
                    var req = CS_Role_Login.Parser.ParseFrom(pkt.Package.Body);
                    if (req.RoleId != 0) capture.RecordedRoleId ??= req.RoleId;
                    break;
                }
                case Cmd.ScFinEnterMap when pkt.FromServer:
                {
                    var rsp = SC_Fin_Enter_Map.Parser.ParseFrom(pkt.Package.Body);
                    if (rsp.RoleId != 0) capture.RecordedRoleId ??= rsp.RoleId;
                    break;
                }
            }
        }
        catch
        {
            // Ignore malformed identity packets; correlation will still report them.
        }
    }

    public static uint? ExpectedReplyCmd(uint requestCmdId, ResourceCatalog catalog)
    {
        if (requestCmdId == (uint)Cmd.CsDoGachaReq)
            return (uint)Cmd.ScGachaResult;
        if (catalog.Commands.TryGetValue((int)requestCmdId, out var info) && info.Pair is int pair && pair > 0)
            return (uint)pair;
        return null;
    }

    private static void CorrelateTransactions(LoadedCapture capture, ResourceCatalog catalog)
    {
        var pendingByReplyCmd = new Dictionary<uint, Queue<ReplayTransaction>>();
        var pendingByReqCmd = new Dictionary<uint, Queue<ReplayTransaction>>();
        ReplayTransaction? lastTx = null;

        void Enqueue(ReplayTransaction tx)
        {
            var reqCmd = tx.Request.CmdId;
            if (!pendingByReqCmd.TryGetValue(reqCmd, out var rq))
                pendingByReqCmd[reqCmd] = rq = new Queue<ReplayTransaction>();
            rq.Enqueue(tx);

            if (ExpectedReplyCmd(reqCmd, catalog) is uint replyCmd)
            {
                if (!pendingByReplyCmd.TryGetValue(replyCmd, out var pq))
                    pendingByReplyCmd[replyCmd] = pq = new Queue<ReplayTransaction>();
                pq.Enqueue(tx);
            }
        }

        void RemoveFromReqQueue(ReplayTransaction tx)
        {
            if (pendingByReqCmd.TryGetValue(tx.Request.CmdId, out var rq) && rq.Count > 0 && ReferenceEquals(rq.Peek(), tx))
                rq.Dequeue();
        }

        foreach (var pkt in capture.Packets)
        {
            if (!pkt.FromServer)
            {
                var tx = new ReplayTransaction
                {
                    Index = capture.Transactions.Count,
                    Request = pkt
                };
                capture.Transactions.Add(tx);
                Enqueue(tx);
                if (pkt.CmdId != (uint)Cmd.CsLocationSync)
                    lastTx = tx;
                continue;
            }

            // 121 SC_Forbidden_Cmd_Response matches by CmdId inside body.
            if (pkt.CmdId == (uint)Cmd.ScForbiddenCmdResponse)
            {
                try
                {
                    var forbidden = SC_Forbidden_Cmd_Response.Parser.ParseFrom(pkt.Package.Body);
                    if (pendingByReqCmd.TryGetValue(forbidden.CmdId, out var rq) && rq.Count > 0)
                    {
                        var tx = rq.Dequeue();
                        tx.ExpectedResponses.Add(pkt);
                        if (ExpectedReplyCmd(forbidden.CmdId, catalog) is uint repCmd &&
                            pendingByReplyCmd.TryGetValue(repCmd, out var pq) && pq.Count > 0 && ReferenceEquals(pq.Peek(), tx))
                            pq.Dequeue();
                        continue;
                    }
                }
                catch { }
            }

            // Match multi-chunk Pak key responses (10031 -> 10032... IsFinished).
            if (pkt.CmdId == (uint)Cmd.ScPakKeyNtf &&
                pendingByReplyCmd.TryGetValue(pkt.CmdId, out var pakQueue) && pakQueue.Count > 0)
            {
                var pakTx = pakQueue.Peek();
                pakTx.ExpectedResponses.Add(pkt);
                try
                {
                    var ntf = SC_Pak_Key_Ntf.Parser.ParseFrom(pkt.Package.Body);
                    if (ntf.IsFinished)
                    {
                        pakQueue.Dequeue();
                        RemoveFromReqQueue(pakTx);
                    }
                }
                catch
                {
                    pakQueue.Dequeue();
                    RemoveFromReqQueue(pakTx);
                }
                continue;
            }

            if (pendingByReplyCmd.TryGetValue(pkt.CmdId, out var replyQueue) && replyQueue.Count > 0)
            {
                ReplayTransaction? matched = TryMatchByKey(pkt, replyQueue);
                if (matched != null)
                {
                    matched.ExpectedResponses.Add(pkt);
                    RemoveSpecific(replyQueue, matched);
                    if (pendingByReqCmd.TryGetValue(matched.Request.CmdId, out var rq))
                        RemoveSpecific(rq, matched);
                    continue;
                }
                var tx = replyQueue.Dequeue();
                tx.ExpectedResponses.Add(pkt);
                RemoveFromReqQueue(tx);
                continue;
            }

            // Treat unmatched server packets as notifications associated with the most recent request.
            lastTx?.ExpectedNotifications.Add(pkt);
        }
    }

    private static ReplayTransaction? TryMatchByKey(CapturedPacket reply, Queue<ReplayTransaction> queue)
    {
        try
        {
            switch ((Cmd)reply.CmdId)
            {
                case Cmd.ScTaskActionUpdate:
                {
                    var key = SC_Task_ActionUpdate.Parser.ParseFrom(reply.Package.Body).ActionId;
                    if (key == 0) return null;
                    return queue.FirstOrDefault(tx =>
                        tx.Request.CmdId == (uint)Cmd.CsTaskActionUpdate &&
                        CS_Task_ActionUpdate.Parser.ParseFrom(tx.Request.Package.Body).ActionId == key);
                }
                case Cmd.ScExposeGetMonsterList:
                {
                    var key = SC_Expose_Get_Monster_List.Parser.ParseFrom(reply.Package.Body).Subregion;
                    if (key == 0) return null;
                    return queue.FirstOrDefault(tx =>
                        tx.Request.CmdId == (uint)Cmd.CsExposeGetMonsterList &&
                        CS_Expose_Get_Monster_List.Parser.ParseFrom(tx.Request.Package.Body).Subregion == key);
                }
                case Cmd.ScGetBattleDataRsp:
                {
                    var key = SC_Get_Battle_Data_Rsp.Parser.ParseFrom(reply.Package.Body).BattleKey;
                    if (key == 0) return null;
                    return queue.FirstOrDefault(tx =>
                        tx.Request.CmdId == (uint)Cmd.CsGetBattleDataReq &&
                        CS_Get_Battle_Data_Req.Parser.ParseFrom(tx.Request.Package.Body).BattleKey == key);
                }
                case Cmd.ScCollectionOperate:
                {
                    var key = SC_Collection_Operate.Parser.ParseFrom(reply.Package.Body).CollectionItem?.UniqId ?? 0;
                    if (key == 0) return null;
                    return queue.FirstOrDefault(tx =>
                        tx.Request.CmdId == (uint)Cmd.CsCollectionOperate &&
                        CS_Collection_Operate.Parser.ParseFrom(tx.Request.Package.Body).UniqId == key);
                }
            }
        }
        catch { }
        return null;
    }

    private static void RemoveSpecific(Queue<ReplayTransaction> queue, ReplayTransaction target)
    {
        if (ReferenceEquals(queue.Peek(), target))
        {
            queue.Dequeue();
            return;
        }
        var kept = queue.Where(x => !ReferenceEquals(x, target)).ToArray();
        queue.Clear();
        foreach (var item in kept) queue.Enqueue(item);
    }
}
