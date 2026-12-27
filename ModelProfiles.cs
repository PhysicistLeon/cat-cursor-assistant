using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace CatCursor.Assistant
{
    sealed class ModelProfile
    {
        public string modelKey = "";
        public string promptVersion = "";
        public string promptPack = "standard";
        public string source = "default";
        public string migratedFrom = "";
        public double temperature = 0;
        public int maxTokens = 700;
        public int repairRetries = 1;
        public int maxSkillsPerTurn = 2;
        public int maxSkillTokens = 1500;
        public bool strictJson = true;
        public string skillSelection = "router";
        public Dictionary<string, double> scores = new Dictionary<string, double>();
        public string updatedAt = "";
    }

    sealed class ModelProfileFile
    {
        public Dictionary<string, ModelProfile> profiles = new Dictionary<string, ModelProfile>();
    }

    static class ModelProfileStore
    {
        static readonly JavaScriptSerializer Json = new JavaScriptSerializer();

        public static string FilePath(string assistantDir) => Path.Combine(assistantDir, "model-profiles.json");

        public static string KeyFor(Config cfg)
        {
            string key = !string.IsNullOrWhiteSpace(cfg.modelKey) ? cfg.modelKey : (cfg.model ?? "");
            key = key.Trim();
            return key.Length == 0 ? "unknown" : key;
        }

        public static ModelProfile Resolve(Config cfg, string assistantDir, bool allowBenchmark)
        {
            ModelProfileFile file = Load(assistantDir);
            string key = KeyFor(cfg);
            if (file.profiles.TryGetValue(key, out ModelProfile existing) && existing != null)
            {
                Normalize(existing, cfg);
                return existing;
            }
            ModelProfile profile = Default(cfg, key);
            if (allowBenchmark && !cfg.local)
            {
                try
                {
                    var skills = SkillRegistry.Load(assistantDir);
                    profile = BenchmarkRunner.Run(cfg, assistantDir, skills, file, profile);
                }
                catch (Exception e) { Program.Log(assistantDir, "profile benchmark failed: " + e.Message); }
            }
            if (allowBenchmark)
            {
                file.profiles[key] = profile;
                Save(assistantDir, file);
            }
            return profile;
        }

        public static bool ShouldReBenchmark(ModelProfile p, bool loadGateAllows)
        {
            if (!loadGateAllows) return false;
            if (p == null) return true;
            if (!string.Equals(p.promptVersion, PromptBook.Version, StringComparison.Ordinal)) return true;
            if (string.Equals(p.source, "hint", StringComparison.Ordinal) && (p.scores == null || p.scores.Count == 0)) return true;
            return false;
        }

        public static ModelProfile TryBenchmarkLocal(Config cfg, string assistantDir, LoadGate loadGate)
        {
            ModelProfileFile file = Load(assistantDir);
            string key = KeyFor(cfg);
            if (!file.profiles.TryGetValue(key, out ModelProfile current) || current == null)
            {
                current = Default(cfg, key);
            }
            else Normalize(current, cfg);
            bool allowed = loadGate != null && loadGate.AllowsRequest;
            if (!ShouldReBenchmark(current, allowed)) return current;
            try
            {
                var skills = SkillRegistry.Load(assistantDir);
                ModelProfile result = BenchmarkRunner.Run(cfg, assistantDir, skills, file, current);
                result.promptVersion = PromptBook.Version;
                file.profiles[key] = result;
                Save(assistantDir, file);
                return result;
            }
            catch (Exception e)
            {
                Program.Log(assistantDir, "local profile benchmark failed: " + e.Message);
                return current;
            }
        }

        public static ModelProfile Benchmark(Config cfg, string assistantDir)
        {
            ModelProfileFile file = Load(assistantDir);
            string key = KeyFor(cfg);
            ModelProfile seed = file.profiles.TryGetValue(key, out ModelProfile old) && old != null ? old : Default(cfg, key);
            var skills = SkillRegistry.Load(assistantDir);
            ModelProfile result = BenchmarkRunner.Run(cfg, assistantDir, skills, file, seed);
            file.profiles[key] = result;
            Save(assistantDir, file);
            return result;
        }

        public static ModelProfile Default(Config cfg, string key)
        {
            string hint = PromptBook.NormalizePack(cfg.profileHint);
            string pack = !string.IsNullOrWhiteSpace(cfg.profileHint) ? hint : (cfg.local ? "guided" : "standard");
            var profile = new ModelProfile { modelKey = key, promptVersion = PromptBook.Version, promptPack = pack, source = string.IsNullOrWhiteSpace(cfg.profileHint) ? "default" : "hint" };
            ApplyPackDefaults(profile);
            return profile;
        }

        public static void ApplyPackDefaults(ModelProfile profile)
        {
            profile.promptPack = PromptBook.NormalizePack(profile.promptPack);
            profile.strictJson = profile.promptPack != "freeform";
            profile.temperature = profile.promptPack == "freeform" ? 0.1 : 0;
            profile.maxTokens = 700;
            if (profile.repairRetries < 0 || profile.repairRetries > 3) profile.repairRetries = 1;
            if (profile.maxSkillsPerTurn < 0 || profile.maxSkillsPerTurn > 4) profile.maxSkillsPerTurn = 2;
            if (profile.maxSkillTokens < 200 || profile.maxSkillTokens > 4000) profile.maxSkillTokens = 1500;
            if (string.IsNullOrEmpty(profile.skillSelection)) profile.skillSelection = "router";
        }

        static void Normalize(ModelProfile profile, Config cfg)
        {
            profile.modelKey = string.IsNullOrEmpty(profile.modelKey) ? KeyFor(cfg) : profile.modelKey;
            profile.promptPack = PromptBook.NormalizePack(profile.promptPack);
            if (string.IsNullOrEmpty(profile.source)) profile.source = "stored";
            if (profile.scores == null) profile.scores = new Dictionary<string, double>();
            ApplyPackDefaults(profile);
        }

        static ModelProfileFile Load(string assistantDir)
        {
            string path = FilePath(assistantDir);
            try
            {
                if (File.Exists(path))
                {
                    ModelProfileFile file = Json.Deserialize<ModelProfileFile>(File.ReadAllText(path, Encoding.UTF8));
                    if (file != null)
                    {
                        if (file.profiles == null) file.profiles = new Dictionary<string, ModelProfile>();
                        return file;
                    }
                }
            }
            catch (Exception) { }
            return new ModelProfileFile();
        }

        static void Save(string assistantDir, ModelProfileFile file)
        {
            Directory.CreateDirectory(assistantDir);
            string path = FilePath(assistantDir), temp = path + ".new";
            File.WriteAllText(temp, Json.Serialize(file), new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp, path);
        }

        public static void SaveProfile(string assistantDir, ModelProfile profile)
        {
            ModelProfileFile file = Load(assistantDir);
            file.profiles[profile.modelKey] = profile;
            Save(assistantDir, file);
        }
    }
}
