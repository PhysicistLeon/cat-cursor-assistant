using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace CatCursor.Assistant
{
    sealed class ProactiveDecision
    {
        public string status = "";
        public string decidedAt = "";
    }

    sealed class ProactiveStep
    {
        public string id = "";
        public Dictionary<string, object> when = new Dictionary<string, object>();
        public Dictionary<string, object> action = new Dictionary<string, object>();
        public double cooldownMinutes = 240;
    }

    sealed class ProactiveScenario
    {
        public string id = "";
        public string text = "";
        public Dictionary<string, object> when = new Dictionary<string, object>();
        public Dictionary<string, object> action = new Dictionary<string, object>();
        public double cooldownMinutes = 1440;
        public List<string> requires = new List<string>();
        public List<ProactiveStep> steps = new List<ProactiveStep>();
    }

    sealed class ProactiveScenarioFile
    {
        public List<ProactiveScenario> proposals = new List<ProactiveScenario>();
        public List<ProactiveScenario> automations = new List<ProactiveScenario>();
    }

    sealed class ProactiveState
    {
        public Dictionary<string, ProactiveDecision> decisions = new Dictionary<string, ProactiveDecision>();
        public Dictionary<string, string> lastShown = new Dictionary<string, string>();
        public List<string> enabledAutomations = new List<string>();
        public Dictionary<string, string> lastAutomation = new Dictionary<string, string>();
        public string pendingId = "";
        public string pendingAt = "";
    }

    /// Generic proactive proposal/automation engine. All scenarios come from assistant/proactive-scenarios.json.
    sealed class ProactiveEngine
    {
        static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
        readonly string dir, path, scenarioPath;
        readonly Func<bool> isLight;
        ProactiveState state;
        ProactiveScenarioFile scenarios = new ProactiveScenarioFile();
        DateTime scenarioStamp = DateTime.MinValue;
        DateTime lastCheck = DateTime.MinValue;

        public ProactiveEngine(string assistantDir, Func<bool> lightTheme = null)
        {
            dir = assistantDir;
            path = Path.Combine(dir, "proactive.json");
            scenarioPath = Path.Combine(dir, "proactive-scenarios.json");
            isLight = lightTheme ?? WindowsThemeIsLight;
            state = Load();
            EnsureScenarios();
        }

        public static bool WindowsThemeIsLight()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    if (key == null) return true;
                    object value = key.GetValue("AppsUseLightTheme");
                    return value == null || Convert.ToInt32(value) != 0;
                }
            }
            catch (Exception) { return true; }
        }

        ProactiveState Load()
        {
            try
            {
                if (File.Exists(path))
                {
                    var loaded = Json.Deserialize<ProactiveState>(File.ReadAllText(path, Encoding.UTF8));
                    if (loaded != null)
                    {
                        if (loaded.decisions == null) loaded.decisions = new Dictionary<string, ProactiveDecision>();
                        if (loaded.lastShown == null) loaded.lastShown = new Dictionary<string, string>();
                        if (loaded.enabledAutomations == null) loaded.enabledAutomations = new List<string>();
                        if (loaded.lastAutomation == null) loaded.lastAutomation = new Dictionary<string, string>();
                        return loaded;
                    }
                }
            }
            catch (Exception) { }
            return new ProactiveState();
        }

        void Save()
        {
            try
            {
                Directory.CreateDirectory(dir);
                string temp = path + ".new";
                File.WriteAllText(temp, Json.Serialize(state), new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp, path);
            }
            catch (Exception e) { Program.Log(dir, "proactive save failed: " + e.Message); }
        }

        void EnsureScenarios()
        {
            try
            {
                if (!File.Exists(scenarioPath)) { scenarios = new ProactiveScenarioFile(); return; }
                DateTime stamp = File.GetLastWriteTimeUtc(scenarioPath);
                if (stamp == scenarioStamp) return;
                var loaded = Json.Deserialize<ProactiveScenarioFile>(File.ReadAllText(scenarioPath, Encoding.UTF8));
                scenarios = loaded ?? new ProactiveScenarioFile();
                if (scenarios.proposals == null) scenarios.proposals = new List<ProactiveScenario>();
                if (scenarios.automations == null) scenarios.automations = new List<ProactiveScenario>();
                scenarios.proposals.RemoveAll(p => p == null || string.IsNullOrWhiteSpace(p.id) || string.IsNullOrWhiteSpace(p.text) || p.when == null || p.action == null);
                scenarios.automations.RemoveAll(a => a == null || string.IsNullOrWhiteSpace(a.id) || string.IsNullOrWhiteSpace(a.text) || a.requires == null || a.steps == null);
                foreach (var automation in scenarios.automations)
                {
                    if (automation.requires == null) automation.requires = new List<string>();
                    if (automation.steps == null) automation.steps = new List<ProactiveStep>();
                    automation.steps.RemoveAll(s => s == null || string.IsNullOrWhiteSpace(s.id) || s.when == null || s.action == null);
                }
                scenarioStamp = stamp;
            }
            catch (Exception e) { Program.Log(dir, "proactive scenarios load failed: " + e.Message); scenarios = new ProactiveScenarioFile(); }
        }

        public void Tick(DateTime now, bool muted, Action<Dictionary<string, object>> send, bool force = false)
        {
            if (muted) return;
            if (!force && now - lastCheck < TimeSpan.FromSeconds(10)) return;
            lastCheck = now;
            EnsureScenarios();
            bool light = isLight();

            foreach (var automation in scenarios.automations)
            {
                if (!state.enabledAutomations.Contains(automation.id, StringComparer.OrdinalIgnoreCase)) continue;
                foreach (var step in automation.steps)
                {
                    if (!Matches(step.when, now, light)) continue;
                    string key = automation.id + ":" + step.id;
                    if (!Ready(state.lastAutomation, key, now, step.cooldownMinutes)) continue;
                    var msg = ActionMessage(step.action);
                    if (msg == null) continue;
                    msg["type"] = "action";
                    msg["id"] = key;
                    send(msg);
                    state.lastAutomation[key] = now.ToString("o");
                    Save();
                    Program.Log(dir, "automation action requested: " + key);
                    return;
                }
            }

            if (!string.IsNullOrEmpty(state.pendingId))
            {
                DateTime pendingAt;
                if (DateTime.TryParse(state.pendingAt, null, DateTimeStyles.RoundtripKind, out pendingAt) && now - pendingAt < TimeSpan.FromMinutes(10)) return;
                state.pendingId = ""; Save();
            }

            var coveredByAutomation = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var automation in scenarios.automations)
                if (state.enabledAutomations.Contains(automation.id, StringComparer.OrdinalIgnoreCase))
                    foreach (string required in automation.requires) coveredByAutomation.Add(required);

            foreach (var proposal in scenarios.proposals)
            {
                if (coveredByAutomation.Contains(proposal.id)) continue;
                if (!Matches(proposal.when, now, light)) continue;
                if (IsDeclined(proposal.id)) continue;
                if (!Ready(state.lastShown, proposal.id, now, proposal.cooldownMinutes)) continue;
                EmitProposal(proposal.id, proposal.text, proposal.action, send, now);
                return;
            }

            foreach (var automation in scenarios.automations)
            {
                string key = "automation." + automation.id;
                if (state.enabledAutomations.Contains(automation.id, StringComparer.OrdinalIgnoreCase)) continue;
                if (IsDeclined(key)) continue;
                if (!automation.requires.All(Accepted)) continue;
                if (!Ready(state.lastShown, key, now, 1440)) continue;
                EmitProposal(key, automation.text, null, send, now);
                return;
            }
        }

        static bool Ready(Dictionary<string, string> stamps, string key, DateTime now, double cooldownMinutes)
        {
            if (!stamps.TryGetValue(key, out string raw) || string.IsNullOrEmpty(raw)) return true;
            if (!DateTime.TryParse(raw, null, DateTimeStyles.RoundtripKind, out DateTime at)) return true;
            return now - at >= TimeSpan.FromMinutes(Math.Max(0, cooldownMinutes));
        }

        void EmitProposal(string id, string text, Dictionary<string, object> action, Action<Dictionary<string, object>> send, DateTime now)
        {
            var msg = new Dictionary<string, object> {
                { "type", "proposal" }, { "id", id }, { "text", text },
                { "options", new object[] {
                    new Dictionary<string, object> { { "id", "yes" }, { "label", "yes" } },
                    new Dictionary<string, object> { { "id", "no" }, { "label", "no" } }
                } }
            };
            if (action != null && action.Count > 0)
            {
                var copy = new Dictionary<string, object>(action);
                msg["action"] = copy;
            }
            state.lastShown[id] = now.ToString("o");
            state.pendingId = id;
            state.pendingAt = now.ToString("o");
            Save();
            send(msg);
            Program.Log(dir, "proactive proposal: " + id);
        }

        Dictionary<string, object> ActionMessage(Dictionary<string, object> action)
        {
            if (action == null || !action.ContainsKey("tool") || !action.ContainsKey("args")) return null;
            return new Dictionary<string, object> {
                { "tool", action["tool"] }, { "args", action["args"] }
            };
        }

        public void HandleChoice(string id, string choice, DateTime now)
        {
            if (string.IsNullOrWhiteSpace(id)) return;
            EnsureScenarios();
            bool yes = string.Equals(choice, "yes", StringComparison.OrdinalIgnoreCase);
            state.decisions[id] = new ProactiveDecision { status = yes ? "accepted" : "declined", decidedAt = now.ToString("o") };
            const string automationPrefix = "automation.";
            if (yes && id.StartsWith(automationPrefix, StringComparison.OrdinalIgnoreCase))
            {
                string automationId = id.Substring(automationPrefix.Length);
                if (!state.enabledAutomations.Contains(automationId, StringComparer.OrdinalIgnoreCase))
                    state.enabledAutomations.Add(automationId);
            }
            if (string.Equals(state.pendingId, id, StringComparison.OrdinalIgnoreCase)) state.pendingId = "";
            Save();
            Program.Log(dir, "proactive choice: " + id + " = " + choice);
        }

        bool Matches(Dictionary<string, object> when, DateTime now, bool light)
        {
            if (when == null || when.Count == 0) return false;
            foreach (var pair in when)
            {
                if (pair.Key == "timeWindow")
                {
                    if (!(pair.Value is ArrayList list) || list.Count != 2) return false;
                    TimeSpan start, end, current = now.TimeOfDay;
                    if (!TimeSpan.TryParse(Convert.ToString(list[0], CultureInfo.InvariantCulture), CultureInfo.InvariantCulture, out start)) return false;
                    if (!TimeSpan.TryParse(Convert.ToString(list[1], CultureInfo.InvariantCulture), CultureInfo.InvariantCulture, out end)) return false;
                    bool inside = start <= end ? current >= start && current < end : current >= start || current < end;
                    if (!inside) return false;
                }
                else if (pair.Key == "windowsTheme")
                {
                    string expected = Convert.ToString(pair.Value, CultureInfo.InvariantCulture);
                    string actual = light ? "light" : "dark";
                    if (!string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase)) return false;
                }
                else return false;
            }
            return true;
        }

        bool IsDeclined(string id)
        {
            return state.decisions.TryGetValue(id, out ProactiveDecision d) && d != null && d.status == "declined";
        }

        bool Accepted(string id)
        {
            return state.decisions.TryGetValue(id, out ProactiveDecision d) && d != null && d.status == "accepted";
        }
    }
}
