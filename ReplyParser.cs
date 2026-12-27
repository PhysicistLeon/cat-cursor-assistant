using System;
using System.Collections.Generic;
using System.Web.Script.Serialization;

namespace CatCursor.Assistant
{
    sealed class ParsedChatReply
    {
        public string Answer = "";
        public object Rule;
        public Dictionary<string, object> Settings, Style;
    }

    static class ReplyParser
    {
        public static bool TryParse(string raw, bool strictJson, out ParsedChatReply reply, out string error)
        {
            reply = null;
            error = "";
            string text = (raw ?? "").Trim();
            if (text.Length == 0) { error = "empty reply"; return false; }

            int a = text.IndexOf('{'), b = text.LastIndexOf('}');
            if (a < 0 || b <= a)
            {
                if (strictJson) { error = "missing JSON object"; return false; }
                reply = new ParsedChatReply { Answer = text };
                return true;
            }

            Dictionary<string, object> data = TryDeserialize(text.Substring(a, b - a + 1));
            if (data == null)
            {
                if (!strictJson && !text.StartsWith("{", StringComparison.Ordinal) && !text.StartsWith("```", StringComparison.Ordinal))
                {
                    reply = new ParsedChatReply { Answer = text };
                    return true;
                }
                error = "invalid JSON object";
                return false;
            }

            if (!data.ContainsKey("answer") || !(data["answer"] is string answer) || string.IsNullOrWhiteSpace(answer))
            {
                error = "missing answer field";
                return false;
            }
            answer = answer.Trim();
            if (strictJson && (answer.StartsWith("{", StringComparison.Ordinal) || answer.Contains("{\"settings\"") || answer.Contains("{\"style\"")))
            {
                error = "answer contains structured payload";
                return false;
            }

            var parsed = new ParsedChatReply { Answer = answer };
            if (data.TryGetValue("rule", out object rule) && rule != null) parsed.Rule = rule;
            if (data.TryGetValue("settings", out object settings) && settings is Dictionary<string, object> sp && sp.Count > 0) parsed.Settings = sp;
            if (data.TryGetValue("style", out object style) && style is Dictionary<string, object> st && st.Count > 0) parsed.Style = st;
            reply = parsed;
            return true;
        }

        static Dictionary<string, object> TryDeserialize(string json)
        {
            try { return new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json); }
            catch (Exception) { return null; }
        }
    }
}
