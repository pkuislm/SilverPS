using System.Text.Json;
using System.Text.Json.Nodes;
using Google.Protobuf;
using Pb.Network;
using SilverPalace.Game.Battle;
using SilverPalace.Resource;
using Cmd = Pb.Network.EClientServerCmds;

namespace SilverPalace.Diagnostics.Replay;

public enum ReplayVerdict
{
    Pass,
    Warn,
    Missing,
    Fail
}

public sealed record ReplayTxResult(
    int TxIndex,
    int PacketIndex,
    uint RequestCmdId,
    string RequestCmdName,
    ReplayVerdict Verdict,
    uint? ExpectedReplyCmdId,
    uint? ActualReplyCmdId,
    int? ExpectedResultCode,
    int? ActualResultCode,
    string Summary,
    string ExpectedJson,
    string ActualJson,
    int ExpectedNotifyCount,
    int ActualNotifyCount,
    string? ErrorDetail = null);

public static class ReplayDiffEngine
{
    private static readonly Lazy<Dictionary<string, MessageParser>> Parsers = new(BuildParsers);
    private static readonly JsonFormatter Formatter = new(new JsonFormatter.Settings(formatDefaultValues: false));

    private static readonly HashSet<string> VolatileFields = new(StringComparer.OrdinalIgnoreCase)
    {
        "connectIdentifyId", "connect_identify_id",
        "loginId", "login_id",
        "timestamp",
        "battleUid", "battle_uid",
        "randomSeed", "random_seed",
        "gainTime", "gain_time",
        "createTs", "create_ts",
        "drawTime", "draw_time",
        "finishTime", "finish_time",
        "recvTime", "recv_time",
        "readTime", "read_time",
        "replyTime", "reply_time",
        "fullRecoverTime", "full_recover_time",
        "developerPayload", "developer_payload",
        "expireTime", "expire_time"
    };

    private static Dictionary<string, MessageParser> BuildParsers()
    {
        var map = new Dictionary<string, MessageParser>(StringComparer.OrdinalIgnoreCase);
        static void Register(Google.Protobuf.Reflection.MessageDescriptor desc, Dictionary<string, MessageParser> target)
        {
            if (desc.Parser is { } parser)
            {
                target[desc.FullName] = parser;
                target[desc.Name] = parser;
                target["msg." + desc.Name] = parser;
            }
            foreach (var nested in desc.NestedTypes)
                Register(nested, target);
        }
        foreach (var desc in Pb.Network.NetworkReflection.Descriptor.MessageTypes)
            Register(desc, map);
        return map;
    }

    public static JsonNode DecodeBody(
        uint cmdId,
        ByteString body,
        ResourceCatalog catalog,
        ulong roleId,
        uint worldId)
    {
        if (body.IsEmpty) return new JsonObject();
        MessageParser? parser = null;
        if (catalog.Commands.TryGetValue((int)cmdId, out var info) && !string.IsNullOrWhiteSpace(info.Type))
            Parsers.Value.TryGetValue(info.Type, out parser);
        if (parser == null && Enum.IsDefined(typeof(Cmd), (int)cmdId))
            Parsers.Value.TryGetValue(((Cmd)cmdId).ToString(), out parser);
        if (parser == null)
            return new JsonObject { ["_rawBytesLen"] = body.Length };

        try
        {
            var msg = parser.ParseFrom(body);
            var jsonText = Formatter.Format(msg);
            var node = JsonNode.Parse(jsonText) ?? new JsonObject();
            if (cmdId == (uint)Cmd.ScGetBattleDataRsp && msg is SC_Get_Battle_Data_Rsp battleRsp && roleId > 0)
            {
                DecryptBattleDataInto(node, battleRsp, roleId, worldId);
            }
            return node;
        }
        catch (Exception ex)
        {
            return new JsonObject { ["_decodeError"] = ex.Message };
        }
    }

    private static void DecryptBattleDataInto(JsonNode node, SC_Get_Battle_Data_Rsp rsp, ulong roleId, uint worldId)
    {
        var arr = new JsonArray();
        foreach (var item in rsp.Data)
        {
            try
            {
                var plain = BattleDataCipher.Decrypt(roleId, worldId, item.AttrId, item.Data.Span);
                var fields = DecodeVarintRow(plain);
                arr.Add((JsonNode)new JsonObject
                {
                    ["attrId"] = item.AttrId,
                    ["fields"] = string.Join(", ", fields.Select(f => $"{f.Tag}={f.Value}"))
                });
            }
            catch (Exception ex)
            {
                arr.Add((JsonNode)new JsonObject
                {
                    ["attrId"] = item.AttrId,
                    ["decryptError"] = ex.Message
                });
            }
        }
        if (node is JsonObject obj)
            obj["data"] = arr;
    }

    private static List<(int Tag, long Value)> DecodeVarintRow(byte[] raw)
    {
        var fields = new List<(int Tag, long Value)>();
        var input = new CodedInputStream(raw);
        while (!input.IsAtEnd)
        {
            var tagWire = input.ReadTag();
            if (tagWire == 0) break;
            var tag = WireFormat.GetTagFieldNumber(tagWire);
            var wire = WireFormat.GetTagWireType(tagWire);
            if (wire == WireFormat.WireType.Varint)
                fields.Add((tag, input.ReadInt64()));
            else
                input.SkipLastField();
        }
        return fields;
    }

    public static ReplayTxResult Compare(
        ReplayTransaction tx,
        CSMsgPkg[] actualPackages,
        ResourceCatalog catalog,
        ulong roleId,
        uint worldId,
        bool strictMissing,
        string? exceptionMessage = null)
    {
        var reqCmd = tx.Request.CmdId;
        var reqName = catalog.Commands.TryGetValue((int)reqCmd, out var ci) && !string.IsNullOrWhiteSpace(ci.Name)
            ? ci.Name
            : ((Cmd)reqCmd).ToString();

        var expectedReplyPkt = tx.ExpectedResponses.FirstOrDefault();
        var expectedReplyCmd = expectedReplyPkt?.CmdId;
        var expectedNode = expectedReplyPkt != null
            ? DecodeBody(expectedReplyPkt.CmdId, expectedReplyPkt.Package.Body, catalog, roleId, worldId)
            : new JsonObject();
        var expectedCode = ExtractResultCode(expectedNode);

        // Identify primary reply in actualPackages (or 121 Forbidden)
        CSMsgPkg? actualReplyPkg = null;
        var actualNotifies = new List<CSMsgPkg>();
        var wantedReplyCmd = CaptureLoader.ExpectedReplyCmd(reqCmd, catalog);
        foreach (var pkg in actualPackages)
        {
            var c = pkg.Head?.Cmd ?? 0;
            if (actualReplyPkg == null && (c == wantedReplyCmd || c == (uint)Cmd.ScForbiddenCmdResponse || (expectedReplyCmd.HasValue && c == expectedReplyCmd.Value)))
                actualReplyPkg = pkg;
            else
                actualNotifies.Add(pkg);
        }

        var actualReplyCmd = actualReplyPkg?.Head?.Cmd;
        var actualNode = actualReplyPkg != null
            ? DecodeBody(actualReplyPkg.Head!.Cmd, actualReplyPkg.Body, catalog, roleId, worldId)
            : new JsonObject();
        var actualCode = ExtractResultCode(actualNode);

        var expectedJson = expectedNode.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        var actualJson = actualNode.ToJsonString(new JsonSerializerOptions { WriteIndented = true });

        if (exceptionMessage != null)
        {
            return new ReplayTxResult(
                tx.Index, tx.Request.Index, reqCmd, reqName, ReplayVerdict.Fail,
                expectedReplyCmd, actualReplyCmd, expectedCode, actualCode,
                $"处理器异常: {exceptionMessage}", expectedJson, actualJson,
                tx.ExpectedNotifications.Count, actualNotifies.Count, exceptionMessage);
        }

        if (actualReplyCmd == (uint)Cmd.ScForbiddenCmdResponse && expectedReplyCmd != (uint)Cmd.ScForbiddenCmdResponse)
        {
            var verdict = strictMissing ? ReplayVerdict.Fail : ReplayVerdict.Missing;
            return new ReplayTxResult(
                tx.Index, tx.Request.Index, reqCmd, reqName, verdict,
                expectedReplyCmd, actualReplyCmd, expectedCode, actualCode,
                "服务端返回 121 Forbidden（协议未实现）", expectedJson, actualJson,
                tx.ExpectedNotifications.Count, actualNotifies.Count);
        }

        if (!tx.HasExpectedPrimaryResponse)
        {
            // Official capture did not receive a reply for this trailing request (e.g. map switch / logout).
            var verdict = actualReplyCmd == (uint)Cmd.ScForbiddenCmdResponse
                ? (strictMissing ? ReplayVerdict.Fail : ReplayVerdict.Missing)
                : ReplayVerdict.Pass;
            return new ReplayTxResult(
                tx.Index, tx.Request.Index, reqCmd, reqName, verdict,
                expectedReplyCmd, actualReplyCmd, expectedCode, actualCode,
                "官服未捕获主应答（已执行验证）", expectedJson, actualJson,
                tx.ExpectedNotifications.Count, actualNotifies.Count);
        }

        if (actualReplyPkg == null)
        {
            return new ReplayTxResult(
                tx.Index, tx.Request.Index, reqCmd, reqName, ReplayVerdict.Fail,
                expectedReplyCmd, null, expectedCode, null,
                $"官服返回 {expectedReplyCmd}，本地无主应答", expectedJson, actualJson,
                tx.ExpectedNotifications.Count, actualNotifies.Count);
        }

        if (actualReplyCmd != expectedReplyCmd)
        {
            return new ReplayTxResult(
                tx.Index, tx.Request.Index, reqCmd, reqName, ReplayVerdict.Fail,
                expectedReplyCmd, actualReplyCmd, expectedCode, actualCode,
                $"主应答命令不一致: 期望 {expectedReplyCmd}，实际 {actualReplyCmd}", expectedJson, actualJson,
                tx.ExpectedNotifications.Count, actualNotifies.Count);
        }

        var expOk = (expectedCode ?? 0) == 0;
        var actOk = (actualCode ?? 0) == 0;
        if (expOk != actOk)
        {
            return new ReplayTxResult(
                tx.Index, tx.Request.Index, reqCmd, reqName, ReplayVerdict.Fail,
                expectedReplyCmd, actualReplyCmd, expectedCode, actualCode,
                $"错误码不一致: 期望 {expectedCode ?? 0}，实际 {actualCode ?? 0}", expectedJson, actualJson,
                tx.ExpectedNotifications.Count, actualNotifies.Count);
        }

        var firstDiff = FindFirstDiff(expectedNode, actualNode, "$");
        if (firstDiff != null)
        {
            return new ReplayTxResult(
                tx.Index, tx.Request.Index, reqCmd, reqName, ReplayVerdict.Warn,
                expectedReplyCmd, actualReplyCmd, expectedCode, actualCode,
                $"字段差异: {firstDiff}", expectedJson, actualJson,
                tx.ExpectedNotifications.Count, actualNotifies.Count);
        }

        return new ReplayTxResult(
            tx.Index, tx.Request.Index, reqCmd, reqName, ReplayVerdict.Pass,
            expectedReplyCmd, actualReplyCmd, expectedCode, actualCode,
            "完全一致", expectedJson, actualJson,
            tx.ExpectedNotifications.Count, actualNotifies.Count);
    }

    private static int? ExtractResultCode(JsonNode node)
    {
        if (node is not JsonObject obj) return null;
        foreach (var key in new[] { "result", "ret" })
        {
            if (obj.TryGetPropertyValue(key, out var val) && val is JsonValue jv)
            {
                if (jv.TryGetValue<int>(out var i)) return i;
                if (jv.TryGetValue<uint>(out var u)) return unchecked((int)u);
            }
        }
        return null;
    }

    private static string? FindFirstDiff(JsonNode? expected, JsonNode? actual, string path)
    {
        if (expected is null && actual is null) return null;
        if (expected is null || actual is null)
            return $"{path}: {(expected is null ? "null" : "set")} != {(actual is null ? "null" : "set")}";

        if (expected is JsonObject eo && actual is JsonObject ao)
        {
            var keys = new HashSet<string>(eo.Select(p => p.Key), StringComparer.Ordinal);
            keys.UnionWith(ao.Select(p => p.Key));
            foreach (var key in keys.OrderBy(static k => k, StringComparer.Ordinal))
            {
                if (VolatileFields.Contains(key)) continue;
                var ev = eo.TryGetPropertyValue(key, out var eVal) ? eVal : null;
                var av = ao.TryGetPropertyValue(key, out var aVal) ? aVal : null;
                if (ev is null && IsDefaultEmpty(av)) continue;
                if (av is null && IsDefaultEmpty(ev)) continue;
                var diff = FindFirstDiff(ev, av, $"{path}.{key}");
                if (diff != null) return diff;
            }
            return null;
        }

        if (expected is JsonArray ea && actual is JsonArray aa)
        {
            if (ea.Count != aa.Count)
                return $"{path}.length: {ea.Count} != {aa.Count}";
            for (var i = 0; i < ea.Count; i++)
            {
                var diff = FindFirstDiff(ea[i], aa[i], $"{path}[{i}]");
                if (diff != null) return diff;
            }
            return null;
        }

        var es = expected.ToJsonString();
        var acs = actual.ToJsonString();
        if (es != acs)
            return $"{path}: {Truncate(es, 48)} != {Truncate(acs, 48)}";
        return null;
    }

    private static bool IsDefaultEmpty(JsonNode? node) => node switch
    {
        null => true,
        JsonArray arr => arr.Count == 0,
        JsonObject obj => obj.Count == 0,
        JsonValue val => val.ToJsonString() is "0" or "\"0\"" or "false" or "\"\"",
        _ => false
    };

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "…";
}
