using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text;

namespace CatCursor.Assistant
{
    static class Privacy
    {
        public const string ExcludedAppsFileName = "excluded-apps.txt";

        public static string ExcludedAppsPath(string assistantDir)
        {
            return Path.Combine(assistantDir ?? "", ExcludedAppsFileName);
        }

        public static bool TryValidateEndpoint(string rawUrl, out string normalizedBaseUrl, out string error)
        {
            normalizedBaseUrl = "";
            error = "";
            if (string.IsNullOrWhiteSpace(rawUrl))
            {
                error = "URL is empty";
                return false;
            }
            string value = rawUrl.Trim();
            Uri uri;
            if (!Uri.TryCreate(value, UriKind.Absolute, out uri))
            {
                error = "URL is not absolute";
                return false;
            }
            if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                error = "only http and https URLs are allowed";
                return false;
            }
            if (!string.IsNullOrEmpty(uri.UserInfo))
            {
                error = "credentials in URL are not allowed";
                return false;
            }
            string authority = ExtractAuthority(value);
            if (authority == null)
            {
                error = "URL authority is invalid";
                return false;
            }
            if (authority.IndexOf('@') >= 0)
            {
                error = "credentials in URL are not allowed";
                return false;
            }
            string host;
            if (authority[0] == '[')
            {
                int close = authority.IndexOf(']');
                if (close <= 0)
                {
                    error = "IPv6 host is invalid";
                    return false;
                }
                host = authority.Substring(0, close + 1);
                string rest = authority.Substring(close + 1);
                if (rest.Length > 0 && (rest[0] != ':' || !IsValidPort(rest.Substring(1))))
                {
                    error = "URL port is invalid";
                    return false;
                }
            }
            else
            {
                int colon = authority.LastIndexOf(':');
                if (colon >= 0)
                {
                    host = authority.Substring(0, colon);
                    if (!IsValidPort(authority.Substring(colon + 1)))
                    {
                        error = "URL port is invalid";
                        return false;
                    }
                }
                else host = authority;
            }
            bool isV4 = string.Equals(host, "127.0.0.1", StringComparison.Ordinal);
            bool isV6 = string.Equals(host, "[::1]", StringComparison.Ordinal);
            bool isLocalhost = string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase);
            if (!isV4 && !isV6 && !isLocalhost)
            {
                error = "only literal 127.0.0.1, [::1] or localhost is allowed";
                return false;
            }
            string parsedHost = uri.Host;
            bool parsedOk = (isV4 && string.Equals(parsedHost, "127.0.0.1", StringComparison.Ordinal))
                || (isV6 && (string.Equals(parsedHost, "[::1]", StringComparison.Ordinal) || string.Equals(parsedHost, "::1", StringComparison.Ordinal)))
                || (isLocalhost && string.Equals(parsedHost, "localhost", StringComparison.OrdinalIgnoreCase));
            if (!parsedOk)
            {
                error = "non-canonical loopback host is not allowed";
                return false;
            }
            var builder = new UriBuilder(uri);
            if (isLocalhost) builder.Host = "127.0.0.1";
            builder.UserName = "";
            builder.Password = "";
            normalizedBaseUrl = builder.Uri.AbsoluteUri.TrimEnd('/');
            return true;
        }

        static string ExtractAuthority(string absoluteUrl)
        {
            int scheme = absoluteUrl.IndexOf("://", StringComparison.Ordinal);
            if (scheme < 0) return null;
            int start = scheme + 3, end = absoluteUrl.Length;
            for (int i = start; i < absoluteUrl.Length; i++)
            {
                char c = absoluteUrl[i];
                if (c == '/' || c == '?' || c == '#' || c == '\\') { end = i; break; }
            }
            return end > start ? absoluteUrl.Substring(start, end - start) : null;
        }

        static bool IsValidPort(string text)
        {
            int port;
            return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out port) && port > 0 && port <= 65535;
        }

        public static string CompletionUrl(string rawUrl, out string error)
        {
            string baseUrl;
            if (!TryValidateEndpoint(rawUrl, out baseUrl, out error)) return null;
            return baseUrl + "/chat/completions";
        }

        internal static HttpClientHandler CreateHandler()
        {
            return new HttpClientHandler {
                UseProxy = false,
                AllowAutoRedirect = false,
                UseDefaultCredentials = false,
                Credentials = null,
                PreAuthenticate = false,
                UseCookies = false
            };
        }

        internal static HttpClient CreateHttpClient()
        {
            return new HttpClient(CreateHandler(), true) { Timeout = TimeSpan.FromSeconds(180) };
        }

        internal static bool SendJson(string rawUrl, string payloadJson, string apiKey, out int statusCode, out string responseBody, out string error)
        {
            statusCode = 0;
            responseBody = "";
            error = "";
            string endpoint = CompletionUrl(rawUrl, out error);
            if (endpoint == null) return false;
            try
            {
                using (HttpClient http = CreateHttpClient())
                {
                    if (!string.IsNullOrEmpty(apiKey)) http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", apiKey);
                    using (var content = new StringContent(payloadJson, Encoding.UTF8, "application/json"))
                    using (HttpResponseMessage response = http.PostAsync(endpoint, content).Result)
                    {
                        statusCode = (int)response.StatusCode;
                        responseBody = response.Content.ReadAsStringAsync().Result;
                        return true;
                    }
                }
            }
            catch (AggregateException e)
            {
                Exception inner = e.GetBaseException();
                error = inner.GetType().Name + ": " + inner.Message;
                return false;
            }
            catch (Exception e)
            {
                error = e.GetType().Name + ": " + e.Message;
                return false;
            }
        }

        public static string ChatDenialMessage(string reason)
        {
            string detail = string.IsNullOrWhiteSpace(reason) ? "endpoint is not allowed" : reason;
            return "Запрос к LLM заблокирован политикой приватности: разрешён только локальный LLM по адресу 127.0.0.1, [::1] или localhost без логина, пароля, прокси и редиректов (" + detail + ").";
        }

        public static string NormalizeAppName(string app)
        {
            if (string.IsNullOrWhiteSpace(app)) return "";
            string name = app.Trim().Trim('\uFEFF').Trim();
            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name.Substring(0, name.Length - 4);
            return name.Trim();
        }

        public static HashSet<string> LoadExcludedApps(string assistantDir)
        {
            var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(assistantDir)) return result;
            string path = ExcludedAppsPath(assistantDir);
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                using (var reader = new StreamReader(stream, Encoding.UTF8, true))
                {
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        string name = NormalizeAppName(line);
                        if (name.Length > 0) result.Add(name);
                    }
                }
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            catch (IOException) { result.Add("*"); }
            catch (UnauthorizedAccessException) { result.Add("*"); }
            return result;
        }

        public static bool IsExcludedApp(string app, ICollection<string> excludedApps)
        {
            if (excludedApps == null || excludedApps.Count == 0) return false;
            if (excludedApps.Contains("*")) return true;
            string name = NormalizeAppName(app);
            if (name.Length == 0) return false;
            if (excludedApps.Contains(name)) return true;
            foreach (string excluded in excludedApps)
            {
                if (string.Equals(name, NormalizeAppName(excluded), StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        public static bool IsExcludedWindow(ActiveWindowInfo window, ICollection<string> excludedApps)
        {
            if (window == null || excludedApps == null || excludedApps.Count == 0) return false;
            string app = NormalizeAppName(window.app);
            if (app.Length == 0) return !string.IsNullOrWhiteSpace(window.title);
            return IsExcludedApp(app, excludedApps);
        }

        public static ActiveWindowInfo RedactWindow(ActiveWindowInfo window, ICollection<string> excludedApps)
        {
            if (window == null) return null;
            return IsExcludedWindow(window, excludedApps) ? new ActiveWindowInfo() : window;
        }

        public static bool CanCaptureScreen(bool screenshotsEnabled, ICollection<string> excludedApps)
        {
            return screenshotsEnabled && (excludedApps == null || excludedApps.Count == 0);
        }

        public static string FilterExcludedMentions(string text, ICollection<string> excludedApps)
        {
            if (string.IsNullOrEmpty(text) || excludedApps == null || excludedApps.Count == 0) return text;
            if (excludedApps.Contains("*")) return "";
            var names = new List<string>();
            foreach (string excluded in excludedApps)
            {
                string name = NormalizeAppName(excluded);
                if (name.Length > 0) names.Add(name);
            }
            if (names.Count == 0) return text;
            var kept = new List<string>();
            foreach (string line in text.Split('\n'))
            {
                bool hit = false;
                foreach (string name in names)
                {
                    if (MentionsApp(line, name)) { hit = true; break; }
                }
                if (!hit) kept.Add(line);
            }
            return string.Join("\n", kept);
        }

        static bool MentionsApp(string line, string name)
        {
            int index = 0;
            while ((index = line.IndexOf(name, index, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                int end = index + name.Length;
                bool leftOk = index == 0 || !IsWordChar(line[index - 1]);
                bool rightOk = end >= line.Length || !IsWordChar(line[end]);
                if (leftOk && rightOk) return true;
                index = end;
            }
            return false;
        }

        static bool IsWordChar(char c)
        {
            return char.IsLetterOrDigit(c) || c == '_';
        }
    }
}
