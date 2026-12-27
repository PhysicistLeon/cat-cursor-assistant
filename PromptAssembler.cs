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
            var text = new StringBuilder(PromptBook.Get(pack, "chat"));
            text.Append("\n\nAvailable skills (descriptions only; detailed instructions are loaded when selected):\n");
            text.Append(SkillRouter.Catalog(skills));
            loaded = SkillRouter.Select(message, skills, profile);
            int budget = Math.Max(200, (profile == null ? 1500 : profile.maxSkillTokens) * 4);
            foreach (Skill skill in loaded)
            {
                var block = new StringBuilder();
                block.Append("\n\n## Loaded skill: ").Append(skill.Name).Append("\n").Append(skill.Body).Append("\n");
                if (!string.IsNullOrEmpty(skill.ReferenceBody) && Matches(skill.ReferenceTriggers, message))
                {
                    block.Append("\n### Reference: ").Append(skill.ReferenceName).Append("\n").Append(skill.ReferenceBody).Append("\n");
                }
                string addition = block.ToString();
                if (text.Length + addition.Length > budget) addition = addition.Substring(0, Math.Max(0, budget - text.Length));
                text.Append(addition);
                if (text.Length >= budget) break;
            }
            return text.ToString();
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
