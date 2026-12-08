using System.Text.Json;
using VideoTranslator.Core;

/// <summary>Letter assistant tested with fake replies: nothing is sent to Cloudflare.</summary>
static class LetterTests
{
    /// <summary>Answers by the kind of request and remembers what it was asked.</summary>
    sealed class FakeChat(Func<string, int, ChatReply> reply) : ILetterChat
    {
        public readonly List<string> Asked = new();
        public Task<ChatReply> AskAsync(string system, string user, CancellationToken ct)
        {
            Asked.Add(user);
            return Task.FromResult(reply(user, Asked.Count));
        }
    }

    static ChatReply Good(string user) => new(
        user.StartsWith("Read the letter") ? "SENDER_NAME: Taro Test\nSENDER_COMPANY: Alpha Trading Co.\nRECIPIENT_NAME: UNKNOWN\nRECIPIENT_COMPANY: Zeta Works Ltd.\n"
        : user.StartsWith("Translate the following letter") ? "請提供 XR-200B 100 台的報價。"
        : user.StartsWith("Analyse") ? "===B===\n- 詢價\n===E===\n- 價格"
        : user.StartsWith("Write a business") ? "===C===\nWe received your request for 100 units of XR-200B.\n===E===\n- 價格尚未確認"
        : "我們收到您對 100 台 XR-200B 的需求。", false);

    const string Letter = "To: Zeta Works Ltd.\nPlease quote 100 units of XR-200B.\nTaro Test, Alpha Trading Co.";
    const string Notes = "已收到 XR-200B 100 台的詢價。SECRET-NOTE";

    public static async Task RunAsync(Action<string, bool> check,
        Func<CloudTests.Fake, UsageGuard?, Func<int, CancellationToken, Task>?, CloudflareClient> makeClient)
    {
        var longLetter = string.Join("\n\n", Enumerable.Range(1, 40)
            .Select(i => $"Paragraph {i}. " + new string('a', 300) + ". End."));
        var pieces = LetterText.Split(longLetter);
        check("long letter is split without losing a character", pieces.Count > 3
            && pieces.All(x => x.Length <= LetterText.ChunkLength) && string.Concat(pieces) == longLetter);
        var solid = new string('字', 6000);
        check("text without any break is still split safely", string.Concat(LetterText.Split(solid)) == solid);

        check("sections are read", LetterText.Sections("**===B===**\r\n甲\r\n===E===\r\n乙", "BE") is { } s
            && s['B'] == "甲" && s['E'] == "乙");
        check("missing or doubled markers are refused", LetterText.Sections("===B===\n甲", "BE") == null
            && LetterText.Sections("===C===\na\n===C===\nb\n===E===\nc", "CE") == null);

        check("same numbers in another format pass",
            NumberCheck.Warnings("來信", "Price USD 1,200,000 for XR-200B, 24V", "譯文",
                "XR-200B（24 V）價格為 1200000 美元（２４Ｖ）").Count == 0);
        check("changed model number is reported",
            NumberCheck.Missing("model XR-200B", "型號 XR-200D").Contains("XR-200B"));
        check("changed amount is reported", NumberCheck.Missing("500 pcs", "50 個").Contains("500")
            && NumberCheck.Added("50 個", "500 pcs").Contains("50"));

        var chat = new FakeChat((u, _) => Good(u));
        var assistant = new LetterAssistant(chat);
        var analysis = await assistant.AnalyzeAsync(Letter, _ => { }, default);
        check("analysis gives A, B and E", analysis.Translation.Contains("XR-200B") && analysis.Analysis == "- 詢價"
            && analysis.Pending == "- 價格" && analysis.Warnings.Count == 0);
        var reply = await assistant.ReplyAsync(Letter, Notes.Replace("SECRET-NOTE", ""), "英文", analysis.Pending, _ => { }, default);
        check("reply gives C, D and updated E", reply.DraftUsable && reply.Draft.StartsWith("We received")
            && reply.BackTranslation.StartsWith("我們收到") && reply.Pending == "- 價格尚未確認" && reply.Warnings.Count == 1
            && reply.Warnings[0].StartsWith("固定提醒"));

        chat = new FakeChat((u, _) => Good(u));
        await new LetterAssistant(chat).ReplyAsync(Letter, Notes, "日文", "- 價格", _ => { }, default);
        check("back translation never sees the notes or the letter", chat.Asked.Count == 4
            && chat.Asked[1].Contains("SECRET-NOTE") && chat.Asked[1].Contains("in Japanese")
            && !chat.Asked[2].Contains("SECRET-NOTE") && !chat.Asked[2].Contains("<letter>"));

        chat = new FakeChat((u, _) => u.StartsWith("Translate the following text") ? new ChatReply("We need 100 units of XR-200B.", false) : Good(u));
        var tr = await new LetterAssistant(chat).TranslateAsync("我們需要 100 台 XR-200B。", "英文", true, _ => { }, default);
        check("general translator returns text, asks for business style and finds no number problem",
            tr.Text == "We need 100 units of XR-200B." && chat.Asked.Count == 2 && chat.Asked[0].Contains("into English") && tr.BackTranslation.Length > 0 && chat.Asked[1].Contains("never change")
            && chat.Asked[0].Contains("formal") && chat.Asked[0].Contains("furigana") && tr.Warnings.Count == 0);

        chat = new FakeChat((u, _) => Good(u));
        await new LetterAssistant(chat).ReplyAsync(Letter, Notes, "英文", "", _ => { }, default, "Ann Lee\nZeta Works Ltd.");
        check("signature block and no placeholder example reach the prompt", chat.Asked[1].Contains("Ann Lee")
            && !chat.Asked[1].Contains("[company] [name]"));

        chat = new FakeChat((u, _) => u.StartsWith("Read the letter") ? new ChatReply("SENDER_NAME: Ghost Person\nSENDER_COMPANY: Alpha Trading Co.\nRECIPIENT_NAME: UNKNOWN\nRECIPIENT_COMPANY: UNKNOWN", false) : Good(u));
        await new LetterAssistant(chat).ReplyAsync(Letter, Notes, "英文", "", _ => { }, default);
        check("party names missing from the letter are dropped", !chat.Asked[1].Contains("Ghost Person"));

        chat = new FakeChat((u, _) => u.StartsWith("Compare the reply") ? new ChatReply("EXTRA: 承諾會確認鐵心", false) : Good(u));
        var blocked = await new LetterAssistant(chat).ReplyAsync(Letter, Notes, "英文", "", _ => { }, default);
        check("promise not in the notes blocks copying", !blocked.DraftUsable && blocked.Warnings.Any(w => w.Contains("鐵心")));

        chat = new FakeChat((u, _) => u.StartsWith("Analyse") ? new ChatReply("===B===\n- お客様は見積もりをご希望です\n===E===\n- 価格についてはお客様にご確認いただく必要がございます", false)
            : u.StartsWith("Translate the following text") ? new ChatReply("- 客戶希望報價", false) : Good(u));
        var ja = await new LetterAssistant(chat).AnalyzeAsync(Letter, _ => { }, default);
        check("analysis B and E are translated to Chinese", ja.Analysis == "- 客戶希望報價" && ja.Pending == "- 客戶希望報價");

        chat = new FakeChat((u, _) => Good(u));
        await new LetterAssistant(chat).ReplyAsync(Letter, "  ", LetterAssistant.SameLanguage, "", _ => { }, default);
        check("empty notes ask only for an acknowledgement",
            chat.Asked[1].Contains("Write only a short note that acknowledges"));

        var invented = await new LetterAssistant(new FakeChat((u, _) => u.StartsWith("Write a business")
            ? new("===C===\nWe will ship 100 units of XR-200B on day 15.\n===E===\n無", false) : Good(u)))
            .ReplyAsync(Letter, "收到 100 台 XR-200B 的詢價", "英文", "", _ => { }, default);
        check("a number nobody gave is reported",
            invented.Warnings.Any(w => w.Contains("回覆（C）多出的數字") && w.Contains("15")));

        // Mistakes seen with real models on 2026-12-01.
        check("month names and quarters are not false alarms", NumberCheck.Warnings("來信",
            "Received on November 18, use from 10 December, quote for Q1 2027.", "翻譯",
            "11月18日收到，12月10日起使用，請報 2027 年第一季。").Count == 0
            && NumberCheck.Missing("Q1 2027", "2027年第1四半期").Count == 0);
        check("a wrong month is still reported",
            NumberCheck.Missing("November 18", "10月18日").Contains("11"));
        check("the word may is not a month", NumberCheck.Numbers("It may 3 times").SequenceEqual(new[] { "3" }));
        check("invented year is reported", DraftCheck.AddedYears("B", "2023年11月20日交付，2024年1月15日",
            "11月20日に納品、1月15日").Count == 1
            && DraftCheck.AddedYears("B", "2027年第一季", "Q1 2027").Count == 0);
        check("added urgency is reported", DraftCheck.AddedUrgency("收到樣品後開始分析", "直ちに分析を開始します").Count == 1
            && DraftCheck.AddedUrgency("收到樣品後立即開始分析", "直ちに分析を開始します").Count == 0
            && DraftCheck.AddedUrgency("收到樣品後開始分析", "サンプルを受領次第、分析を開始します").Count == 0);
        check("stray none line is removed", LetterText.DropStrayNone("* 交期\n* 無。") == "* 交期"
            && LetterText.DropStrayNone("- 費用\n- 無。（若以上皆已具備）") == "- 費用"
            && LetterText.DropStrayNone("無") == "無" && LetterText.DropStrayNone("- 無法確認交期") == "- 無法確認交期");
        check("special hyphens in model numbers become plain ones",
            LetterText.Clean("lot A\u20112417 and PX\u2010450C, 22.6\u00A0V") == "lot A-2417 and PX-450C, 22.6 V");
        chat = new FakeChat((u, _) => Good(u));
        await new LetterAssistant(chat).ReplyAsync(Letter, Notes, "英文", "", _ => { }, default);
        check("reply request says who writes to whom", chat.Asked[1].Contains("was sent TO us")
            && chat.Asked[1].Contains("written by Taro Test of Alpha Trading Co.")
            && chat.Asked[1].Contains("never address the reply to Zeta Works Ltd."));

        var reversed = await new LetterAssistant(new FakeChat((u, _) => u.StartsWith("Write a business")
            ? new("===C===\nDear Zeta Works Ltd.,\n\nWe received it.\n\nBest regards,\nTaro Test\n===E===\n- 價格", false) : Good(u)))
            .ReplyAsync(Letter, "已收到", "英文", "", _ => { }, default);
        check("reversed addressee or signature blocks copying",
            !reversed.DraftUsable && reversed.Warnings.Any(w => w.Contains("寫反")));
        var jp = new Parties("山田", "架空商事", "", "株式会社サンプル電機");
        check("a reversed Japanese reply is found, a correct one is not",
            DraftCheck.Direction(jp, "サンプル電機 ご担当者様\n\n本文\n\n架空商事\n山田").Count > 0
            && DraftCheck.Direction(jp, "架空商事 山田様\n\n本文\n\n株式会社サンプル電機\n[Your name]").Count == 0);
        check("apology the notes do not contain is reported",
            DraftCheck.AddedApology("已收到通知", "We sincerely apologize for the inconvenience").Count == 1
            && DraftCheck.AddedApology("造成不便很抱歉", "申し訳ございません").Count == 0);
        check("section E in Japanese is reported",
            DraftCheck.NotChinese("E", "・12月12日までに原因分析および再発防止策の報告を完了できるかの確認").Count == 1
            && DraftCheck.NotChinese("E", "- 確認 CN-08F 的原因").Count == 0);

        check("dates the notes lack are reported, other spellings of the same date are not",
            DraftCheck.AddedDates("已收到", "原因と再発防止策を12月12日までに").Single().Contains("12月12日")
            && DraftCheck.AddedDates("12月12日前回覆", "We reply by 12 December. On November 18 we").Count == 1
            && DraftCheck.AddedDates("11月18日收到", "received on November 18").Count == 0
            && DraftCheck.AddedDates("11月18日收到", "received on 18 November").Count == 0);
        var kana = await new LetterAssistant(new FakeChat((u, _) => u.StartsWith("Write a business")
            ? new("===C===\nOK reply\n===E===\n・原因および再発防止策のご報告を完了できるかの確認", false) : Good(u)))
            .ReplyAsync(Letter, "已收到", "英文", "", _ => { }, default);
        check("Japanese list E is translated to Chinese automatically",
            !kana.Pending.Any(c => c is >= 'ぁ' and <= 'ヺ') && kana.Warnings.Any(w => w.Contains("已自動翻成中文")));
        chat = new FakeChat((u, _) => Good(u));
        await new LetterAssistant(chat).ReplyAsync(Letter, "已收到", "英文", "", _ => { }, default);
        check("reply asks not to mention unanswered points; back translation keeps the actor",
            chat.Asked[1].Contains("do not mention it in the reply") && chat.Asked[2].Contains("never change the actor"));

        var messy = await new LetterAssistant(new FakeChat((_, _) => new("Sure! Here is a reply.", false)))
            .ReplyAsync(Letter, Notes, "英文", "", _ => { }, default);
        check("reply without markers cannot be copied", !messy.DraftUsable && messy.Warnings.Count > 0);

        var cut = await new LetterAssistant(new FakeChat((u, _) => Good(u) with { Truncated = true }))
            .AnalyzeAsync(Letter, _ => { }, default);
        check("cut off reply is reported", cut.Warnings.Any(w => w.Contains("截斷")));

        var noBack = await new LetterAssistant(new FakeChat((u, n) => n == 3
            ? throw new HttpRequestException("offline") : Good(u)))
            .ReplyAsync(Letter, Notes, "英文", "", _ => { }, default);
        check("failed back translation keeps C but blocks copying",
            !noBack.DraftUsable && noBack.Draft.Length > 0 && noBack.BackTranslation == "（未產生）");

        chat = new FakeChat((u, _) => Good(u));
        await new LetterAssistant(chat).AnalyzeAsync(longLetter, _ => { }, default);
        check("every piece of a long letter is translated",
            chat.Asked.Count(a => a.StartsWith("Translate the following letter")) == pieces.Count);

        // The Windows character table must not rewrite Japanese names.
        var japanese = await new LetterAssistant(new FakeChat((u, _) => Good(u)), _ => "CHANGED")
            .AnalyzeAsync("株式会社テストです。", _ => { }, default);
        check("Japanese letters skip the character conversion", japanese.Translation != "CHANGED");

        const string Ok = "{\"choices\":[{\"message\":{\"content\":\"<think>x</think>好\"},\"finish_reason\":\"length\"}],"
            + "\"usage\":{\"prompt_tokens\":1000,\"completion_tokens\":500}}";
        var fake = new CloudTests.Fake(_ => (200, Ok));
        var usage = new UsageGuard();
        var big = LetterModels.All[1];
        var cloud = new CloudLetterChat(makeClient(fake, usage, null), big);
        var answer = await cloud.AskAsync("rules", "text", default);
        usage.RecordLetter();
        double expected = (1000 * big.InputPerMillion + 500 * big.OutputPerMillion) / 1e6;
        var report = usage.Report();
        check("cloud letter reply read", answer == new ChatReply("好", true)
            && fake.Url.EndsWith("/ai/v1/chat/completions"));
        check("letter use is recorded separately", report.Letters == 1 && report.Translations == 0
            && Math.Abs(report.LetterNeurons - expected) < 0.001 && Math.Abs(report.Neurons - expected) < 0.001
            && report.Models[big.Id].Requests == 1);
        using (var sent = JsonDocument.Parse(fake.Body))
            check("letter request has system rules and a long enough reply",
                sent.RootElement.GetProperty("messages")[0].GetProperty("role").GetString() == "system"
                && sent.RootElement.GetProperty("max_tokens").GetInt32() == 6000);

        var tooLong = new FakeChat((u, _) => Good(u));
        bool refused = false;
        try { await new LetterAssistant(tooLong).AnalyzeAsync(new string('a', 20001), _ => { }, default); }
        catch (ArgumentException) { refused = true; }
        check("oversized letter is refused before sending", refused && tooLong.Asked.Count == 0);
    }
}
