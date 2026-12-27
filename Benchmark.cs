using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Web.Script.Serialization;

namespace CatCursor.Assistant
{
    static class BenchmarkRunner
    {
        sealed class Case
        {
            public string Name, Message, ExpectedSkill;
            public Func<ParsedChatReply, bool> Check;
        }

        static readonly JavaScriptSerializer Json = new JavaScriptSerializer();

        public static ModelProfile Run(Config cfg, string assistantDir, List<Skill> skills, ModelProfileFile existing, ModelProfile seed)
        {
            string key = ModelProfileStore.KeyFor(cfg);
            ModelProfile prior = (existing?.profiles?.Values ?? Enumerable.Empty<ModelProfile>())
                .Where(p => p != null && !string.Equals(p.modelKey, key, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(p => p.updatedAt ?? "").FirstOrDefault();
            string tiePack = prior != null && !string.IsNullOrEmpty(prior.promptPack) ? PromptBook.NormalizePack(prior.promptPack) : seed.promptPack;

            var cases = new List<Case> {
                new Case { Name = "hat-green", Message = "Поменяй шапочку с красной на зелёную.", ExpectedSkill = "pet-appearance", Check = r => HasStyle(r, "santa", "00A651") },
                new Case { Name = "hat-red", Message = "Сделай шапочку снова красной.", ExpectedSkill = "pet-appearance", Check = r => HasStyle(r, "santa", "D8392F") },
                new Case { Name = "youtube-rule", Message = "Не мяукай, когда воспроизводится YouTube.", ExpectedSkill = "behavior-rules", Check = HasYouTubeRule },
                new Case { Name = "settings-size", Message = "Сделай размер сообщений 1.8.", ExpectedSkill = "cursor-settings", Check = HasMessageSize },
                new Case { Name = "plain-question", Message = "Что сейчас открыто на экране?", ExpectedSkill = "", Check = r => r.Rule == null && r.Settings == null && r.Style == null && !string.IsNullOrWhiteSpace(r.Answer) }
            };

            var scores = new Dictionary<string, double>();
            foreach (string pack in PromptBook.Packs)
            {
                ModelProfile candidate = Clone(seed, key);
                candidate.promptPack = pack;
                ModelProfileStore.ApplyPackDefaults(candidate);
                int passed = 0;
                foreach (Case test in cases)
                {
                    try
                    {
                        string system = PromptAssembler.BuildChat(pack, skills, test.Message, candidate, out List<Skill> loaded);
                        if (!string.IsNullOrEmpty(test.ExpectedSkill) && !loaded.Any(s => string.Equals(s.Name, test.ExpectedSkill, StringComparison.OrdinalIgnoreCase)))
                            continue;
                        string user = "Current application state (JSON): {\"settings\":{\"messageSize\":1.4},\"style\":{\"accessory\":\"santa\",\"accessoryColor\":\"00A651\",\"fur\":\"2A1B12\"}}\n\nUser message:\n" + test.Message;
                        string raw = Program.PostChat(cfg, system, user, Math.Min(300, candidate.maxTokens), 0, assistantDir, "benchmark-" + pack);
                        if (ReplyParser.TryParse(raw, candidate.strictJson, out ParsedChatReply reply, out _) && test.Check(reply)) passed++;
                    }
                    catch (Exception) { }
                }
                double score = (double)passed / cases.Count;
                scores[pack] = score;
            }

            string chosen = PromptBook.Packs
                .OrderByDescending(p => scores[p])
                .ThenBy(p => p == tiePack ? 0 : (p == "standard" ? 1 : 2))
                .First();
            ModelProfile result = Clone(seed, key);
            result.promptVersion = PromptBook.Version;
            result.promptPack = chosen;
            result.source = "benchmark";
            result.migratedFrom = prior?.modelKey ?? "";
            result.scores = scores;
            result.updatedAt = DateTime.UtcNow.ToString("o");
            ModelProfileStore.ApplyPackDefaults(result);
            Program.Log(assistantDir, "profile benchmark " + key + ": " + string.Join(", ", scores.Select(p => p.Key + "=" + p.Value.ToString("0.00", CultureInfo.InvariantCulture))) + "; selected " + chosen);
            return result;
        }

        static ModelProfile Clone(ModelProfile source, string modelKey)
        {
            return new ModelProfile {
                modelKey = modelKey,
                promptVersion = source.promptVersion,
                promptPack = source.promptPack,
                source = source.source,
                migratedFrom = source.migratedFrom,
                temperature = source.temperature,
                maxTokens = source.maxTokens,
                repairRetries = source.repairRetries,
                maxSkillsPerTurn = source.maxSkillsPerTurn,
                maxSkillTokens = source.maxSkillTokens,
                strictJson = source.strictJson,
                skillSelection = source.skillSelection,
                scores = new Dictionary<string, double>(source.scores ?? new Dictionary<string, double>()),
                updatedAt = source.updatedAt
            };
        }

        static bool HasStyle(ParsedChatReply reply, string accessory, string color)
        {
            if (reply.Style == null || reply.Rule != null || reply.Settings != null) return false;
            if (!reply.Style.TryGetValue("accessory", out object acc) || !string.Equals(Convert.ToString(acc, CultureInfo.InvariantCulture), accessory, StringComparison.OrdinalIgnoreCase)) return false;
            if (!reply.Style.TryGetValue("accessoryColor", out object hex)) return false;
            string value = Convert.ToString(hex, CultureInfo.InvariantCulture).TrimStart('#');
            return string.Equals(value, color, StringComparison.OrdinalIgnoreCase);
        }

        static bool HasMessageSize(ParsedChatReply reply)
        {
            if (reply.Settings == null || reply.Rule != null || reply.Style != null) return false;
            if (!reply.Settings.TryGetValue("messageSize", out object value)) return false;
            try { return Math.Abs(Convert.ToDouble(value, CultureInfo.InvariantCulture) - 1.8) < 0.001; }
            catch (Exception) { return false; }
        }

        static bool HasYouTubeRule(ParsedChatReply reply)
        {
            if (reply.Rule == null || reply.Settings != null || reply.Style != null) return false;
            if (!(reply.Rule is Dictionary<string, object> rule)) return false;
            if (!rule.TryGetValue("when", out object whenObj) || !(whenObj is Dictionary<string, object> when)) return false;
            if (!when.TryGetValue("titleAny", out object titleObj) || !(titleObj is System.Collections.ArrayList titles)) return false;
            if (!titles.Cast<object>().Any(x => Convert.ToString(x, CultureInfo.InvariantCulture).IndexOf("youtube", StringComparison.OrdinalIgnoreCase) >= 0)) return false;
            bool audio = when.TryGetValue("audioPlaying", out object a) && a is bool b && b;
            if (!audio) return false;
            if (!rule.TryGetValue("then", out object thenObj) || !(thenObj is Dictionary<string, object> then)) return false;
            if (then.TryGetValue("muteSounds", out object sounds) && sounds is System.Collections.ArrayList list && list.Count > 0) return true;
            return (then.TryGetValue("muteAdvice", out object ma) && ma is bool mab && mab) || (then.TryGetValue("hideEffects", out object he) && he is bool heb && heb);
        }
    }
}
