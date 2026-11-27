using System.Text.Json;
using Lexi.Core;

internal static class HistoryGlossChecks
{
    public static async Task Run(string root)
    {
        void Check(bool ok,string name) { if(!ok) throw new Exception("FAIL: "+name); Console.WriteLine("PASS: "+name); }
        var workspace = Path.Combine(root,"history-gloss-"+Guid.NewGuid().ToString("N"));
        var history = new QueryHistory(workspace);
        Check(history.Entries.Count==0 && history.Error=="", "new history starts empty without invented or reimported examples");
        var now=DateTimeOffset.UtcNow;
        Check(history.Record("  TEE  ",false,now) && history.Record("tee",false,now.AddSeconds(1)), "valid explicit queries are persisted");
        history.Record("TEE",false,now.AddSeconds(2));
        Check(history.Entries.Select(e=>e.Query).SequenceEqual(new[]{"TEE","tee"}), "repeated history queries move to front and preserve acronym versus lowercase identity");
        var text="First paragraph.\r\n\r\nSecond paragraph.";
        history.Record(text,true,now.AddSeconds(3));
        var reopened=new QueryHistory(workspace);
        Check(reopened.Entries[0].Query=="First paragraph.\n\nSecond paragraph." && reopened.Entries[0].Preview=="First paragraph. Second paragraph." && reopened.Entries[0].Translation,
            "history persists full translation paragraphs while exposing only a one-line preview");
        var cache=new Cache(workspace);
        await cache.WriteAsync("fixture-cache","TEE",JsonDocument.Parse("{\"value\":\"retained\"}").RootElement);
        Check(reopened.Remove(reopened.Entries.Single(e=>e.Query=="TEE")), "individual history deletion succeeds");
        var afterDelete=new QueryHistory(workspace);
        Check(afterDelete.Entries.All(e=>e.Query!="TEE") && afterDelete.Entries.Any(e=>e.Query=="tee") && cache.Read<JsonElement>("fixture-cache","TEE").GetProperty("value").GetString()=="retained",
            "deletion persists across restart, preserves other rows and leaves definition caches untouched");
        Check(!afterDelete.Record("   ",false) && !afterDelete.Record(new string('x',Queries.MaxLength+1),true), "blank or invalid submissions never enter history");
        for(int i=0;i<40;i++) afterDelete.Record("query-"+i,false,now.AddMinutes(i+1));
        Check(afterDelete.Entries.Count > 30 && new QueryHistory(workspace).Entries[0].Query=="query-39" && afterDelete.Entries.Any(e=>e.Query=="query-0"),
            "history bounds retention and keeps most recent submissions after reload");
        var ordered = new QueryHistory(Path.Combine(workspace,"ordered"));
        ordered.Record("newer",false,now.AddMinutes(2)); ordered.Record("older",false,now);
        ordered.Record("newer",false,now.AddMinutes(1));
        Check(ordered.Entries[0].Query == "newer" && ordered.Entries[0].QueriedAt == now.AddMinutes(2) && ordered.Entries[0].Visits == 2,
            "late background history writes preserve submission order, most recent time and repeat count");
        var broken=Path.Combine(workspace,"broken"); Directory.CreateDirectory(broken);
        File.WriteAllText(Path.Combine(broken,"history.json"),"invalid json");
        var brokenHistory=new QueryHistory(broken);
        Check(brokenHistory.Entries.Count==0 && brokenHistory.Error.Length>0 && brokenHistory.Record("recovered",false), "damaged history cannot block lookup and a later explicit submission can restore it");
        var blocked=Path.Combine(workspace,"blocked"); Directory.CreateDirectory(Path.Combine(blocked,"history.json"));
        var blockedHistory=new QueryHistory(blocked);
        Check(!blockedHistory.Record("unsaved",false) && blockedHistory.Entries.Count==0 && blockedHistory.Error.Length>0,
            "failed persistence is reported without pretending the history mutation succeeded");
        await CheckEnglishEquivalents(workspace);
        var sense=new AiSense("noun","A concept.","一个已经命名的概念", "", "", "", [], Gloss:"简短解释", CoreMeaning:true, ChineseTerm:"约定译名");
        Check(QuickRead.SummaryText(sense)=="约定译名：简短解释" && QuickRead.ChineseDefinition(sense)=="约定译名；一个已经命名的概念",
            "both overview and full definition retain a supplied Chinese equivalent before explanatory prose");
        Check(QuickRead.SummaryText(sense with {Gloss="约定译名：简短解释"})=="约定译名：简短解释" && QuickRead.ChineseDefinition(sense with {Chinese="约定译名；已有解释"})=="约定译名；已有解释",
            "translation-first responses are not prefixed twice");
        Check(QuickRead.SummaryText(sense with {Gloss=new string('词',30)})=="约定译名", "tight summaries keep the name instead of truncating a descriptive clause");
        Check(QuickRead.SummaryText(sense with {ChineseTerm=""})=="简短解释" && QuickRead.SummaryText(sense with {ChineseTerm="Unknown English"})=="简短解释",
            "missing or malformed equivalents retain a description without inventing a translation");
        var model=new LookupModel("codex","fixture");
        var unnamed=new SenseCandidate("m0s0",model,sense with {ChineseTerm=""},"unverified",false);
        var named=unnamed with {Id="m1s0",Sense=sense};
        Check(QuickRead.Create([new([unnamed,named])],[],[]).Single().Text=="约定译名：简短解释",
            "merged equivalent wording can supply a translation omitted by the representative");
        Check(QuickRead.Create([new([unnamed,named with {Provisional=true}])],[],[]).Single().Text=="简短解释",
            "unfinished translations never enter a completed overview");
        var entry=new AiEntry("fixture",true,[sense],"","unverified",WordForms:[]);
        var parsed=CodexDictionary.ParseAndValidate(JsonSerializer.Serialize(entry,Json.Flexible),"fixture",null,true);
        Check(parsed.Senses[0].ChineseTerm=="约定译名" && StreamingEntry.Read(JsonSerializer.Serialize(entry,Json.Flexible),"fixture")!.Senses[0].ChineseTerm=="约定译名",
            "structured equivalents survive complete validation and streaming definition display");
        var settings=new AppSettings {Provider=model.Provider,Model=model.Model,ParallelLookup=false,MergeSenses=false};
        var legacyCache=new Cache(Path.Combine(workspace,"legacy"));
        await legacyCache.WriteAsync("ai-v5",model.CacheKey("fixture",settings),new AiEnvelope(entry with {Senses=[sense with {ChineseTerm=""}]},CodexDictionary.EvidenceHash(null),now,model.Model,settings.ReasoningEffort,model.Provider));
        int calls=0;
        var coordinator=new DictionaryCoordinator(legacyCache,(_,_,_,_,_,_)=>{calls++;return Task.FromResult(entry);},(_,_,_)=>throw new Exception("No separate summary call"));
        settings.Online=false;
        var offline=await coordinator.LookupAsync("fixture",null,settings,false,CancellationToken.None);
        Check(calls==0 && offline.Groups.Length==1, "older gloss caches remain available offline before equivalent enrichment");
        settings.Online=true;
        var retained=await coordinator.LookupAsync("fixture",null,settings,false,CancellationToken.None);
        Check(calls==0 && retained.Answers.Single().Entry!.Senses[0].ChineseTerm=="", "legacy caches stay unchanged online until explicit regeneration");
        var refreshed=await coordinator.LookupAsync("fixture",null,settings,true,CancellationToken.None);
        await coordinator.LookupAsync("fixture",null,settings,false,CancellationToken.None);
        Check(calls==1 && refreshed.Answers.Single().Entry!.Senses[0].ChineseTerm=="约定译名", "explicit regeneration enriches legacy results and subsequent queries reuse them");
    }

    private static async Task CheckEnglishEquivalents(string workspace)
    {
        const string query = "对抗性";
        var model = new LookupModel("codex", "fixture");
        var general = new AiSense("noun", "A relationship marked by active opposition.", "相互对立的关系", "", "", "", [],
            Gloss: "相互对立", CoreMeaning: true, EnglishTerm: "antagonism");
        var adjective = general with { PartOfSpeech = "adjective", Chinese = "有对抗性质的", English = "Involving opposition.",
            EnglishTerm = "adversarial", CoreMeaning = false };
        var entry = new AiEntry(query, true, [general, adjective], "", "unverified", WordForms: []);
        string Encode(AiEntry value) => JsonSerializer.Serialize(value, Json.Options);
        void Expect(bool ok, string name)
        {
            if (!ok) throw new Exception("FAIL: " + name);
            Console.WriteLine("PASS: " + name);
        }
        var parsed = CodexDictionary.ParseAndValidate(Encode(entry), query, null, true);
        Expect(parsed.Senses.Select(s => s.EnglishTerm).SequenceEqual(new[] { "antagonism", "adversarial" }) &&
            StreamingEntry.Read(Encode(entry), query)?.Senses[1].EnglishTerm == "adversarial",
            "Chinese entries retain the English translation of each sense in both output paths");
        var legacy = entry with { Senses = [general with { EnglishTerm = null }] };
        foreach (var invalid in new string?[] { null, "", "对抗性" })
        {
            var bad = legacy with { Senses = [general with { EnglishTerm = invalid }] };
            try { CodexDictionary.ParseAndValidate(Encode(bad), query, null, true); throw new Exception("Missing English equivalent accepted"); }
            catch (InvalidDataException) { }
        }
        Expect(StreamingEntry.Read(Encode(legacy), query) == null &&
            CodexDictionary.ParseAndValidate(Encode(legacy), query, null).Found,
            "a missing equivalent is rejected in new Chinese answers but old ones remain readable");
        var phrase = entry with { Word = "格格不入", Senses = [general with { EnglishTerm = "out of place" }] };
        Expect(CodexDictionary.ParseAndValidate(Encode(phrase), phrase.Word, null, true).Senses[0].EnglishTerm == "out of place",
            "a usable multiword translation is accepted");
        var view = new QueryPresentation();
        view.BeginDictionary(query, query);
        LookupSnapshot Snapshot(AiEntry value, ModelPhase phase)
        {
            ModelAnswer[] answers = [new(model, phase, value)];
            return new(answers, SenseMerging.Group(answers));
        }
        view.ApplyAnswers(Snapshot(parsed, ModelPhase.Streaming), null, false);
        Expect(view.QuickRead.Text == "antagonism" && view.QuickRead.State == "预览", "streamed overview previews the translated core sense");
        var snapshot = Snapshot(parsed, ModelPhase.Complete);
        view.ApplyAnswers(snapshot, null);
        Expect(view.QuickRead.Text == "antagonism" && view.Answers!.Senses[0].English.StartsWith("antagonism — ") &&
            view.Answers.Senses[1].English.StartsWith("adversarial — "), "overview and sense rows give usable translations");
        var chosen = view.Answers!.Senses[1].Key;
        view.ApplyContext("测试语境", new("", chosen, "有对抗性质的"));
        Expect(view.QuickRead.Text == "adversarial：有对抗性质的", "sentence lookup keeps the English translation of the selected sense");
        var model2 = new LookupModel("claude", "fixture");
        var grouped = new SenseGroup([snapshot.Groups[0].Representative,
            new("m1s0", model2, general with { EnglishTerm = "hostility" }, "unverified", false)]);
        Expect(QuickRead.Create([grouped], [], [], model2, chineseQuery: true).Single().Text == "hostility" &&
            QueryPresentation.Sense(grouped.Variants[1], "", null).English.StartsWith("hostility — "),
            "grouping preserves the lead model's translation and the alternative wording");
        Expect(DefinitionQuality.Evaluate(new("chinese", query, []), legacy).Any(f => f.Rule == "english-equivalent" && !f.Passed),
            "quality evaluation catches Chinese entries with explanations but no English equivalent");
        var local = new LocalHit(new("Test dictionary", "zh/en", 1, 0, "", "", "test", "", true),
            new("對抗性", "", "antagonistic", "", "", 0));
        var saved = new SavedQueries(new Cache(Path.Combine(workspace, "chinese-cache")));
        await saved.SaveDictionaryAsync(new(query, [local], [], [], [], null, null, Snapshot(legacy, ModelPhase.Complete),
            QueryPresentation.NoPronunciation, false, false, DateTimeOffset.UtcNow), CancellationToken.None);
        var restored = saved.Dictionary(query)!;
        view.BeginDictionary(query, query);
        view.BeginOverview(restored.Local);
        view.ApplyAnswers(restored.Result, null);
        Expect(view.QuickRead is { Text: "antagonistic", State: "词典摘录" } && view.QuickRead.Tooltip.Contains(local.Dictionary.Name) &&
            view.Answers!.Notices.Any(n => n.Text.Contains("重新生成")), "legacy lookup exposes its saved dictionary translation without inventing per-sense matches");
        var untouchedLibrary = new TaskCompletionSource<OfflineLibrary>();
        var preview = await InputPreview.ReadAsync(query, saved, untouchedLibrary.Task, new AppSettings { OfflineEnabled = false });
        Expect(preview?.Text == "antagonistic", "input preview restores the English equivalent without loading providers or dictionaries");
    }
}
