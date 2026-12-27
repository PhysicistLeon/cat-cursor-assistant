using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace CatCursor.Assistant
{
    public sealed class Config
    {
        public string url { get; set; } = "http://127.0.0.1:8080/v1";
        public string model { get; set; } = "";
        public string apiKey { get; set; } = "local";
        public string wiki { get; set; } = "";
        public double everyMinutes { get; set; } = 5;
        public bool screenshots { get; set; } = true;
        public bool local { get; set; }
        public int parent { get; set; }
    }

    sealed class ActiveWindowInfo
    {
        public string app = "", title = "";
        public int left, top, right, bottom;
        public bool Same(ActiveWindowInfo other) => app == other.app && title == other.title;
    }

    sealed class Interval
    {
        public DateTime start, end;
        public string app, title;
    }

    public sealed class HookWhen
    {
        public List<string> appAny { get; set; } = new List<string>();
        public List<string> titleAny { get; set; } = new List<string>();
        public bool? audioPlaying { get; set; }
    }
    public sealed class HookThen
    {
        public List<string> muteSounds { get; set; } = new List<string>();
        public bool muteAdvice { get; set; }
        public bool hideEffects { get; set; }
    }
    public sealed class HookRule
    {
        public string id { get; set; } = Guid.NewGuid().ToString("N");
        public string text { get; set; } = "";
        public HookWhen when { get; set; } = new HookWhen();
        public HookThen then { get; set; } = new HookThen();
    }
    sealed class HookFile { public List<HookRule> rules { get; set; } = new List<HookRule>(); }
    sealed class AssistantReply
    {
        public string Text = "";
        public Dictionary<string, object> Settings, Style;
    }

    sealed class HookState
    {
        public readonly SortedSet<string> Sounds = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        public bool Advice, Effects;
        public string Signature => string.Join(",", Sounds) + "|" + Advice + "|" + Effects;
        public Dictionary<string, object> Message() => new Dictionary<string, object> {
            { "type", "hookState" }, { "muteSounds", Sounds.ToArray() }, { "muteAdvice", Advice }, { "hideEffects", Effects }
        };
    }

    static class Program
    {
        static readonly JavaScriptSerializer Json = new JavaScriptSerializer();

        static int Main(string[] args)
        {
            try { Console.OutputEncoding = Encoding.UTF8; } catch { }
            if (args.Length > 0 && args[0] == "--audio-test")
            {
                var aw = ActiveWindow.Read(); string target = args.Length > 1 ? args[1] : aw.app;
                Console.WriteLine(aw.app + "|" + aw.title + "|" + target + "|" + AudioActivity.IsProcessPlaying(target));
                if (args.Length > 2 && args[2] == "--dump") Console.WriteLine(AudioActivity.Dump());
                return 0;
            }
            string configPath = null; int parent = 0; bool once = false;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--config" && i + 1 < args.Length) configPath = args[++i];
                else if (args[i] == "--parent" && i + 1 < args.Length) int.TryParse(args[++i], out parent);
                else if (args[i] == "--once") once = true;
            }
            if (string.IsNullOrEmpty(configPath)) { Console.Error.WriteLine("--config is required"); return 2; }
            Config cfg = ReadConfig(configPath, new Config());
            if (cfg.parent <= 0) cfg.parent = parent;
            if (string.IsNullOrEmpty(cfg.wiki)) cfg.wiki = Path.Combine(Path.GetDirectoryName(configPath), "wiki");
            string assistantDir = Path.GetDirectoryName(cfg.wiki);
            string activityDir = Path.Combine(assistantDir, "activity");
            try { Directory.CreateDirectory(cfg.wiki); Directory.CreateDirectory(activityDir); } catch { }

            var commands = new ConcurrentQueue<Dictionary<string, object>>();
            var inputThread = new Thread(() => { try { string line; while ((line = Console.ReadLine()) != null) { try { var cmd = Json.Deserialize<Dictionary<string, object>>(line); if (cmd != null) commands.Enqueue(cmd); } catch { } } } catch { } }) { IsBackground = true };
            inputThread.Start();
            string rulesPath = Path.Combine(assistantDir, "rules.json");
            DateTime rulesStamp = DateTime.MinValue; var rules = new List<HookRule>(); string lastHookSig = null;
            var pending = new List<Interval>();
            var current = new ActiveWindowInfo();
            DateTime currentStart = DateTime.MinValue, lastPoll = DateTime.MinValue, nextAnalyze = DateTime.Now.AddMinutes(Math.Max(0.02, cfg.everyMinutes));
            DateTime started = DateTime.Now, lastConfigCheck = DateTime.MinValue;
            var loadGate = new LoadGate(); bool wasBlocked = false;

            while (true)
            {
                if (cfg.parent > 0)
                {
                    try { using (var p = Process.GetProcessById(cfg.parent)) { if (p.HasExited) return 0; } }
                    catch (ArgumentException) { return 0; }
                }
                DateTime now = DateTime.Now;
                if (!once && now - lastConfigCheck > TimeSpan.FromSeconds(3))
                {
                    lastConfigCheck = now;
                    Config next = ReadConfig(configPath, cfg);
                    if (next.parent > 0) cfg.parent = next.parent;
                    bool timerChanged = Math.Abs(next.everyMinutes - cfg.everyMinutes) > 0.001;
                    cfg = next; if (string.IsNullOrEmpty(cfg.wiki)) cfg.wiki = Path.Combine(assistantDir, "wiki");
                    if (timerChanged) nextAnalyze = now.AddMinutes(Math.Max(0.02, cfg.everyMinutes));
                }
                if (now - lastPoll > TimeSpan.FromSeconds(once ? 0.25 : 1))
                {
                    lastPoll = now;
                    var seen = ActiveWindow.Read();
                    if (!seen.Same(current))
                    {
                        if (currentStart != DateTime.MinValue && (!string.IsNullOrEmpty(current.app) || !string.IsNullOrEmpty(current.title)))
                        {
                            var iv = new Interval { start = currentStart, end = now, app = current.app, title = current.title };
                            pending.Add(iv); WriteActivity(activityDir, iv);
                        }
                        current = seen; currentStart = now;
                    }
                }
                loadGate.Update(cfg.local, now);
                if (loadGate.IsBlocked != wasBlocked)
                {
                    wasBlocked = loadGate.IsBlocked;
                    Log(assistantDir, wasBlocked
                        ? "LLM requests paused: CPU " + loadGate.LastCpu.GetValueOrDefault().ToString("0") + "%, GPU " + (loadGate.LastGpu.HasValue ? loadGate.LastGpu.Value.ToString("0") + "%" : "n/a")
                        : "LLM requests resumed after a quiet minute");
                }
                var heldAsks = new List<Dictionary<string, object>>(); bool handledAsk = false;
                Dictionary<string, object> command;
                while (commands.TryDequeue(out command))
                {
                    bool needsLlm = command.ContainsKey("type") && (command["type"] as string) == "ask";
                    if (needsLlm && (!loadGate.AllowsRequest || handledAsk)) heldAsks.Add(command);
                    else { HandleCommand(cfg, command, activityDir, assistantDir); if (needsLlm) handledAsk = true; }
                }
                foreach (var ask in heldAsks) commands.Enqueue(ask);
                DateTime stamp = File.Exists(rulesPath) ? File.GetLastWriteTimeUtc(rulesPath) : DateTime.MinValue;
                if (stamp != rulesStamp) { rulesStamp = stamp; rules = LoadRules(rulesPath); }
                if (!once)
                {
                    bool audioPlaying = rules.Count > 0 && AudioActivity.IsProcessPlaying(current.app);
                    var hook = EvaluateRules(rules, current, audioPlaying);
                    string sig = hook.Signature;
                    if (sig != lastHookSig) { lastHookSig = sig; Console.WriteLine(Json.Serialize(hook.Message())); Console.Out.Flush(); }
                }
                bool ready = once ? (now - started > TimeSpan.FromSeconds(2)) : (now >= nextAnalyze);
                if (ready && !loadGate.AllowsRequest) { nextAnalyze = now.AddSeconds(5); ready = false; }
                if (ready)
                {
                    if (currentStart != DateTime.MinValue && (!string.IsNullOrEmpty(current.app) || !string.IsNullOrEmpty(current.title)))
                    {
                        var iv = new Interval { start = currentStart, end = now, app = current.app, title = current.title };
                        pending.Add(iv); WriteActivity(activityDir, iv);
                    }
                    currentStart = now;
                    if (pending.Count > 0 || once)
                    {
                        bool ok = Analyze(cfg, pending, assistantDir, once);
                        if (ok) { pending.Clear(); nextAnalyze = now.AddMinutes(Math.Max(0.02, cfg.everyMinutes)); if (once) return 0; }
                        else if (once) return 1;
                        else nextAnalyze = now.AddSeconds(30);
                    }
                    else nextAnalyze = now.AddMinutes(Math.Max(0.02, cfg.everyMinutes));
                }
                Thread.Sleep(once ? 300 : 500);
            }
        }

        static List<HookRule> LoadRules(string path)
        {
            try { if (File.Exists(path)) { var f = Json.Deserialize<HookFile>(File.ReadAllText(path, Encoding.UTF8)); if (f != null && f.rules != null) return f.rules; } }
            catch { }
            return new List<HookRule>();
        }

        static bool ContainsAny(string value, List<string> needles)
        {
            if (needles == null || needles.Count == 0) return true;
            if (string.IsNullOrEmpty(value)) return false;
            foreach (string n in needles) if (!string.IsNullOrEmpty(n) && value.IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        static HookState EvaluateRules(List<HookRule> rules, ActiveWindowInfo window, bool audioPlaying)
        {
            var state = new HookState();
            foreach (var r in rules)
            {
                if (r == null || r.when == null || r.then == null) continue;
                bool hasCondition = (r.when.appAny != null && r.when.appAny.Count > 0) || (r.when.titleAny != null && r.when.titleAny.Count > 0) || r.when.audioPlaying.HasValue;
                if (!hasCondition) continue;
                if (!ContainsAny(window.app, r.when.appAny) || !ContainsAny(window.title, r.when.titleAny)) continue;
                if (r.when.audioPlaying.HasValue && r.when.audioPlaying.Value != audioPlaying) continue;
                if (r.then.muteSounds != null) foreach (string s in r.then.muteSounds) if (!string.IsNullOrWhiteSpace(s)) state.Sounds.Add(s.Trim());
                if (r.then.muteAdvice) state.Advice = true;
                if (r.then.hideEffects) state.Effects = true;
            }
            return state;
        }

        static Config ReadConfig(string path, Config fallback)
        {
            try
            {
                if (!File.Exists(path)) return fallback;
                var c = Json.Deserialize<Config>(File.ReadAllText(path, Encoding.UTF8));
                return c ?? fallback;
            }
            catch { return fallback; }
        }

        static void WriteActivity(string dir, Interval iv)
        {
            try
            {
                var rec = new Dictionary<string, object> { { "start", iv.start.ToString("s") }, { "end", iv.end.ToString("s") }, { "app", iv.app }, { "title", iv.title } };
                File.AppendAllText(Path.Combine(dir, iv.start.ToString("yyyy-MM-dd") + ".jsonl"), Json.Serialize(rec) + "\n", Encoding.UTF8);
            }
            catch { }
        }

        static string ReadMemory(string wikiDir)
        {
            try
            {
                if (!Directory.Exists(wikiDir)) return "";
                var parts = new List<string>();
                foreach (string file in Directory.GetFiles(wikiDir, "*.md").OrderByDescending(x => x).Take(4))
                {
                    string text = string.Join("\n", File.ReadAllLines(file, Encoding.UTF8).Where(l => !l.TrimStart().StartsWith("**Совет:**")));
                    if (text.Length > 2000) text = text.Substring(text.Length - 2000);
                    parts.Add("## " + Path.GetFileName(file) + "\n" + text);
                }
                return string.Join("\n\n", parts);
            }
            catch { return ""; }
        }

        static void HandleCommand(Config cfg, Dictionary<string, object> cmd, string activityDir, string assistantDir)
        {
            string type = cmd.ContainsKey("type") ? cmd["type"] as string : null;
            if (type == "history")
            {
                string hist = ReadRecentAdvice(assistantDir);
                Console.WriteLine(Json.Serialize(new Dictionary<string, object> { { "type", "answer" }, { "text", "Советы питомца за сегодня:\n\n" + hist } }));
                Console.Out.Flush(); return;
            }
            if (type == "chatReset") { ResetChat(assistantDir); return; }
            if (type != "ask") return;
            string mode = cmd.ContainsKey("mode") ? cmd["mode"] as string : null;
            string text = "";
            if (cmd.ContainsKey("textB64") && cmd["textB64"] is string b64) { try { text = Encoding.UTF8.GetString(Convert.FromBase64String(b64)); } catch { } }
            bool summary = mode == "summary";
            if (!summary && string.IsNullOrWhiteSpace(text)) return;
            object state = cmd.ContainsKey("state") ? cmd["state"] : null;
            var reply = AskLlm(cfg, text.Trim(), summary, activityDir, assistantDir, state);
            if (reply == null || string.IsNullOrEmpty(reply.Text)) reply = new AssistantReply { Text = "Не удалось получить ответ от локальной LLM." };
            var outMsg = new Dictionary<string, object> { { "type", "answer" }, { "text", reply.Text } };
            if (reply.Settings != null && reply.Settings.Count > 0) outMsg["settings"] = reply.Settings;
            if (reply.Style != null && reply.Style.Count > 0) outMsg["style"] = reply.Style;
            Console.WriteLine(Json.Serialize(outMsg));
            Console.Out.Flush();
        }

        static string ReadTodayActivity(string dir, DateTime now)
        {
            string file = Path.Combine(dir, now.ToString("yyyy-MM-dd") + ".jsonl");
            if (!File.Exists(file)) return "(журнал пуст)";
            var totals = new Dictionary<string, double>(); DateTime first = DateTime.MaxValue, last = DateTime.MinValue;
            try
            {
                foreach (string raw in File.ReadAllLines(file, Encoding.UTF8))
                {
                    string line = raw.TrimStart('\uFEFF'); if (string.IsNullOrWhiteSpace(line)) continue;
                    var r = Json.Deserialize<Dictionary<string, object>>(line); if (r == null) continue;
                    DateTime a = DateTime.Parse(Convert.ToString(r["start"])); DateTime b = DateTime.Parse(Convert.ToString(r["end"]));
                    string app = Convert.ToString(r.ContainsKey("app") ? r["app"] : "неизвестно");
                    if (b <= a) continue; double mins = (b - a).TotalMinutes;
                    if (!totals.ContainsKey(app)) totals[app] = 0; totals[app] += mins;
                    if (a < first) first = a; if (b > last) last = b;
                }
            }
            catch { }
            if (totals.Count == 0) return "(журнал пуст)";
            string apps = string.Join(", ", totals.OrderByDescending(x => x.Value).Select(x => x.Key + " — " + x.Value.ToString("0.#") + " мин"));
            double total = totals.Values.Sum();
            return "Наблюдение " + first.ToString("HH:mm") + "–" + last.ToString("HH:mm") + ", суммарно " + total.ToString("0.#") + " мин. " + apps + ".";
        }

        static string PostChat(Config cfg, string system, string user, int maxTokens, double temperature, string assistantDir, string label)
        {
            var messages = new List<object> {
                new Dictionary<string, object> { { "role", "system" }, { "content", system } },
                new Dictionary<string, object> { { "role", "user" }, { "content", user } }
            };
            var payload = new Dictionary<string, object> { { "model", cfg.model }, { "messages", messages }, { "max_tokens", maxTokens }, { "temperature", temperature } };
            try
            {
                using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(180) })
                {
                    if (!string.IsNullOrEmpty(cfg.apiKey)) http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", cfg.apiKey);
                    var response = http.PostAsync((cfg.url ?? "").TrimEnd('/') + "/chat/completions", new StringContent(Json.Serialize(payload), Encoding.UTF8, "application/json")).Result;
                    string text = response.Content.ReadAsStringAsync().Result;
                    if (!response.IsSuccessStatusCode) { Log(assistantDir, label + " failed HTTP " + (int)response.StatusCode + ": " + Truncate(text, 200)); return ""; }
                    var message = Json.Deserialize<Dictionary<string, object>>(text);
                    var choices = message.ContainsKey("choices") ? message["choices"] as System.Collections.IList : null;
                    var choice = choices != null && choices.Count > 0 ? choices[0] as Dictionary<string, object> : null;
                    var dm = choice != null && choice.ContainsKey("message") ? choice["message"] as Dictionary<string, object> : null;
                    return dm != null && dm.ContainsKey("content") ? dm["content"] as string : null;
                }
            }
            catch (Exception e) { Log(assistantDir, label + " failed: " + e.GetType().Name + ": " + e.Message); return ""; }
        }

        static string ReadRecentAdvice(string assistantDir)
        {
            try
            {
                string dir = Path.Combine(assistantDir, "advice"), date = DateTime.Now.ToString("yyyy-MM-dd");
                if (!Directory.Exists(dir)) return "(советов сегодня не было)";
                var entries = new List<string>();
                string oldFile = Path.Combine(dir, date + ".log");
                if (File.Exists(oldFile)) foreach (string l in File.ReadAllLines(oldFile, Encoding.UTF8)) if (!string.IsNullOrWhiteSpace(l)) entries.Add("- " + l.Trim() + " [контекст не сохранён]");
                string file = Path.Combine(dir, date + ".jsonl");
                if (File.Exists(file)) foreach (string raw in File.ReadAllLines(file, Encoding.UTF8))
                {
                    string l = raw.TrimStart('\uFEFF'); if (string.IsNullOrWhiteSpace(l)) continue;
                    try
                    {
                        var d = Json.Deserialize<Dictionary<string, object>>(l); if (d == null) continue;
                        string t = Convert.ToString(d.ContainsKey("time") ? d["time"] : "");
                        string a = Convert.ToString(d.ContainsKey("advice") ? d["advice"] : "");
                        string app = Convert.ToString(d.ContainsKey("app") ? d["app"] : "");
                        string title = Convert.ToString(d.ContainsKey("title") ? d["title"] : "");
                        string evidence = Convert.ToString(d.ContainsKey("evidence") ? d["evidence"] : "");
                        entries.Add("- " + t + " " + a + " (окно: " + app + " — " + title + (string.IsNullOrWhiteSpace(evidence) ? "" : "; основание: " + evidence) + ")");
                    }
                    catch { entries.Add("- " + l); }
                }
                if (entries.Count == 0) return "(советов сегодня не было)";
                return string.Join("\n", entries.Skip(Math.Max(0, entries.Count - 15)));
            }
            catch { return "(история советов недоступна)"; }
        }

        static void ResetChat(string assistantDir)
        {
            try
            {
                string dir = Path.Combine(assistantDir, "chat"), file = Path.Combine(dir, DateTime.Now.ToString("yyyy-MM-dd") + ".log");
                if (!File.Exists(file)) return;
                string archive = Path.Combine(dir, "archive"); Directory.CreateDirectory(archive);
                string dest = Path.Combine(archive, DateTime.Now.ToString("yyyy-MM-dd-HHmmss") + ".log");
                if (File.Exists(dest)) dest = Path.Combine(archive, DateTime.Now.ToString("yyyy-MM-dd-HHmmss") + "-" + Environment.TickCount + ".log");
                File.Move(file, dest);
            }
            catch { }
        }

        static string ReadChatHistory(string assistantDir)
        {
            try
            {
                string file = Path.Combine(assistantDir, "chat", DateTime.Now.ToString("yyyy-MM-dd") + ".log");
                if (!File.Exists(file)) return "(пусто)";
                string text = string.Join("\n", File.ReadAllLines(file, Encoding.UTF8).Where(l => !string.IsNullOrWhiteSpace(l)).Reverse().Take(12).Reverse());
                if (text.Length > 3000) text = text.Substring(text.Length - 3000);
                return string.IsNullOrEmpty(text) ? "(пусто)" : text;
            }
            catch { return "(пусто)"; }
        }

        static void AppendChat(string assistantDir, string who, string text)
        {
            try
            {
                string dir = Path.Combine(assistantDir, "chat"); Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, DateTime.Now.ToString("yyyy-MM-dd") + ".log"), "[" + DateTime.Now.ToString("HH:mm") + "] " + who + ": " + text.Replace("\r", "").Replace("\n", " ") + "\n", Encoding.UTF8);
            }
            catch { }
        }

        static bool TrySaveRule(object raw, string feedback, string assistantDir, out string explanation)
        {
            explanation = "";
            var d = raw as Dictionary<string, object>; if (d == null) return false;
            var when = d.ContainsKey("when") ? d["when"] as Dictionary<string, object> : null;
            var then = d.ContainsKey("then") ? d["then"] as Dictionary<string, object> : null;
            if (when == null || then == null) return false;
            explanation = d.ContainsKey("explanation") ? Convert.ToString(d["explanation"]) : "";
            var rule = new HookRule { text = feedback };
            if (when.ContainsKey("appAny") && when["appAny"] is System.Collections.IEnumerable apps) foreach (var x in apps) if (Convert.ToString(x).Trim().Length > 0) rule.when.appAny.Add(Convert.ToString(x).Trim());
            if (when.ContainsKey("titleAny") && when["titleAny"] is System.Collections.IEnumerable titles) foreach (var x in titles) if (Convert.ToString(x).Trim().Length > 0) rule.when.titleAny.Add(Convert.ToString(x).Trim());
            if (when.ContainsKey("audioPlaying") && when["audioPlaying"] != null) { try { rule.when.audioPlaying = Convert.ToBoolean(when["audioPlaying"]); } catch { } }
            if (rule.when.appAny.Count == 0 && rule.when.titleAny.Count == 0 && !rule.when.audioPlaying.HasValue) return false;
            var allowed = new HashSet<string>(new[] { "all", "tap", "tap2", "roll", "purr", "fall", "voice-cat", "voice-fox", "voice-bunny", "voice-bear", "voice-dog", "voice-picture" }, StringComparer.OrdinalIgnoreCase);
            if (then.ContainsKey("muteSounds") && then["muteSounds"] is System.Collections.IEnumerable sounds) foreach (var x in sounds) { string s = Convert.ToString(x).Trim().ToLowerInvariant(); if (allowed.Contains(s) && !rule.then.muteSounds.Contains(s)) rule.then.muteSounds.Add(s); }
            if (then.ContainsKey("muteAdvice") && then["muteAdvice"] != null) { try { rule.then.muteAdvice = Convert.ToBoolean(then["muteAdvice"]); } catch { } }
            if (then.ContainsKey("hideEffects") && then["hideEffects"] != null) { try { rule.then.hideEffects = Convert.ToBoolean(then["hideEffects"]); } catch { } }
            if (rule.then.muteSounds.Count == 0 && !rule.then.muteAdvice && !rule.then.hideEffects) return false;
            if (Suspect(rule.text) || Suspect(explanation)) return false;
            try
            {
                string path = Path.Combine(assistantDir, "rules.json"); var file = new HookFile();
                if (File.Exists(path)) { try { var loaded = Json.Deserialize<HookFile>(File.ReadAllText(path, Encoding.UTF8)); if (loaded != null) file = loaded; } catch { } }
                if (file.rules == null) file.rules = new List<HookRule>();
                file.rules.RemoveAll(r => string.Equals(r.text, feedback, StringComparison.OrdinalIgnoreCase));
                file.rules.Add(rule);
                File.WriteAllText(path, Json.Serialize(file), new UTF8Encoding(false));
                return true;
            }
            catch { return false; }
        }

        static AssistantReply AskLlm(Config cfg, string question, bool summary, string activityDir, string assistantDir, object state)
        {
            DateTime now = DateTime.Now;
            var aw = ActiveWindow.Read(); bool audio = AudioActivity.IsProcessPlaying(aw.app);
            string facts = "Проверенные факты с часов компьютера:\nСейчас " + now.ToString("yyyy-MM-dd HH:mm") + ", " + Weekday(now) + ".\nТекущее окно: app=\"" + aw.app + "\", title=\"" + aw.title + "\", audioPlaying=" + audio.ToString().ToLowerInvariant() + ".\n";
            string memory = ReadMemory(cfg.wiki);
            string recentAdvice = ReadRecentAdvice(assistantDir);
            string chat = ReadChatHistory(assistantDir);
            string activity = ReadTodayActivity(activityDir, now);
            string stateText = state == null ? "(нет данных)" : Json.Serialize(state);
            string context = facts + "\nТекущее состояние приложения (JSON):\n" + stateText
                + "\n\nНедавние советы питомца (то, что он показывал в облачке):\n" + recentAdvice
                + "\n\nИстория диалога с помощником:\n" + chat
                + "\n\nПроверенная wiki:\n" + (string.IsNullOrEmpty(memory) ? "(пусто)" : memory)
                + "\n\nЖурнал активности за сегодня:\n" + activity;
            string sys, user;
            if (summary)
            {
                sys = "Ты — локальный помощник в курсоре-котике. Отвечай кратко по-русски, только по фактам из wiki, журнала активности и контекста. Не выдумывай праздники, время суток, длительность работы, события и оценки. Если пользователь просит объяснить предыдущий совет — опирайся на блок «Недавние советы питомца» и историю диалога; не говори, что истории нет, если она есть в контексте. Если в сохранённом основании нет полного пути или детали — прямо скажи, что в контексте этого нет, и не угадывай.";
                user = context + "\n\nЗапрос: подведи краткий итог сегодняшней работы (3–5 коротких пунктов) только по данным выше.";
            }
            else
            {
                sys = "Ты — локальный помощник в курсоре-котике. Отвечай кратко по-русски, только по фактам из контекста и сообщения пользователя. Не выдумывай праздники, время суток, длительность работы, события и оценки. Если пользователь спрашивает о предыдущем совете или сообщении питомца — используй «Недавние советы питомца» и «Историю диалога»; не говори, что истории нет, если она есть в контексте. Если в сохранённом основании нет полного пути или детали — прямо скажи, что в контексте этого нет, и не угадывай.\nЕсли пользователь выражает пожелание к поведению питомца (например, «не мяукай, когда играет YouTube», «не показывай советы, когда я в игре»), автоматически создай одно правило-хук в поле rule. Не пиши код.\nТы также можешь менять настройки Cat Cursor и внешность питомца через поля settings и style; возвращай только изменяемые поля, не трогай остальные.\nsettings: size (36..150), opacity (0.3..1), messageSize (0.75..2.5), soundVolume (0.05..1), sounds (bool), toy (none/yarn/mouse/feather/fish/any), quietFullscreen/quietSystem/pauseBattery/pauseIdle/breakReminder/naps/hideTyping (bool), pauseAfter (1..60), breakAfter (5..180), breakReset (1..10).\nstyle: accessory (none/collar/bow/santa), accessoryColor/fur/fur2/eye/pupil/outline/inner/accent (hex RRGGBB), word (до 10 символов), pattern (solid/tabby/tuxedo/patches/points/spots), pupilSize (0.3..0.95), eyeSize (0.6..1.4), outlineWidth (0..2), chub (0.8..1.35), head (0.8..1.25), ears (0.5..1.5), tail (0.4..1.3), fluff (0.8..3).\nЕсли просят поменять шапку с красной на зелёную — верни style: {\"accessory\":\"santa\",\"accessoryColor\":\"00A651\"}.\nОтветь ТОЛЬКО JSON без markdown: {\"answer\":\"...\",\"rule\":null | {\"when\":{\"appAny\":[\"...\"],\"titleAny\":[\"...\"],\"audioPlaying\":true},\"then\":{\"muteSounds\":[\"voice-cat\"],\"muteAdvice\":false,\"hideEffects\":false},\"explanation\":\"...\"},\"settings\":null | {...},\"style\":null | {...}}\nВ when все указанные условия должны совпадать; appAny — подстроки имени процесса, titleAny — подстроки заголовка без учёта регистра, audioPlaying — true только если звук приложения реально играет; нужно хотя бы одно условие. В then разрешены только muteSounds (all, tap, tap2, roll, purr, fall, voice-cat, voice-fox, voice-bunny, voice-bear, voice-dog, voice-picture), muteAdvice (boolean), hideEffects (boolean); нужно хотя бы одно действие. Если пользователь просто задаёт вопрос, просит объяснить или изменить настройки/внешность — rule должен быть null. Если вопрос не про настройки и не про внешность — settings и style должны быть null.";
                user = context + "\n\nСообщение пользователя:\n" + question;
            }
            string raw = PostChat(cfg, sys, user, 700, 0.1, assistantDir, summary ? "summary" : "ask");
            if (string.IsNullOrEmpty(raw)) return null;
            string answer = raw.Trim(), ruleNote = "";
            Dictionary<string, object> settingsPatch = null, stylePatch = null;
            if (!summary)
            {
                try
                {
                    int a = raw.IndexOf('{'), b = raw.LastIndexOf('}');
                    if (a >= 0 && b > a)
                    {
                        var d = Json.Deserialize<Dictionary<string, object>>(raw.Substring(a, b - a + 1));
                        if (d != null && d.ContainsKey("answer") && d["answer"] is string ans)
                        {
                            answer = ans.Trim();
                            if (d.ContainsKey("rule") && d["rule"] != null)
                            {
                                if (TrySaveRule(d["rule"], question, assistantDir, out string explanation)) ruleNote = "\n\nПравило сохранено" + (string.IsNullOrWhiteSpace(explanation) ? "." : ": " + explanation);
                                else Log(assistantDir, "rule rejected: " + Truncate(Json.Serialize(d["rule"]), 200));
                            }
                            if (d.ContainsKey("settings") && d["settings"] is Dictionary<string, object> sp && sp.Count > 0) settingsPatch = sp;
                            if (d.ContainsKey("style") && d["style"] is Dictionary<string, object> st && st.Count > 0) stylePatch = st;
                        }
                    }
                }
                catch { }
            }
            if (string.IsNullOrWhiteSpace(answer)) return null;
            if (summary && Suspect(answer)) { Log(assistantDir, "rejected suspect summary: " + Truncate(answer, 200)); return null; }
            if (answer.Length > 2400) answer = answer.Substring(0, 2400);
            AppendChat(assistantDir, "Пользователь", summary ? "Подведи итог дня" : question);
            AppendChat(assistantDir, "Помощник", answer);
            return new AssistantReply { Text = summary ? answer : answer + ruleNote, Settings = settingsPatch, Style = stylePatch };
        }

        static string ReadActivities(List<Interval> list)
        {
            var sb = new StringBuilder();
            foreach (var iv in list.Skip(Math.Max(0, list.Count - 120)))
            {
                double mins = Math.Max(0.1, (iv.end - iv.start).TotalMinutes);
                sb.AppendLine($"{iv.start:HH:mm}–{iv.end:HH:mm} ({mins:0.#} мин): {iv.app} — {iv.title}");
            }
            return sb.ToString();
        }

        static string CaptureScreen()
        {
            try
            {
                var bounds = Screen.PrimaryScreen.Bounds;
                if (bounds.Width <= 0 || bounds.Height <= 0) return null;
                using (var full = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format24bppRgb))
                {
                    using (var g = Graphics.FromImage(full)) g.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bounds.Size, CopyPixelOperation.SourceCopy);
                    Bitmap send = full;
                    try
                    {
                        if (full.Width > 1280)
                        {
                            int h = Math.Max(1, full.Height * 1280 / full.Width);
                            send = new Bitmap(full, new Size(1280, h));
                        }
                        using (var ms = new MemoryStream())
                        {
                            ImageCodecInfo codec = ImageCodecInfo.GetImageEncoders().FirstOrDefault(x => x.MimeType == "image/jpeg");
                            EncoderParameters ep = new EncoderParameters(1); ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 70L);
                            send.Save(ms, codec, ep);
                            return Convert.ToBase64String(ms.ToArray());
                        }
                    }
                    finally { if (send != full) send.Dispose(); }
                }
            }
            catch { return null; }
        }

        static bool Analyze(Config cfg, List<Interval> activity, string assistantDir, bool verbose)
        {
            string activityText = ReadActivities(activity);
            string memory = ReadMemory(cfg.wiki);
            DateTime now = DateTime.Now;
            DateTime first = activity.Count > 0 ? activity[0].start : now;
            double observedMinutes = activity.Sum(iv => Math.Max(0.1, (iv.end - iv.start).TotalMinutes));
            string shot = cfg.screenshots ? CaptureScreen() : null;
            var currentWindow = ActiveWindow.Read();
            string url = (cfg.url ?? "").TrimEnd('/') + "/chat/completions";
            string lastError = "";
            using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(180) })
            {
                if (!string.IsNullOrEmpty(cfg.apiKey)) http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", cfg.apiKey);
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    bool useImage = attempt == 0 && !string.IsNullOrEmpty(shot);
                    try
                    {
                        string body = Json.Serialize(BuildPayload(cfg, activityText, memory, useImage ? shot : null, now, first, observedMinutes));
                        var response = http.PostAsync(url, new StringContent(body, Encoding.UTF8, "application/json")).Result;
                        string text = response.Content.ReadAsStringAsync().Result;
                        if (!response.IsSuccessStatusCode) { lastError = "HTTP " + (int)response.StatusCode + ": " + Truncate(text, 300); continue; }
                        var message = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(text);
                        var choices = message.ContainsKey("choices") ? message["choices"] as System.Collections.IList : null;
                        if (choices == null || choices.Count == 0) { lastError = "no choices: " + Truncate(text, 240); continue; }
                        var choice = choices[0] as Dictionary<string, object>;
                        var dm = choice != null && choice.ContainsKey("message") ? choice["message"] as Dictionary<string, object> : null;
                        string content = dm != null && dm.ContainsKey("content") ? dm["content"] as string : null;
                        if (string.IsNullOrEmpty(content)) { lastError = "empty answer: " + Truncate(text, 240); continue; }
                        if (!ParseAndStore(cfg, content, assistantDir, verbose, currentWindow)) { lastError = "rejected suspect answer"; continue; }
                        return true;
                    }
                    catch (Exception e) { lastError = e.GetType().Name + ": " + e.Message; }
                }
            }
            Log(assistantDir, "analyze failed: " + lastError);
            return false;
        }

        static string Weekday(DateTime d)
        {
            switch (d.DayOfWeek)
            {
                case DayOfWeek.Monday: return "понедельник";
                case DayOfWeek.Tuesday: return "вторник";
                case DayOfWeek.Wednesday: return "среда";
                case DayOfWeek.Thursday: return "четверг";
                case DayOfWeek.Friday: return "пятница";
                case DayOfWeek.Saturday: return "суббота";
                default: return "воскресенье";
            }
        }

        static Dictionary<string, object> BuildPayload(Config cfg, string activity, string memory, string screenshotBase64, DateTime now, DateTime first, double observedMinutes)
        {
            string system = "Ты — тихий локальный помощник, который живёт в курсоре-котике на компьютере пользователя. Ты ведёшь фактическую wiki о его работе и изредка даёшь один короткий нейтральный совет.\nПравила:\n- Опирайся только на журнал активности, блок проверенных фактов и время с часов компьютера.\n- Не выдумывай события, праздники, время суток, длительность работы и причины. Если чего-то нет в данных — не упоминай это.\n- Не называй дату праздником или кануном Нового года, не пиши про полночь, куранты, шампанское, если этого прямо нет в данных.\n- Не оценивай продуктивность, настроение и самочувствие пользователя.\n- Не повторяй прошлые советы.\n- Не советуй коммитить, править или открывать конкретный файл, если в данных нет его полного пути: если видно только имя файла, не давай такой совет.\n- Лучше пустой advice, чем догадка или общий совет.\n- В wiki — только факты: какие приложения, окна и занятия были в журнале, 1–2 предложения на русском.\n- В advice — одно короткое предложение на русском (до 140 символов) или пустая строка.\n- В evidence — какие именно факты из журнала, окна или wiki подтверждают совет; пустая строка, если advice пуст.\nОтветь ТОЛЬКО JSON без пояснений и markdown: {\"wiki\":\"...\",\"advice\":\"...\",\"evidence\":\"...\"}";
            string facts = "Проверенные факты с часов компьютера:\nСейчас " + now.ToString("yyyy-MM-dd HH:mm") + ", " + Weekday(now) + ".\nНаблюдение за активностью идёт с " + first.ToString("HH:mm") + " до " + now.ToString("HH:mm") + "; в журнале суммарно " + observedMinutes.ToString("0.#") + " мин активности. Это НЕ длительность всего дня.\n";
            string userText = facts + "\nАктивность с прошлого анализа:\n" + activity + "\n\nПроверенная wiki (только факты):\n" + (string.IsNullOrEmpty(memory) ? "(пусто)" : memory);
            object userContent;
            if (string.IsNullOrEmpty(screenshotBase64)) userContent = userText;
            else userContent = new object[] {
                new Dictionary<string, object> { { "type", "text" }, { "text", userText } },
                new Dictionary<string, object> { { "type", "image_url" }, { "image_url", new Dictionary<string, object> { { "url", "data:image/jpeg;base64," + screenshotBase64 } } } }
            };
            var messages = new List<object> {
                new Dictionary<string, object> { { "role", "system" }, { "content", system } },
                new Dictionary<string, object> { { "role", "user" }, { "content", userContent } }
            };
            return new Dictionary<string, object> {
                { "model", cfg.model }, { "messages", messages }, { "max_tokens", 400 }, { "temperature", 0.1 }
            };
        }

        static bool Suspect(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            string l = s.ToLowerInvariant();
            return new[] { "полноч", "курант", "шампан", "новогод", "новый год", "канун", "праздник", "часов подряд", "девять часов", "9 часов", "23:0", "00:0" }.Any(l.Contains);
        }

        static bool ParseAndStore(Config cfg, string content, string assistantDir, bool verbose, ActiveWindowInfo window)
        {
            string wiki = content.Trim(), advice = "", evidence = "";
            try
            {
                int a = content.IndexOf('{'), b = content.LastIndexOf('}');
                if (a >= 0 && b > a)
                {
                    var d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(content.Substring(a, b - a + 1));
                    if (d.TryGetValue("wiki", out var w) && w is string) wiki = ((string)w).Trim();
                    if (d.TryGetValue("advice", out var ad) && ad is string) advice = ((string)ad).Trim();
                    if (d.TryGetValue("evidence", out var ev) && ev is string) evidence = ((string)ev).Trim();
                }
            }
            catch { }
            if (wiki.Length > 700) wiki = wiki.Substring(0, 700);
            if (advice.Length > 140) advice = advice.Substring(0, 140);
            if (evidence.Length > 400) evidence = evidence.Substring(0, 400);
            if (Suspect(wiki) || Suspect(advice)) { Log(assistantDir, "rejected suspect answer: " + Truncate(wiki + " / " + advice, 300)); return false; }
            if (wiki.Length == 0) return false;
            try
            {
                Directory.CreateDirectory(cfg.wiki);
                string file = Path.Combine(cfg.wiki, DateTime.Now.ToString("yyyy-MM-dd") + ".md");
                if (!File.Exists(file)) File.WriteAllText(file, "# Дневник помощника — " + DateTime.Now.ToString("yyyy-MM-dd") + "\n\n", Encoding.UTF8);
                File.AppendAllText(file, "## " + DateTime.Now.ToString("HH:mm") + "\n" + wiki + "\n\n", Encoding.UTF8);
                if (!string.IsNullOrEmpty(advice))
                {
                    string adir = Path.Combine(assistantDir, "advice"); Directory.CreateDirectory(adir);
                    var rec = new Dictionary<string, object> { { "time", DateTime.Now.ToString("HH:mm") }, { "advice", advice }, { "evidence", evidence }, { "app", window.app }, { "title", window.title }, { "wiki", wiki } };
                    File.AppendAllText(Path.Combine(adir, DateTime.Now.ToString("yyyy-MM-dd") + ".jsonl"), Json.Serialize(rec) + "\n", new UTF8Encoding(false));
                }
            }
            catch { }
            if (verbose) Console.Error.WriteLine("wiki: " + wiki + (string.IsNullOrEmpty(advice) ? "" : "\nadvice: " + advice + (string.IsNullOrEmpty(evidence) ? "" : "\nevidence: " + evidence)));
            if (!string.IsNullOrEmpty(advice))
            {
                var msg = new Dictionary<string, object> { { "type", "say" }, { "text", advice }, { "seconds", 10 } };
                if (window != null && window.right > window.left && window.bottom > window.top) msg["target"] = new[] { window.left, window.top, window.right, window.bottom };
                Console.WriteLine(Json.Serialize(msg));
                Console.Out.Flush();
            }
            return true;
        }

        static string Truncate(string s, int n) => string.IsNullOrEmpty(s) ? "" : (s.Length <= n ? s : s.Substring(0, n));
        static void Log(string dir, string message)
        {
            try { File.AppendAllText(Path.Combine(dir, "assistant.log"), DateTime.Now.ToString("s") + " " + message + "\n", Encoding.UTF8); } catch { }
        }
    }

    static class ActiveWindow
    {
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextLength(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [StructLayout(LayoutKind.Sequential)] struct RECT { public int left, top, right, bottom; }
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);

        public static ActiveWindowInfo Read()
        {
            var info = new ActiveWindowInfo();
            try
            {
                IntPtr h = GetForegroundWindow();
                if (h == IntPtr.Zero) return info;
                if (GetWindowRect(h, out RECT rect)) { info.left = rect.left; info.top = rect.top; info.right = rect.right; info.bottom = rect.bottom; }
                int len = GetWindowTextLength(h);
                var sb = new StringBuilder(Math.Max(1, len + 1));
                GetWindowText(h, sb, sb.Capacity);
                info.title = sb.ToString();
                GetWindowThreadProcessId(h, out uint pid);
                if (pid != 0) { using (var p = Process.GetProcessById((int)pid)) info.app = p.ProcessName; }
            }
            catch { }
            return info;
        }
    }
}
