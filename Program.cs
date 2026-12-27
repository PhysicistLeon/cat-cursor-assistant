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
        public int parent { get; set; }
    }

    sealed class ActiveWindowInfo
    {
        public string app = "", title = "";
        public bool Same(ActiveWindowInfo other) => app == other.app && title == other.title;
    }

    sealed class Interval
    {
        public DateTime start, end;
        public string app, title;
    }

    static class Program
    {
        static readonly JavaScriptSerializer Json = new JavaScriptSerializer();

        static int Main(string[] args)
        {
            try { Console.OutputEncoding = Encoding.UTF8; } catch { }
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
            var pending = new List<Interval>();
            var current = new ActiveWindowInfo();
            DateTime currentStart = DateTime.MinValue, lastPoll = DateTime.MinValue, nextAnalyze = DateTime.Now.AddMinutes(Math.Max(0.02, cfg.everyMinutes));
            DateTime started = DateTime.Now, lastConfigCheck = DateTime.MinValue;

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
                if (now - lastPoll > TimeSpan.FromSeconds(once ? 0.25 : 10))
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
                Dictionary<string, object> command;
                while (commands.TryDequeue(out command)) HandleCommand(cfg, command, activityDir, assistantDir);
                bool ready = once ? (now - started > TimeSpan.FromSeconds(2)) : (now >= nextAnalyze);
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
            if (!(cmd.ContainsKey("type") && (cmd["type"] as string) == "ask")) return;
            string mode = cmd.ContainsKey("mode") ? cmd["mode"] as string : null;
            string text = "";
            if (cmd.ContainsKey("textB64") && cmd["textB64"] is string b64) { try { text = Encoding.UTF8.GetString(Convert.FromBase64String(b64)); } catch { } }
            bool summary = mode == "summary";
            if (!summary && string.IsNullOrWhiteSpace(text)) return;
            string answer = AskLlm(cfg, text.Trim(), summary, activityDir, assistantDir);
            if (string.IsNullOrEmpty(answer)) return;
            Console.WriteLine(Json.Serialize(new Dictionary<string, object> { { "type", "answer" }, { "text", answer } }));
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

        static string AskLlm(Config cfg, string question, bool summary, string activityDir, string assistantDir)
        {
            DateTime now = DateTime.Now;
            string facts = "Время компьютера: " + now.ToString("yyyy-MM-dd HH:mm") + ", " + Weekday(now) + ".\n";
            string sys = "Ты — локальный помощник в курсоре-котике. Отвечай кратко по-русски, только по фактам из wiki, журнала активности и сообщения пользователя. Не выдумывай праздники, время суток, длительность работы, события и оценки; если данных нет — прямо скажи об этом.";
            string body = facts + (summary ? "Составь краткий итог сегодняшней работы: 3–5 коротких пунктов, только по данным ниже." : "Сообщение пользователя:\n" + question)
                + "\n\nПроверенная wiki:\n" + (string.IsNullOrEmpty(ReadMemory(cfg.wiki)) ? "(пусто)" : ReadMemory(cfg.wiki))
                + "\n\nЖурнал активности за сегодня:\n" + ReadTodayActivity(activityDir, now);
            var messages = new List<object> {
                new Dictionary<string, object> { { "role", "system" }, { "content", sys } },
                new Dictionary<string, object> { { "role", "user" }, { "content", body } }
            };
            var payload = new Dictionary<string, object> { { "model", cfg.model }, { "messages", messages }, { "max_tokens", 700 }, { "temperature", 0.2 } };
            try
            {
                using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(180) })
                {
                    if (!string.IsNullOrEmpty(cfg.apiKey)) http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", cfg.apiKey);
                    var response = http.PostAsync((cfg.url ?? "").TrimEnd('/') + "/chat/completions", new StringContent(Json.Serialize(payload), Encoding.UTF8, "application/json")).Result;
                    string text = response.Content.ReadAsStringAsync().Result;
                    if (!response.IsSuccessStatusCode) { Log(assistantDir, "ask failed HTTP " + (int)response.StatusCode + ": " + Truncate(text, 200)); return ""; }
                    var message = Json.Deserialize<Dictionary<string, object>>(text);
                    var choices = message.ContainsKey("choices") ? message["choices"] as System.Collections.IList : null;
                    var choice = choices != null && choices.Count > 0 ? choices[0] as Dictionary<string, object> : null;
                    var dm = choice != null && choice.ContainsKey("message") ? choice["message"] as Dictionary<string, object> : null;
                    string answer = dm != null && dm.ContainsKey("content") ? dm["content"] as string : null;
                    if (string.IsNullOrEmpty(answer)) return "";
                    answer = answer.Trim();
                    if (summary && Suspect(answer)) { Log(assistantDir, "rejected suspect summary: " + Truncate(answer, 200)); return ""; }
                    return answer.Length > 2400 ? answer.Substring(0, 2400) : answer;
                }
            }
            catch (Exception e) { Log(assistantDir, "ask failed: " + e.GetType().Name + ": " + e.Message); return ""; }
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
                        if (!ParseAndStore(cfg, content, assistantDir, verbose)) { lastError = "rejected suspect answer"; continue; }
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
            string system = "Ты — тихий локальный помощник, который живёт в курсоре-котике на компьютере пользователя. Ты ведёшь фактическую wiki о его работе и изредка даёшь один короткий нейтральный совет.\nПравила:\n- Опирайся только на журнал активности, блок проверенных фактов и время с часов компьютера.\n- Не выдумывай события, праздники, время суток, длительность работы и причины. Если чего-то нет в данных — не упоминай это.\n- Не называй дату праздником или кануном Нового года, не пиши про полночь, куранты, шампанское, если этого прямо нет в данных.\n- Не оценивай продуктивность, настроение и самочувствие пользователя.\n- Не повторяй прошлые советы.\n- В wiki — только факты: какие приложения, окна и занятия были в журнале, 1–2 предложения на русском.\n- В advice — одно короткое предложение на русском (до 140 символов) или пустая строка, если полезного совета нет.\nОтветь ТОЛЬКО JSON без пояснений и markdown: {\"wiki\":\"...\",\"advice\":\"...\"}";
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

        static bool ParseAndStore(Config cfg, string content, string assistantDir, bool verbose)
        {
            string wiki = content.Trim(), advice = "";
            try
            {
                int a = content.IndexOf('{'), b = content.LastIndexOf('}');
                if (a >= 0 && b > a)
                {
                    var d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(content.Substring(a, b - a + 1));
                    if (d.TryGetValue("wiki", out var w) && w is string) wiki = ((string)w).Trim();
                    if (d.TryGetValue("advice", out var ad) && ad is string) advice = ((string)ad).Trim();
                }
            }
            catch { }
            if (wiki.Length > 700) wiki = wiki.Substring(0, 700);
            if (advice.Length > 140) advice = advice.Substring(0, 140);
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
                    File.AppendAllText(Path.Combine(adir, DateTime.Now.ToString("yyyy-MM-dd") + ".log"), DateTime.Now.ToString("HH:mm") + " " + advice + "\n", Encoding.UTF8);
                }
            }
            catch { }
            if (verbose) Console.Error.WriteLine("wiki: " + wiki + (string.IsNullOrEmpty(advice) ? "" : "\nadvice: " + advice));
            if (!string.IsNullOrEmpty(advice))
            {
                Console.WriteLine(new JavaScriptSerializer().Serialize(new Dictionary<string, object> { { "type", "say" }, { "text", advice }, { "seconds", 10 } }));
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

        public static ActiveWindowInfo Read()
        {
            var info = new ActiveWindowInfo();
            try
            {
                IntPtr h = GetForegroundWindow();
                if (h == IntPtr.Zero) return info;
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
