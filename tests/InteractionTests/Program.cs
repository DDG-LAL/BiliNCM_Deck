using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

static class InteractionTests
{
    static int failures;
    static Assembly asm = null!;
    static Type textType = null!;
    static Type configType = null!;
    static Type welcomeType = null!;
    static Type annType = null!;
    static Type serviceType = null!;
    static Type llmType = null!;
    static Type aiType = null!;
    static Type secretType = null!;

    static void Check(string name, bool ok, string detail = "")
    {
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}{(detail.Length > 0 ? "  " + detail : "")}");
        if (!ok) failures++;
    }

    static object StaticCall(Type type, string method, params object[] args)
        => type.GetMethod(method, BindingFlags.Public | BindingFlags.Static)!.Invoke(null, args)!;

    static object Call(object target, string method, params object[] args)
        => target.GetType().GetMethod(method, BindingFlags.Public | BindingFlags.Instance)!.Invoke(target, args)!;

    static void SetProp(object target, string name, object value)
        => target.GetType().GetProperty(name)!.SetValue(target, value);

    static object GetProp(object target, string name)
        => target.GetType().GetProperty(name)!.GetValue(target)!;

    static object NewService(bool dryRun, int liveStatus = 0, long selfUid = 999)
    {
        Func<string> cookie = () => "bili_jct=test; SESSDATA=test";
        Func<long> realRoom = () => 123L;
        Func<long> shortRoom = () => 123L;
        Func<long> self = () => selfUid;
        Func<int> live = () => liveStatus;
        Action<string, ConsoleColor> log = (m, c) => { };
        var ctor = serviceType.GetConstructors().Single(c => c.GetParameters().Length == 7);
        return ctor.Invoke(new object[] { cookie, realRoom, shortRoom, self, live, log, dryRun });
    }

    static void SetConfig(object service, object cfg)
        => serviceType.GetField("_config", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(service, cfg);

    static string Sim(object service, object payload)
        => (string)Call(service, "SimulateJson", JsonSerializer.Serialize(payload))!;

    static bool SimOk(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True;
    }

    static string SimError(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.TryGetProperty("error", out var err) ? err.GetString() ?? "" : "";
    }

    static List<string> QueueTexts(object service)
    {
        var queue = (IList)serviceType.GetField("_queue", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(service)!;
        var list = new List<string>();
        foreach (var item in queue)
            list.Add((string)item.GetType().GetField("Text", BindingFlags.Public | BindingFlags.Instance)!.GetValue(item)!);
        return list;
    }

    static int BufferCount(object service, string fieldName)
    {
        var value = serviceType.GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(service)!;
        return value is ICollection collection ? collection.Count : 0;
    }

    static void Flush(object service) => Call(service, "FlushNow");

    static byte[] Varint(ulong value)
    {
        var bytes = new List<byte>();
        do
        {
            byte b = (byte)(value & 0x7F);
            value >>= 7;
            if (value != 0) b |= 0x80;
            bytes.Add(b);
        } while (value != 0);
        return bytes.ToArray();
    }

    static byte[] PbFieldVarint(int field, ulong value)
    {
        var bytes = new List<byte>();
        bytes.AddRange(Varint((ulong)(field << 3)));
        bytes.AddRange(Varint(value));
        return bytes.ToArray();
    }

    static byte[] PbFieldString(int field, string value)
    {
        byte[] data = Encoding.UTF8.GetBytes(value);
        var bytes = new List<byte>();
        bytes.AddRange(Varint((ulong)((field << 3) | 2)));
        bytes.AddRange(Varint((ulong)data.Length));
        bytes.AddRange(data);
        return bytes.ToArray();
    }

    static byte[] InteractWordV2Pb(long uid, string name, int msgType, long timestamp)
    {
        var bytes = new List<byte>();
        bytes.AddRange(PbFieldVarint(1, (ulong)uid));
        bytes.AddRange(PbFieldString(2, name));
        bytes.AddRange(PbFieldVarint(5, (ulong)msgType));
        bytes.AddRange(PbFieldVarint(6, 31156483));
        bytes.AddRange(PbFieldVarint(7, (ulong)timestamp));
        return bytes.ToArray();
    }

    static int Main()
    {
        string baseDir = AppContext.BaseDirectory;
        foreach (string file in new[] { "interaction.log", "llm-usage.log", "interaction-config.json", "interaction-usage.json" })
        {
            try { File.Delete(Path.Combine(baseDir, file)); } catch { }
        }

        asm = Assembly.LoadFrom(Path.Combine(baseDir, "BiliNCM-Deck.dll"));
        textType = asm.GetType("BiliNetEaseIntegratedApp.InteractionText", true)!;
        configType = asm.GetType("BiliNetEaseIntegratedApp.InteractionConfig", true)!;
        welcomeType = asm.GetType("BiliNetEaseIntegratedApp.WelcomeConfig", true)!;
        annType = asm.GetType("BiliNetEaseIntegratedApp.AnnouncementConfig", true)!;
        serviceType = asm.GetType("BiliNetEaseIntegratedApp.InteractionService", true)!;
        llmType = asm.GetType("BiliNetEaseIntegratedApp.LlmClient", true)!;
        aiType = asm.GetType("BiliNetEaseIntegratedApp.AiChatConfig", true)!;
        secretType = asm.GetType("BiliNetEaseIntegratedApp.SecretStore", true)!;

        string Norm(string raw) => (string)StaticCall(textType, "NormalizeDisplayName", raw, 5, new[] { "official" });
        Check("username Chinese suffix", Norm("幸福的快乐小小猫") == "快乐小小猫", Norm("幸福的快乐小小猫"));
        Check("username decorations + official", Norm("★张三Official★") == "张三", Norm("★张三Official★"));
        Check("username whitespace", Norm("Ａ B C") == "ＡBC", Norm("Ａ B C"));
        Check("username short full", Norm("小猫") == "小猫", Norm("小猫"));

        string batch = (string)StaticCall(textType, "BuildBatchMessage",
            "欢迎 {user} 进入直播间~ {welc}", new[] { "快乐小小猫", "很长的用户名", "第三位观众" }, 10, "{welc}", "你好呀~", 40, 3);
        Check("batch welcome fits", batch.Length <= 40 && batch.Contains("欢迎") && batch.Contains("等10人") && !batch.Contains("{user}"), batch);
        string genericBatch = (string)StaticCall(textType, "BuildBatchMessage",
            "欢迎 {user} 进入直播间~ 这里是特别长的欢迎后缀文字", new[] { "非常非常长的名字" }, 5, "{welc}", "你好呀~", 20, 3);
        Check("batch welcome generic fallback", genericBatch.Length <= 40 && genericBatch.Contains("新朋友"), genericBatch);
        string fit = (string)StaticCall(textType, "FitMessage", "这是一段很长的回答，用来测试四十个字符的截断策略。这里还有更多内容。", 40, true);
        Check("fit message", fit.Length <= 40 && fit.Length > 0, "len=" + fit.Length);

        string phrase = (string)StaticCall(textType, "ChoosePhrase", "谢谢你~", new List<string> { "感谢支持~", "比心~" })!;
        string phraseDefault = (string)StaticCall(textType, "ChoosePhrase", "谢谢你~", new List<string>())!;
        Check("custom phrase selection", (phrase == "感谢支持~" || phrase == "比心~") && phraseDefault == "谢谢你~", phrase + " / " + phraseDefault);

        var parserType = asm.GetType("BiliNetEaseIntegratedApp.BiliLiveEventParser", true)!;
        var parseV2 = parserType.GetMethods(BindingFlags.Public | BindingFlags.Static)
            .First(m => m.Name == "TryParseInteractWordV2" && m.GetParameters()[0].ParameterType == typeof(string));
        string v2Json = "{\"cmd\":\"INTERACT_WORD_V2\",\"data\":{\"pb\":\"" +
            Convert.ToBase64String(InteractWordV2Pb(321, "★测试观众Official", 1, 1798132896)) + "\"}}";
        var v2Args = new object[] { v2Json, null! };
        bool v2Ok = (bool)parseV2.Invoke(null, v2Args)!;
        object v2Info = v2Args[1];
        Check("INTERACT_WORD_V2 enter parse",
            v2Ok &&
            (string)GetProp(v2Info, "uid") == "321" &&
            (string)GetProp(v2Info, "uname") == "★测试观众Official" &&
            (int)GetProp(v2Info, "msgType") == 1 &&
            (long)GetProp(v2Info, "timestamp") == 1798132896L,
            "uid/name/msg_type/timestamp");
        var badV2Args = new object[] { "{\"cmd\":\"INTERACT_WORD_V2\",\"data\":{\"pb\":\"***\"}}", null! };
        Check("INTERACT_WORD_V2 invalid payload rejected", !(bool)parseV2.Invoke(null, badV2Args)!, "bad base64");

        var defaultCfg = StaticCall(configType, "CreateDefault");
        var defaultWelcome = GetProp(defaultCfg, "thanks");
        var defaultAnn = GetProp(defaultCfg, "announcements");
        var defaultContents = (IList)GetProp(defaultAnn, "contents")!;
        var defaultSuffixes = (IList)GetProp(defaultCfg, "displayNameSuffixes")!;
        Check("config defaults", (int)GetProp(defaultCfg, "maxDanmakuChars") == 40 &&
            !(bool)GetProp(defaultWelcome, "enabled") &&
            defaultContents.Count == 1 && defaultSuffixes.Count == 1 &&
            !defaultContents.Cast<object>().Any(x => (x.ToString() ?? "").Contains("{wake}")),
            "defaults");

        var cfgNorm = Activator.CreateInstance(configType)!;
        SetProp(cfgNorm, "maxDanmakuChars", 999);
        SetProp(cfgNorm, "displayNameSuffixes", new List<string> { "official", "Official", " " });
        var normWelcome = Activator.CreateInstance(welcomeType)!;
        SetProp(normWelcome, "welcomeAggregationSeconds", 99);
        SetProp(normWelcome, "welcomeCooldownMinutes", -1);
        SetProp(normWelcome, "maxNames", 9);
        SetProp(cfgNorm, "thanks", normWelcome);
        var normAnn = Activator.CreateInstance(annType)!;
        SetProp(normAnn, "intervalMinutes", 99);
        SetProp(normAnn, "randomRangeMinutes", -5);
        SetProp(cfgNorm, "announcements", normAnn);
        var normalized = Call(cfgNorm, "Normalize");
        var normSuffixes = (IList)GetProp(normalized, "displayNameSuffixes")!;
        var normWelcomeOut = GetProp(normalized, "thanks");
        var normAnnOut = GetProp(normalized, "announcements");
        Check("config normalize clamps/dedupes",
            (int)GetProp(normalized, "maxDanmakuChars") == 80 &&
            normSuffixes.Count == 1 &&
            (int)GetProp(normWelcomeOut, "welcomeAggregationSeconds") == 30 &&
            (int)GetProp(normWelcomeOut, "welcomeCooldownMinutes") == 0 &&
            (int)GetProp(normWelcomeOut, "maxNames") == 3 &&
            (int)GetProp(normAnnOut, "intervalMinutes") == 20 &&
            (int)GetProp(normAnnOut, "randomRangeMinutes") == 0,
            "clamp");

        string protectedSecret = (string)StaticCall(secretType, "Protect", "sk-test-secret")!;
        string unprotectedSecret = (string)StaticCall(secretType, "Unprotect", protectedSecret)!;
        Check("DPAPI round-trip and no plaintext",
            protectedSecret.Length > 0 && !protectedSecret.Contains("sk-test-secret") && unprotectedSecret == "sk-test-secret",
            "len=" + protectedSecret.Length);

        // Legacy config with removed AI/gift/follow fields must load cleanly.
        string legacyConfigPath = Path.Combine(baseDir, "interaction-config.json");
        File.WriteAllText(legacyConfigPath,
            "{\"schemaVersion\":1,\"maxDanmakuChars\":40,\"logDetailed\":false,\"displayNameSuffixes\":[\"official\"]," +
            "\"ai\":{\"enabled\":true,\"apiKeyProtected\":\"legacy-secret\"}," +
            "\"thanks\":{\"enabled\":true,\"welcomeEnabled\":true,\"giftEnabled\":true,\"followEnabled\":true," +
            "\"welcomeTemplate\":\"欢迎 {user} 进入直播间~ {welc}\",\"welcomeDefault\":\"你好呀~\"}," +
            "\"announcements\":{\"enabled\":true,\"intervalMinutes\":5,\"randomRangeMinutes\":1,\"contents\":[\"旧公告\"]}}",
            new UTF8Encoding(false));
        var legacySvc = NewService(false, 1);
        string legacyJson = (string)Call(legacySvc, "GetConfigJson")!;
        using (var ldoc = JsonDocument.Parse(legacyJson))
        {
            var cfgEl = ldoc.RootElement.GetProperty("config");
            Check("legacy config loads and drops removed fields",
                cfgEl.GetProperty("thanks").GetProperty("enabled").GetBoolean() &&
                cfgEl.GetProperty("announcements").GetProperty("contents")[0].GetString() == "旧公告" &&
                !legacyJson.Contains("legacy-secret") &&
                !legacyJson.Contains("apiKeyProtected") &&
                !legacyJson.Contains("giftEnabled") &&
                !legacyJson.Contains("followEnabled") &&
                !legacyJson.Contains("\"ai\""),
                "legacy migration");
        }

        var simSvc = NewService(true, 0);
        var simCfg = StaticCall(configType, "CreateDefault");
        var simWelcome = GetProp(simCfg, "thanks");
        SetProp(simWelcome, "enabled", true);
        SetProp(simWelcome, "welcomeAggregationSeconds", 5);
        SetProp(simWelcome, "welcomeCooldownMinutes", 30);
        SetProp(simWelcome, "maxNames", 3);
        SetProp(simWelcome, "welcomeCustom", new List<string> { "欢迎支持~" });
        var simAnn = GetProp(simCfg, "announcements");
        SetProp(simAnn, "enabled", true);
        SetProp(simAnn, "intervalMinutes", 5);
        SetProp(simAnn, "randomRangeMinutes", 1);
        SetProp(simAnn, "randomMode", false);
        SetProp(simAnn, "contents", new List<string> { "公告一", "公告二" });
        SetProp(simCfg, "maxDanmakuChars", 40);
        SetConfig(simSvc, simCfg);

        using (var statusDoc = JsonDocument.Parse((string)Call(simSvc, "GetStatusJson")!))
        {
            var st = statusDoc.RootElement.GetProperty("status");
            Check("dry-run status visible",
                st.GetProperty("dryRun").GetBoolean() &&
                st.GetProperty("live").GetBoolean() &&
                !st.GetProperty("actualLive").GetBoolean() &&
                !st.TryGetProperty("aiEnabled", out _),
                "status");
        }

        Check("dry-run reset", SimOk(Sim(simSvc, new { @event = "reset" })));
        Sim(simSvc, new { @event = "enter", uid = "10", name = "★测试观众Official" });
        Check("enter buffered", BufferCount(simSvc, "_welcomeBuffer") == 1, "welcome=1");
        Flush(simSvc);
        var welcomeTexts = QueueTexts(simSvc);
        Check("welcome message rendered", welcomeTexts.Count == 1 &&
            welcomeTexts[0].Contains("欢迎 测试观众") && welcomeTexts[0].Length <= 40 &&
            (welcomeTexts[0].Contains("欢迎支持~") || welcomeTexts[0].Contains("你好呀~")),
            string.Join(" | ", welcomeTexts));
        Sim(simSvc, new { @event = "enter", uid = "10", name = "★测试观众Official" });
        Flush(simSvc);
        Check("welcome cooldown", QueueTexts(simSvc).Count == 1, "count=" + QueueTexts(simSvc).Count);

        Check("sim reset before batch", SimOk(Sim(simSvc, new { @event = "reset" })));
        Sim(simSvc, new { @event = "enter", uid = "11", name = "观众一" });
        Sim(simSvc, new { @event = "enter", uid = "12", name = "观众二" });
        Sim(simSvc, new { @event = "enter", uid = "13", name = "观众三" });
        Sim(simSvc, new { @event = "enter", uid = "14", name = "观众四" });
        Flush(simSvc);
        var batchTexts = QueueTexts(simSvc);
        Check("batch welcome max 3 + count + length",
            batchTexts.Count == 1 && batchTexts[0].Length <= 40 && batchTexts[0].Contains("等4人"),
            string.Join(" | ", batchTexts));

        Check("sim reset before announcements", SimOk(Sim(simSvc, new { @event = "reset" })));
        Check("simulate announcement 1", SimOk(Sim(simSvc, new { @event = "announcement" })));
        Check("simulate announcement 2", SimOk(Sim(simSvc, new { @event = "announcement" })));
        var annTexts = QueueTexts(simSvc);
        Check("announcement sequential + length",
            annTexts.Count == 2 && annTexts[0] == "公告一" && annTexts[1] == "公告二" && annTexts.All(x => x.Length <= 40),
            string.Join(" | ", annTexts));
        SetProp(simAnn, "enabled", false);
        string annDisabled = Sim(simSvc, new { @event = "announcement" });
        Check("announcement disabled rejected", !SimOk(annDisabled) && SimError(annDisabled) == "announcements_disabled", SimError(annDisabled));
        SetProp(simAnn, "enabled", true);

        Check("removed follow event rejected", !SimOk(Sim(simSvc, new { @event = "follow" })) && SimError(Sim(simSvc, new { @event = "follow" })) == "unknown_event", "follow removed");
        Check("removed gift event rejected", !SimOk(Sim(simSvc, new { @event = "gift" })) && SimError(Sim(simSvc, new { @event = "gift" })) == "unknown_event", "gift removed");

        var liveSvc = NewService(false, 1);
        Check("simulation disabled outside dry-run",
            SimError(Sim(liveSvc, new { @event = "enter" })) == "simulation_disabled",
            "disabled");

        string logPath = Path.Combine(baseDir, "interaction.log");
        try { File.Delete(logPath); } catch { }
        var qSvc = NewService(true, 0);
        var qCfg = StaticCall(configType, "CreateDefault");
        SetProp(GetProp(qCfg, "thanks"), "enabled", true);
        SetProp(GetProp(qCfg, "announcements"), "enabled", true);
        SetConfig(qSvc, qCfg);
        Call(qSvc, "Start");
        var enqueue = serviceType.GetMethod("Enqueue", BindingFlags.NonPublic | BindingFlags.Instance)!;
        enqueue.Invoke(qSvc, new object[] { "announcement", "公告最低", 2, TimeSpan.FromSeconds(30), "q1" });
        enqueue.Invoke(qSvc, new object[] { "welcome", "欢迎较高", 1, TimeSpan.FromSeconds(30), "q2" });
        Thread.Sleep(1900);
        Call(qSvc, "Dispose");
        var dryRunEntries = new List<string>();
        bool hasSentAction = false;
        if (File.Exists(logPath))
        {
            foreach (string line in File.ReadAllLines(logPath, Encoding.UTF8))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                string action = root.TryGetProperty("action", out var a) ? a.GetString() ?? "" : "";
                if (action == "dry_run")
                    dryRunEntries.Add(root.GetProperty("module").GetString() ?? "");
                if (action == "sent")
                    hasSentAction = true;
            }
        }
        Check("dry-run priority welcome>announcement",
            dryRunEntries.Count >= 2 && dryRunEntries[0] == "welcome" && dryRunEntries[1] == "announcement" && !hasSentAction,
            string.Join(">", dryRunEntries));

        string saveResult = (string)Call(simSvc, "SaveConfigJson",
            "{\"config\":{\"thanks\":{\"enabled\":true,\"welcomeTemplate\":\"欢迎 {user} ~ {welc}\",\"welcomeDefault\":\"你好呀~\"}," +
            "\"announcements\":{\"enabled\":true,\"intervalMinutes\":5,\"randomRangeMinutes\":1,\"contents\":[\"保存测试\"]}}}")!;
        Check("config save wrapper", saveResult.Contains("\"ok\":true") && saveResult.Contains("保存测试") && !saveResult.Contains("\"ai\""), "save");
        // Restore test config references after SaveConfigJson replaced service config.
        SetConfig(simSvc, simCfg);

        var listener = new HttpListener();
        int port1 = 18081;
        listener.Prefixes.Add($"http://127.0.0.1:{port1}/");
        listener.Start();
        string captured = "";
        var serverTask = Task.Run(async () =>
        {
            var ctx = await listener.GetContextAsync();
            using (var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8))
                captured = await reader.ReadToEndAsync();
            byte[] payload = Encoding.UTF8.GetBytes("{\"choices\":[{\"message\":{\"content\":\"测试回答\"}}],\"usage\":{\"prompt_tokens\":12,\"completion_tokens\":3}}");
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = "application/json";
            ctx.Response.ContentLength64 = payload.Length;
            await ctx.Response.OutputStream.WriteAsync(payload, 0, payload.Length);
            ctx.Response.Close();
            listener.Stop();
        });

        var llm = Activator.CreateInstance(llmType)!;
        var llmCfg = Activator.CreateInstance(aiType)!;
        SetProp(llmCfg, "provider", "deepseek");
        SetProp(llmCfg, "baseUrl", $"http://127.0.0.1:{port1}");
        SetProp(llmCfg, "model", "mock-model");
        SetProp(llmCfg, "apiKeyProtected", protectedSecret);
        SetProp(llmCfg, "timeoutSeconds", 15);
        SetProp(llmCfg, "temperature", 0.65);
        SetProp(llmCfg, "priceInputPerMillion", 0.3);
        SetProp(llmCfg, "priceOutputPerMillion", 1.2);
        SetProp(llmCfg, "priceCurrency", "USD");
        SetProp(llmCfg, "usdToCny", 7.2);
        var chatMethod = llmType.GetMethod("ChatAsync")!;
        var chatTask = (Task)chatMethod.Invoke(llm, new object[] { llmCfg, "system", "user", 80, CancellationToken.None })!;
        chatTask.GetAwaiter().GetResult();
        serverTask.Wait(5000);
        var result = chatTask.GetType().GetProperty("Result")!.GetValue(chatTask)!;
        string resultContent = (string)GetProp(result, "content");
        bool resultOk = (bool)GetProp(result, "ok");
        Check("dormant LLM client still works (request body + no key)",
            resultOk && resultContent == "测试回答" &&
            captured.Contains("\"thinking\":{\"type\":\"disabled\"}") &&
            captured.Contains("\"messages\"") && !captured.Contains("sk-test-secret"),
            "body=" + captured.Substring(0, Math.Min(160, captured.Length)));

        var spectrumType = asm.GetType("BiliNetEaseIntegratedApp.AudioSpectrumService", true)!;
        var spectrum = spectrumType.GetConstructors()[0].Invoke(new object[] { null! });
        string spectrumJson = (string)Call(spectrum, "GetFrameJson")!;
        using (var sdoc = JsonDocument.Parse(spectrumJson))
        {
            var root = sdoc.RootElement;
            bool spectrumOk = root.GetProperty("ok").GetBoolean() &&
                root.GetProperty("bands").GetArrayLength() == 64 &&
                root.GetProperty("wave").GetArrayLength() == 96;
            Check("spectrum frame JSON shape", spectrumOk, "bands=64 wave=96");
        }
        var spectrumWindow = (float[])spectrumType.GetField("_window", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(spectrum)!;
        for (int i = 0; i < spectrumWindow.Length; i++)
            spectrumWindow[i] = (float)(0.4 * Math.Sin(2.0 * Math.PI * 1000.0 * i / 48000.0));
        var processWindow = spectrumType.GetMethod("ProcessWindow", BindingFlags.NonPublic | BindingFlags.Instance)!;
        processWindow.Invoke(spectrum, new object[] { 48000 });
        string spectrumJson2 = (string)Call(spectrum, "GetFrameJson")!;
        using (var sdoc2 = JsonDocument.Parse(spectrumJson2))
        {
            double maxBand = 0, maxWave = 0;
            foreach (var b in sdoc2.RootElement.GetProperty("bands").EnumerateArray()) maxBand = Math.Max(maxBand, Math.Abs(b.GetDouble()));
            foreach (var w in sdoc2.RootElement.GetProperty("wave").EnumerateArray()) maxWave = Math.Max(maxWave, Math.Abs(w.GetDouble()));
            Check("spectrum FFT detects 1kHz tone", maxBand > 0.1 && maxWave > 0.05, $"maxBand={maxBand:0.000} maxWave={maxWave:0.000}");
        }
        if (spectrum is IDisposable spectrumDisposable) spectrumDisposable.Dispose();

        Console.WriteLine(failures == 0 ? "ALL INTERACTION TESTS PASSED" : failures + " TEST(S) FAILED");
        return failures == 0 ? 0 : 1;
    }
}
