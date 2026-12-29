using Google.Protobuf;
using Pb.Network;
using SilverPalace.Game.Player;
using Cmd = Pb.Network.EClientServerCmds;

namespace SilverPalace.Game.Systems;

public sealed class MailService(MailOptions options, DropService drops, TimeProvider clock)
{
    private const int MaxPageCount = 50;
    private readonly List<StarterMailConfig> _starterMails = options.LoadResolvedMails(AppContext.BaseDirectory);

    public bool EnsureStarterMails(GameplayState state)
    {
        if (!options.EnableStarterMails || _starterMails.Count == 0) return false;
        var changed = false;
        var now = (uint)clock.GetUtcNow().ToUnixTimeSeconds();
        foreach (var cfg in _starterMails)
        {
            if (cfg.Id == 0) continue;
            if (!state.SeededStarterMailIds.Add(cfg.Id)) continue;
            changed = true;
            if (state.Mails.Any(m => m.MailId == cfg.Id)) continue;

            var expireTime = cfg.ExpireDays > 0
                ? unchecked(now + (uint)Math.Min(cfg.ExpireDays, 3650) * 86400u)
                : 0u;
            var mail = new SavedMail
            {
                MailId = cfg.Id,
                Important = cfg.Important,
                Open = false,
                HasRcvAttach = false,
                Time = cfg.SendTime != 0 ? cfg.SendTime : now,
                ExpireTime = expireTime,
                Type = 1,
                Language = string.IsNullOrWhiteSpace(cfg.Language) ? "zh_CN" : cfg.Language,
                Title = cfg.Title,
                Sender = cfg.Sender,
                Content = cfg.Content,
                Items = cfg.Items
                    .Where(static i => i.ItemId != 0 && i.Count != 0)
                    .Select(static i => new SavedMailItem(i.ItemId, i.Count))
                    .ToList()
            };
            state.Mails.Add(mail);
            if (cfg.Id >= state.NextMailId) state.NextMailId = cfg.Id + 1;
        }
        return changed;
    }

    public SC_Mail_Get_List GetList(GameplayContext ctx, CS_Mail_Get_List req)
    {
        var now = (uint)clock.GetUtcNow().ToUnixTimeSeconds();
        var alive = ctx.State.Mails.Where(m => m.ExpireTime == 0 || m.ExpireTime > now);
        IEnumerable<SavedMail> selected;
        if (req.Count < 0)
        {
            selected = alive
                .Where(m => m.MailId > req.FromMailId)
                .OrderBy(static m => m.MailId);
            if (req.Count != -1)
            {
                var limit = req.Count == int.MinValue ? MaxPageCount : Math.Min(Math.Abs(req.Count), MaxPageCount);
                selected = selected.Take(limit);
            }
        }
        else
        {
            var limit = Math.Min(req.Count == 0 ? MaxPageCount : req.Count, MaxPageCount);
            selected = (req.FromMailId == 0 ? alive : alive.Where(m => m.MailId < req.FromMailId))
                .OrderByDescending(static m => m.MailId)
                .Take(limit);
        }

        var rsp = new SC_Mail_Get_List { FromMailId = req.FromMailId, Count = req.Count };
        foreach (var mail in selected)
            rsp.Mails.Add(ToProto(mail));
        return rsp;
    }

    public SC_Mail_Read Read(GameplayContext ctx, CS_Mail_Read req)
    {
        var mail = ctx.State.Mails.Find(m => m.MailId == req.MailId);
        if (mail != null && !mail.Open)
            mail.Open = true;
        else
            ctx.SessionOnly = true;
        return new SC_Mail_Read { Result = 0, MailId = req.MailId };
    }

    public SC_Mail_Recv_Attachments RecvAttachments(GameplayContext ctx, CS_Mail_Recv_Attachments req)
    {
        var mail = ctx.State.Mails.Find(m => m.MailId == req.MailId);
        if (mail == null || mail.HasRcvAttach || mail.Items.Count == 0)
        {
            ctx.SessionOnly = true;
            return new SC_Mail_Recv_Attachments { Result = 0, MailId = req.MailId };
        }

        mail.HasRcvAttach = true;
        mail.Open = true;
        var granted = new List<(uint ItemId, uint Count)>(mail.Items.Count);
        foreach (var item in mail.Items)
        {
            drops.GrantItem(ctx, item.ItemId, item.Count, EnmItemReason.EnmItemChangeMail);
            granted.Add((item.ItemId, item.Count));
        }
        DropService.PushAwardShow(ctx, granted, EnmItemReason.EnmItemChangeMail);
        return new SC_Mail_Recv_Attachments { Result = 0, MailId = req.MailId };
    }

    public SC_Mail_Del Delete(GameplayContext ctx, CS_Mail_Del req)
    {
        var idx = ctx.State.Mails.FindIndex(m => m.MailId == req.MailId);
        if (idx >= 0 && (ctx.State.Mails[idx].HasRcvAttach || ctx.State.Mails[idx].Items.Count == 0))
            ctx.State.Mails.RemoveAt(idx);
        else
            ctx.SessionOnly = true;
        return new SC_Mail_Del { Result = 0, MailId = req.MailId };
    }

    public SC_Mail_Del_All_Readed DeleteAllReaded(GameplayContext ctx)
    {
        var removedIds = new List<uint>();
        ctx.State.Mails.RemoveAll(m =>
        {
            if (m.Open && !m.Important && (m.HasRcvAttach || m.Items.Count == 0))
            {
                removedIds.Add(m.MailId);
                return true;
            }
            return false;
        });
        if (removedIds.Count > 0)
        {
            var ntf = new SC_Mail_Add_Del_Nft();
            ntf.DelMailIds.Add(removedIds);
            ctx.Notify(Cmd.ScMailAddDelNtf, ntf);
        }
        else
        {
            ctx.SessionOnly = true;
        }
        return new SC_Mail_Del_All_Readed { Result = 0 };
    }

    public SC_Mail_Recv_All_Attachments RecvAllAttachments(GameplayContext ctx)
    {
        var now = (uint)clock.GetUtcNow().ToUnixTimeSeconds();
        var pending = ctx.State.Mails
            .Where(m => !m.HasRcvAttach && m.Items.Count > 0 && (m.ExpireTime == 0 || m.ExpireTime > now))
            .OrderBy(static m => m.MailId)
            .ToList();
        var rsp = new SC_Mail_Recv_All_Attachments { Result = 0 };
        if (pending.Count == 0)
        {
            ctx.SessionOnly = true;
            return rsp;
        }

        var granted = new List<(uint ItemId, uint Count)>();
        foreach (var mail in pending)
        {
            mail.HasRcvAttach = true;
            mail.Open = true;
            rsp.MailIds.Add(mail.MailId);
            foreach (var item in mail.Items)
            {
                drops.GrantItem(ctx, item.ItemId, item.Count, EnmItemReason.EnmItemChangeMail);
                granted.Add((item.ItemId, item.Count));
            }
        }
        DropService.PushAwardShow(ctx, granted, EnmItemReason.EnmItemChangeMail);
        return rsp;
    }

    private static MailData ToProto(SavedMail mail)
    {
        var data = new MailData
        {
            MailId = mail.MailId,
            Important = mail.Important,
            Open = mail.Open,
            HasRcvAttach = mail.HasRcvAttach,
            Time = mail.Time,
            ExpireTime = mail.ExpireTime,
            Type = mail.Type,
            TemplateId = mail.TemplateId
        };
        foreach (var item in mail.Items)
            data.Items.Add(new ItemIdCount { ItemId = item.ItemId, Count = item.Count });
        if (mail.Type == 1)
        {
            data.Contents.Add(new MailContent
            {
                Language = ByteString.CopyFromUtf8(mail.Language),
                Title = ByteString.CopyFromUtf8(mail.Title),
                From = ByteString.CopyFromUtf8(mail.Sender),
                Content = ByteString.CopyFromUtf8(mail.Content)
            });
        }
        return data;
    }
}
