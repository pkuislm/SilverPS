using System.Net;
using System.Text;

namespace SilverPalace.Diagnostics.Replay;

public static class ReplayHtmlReport
{
    public static void Write(string outputPath, IReadOnlyList<ReplayRunReport> reports)
    {
        var full = Path.GetFullPath(outputPath);
        var dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var totalTx = reports.Sum(r => r.TotalTransactions);
        var pass = reports.Sum(r => r.PassCount);
        var warn = reports.Sum(r => r.WarnCount);
        var missing = reports.Sum(r => r.MissingCount);
        var fail = reports.Sum(r => r.FailCount);

        var sb = new StringBuilder();
        sb.AppendLine("<!DOCTYPE html><html lang=\"zh-CN\"><head><meta charset=\"utf-8\">");
        sb.AppendLine("<title>SilverPalacePS 自动化抓包回放对比报告</title>");
        sb.AppendLine("<style>");
        sb.AppendLine("""
            :root { --bg:#0f141b; --card:#171e28; --border:#273244; --text:#e6edf6; --muted:#8fa1b7;
                    --pass:#35c47f; --warn:#e8b34b; --miss:#a78bfa; --fail:#f06565; --accent:#58a6ff; }
            * { box-sizing:border-box; }
            body { margin:0; padding:24px; background:var(--bg); color:var(--text); font:14px/1.5 "Segoe UI",system-ui,sans-serif; }
            h1 { margin:0 0 6px; font-size:22px; }
            .sub { color:var(--muted); margin-bottom:20px; }
            .cards { display:grid; grid-template-columns:repeat(auto-fit,minmax(150px,1fr)); gap:12px; margin-bottom:20px; }
            .card { background:var(--card); border:1px solid var(--border); border-radius:10px; padding:14px 16px; }
            .card .num { font-size:26px; font-weight:700; margin-top:4px; }
            .c-pass .num { color:var(--pass); } .c-warn .num { color:var(--warn); }
            .c-miss .num { color:var(--miss); } .c-fail .num { color:var(--fail); }
            .toolbar { display:flex; flex-wrap:wrap; gap:8px; margin-bottom:16px; align-items:center; }
            .btn { background:var(--card); color:var(--text); border:1px solid var(--border); border-radius:6px; padding:6px 12px; cursor:pointer; }
            .btn.active { border-color:var(--accent); color:var(--accent); }
            input[type=search] { background:var(--card); color:var(--text); border:1px solid var(--border); border-radius:6px; padding:6px 10px; min-width:240px; }
            table { width:100%; border-collapse:collapse; background:var(--card); border:1px solid var(--border); border-radius:8px; overflow:hidden; margin-bottom:20px; }
            th,td { padding:8px 10px; border-bottom:1px solid var(--border); text-align:left; vertical-align:top; }
            th { color:var(--muted); font-weight:600; background:#121821; }
            .badge { display:inline-block; padding:2px 7px; border-radius:4px; font-size:12px; font-weight:600; }
            .b-Pass { background:#163829; color:var(--pass); }
            .b-Warn { background:#3a2f15; color:var(--warn); }
            .b-Missing { background:#2a2240; color:var(--miss); }
            .b-Fail { background:#3f1b1b; color:var(--fail); }
            .mono { font-family:Consolas,"Cascadia Code",monospace; font-size:12px; }
            .diff-grid { display:grid; grid-template-columns:1fr 1fr; gap:10px; margin-top:8px; }
            pre { margin:0; padding:10px; background:#0b0f15; border:1px solid var(--border); border-radius:6px; max-height:320px; overflow:auto; white-space:pre-wrap; word-break:break-word; }
            details summary { cursor:pointer; color:var(--accent); }
            """);
        sb.AppendLine("</style></head><body>");
        sb.AppendLine("<h1>SilverPalacePS 自动化抓包回放对比报告</h1>");
        sb.AppendLine($"<div class=\"sub\">生成时间：{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss} · 抓包文件数：{reports.Count}</div>");
        sb.AppendLine("<div class=\"cards\">");
        sb.AppendLine($"<div class=\"card\"><div class=\"sub\" style=\"margin:0\">总事务数</div><div class=\"num\">{totalTx}</div></div>");
        sb.AppendLine($"<div class=\"card c-pass\"><div class=\"sub\" style=\"margin:0\">完全一致 PASS</div><div class=\"num\">{pass}</div></div>");
        sb.AppendLine($"<div class=\"card c-warn\"><div class=\"sub\" style=\"margin:0\">软差异 WARN</div><div class=\"num\">{warn}</div></div>");
        sb.AppendLine($"<div class=\"card c-miss\"><div class=\"sub\" style=\"margin:0\">未实现 MISSING</div><div class=\"num\">{missing}</div></div>");
        sb.AppendLine($"<div class=\"card c-fail\"><div class=\"sub\" style=\"margin:0\">硬错误 FAIL</div><div class=\"num\">{fail}</div></div>");
        sb.AppendLine("</div>");

        // Per-command aggregate table
        var allResults = reports.SelectMany(r => r.Results.Select(tx => (r.CaptureName, Tx: tx))).ToList();
        var cmdGroups = allResults
            .GroupBy(x => (x.Tx.RequestCmdId, x.Tx.RequestCmdName))
            .OrderByDescending(g => g.Count(x => x.Tx.Verdict == ReplayVerdict.Fail))
            .ThenByDescending(g => g.Count(x => x.Tx.Verdict == ReplayVerdict.Missing))
            .ThenByDescending(g => g.Count(x => x.Tx.Verdict == ReplayVerdict.Warn))
            .ThenBy(g => g.Key.RequestCmdId);

        sb.AppendLine("<h2>协议统计汇总</h2><table><thead><tr><th>命令 ID</th><th>协议名</th><th>总计</th><th>PASS</th><th>WARN</th><th>MISSING</th><th>FAIL</th></tr></thead><tbody>");
        foreach (var g in cmdGroups)
        {
            sb.AppendLine($"<tr><td class=\"mono\">{g.Key.RequestCmdId}</td><td class=\"mono\">{Enc(g.Key.RequestCmdName)}</td>" +
                          $"<td>{g.Count()}</td><td>{g.Count(x => x.Tx.Verdict == ReplayVerdict.Pass)}</td>" +
                          $"<td>{g.Count(x => x.Tx.Verdict == ReplayVerdict.Warn)}</td>" +
                          $"<td>{g.Count(x => x.Tx.Verdict == ReplayVerdict.Missing)}</td>" +
                          $"<td>{g.Count(x => x.Tx.Verdict == ReplayVerdict.Fail)}</td></tr>");
        }
        sb.AppendLine("</tbody></table>");

        // Toolbar + transaction details (cap displayed Pass rows for responsiveness)
        sb.AppendLine("<h2>事务明细</h2>");
        sb.AppendLine("<div class=\"toolbar\">");
        sb.AppendLine("<button class=\"btn active\" data-f=\"all\">全部</button>");
        sb.AppendLine("<button class=\"btn\" data-f=\"Fail\">仅错误 FAIL</button>");
        sb.AppendLine("<button class=\"btn\" data-f=\"Missing\">仅未实现 MISSING</button>");
        sb.AppendLine("<button class=\"btn\" data-f=\"Warn\">仅警告 WARN</button>");
        sb.AppendLine("<button class=\"btn\" data-f=\"Pass\">仅通过 PASS</button>");
        sb.AppendLine("<input type=\"search\" id=\"q\" placeholder=\"按命令 ID / 协议名 / 摘要过滤…\">");
        sb.AppendLine("</div>");

        sb.AppendLine("<table id=\"tx-table\"><thead><tr><th>#</th><th>文件</th><th>命令</th><th>状态</th><th>摘要 / 对比</th></tr></thead><tbody>");
        var passShown = 0;
        foreach (var (fileName, tx) in allResults)
        {
            if (tx.Verdict == ReplayVerdict.Pass && passShown >= 300) continue;
            if (tx.Verdict == ReplayVerdict.Pass) passShown++;
            var searchKey = $"{tx.RequestCmdId} {tx.RequestCmdName} {tx.Summary} {fileName}".ToLowerInvariant();
            sb.Append($"<tr data-v=\"{tx.Verdict}\" data-s=\"{Enc(searchKey)}\">");
            sb.Append($"<td class=\"mono\">{tx.TxIndex}</td><td class=\"mono\">{Enc(fileName)}</td>");
            sb.Append($"<td class=\"mono\">{tx.RequestCmdId}<br><span style=\"color:var(--muted)\">{Enc(tx.RequestCmdName)}</span></td>");
            sb.Append($"<td><span class=\"badge b-{tx.Verdict}\">{tx.Verdict}</span></td><td>{Enc(tx.Summary)}");
            if (tx.Verdict != ReplayVerdict.Pass)
            {
                sb.Append("<details><summary>展开官服 vs 本地 JSON</summary><div class=\"diff-grid\">");
                sb.Append($"<div><div style=\"color:var(--muted);margin-bottom:4px\">官服 ({tx.ExpectedReplyCmdId?.ToString() ?? "无"})</div><pre class=\"mono\">{Enc(tx.ExpectedJson)}</pre></div>");
                sb.Append($"<div><div style=\"color:var(--muted);margin-bottom:4px\">本地 ({tx.ActualReplyCmdId?.ToString() ?? "无"})</div><pre class=\"mono\">{Enc(tx.ActualJson)}</pre></div>");
                sb.Append("</div></details>");
            }
            sb.AppendLine("</td></tr>");
        }
        sb.AppendLine("</tbody></table>");
        sb.AppendLine("""
            <script>
            let filter='all';
            const rows=[...document.querySelectorAll('#tx-table tbody tr')];
            const q=document.getElementById('q');
            function apply(){
              const kw=(q.value||'').trim().toLowerCase();
              for(const tr of rows){
                const okF=filter==='all'||tr.dataset.v===filter;
                const okQ=!kw||tr.dataset.s.includes(kw);
                tr.style.display=(okF&&okQ)?'':'none';
              }
            }
            document.querySelectorAll('.btn[data-f]').forEach(b=>b.addEventListener('click',()=>{
              document.querySelectorAll('.btn[data-f]').forEach(x=>x.classList.remove('active'));
              b.classList.add('active'); filter=b.dataset.f; apply();
            }));
            q.addEventListener('input',apply);
            </script></body></html>
            """);

        File.WriteAllText(full, sb.ToString(), new UTF8Encoding(false));
    }

    private static string Enc(string? s) => WebUtility.HtmlEncode(s ?? "");
}
