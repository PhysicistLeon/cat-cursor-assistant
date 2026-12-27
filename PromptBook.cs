using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;

namespace CatCursor.Assistant
{
    static class PromptBook
    {
        public const string Version = "1";
        public static readonly string[] Packs = { "guided", "standard", "freeform" };
        static readonly Dictionary<string, string> cache = new Dictionary<string, string>();

        public static string NormalizePack(string pack)
        {
            string value = (pack ?? "").Trim().ToLowerInvariant();
            foreach (string allowed in Packs) if (value == allowed) return allowed;
            return "standard";
        }

        public static string Get(string pack, string name)
        {
            pack = NormalizePack(pack);
            string folder = char.ToUpperInvariant(pack[0]) + pack.Substring(1);
            string resource = "Prompts." + folder + "." + name + ".txt";
            lock (cache)
            {
                if (cache.TryGetValue(resource, out string text)) return text;
                using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource))
                {
                    if (stream == null) throw new InvalidOperationException("Missing prompt resource: " + resource);
                    using (var reader = new StreamReader(stream, Encoding.UTF8))
                    {
                        text = reader.ReadToEnd();
                        cache[resource] = text;
                        return text;
                    }
                }
            }
        }
    }
}
