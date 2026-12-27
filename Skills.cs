using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Web.Script.Serialization;

namespace CatCursor.Assistant
{
    sealed class Skill
    {
        public string Name = "", Description = "", Body = "", ReferenceName = "", ReferenceBody = "";
        public List<string> Triggers = new List<string>(), ReferenceTriggers = new List<string>();
    }

    static class SkillRegistry
    {
        public static List<Skill> Load(string assistantDir)
        {
            var skills = new Dictionary<string, Skill>(StringComparer.OrdinalIgnoreCase);
            var assembly = Assembly.GetExecutingAssembly();
            string prefix = "Skills.Builtin.";
            foreach (string resource in assembly.GetManifestResourceNames().Where(r => r.StartsWith(prefix, StringComparison.Ordinal)))
            {
                string[] parts = resource.Substring(prefix.Length).Split(new[] { '.' }, 2);
                if (parts.Length != 2 || parts[1] != "SKILL.md") continue;
                string name = parts[0];
                string body = ReadResource(assembly, resource);
                string refResource = assembly.GetManifestResourceNames().FirstOrDefault(r => r.StartsWith(prefix + name + ".references.", StringComparison.Ordinal));
                string refName = "", refBody = "";
                if (refResource != null)
                {
                    refName = refResource.Substring((prefix + name + ".references.").Length);
                    refBody = ReadResource(assembly, refResource);
                }
                Skill skill = Parse(body, refName, refBody, name);
                if (skill != null) skills[skill.Name] = skill;
            }

            try
            {
                string root = Path.Combine(assistantDir ?? "", "skills");
                if (Directory.Exists(root))
                {
                    foreach (string dir in Directory.GetDirectories(root))
                    {
                        string file = Path.Combine(dir, "SKILL.md");
                        if (!File.Exists(file)) continue;
                        string refName = "", refBody = "";
                        Skill skill = Parse(File.ReadAllText(file, Encoding.UTF8), "", "", Path.GetFileName(dir));
                        if (skill == null) continue;
                        string referenceRelative = ReadFrontmatterValue(File.ReadAllText(file, Encoding.UTF8), "reference");
                        if (!string.IsNullOrEmpty(referenceRelative))
                        {
                            string full = Path.GetFullPath(Path.Combine(dir, referenceRelative.Replace('/', Path.DirectorySeparatorChar)));
                            string safeRoot = Path.GetFullPath(dir) + Path.DirectorySeparatorChar;
                            if (full.StartsWith(safeRoot, StringComparison.OrdinalIgnoreCase) && File.Exists(full))
                            {
                                refName = Path.GetFileName(full);
                                refBody = File.ReadAllText(full, Encoding.UTF8);
                            }
                        }
                        skill = Parse(File.ReadAllText(file, Encoding.UTF8), refName, refBody, Path.GetFileName(dir));
                        if (skill != null) skills[skill.Name] = skill;
                    }
                }
            }
            catch (Exception) { /* A broken user skill must not stop built-in skills. */ }
            return skills.Values.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        static string ReadResource(Assembly assembly, string resource)
        {
            using (Stream stream = assembly.GetManifestResourceStream(resource))
            using (var reader = new StreamReader(stream, Encoding.UTF8))
                return reader.ReadToEnd();
        }

        static string ReadFrontmatterValue(string text, string key)
        {
            string[] lines = text.Replace("\r\n", "\n").Split('\n');
            if (lines.Length == 0 || lines[0].Trim().TrimStart('\uFEFF') != "---") return "";
            for (int i = 1; i < lines.Length && lines[i].Trim() != "---"; i++)
            {
                int colon = lines[i].IndexOf(':');
                if (colon > 0 && lines[i].Substring(0, colon).Trim().Equals(key, StringComparison.OrdinalIgnoreCase))
                    return lines[i].Substring(colon + 1).Trim();
            }
            return "";
        }

        static Skill Parse(string text, string referenceName, string referenceBody, string fallbackName)
        {
            string normalized = (text ?? "").Replace("\r\n", "\n").TrimStart('\uFEFF');
            string[] lines = normalized.Split('\n');
            int marker = 0;
            if (lines.Length == 0 || lines[0].Trim() != "---") return null;
            for (int i = 1; i < lines.Length; i++) if (lines[i].Trim() == "---") { marker = i; break; }
            if (marker == 0) return null;

            var skill = new Skill { ReferenceName = referenceName, ReferenceBody = referenceBody };
            for (int i = 1; i < marker; i++)
            {
                int colon = lines[i].IndexOf(':');
                if (colon <= 0) continue;
                string key = lines[i].Substring(0, colon).Trim().ToLowerInvariant();
                string value = lines[i].Substring(colon + 1).Trim();
                if (key == "name") skill.Name = value;
                else if (key == "description") skill.Description = value;
                else if (key == "triggers") skill.Triggers = SplitList(value);
                else if (key == "referencetriggers") skill.ReferenceTriggers = SplitList(value);
            }
            if (!System.Text.RegularExpressions.Regex.IsMatch(skill.Name ?? "", @"\A[a-z0-9][a-z0-9_-]{0,49}\z"))
            {
                skill.Name = fallbackName;
                if (!System.Text.RegularExpressions.Regex.IsMatch(skill.Name ?? "", @"\A[a-z0-9][a-z0-9_-]{0,49}\z")) return null;
            }
            if (string.IsNullOrWhiteSpace(skill.Description)) return null;
            skill.Body = string.Join("\n", lines.Skip(marker + 1)).Trim();
            if (skill.Body.Length == 0) return null;
            return skill;
        }

        static List<string> SplitList(string value)
        {
            return (value ?? "").Split(',').Select(s => s.Trim().ToLowerInvariant()).Where(s => s.Length > 0).Distinct().ToList();
        }

        public static Skill Find(List<Skill> skills, string name)
        {
            return skills.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
        }
    }

    static class SkillRouter
    {
        public static List<Skill> Select(string message, List<Skill> skills, ModelProfile profile)
        {
            var result = new List<Skill>();
            if (profile == null || profile.skillSelection == "off" || skills == null) return result;
            string text = (message ?? "").ToLowerInvariant();
            var ranked = new List<KeyValuePair<Skill, int>>();
            foreach (Skill skill in skills)
            {
                int hits = skill.Triggers.Count(t => t.Length > 0 && text.Contains(t));
                if (hits > 0) ranked.Add(new KeyValuePair<Skill, int>(skill, hits));
            }
            int max = Math.Max(0, profile.maxSkillsPerTurn);
            foreach (var pair in ranked.OrderByDescending(x => x.Value).ThenBy(x => x.Key.Name, StringComparer.OrdinalIgnoreCase).Take(max))
                result.Add(pair.Key);
            return result;
        }

        public static string Catalog(List<Skill> skills)
        {
            if (skills == null || skills.Count == 0) return "(none)";
            return string.Join("\n", skills.Select(s => "- " + s.Name + ": " + s.Description));
        }

        public static string SelectModelStep(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            string text = raw.Trim();
            int start = text.IndexOf('{'), end = text.LastIndexOf('}');
            if (start < 0 || end <= start) return null;
            try
            {
                var data = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(text.Substring(start, end - start + 1));
                if (data == null) return null;
                if (!data.TryGetValue("tool", out object tool) || !(tool is string toolName)
                    || !string.Equals(toolName, "load_skill", StringComparison.OrdinalIgnoreCase)) return null;
                if (!data.TryGetValue("name", out object name) || !(name is string skillName) || string.IsNullOrWhiteSpace(skillName)) return null;
                return skillName.Trim();
            }
            catch (Exception) { return null; }
        }

        public static Skill Resolve(List<Skill> skills, string name)
        {
            if (skills == null || string.IsNullOrWhiteSpace(name)) return null;
            return SkillRegistry.Find(skills, name.Trim());
        }
    }
}
