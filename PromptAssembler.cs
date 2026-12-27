using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace CatCursor.Assistant
{
    static class PromptAssembler
    {
        public static string BuildChat(string pack, List<Skill> skills, string message, ModelProfile profile, out List<Skill> loaded)
        {
            var text = BuildCatalog(pack, skills);
            loaded = SkillRouter.Select(message, skills, profile);
            int budget = Math.Max(200, (profile == null ? 1500 : profile.maxSkillTokens) * 4);
            foreach (Skill skill in loaded)
            {
                string addition = SkillBlock(skill, message);
                if (text.Length + addition.Length > budget) addition = addition.Substring(0, Math.Max(0, budget - text.Length));
                text.Append(addition);
                if (text.Length >= budget) break;
            }
            return text.ToString();
        }

        public static string BuildChatWithTool(string pack, List<Skill> skills, ModelProfile profile)
        {
            var text = BuildCatalog(pack, skills);
            if (profile != null && profile.skillSelection == "model")
            {
                text.Append("\n\nSkill loading: if you need the full instructions for one skill from the catalog, you MAY first reply with only {\"tool\":\"load_skill\",\"name\":\"<skill-name>\"} to load it. Otherwise return the normal JSON envelope.");
            }
            return text.ToString();
        }

        public static string AppendSkill(string prompt, Skill skill, string message, ModelProfile profile, int basePromptLength)
        {
            if (skill == null) return prompt ?? "";
            string current = prompt ?? "";
            int budget = Math.Max(200, (profile == null ? 1500 : profile.maxSkillTokens) * 4);
            int used = Math.Max(0, current.Length - basePromptLength);
            int remaining = Math.Max(0, budget - used);
            string addition = SkillBlock(skill, message);
            if (addition.Length > remaining) addition = addition.Substring(0, remaining);
            return current + addition;
        }

        static StringBuilder BuildCatalog(string pack, List<Skill> skills)
        {
            var text = new StringBuilder(PromptBook.Get(pack, "chat"));
            text.Append("\n\nAvailable skills (descriptions only; detailed instructions are loaded when selected):\n");
            text.Append(SkillRouter.Catalog(skills));
            return text;
        }

        static string SkillBlock(Skill skill, string message)
        {
            var block = new StringBuilder();
            block.Append("\n\n## Loaded skill: ").Append(skill.Name).Append("\n").Append(skill.Body).Append("\n");
            if (!string.IsNullOrEmpty(skill.ReferenceBody) && Matches(skill.ReferenceTriggers, message))
            {
                block.Append("\n### Reference: ").Append(skill.ReferenceName).Append("\n").Append(skill.ReferenceBody).Append("\n");
            }
            return block.ToString();
        }

        public static string BuildSummary(string pack, List<Skill> skills)
        {
            string text = PromptBook.Get(pack, "summary");
            Skill skill = SkillRegistry.Find(skills ?? new List<Skill>(), "work-summary");
            if (skill != null) text += "\n\n## Loaded skill: " + skill.Name + "\n" + skill.Body;
            return text;
        }

        static bool Matches(List<string> triggers, string message)
        {
            string text = (message ?? "").ToLowerInvariant();
            return triggers != null && triggers.Any(t => t.Length > 0 && text.Contains(t));
        }
    }
}
