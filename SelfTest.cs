using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace CatCursor.Assistant
{
    static class SelfTest
    {
        static int passed;

        static void Check(bool ok, string name)
        {
            Console.WriteLine((ok ? "PASS " : "FAIL ") + name);
            if (ok) passed++;
            else throw new Exception("Self-test failed: " + name);
        }

        public static bool Run()
        {
            foreach (string pack in PromptBook.Packs)
            {
                foreach (string kind in new[] { "chat", "analyze", "summary", "repair" })
                {
                    string text = PromptBook.Get(pack, kind);
                    Check(!string.IsNullOrWhiteSpace(text) && !Regex.IsMatch(text, "[А-Яа-яЁё]"), pack + "/" + kind + " is English and loaded");
                }
            }
            Check(PromptBook.Get("guided", "chat") != PromptBook.Get("freeform", "chat"), "prompt packs are independent");

            string assistantDir = Path.Combine(Path.GetTempPath(), "cat-assistant-selftest-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(assistantDir);
            try
            {
                var skills = SkillRegistry.Load(assistantDir);
                var names = skills.Select(s => s.Name).OrderBy(n => n).ToArray();
                Check(names.SequenceEqual(new[] { "behavior-rules", "browseros-neo", "cursor-settings", "pet-appearance", "work-summary" }), "five built-in skills load");
                Check(skills.All(s => !Regex.IsMatch(s.Body, "[А-Яа-яЁё]")), "skill bodies are English");
                Skill colors = skills.Single(s => s.Name == "pet-appearance");
                Check(colors.ReferenceName == "colors.md" && colors.ReferenceBody.Contains("D8392F") && !Regex.IsMatch(colors.ReferenceBody, "[А-Яа-яЁё]"), "color reference loads on demand and is English");

                var profile = new ModelProfile { promptPack = "standard", maxSkillsPerTurn = 2 };
                Check(SkillRouter.Select("Поменяй шапочку с красной на зелёную.", skills, profile).Any(s => s.Name == "pet-appearance"), "router selects appearance skill");
                Check(SkillRouter.Select("Не мяукай, когда воспроизводится YouTube.", skills, profile).Any(s => s.Name == "behavior-rules"), "router selects behavior rule skill");
                Check(SkillRouter.Select("Сделай размер сообщений 1.8.", skills, profile).Any(s => s.Name == "cursor-settings"), "router selects settings skill");
                Check(SkillRouter.Select("Подведи итог дня.", skills, profile).Any(s => s.Name == "work-summary"), "router selects summary skill");
                Check(SkillRouter.Select("Подключить BrowserOS neo", skills, profile).Any(s => s.Name == "browseros-neo"), "MCP skill routed");
                Check(SkillRouter.Select("Как меня зовут?", skills, profile).Count == 0, "router loads nothing for unrelated chat");

                string system = PromptAssembler.BuildChat("standard", skills, "Сделай шапочку снова красной.", profile, out List<Skill> loaded);
                Check(loaded.Count == 1 && loaded[0].Name == "pet-appearance", "assembler loads one skill");
                Check(system.Contains("Available skills") && system.Contains("behavior-rules:") && system.Contains("Loaded skill: pet-appearance") && system.Contains("D8392F") && !system.Contains("Loaded skill: cursor-settings"), "assembler provides catalog and only needed skill/reference");
                string plain = PromptAssembler.BuildChat("standard", skills, "Как меня зовут?", profile, out List<Skill> none);
                Check(none.Count == 0 && !plain.Contains("Loaded skill:"), "unrelated turn does not inject skill bodies");

                var modelProfile = new ModelProfile { promptPack = "standard", maxSkillsPerTurn = 2, skillSelection = "model" };
                Check(SkillRouter.SelectModelStep("{\"tool\":\"load_skill\",\"name\":\"pet-appearance\"}") == "pet-appearance", "model step parses load_skill request");
                Check(SkillRouter.SelectModelStep("{\"answer\":\"ok\",\"rule\":null,\"settings\":null,\"style\":null}") == null, "model step ignores normal envelope");
                Check(SkillRouter.SelectModelStep("not json") == null && SkillRouter.SelectModelStep("{\"tool\":\"load_skill\"}") == null, "model step ignores malformed input");
                Check(SkillRouter.Resolve(skills, "pet-appearance") != null && SkillRouter.Resolve(skills, "unknown-skill") == null, "requested skill resolves by name and unknown names return null");
                string withTool = PromptAssembler.BuildChatWithTool("standard", skills, modelProfile);
                Check(withTool.Contains("load_skill") && withTool.Contains("Available skills") && !withTool.Contains("Loaded skill:"), "model mode adds load_skill instruction to catalog prompt");
                string withoutTool = PromptAssembler.BuildChatWithTool("standard", skills, profile);
                Check(!withoutTool.Contains("load_skill") && withoutTool.Contains("Available skills") && !withoutTool.Contains("Loaded skill:"), "router mode keeps catalog prompt without tool instruction");
                string appended = PromptAssembler.AppendSkill("base", colors, "Сделай шапочку красной.", modelProfile, "base".Length);
                Check(appended.Contains("Loaded skill: pet-appearance") && appended.Contains("D8392F"), "appended skill includes body and relevant reference");
                string capped = PromptAssembler.AppendSkill("base", colors, "Сделай шапочку красной.", new ModelProfile { skillSelection = "model", maxSkillTokens = 200 }, "base".Length);
                Check(capped.Length <= "base".Length + 200 * 4, "appended skill text respects maxSkillTokens");

                Check(!ReplyParser.TryParse("{\"answer\":\"{\"settings\":null,\"style\":{\"accessory\":\"santa\",\"accessoryColor\":\"00A651\"},\"rule\":null,\"explanation\":\"x\"}", true, out _, out _), "malformed nested JSON from the incident is rejected");
                Check(ReplyParser.TryParse("{\"answer\":\"Готово, шапочка снова красная.\",\"rule\":null,\"settings\":null,\"style\":{\"accessory\":\"santa\",\"accessoryColor\":\"D8392F\"}}", true, out ParsedChatReply reply, out _), "valid chat envelope parses");
                Check(reply.Style != null && Convert.ToString(reply.Style["accessoryColor"]) == "D8392F", "style patch is preserved");
                Check(!ReplyParser.TryParse("{\"answer\":\"{\\\"style\\\":{}}\",\"rule\":null,\"settings\":null,\"style\":null}", true, out _, out _), "structured payload inside answer is rejected");
                Check(ReplyParser.TryParse("Просто ответ без JSON", false, out ParsedChatReply plainReply, out _) && plainReply.Answer.Contains("Просто ответ"), "freeform plain reply is allowed");
                Check(!ReplyParser.TryParse("Просто ответ без JSON", true, out _, out _), "strict profile rejects plain reply");

                var cfg = new Config { local = true, profileHint = "guided", modelKey = "test-model@revision" };
                ModelProfile saved = ModelProfileStore.Resolve(cfg, assistantDir, true);
                Check(saved.promptPack == "guided" && saved.source == "hint" && saved.modelKey == cfg.modelKey, "unknown local model receives per-model seed profile");
                ModelProfile loadedAgain = ModelProfileStore.Resolve(cfg, assistantDir, true);
                Check(loadedAgain.promptPack == "guided" && File.Exists(ModelProfileStore.FilePath(assistantDir)), "model profile persists separately");
                Check(!string.IsNullOrEmpty(PromptBook.Version), "prompt book exposes non-empty version");
                Check(saved.promptVersion == PromptBook.Version, "created profile records prompt version");
                Check(!ModelProfileStore.ShouldReBenchmark(new ModelProfile { promptVersion = PromptBook.Version + "-old" }, false), "load gate blocks re-benchmark");
                Check(ModelProfileStore.ShouldReBenchmark(new ModelProfile { promptVersion = PromptBook.Version + "-old", source = "benchmark", scores = new Dictionary<string, double> { { "standard", 1 } } }, true), "prompt version mismatch requires re-benchmark");
                Check(ModelProfileStore.ShouldReBenchmark(new ModelProfile { promptVersion = PromptBook.Version, source = "hint" }, true), "hint profile without scores requires re-benchmark");
                var storedBenchmark = new ModelProfile { modelKey = "benchmark-model@v1", promptVersion = PromptBook.Version, promptPack = "standard", source = "benchmark", scores = new Dictionary<string, double> { { "standard", 1 } } };
                ModelProfileStore.SaveProfile(assistantDir, storedBenchmark);
                ModelProfile loadedBenchmark = ModelProfileStore.Resolve(new Config { local = true, modelKey = storedBenchmark.modelKey }, assistantDir, false);
                Check(!ModelProfileStore.ShouldReBenchmark(loadedBenchmark, true), "matching stored profile skips re-benchmark");
                string scenarioJson = @"{
                  ""proposals"": [
                    {""id"":""theme.evening.dark"",""text"":""Evening light?"",""when"":{""timeWindow"":[""19:00"",""23:00""],""windowsTheme"":""light""},""action"":{""tool"":""windows.setTheme"",""args"":{""mode"":""dark""}},""cooldownMinutes"":1440},
                    {""id"":""theme.morning.light"",""text"":""Morning dark?"",""when"":{""timeWindow"":[""06:00"",""11:00""],""windowsTheme"":""dark""},""action"":{""tool"":""windows.setTheme"",""args"":{""mode"":""light""}},""cooldownMinutes"":1440}
                  ],
                  ""automations"": [
                    {""id"":""theme.schedule"",""text"":""Automate themes?"",""requires"":[""theme.evening.dark"",""theme.morning.light""],""steps"":[
                      {""id"":""evening"",""when"":{""timeWindow"":[""19:00"",""23:00""],""windowsTheme"":""light""},""action"":{""tool"":""windows.setTheme"",""args"":{""mode"":""dark""}},""cooldownMinutes"":240},
                      {""id"":""morning"",""when"":{""timeWindow"":[""06:00"",""11:00""],""windowsTheme"":""dark""},""action"":{""tool"":""windows.setTheme"",""args"":{""mode"":""light""}},""cooldownMinutes"":240}
                    ]}
                  ]
                }";
                var proactiveDir = Path.Combine(assistantDir, "proactive-test");
                Directory.CreateDirectory(proactiveDir);
                File.WriteAllText(Path.Combine(proactiveDir, "proactive-scenarios.json"), scenarioJson);
                bool light = true;
                DateTime evening = new DateTime(2026, 12, 27, 20, 0, 0);
                var emitted = new List<Dictionary<string, object>>();
                var engine = new ProactiveEngine(proactiveDir, () => light);
                engine.Tick(evening, false, m => emitted.Add(m), true);
                Check(emitted.Count == 1 && (string)emitted[0]["id"] == "theme.evening.dark" && (string)emitted[0]["type"] == "proposal", "data-driven evening scenario proposes action");
                var action = emitted[0]["action"] as Dictionary<string, object>;
                Check(action != null && (string)action["tool"] == "windows.setTheme" && (string)((Dictionary<string, object>)action["args"])["mode"] == "dark", "scenario passes through whitelisted tool action");
                engine.HandleChoice("theme.evening.dark", "yes", evening);
                light = false; emitted.Clear();
                engine.Tick(evening.AddMinutes(1), false, m => emitted.Add(m), true);
                Check(emitted.Count == 0, "accepted proposal obeys cooldown");
                DateTime morning = evening.AddHours(12);
                engine.Tick(morning, false, m => emitted.Add(m), true);
                Check(emitted.Count == 1 && (string)emitted[0]["id"] == "theme.morning.light", "second data-driven proposal follows its conditions");
                engine.HandleChoice("theme.morning.light", "yes", morning);
                light = true; emitted.Clear();
                engine.Tick(morning.AddMinutes(1), false, m => emitted.Add(m), true);
                Check(emitted.Count == 1 && (string)emitted[0]["id"] == "automation.theme.schedule", "accepted prerequisites offer data-driven automation");
                engine.HandleChoice("automation.theme.schedule", "yes", morning.AddMinutes(1));
                light = true; emitted.Clear();
                var engine2 = new ProactiveEngine(proactiveDir, () => light);
                engine2.Tick(evening.AddDays(1), false, m => emitted.Add(m), true);
                Check(emitted.Count == 1 && (string)emitted[0]["type"] == "action" && (string)emitted[0]["tool"] == "windows.setTheme", "accepted data-driven automation runs its step");
                emitted.Clear();
                engine2.Tick(evening.AddDays(1).AddMinutes(1), false, m => emitted.Add(m), true);
                Check(emitted.Count == 0, "automation step has cooldown");

                var declinedDir = Path.Combine(assistantDir, "proactive-declined");
                Directory.CreateDirectory(declinedDir);
                File.WriteAllText(Path.Combine(declinedDir, "proactive-scenarios.json"), scenarioJson);
                light = true; emitted.Clear();
                var declined = new ProactiveEngine(declinedDir, () => light);
                declined.Tick(evening, false, m => emitted.Add(m), true);
                declined.HandleChoice("theme.evening.dark", "no", evening);
                emitted.Clear();
                declined.Tick(evening.AddDays(1), false, m => emitted.Add(m), true);
                Check(emitted.Count == 0, "declined proposal is never repeated");

                var noScenariosDir = Path.Combine(assistantDir, "proactive-empty");
                Directory.CreateDirectory(noScenariosDir);
                light = true; emitted.Clear();
                var noScenarios = new ProactiveEngine(noScenariosDir, () => light);
                noScenarios.Tick(evening, false, m => emitted.Add(m), true);
                Check(emitted.Count == 0, "engine contains no built-in suggestions without scenario data");

                AdviceFeedbackTests.Run(assistantDir, Check);

                string normalized, endpointError;
                Check(Privacy.TryValidateEndpoint("http://127.0.0.1:8080/v1", out normalized, out endpointError) && normalized == "http://127.0.0.1:8080/v1", "privacy allows literal 127.0.0.1 endpoint");
                Check(Privacy.TryValidateEndpoint("http://[::1]:8080/v1", out normalized, out endpointError) && normalized == "http://[::1]:8080/v1", "privacy allows literal [::1] endpoint");
                Check(Privacy.TryValidateEndpoint("http://localhost:8080/v1", out normalized, out endpointError) && normalized == "http://127.0.0.1:8080/v1", "privacy normalizes localhost to numeric loopback");
                Check(Privacy.TryValidateEndpoint("https://127.0.0.1:8443/v1", out normalized, out endpointError) && normalized == "https://127.0.0.1:8443/v1", "privacy allows local https endpoint");
                Check(Privacy.TryValidateEndpoint("http://192.168.1.70:8080/v1", out normalized, out endpointError) && normalized == "http://192.168.1.70:8080/v1", "privacy allows private LAN endpoint");
                Check(Privacy.TryValidateEndpoint("http://10.0.0.5:8080/v1", out normalized, out endpointError) && Privacy.TryValidateEndpoint("http://172.16.4.2:8080/v1", out normalized, out endpointError) && Privacy.TryValidateEndpoint("http://172.31.255.2:8080/v1", out normalized, out endpointError), "privacy allows RFC1918 LAN endpoints");
                string[] blockedUrls = {
                    "http://8.8.8.8:8080/v1",
                    "http://172.32.0.1:8080/v1",
                    "http://192.169.1.1:8080/v1",
                    "http://169.254.1.1:8080/v1",
                    "http://example.com/v1",
                    "http://127.0.0.2:8080/v1",
                    "http://127.0.0.1.evil.example/v1",
                    "http://localhost.evil.example/v1",
                    "http://user:pass@127.0.0.1:8080/v1",
                    "http://127.0.0.1@evil.example/v1",
                    "http://[::2]:8080/v1",
                    "http://127.1:8080/v1",
                    "file:///C:/secret",
                    ""
                };
                foreach (string blockedUrl in blockedUrls)
                    Check(!Privacy.TryValidateEndpoint(blockedUrl, out normalized, out endpointError), "privacy blocks endpoint " + (blockedUrl.Length == 0 ? "(empty)" : blockedUrl));
                using (var handler = Privacy.CreateHandler())
                    Check(!handler.UseProxy && !handler.AllowAutoRedirect && !handler.UseDefaultCredentials && handler.Credentials == null && !handler.UseCookies, "privacy HTTP handler disables proxy, redirects, credentials and cookies");

                string privacyDir = Path.Combine(assistantDir, "privacy-test");
                Directory.CreateDirectory(privacyDir);
                string excludedPath = Privacy.ExcludedAppsPath(privacyDir);
                File.WriteAllText(excludedPath, "Chrome.EXE\r\n\r\n  notepad  \r\n");
                using (var locked = File.Open(excludedPath,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
                {
                    var closed = Privacy.LoadExcludedApps(privacyDir);
                    Check(Privacy.IsExcludedApp("anything",closed) && !Privacy.CanCaptureScreen(true,closed) &&
                        Privacy.FilterExcludedMentions("private",closed) == "", "locked exclusions fail closed");
                }
                var excluded = Privacy.LoadExcludedApps(privacyDir);
                Check(excluded.Count == 2, "excluded apps file skips blank lines and .exe suffix");
                Check(Privacy.IsExcludedApp("chrome", excluded) && Privacy.IsExcludedApp("CHROME.exe", excluded) && Privacy.IsExcludedApp("notepad", excluded) && !Privacy.IsExcludedApp("code", excluded), "excluded apps match process basename ignoring case and .exe");
                var secretWindow = new ActiveWindowInfo { app = "chrome", title = "Secret bank page", left = 10, top = 20, right = 300, bottom = 400 };
                Check(Privacy.IsExcludedWindow(secretWindow, excluded), "excluded foreground window is detected");
                var redactedWindow = Privacy.RedactWindow(secretWindow, excluded);
                Check(redactedWindow.app == "" && redactedWindow.title == "" && redactedWindow.left == 0 && redactedWindow.right == 0, "excluded foreground window is redacted");
                Check(!Privacy.CanCaptureScreen(true, excluded), "full-desktop screenshot is disabled when exclusions are configured");
                Check(Privacy.CanCaptureScreen(true, new HashSet<string>()) && !Privacy.CanCaptureScreen(false, new HashSet<string>()), "screenshot follows config when no exclusions are configured");
                File.WriteAllText(excludedPath, "notepad.exe\n");
                excluded = Privacy.LoadExcludedApps(privacyDir);
                Check(!Privacy.IsExcludedApp("chrome", excluded) && Privacy.IsExcludedApp("notepad", excluded), "excluded apps reload live when the file changes");
                Check(Privacy.FilterExcludedMentions("notepad secret\nkeep this", excluded).Contains("keep this") && !Privacy.FilterExcludedMentions("notepad secret\nkeep this", excluded).Contains("notepad"), "excluded app mentions are filtered from prompt text");

                File.WriteAllText(excludedPath, "chrome.exe\n");
                excluded = Privacy.LoadExcludedApps(privacyDir);
                string privacyActivityDir = Path.Combine(privacyDir, "activity");
                Directory.CreateDirectory(privacyActivityDir);
                File.WriteAllText(Path.Combine(privacyActivityDir, "2026-12-28.jsonl"),
                    "{\"start\":\"2026-12-28T10:00:00\",\"end\":\"2026-12-28T10:05:00\",\"app\":\"chrome\",\"title\":\"Secret bank page\"}\n" +
                    "{\"start\":\"2026-12-28T10:05:00\",\"end\":\"2026-12-28T10:10:00\",\"app\":\"notepad\",\"title\":\"notes\"}\n");
                string activityContext = Program.ReadTodayActivity(privacyActivityDir, new DateTime(2026, 12, 28, 11, 0, 0), excluded);
                Check(activityContext.Contains("notepad") && !activityContext.Contains("chrome") && !activityContext.Contains("Secret"), "excluded foreground app is removed from prompt activity context");
                string blockedPost = Program.PostChat(new Config { url = "http://example.com/v1" }, "system", "user", 16, 0, privacyDir, "denied-test");
                Check(string.IsNullOrEmpty(blockedPost), "post chat refuses non-local inference endpoint");
                var deniedReply = Program.AskLlm(new Config { url = "http://example.com/v1" }, "Привет", false, privacyActivityDir, privacyDir, null);
                Check(deniedReply != null && deniedReply.Text.Contains("127.0.0.1") && deniedReply.Text.Contains("приватности"), "chat explains local-only privacy denial");
            }
            finally
            {
                try { Directory.Delete(assistantDir, true); } catch (Exception) { }
            }
            Console.WriteLine("SELFTEST PASSED: " + passed);
            return true;
        }
    }
}
