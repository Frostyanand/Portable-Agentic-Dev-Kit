using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace PortableCloudRouter
{
    internal static class JsonHelper
    {
        public static JavaScriptSerializer NewSerializer()
        {
            return new JavaScriptSerializer { MaxJsonLength = 64 * 1024 * 1024 };
        }

        public static string Serialize(object obj)
        {
            return NewSerializer().Serialize(obj);
        }

        public static Dictionary<string, object> ParseDict(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            return NewSerializer().DeserializeObject(json) as Dictionary<string, object>;
        }

        public static object TryParseAny(string json)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(json)) return null;
                return NewSerializer().DeserializeObject(json);
            }
            catch { return null; }
        }

        public static string Str(Dictionary<string, object> d, string key, string def = "")
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return def;
            return Convert.ToString(d[key]);
        }

        public static int Int(Dictionary<string, object> d, string key, int def)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return def;
            int v;
            return int.TryParse(Convert.ToString(d[key]), out v) ? v : def;
        }

        public static bool Bool(Dictionary<string, object> d, string key, bool def)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return def;
            if (d[key] is bool) return (bool)d[key];
            bool b;
            return bool.TryParse(Convert.ToString(d[key]), out b) ? b : def;
        }

        public static Dictionary<string, object> Dict(Dictionary<string, object> d, string key)
        {
            if (d == null || !d.ContainsKey(key)) return null;
            return d[key] as Dictionary<string, object>;
        }

        public static object[] Arr(Dictionary<string, object> d, string key)
        {
            if (d == null || !d.ContainsKey(key)) return null;
            if (d[key] is object[]) return (object[])d[key];
            var al = d[key] as ArrayList;
            if (al != null) return al.ToArray();
            return null;
        }

        public static string Escape(string s)
        {
            if (s == null) return "";
            return s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t");
        }
    }

    internal sealed class ApiKeyEntry
    {
        public string Id = "";
        public string Label = "";
        public string Description = "";
        public string Provider = "openrouter";
        public string Dialect = "openai";
        public string BaseUrl = "";
        public string ApiKey = "";
        public string ApiVersion = "2024-10-21";
        public string CustomHeadersJson = "";

        public static ApiKeyEntry FromDict(Dictionary<string, object> d, int index)
        {
            var k = new ApiKeyEntry();
            k.Id = JsonHelper.Str(d, "id", "key-" + (index + 1));
            if (string.IsNullOrWhiteSpace(k.Id)) k.Id = "key-" + (index + 1);
            k.Provider = JsonHelper.Str(d, "provider", "custom-openai").Trim();
            k.Dialect = JsonHelper.Str(d, "dialect", "openai").Trim().ToLowerInvariant();
            k.BaseUrl = JsonHelper.Str(d, "base_url", "").Trim().TrimEnd('/');
            k.ApiKey = JsonHelper.Str(d, "api_key", "").Trim();
            k.Label = JsonHelper.Str(d, "label", "");
            if (string.IsNullOrWhiteSpace(k.Label)) k.Label = k.Provider + " #" + (index + 1);
            k.Description = JsonHelper.Str(d, "description", "").Trim();
            k.ApiVersion = JsonHelper.Str(d, "api_version", "2024-10-21").Trim();
            k.CustomHeadersJson = JsonHelper.Str(d, "custom_headers_json", "");
            return k;
        }

        public Dictionary<string, object> ToDict()
        {
            return new Dictionary<string, object>
            {
                { "id", Id },
                { "label", Label },
                { "description", Description },
                { "provider", Provider },
                { "dialect", Dialect },
                { "base_url", BaseUrl },
                { "api_key", ApiKey },
                { "api_version", ApiVersion },
                { "custom_headers_json", CustomHeadersJson }
            };
        }
    }

    internal sealed class SearchKeyEntry
    {
        public string Id = "";
        public string Provider = "tavily"; // tavily | exa | brave | serper | firecrawl
        public string Label = "";
        public string Description = "";
        public string ApiKey = "";
        public bool Enabled = true;

        public static SearchKeyEntry FromDict(Dictionary<string, object> d, int index)
        {
            var s = new SearchKeyEntry();
            s.Id = JsonHelper.Str(d, "id", "skey-" + (index + 1));
            if (string.IsNullOrWhiteSpace(s.Id)) s.Id = "skey-" + (index + 1);
            s.Provider = JsonHelper.Str(d, "provider", "tavily").Trim().ToLowerInvariant();
            s.Label = JsonHelper.Str(d, "label", "");
            if (string.IsNullOrWhiteSpace(s.Label)) s.Label = s.Provider + " #" + (index + 1);
            s.Description = JsonHelper.Str(d, "description", "").Trim();
            s.ApiKey = JsonHelper.Str(d, "api_key", "").Trim();
            s.Enabled = JsonHelper.Bool(d, "enabled", true);
            return s;
        }

        public Dictionary<string, object> ToDict()
        {
            return new Dictionary<string, object>
            {
                { "id", Id },
                { "provider", Provider },
                { "label", Label },
                { "description", Description },
                { "api_key", ApiKey },
                { "enabled", Enabled }
            };
        }
    }

    internal sealed class TierConfig
    {
        public string Id = "";
        public string KeyId = "";
        public string KeyLabel = "";
        public string Name = "";
        public string Provider = "openrouter";
        public string Dialect = "openai"; // openai | anthropic | gemini | azure-openai
        public string BaseUrl = "";
        public string ApiKey = "";
        public string Model = "";
        public string ApiVersion = "2024-10-21"; // azure-openai
        public bool Enabled = true;
        public int ContextLimit = 128000;
        public int OutputLimit = 16384;
        public bool ThinkingEnabled = false;
        public int ThinkingBudget = 8192;
        public string ReasoningEffort = ""; // low | medium | high | ""
        public bool UseMaxCompletionTokens = false;
        public string CustomHeadersJson = "";
        public string ExtraBodyJson = "";

        public static TierConfig FromDict(Dictionary<string, object> d, int index)
        {
            var t = new TierConfig();
            t.Id = JsonHelper.Str(d, "id", "tier-" + (index + 1));
            if (string.IsNullOrWhiteSpace(t.Id)) t.Id = "tier-" + (index + 1);
            t.KeyId = JsonHelper.Str(d, "key_id", "").Trim();
            t.KeyLabel = JsonHelper.Str(d, "key_label", "").Trim();
            t.Provider = JsonHelper.Str(d, "provider", "custom-openai").Trim();
            t.Dialect = JsonHelper.Str(d, "dialect", "openai").Trim().ToLowerInvariant();
            t.BaseUrl = JsonHelper.Str(d, "base_url", "").Trim().TrimEnd('/');
            t.ApiKey = JsonHelper.Str(d, "api_key", "").Trim();
            t.Model = JsonHelper.Str(d, "model", "").Trim();
            t.Name = JsonHelper.Str(d, "name", "");
            if (string.IsNullOrWhiteSpace(t.Name))
                t.Name = t.Model;
            t.ApiVersion = JsonHelper.Str(d, "api_version", "2024-10-21").Trim();
            t.Enabled = JsonHelper.Bool(d, "enabled", true);
            t.ContextLimit = Math.Max(4096, JsonHelper.Int(d, "context_limit", 128000));
            t.OutputLimit = Math.Max(1024, JsonHelper.Int(d, "output_limit", 16384));
            t.ThinkingEnabled = JsonHelper.Bool(d, "thinking_enabled", false);
            t.ThinkingBudget = Math.Max(1024, JsonHelper.Int(d, "thinking_budget", 8192));
            t.ReasoningEffort = JsonHelper.Str(d, "reasoning_effort", "").Trim();
            t.UseMaxCompletionTokens = JsonHelper.Bool(d, "use_max_completion_tokens", false);
            t.CustomHeadersJson = JsonHelper.Str(d, "custom_headers_json", "");
            t.ExtraBodyJson = JsonHelper.Str(d, "extra_body_json", "");
            return t;
        }

        public void ApplyKey(ApiKeyEntry k)
        {
            if (k == null) return;
            KeyId = k.Id;
            KeyLabel = k.Label;
            Provider = k.Provider;
            Dialect = k.Dialect;
            BaseUrl = k.BaseUrl;
            ApiKey = k.ApiKey;
            ApiVersion = k.ApiVersion;
            if (!string.IsNullOrWhiteSpace(k.CustomHeadersJson))
                CustomHeadersJson = k.CustomHeadersJson;
        }

        public Dictionary<string, object> ToDict()
        {
            return new Dictionary<string, object>
            {
                { "id", Id },
                { "key_id", KeyId },
                { "key_label", KeyLabel },
                { "name", Name },
                { "provider", Provider },
                { "dialect", Dialect },
                { "base_url", BaseUrl },
                { "api_key", ApiKey },
                { "model", Model },
                { "api_version", ApiVersion },
                { "enabled", Enabled },
                { "context_limit", ContextLimit },
                { "output_limit", OutputLimit },
                { "thinking_enabled", ThinkingEnabled },
                { "thinking_budget", ThinkingBudget },
                { "reasoning_effort", ReasoningEffort },
                { "use_max_completion_tokens", UseMaxCompletionTokens },
                { "custom_headers_json", CustomHeadersJson },
                { "extra_body_json", ExtraBodyJson }
            };
        }
    }

    internal sealed class TierHealthState
    {
        public DateTime CooldownUntilUtc = DateTime.MinValue;
        public int LastStatusCode = 0;
        public string LastError = "";
        public DateTime LastErrorUtc = DateTime.MinValue;
        public DateTime LastSuccessUtc = DateTime.MinValue;
        public long SuccessCount = 0;
        public long FailureCount = 0;
    }

    internal sealed class RouterConfig
    {
        public string RoutingMode = "waterfall"; // waterfall | pinned
        public string SelectedTierId = "";
        public bool FallbackFromPinned = true;
        public int CooldownRateLimitSec = 60;
        public int CooldownErrorSec = 25;
        public int CooldownAuthSec = 300;
        public int RequestTimeoutSec = 180;
        public Dictionary<string, string> SearchKeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public List<ApiKeyEntry> Keys = new List<ApiKeyEntry>();
        public List<SearchKeyEntry> SearchKeyList = new List<SearchKeyEntry>();
        public List<TierConfig> Tiers = new List<TierConfig>();

        public static RouterConfig CreateDefault()
        {
            var cfg = new RouterConfig();
            cfg.SearchKeys["tavily_api_key"] = "";
            cfg.SearchKeys["exa_api_key"] = "";
            cfg.SearchKeys["brave_api_key"] = "";
            cfg.SearchKeys["serper_api_key"] = "";
            cfg.SearchKeys["firecrawl_api_key"] = "";
            return cfg;
        }

        public static RouterConfig FromDict(Dictionary<string, object> d)
        {
            var cfg = CreateDefault();
            if (d == null) return cfg;
            cfg.RoutingMode = JsonHelper.Str(d, "routing_mode", "waterfall");
            cfg.SelectedTierId = JsonHelper.Str(d, "selected_tier_id", "");
            cfg.FallbackFromPinned = JsonHelper.Bool(d, "fallback_from_pinned", true);
            cfg.CooldownRateLimitSec = Math.Max(5, JsonHelper.Int(d, "cooldown_rate_limit_sec", 60));
            cfg.CooldownErrorSec = Math.Max(5, JsonHelper.Int(d, "cooldown_error_sec", 25));
            cfg.CooldownAuthSec = Math.Max(10, JsonHelper.Int(d, "cooldown_auth_sec", 300));
            cfg.RequestTimeoutSec = Math.Max(20, JsonHelper.Int(d, "request_timeout_sec", 180));

            var keyMap = new Dictionary<string, ApiKeyEntry>(StringComparer.OrdinalIgnoreCase);
            var keysArr = JsonHelper.Arr(d, "keys");
            if (keysArr != null)
            {
                for (int i = 0; i < keysArr.Length; i++)
                {
                    var kd = keysArr[i] as Dictionary<string, object>;
                    if (kd == null) continue;
                    var ke = ApiKeyEntry.FromDict(kd, i);
                    cfg.Keys.Add(ke);
                    keyMap[ke.Id] = ke;
                }
            }

            var sk = JsonHelper.Dict(d, "search");
            if (sk != null)
            {
                foreach (var kv in sk)
                {
                    cfg.SearchKeys[kv.Key] = kv.Value == null ? "" : Convert.ToString(kv.Value).Trim();
                }
            }

            var skArr = JsonHelper.Arr(d, "search_keys");
            if (skArr != null)
            {
                for (int i = 0; i < skArr.Length; i++)
                {
                    var sd = skArr[i] as Dictionary<string, object>;
                    if (sd != null) cfg.SearchKeyList.Add(SearchKeyEntry.FromDict(sd, i));
                }
            }
            else if (sk != null)
            {
                // Migrate legacy single search dict entries if search_keys is absent
                var map = new Dictionary<string, string>
                {
                    { "tavily_api_key", "tavily" },
                    { "exa_api_key", "exa" },
                    { "brave_api_key", "brave" },
                    { "serper_api_key", "serper" },
                    { "firecrawl_api_key", "firecrawl" }
                };
                foreach (var kv in map)
                {
                    string v = cfg.SearchKeys.ContainsKey(kv.Key) ? cfg.SearchKeys[kv.Key] : "";
                    if (!string.IsNullOrWhiteSpace(v))
                    {
                        cfg.SearchKeyList.Add(new SearchKeyEntry
                        {
                            Id = "skey-" + kv.Value,
                            Provider = kv.Value,
                            Label = kv.Value + " #1",
                            Description = "Migrated key",
                            ApiKey = v,
                            Enabled = true
                        });
                    }
                }
            }

            var arr = JsonHelper.Arr(d, "tiers");
            if (arr != null)
            {
                for (int i = 0; i < arr.Length; i++)
                {
                    var td = arr[i] as Dictionary<string, object>;
                    if (td == null) continue;
                    var t = TierConfig.FromDict(td, i);
                    if (!string.IsNullOrWhiteSpace(t.KeyId) && keyMap.ContainsKey(t.KeyId))
                    {
                        t.ApplyKey(keyMap[t.KeyId]);
                    }
                    else if (string.IsNullOrWhiteSpace(t.KeyId) && !string.IsNullOrWhiteSpace(t.BaseUrl))
                    {
                        // Auto-group legacy tiers into Keys if keys array wasn't present
                        ApiKeyEntry matchedKey = null;
                        foreach (var ek in cfg.Keys)
                        {
                            if (string.Equals(ek.BaseUrl, t.BaseUrl, StringComparison.OrdinalIgnoreCase) &&
                                string.Equals(ek.ApiKey, t.ApiKey, StringComparison.Ordinal) &&
                                string.Equals(ek.Dialect, t.Dialect, StringComparison.OrdinalIgnoreCase))
                            {
                                matchedKey = ek;
                                break;
                            }
                        }
                        if (matchedKey == null)
                        {
                            matchedKey = new ApiKeyEntry
                            {
                                Id = "key-" + (cfg.Keys.Count + 1),
                                Label = t.Provider + " Account " + (cfg.Keys.Count + 1),
                                Description = "Auto-grouped account",
                                Provider = t.Provider,
                                Dialect = t.Dialect,
                                BaseUrl = t.BaseUrl,
                                ApiKey = t.ApiKey,
                                ApiVersion = t.ApiVersion,
                                CustomHeadersJson = t.CustomHeadersJson
                            };
                            cfg.Keys.Add(matchedKey);
                            keyMap[matchedKey.Id] = matchedKey;
                        }
                        t.ApplyKey(matchedKey);
                    }
                    cfg.Tiers.Add(t);
                }
            }
            return cfg;
        }

        public Dictionary<string, object> ToDict()
        {
            var keysOut = new List<object>();
            foreach (var k in Keys) keysOut.Add(k.ToDict());
            var skOut = new List<object>();
            foreach (var s in SearchKeyList) skOut.Add(s.ToDict());
            var tiersList = new List<object>();
            foreach (var t in Tiers) tiersList.Add(t.ToDict());
            return new Dictionary<string, object>
            {
                { "routing_mode", RoutingMode },
                { "selected_tier_id", SelectedTierId },
                { "fallback_from_pinned", FallbackFromPinned },
                { "cooldown_rate_limit_sec", CooldownRateLimitSec },
                { "cooldown_error_sec", CooldownErrorSec },
                { "cooldown_auth_sec", CooldownAuthSec },
                { "request_timeout_sec", RequestTimeoutSec },
                { "keys", keysOut.ToArray() },
                { "search_keys", skOut.ToArray() },
                { "search", SearchKeys },
                { "tiers", tiersList.ToArray() }
            };
        }
    }

    internal static class Program
    {
        private static int _port = 11437;
        private static string _configPath = "";
        private static string _uiPath = "";
        private static string _logPath = "";

        private static readonly object _cfgLock = new object();
        private static readonly object _stateLock = new object();
        private static readonly object _logLock = new object();

        private static RouterConfig _config = RouterConfig.CreateDefault();
        private static readonly Dictionary<string, TierHealthState> _health = new Dictionary<string, TierHealthState>(StringComparer.OrdinalIgnoreCase);
        private static readonly List<Dictionary<string, object>> _recentEvents = new List<Dictionary<string, object>>();

        private static long _totalRequests = 0;
        private static long _totalFailovers = 0;
        private static string _lastActiveTierId = "";
        private static string _lastActiveTierName = "";

        static int Main(string[] args)
        {
            try
            {
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | (SecurityProtocolType)3072 | (SecurityProtocolType)12288;
            }
            catch
            {
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            }
            ServicePointManager.DefaultConnectionLimit = 128;
            ServicePointManager.Expect100Continue = false;

            string exeDir = Path.GetDirectoryName(typeof(Program).Assembly.Location) ?? Environment.CurrentDirectory;
            string kitRoot = Path.GetFullPath(Path.Combine(exeDir, "..", ".."));
            _configPath = Path.Combine(kitRoot, "agent", "config", "cloud_tiers.json");
            _uiPath = Path.Combine(kitRoot, "scripts", "ui", "cloud-config.html");
            _logPath = Path.Combine(kitRoot, "logs", "cloud_router.log");

            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--port" && i + 1 < args.Length) int.TryParse(args[++i], out _port);
                else if (args[i] == "--config" && i + 1 < args.Length) _configPath = Path.GetFullPath(args[++i]);
                else if (args[i] == "--ui" && i + 1 < args.Length) _uiPath = Path.GetFullPath(args[++i]);
                else if (args[i] == "--log" && i + 1 < args.Length) _logPath = Path.GetFullPath(args[++i]);
            }

            LoadConfigFromDisk();

            var listener = new HttpListener();
            listener.Prefixes.Add(string.Format("http://127.0.0.1:{0}/", _port));
            try
            {
                listener.Start();
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("Failed to bind CloudRouterProxy on 127.0.0.1:" + _port + ": " + ex.Message);
                return 1;
            }

            Log("CloudRouterProxy listening on http://127.0.0.1:" + _port + " (config=" + _configPath + ")");
            Console.WriteLine("CloudRouterProxy ready on http://127.0.0.1:" + _port);

            bool stopping = false;
            Console.CancelKeyPress += (s, e) => { e.Cancel = true; stopping = true; listener.Stop(); };

            while (!stopping)
            {
                try
                {
                    var ctx = listener.GetContext();
                    ThreadPool.QueueUserWorkItem(delegate { HandleHttp(ctx); });
                }
                catch (HttpListenerException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    Log("Accept error: " + ex.Message);
                }
            }
            return 0;
        }

        private static void Log(string msg)
        {
            if (string.IsNullOrWhiteSpace(_logPath)) return;
            lock (_logLock)
            {
                try
                {
                    string dir = Path.GetDirectoryName(_logPath);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                    File.AppendAllText(_logPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + msg + Environment.NewLine, new UTF8Encoding(false));
                }
                catch { }
            }
        }

        private static void RecordEvent(string kind, string tierId, string tierName, string detail, int statusCode = 0)
        {
            lock (_stateLock)
            {
                _recentEvents.Insert(0, new Dictionary<string, object>
                {
                    { "ts", DateTime.UtcNow.ToString("o") },
                    { "kind", kind },
                    { "tier_id", tierId ?? "" },
                    { "tier_name", tierName ?? "" },
                    { "status", statusCode },
                    { "detail", detail ?? "" }
                });
                if (_recentEvents.Count > 40) _recentEvents.RemoveAt(_recentEvents.Count - 1);
            }
        }

        private static void LoadConfigFromDisk()
        {
            lock (_cfgLock)
            {
                try
                {
                    string dir = Path.GetDirectoryName(_configPath);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                    if (!File.Exists(_configPath))
                    {
                        _config = RouterConfig.CreateDefault();
                        SaveConfigLocked(_config);
                        return;
                    }
                    string raw = File.ReadAllText(_configPath, Encoding.UTF8);
                    var parsed = JsonHelper.ParseDict(raw);
                    _config = RouterConfig.FromDict(parsed);
                }
                catch (Exception ex)
                {
                    Log("Failed loading config: " + ex.Message);
                    if (_config == null) _config = RouterConfig.CreateDefault();
                }
            }
        }

        private static void SaveConfigLocked(RouterConfig cfg)
        {
            string dir = Path.GetDirectoryName(_configPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
            string json = JsonHelper.Serialize(cfg.ToDict());
            string tmp = _configPath + ".tmp";
            File.WriteAllText(tmp, json, new UTF8Encoding(false));
            if (File.Exists(_configPath)) File.Delete(_configPath);
            File.Move(tmp, _configPath);
        }

        private static RouterConfig GetConfigSnapshot()
        {
            lock (_cfgLock)
            {
                return RouterConfig.FromDict(_config.ToDict());
            }
        }

        private static byte[] ReadBody(Stream s)
        {
            if (s == null) return new byte[0];
            using (var ms = new MemoryStream())
            {
                s.CopyTo(ms);
                return ms.ToArray();
            }
        }

        private static void WriteJson(HttpListenerResponse resp, int status, object payload)
        {
            try
            {
                resp.StatusCode = status;
                resp.ContentType = "application/json; charset=utf-8";
                resp.Headers["Cache-Control"] = "no-store";
                byte[] bytes = Encoding.UTF8.GetBytes(JsonHelper.Serialize(payload));
                resp.ContentLength64 = bytes.Length;
                resp.OutputStream.Write(bytes, 0, bytes.Length);
                resp.Close();
            }
            catch { }
        }

        private static void WriteHtml(HttpListenerResponse resp, int status, string html)
        {
            try
            {
                resp.StatusCode = status;
                resp.ContentType = "text/html; charset=utf-8";
                resp.Headers["Cache-Control"] = "no-store";
                byte[] bytes = Encoding.UTF8.GetBytes(html);
                resp.ContentLength64 = bytes.Length;
                resp.OutputStream.Write(bytes, 0, bytes.Length);
                resp.Close();
            }
            catch { }
        }

        private static void HandleHttp(HttpListenerContext ctx)
        {
            var req = ctx.Request;
            var resp = ctx.Response;
            try
            {
                string rawUrl = req.RawUrl ?? "/";
                string path = rawUrl;
                int qIdx = path.IndexOf('?');
                if (qIdx >= 0) path = path.Substring(0, qIdx);
                string method = req.HttpMethod.ToUpperInvariant();

                resp.Headers["Access-Control-Allow-Origin"] = "*";
                resp.Headers["Access-Control-Allow-Methods"] = "GET, POST, OPTIONS";
                resp.Headers["Access-Control-Allow-Headers"] = "Content-Type, Authorization";
                if (method == "OPTIONS")
                {
                    resp.StatusCode = 204;
                    resp.Close();
                    return;
                }

                if (method == "GET" && (path == "/" || path == "/index.html"))
                {
                    ServeUi(resp);
                    return;
                }
                if (method == "GET" && path == "/health")
                {
                    WriteJson(resp, 200, new Dictionary<string, object> { { "ok", true }, { "port", _port } });
                    return;
                }
                if (method == "GET" && path == "/api/presets")
                {
                    WriteJson(resp, 200, new Dictionary<string, object> { { "ok", true }, { "presets", GetProviderPresets() } });
                    return;
                }
                if (method == "GET" && path == "/api/config")
                {
                    LoadConfigFromDisk();
                    WriteJson(resp, 200, new Dictionary<string, object> { { "ok", true }, { "config_path", _configPath }, { "config", GetConfigSnapshot().ToDict() } });
                    return;
                }
                if (method == "POST" && path == "/api/config")
                {
                    byte[] body = ReadBody(req.InputStream);
                    var dict = JsonHelper.ParseDict(Encoding.UTF8.GetString(body));
                    if (dict == null)
                    {
                        WriteJson(resp, 400, new Dictionary<string, object> { { "ok", false }, { "error", "Invalid JSON body" } });
                        return;
                    }
                    var newCfg = RouterConfig.FromDict(dict);
                    lock (_cfgLock)
                    {
                        _config = newCfg;
                        SaveConfigLocked(_config);
                    }
                    Log("Configuration saved (" + newCfg.Tiers.Count + " tier(s), mode=" + newCfg.RoutingMode + ").");
                    RecordEvent("config", "", "", "Saved " + newCfg.Tiers.Count + " tier(s), routing=" + newCfg.RoutingMode);
                    WriteJson(resp, 200, new Dictionary<string, object> { { "ok", true }, { "config", newCfg.ToDict() } });
                    return;
                }
                if (method == "GET" && path == "/api/status")
                {
                    WriteJson(resp, 200, BuildStatusPayload());
                    return;
                }
                if (method == "POST" && path == "/api/reset-cooldowns")
                {
                    lock (_stateLock) { _health.Clear(); }
                    RecordEvent("cooldown_reset", "", "", "All tier cooldowns cleared manually.");
                    WriteJson(resp, 200, new Dictionary<string, object> { { "ok", true } });
                    return;
                }
                if (method == "POST" && path == "/api/test-tier")
                {
                    byte[] body = ReadBody(req.InputStream);
                    var dict = JsonHelper.ParseDict(Encoding.UTF8.GetString(body));
                    if (dict == null)
                    {
                        WriteJson(resp, 400, new Dictionary<string, object> { { "ok", false }, { "error", "Invalid JSON body" } });
                        return;
                    }
                    var tier = TierConfig.FromDict(dict, 0);
                    if (!string.IsNullOrWhiteSpace(tier.KeyId))
                    {
                        var snap = GetConfigSnapshot();
                        foreach (var k in snap.Keys)
                        {
                            if (string.Equals(k.Id, tier.KeyId, StringComparison.OrdinalIgnoreCase))
                            {
                                tier.ApplyKey(k);
                                break;
                            }
                        }
                    }
                    WriteJson(resp, 200, TestTierLive(tier));
                    return;
                }
                if (method == "POST" && path == "/api/test-search-key")
                {
                    byte[] body = ReadBody(req.InputStream);
                    var dict = JsonHelper.ParseDict(Encoding.UTF8.GetString(body));
                    if (dict == null)
                    {
                        WriteJson(resp, 400, new Dictionary<string, object> { { "ok", false }, { "error", "Invalid JSON body" } });
                        return;
                    }
                    var skEntry = SearchKeyEntry.FromDict(dict, 0);
                    WriteJson(resp, 200, TestSearchKeyLive(skEntry));
                    return;
                }
                if (method == "GET" && path == "/v1/models")
                {
                    HandleListModels(resp);
                    return;
                }
                if (method == "POST" && path == "/v1/chat/completions")
                {
                    byte[] body = ReadBody(req.InputStream);
                    HandleChatCompletions(resp, body);
                    return;
                }

                WriteJson(resp, 404, new Dictionary<string, object> { { "error", new Dictionary<string, object> { { "message", "Not found: " + path } } } });
            }
            catch (HttpListenerException) { }
            catch (Exception ex)
            {
                Log("HTTP error: " + ex);
                WriteJson(resp, 500, new Dictionary<string, object> { { "error", new Dictionary<string, object> { { "message", ex.Message } } } });
            }
        }

        private static void ServeUi(HttpListenerResponse resp)
        {
            if (File.Exists(_uiPath))
            {
                WriteHtml(resp, 200, File.ReadAllText(_uiPath, Encoding.UTF8));
                return;
            }
            WriteHtml(resp, 200, "<html><body style='background:#0d1117;color:#e6edf3;font-family:sans-serif;padding:32px'><h2>Cloud Router Proxy Running</h2><p>UI file not found at: " + WebUtility.HtmlEncode(_uiPath) + "</p></body></html>");
        }

        private static object[] GetProviderPresets()
        {
            return new object[]
            {
                Preset("openrouter", "OpenRouter (Multi-Model Aggregator)", "openai", "https://openrouter.ai/api/v1", "anthropic/claude-sonnet-4", 200000, 16384),
                Preset("anthropic", "Anthropic Claude (Official Messages API)", "anthropic", "https://api.anthropic.com", "claude-sonnet-4-20250514", 200000, 16384),
                Preset("gemini", "Google Gemini (Native v1beta API)", "gemini", "https://generativelanguage.googleapis.com", "gemini-2.5-pro", 1000000, 32768),
                Preset("gemini-openai", "Google Gemini (OpenAI-Compatible)", "openai", "https://generativelanguage.googleapis.com/v1beta/openai", "gemini-2.5-flash", 1000000, 32768),
                Preset("openai", "OpenAI (Official API)", "openai", "https://api.openai.com/v1", "gpt-4.1", 128000, 16384),
                Preset("deepseek", "DeepSeek API", "openai", "https://api.deepseek.com/v1", "deepseek-chat", 128000, 8192),
                Preset("groq", "Groq (Ultra-Fast Inference)", "openai", "https://api.groq.com/openai/v1", "llama-3.3-70b-versatile", 128000, 8192),
                Preset("together", "Together AI", "openai", "https://api.together.xyz/v1", "Qwen/Qwen3-Coder-480B-A35B-Instruct-FP8", 256000, 16384),
                Preset("fireworks", "Fireworks AI", "openai", "https://api.fireworks.ai/inference/v1", "accounts/fireworks/models/deepseek-v3p1", 128000, 16384),
                Preset("xai", "xAI (Grok)", "openai", "https://api.x.ai/v1", "grok-3", 131072, 16384),
                Preset("mistral", "Mistral AI (Codestral / Mistral)", "openai", "https://api.mistral.ai/v1", "codestral-latest", 256000, 16384),
                Preset("cerebras", "Cerebras Inference", "openai", "https://api.cerebras.ai/v1", "qwen-3-coder-480b", 128000, 16384),
                Preset("nvidia-nim", "NVIDIA NIM", "openai", "https://integrate.api.nvidia.com/v1", "qwen/qwen3-235b-a22b", 128000, 8192),
                Preset("siliconflow", "SiliconFlow", "openai", "https://api.siliconflow.cn/v1", "Qwen/Qwen2.5-Coder-32B-Instruct", 128000, 8192),
                Preset("perplexity", "Perplexity Sonar", "openai", "https://api.perplexity.ai", "sonar-pro", 128000, 8192),
                Preset("ollama-cloud", "Ollama Cloud / Remote Ollama", "openai", "https://ollama.com/v1", "qwen3-coder:480b-cloud", 128000, 16384),
                Preset("azure-openai", "Azure OpenAI Service", "azure-openai", "https://YOUR-RESOURCE.openai.azure.com", "gpt-4o", 128000, 16384),
                Preset("custom-openai", "Custom OpenAI-Compatible Endpoint", "openai", "http://127.0.0.1:8000/v1", "custom-model", 128000, 16384),
                Preset("custom-anthropic", "Custom Anthropic-Compatible Endpoint", "anthropic", "https://api.anthropic.com", "claude-sonnet-4-20250514", 200000, 16384),
                Preset("custom-gemini", "Custom Gemini-Compatible Endpoint", "gemini", "https://generativelanguage.googleapis.com", "gemini-2.5-pro", 1000000, 32768)
            };
        }

        private static Dictionary<string, object> Preset(string id, string label, string dialect, string baseUrl, string sampleModel, int ctx, int outLim)
        {
            return new Dictionary<string, object>
            {
                { "provider", id },
                { "label", label },
                { "dialect", dialect },
                { "base_url", baseUrl },
                { "sample_model", sampleModel },
                { "context_limit", ctx },
                { "output_limit", outLim }
            };
        }

        private static Dictionary<string, object> BuildStatusPayload()
        {
            var cfg = GetConfigSnapshot();
            var now = DateTime.UtcNow;
            var tierStatuses = new List<object>();
            lock (_stateLock)
            {
                foreach (var t in cfg.Tiers)
                {
                    TierHealthState st;
                    _health.TryGetValue(t.Id, out st);
                    double cooldownRem = (st != null && st.CooldownUntilUtc > now) ? Math.Ceiling((st.CooldownUntilUtc - now).TotalSeconds) : 0;
                    tierStatuses.Add(new Dictionary<string, object>
                    {
                        { "id", t.Id },
                        { "key_id", t.KeyId },
                        { "key_label", t.KeyLabel },
                        { "name", t.Name },
                        { "provider", t.Provider },
                        { "dialect", t.Dialect },
                        { "model", t.Model },
                        { "enabled", t.Enabled },
                        { "in_cooldown", cooldownRem > 0 },
                        { "cooldown_remaining_sec", cooldownRem },
                        { "last_status", st != null ? st.LastStatusCode : 0 },
                        { "last_error", st != null ? st.LastError : "" },
                        { "success_count", st != null ? st.SuccessCount : 0 },
                        { "failure_count", st != null ? st.FailureCount : 0 }
                    });
                }

                return new Dictionary<string, object>
                {
                    { "ok", true },
                    { "port", _port },
                    { "routing_mode", cfg.RoutingMode },
                    { "selected_tier_id", cfg.SelectedTierId },
                    { "total_requests", Interlocked.Read(ref _totalRequests) },
                    { "total_failovers", Interlocked.Read(ref _totalFailovers) },
                    { "last_active_tier_id", _lastActiveTierId },
                    { "last_active_tier_name", _lastActiveTierName },
                    { "tiers", tierStatuses.ToArray() },
                    { "events", _recentEvents.ToArray() }
                };
            }
        }

        private static void HandleListModels(HttpListenerResponse resp)
        {
            var cfg = GetConfigSnapshot();
            var data = new List<object>();
            data.Add(new Dictionary<string, object>
            {
                { "id", "auto/waterfall" },
                { "object", "model" },
                { "owned_by", "cloud-router" }
            });
            foreach (var t in cfg.Tiers)
            {
                if (!t.Enabled) continue;
                data.Add(new Dictionary<string, object>
                {
                    { "id", "tier/" + t.Id },
                    { "object", "model" },
                    { "owned_by", t.Provider }
                });
            }
            WriteJson(resp, 200, new Dictionary<string, object>
            {
                { "object", "list" },
                { "data", data.ToArray() }
            });
        }

        private static List<TierConfig> BuildCandidateQueue(RouterConfig cfg, string requestedModel)
        {
            var enabled = new List<TierConfig>();
            foreach (var t in cfg.Tiers)
            {
                if (t.Enabled && !string.IsNullOrWhiteSpace(t.Model) && !string.IsNullOrWhiteSpace(t.BaseUrl))
                    enabled.Add(t);
            }
            if (enabled.Count == 0) return enabled;

            string targetId = "";
            if (!string.IsNullOrWhiteSpace(requestedModel))
            {
                if (requestedModel.StartsWith("tier/", StringComparison.OrdinalIgnoreCase))
                    targetId = requestedModel.Substring(5);
                else if (!string.Equals(requestedModel, "auto/waterfall", StringComparison.OrdinalIgnoreCase) &&
                         !string.Equals(requestedModel, "waterfall", StringComparison.OrdinalIgnoreCase))
                    targetId = requestedModel;
            }
            if (string.IsNullOrWhiteSpace(targetId) && string.Equals(cfg.RoutingMode, "pinned", StringComparison.OrdinalIgnoreCase))
            {
                targetId = cfg.SelectedTierId;
            }

            var ordered = new List<TierConfig>();
            if (!string.IsNullOrWhiteSpace(targetId))
            {
                int foundIdx = -1;
                for (int i = 0; i < enabled.Count; i++)
                {
                    if (string.Equals(enabled[i].Id, targetId, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(enabled[i].Model, targetId, StringComparison.OrdinalIgnoreCase))
                    {
                        foundIdx = i;
                        break;
                    }
                }
                if (foundIdx >= 0)
                {
                    ordered.Add(enabled[foundIdx]);
                    if (cfg.FallbackFromPinned)
                    {
                        for (int i = foundIdx + 1; i < enabled.Count; i++) ordered.Add(enabled[i]);
                        for (int i = 0; i < foundIdx; i++) ordered.Add(enabled[i]);
                    }
                }
                else
                {
                    ordered.AddRange(enabled);
                }
            }
            else
            {
                ordered.AddRange(enabled);
            }

            var ready = new List<TierConfig>();
            var cooled = new List<KeyValuePair<DateTime, TierConfig>>();
            var now = DateTime.UtcNow;
            lock (_stateLock)
            {
                foreach (var t in ordered)
                {
                    TierHealthState st;
                    _health.TryGetValue(t.Id, out st);
                    if (st != null && st.CooldownUntilUtc > now)
                        cooled.Add(new KeyValuePair<DateTime, TierConfig>(st.CooldownUntilUtc, t));
                    else
                        ready.Add(t);
                }
            }
            cooled.Sort((a, b) => a.Key.CompareTo(b.Key));
            foreach (var kv in cooled) ready.Add(kv.Value);
            return ready;
        }

        private static void MarkTierSuccess(TierConfig tier)
        {
            lock (_stateLock)
            {
                TierHealthState st;
                if (!_health.TryGetValue(tier.Id, out st))
                {
                    st = new TierHealthState();
                    _health[tier.Id] = st;
                }
                st.CooldownUntilUtc = DateTime.MinValue;
                st.LastStatusCode = 200;
                st.LastError = "";
                st.LastSuccessUtc = DateTime.UtcNow;
                st.SuccessCount++;
                _lastActiveTierId = tier.Id;
                _lastActiveTierName = tier.Name;
            }
        }

        private static void MarkTierFailure(TierConfig tier, int statusCode, string errMsg, RouterConfig cfg)
        {
            int cooldownSec = cfg.CooldownErrorSec;
            if (statusCode == 429) cooldownSec = cfg.CooldownRateLimitSec;
            else if (statusCode == 401 || statusCode == 402 || statusCode == 403) cooldownSec = cfg.CooldownAuthSec;

            lock (_stateLock)
            {
                TierHealthState st;
                if (!_health.TryGetValue(tier.Id, out st))
                {
                    st = new TierHealthState();
                    _health[tier.Id] = st;
                }
                st.LastStatusCode = statusCode;
                st.LastError = errMsg ?? "";
                st.LastErrorUtc = DateTime.UtcNow;
                st.FailureCount++;
                st.CooldownUntilUtc = DateTime.UtcNow.AddSeconds(cooldownSec);
            }
        }

        private static void HandleChatCompletions(HttpListenerResponse resp, byte[] reqBytes)
        {
            Interlocked.Increment(ref _totalRequests);
            var cfg = GetConfigSnapshot();
            string reqText = Encoding.UTF8.GetString(reqBytes);
            var reqJson = JsonHelper.ParseDict(reqText);
            if (reqJson == null)
            {
                WriteJson(resp, 400, OpenAiError("Invalid JSON request body."));
                return;
            }

            string reqModel = JsonHelper.Str(reqJson, "model", "auto/waterfall");
            bool isStream = JsonHelper.Bool(reqJson, "stream", false);

            var candidates = BuildCandidateQueue(cfg, reqModel);
            if (candidates.Count == 0)
            {
                WriteJson(resp, 503, OpenAiError("No enabled cloud tiers configured. Open Cloud Config GUI (http://127.0.0.1:" + _port + "/) to add an API key & model."));
                return;
            }

            if (isStream)
            {
                HandleStreamingWaterfall(resp, reqJson, candidates, cfg, reqModel);
                return;
            }

            var errors = new List<string>();
            for (int i = 0; i < candidates.Count; i++)
            {
                var tier = candidates[i];
                if (i > 0)
                {
                    Interlocked.Increment(ref _totalFailovers);
                    RecordEvent("failover", tier.Id, tier.Name, "Waterfall falling back to tier #" + (i + 1) + " (" + tier.Name + ")");
                }

                int status = 0;
                string err = "";
                string respJsonStr = null;
                try
                {
                    bool ok = ExecuteNonStreamingTier(tier, reqJson, cfg.RequestTimeoutSec, reqModel, out status, out respJsonStr, out err);
                    if (ok && !string.IsNullOrEmpty(respJsonStr))
                    {
                        MarkTierSuccess(tier);
                        resp.StatusCode = 200;
                        resp.ContentType = "application/json; charset=utf-8";
                        byte[] outBytes = Encoding.UTF8.GetBytes(respJsonStr);
                        resp.ContentLength64 = outBytes.Length;
                        resp.OutputStream.Write(outBytes, 0, outBytes.Length);
                        resp.Close();
                        return;
                    }
                }
                catch (Exception ex)
                {
                    err = ex.Message;
                    if (status == 0) status = 502;
                }

                MarkTierFailure(tier, status, err, cfg);
                Log("Tier failed [" + tier.Name + "] HTTP " + status + ": " + err);
                RecordEvent("tier_error", tier.Id, tier.Name, err, status);
                errors.Add(tier.Name + " (HTTP " + status + "): " + err);
            }

            WriteJson(resp, 502, OpenAiError("All configured cloud tiers failed:\n- " + string.Join("\n- ", errors.ToArray())));
        }

        private static void HandleStreamingWaterfall(HttpListenerResponse resp, Dictionary<string, object> reqJson, List<TierConfig> candidates, RouterConfig cfg, string outModelName)
        {
            resp.StatusCode = 200;
            resp.ContentType = "text/event-stream; charset=utf-8";
            resp.SendChunked = true;
            resp.Headers["Cache-Control"] = "no-cache";

            var outLock = new object();
            bool committedToClient = false;
            bool finished = false;

            try
            {
                byte[] ping = Encoding.UTF8.GetBytes(": keepalive\n\n");
                resp.OutputStream.Write(ping, 0, ping.Length);
                resp.OutputStream.Flush();
            }
            catch { return; }

            var pingTimer = new Timer(delegate
            {
                if (finished || committedToClient) return;
                lock (outLock)
                {
                    if (finished || committedToClient) return;
                    try
                    {
                        byte[] ping = Encoding.UTF8.GetBytes(": keepalive\n\n");
                        resp.OutputStream.Write(ping, 0, ping.Length);
                        resp.OutputStream.Flush();
                    }
                    catch { }
                }
            }, null, 3000, 3000);

            var errors = new List<string>();
            try
            {
                for (int i = 0; i < candidates.Count; i++)
                {
                    var tier = candidates[i];
                    if (i > 0)
                    {
                        Interlocked.Increment(ref _totalFailovers);
                        RecordEvent("failover", tier.Id, tier.Name, "Waterfall falling back to tier #" + (i + 1) + " (" + tier.Name + ")");
                    }

                    int status = 0;
                    string err = "";
                    bool tierCompleted = ExecuteStreamingTier(tier, reqJson, cfg.RequestTimeoutSec, outModelName, delegate(string sseLine)
                    {
                        lock (outLock)
                        {
                            committedToClient = true;
                            byte[] b = Encoding.UTF8.GetBytes(sseLine);
                            resp.OutputStream.Write(b, 0, b.Length);
                            resp.OutputStream.Flush();
                        }
                    }, delegate { return committedToClient; }, out status, out err);

                    if (tierCompleted)
                    {
                        MarkTierSuccess(tier);
                        lock (outLock)
                        {
                            byte[] done = Encoding.UTF8.GetBytes("data: [DONE]\n\n");
                            resp.OutputStream.Write(done, 0, done.Length);
                            resp.OutputStream.Flush();
                        }
                        return;
                    }

                    MarkTierFailure(tier, status, err, cfg);
                    Log("Stream tier failed [" + tier.Name + "] HTTP " + status + " (committed=" + committedToClient + "): " + err);
                    RecordEvent("tier_error", tier.Id, tier.Name, err, status);
                    errors.Add(tier.Name + " (HTTP " + status + "): " + err);

                    if (committedToClient)
                    {
                        // Stream already started delivering tokens to OpenCode; emit error chunk cleanly and stop.
                        string errChunk = JsonHelper.Serialize(new Dictionary<string, object>
                        {
                            { "error", new Dictionary<string, object> { { "message", "Upstream stream interrupted on " + tier.Name + ": " + err } } }
                        });
                        lock (outLock)
                        {
                            byte[] b = Encoding.UTF8.GetBytes("data: " + errChunk + "\n\ndata: [DONE]\n\n");
                            resp.OutputStream.Write(b, 0, b.Length);
                            resp.OutputStream.Flush();
                        }
                        return;
                    }
                }

                string allErr = JsonHelper.Serialize(OpenAiError("All configured cloud tiers failed:\n- " + string.Join("\n- ", errors.ToArray())));
                lock (outLock)
                {
                    byte[] b = Encoding.UTF8.GetBytes("data: " + allErr + "\n\ndata: [DONE]\n\n");
                    resp.OutputStream.Write(b, 0, b.Length);
                    resp.OutputStream.Flush();
                }
            }
            catch (Exception ex)
            {
                Log("Streaming outer error: " + ex.Message);
            }
            finally
            {
                finished = true;
                pingTimer.Dispose();
                try { resp.Close(); } catch { }
            }
        }

        private static Dictionary<string, object> TestTierLive(TierConfig tier)
        {
            var sw = Stopwatch.StartNew();
            var probeReq = new Dictionary<string, object>
            {
                { "model", tier.Model },
                { "stream", false },
                { "max_tokens", 24 },
                { "temperature", 0.1 },
                { "messages", new object[] {
                    new Dictionary<string, object> { { "role", "user" }, { "content", "Reply with exactly: OK" } }
                }}
            };

            int status = 0;
            string respStr = null;
            string err = "";
            bool ok = false;
            try
            {
                ok = ExecuteNonStreamingTier(tier, probeReq, 30, tier.Model, out status, out respStr, out err);
            }
            catch (Exception ex)
            {
                err = ex.Message;
                if (status == 0) status = 502;
            }
            sw.Stop();

            string replyPreview = "";
            if (ok && !string.IsNullOrEmpty(respStr))
            {
                var doc = JsonHelper.ParseDict(respStr);
                var choices = doc != null ? JsonHelper.Arr(doc, "choices") : null;
                if (choices != null && choices.Length > 0)
                {
                    var ch = choices[0] as Dictionary<string, object>;
                    var msg = ch != null ? JsonHelper.Dict(ch, "message") : null;
                    if (msg != null) replyPreview = JsonHelper.Str(msg, "content", "");
                }
            }

            return new Dictionary<string, object>
            {
                { "ok", ok },
                { "status", status },
                { "latency_ms", sw.ElapsedMilliseconds },
                { "reply", replyPreview },
                { "error", err }
            };
        }

        private static Dictionary<string, object> TestSearchKeyLive(SearchKeyEntry sk)
        {
            var sw = Stopwatch.StartNew();
            int status = 0;
            string err = "";
            bool ok = false;
            string detail = "";
            try
            {
                string prov = (sk.Provider ?? "").ToLowerInvariant();
                HttpWebRequest req = null;
                byte[] body = null;

                if (prov == "tavily")
                {
                    req = (HttpWebRequest)WebRequest.Create("https://api.tavily.com/search");
                    req.Method = "POST";
                    req.ContentType = "application/json; charset=utf-8";
                    body = Encoding.UTF8.GetBytes(JsonHelper.Serialize(new Dictionary<string, object>
                    {
                        { "api_key", sk.ApiKey },
                        { "query", "test" },
                        { "max_results", 1 }
                    }));
                }
                else if (prov == "exa")
                {
                    req = (HttpWebRequest)WebRequest.Create("https://api.exa.ai/search");
                    req.Method = "POST";
                    req.ContentType = "application/json; charset=utf-8";
                    req.Headers["x-api-key"] = sk.ApiKey;
                    body = Encoding.UTF8.GetBytes(JsonHelper.Serialize(new Dictionary<string, object>
                    {
                        { "query", "test" },
                        { "numResults", 1 }
                    }));
                }
                else if (prov == "brave")
                {
                    req = (HttpWebRequest)WebRequest.Create("https://api.search.brave.com/res/v1/web/search?q=test&count=1");
                    req.Method = "GET";
                    req.Headers["X-Subscription-Token"] = sk.ApiKey;
                    req.Accept = "application/json";
                }
                else if (prov == "serper")
                {
                    req = (HttpWebRequest)WebRequest.Create("https://google.serper.dev/search");
                    req.Method = "POST";
                    req.ContentType = "application/json; charset=utf-8";
                    req.Headers["X-API-KEY"] = sk.ApiKey;
                    body = Encoding.UTF8.GetBytes("{\"q\":\"test\",\"num\":1}");
                }
                else if (prov == "firecrawl")
                {
                    req = (HttpWebRequest)WebRequest.Create("https://api.firecrawl.dev/v1/scrape");
                    req.Method = "POST";
                    req.ContentType = "application/json; charset=utf-8";
                    req.Headers["Authorization"] = "Bearer " + sk.ApiKey;
                    body = Encoding.UTF8.GetBytes("{\"url\":\"https://example.com\",\"formats\":[\"markdown\"]}");
                }
                else
                {
                    throw new ArgumentException("Unsupported search provider: " + sk.Provider);
                }

                req.Timeout = 15000;
                req.Proxy = null;
                if (body != null)
                {
                    req.ContentLength = body.Length;
                    using (var s = req.GetRequestStream()) s.Write(body, 0, body.Length);
                }
                try
                {
                    using (var resp = (HttpWebResponse)req.GetResponse())
                    using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    {
                        status = (int)resp.StatusCode;
                        string raw = sr.ReadToEnd();
                        ok = (status >= 200 && status < 300);
                        detail = ok ? "Key verified" : raw;
                    }
                }
                catch (WebException wex)
                {
                    ReadWebException(wex, out status, out err);
                }
            }
            catch (Exception ex)
            {
                err = ex.Message;
                if (status == 0) status = 502;
            }
            sw.Stop();
            return new Dictionary<string, object>
            {
                { "ok", ok },
                { "status", status },
                { "latency_ms", sw.ElapsedMilliseconds },
                { "detail", detail },
                { "error", err }
            };
        }

        // ==================== DIALECT EXECUTION DISPATCH ====================

        private static bool ExecuteNonStreamingTier(TierConfig tier, Dictionary<string, object> oaiReq, int timeoutSec, string outModelName, out int status, out string outJson, out string err)
        {
            status = 0;
            outJson = null;
            err = "";

            if (tier.Dialect == "anthropic")
                return ExecuteAnthropicNonStream(tier, oaiReq, timeoutSec, outModelName, out status, out outJson, out err);
            if (tier.Dialect == "gemini")
                return ExecuteGeminiNonStream(tier, oaiReq, timeoutSec, outModelName, out status, out outJson, out err);
            return ExecuteOpenAiNonStream(tier, oaiReq, timeoutSec, outModelName, out status, out outJson, out err);
        }

        private static bool ExecuteStreamingTier(TierConfig tier, Dictionary<string, object> oaiReq, int timeoutSec, string outModelName, Action<string> emitSse, Func<bool> hasCommitted, out int status, out string err)
        {
            status = 0;
            err = "";

            if (tier.Dialect == "anthropic")
                return ExecuteAnthropicStream(tier, oaiReq, timeoutSec, outModelName, emitSse, hasCommitted, out status, out err);
            if (tier.Dialect == "gemini")
                return ExecuteGeminiStream(tier, oaiReq, timeoutSec, outModelName, emitSse, hasCommitted, out status, out err);
            return ExecuteOpenAiStream(tier, oaiReq, timeoutSec, outModelName, emitSse, hasCommitted, out status, out err);
        }

        private static HttpWebRequest BuildHttpRequest(string url, string method, TierConfig tier, byte[] bodyBytes, int timeoutSec)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = method;
            req.Timeout = timeoutSec * 1000;
            req.ReadWriteTimeout = timeoutSec * 1000;
            req.KeepAlive = true;
            req.Proxy = null;
            req.ContentType = "application/json; charset=utf-8";
            req.Accept = "application/json, text/event-stream";

            if (tier.Dialect == "anthropic")
            {
                if (!string.IsNullOrWhiteSpace(tier.ApiKey))
                    req.Headers["x-api-key"] = tier.ApiKey;
                req.Headers["anthropic-version"] = "2023-06-01";
            }
            else if (tier.Dialect != "gemini")
            {
                ApplyOpenAiAuth(req, tier);
            }

            if (!string.IsNullOrWhiteSpace(tier.CustomHeadersJson))
            {
                var hdrs = JsonHelper.ParseDict(tier.CustomHeadersJson);
                if (hdrs != null)
                {
                    foreach (var kv in hdrs)
                    {
                        try { req.Headers[kv.Key] = Convert.ToString(kv.Value); } catch { }
                    }
                }
            }

            if (bodyBytes != null)
            {
                req.ContentLength = bodyBytes.Length;
                using (var s = req.GetRequestStream()) s.Write(bodyBytes, 0, bodyBytes.Length);
            }
            return req;
        }

        private static void ReadWebException(WebException wex, out int status, out string err)
        {
            if (wex.Response is HttpWebResponse)
            {
                using (var r = (HttpWebResponse)wex.Response)
                using (var sr = new StreamReader(r.GetResponseStream(), Encoding.UTF8))
                {
                    status = (int)r.StatusCode;
                    string txt = sr.ReadToEnd();
                    if (txt.Length > 1200) txt = txt.Substring(0, 1200);
                    err = txt;
                    return;
                }
            }
            status = 502;
            err = wex.Message;
        }

        // ==================== OPENAI / AZURE-OPENAI DIALECT ====================

        private static string ResolveOpenAiUrl(TierConfig tier)
        {
            string b = (tier.BaseUrl ?? "").TrimEnd('/');
            if (tier.Dialect == "azure-openai")
            {
                string ver = string.IsNullOrWhiteSpace(tier.ApiVersion) ? "2024-10-21" : tier.ApiVersion;
                if (b.IndexOf("/chat/completions", StringComparison.OrdinalIgnoreCase) >= 0) return b;
                return b + "/openai/deployments/" + Uri.EscapeDataString(tier.Model) + "/chat/completions?api-version=" + Uri.EscapeDataString(ver);
            }
            if (b.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)) return b;
            return b + "/chat/completions";
        }

        private static Dictionary<string, object> BuildOpenAiPayload(TierConfig tier, Dictionary<string, object> src, bool stream)
        {
            var body = new Dictionary<string, object>();
            foreach (var kv in src) body[kv.Key] = kv.Value;

            body["model"] = tier.Model;
            body["stream"] = stream;
            if (stream && !body.ContainsKey("stream_options"))
            {
                body["stream_options"] = new Dictionary<string, object> { { "include_usage", true } };
            }

            if (tier.UseMaxCompletionTokens)
            {
                if (body.ContainsKey("max_tokens") && !body.ContainsKey("max_completion_tokens"))
                    body["max_completion_tokens"] = body["max_tokens"];
                body.Remove("max_tokens");
            }

            if (!string.IsNullOrWhiteSpace(tier.ReasoningEffort) && !body.ContainsKey("reasoning_effort"))
            {
                body["reasoning_effort"] = tier.ReasoningEffort;
            }

            if (!string.IsNullOrWhiteSpace(tier.ExtraBodyJson))
            {
                var extra = JsonHelper.ParseDict(tier.ExtraBodyJson);
                if (extra != null)
                {
                    foreach (var kv in extra) body[kv.Key] = kv.Value;
                }
            }
            return body;
        }

        private static void ApplyOpenAiAuth(HttpWebRequest req, TierConfig tier)
        {
            if (tier.Dialect == "azure-openai")
            {
                if (!string.IsNullOrWhiteSpace(tier.ApiKey))
                    req.Headers["api-key"] = tier.ApiKey;
            }
            else
            {
                if (!string.IsNullOrWhiteSpace(tier.ApiKey))
                    req.Headers["Authorization"] = "Bearer " + tier.ApiKey;
                if (tier.Provider.Equals("openrouter", StringComparison.OrdinalIgnoreCase))
                {
                    if (string.IsNullOrEmpty(req.Headers["HTTP-Referer"]))
                        req.Headers["HTTP-Referer"] = "http://localhost";
                    if (string.IsNullOrEmpty(req.Headers["X-Title"]))
                        req.Headers["X-Title"] = "Portable-Agentic-Dev-Kit";
                }
            }
        }

        private static bool ExecuteOpenAiNonStream(TierConfig tier, Dictionary<string, object> oaiReq, int timeoutSec, string outModelName, out int status, out string outJson, out string err)
        {
            status = 0; outJson = null; err = "";
            string url = ResolveOpenAiUrl(tier);
            byte[] payload = Encoding.UTF8.GetBytes(JsonHelper.Serialize(BuildOpenAiPayload(tier, oaiReq, false)));
            var req = BuildHttpRequest(url, "POST", tier, payload, timeoutSec);

            HttpWebResponse resp = null;
            try { resp = (HttpWebResponse)req.GetResponse(); }
            catch (WebException wex) { ReadWebException(wex, out status, out err); return false; }

            using (resp)
            using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
            {
                status = (int)resp.StatusCode;
                string raw = sr.ReadToEnd();
                if (status < 200 || status >= 300) { err = raw; return false; }
                var doc = JsonHelper.ParseDict(raw);
                if (doc == null || doc.ContainsKey("error"))
                {
                    err = raw;
                    if (status == 200) status = 502;
                    return false;
                }
                doc["model"] = outModelName;
                outJson = JsonHelper.Serialize(doc);
                return true;
            }
        }

        private static bool ExecuteOpenAiStream(TierConfig tier, Dictionary<string, object> oaiReq, int timeoutSec, string outModelName, Action<string> emitSse, Func<bool> hasCommitted, out int status, out string err)
        {
            status = 0; err = "";
            string url = ResolveOpenAiUrl(tier);
            byte[] payload = Encoding.UTF8.GetBytes(JsonHelper.Serialize(BuildOpenAiPayload(tier, oaiReq, true)));
            var req = BuildHttpRequest(url, "POST", tier, payload, timeoutSec);

            HttpWebResponse resp = null;
            try { resp = (HttpWebResponse)req.GetResponse(); }
            catch (WebException wex) { ReadWebException(wex, out status, out err); return false; }

            using (resp)
            using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
            {
                status = (int)resp.StatusCode;
                if (status < 200 || status >= 300)
                {
                    err = sr.ReadToEnd();
                    return false;
                }

                string line;
                bool sawAnyData = false;
                while ((line = sr.ReadLine()) != null)
                {
                    if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
                    string data = line.Substring(5).Trim();
                    if (data == "[DONE]") break;
                    if (string.IsNullOrEmpty(data)) continue;

                    var chunk = JsonHelper.ParseDict(data);
                    if (chunk == null) continue;
                    if (chunk.ContainsKey("error") && chunk["error"] != null)
                    {
                        err = JsonHelper.Serialize(chunk["error"]);
                        if (status == 200) status = 502;
                        return false;
                    }
                    chunk["model"] = outModelName;
                    sawAnyData = true;
                    emitSse("data: " + JsonHelper.Serialize(chunk) + "\n\n");
                }

                if (!sawAnyData && !hasCommitted())
                {
                    status = 502;
                    err = "Upstream closed stream without sending any chunks.";
                    return false;
                }
                return true;
            }
        }

        // ==================== ANTHROPIC MESSAGES DIALECT ====================

        private static string ResolveAnthropicUrl(TierConfig tier)
        {
            string b = (tier.BaseUrl ?? "https://api.anthropic.com").TrimEnd('/');
            if (b.EndsWith("/v1/messages", StringComparison.OrdinalIgnoreCase)) return b;
            if (b.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)) return b + "/messages";
            return b + "/v1/messages";
        }

        private static Dictionary<string, object> BuildAnthropicPayload(TierConfig tier, Dictionary<string, object> oaiReq, bool stream)
        {
            var systemBlocks = new List<Dictionary<string, object>>();
            var antMessages = new List<Dictionary<string, object>>();

            var msgs = JsonHelper.Arr(oaiReq, "messages");
            if (msgs != null)
            {
                foreach (var mObj in msgs)
                {
                    var m = mObj as Dictionary<string, object>;
                    if (m == null) continue;
                    string role = JsonHelper.Str(m, "role", "user").ToLowerInvariant();
                    string textContent = ExtractTextContent(m.ContainsKey("content") ? m["content"] : null);

                    if (role == "system" || role == "developer")
                    {
                        if (!string.IsNullOrEmpty(textContent))
                            systemBlocks.Add(new Dictionary<string, object> { { "type", "text" }, { "text", textContent } });
                        continue;
                    }

                    if (role == "tool")
                    {
                        string toolCallId = JsonHelper.Str(m, "tool_call_id", "call_0");
                        var resultBlock = new Dictionary<string, object>
                        {
                            { "type", "tool_result" },
                            { "tool_use_id", toolCallId },
                            { "content", textContent ?? "" }
                        };
                        AppendAnthropicMessage(antMessages, "user", resultBlock);
                        continue;
                    }

                    if (role == "assistant")
                    {
                        var blocks = new List<object>();
                        if (!string.IsNullOrEmpty(textContent))
                            blocks.Add(new Dictionary<string, object> { { "type", "text" }, { "text", textContent } });

                        var tcs = JsonHelper.Arr(m, "tool_calls");
                        if (tcs != null)
                        {
                            foreach (var tcObj in tcs)
                            {
                                var tc = tcObj as Dictionary<string, object>;
                                var fn = tc != null ? JsonHelper.Dict(tc, "function") : null;
                                if (fn == null) continue;
                                string tcId = JsonHelper.Str(tc, "id", "call_" + Guid.NewGuid().ToString("N").Substring(0, 8));
                                string fnName = JsonHelper.Str(fn, "name", "");
                                string argStr = JsonHelper.Str(fn, "arguments", "{}");
                                var inputObj = JsonHelper.TryParseAny(argStr) as Dictionary<string, object>;
                                if (inputObj == null) inputObj = new Dictionary<string, object>();
                                blocks.Add(new Dictionary<string, object>
                                {
                                    { "type", "tool_use" },
                                    { "id", tcId },
                                    { "name", fnName },
                                    { "input", inputObj }
                                });
                            }
                        }
                        if (blocks.Count == 0) blocks.Add(new Dictionary<string, object> { { "type", "text" }, { "text", "" } });
                        AppendAnthropicBlocks(antMessages, "assistant", blocks);
                        continue;
                    }

                    // user
                    var uBlocks = ExtractAnthropicUserBlocks(m.ContainsKey("content") ? m["content"] : null);
                    AppendAnthropicBlocks(antMessages, "user", uBlocks);
                }
            }

            if (systemBlocks.Count > 0)
            {
                systemBlocks[systemBlocks.Count - 1]["cache_control"] = new Dictionary<string, object> { { "type", "ephemeral" } };
            }

            int reqMax = JsonHelper.Int(oaiReq, "max_tokens", 0);
            if (reqMax <= 0) reqMax = JsonHelper.Int(oaiReq, "max_completion_tokens", 0);
            int maxTokens = reqMax > 0 ? Math.Min(reqMax, tier.OutputLimit) : Math.Min(16384, tier.OutputLimit);

            var payload = new Dictionary<string, object>
            {
                { "model", tier.Model },
                { "max_tokens", maxTokens },
                { "stream", stream },
                { "messages", antMessages.ToArray() }
            };
            if (systemBlocks.Count > 0) payload["system"] = systemBlocks.ToArray();

            if (tier.ThinkingEnabled)
            {
                int budget = Math.Min(tier.ThinkingBudget, Math.Max(1024, maxTokens - 1024));
                if (maxTokens <= 2048) maxTokens = Math.Max(4096, budget + 2048);
                payload["max_tokens"] = maxTokens;
                payload["thinking"] = new Dictionary<string, object> { { "type", "enabled" }, { "budget_tokens", budget } };
                payload["temperature"] = 1.0;
            }
            else if (oaiReq.ContainsKey("temperature") && oaiReq["temperature"] != null)
            {
                payload["temperature"] = oaiReq["temperature"];
            }

            var oaiTools = JsonHelper.Arr(oaiReq, "tools");
            if (oaiTools != null && oaiTools.Length > 0)
            {
                var antTools = new List<Dictionary<string, object>>();
                foreach (var tObj in oaiTools)
                {
                    var td = tObj as Dictionary<string, object>;
                    var fn = td != null ? JsonHelper.Dict(td, "function") : null;
                    if (fn == null) continue;
                    var schema = JsonHelper.Dict(fn, "parameters") ?? new Dictionary<string, object> { { "type", "object" }, { "properties", new Dictionary<string, object>() } };
                    antTools.Add(new Dictionary<string, object>
                    {
                        { "name", JsonHelper.Str(fn, "name", "") },
                        { "description", JsonHelper.Str(fn, "description", "") },
                        { "input_schema", schema }
                    });
                }
                if (antTools.Count > 0)
                {
                    antTools[antTools.Count - 1]["cache_control"] = new Dictionary<string, object> { { "type", "ephemeral" } };
                    payload["tools"] = antTools.ToArray();
                }
            }

            return payload;
        }

        private static void AppendAnthropicMessage(List<Dictionary<string, object>> list, string role, Dictionary<string, object> block)
        {
            AppendAnthropicBlocks(list, role, new List<object> { block });
        }

        private static void AppendAnthropicBlocks(List<Dictionary<string, object>> list, string role, List<object> blocks)
        {
            if (blocks.Count == 0) return;
            if (list.Count > 0 && string.Equals(JsonHelper.Str(list[list.Count - 1], "role", ""), role, StringComparison.OrdinalIgnoreCase))
            {
                var existing = new List<object>((object[])list[list.Count - 1]["content"]);
                existing.AddRange(blocks);
                list[list.Count - 1]["content"] = existing.ToArray();
            }
            else
            {
                list.Add(new Dictionary<string, object>
                {
                    { "role", role },
                    { "content", blocks.ToArray() }
                });
            }
        }

        private static List<object> ExtractAnthropicUserBlocks(object contentObj)
        {
            var list = new List<object>();
            if (contentObj is string)
            {
                list.Add(new Dictionary<string, object> { { "type", "text" }, { "text", (string)contentObj } });
                return list;
            }
            var arr = contentObj as object[];
            if (arr == null && contentObj is ArrayList) arr = ((ArrayList)contentObj).ToArray();
            if (arr != null)
            {
                foreach (var p in arr)
                {
                    var pd = p as Dictionary<string, object>;
                    if (pd == null) continue;
                    string pt = JsonHelper.Str(pd, "type", "text");
                    if (pt == "text")
                        list.Add(new Dictionary<string, object> { { "type", "text" }, { "text", JsonHelper.Str(pd, "text", "") } });
                }
            }
            if (list.Count == 0)
                list.Add(new Dictionary<string, object> { { "type", "text" }, { "text", ExtractTextContent(contentObj) } });
            return list;
        }

        private static bool ExecuteAnthropicNonStream(TierConfig tier, Dictionary<string, object> oaiReq, int timeoutSec, string outModelName, out int status, out string outJson, out string err)
        {
            status = 0; outJson = null; err = "";
            string url = ResolveAnthropicUrl(tier);
            byte[] payload = Encoding.UTF8.GetBytes(JsonHelper.Serialize(BuildAnthropicPayload(tier, oaiReq, false)));
            var req = BuildHttpRequest(url, "POST", tier, payload, timeoutSec);

            HttpWebResponse resp = null;
            try { resp = (HttpWebResponse)req.GetResponse(); }
            catch (WebException wex) { ReadWebException(wex, out status, out err); return false; }

            using (resp)
            using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
            {
                status = (int)resp.StatusCode;
                string raw = sr.ReadToEnd();
                if (status < 200 || status >= 300) { err = raw; return false; }
                var doc = JsonHelper.ParseDict(raw);
                if (doc == null || string.Equals(JsonHelper.Str(doc, "type", ""), "error", StringComparison.OrdinalIgnoreCase))
                {
                    err = raw; status = 502; return false;
                }

                var textSb = new StringBuilder();
                var thinkSb = new StringBuilder();
                var toolCalls = new List<object>();
                var blocks = JsonHelper.Arr(doc, "content");
                if (blocks != null)
                {
                    foreach (var bObj in blocks)
                    {
                        var b = bObj as Dictionary<string, object>;
                        if (b == null) continue;
                        string bt = JsonHelper.Str(b, "type", "");
                        if (bt == "text") textSb.Append(JsonHelper.Str(b, "text", ""));
                        else if (bt == "thinking") thinkSb.Append(JsonHelper.Str(b, "thinking", ""));
                        else if (bt == "tool_use")
                        {
                            toolCalls.Add(new Dictionary<string, object>
                            {
                                { "id", JsonHelper.Str(b, "id", "") },
                                { "type", "function" },
                                { "function", new Dictionary<string, object>
                                {
                                    { "name", JsonHelper.Str(b, "name", "") },
                                    { "arguments", JsonHelper.Serialize(b.ContainsKey("input") ? b["input"] : new Dictionary<string, object>()) }
                                }}
                            });
                        }
                    }
                }

                string stopReason = JsonHelper.Str(doc, "stop_reason", "end_turn");
                string finishReason = toolCalls.Count > 0 ? "tool_calls" : (stopReason == "max_tokens" ? "length" : "stop");

                var msg = new Dictionary<string, object>
                {
                    { "role", "assistant" },
                    { "content", textSb.Length > 0 ? (object)textSb.ToString() : null }
                };
                if (thinkSb.Length > 0) msg["reasoning_content"] = thinkSb.ToString();
                if (toolCalls.Count > 0) msg["tool_calls"] = toolCalls.ToArray();

                var oaiDoc = new Dictionary<string, object>
                {
                    { "id", JsonHelper.Str(doc, "id", "msg_" + Guid.NewGuid().ToString("N").Substring(0, 8)) },
                    { "object", "chat.completion" },
                    { "created", UnixNow() },
                    { "model", outModelName },
                    { "choices", new object[] {
                        new Dictionary<string, object>
                        {
                            { "index", 0 },
                            { "message", msg },
                            { "finish_reason", finishReason }
                        }
                    }}
                };
                outJson = JsonHelper.Serialize(oaiDoc);
                return true;
            }
        }

        private static bool ExecuteAnthropicStream(TierConfig tier, Dictionary<string, object> oaiReq, int timeoutSec, string outModelName, Action<string> emitSse, Func<bool> hasCommitted, out int status, out string err)
        {
            status = 0; err = "";
            string url = ResolveAnthropicUrl(tier);
            byte[] payload = Encoding.UTF8.GetBytes(JsonHelper.Serialize(BuildAnthropicPayload(tier, oaiReq, true)));
            var req = BuildHttpRequest(url, "POST", tier, payload, timeoutSec);

            HttpWebResponse resp = null;
            try { resp = (HttpWebResponse)req.GetResponse(); }
            catch (WebException wex) { ReadWebException(wex, out status, out err); return false; }

            using (resp)
            using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
            {
                status = (int)resp.StatusCode;
                if (status < 200 || status >= 300) { err = sr.ReadToEnd(); return false; }

                string chatId = "chatcmpl-" + Guid.NewGuid().ToString("N").Substring(0, 8);
                long created = UnixNow();
                bool sentRole = false;
                bool sawToolUse = false;
                int toolIdxCounter = 0;
                var blockToToolIdx = new Dictionary<int, int>();
                string finishReason = "stop";
                string curEvent = "";

                string line;
                while ((line = sr.ReadLine()) != null)
                {
                    if (line.StartsWith("event:", StringComparison.Ordinal))
                    {
                        curEvent = line.Substring(6).Trim();
                        continue;
                    }
                    if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
                    string data = line.Substring(5).Trim();
                    if (string.IsNullOrEmpty(data)) continue;

                    var ev = JsonHelper.ParseDict(data);
                    if (ev == null) continue;
                    string evType = JsonHelper.Str(ev, "type", curEvent);

                    if (evType == "error")
                    {
                        err = JsonHelper.Serialize(ev.ContainsKey("error") ? ev["error"] : ev);
                        if (status == 200) status = 502;
                        return false;
                    }
                    if (evType == "message_start")
                    {
                        var m = JsonHelper.Dict(ev, "message");
                        if (m != null && !string.IsNullOrEmpty(JsonHelper.Str(m, "id"))) chatId = JsonHelper.Str(m, "id");
                        EmitOpenAiDelta(emitSse, chatId, created, outModelName, ref sentRole, null, null, null, null, null);
                    }
                    else if (evType == "content_block_start")
                    {
                        int idx = JsonHelper.Int(ev, "index", 0);
                        var cb = JsonHelper.Dict(ev, "content_block");
                        string cbt = cb != null ? JsonHelper.Str(cb, "type", "") : "";
                        if (cbt == "tool_use")
                        {
                            sawToolUse = true;
                            int tIdx = toolIdxCounter++;
                            blockToToolIdx[idx] = tIdx;
                            var tcArr = new object[]
                            {
                                new Dictionary<string, object>
                                {
                                    { "index", tIdx },
                                    { "id", JsonHelper.Str(cb, "id", "call_" + tIdx) },
                                    { "type", "function" },
                                    { "function", new Dictionary<string, object>
                                    {
                                        { "name", JsonHelper.Str(cb, "name", "") },
                                        { "arguments", "" }
                                    }}
                                }
                            };
                            EmitOpenAiDelta(emitSse, chatId, created, outModelName, ref sentRole, null, null, tcArr, null, null);
                        }
                    }
                    else if (evType == "content_block_delta")
                    {
                        int idx = JsonHelper.Int(ev, "index", 0);
                        var delta = JsonHelper.Dict(ev, "delta");
                        if (delta == null) continue;
                        string dt = JsonHelper.Str(delta, "type", "");
                        if (dt == "text_delta")
                        {
                            EmitOpenAiDelta(emitSse, chatId, created, outModelName, ref sentRole, JsonHelper.Str(delta, "text", ""), null, null, null, null);
                        }
                        else if (dt == "thinking_delta")
                        {
                            EmitOpenAiDelta(emitSse, chatId, created, outModelName, ref sentRole, null, JsonHelper.Str(delta, "thinking", ""), null, null, null);
                        }
                        else if (dt == "input_json_delta")
                        {
                            int tIdx = blockToToolIdx.ContainsKey(idx) ? blockToToolIdx[idx] : 0;
                            var tcArr = new object[]
                            {
                                new Dictionary<string, object>
                                {
                                    { "index", tIdx },
                                    { "function", new Dictionary<string, object> { { "arguments", JsonHelper.Str(delta, "partial_json", "") } } }
                                }
                            };
                            EmitOpenAiDelta(emitSse, chatId, created, outModelName, ref sentRole, null, null, tcArr, null, null);
                        }
                    }
                    else if (evType == "message_delta")
                    {
                        var delta = JsonHelper.Dict(ev, "delta");
                        string srReason = delta != null ? JsonHelper.Str(delta, "stop_reason", "") : "";
                        if (sawToolUse || srReason == "tool_use") finishReason = "tool_calls";
                        else if (srReason == "max_tokens") finishReason = "length";
                        else finishReason = "stop";
                    }
                    else if (evType == "message_stop")
                    {
                        EmitOpenAiDelta(emitSse, chatId, created, outModelName, ref sentRole, null, null, null, finishReason, null);
                    }
                }

                if (!hasCommitted())
                {
                    status = 502;
                    err = "Anthropic stream closed without content.";
                    return false;
                }
                return true;
            }
        }

        // ==================== GOOGLE GEMINI NATIVE DIALECT ====================

        private static string ResolveGeminiUrl(TierConfig tier, bool stream)
        {
            string b = (tier.BaseUrl ?? "https://generativelanguage.googleapis.com").TrimEnd('/');
            string action = stream ? "streamGenerateContent?alt=sse&key=" : "generateContent?key=";
            return b + "/v1beta/models/" + Uri.EscapeDataString(tier.Model) + ":" + action + Uri.EscapeDataString(tier.ApiKey);
        }

        private static Dictionary<string, object> BuildGeminiPayload(TierConfig tier, Dictionary<string, object> oaiReq)
        {
            var sysParts = new List<object>();
            var contents = new List<Dictionary<string, object>>();
            var callIdToName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            var msgs = JsonHelper.Arr(oaiReq, "messages");
            if (msgs != null)
            {
                foreach (var mObj in msgs)
                {
                    var m = mObj as Dictionary<string, object>;
                    if (m == null) continue;
                    string role = JsonHelper.Str(m, "role", "user").ToLowerInvariant();
                    string txt = ExtractTextContent(m.ContainsKey("content") ? m["content"] : null);

                    if (role == "system" || role == "developer")
                    {
                        if (!string.IsNullOrEmpty(txt))
                            sysParts.Add(new Dictionary<string, object> { { "text", txt } });
                        continue;
                    }

                    if (role == "assistant")
                    {
                        var parts = new List<object>();
                        if (!string.IsNullOrEmpty(txt)) parts.Add(new Dictionary<string, object> { { "text", txt } });
                        var tcs = JsonHelper.Arr(m, "tool_calls");
                        if (tcs != null)
                        {
                            foreach (var tcObj in tcs)
                            {
                                var tc = tcObj as Dictionary<string, object>;
                                var fn = tc != null ? JsonHelper.Dict(tc, "function") : null;
                                if (fn == null) continue;
                                string tcId = JsonHelper.Str(tc, "id", "");
                                string fnName = JsonHelper.Str(fn, "name", "");
                                if (!string.IsNullOrEmpty(tcId)) callIdToName[tcId] = fnName;
                                var argsObj = JsonHelper.TryParseAny(JsonHelper.Str(fn, "arguments", "{}")) as Dictionary<string, object>;
                                if (argsObj == null) argsObj = new Dictionary<string, object>();
                                parts.Add(new Dictionary<string, object>
                                {
                                    { "functionCall", new Dictionary<string, object> { { "name", fnName }, { "args", argsObj } } }
                                });
                            }
                        }
                        if (parts.Count > 0) AppendGeminiTurn(contents, "model", parts);
                        continue;
                    }

                    if (role == "tool")
                    {
                        string tcId = JsonHelper.Str(m, "tool_call_id", "");
                        string fnName = callIdToName.ContainsKey(tcId) ? callIdToName[tcId] : JsonHelper.Str(m, "name", "tool");
                        var part = new Dictionary<string, object>
                        {
                            { "functionResponse", new Dictionary<string, object>
                            {
                                { "name", fnName },
                                { "response", new Dictionary<string, object> { { "result", txt ?? "" } } }
                            }}
                        };
                        AppendGeminiTurn(contents, "user", new List<object> { part });
                        continue;
                    }

                    var uParts = new List<object> { new Dictionary<string, object> { { "text", txt ?? "" } } };
                    AppendGeminiTurn(contents, "user", uParts);
                }
            }

            var genCfg = new Dictionary<string, object>();
            int reqMax = JsonHelper.Int(oaiReq, "max_tokens", 0);
            if (reqMax <= 0) reqMax = JsonHelper.Int(oaiReq, "max_completion_tokens", 0);
            genCfg["maxOutputTokens"] = reqMax > 0 ? Math.Min(reqMax, tier.OutputLimit) : Math.Min(32768, tier.OutputLimit);
            if (oaiReq.ContainsKey("temperature") && oaiReq["temperature"] != null)
                genCfg["temperature"] = oaiReq["temperature"];
            if (tier.ThinkingEnabled)
            {
                genCfg["thinkingConfig"] = new Dictionary<string, object>
                {
                    { "includeThoughts", true },
                    { "thinkingBudget", tier.ThinkingBudget }
                };
            }

            var payload = new Dictionary<string, object>
            {
                { "contents", contents.ToArray() },
                { "generationConfig", genCfg }
            };
            if (sysParts.Count > 0)
            {
                payload["systemInstruction"] = new Dictionary<string, object> { { "parts", sysParts.ToArray() } };
            }

            var oaiTools = JsonHelper.Arr(oaiReq, "tools");
            if (oaiTools != null && oaiTools.Length > 0)
            {
                var decls = new List<Dictionary<string, object>>();
                foreach (var tObj in oaiTools)
                {
                    var td = tObj as Dictionary<string, object>;
                    var fn = td != null ? JsonHelper.Dict(td, "function") : null;
                    if (fn == null) continue;
                    var rawSchema = JsonHelper.Dict(fn, "parameters");
                    var cleanSchema = rawSchema != null ? SanitizeGeminiSchema(rawSchema) : new Dictionary<string, object> { { "type", "object" } };
                    decls.Add(new Dictionary<string, object>
                    {
                        { "name", JsonHelper.Str(fn, "name", "") },
                        { "description", JsonHelper.Str(fn, "description", "") },
                        { "parameters", cleanSchema }
                    });
                }
                if (decls.Count > 0)
                {
                    payload["tools"] = new object[] { new Dictionary<string, object> { { "functionDeclarations", decls.ToArray() } } };
                }
            }
            return payload;
        }

        private static void AppendGeminiTurn(List<Dictionary<string, object>> contents, string role, List<object> parts)
        {
            if (contents.Count > 0 && string.Equals(JsonHelper.Str(contents[contents.Count - 1], "role", ""), role, StringComparison.OrdinalIgnoreCase))
            {
                var existing = new List<object>((object[])contents[contents.Count - 1]["parts"]);
                existing.AddRange(parts);
                contents[contents.Count - 1]["parts"] = existing.ToArray();
            }
            else
            {
                contents.Add(new Dictionary<string, object> { { "role", role }, { "parts", parts.ToArray() } });
            }
        }

        private static Dictionary<string, object> SanitizeGeminiSchema(Dictionary<string, object> src)
        {
            var dst = new Dictionary<string, object>();
            foreach (var kv in src)
            {
                string k = kv.Key;
                if (k == "$schema" || k == "additionalProperties" || k == "exclusiveMinimum" || k == "exclusiveMaximum" || k == "const" || k == "default")
                    continue;
                if (kv.Value is Dictionary<string, object>)
                    dst[k] = SanitizeGeminiSchema((Dictionary<string, object>)kv.Value);
                else if (kv.Value is object[])
                {
                    var arr = (object[])kv.Value;
                    var newArr = new object[arr.Length];
                    for (int i = 0; i < arr.Length; i++)
                        newArr[i] = (arr[i] is Dictionary<string, object>) ? SanitizeGeminiSchema((Dictionary<string, object>)arr[i]) : arr[i];
                    dst[k] = newArr;
                }
                else
                    dst[k] = kv.Value;
            }
            return dst;
        }

        private static bool ExecuteGeminiNonStream(TierConfig tier, Dictionary<string, object> oaiReq, int timeoutSec, string outModelName, out int status, out string outJson, out string err)
        {
            status = 0; outJson = null; err = "";
            string url = ResolveGeminiUrl(tier, false);
            byte[] payload = Encoding.UTF8.GetBytes(JsonHelper.Serialize(BuildGeminiPayload(tier, oaiReq)));
            var req = BuildHttpRequest(url, "POST", tier, payload, timeoutSec);

            HttpWebResponse resp = null;
            try { resp = (HttpWebResponse)req.GetResponse(); }
            catch (WebException wex) { ReadWebException(wex, out status, out err); return false; }

            using (resp)
            using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
            {
                status = (int)resp.StatusCode;
                string raw = sr.ReadToEnd();
                if (status < 200 || status >= 300) { err = raw; return false; }
                var doc = JsonHelper.ParseDict(raw);
                if (doc == null || doc.ContainsKey("error")) { err = raw; status = 502; return false; }

                var textSb = new StringBuilder();
                var thinkSb = new StringBuilder();
                var toolCalls = new List<object>();
                string finishReason = "stop";

                var cands = JsonHelper.Arr(doc, "candidates");
                if (cands != null && cands.Length > 0)
                {
                    var c0 = cands[0] as Dictionary<string, object>;
                    var content = c0 != null ? JsonHelper.Dict(c0, "content") : null;
                    var parts = content != null ? JsonHelper.Arr(content, "parts") : null;
                    if (parts != null)
                    {
                        foreach (var pObj in parts)
                        {
                            var p = pObj as Dictionary<string, object>;
                            if (p == null) continue;
                            if (p.ContainsKey("text") && p["text"] != null)
                            {
                                if (JsonHelper.Bool(p, "thought", false)) thinkSb.Append(Convert.ToString(p["text"]));
                                else textSb.Append(Convert.ToString(p["text"]));
                            }
                            if (p.ContainsKey("functionCall") && p["functionCall"] is Dictionary<string, object>)
                            {
                                var fc = (Dictionary<string, object>)p["functionCall"];
                                toolCalls.Add(new Dictionary<string, object>
                                {
                                    { "id", "call_" + Guid.NewGuid().ToString("N").Substring(0, 12) },
                                    { "type", "function" },
                                    { "function", new Dictionary<string, object>
                                    {
                                        { "name", JsonHelper.Str(fc, "name", "") },
                                        { "arguments", JsonHelper.Serialize(fc.ContainsKey("args") ? fc["args"] : new Dictionary<string, object>()) }
                                    }}
                                });
                            }
                        }
                    }
                    string gFinish = c0 != null ? JsonHelper.Str(c0, "finishReason", "") : "";
                    if (toolCalls.Count > 0) finishReason = "tool_calls";
                    else if (gFinish == "MAX_TOKENS") finishReason = "length";
                }

                var msg = new Dictionary<string, object>
                {
                    { "role", "assistant" },
                    { "content", textSb.Length > 0 ? (object)textSb.ToString() : null }
                };
                if (thinkSb.Length > 0) msg["reasoning_content"] = thinkSb.ToString();
                if (toolCalls.Count > 0) msg["tool_calls"] = toolCalls.ToArray();

                outJson = JsonHelper.Serialize(new Dictionary<string, object>
                {
                    { "id", "chatcmpl-" + Guid.NewGuid().ToString("N").Substring(0, 8) },
                    { "object", "chat.completion" },
                    { "created", UnixNow() },
                    { "model", outModelName },
                    { "choices", new object[] {
                        new Dictionary<string, object> { { "index", 0 }, { "message", msg }, { "finish_reason", finishReason } }
                    }}
                });
                return true;
            }
        }

        private static bool ExecuteGeminiStream(TierConfig tier, Dictionary<string, object> oaiReq, int timeoutSec, string outModelName, Action<string> emitSse, Func<bool> hasCommitted, out int status, out string err)
        {
            status = 0; err = "";
            string url = ResolveGeminiUrl(tier, true);
            byte[] payload = Encoding.UTF8.GetBytes(JsonHelper.Serialize(BuildGeminiPayload(tier, oaiReq)));
            var req = BuildHttpRequest(url, "POST", tier, payload, timeoutSec);

            HttpWebResponse resp = null;
            try { resp = (HttpWebResponse)req.GetResponse(); }
            catch (WebException wex) { ReadWebException(wex, out status, out err); return false; }

            using (resp)
            using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
            {
                status = (int)resp.StatusCode;
                if (status < 200 || status >= 300) { err = sr.ReadToEnd(); return false; }

                string chatId = "chatcmpl-" + Guid.NewGuid().ToString("N").Substring(0, 8);
                long created = UnixNow();
                bool sentRole = false;
                int toolIdx = 0;
                bool sawTool = false;
                string finishReason = "stop";

                string line;
                while ((line = sr.ReadLine()) != null)
                {
                    if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
                    string data = line.Substring(5).Trim();
                    if (string.IsNullOrEmpty(data) || data == "[DONE]") continue;
                    var doc = JsonHelper.ParseDict(data);
                    if (doc == null) continue;
                    if (doc.ContainsKey("error") && doc["error"] != null)
                    {
                        err = JsonHelper.Serialize(doc["error"]);
                        if (status == 200) status = 502;
                        return false;
                    }

                    var cands = JsonHelper.Arr(doc, "candidates");
                    if (cands == null || cands.Length == 0) continue;
                    var c0 = cands[0] as Dictionary<string, object>;
                    var content = c0 != null ? JsonHelper.Dict(c0, "content") : null;
                    var parts = content != null ? JsonHelper.Arr(content, "parts") : null;
                    if (parts != null)
                    {
                        foreach (var pObj in parts)
                        {
                            var p = pObj as Dictionary<string, object>;
                            if (p == null) continue;
                            if (p.ContainsKey("text") && p["text"] != null)
                            {
                                string txt = Convert.ToString(p["text"]);
                                if (JsonHelper.Bool(p, "thought", false))
                                    EmitOpenAiDelta(emitSse, chatId, created, outModelName, ref sentRole, null, txt, null, null, null);
                                else
                                    EmitOpenAiDelta(emitSse, chatId, created, outModelName, ref sentRole, txt, null, null, null, null);
                            }
                            if (p.ContainsKey("functionCall") && p["functionCall"] is Dictionary<string, object>)
                            {
                                sawTool = true;
                                var fc = (Dictionary<string, object>)p["functionCall"];
                                var tcArr = new object[]
                                {
                                    new Dictionary<string, object>
                                    {
                                        { "index", toolIdx++ },
                                        { "id", "call_" + Guid.NewGuid().ToString("N").Substring(0, 12) },
                                        { "type", "function" },
                                        { "function", new Dictionary<string, object>
                                        {
                                            { "name", JsonHelper.Str(fc, "name", "") },
                                            { "arguments", JsonHelper.Serialize(fc.ContainsKey("args") ? fc["args"] : new Dictionary<string, object>()) }
                                        }}
                                    }
                                };
                                EmitOpenAiDelta(emitSse, chatId, created, outModelName, ref sentRole, null, null, tcArr, null, null);
                            }
                        }
                    }

                    string gFinish = c0 != null ? JsonHelper.Str(c0, "finishReason", "") : "";
                    if (!string.IsNullOrEmpty(gFinish))
                    {
                        if (sawTool) finishReason = "tool_calls";
                        else if (gFinish == "MAX_TOKENS") finishReason = "length";
                        else finishReason = "stop";
                    }
                }

                if (!hasCommitted())
                {
                    status = 502;
                    err = "Gemini stream closed without content.";
                    return false;
                }
                EmitOpenAiDelta(emitSse, chatId, created, outModelName, ref sentRole, null, null, null, finishReason, null);
                return true;
            }
        }

        // ==================== SHARED HELPERS ====================

        private static string ExtractTextContent(object contentObj)
        {
            if (contentObj == null) return "";
            if (contentObj is string) return (string)contentObj;
            var arr = contentObj as object[];
            if (arr == null && contentObj is ArrayList) arr = ((ArrayList)contentObj).ToArray();
            if (arr != null)
            {
                var sb = new StringBuilder();
                foreach (var item in arr)
                {
                    var d = item as Dictionary<string, object>;
                    if (d != null && d.ContainsKey("text") && d["text"] != null)
                        sb.Append(Convert.ToString(d["text"]));
                }
                return sb.ToString();
            }
            return Convert.ToString(contentObj);
        }

        private static void EmitOpenAiDelta(Action<string> emitSse, string chatId, long created, string model, ref bool sentRole, string content, string reasoning, object[] toolCalls, string finishReason, object usage)
        {
            var delta = new Dictionary<string, object>();
            if (!sentRole)
            {
                delta["role"] = "assistant";
                sentRole = true;
            }
            if (content != null) delta["content"] = content;
            if (reasoning != null) delta["reasoning_content"] = reasoning;
            if (toolCalls != null) delta["tool_calls"] = toolCalls;

            var chunk = new Dictionary<string, object>
            {
                { "id", chatId },
                { "object", "chat.completion.chunk" },
                { "created", created },
                { "model", model },
                { "choices", new object[] {
                    new Dictionary<string, object>
                    {
                        { "index", 0 },
                        { "delta", delta },
                        { "finish_reason", finishReason }
                    }
                }}
            };
            if (usage != null) chunk["usage"] = usage;
            emitSse("data: " + JsonHelper.Serialize(chunk) + "\n\n");
        }

        private static Dictionary<string, object> OpenAiError(string message)
        {
            return new Dictionary<string, object>
            {
                { "error", new Dictionary<string, object> { { "message", message }, { "type", "cloud_router_error" } } }
            };
        }

        private static long UnixNow()
        {
            return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalSeconds;
        }
    }
}
