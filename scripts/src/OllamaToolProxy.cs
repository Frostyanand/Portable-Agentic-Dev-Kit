using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace PortableOllama
{
    internal static class Program
    {
        private static string _upstreamBase = "http://127.0.0.1:11435";
        private static int _listenPort = 11436;
        private static int _numCtx = 16384;
        private static string _logPath = null;
        private static readonly object _logLock = new object();

        static int Main(string[] args)
        {
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--port" && i + 1 < args.Length) int.TryParse(args[++i], out _listenPort);
                else if (args[i] == "--upstream" && i + 1 < args.Length) _upstreamBase = args[++i].TrimEnd('/');
                else if (args[i] == "--ctx" && i + 1 < args.Length) int.TryParse(args[++i], out _numCtx);
                else if (args[i] == "--log" && i + 1 < args.Length) _logPath = args[++i];
            }
            if (_numCtx < 4096) _numCtx = 16384;

            ServicePointManager.DefaultConnectionLimit = 64;
            ServicePointManager.Expect100Continue = false;

            var listener = new HttpListener();
            listener.Prefixes.Add(string.Format("http://127.0.0.1:{0}/", _listenPort));
            try
            {
                listener.Start();
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("Failed to bind proxy on 127.0.0.1:" + _listenPort + ": " + ex.Message);
                return 1;
            }

            Log("Proxy listening on http://127.0.0.1:" + _listenPort + " -> " + _upstreamBase);
            Console.WriteLine("OllamaToolProxy ready on http://127.0.0.1:" + _listenPort);

            bool stopping = false;
            Console.CancelKeyPress += (s, e) => { e.Cancel = true; stopping = true; listener.Stop(); };

            while (!stopping)
            {
                try
                {
                    var ctx = listener.GetContext();
                    ThreadPool.QueueUserWorkItem(delegate { HandleRequest(ctx); });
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

        internal static void LogPublic(string msg) { Log(msg); }
        private static void Log(string msg)
        {
            if (string.IsNullOrEmpty(_logPath)) return;
            lock (_logLock)
            {
                try
                {
                    File.AppendAllText(_logPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + msg + Environment.NewLine, Encoding.UTF8);
                }
                catch { }
            }
        }

        private static void HandleRequest(HttpListenerContext ctx)
        {
            var req = ctx.Request;
            var resp = ctx.Response;
            try
            {
                string pathAndQuery = req.RawUrl ?? "/";
                byte[] reqBytes = ReadAllBytes(req.InputStream);

                if (req.HttpMethod.Equals("POST", StringComparison.OrdinalIgnoreCase) &&
                    pathAndQuery.StartsWith("/v1/chat/completions", StringComparison.OrdinalIgnoreCase))
                {
                    HandleChatCompletions(req, resp, pathAndQuery, reqBytes);
                }
                else
                {
                    ForwardPassthrough(req, resp, pathAndQuery, reqBytes);
                }
            }
            catch (HttpListenerException)
            {
                // Client disconnected early; safe to ignore
            }
            catch (Exception ex)
            {
                Log("HandleRequest error: " + ex);
                SafeWriteJsonError(resp, 502, "Proxy error: " + ex.Message);
            }
        }

        private static void SafeWriteJsonError(HttpListenerResponse resp, int statusCode, string message)
        {
            try
            {
                resp.StatusCode = statusCode;
                byte[] err = Encoding.UTF8.GetBytes("{\"error\":{\"message\":\"" + EscapeJson(message) + "\"}}");
                resp.ContentType = "application/json";
                resp.OutputStream.Write(err, 0, err.Length);
                resp.Close();
            }
            catch { }
        }

        private static byte[] ReadAllBytes(Stream stream)
        {
            if (stream == null) return new byte[0];
            using (var ms = new MemoryStream())
            {
                stream.CopyTo(ms);
                return ms.ToArray();
            }
        }

        private static HttpWebRequest CreateUpstreamRequest(HttpListenerRequest req, string pathAndQuery, byte[] body)
        {
            var upReq = (HttpWebRequest)WebRequest.Create(_upstreamBase + pathAndQuery);
            upReq.Method = req.HttpMethod;
            upReq.Timeout = 1200000;
            upReq.ReadWriteTimeout = 1200000;
            upReq.KeepAlive = true;

            if (!string.IsNullOrEmpty(req.ContentType))
                upReq.ContentType = req.ContentType;

            foreach (string key in req.Headers.AllKeys)
            {
                if (string.IsNullOrEmpty(key)) continue;
                string lower = key.ToLowerInvariant();
                if (lower == "host" || lower == "content-length" || lower == "content-type" ||
                    lower == "connection" || lower == "accept-encoding" || lower == "transfer-encoding")
                    continue;
                try { upReq.Headers[key] = req.Headers[key]; } catch { }
            }

            if (body != null && body.Length > 0)
            {
                upReq.ContentLength = body.Length;
                using (var s = upReq.GetRequestStream())
                {
                    s.Write(body, 0, body.Length);
                }
            }
            return upReq;
        }

        private static void ForwardPassthrough(HttpListenerRequest req, HttpListenerResponse resp, string pathAndQuery, byte[] body)
        {
            var upReq = CreateUpstreamRequest(req, pathAndQuery, body);
            HttpWebResponse upResp = null;
            try
            {
                upResp = (HttpWebResponse)upReq.GetResponse();
            }
            catch (WebException wex)
            {
                if (wex.Response is HttpWebResponse)
                {
                    upResp = (HttpWebResponse)wex.Response;
                }
                else
                {
                    Log("Upstream passthrough error (" + pathAndQuery + "): " + wex.Message);
                    SafeWriteJsonError(resp, 502, "Upstream connection error: " + wex.Message);
                    return;
                }
            }

            using (upResp)
            {
                resp.StatusCode = (int)upResp.StatusCode;
                string ctype = upResp.ContentType ?? "";
                if (!string.IsNullOrEmpty(ctype))
                    resp.ContentType = ctype;

                bool isSseResp = ctype.IndexOf("text/event-stream", StringComparison.OrdinalIgnoreCase) >= 0;
                if (isSseResp)
                {
                    resp.SendChunked = true;
                    resp.Headers["Cache-Control"] = "no-cache";
                    using (var inStream = upResp.GetResponseStream())
                    using (var sr = new StreamReader(inStream, Encoding.UTF8))
                    {
                        string line;
                        while ((line = sr.ReadLine()) != null)
                        {
                            byte[] lineBytes = Encoding.UTF8.GetBytes(line + "\n");
                            resp.OutputStream.Write(lineBytes, 0, lineBytes.Length);
                            if (line.Length == 0 || line.StartsWith("data:", StringComparison.Ordinal))
                                resp.OutputStream.Flush();
                        }
                    }
                    resp.OutputStream.Flush();
                }
                else
                {
                    using (var inStream = upResp.GetResponseStream())
                    {
                        if (inStream != null)
                        {
                            byte[] buf = new byte[8192];
                            int n;
                            while ((n = inStream.Read(buf, 0, buf.Length)) > 0)
                            {
                                resp.OutputStream.Write(buf, 0, n);
                                resp.OutputStream.Flush();
                            }
                        }
                    }
                }
                resp.Close();
            }
        }

        private static void HandleChatCompletions(HttpListenerRequest req, HttpListenerResponse resp, string pathAndQuery, byte[] reqBytes)
        {
            var ser = new JavaScriptSerializer { MaxJsonLength = 64 * 1024 * 1024 };
            string reqText = Encoding.UTF8.GetString(reqBytes);
            Dictionary<string, object> reqJson = null;
            try
            {
                reqJson = ser.DeserializeObject(reqText) as Dictionary<string, object>;
            }
            catch { }

            if (reqJson == null)
            {
                ForwardPassthrough(req, resp, pathAndQuery, reqBytes);
                return;
            }

            bool hasTools = false;
            var allowedTools = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var coreToolNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "read", "write", "edit", "glob", "grep", "shell", "question"
            };
            if (reqJson.ContainsKey("tools"))
            {
                var toolArr = reqJson["tools"] as object[];
                if (toolArr != null && toolArr.Length > 0)
                {
                    var filteredTools = new List<object>();
                    foreach (var t in toolArr)
                    {
                        var td = t as Dictionary<string, object>;
                        if (td != null && td.ContainsKey("function"))
                        {
                            var fn = td["function"] as Dictionary<string, object>;
                            if (fn != null && fn.ContainsKey("name"))
                            {
                                string tname = Convert.ToString(fn["name"]);
                                if (!string.IsNullOrEmpty(tname) && coreToolNames.Contains(tname))
                                {
                                    filteredTools.Add(t);
                                    allowedTools[tname] = tname;
                                }
                            }
                        }
                    }
                    if (filteredTools.Count > 0)
                    {
                        reqJson["tools"] = filteredTools.ToArray();
                        hasTools = true;
                    }
                    else
                    {
                        // Fallback: keep original tools if none matched core set
                        hasTools = true;
                        foreach (var t in toolArr)
                        {
                            var td = t as Dictionary<string, object>;
                            if (td != null && td.ContainsKey("function"))
                            {
                                var fn = td["function"] as Dictionary<string, object>;
                                if (fn != null && fn.ContainsKey("name"))
                                {
                                    string tname = Convert.ToString(fn["name"]);
                                    if (!string.IsNullOrEmpty(tname)) allowedTools[tname] = tname;
                                }
                            }
                        }
                    }
                }
            }

            bool isStream = reqJson.ContainsKey("stream") && reqJson["stream"] is bool && (bool)reqJson["stream"];

            if (reqJson.ContainsKey("max_completion_tokens") && !reqJson.ContainsKey("max_tokens"))
            {
                reqJson["max_tokens"] = reqJson["max_completion_tokens"];
            }

            string reqModelName = reqJson.ContainsKey("model") ? Convert.ToString(reqJson["model"]) : "";
            string outModelName = reqModelName;
            bool isThinkVariant = reqModelName.EndsWith("-think", StringComparison.OrdinalIgnoreCase);
            string baseModelName = isThinkVariant ? reqModelName.Substring(0, reqModelName.Length - 6) : reqModelName;
            if (isThinkVariant && !string.IsNullOrEmpty(baseModelName))
            {
                reqJson["model"] = baseModelName;
            }

            string lowerBaseModel = baseModelName.ToLowerInvariant();
            bool isDeepSeekR1 = lowerBaseModel.Contains("deepseek-r1");
            bool isDualThinkQwen = IsDualThinkModel(lowerBaseModel);
            bool isCompaction = IsCompactionPrompt(reqJson);
            bool isUtilityPrompt = isCompaction || IsBackgroundUtilityPrompt(reqJson);

            if (isCompaction)
            {
                // Ensure compaction has enough output headroom and won't waste tokens on CoT or hit a tiny max_tokens
                int targetMax = Math.Min(4096, Math.Max(1536, _numCtx / 4));
                if (reqJson.ContainsKey("max_tokens") && reqJson["max_tokens"] != null)
                {
                    int curMax;
                    if (int.TryParse(Convert.ToString(reqJson["max_tokens"]), out curMax) && curMax > 0 && curMax < 1536)
                        reqJson["max_tokens"] = targetMax;
                }
                if (reqJson.ContainsKey("max_completion_tokens") && reqJson["max_completion_tokens"] != null)
                {
                    int curMaxC;
                    if (int.TryParse(Convert.ToString(reqJson["max_completion_tokens"]), out curMaxC) && curMaxC > 0 && curMaxC < 1536)
                        reqJson["max_completion_tokens"] = targetMax;
                }
                Log("Detected compaction prompt; suppressing <think> and enforcing context budget.");
            }

            if (!isDeepSeekR1)
            {
                bool suppressThinking = false;
                if (isThinkVariant)
                {
                    // Even on explicit -think models, suppress hidden CoT loops on internal title/compaction prompts.
                    suppressThinking = isUtilityPrompt;
                }
                else if (isDualThinkQwen)
                {
                    // Standard (normal) dual-mode Qwen3/3.5 profile defaults to fast non-thinking mode.
                    suppressThinking = true;
                }
                else if (!hasTools)
                {
                    suppressThinking = true;
                }

                if (suppressThinking)
                {
                    reqJson["think"] = false;
                    reqJson["reasoning_effort"] = "none";
                }
                else if (isThinkVariant)
                {
                    reqJson["think"] = true;
                    if (reqJson.ContainsKey("reasoning_effort") &&
                        string.Equals(Convert.ToString(reqJson["reasoning_effort"]), "none", StringComparison.OrdinalIgnoreCase))
                    {
                        reqJson.Remove("reasoning_effort");
                    }
                }

                bool activeThinkingMode = isThinkVariant && !suppressThinking;
                double curTemp = 1.0;
                bool hasTemp = reqJson.ContainsKey("temperature") && reqJson["temperature"] != null &&
                               double.TryParse(Convert.ToString(reqJson["temperature"]), out curTemp);
                if (activeThinkingMode)
                {
                    // Qwen3/3.5 Thinking mode requires temp ~0.6 + top_p ~0.95; greedy/low temps (<=0.3) trigger <think> loops.
                    if (!hasTemp || curTemp < 0.5 || curTemp >= 0.95)
                        reqJson["temperature"] = 0.6;
                    reqJson["top_p"] = 0.95;
                    reqJson["frequency_penalty"] = 0.0;
                }
                else
                {
                    if (isUtilityPrompt)
                    {
                        reqJson["temperature"] = 0.2;
                        reqJson["top_p"] = 0.85;
                    }
                    else
                    {
                        if (!hasTemp || curTemp >= 0.89)
                            reqJson["temperature"] = 0.25;

                        double curTopP = 1.0;
                        bool hasTopP = reqJson.ContainsKey("top_p") && reqJson["top_p"] != null &&
                                       double.TryParse(Convert.ToString(reqJson["top_p"]), out curTopP);
                        if (!hasTopP || curTopP >= 0.98)
                            reqJson["top_p"] = 0.85;
                    }

                    if (!reqJson.ContainsKey("frequency_penalty") || reqJson["frequency_penalty"] == null)
                        reqJson["frequency_penalty"] = 0.05;
                }
            }

            // Memory fabric: record the conversation so far (never blocks, never throws; off when no token is found)
            if (!isUtilityPrompt) MemFab.Observe(reqJson);

            // Normalize assistant tool_calls history, strip stale reasoning fields & enforce context budget
            if (reqJson.ContainsKey("messages") && reqJson["messages"] is object[])
            {
                var msgs = (object[])reqJson["messages"];
                var toolMsgIndices = new List<int>();
                for (int mi = 0; mi < msgs.Length; mi++)
                {
                    var mDict = msgs[mi] as Dictionary<string, object>;
                    if (mDict == null || !mDict.ContainsKey("role")) continue;
                    string role = Convert.ToString(mDict["role"]);
                    if (role == "assistant")
                    {
                        mDict.Remove("reasoning");
                        mDict.Remove("reasoning_content");
                    }
                    if (role == "assistant" && mDict.ContainsKey("tool_calls") &&
                        mDict["tool_calls"] is object[] && ((object[])mDict["tool_calls"]).Length > 0)
                    {
                        mDict["content"] = "";
                    }
                    else if (role == "tool")
                    {
                        toolMsgIndices.Add(mi);
                    }
                }

                int prunedCount = 0;
                int keepRecentTools = 6;
                // Block-aligned masking: mask old tool outputs in deterministic blocks of 4 so the prompt prefix
                // (KV cache) stays stable instead of shifting on every single tool turn.
                int maskBlockSize = 4;
                int rawOlder = toolMsgIndices.Count - keepRecentTools;
                int maskEnd = rawOlder > 0 ? (rawOlder / maskBlockSize) * maskBlockSize : 0;
                for (int ti = 0; ti < maskEnd; ti++)
                {
                    var tDict = msgs[toolMsgIndices[ti]] as Dictionary<string, object>;
                    if (tDict != null && tDict.ContainsKey("content") && tDict["content"] is string)
                    {
                        string tc = (string)tDict["content"];
                        if (tc.Length > 1000 && !tc.Contains("[truncated "))
                        {
                            int omitted = tc.Length - 800;
                            tDict["content"] = tc.Substring(0, 600) +
                                "\n... [truncated " + omitted + " chars of older tool output] ...\n" +
                                tc.Substring(tc.Length - 200);
                            prunedCount++;
                        }
                    }
                }

                // Context-budget guard: ensure total request fits comfortably inside _numCtx so compaction/Ollama never hits 0-token truncation
                int toolsOverheadChars = reqJson.ContainsKey("tools") ? ser.Serialize(reqJson["tools"]).Length : 0;
                int maxPromptChars = (int)Math.Max(10000, _numCtx * 3.0 * (isCompaction ? 0.72 : 0.78)) - toolsOverheadChars;
                if (maxPromptChars < 6000) maxPromptChars = 6000;

                int totalMsgChars = EstimateMessagesChars(msgs);
                if (totalMsgChars > maxPromptChars)
                {
                    int beforeChars = totalMsgChars;
                    // Pass 2: aggressively cap older tool outputs (keeping only the latest 1-2 reads intact unless still over budget)
                    for (int ti = 0; ti < toolMsgIndices.Count - 1 && totalMsgChars > maxPromptChars; ti++)
                    {
                        var tDict = msgs[toolMsgIndices[ti]] as Dictionary<string, object>;
                        if (tDict != null && tDict.ContainsKey("content") && tDict["content"] is string)
                        {
                            string tc = (string)tDict["content"];
                            int cap = (ti >= toolMsgIndices.Count - 2) ? 1400 : 500;
                            if (tc.Length > cap)
                            {
                                int head = (int)(cap * 0.7);
                                int tailLen = cap - head;
                                int omitted = tc.Length - cap;
                                tDict["content"] = tc.Substring(0, head) +
                                    "\n... [truncated " + omitted + " chars for context budget] ...\n" +
                                    tc.Substring(tc.Length - tailLen);
                                prunedCount++;
                                totalMsgChars = EstimateMessagesChars(msgs);
                            }
                        }
                    }

                    // Pass 3: if still over budget (e.g., giant single read or long compaction message), trim middle messages
                    for (int mi = 1; mi < msgs.Length - 2 && totalMsgChars > maxPromptChars; mi++)
                    {
                        var mDict = msgs[mi] as Dictionary<string, object>;
                        if (mDict != null && mDict.ContainsKey("content") && mDict["content"] is string)
                        {
                            string mc = (string)mDict["content"];
                            if (mc.Length > 600)
                            {
                                int omitted = mc.Length - 500;
                                mDict["content"] = mc.Substring(0, 350) +
                                    "\n... [trimmed " + omitted + " chars to fit " + _numCtx + " ctx] ...\n" +
                                    mc.Substring(mc.Length - 150);
                                prunedCount++;
                                totalMsgChars = EstimateMessagesChars(msgs);
                            }
                        }
                    }

                    // Pass 4: cap the final tool/user message only if single message itself exceeds maxPromptChars
                    if (totalMsgChars > maxPromptChars && msgs.Length > 1)
                    {
                        var lastDict = msgs[msgs.Length - 1] as Dictionary<string, object>;
                        if (lastDict != null && lastDict.ContainsKey("content") && lastDict["content"] is string)
                        {
                            string lc = (string)lastDict["content"];
                            int allowedLast = Math.Max(2000, maxPromptChars - (totalMsgChars - lc.Length));
                            if (lc.Length > allowedLast)
                            {
                                int head = (int)(allowedLast * 0.7);
                                int tailLen = Math.Max(300, allowedLast - head);
                                int omitted = lc.Length - (head + tailLen);
                                lastDict["content"] = lc.Substring(0, head) +
                                    "\n... [truncated " + omitted + " chars to prevent " + _numCtx + " ctx overflow] ...\n" +
                                    lc.Substring(lc.Length - tailLen);
                                prunedCount++;
                            }
                        }
                    }
                    Log("Context budget pruned (" + beforeChars + " -> " + EstimateMessagesChars(msgs) + " chars, ctx=" + _numCtx + ").");
                }
                else if (prunedCount > 0)
                {
                    Log("Pruned " + prunedCount + " older tool output(s) to preserve context budget.");
                }
            }
            byte[] forwardBytes = Encoding.UTF8.GetBytes(ser.Serialize(reqJson));

            if (!hasTools)
            {
                ForwardPassthrough(req, resp, pathAndQuery, forwardBytes);
                return;
            }

            Log("Chat request with " + allowedTools.Count + " tools, stream=" + isStream + ", model=" + (reqJson.ContainsKey("model") ? reqJson["model"] : ""));

            var upReq = CreateUpstreamRequest(req, pathAndQuery, forwardBytes);
            if (isStream)
            {
                string reqModel = !string.IsNullOrEmpty(outModelName) ? outModelName : "qwen2.5-coder:7b";
                HandleStreamingToolResponse(upReq, resp, ser, allowedTools, reqModel);
                return;
            }

            HttpWebResponse upResp = null;
            try
            {
                upResp = (HttpWebResponse)upReq.GetResponse();
            }
            catch (WebException wex)
            {
                if (wex.Response is HttpWebResponse)
                {
                    upResp = (HttpWebResponse)wex.Response;
                    resp.StatusCode = (int)upResp.StatusCode;
                    if (!string.IsNullOrEmpty(upResp.ContentType)) resp.ContentType = upResp.ContentType;
                    using (upResp)
                    using (var s = upResp.GetResponseStream())
                    {
                        if (s != null) s.CopyTo(resp.OutputStream);
                    }
                    resp.Close();
                    return;
                }
                throw;
            }

            using (upResp)
            {
                HandleNonStreamingToolResponse(upResp, resp, ser, allowedTools);
            }
        }

        private static void HandleNonStreamingToolResponse(HttpWebResponse upResp, HttpListenerResponse resp, JavaScriptSerializer ser, Dictionary<string, string> allowedTools)
        {
            resp.StatusCode = (int)upResp.StatusCode;
            resp.ContentType = "application/json";
            string raw;
            using (var sr = new StreamReader(upResp.GetResponseStream(), Encoding.UTF8))
            {
                raw = sr.ReadToEnd();
            }

            try
            {
                var doc = ser.DeserializeObject(raw) as Dictionary<string, object>;
                if (doc != null && doc.ContainsKey("choices"))
                {
                    var choices = doc["choices"] as object[];
                    if (choices != null && choices.Length > 0)
                    {
                        var ch = choices[0] as Dictionary<string, object>;
                        var msg = ch != null && ch.ContainsKey("message") ? ch["message"] as Dictionary<string, object> : null;
                        var tcArr = msg != null && msg.ContainsKey("tool_calls") ? msg["tool_calls"] as object[] : null;
                        bool alreadyHasTools = tcArr != null && tcArr.Length > 0;

                        if (msg != null && !alreadyHasTools)
                        {
                            string content = msg.ContainsKey("content") ? Convert.ToString(msg["content"]) : "";
                            string remainingText;
                            var extracted = TryExtractToolCalls(content, allowedTools, ser, out remainingText);
                            if (extracted.Count > 0)
                            {
                                msg["tool_calls"] = extracted.ToArray();
                                msg["content"] = string.IsNullOrWhiteSpace(remainingText) ? null : remainingText;
                                ch["finish_reason"] = "tool_calls";
                                raw = ser.Serialize(doc);
                                Log("Normalized " + extracted.Count + " non-stream tool call(s).");
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Log("Non-stream parse error: " + ex.Message);
            }

            byte[] outBytes = Encoding.UTF8.GetBytes(raw);
            resp.OutputStream.Write(outBytes, 0, outBytes.Length);
            resp.Close();
        }

        private static void HandleStreamingToolResponse(HttpWebRequest upReq, HttpListenerResponse resp, JavaScriptSerializer ser, Dictionary<string, string> allowedTools, string defaultModel)
        {
            // Send 200 SSE headers and keepalive BEFORE upstream GetResponse() so slow CPU/GPU prefill never triggers client response-header timeouts.
            resp.StatusCode = 200;
            resp.ContentType = "text/event-stream; charset=utf-8";
            resp.SendChunked = true;
            resp.Headers["Cache-Control"] = "no-cache";

            var outLock = new object();
            bool finishedReading = false;
            bool firstRealChunkSent = false;
            bool sentRole = false;

            try
            {
                byte[] initPing = Encoding.UTF8.GetBytes(": keepalive\n\n");
                resp.OutputStream.Write(initPing, 0, initPing.Length);
                resp.OutputStream.Flush();
            }
            catch { }

            var pingTimer = new Timer(delegate
            {
                if (finishedReading || firstRealChunkSent) return;
                lock (outLock)
                {
                    if (finishedReading || firstRealChunkSent) return;
                    try
                    {
                        byte[] ping = Encoding.UTF8.GetBytes(": keepalive\n\n");
                        resp.OutputStream.Write(ping, 0, ping.Length);
                        resp.OutputStream.Flush();
                    }
                    catch { }
                }
            }, null, 3000, 3000);

            string modelName = string.IsNullOrEmpty(defaultModel) ? "qwen2.5-coder:7b" : defaultModel;
            string chatId = "chatcmpl-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            long created = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalSeconds;
            var pendingText = new StringBuilder();
            bool upstreamNativeToolCalls = false;
            bool capturingFallbackTool = false;
            bool emittedNormalizedTools = false;
            bool sawFinishReason = false;
            string lastFinishReason = null;
            string streamErrMsg = null;
            object usageObj = null;

            try
            {
                HttpWebResponse upResp = null;
                try
                {
                    upResp = (HttpWebResponse)upReq.GetResponse();
                }
                catch (WebException wex)
                {
                    if (wex.Response is HttpWebResponse)
                    {
                        using (var errResp = (HttpWebResponse)wex.Response)
                        using (var errSr = new StreamReader(errResp.GetResponseStream(), Encoding.UTF8))
                        {
                            streamErrMsg = "Upstream HTTP " + (int)errResp.StatusCode + ": " + errSr.ReadToEnd();
                        }
                    }
                    else
                    {
                        streamErrMsg = "Upstream connection error: " + wex.Message;
                    }
                }

                if (upResp != null)
                {
                    using (upResp)
                    using (var sr = new StreamReader(upResp.GetResponseStream(), Encoding.UTF8))
                    {
                        string line;
                        while ((line = sr.ReadLine()) != null)
                        {
                            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
                            string data = line.Substring(5).Trim();
                            if (data == "[DONE]") continue;

                            try
                            {
                                var chunk = ser.DeserializeObject(data) as Dictionary<string, object>;
                                if (chunk == null) continue;
                                if (chunk.ContainsKey("id") && chunk["id"] != null) chatId = Convert.ToString(chunk["id"]);
                                if (chunk.ContainsKey("created") && chunk["created"] != null) created = Convert.ToInt64(chunk["created"]);
                                if (chunk.ContainsKey("usage") && chunk["usage"] != null) usageObj = chunk["usage"];

                                if (chunk.ContainsKey("choices"))
                                {
                                    var choices = chunk["choices"] as object[];
                                    if (choices != null && choices.Length > 0)
                                    {
                                        var ch = choices[0] as Dictionary<string, object>;
                                        if (ch != null && ch.ContainsKey("finish_reason") && ch["finish_reason"] != null &&
                                            !string.IsNullOrEmpty(Convert.ToString(ch["finish_reason"])))
                                        {
                                            lastFinishReason = Convert.ToString(ch["finish_reason"]);
                                        }

                                        var delta = ch != null && ch.ContainsKey("delta") ? ch["delta"] as Dictionary<string, object> : null;
                                        if (delta != null)
                                        {
                                            // 1. Stream reasoning/thinking tokens immediately as they arrive.
                                            string rChunk = "";
                                            if (delta.ContainsKey("reasoning") && delta["reasoning"] != null)
                                                rChunk += Convert.ToString(delta["reasoning"]);
                                            if (delta.ContainsKey("reasoning_content") && delta["reasoning_content"] != null)
                                                rChunk += Convert.ToString(delta["reasoning_content"]);

                                            if (!string.IsNullOrEmpty(rChunk))
                                            {
                                                EmitLiveDelta(resp.OutputStream, outLock, ser, chatId, created, modelName,
                                                    new Dictionary<string, object> { { "reasoning_content", rChunk } },
                                                    null, null, ref sentRole, ref firstRealChunkSent);
                                            }

                                            // 2. Native tool_calls -> flush any safe text, then forward tool_calls live.
                                            var tcs = delta.ContainsKey("tool_calls") ? delta["tool_calls"] as object[] : null;
                                            if (tcs != null && tcs.Length > 0)
                                            {
                                                upstreamNativeToolCalls = true;
                                                if (!capturingFallbackTool && pendingText.Length > 0)
                                                {
                                                    string flushPre = pendingText.ToString();
                                                    pendingText.Clear();
                                                    if (!string.IsNullOrEmpty(flushPre))
                                                    {
                                                        EmitLiveDelta(resp.OutputStream, outLock, ser, chatId, created, modelName,
                                                            new Dictionary<string, object> { { "content", flushPre } },
                                                            null, null, ref sentRole, ref firstRealChunkSent);
                                                    }
                                                }
                                                EmitLiveDelta(resp.OutputStream, outLock, ser, chatId, created, modelName,
                                                    new Dictionary<string, object> { { "tool_calls", tcs } },
                                                    null, null, ref sentRole, ref firstRealChunkSent);
                                            }

                                            // 3. Stream content tokens live while holding back only potential fallback <tool_call>/JSON prefixes.
                                            if (delta.ContainsKey("content") && delta["content"] != null)
                                            {
                                                string piece = Convert.ToString(delta["content"]);
                                                if (!string.IsNullOrEmpty(piece))
                                                {
                                                    if (upstreamNativeToolCalls)
                                                    {
                                                        EmitLiveDelta(resp.OutputStream, outLock, ser, chatId, created, modelName,
                                                            new Dictionary<string, object> { { "content", piece } },
                                                            null, null, ref sentRole, ref firstRealChunkSent);
                                                    }
                                                    else
                                                    {
                                                        pendingText.Append(piece);
                                                        if (!capturingFallbackTool)
                                                        {
                                                            string buf = pendingText.ToString();
                                                            int toolStart = FindDefiniteFallbackToolStart(buf, allowedTools);
                                                            if (toolStart >= 0)
                                                            {
                                                                if (toolStart > 0)
                                                                {
                                                                    string pre = buf.Substring(0, toolStart);
                                                                    EmitLiveDelta(resp.OutputStream, outLock, ser, chatId, created, modelName,
                                                                        new Dictionary<string, object> { { "content", pre } },
                                                                        null, null, ref sentRole, ref firstRealChunkSent);
                                                                }
                                                                pendingText.Clear();
                                                                pendingText.Append(buf.Substring(toolStart));
                                                                capturingFallbackTool = true;
                                                            }
                                                            else
                                                            {
                                                                int holdBack = GetSuspiciousTailLength(buf, allowedTools);
                                                                int flushLen = buf.Length - holdBack;
                                                                if (flushLen > 0)
                                                                {
                                                                    string safeChunk = buf.Substring(0, flushLen);
                                                                    pendingText.Clear();
                                                                    if (holdBack > 0) pendingText.Append(buf.Substring(flushLen));
                                                                    EmitLiveDelta(resp.OutputStream, outLock, ser, chatId, created, modelName,
                                                                        new Dictionary<string, object> { { "content", safeChunk } },
                                                                        null, null, ref sentRole, ref firstRealChunkSent);
                                                                }
                                                            }
                                                        }
                                                    }
                                                }
                                            }
                                        }
                                    }
                                }
                            }
                            catch { }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                streamErrMsg = "Upstream stream error: " + ex.Message;
                Log(streamErrMsg);
            }
            finally
            {
                finishedReading = true;
                pingTimer.Dispose();
            }

            lock (outLock)
            {
                if (!string.IsNullOrEmpty(streamErrMsg))
                {
                    Log("Emitting SSE error chunk: " + streamErrMsg);
                    try
                    {
                        var errDelta = new Dictionary<string, object> { { "content", (firstRealChunkSent ? "\n\n" : "") + "[Proxy Error] " + streamErrMsg } };
                        if (!sentRole) { errDelta["role"] = "assistant"; sentRole = true; }
                        WriteSseChunk(resp.OutputStream, ser, chatId, created, modelName, errDelta, "stop", null);
                        byte[] errDone = Encoding.UTF8.GetBytes("data: [DONE]\n\n");
                        resp.OutputStream.Write(errDone, 0, errDone.Length);
                        resp.OutputStream.Flush();
                        resp.Close();
                    }
                    catch { }
                    return;
                }

                if (pendingText.Length > 0)
                {
                    string tail = pendingText.ToString();
                    string remainingText = "";
                    var extracted = !upstreamNativeToolCalls
                        ? TryExtractToolCalls(tail, allowedTools, ser, out remainingText)
                        : new List<Dictionary<string, object>>();

                    if (extracted.Count > 0)
                    {
                        emittedNormalizedTools = true;
                        Log("Normalized " + extracted.Count + " streamed tool call(s) from model content.");

                        if (!string.IsNullOrWhiteSpace(remainingText))
                        {
                            var preDelta = new Dictionary<string, object> { { "content", remainingText } };
                            if (!sentRole) { preDelta["role"] = "assistant"; sentRole = true; }
                            WriteSseChunk(resp.OutputStream, ser, chatId, created, modelName, preDelta, null, null);
                        }
                        else if (!sentRole)
                        {
                            sentRole = true;
                            WriteSseChunk(resp.OutputStream, ser, chatId, created, modelName,
                                new Dictionary<string, object> { { "role", "assistant" } }, null, null);
                        }

                        var deltaToolCalls = new List<object>();
                        for (int i = 0; i < extracted.Count; i++)
                        {
                            var tc = extracted[i];
                            var fn = tc["function"] as Dictionary<string, object>;
                            deltaToolCalls.Add(new Dictionary<string, object>
                            {
                                { "index", i },
                                { "id", tc["id"] },
                                { "type", "function" },
                                { "function", new Dictionary<string, object>
                                    {
                                        { "name", fn["name"] },
                                        { "arguments", fn["arguments"] }
                                    }
                                }
                            });
                        }

                        WriteSseChunk(resp.OutputStream, ser, chatId, created, modelName,
                            new Dictionary<string, object> { { "tool_calls", deltaToolCalls.ToArray() } }, null, null);

                        WriteSseChunk(resp.OutputStream, ser, chatId, created, modelName,
                            new Dictionary<string, object>(), "tool_calls", usageObj);
                        sawFinishReason = true;
                    }
                    else
                    {
                        var tailDelta = new Dictionary<string, object> { { "content", tail } };
                        if (!sentRole) { tailDelta["role"] = "assistant"; sentRole = true; }
                        WriteSseChunk(resp.OutputStream, ser, chatId, created, modelName, tailDelta, null, null);
                    }
                }

                if (!sawFinishReason)
                {
                    string finalReason = emittedNormalizedTools || upstreamNativeToolCalls
                        ? "tool_calls"
                        : (!string.IsNullOrEmpty(lastFinishReason) ? lastFinishReason : "stop");
                    WriteSseChunk(resp.OutputStream, ser, chatId, created, modelName,
                        new Dictionary<string, object>(), finalReason, usageObj);
                }

                byte[] doneBytes = Encoding.UTF8.GetBytes("data: [DONE]\n\n");
                resp.OutputStream.Write(doneBytes, 0, doneBytes.Length);
                resp.OutputStream.Flush();
                resp.Close();
            }
        }

        private static void EmitLiveDelta(Stream outStream, object outLock, JavaScriptSerializer ser, string chatId, long created,
            string modelName, Dictionary<string, object> delta, string finishReason, object usage, ref bool sentRole, ref bool firstRealChunkSent)
        {
            lock (outLock)
            {
                if (!sentRole)
                {
                    delta["role"] = "assistant";
                    sentRole = true;
                }
                WriteSseChunk(outStream, ser, chatId, created, modelName, delta, finishReason, usage);
                outStream.Flush();
                firstRealChunkSent = true;
            }
        }

        private static bool IsDualThinkModel(string lowerBaseModel)
        {
            if (string.IsNullOrEmpty(lowerBaseModel)) return false;
            if (lowerBaseModel.Contains("qwen2.5") || lowerBaseModel.Contains("qwen3-coder") || lowerBaseModel.Contains("deepseek"))
                return false;
            return lowerBaseModel.StartsWith("qwen3.5:") ||
                   lowerBaseModel.StartsWith("qwen3:") ||
                   lowerBaseModel.Contains("qwen3.5") ||
                   lowerBaseModel.Contains("qwen3-") ||
                   lowerBaseModel.Contains("rana") ||
                   lowerBaseModel.Contains("omnicoder") ||
                   lowerBaseModel.Contains("izumx") ||
                   lowerBaseModel.Contains("ornith");
        }

        private static int EstimateMessagesChars(object[] msgs)
        {
            if (msgs == null) return 0;
            int total = 0;
            for (int i = 0; i < msgs.Length; i++)
            {
                var m = msgs[i] as Dictionary<string, object>;
                if (m == null) continue;
                if (m.ContainsKey("content") && m["content"] is string)
                    total += ((string)m["content"]).Length;
                if (m.ContainsKey("tool_calls") && m["tool_calls"] != null)
                    total += 250;
            }
            return total;
        }

        private static bool IsCompactionPrompt(Dictionary<string, object> reqJson)
        {
            if (reqJson == null || !reqJson.ContainsKey("messages")) return false;
            var msgs = reqJson["messages"] as object[];
            if (msgs == null || msgs.Length == 0) return false;
            var checkSb = new StringBuilder();
            for (int i = 0; i < msgs.Length; i++)
            {
                if (i >= 2 && i < msgs.Length - 2) continue;
                var m = msgs[i] as Dictionary<string, object>;
                if (m != null && m.ContainsKey("content") && m["content"] is string)
                {
                    string c = (string)m["content"];
                    if (c.Length > 2000) c = c.Substring(0, 2000);
                    checkSb.Append(c).Append('\n');
                }
            }
            string lower = checkSb.ToString().ToLowerInvariant();
            return lower.Contains("provide a detailed prompt for continuing") ||
                   lower.Contains("detailed prompt for continuing") ||
                   lower.Contains("summarize the conversation") ||
                   lower.Contains("summarize our conversation") ||
                   lower.Contains("summary of our conversation") ||
                   lower.Contains("conversation so far") ||
                   lower.Contains("compaction") ||
                   lower.Contains("context summary") ||
                   lower.Contains("handoff summary") ||
                   lower.Contains("write a concise summary") ||
                   lower.Contains("summarize what was done");
        }

        private static bool IsBackgroundUtilityPrompt(Dictionary<string, object> reqJson)
        {
            if (reqJson == null || !reqJson.ContainsKey("messages")) return false;
            var msgs = reqJson["messages"] as object[];
            if (msgs == null || msgs.Length == 0) return false;
            var checkSb = new StringBuilder();
            int limit = Math.Min(msgs.Length, 2);
            for (int i = 0; i < limit; i++)
            {
                var m = msgs[i] as Dictionary<string, object>;
                if (m != null && m.ContainsKey("content") && m["content"] != null)
                {
                    checkSb.Append(Convert.ToString(m["content"])).Append('\n');
                }
            }
            string lower = checkSb.ToString().ToLowerInvariant();
            return lower.Contains("you name conversations") ||
                   lower.Contains("list of past sessions") ||
                   lower.Contains("generate a title") ||
                   lower.Contains("title generator") ||
                   lower.Contains("short title") ||
                   lower.Contains("concise title") ||
                   lower.Contains("title for the") ||
                   lower.Contains("title the user") ||
                   lower.Contains("brief title");
        }

        private static int FindDefiniteFallbackToolStart(string buf, Dictionary<string, string> allowedTools)
        {
            if (string.IsNullOrEmpty(buf) || allowedTools == null || allowedTools.Count == 0) return -1;
            int best = -1;

            int xmlIdx = buf.IndexOf("<tool_call", StringComparison.OrdinalIgnoreCase);
            if (xmlIdx >= 0) best = xmlIdx;

            int fnIdx = buf.IndexOf("<function=", StringComparison.OrdinalIgnoreCase);
            if (fnIdx >= 0 && (best < 0 || fnIdx < best)) best = fnIdx;

            var mJson = Regex.Match(buf, @"(?is)(?:^|\n)\s*(?:```json\s*)?\{\s*""(?:name|tool|function)""");
            if (mJson.Success && (best < 0 || mJson.Index < best)) best = mJson.Index;

            foreach (var k in allowedTools.Keys)
            {
                var mNamed = Regex.Match(buf, @"(?m)(?:^|\n)\s*" + Regex.Escape(k) + @"\s*\{");
                if (mNamed.Success && (best < 0 || mNamed.Index < best)) best = mNamed.Index;
            }
            return best;
        }

        private static int GetSuspiciousTailLength(string buf, Dictionary<string, string> allowedTools)
        {
            if (string.IsNullOrEmpty(buf)) return 0;
            int maxCheck = Math.Min(buf.Length, 48);
            string tail = buf.Substring(buf.Length - maxCheck);
            string lowerTail = tail.ToLowerInvariant();

            string[] prefixes = new[] { "<tool_call", "<function=", "```json", "```" };
            int hold = 0;
            foreach (string p in prefixes)
            {
                int maxPrefix = Math.Min(p.Length, lowerTail.Length);
                for (int len = maxPrefix; len >= 1; len--)
                {
                    if (lowerTail.EndsWith(p.Substring(0, len), StringComparison.Ordinal))
                    {
                        if (len > hold) hold = len;
                        break;
                    }
                }
            }

            // Hold partial line-start JSON tool object or markdown fence e.g. "```json\n", "\n{", "\n  {\n  \"name"
            var mJsonTail = Regex.Match(tail, @"(?s)(?:^|\n)\s*(?:```(?:json)?\s*)?(?:\{\s*(?:""(?:n|na|nam|name|t|to|too|tool|f|fu|fun|func|funct|functi|functio|function)?""?)?)?$");
            if (mJsonTail.Success && mJsonTail.Length > hold)
            {
                hold = mJsonTail.Length;
            }

            return Math.Min(hold, buf.Length);
        }

        private static void WriteSseChunk(Stream outStream, JavaScriptSerializer ser, string id, long created, string model,
            Dictionary<string, object> delta, string finishReason, object usage)
        {
            var choice = new Dictionary<string, object>
            {
                { "index", 0 },
                { "delta", delta },
                { "finish_reason", finishReason }
            };
            var payload = new Dictionary<string, object>
            {
                { "id", id },
                { "object", "chat.completion.chunk" },
                { "created", created },
                { "model", model },
                { "choices", new object[] { choice } }
            };
            if (usage != null) payload["usage"] = usage;

            string line = "data: " + ser.Serialize(payload) + "\n\n";
            byte[] bytes = Encoding.UTF8.GetBytes(line);
            outStream.Write(bytes, 0, bytes.Length);
        }

        private static List<Dictionary<string, object>> TryExtractToolCalls(string content, Dictionary<string, string> allowedTools,
            JavaScriptSerializer ser, out string remainingText)
        {
            var results = new List<Dictionary<string, object>>();
            remainingText = content ?? "";
            if (string.IsNullOrWhiteSpace(content) || allowedTools == null || allowedTools.Count == 0)
                return results;

            var consumedSpans = new List<Tuple<int, int>>();

            int idx = 0;
            while (idx < content.Length)
            {
                if (content[idx] == '{')
                {
                    int end = FindMatchingBrace(content, idx, '{', '}');
                    if (end > idx)
                    {
                        string candidate = content.Substring(idx, end - idx + 1);
                        Dictionary<string, object> tc;
                        if (TryParseToolObject(candidate, allowedTools, ser, out tc))
                        {
                            results.Add(tc);
                            consumedSpans.Add(Tuple.Create(idx, end + 1));
                            idx = end + 1;
                            continue;
                        }
                    }
                }
                idx++;
            }

            if (results.Count == 0)
            {
                // Secondary scan for patterns like: shell { "command": "..." }
                var namedCallMatches = Regex.Matches(content, @"(?m)(?:^|\n)\s*([a-zA-Z_][a-zA-Z0-9_]*)\s*(?=\{)");
                foreach (Match m in namedCallMatches)
                {
                    string candName = m.Groups[1].Value;
                    string canonical;
                    if (!allowedTools.TryGetValue(candName, out canonical)) continue;
                    int braceStart = m.Index + m.Length;
                    int braceEnd = FindMatchingBrace(content, braceStart, '{', '}');
                    if (braceEnd > braceStart)
                    {
                        string argJsonRaw = content.Substring(braceStart, braceEnd - braceStart + 1);
                        try
                        {
                            var argObj = ser.DeserializeObject(argJsonRaw) as Dictionary<string, object>;
                            if (argObj != null)
                            {
                                results.Add(new Dictionary<string, object>
                                {
                                    { "id", "call_" + Guid.NewGuid().ToString("N").Substring(0, 12) },
                                    { "type", "function" },
                                    { "function", new Dictionary<string, object>
                                        {
                                            { "name", canonical },
                                            { "arguments", ser.Serialize(argObj) }
                                        }
                                    }
                                });
                                consumedSpans.Add(Tuple.Create(m.Index, braceEnd + 1));
                            }
                        }
                        catch { }
                    }
                }
            }

            if (results.Count > 0)
            {
                var sb = new StringBuilder();
                int pos = 0;
                foreach (var sp in consumedSpans)
                {
                    if (sp.Item1 > pos) sb.Append(content.Substring(pos, sp.Item1 - pos));
                    pos = sp.Item2;
                }
                if (pos < content.Length) sb.Append(content.Substring(pos));

                string cleaned = sb.ToString();
                cleaned = Regex.Replace(cleaned, @"</?(?:tool_call|json|tools)>", "", RegexOptions.IgnoreCase);
                cleaned = Regex.Replace(cleaned, @"```(?:json)?\s*```", "", RegexOptions.IgnoreCase);
                cleaned = cleaned.Replace("```json", "").Replace("```", "").Trim();
                if (Regex.IsMatch(cleaned, @"^[\s\(\)\[\]\{\}\<\>,.;:'""`]+$")) cleaned = "";
                remainingText = cleaned;
            }

            return results;
        }

        private static bool TryParseToolObject(string jsonStr, Dictionary<string, string> allowedTools,
            JavaScriptSerializer ser, out Dictionary<string, object> toolCall)
        {
            toolCall = null;
            Dictionary<string, object> obj = null;
            try
            {
                obj = ser.DeserializeObject(jsonStr) as Dictionary<string, object>;
            }
            catch
            {
                return false;
            }

            if (obj == null) return false;

            string rawName = null;
            if (obj.ContainsKey("name")) rawName = Convert.ToString(obj["name"]);
            else if (obj.ContainsKey("tool")) rawName = Convert.ToString(obj["tool"]);
            else if (obj.ContainsKey("function"))
            {
                var fnObj = obj["function"] as Dictionary<string, object>;
                if (fnObj != null && fnObj.ContainsKey("name"))
                {
                    rawName = Convert.ToString(fnObj["name"]);
                    obj = fnObj;
                }
            }

            string canonicalName;
            if (rawName != null) rawName = rawName.Trim();
            if (string.IsNullOrEmpty(rawName) || !allowedTools.TryGetValue(rawName, out canonicalName))
                return false;

            object argsVal = new Dictionary<string, object>();
            if (obj.ContainsKey("arguments")) argsVal = obj["arguments"];
            else if (obj.ContainsKey("parameters")) argsVal = obj["parameters"];
            else if (obj.ContainsKey("args")) argsVal = obj["args"];
            else if (obj.ContainsKey("input")) argsVal = obj["input"];

            string argsJson;
            if (argsVal is string)
            {
                string sVal = (string)argsVal;
                argsJson = string.IsNullOrWhiteSpace(sVal) ? "{}" : sVal;
            }
            else if (argsVal != null)
            {
                argsJson = ser.Serialize(argsVal);
            }
            else
            {
                argsJson = "{}";
            }

            toolCall = new Dictionary<string, object>
            {
                { "id", "call_" + Guid.NewGuid().ToString("N").Substring(0, 12) },
                { "type", "function" },
                { "function", new Dictionary<string, object>
                    {
                        { "name", canonicalName },
                        { "arguments", argsJson }
                    }
                }
            };
            return true;
        }

        private static int FindMatchingBrace(string s, int start, char open, char close)
        {
            int depth = 0;
            bool inStr = false;
            bool escape = false;
            for (int i = start; i < s.Length; i++)
            {
                char c = s[i];
                if (inStr)
                {
                    if (escape) { escape = false; continue; }
                    if (c == '\\') { escape = true; continue; }
                    if (c == '"') { inStr = false; }
                    continue;
                }
                if (c == '"') { inStr = true; continue; }
                if (c == open) depth++;
                else if (c == close)
                {
                    depth--;
                    if (depth == 0) return i;
                }
            }
            return -1;
        }

        private static string EscapeJson(string s)
        {
            if (s == null) return "";
            return s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n");
        }
    }

    // ------------------------------------------------------------------------------------------------------------
    // Memory-fabric logging (optional). Every chat request already carries the whole conversation, so the assistant turn
    // and tool calls/results of the previous step are read from the history of the next request: nothing on the response
    // path is touched. Events are posted by one background thread; a failure only drops events (the proxy never waits).
    // Enabled when a client token for "Portable_Agentic-dev-kit" is found (MEMFAB_TOKEN, MEMFAB_TOKEN_FILE, or
    // <fabric>\workspaces\memory-fabric\clients\Portable_Agentic-dev-kit.token above the proxy). Disabled: MEMFAB_OFF=1.
    // ------------------------------------------------------------------------------------------------------------
    internal static class MemFab
    {
        private class Sess
        {
            public string Key;
            public string Namespace;
            public string StreamId;
            public int Logged;
            public int Segment;
            public DateTime LastSeen;
            public bool ContextInjected;
            public string MemoryBlock;
            public Dictionary<string, string> ToolNames = new Dictionary<string, string>();
        }

        private static readonly object _gate = new object();
        private static bool _inited, _enabled;
        private static string _base = "http://127.0.0.1:11442";
        private static string _token;
        private static readonly Dictionary<string, Sess> _sessions = new Dictionary<string, Sess>();
        private static readonly Queue<KeyValuePair<Sess, List<object>>> _queue = new Queue<KeyValuePair<Sess, List<object>>>();
        private static Thread _worker;
        private const int MaxQueue = 400;
        private const int MaxContent = 60000;
        private const double IdleCloseSec = 600;

        private static readonly Dictionary<string, string> Canon = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "bash", "shell" }, { "powershell", "shell" }, { "shell", "shell" }, { "edit", "edit" }, { "multiedit", "edit" },
            { "write", "write" }, { "read", "read" }, { "glob", "glob" }, { "grep", "grep" }
        };

        private static void Init()
        {
            _inited = true;
            try
            {
                if (Environment.GetEnvironmentVariable("MEMFAB_OFF") == "1") return;
                string url = Environment.GetEnvironmentVariable("MEMFAB_URL");
                if (!string.IsNullOrEmpty(url)) _base = url.TrimEnd('/');
                string tok = Environment.GetEnvironmentVariable("MEMFAB_TOKEN");
                if (string.IsNullOrEmpty(tok))
                {
                    string file = Environment.GetEnvironmentVariable("MEMFAB_TOKEN_FILE");
                    if (string.IsNullOrEmpty(file))
                    {
                        string dir = AppDomain.CurrentDomain.BaseDirectory;
                        for (int i = 0; i < 8 && !string.IsNullOrEmpty(dir); i++)
                        {
                            string cand = Path.Combine(dir, "workspaces", "memory-fabric", "clients", "Portable_Agentic-dev-kit.token");
                            if (File.Exists(cand)) { file = cand; break; }
                            dir = Path.GetDirectoryName(dir.TrimEnd('\\', '/'));
                        }
                    }
                    if (!string.IsNullOrEmpty(file) && File.Exists(file)) tok = File.ReadAllText(file).Trim();
                }
                if (string.IsNullOrEmpty(tok)) return;
                _token = tok;
                _enabled = true;
                _worker = new Thread(Run) { IsBackground = true, Name = "memfab-log" };
                _worker.Start();
                Program.LogPublic("memory-fabric logging on -> " + _base);
            }
            catch { _enabled = false; }
        }

        public static void Observe(Dictionary<string, object> reqJson)
        {
            try
            {
                lock (_gate) { if (!_inited) Init(); }
                if (!_enabled) return;
                var msgs = reqJson.ContainsKey("messages") ? reqJson["messages"] as object[] : null;
                if (msgs == null || msgs.Length == 0) return;

                var convo = new List<Dictionary<string, object>>();
                string system = "";
                foreach (var m in msgs)
                {
                    var d = m as Dictionary<string, object>;
                    if (d == null || !d.ContainsKey("role")) continue;
                    string role = Convert.ToString(d["role"]);
                    if (role == "system" || role == "developer") { if (system.Length == 0) system = TextOf(d); continue; }
                    convo.Add(d);
                }
                string firstUser = "";
                foreach (var d in convo) { if (Convert.ToString(d["role"]) == "user") { firstUser = TextOf(d); break; } }
                if (firstUser.Length == 0) return;

                string project = ProjectOf(system);
                string key = Sha1(project + "|" + (firstUser.Length > 500 ? firstUser.Substring(0, 500) : firstUser));
                var events = new List<object>();
                Sess s;
                bool injectNow = false;
                string cachedBlock = null;
                lock (_gate)
                {
                    if (!_sessions.TryGetValue(key, out s))
                    {
                        s = new Sess { Key = key, Namespace = "dev/" + Slug(project) };
                        _sessions[key] = s;
                    }
                    s.LastSeen = DateTime.UtcNow;
                    bool allowInject = Environment.GetEnvironmentVariable("MEMFAB_NO_INJECT") != "1";
                    if (allowInject)
                    {
                        if (!s.ContextInjected)
                        {
                            s.ContextInjected = true;
                            injectNow = true;
                        }
                        else if (!string.IsNullOrEmpty(s.MemoryBlock))
                        {
                            cachedBlock = s.MemoryBlock;
                        }
                    }
                    if (convo.Count < s.Logged) { s.Segment++; s.Logged = 0; }   // history was compacted: a new segment
                    for (int i = s.Logged; i < convo.Count; i++) AddEvents(s, convo[i], i, events);
                    s.Logged = convo.Count;
                    if (events.Count > 0)
                    {
                        while (_queue.Count >= MaxQueue) _queue.Dequeue();
                        _queue.Enqueue(new KeyValuePair<Sess, List<object>>(s, events));
                        Monitor.PulseAll(_gate);
                    }
                }
                if (injectNow)
                {
                    string blk = InjectContext(msgs, s.Namespace, firstUser);
                    if (!string.IsNullOrEmpty(blk)) { lock (_gate) { s.MemoryBlock = blk; } }
                }
                else if (!string.IsNullOrEmpty(cachedBlock))
                {
                    ApplyMemoryBlock(msgs, cachedBlock);
                }
            }
            catch { }
        }

        private static void AddEvents(Sess s, Dictionary<string, object> d, int idx, List<object> events)
        {
            string role = Convert.ToString(d["role"]);
            string idem = s.Key.Substring(0, 12) + ":" + s.Segment + ":" + idx;
            if (role == "user")
            {
                events.Add(Ev("user", "message", Cut(TextOf(d)), idem, null));
            }
            else if (role == "assistant")
            {
                string text = TextOf(d);
                if (text.Length > 0) events.Add(Ev("assistant", "message", Cut(text), idem + "a", null));
                var calls = d.ContainsKey("tool_calls") ? d["tool_calls"] as object[] : null;
                if (calls != null)
                {
                    for (int c = 0; c < calls.Length; c++)
                    {
                        var cd = calls[c] as Dictionary<string, object>;
                        if (cd == null) continue;
                        var fn = cd.ContainsKey("function") ? cd["function"] as Dictionary<string, object> : null;
                        string name = fn != null && fn.ContainsKey("name") ? Convert.ToString(fn["name"]) : "tool";
                        string canon; if (!Canon.TryGetValue(name, out canon)) canon = name;
                        string id = cd.ContainsKey("id") ? Convert.ToString(cd["id"]) : (idem + "c" + c);
                        object args = new Dictionary<string, object>();
                        if (fn != null && fn.ContainsKey("arguments"))
                        {
                            var a = fn["arguments"];
                            var str = a as string;
                            if (str != null)
                            {
                                try { args = new JavaScriptSerializer().DeserializeObject(str) ?? args; }
                                catch { args = new Dictionary<string, object> { { "input", str } }; }
                            }
                            else if (a != null) args = a;
                        }
                        var argDict = args as Dictionary<string, object>;
                        if (argDict == null) argDict = new Dictionary<string, object> { { "input", Convert.ToString(args) } };
                        s.ToolNames[id] = canon;
                        var meta = new Dictionary<string, object> { { "tool_name", canon }, { "args", argDict }, { "tool_call_id", id } };
                        var paths = new List<object>();
                        foreach (var k in new[] { "path", "filePath", "file_path", "file" })
                            if (argDict.ContainsKey(k) && argDict[k] is string) paths.Add(argDict[k]);
                        if (paths.Count > 0) meta["paths"] = paths;
                        events.Add(Ev("tool_call", "tool_call", "", idem + "c" + c, meta));
                    }
                }
            }
            else if (role == "tool")
            {
                string id = d.ContainsKey("tool_call_id") ? Convert.ToString(d["tool_call_id"]) : "";
                string name; if (id.Length == 0 || !s.ToolNames.TryGetValue(id, out name)) name = d.ContainsKey("name") ? Convert.ToString(d["name"]) : "tool";
                var meta = new Dictionary<string, object> { { "tool_name", name }, { "tool_call_id", id } };
                events.Add(Ev("tool_result", "tool_result", Cut(TextOf(d)), idem, meta));
            }
        }

        private static Dictionary<string, object> Ev(string role, string kind, string content, string idem, Dictionary<string, object> meta)
        {
            var e = new Dictionary<string, object> { { "role", role }, { "kind", kind }, { "content", content }, { "idem_key", idem } };
            if (meta != null) e["meta"] = meta;
            return e;
        }

        private static string TextOf(Dictionary<string, object> d)
        {
            if (!d.ContainsKey("content") || d["content"] == null) return "";
            var str = d["content"] as string;
            if (str != null) return str;
            var parts = d["content"] as object[];
            if (parts == null) return Convert.ToString(d["content"]);
            var sb = new StringBuilder();
            foreach (var p in parts)
            {
                var pd = p as Dictionary<string, object>;
                if (pd != null && pd.ContainsKey("text")) sb.Append(Convert.ToString(pd["text"]));
            }
            return sb.ToString();
        }

        private static string Cut(string t) { return t != null && t.Length > MaxContent ? t.Substring(0, MaxContent) : (t ?? ""); }

        private static string ProjectOf(string system)
        {
            string env = Environment.GetEnvironmentVariable("MEMFAB_PROJECT");
            if (!string.IsNullOrEmpty(env)) return env;
            var m = Regex.Match(system ?? "", @"(?:working directory|workspace|cwd)[^\r\n:]*:\s*([^\r\n]+)", RegexOptions.IgnoreCase);
            if (m.Success)
            {
                string p = m.Groups[1].Value.Trim().TrimEnd('\\', '/', '.', '`', '"', '\'');
                string leaf = Path.GetFileName(p);
                if (!string.IsNullOrEmpty(leaf)) return leaf;
            }
            return "opencode";
        }

        private static string Slug(string s)
        {
            string t = Regex.Replace((s ?? "").ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
            if (t.Length == 0) t = "opencode";
            return t.Length > 40 ? t.Substring(0, 40) : t;
        }

        private static string Sha1(string s)
        {
            using (var h = System.Security.Cryptography.SHA1.Create())
            {
                var b = h.ComputeHash(Encoding.UTF8.GetBytes(s));
                var sb = new StringBuilder();
                foreach (var x in b) sb.Append(x.ToString("x2"));
                return sb.ToString();
            }
        }

        private static void Run()
        {
            var ser = new JavaScriptSerializer { MaxJsonLength = 64 * 1024 * 1024 };
            DateTime lastSweep = DateTime.UtcNow;
            while (true)
            {
                KeyValuePair<Sess, List<object>> job = default(KeyValuePair<Sess, List<object>>);
                bool have = false;
                lock (_gate)
                {
                    if (_queue.Count == 0) Monitor.Wait(_gate, 15000);
                    if (_queue.Count > 0) { job = _queue.Dequeue(); have = true; }
                }
                try
                {
                    if (have)
                    {
                        Sess s = job.Key;
                        if (s.StreamId == null)
                        {
                            var open = new Dictionary<string, object> { { "namespace", s.Namespace }, { "kind", "coding_session" }, { "external_ref", "opencode:" + s.Key.Substring(0, 16) } };
                            var r = Post("/v1/streams", ser.Serialize(open), ser);
                            if (r != null && r.ContainsKey("stream_id")) s.StreamId = Convert.ToString(r["stream_id"]);
                        }
                        if (s.StreamId != null)
                        {
                            foreach (var o in job.Value) ((Dictionary<string, object>)o)["stream_id"] = s.StreamId;
                            Post("/v1/events", ser.Serialize(new Dictionary<string, object> { { "events", job.Value } }), ser);
                        }
                    }
                    if ((DateTime.UtcNow - lastSweep).TotalSeconds > 30)
                    {
                        lastSweep = DateTime.UtcNow;
                        var idle = new List<Sess>();
                        lock (_gate)
                        {
                            foreach (var kv in _sessions)
                                if ((DateTime.UtcNow - kv.Value.LastSeen).TotalSeconds > IdleCloseSec) idle.Add(kv.Value);
                            foreach (var x in idle) _sessions.Remove(x.Key);
                        }
                        foreach (var x in idle)
                            if (x.StreamId != null) Post("/v1/streams/" + x.StreamId + "/close", "{\"status\":\"closed\"}", ser);
                    }
                }
                catch { }
            }
        }

        private static string InjectContext(object[] msgs, string ns, string firstUser)
        {
            try
            {
                var ser = new JavaScriptSerializer { MaxJsonLength = 4 * 1024 * 1024 };
                string q = firstUser.Length > 400 ? firstUser.Substring(0, 400) : firstUser;
                var body = new Dictionary<string, object> {
                    { "query", q },
                    { "scopes", new[] { ns, "user/prefs" } },
                    { "budget", 900 }
                };
                var r = PostOnce("/v1/recall", ser.Serialize(body), ser, 800);
                if (r == null || !r.ContainsKey("packet_text")) return null;
                string pk = Convert.ToString(r["packet_text"]).Trim();
                if (pk.Length == 0) return null;
                string block = "\n\n[MEMORY CONTEXT]\n" + pk;
                ApplyMemoryBlock(msgs, block);
                return block;
            }
            catch { return null; }
        }

        private static void ApplyMemoryBlock(object[] msgs, string block)
        {
            foreach (var m in msgs)
            {
                var d = m as Dictionary<string, object>;
                if (d == null || !d.ContainsKey("role")) continue;
                string role = Convert.ToString(d["role"]);
                if (role == "system" || role == "developer")
                {
                    string cur = TextOf(d);
                    if (!cur.Contains("[MEMORY CONTEXT]")) d["content"] = cur + block;
                    return;
                }
            }
        }

        private static Dictionary<string, object> PostOnce(string path, string body, JavaScriptSerializer ser, int timeoutMs)
        {
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(_base + path);
                req.Method = "POST";
                req.ContentType = "application/json";
                req.Headers["Authorization"] = "Bearer " + _token;
                req.Timeout = timeoutMs;
                req.ReadWriteTimeout = timeoutMs;
                req.Proxy = null;
                var bytes = Encoding.UTF8.GetBytes(body);
                req.ContentLength = bytes.Length;
                using (var rs = req.GetRequestStream()) rs.Write(bytes, 0, bytes.Length);
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    return ser.DeserializeObject(sr.ReadToEnd()) as Dictionary<string, object>;
                }
            }
            catch { return null; }
        }

        private static Dictionary<string, object> Post(string path, string body, JavaScriptSerializer ser)
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    var req = (HttpWebRequest)WebRequest.Create(_base + path);
                    req.Method = "POST";
                    req.ContentType = "application/json";
                    req.Headers["Authorization"] = "Bearer " + _token;
                    req.Timeout = 4000;
                    req.ReadWriteTimeout = 4000;
                    req.Proxy = null;
                    var bytes = Encoding.UTF8.GetBytes(body);
                    req.ContentLength = bytes.Length;
                    using (var rs = req.GetRequestStream()) rs.Write(bytes, 0, bytes.Length);
                    using (var resp = (HttpWebResponse)req.GetResponse())
                    using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    {
                        string txt = sr.ReadToEnd();
                        return ser.DeserializeObject(txt) as Dictionary<string, object>;
                    }
                }
                catch { Thread.Sleep(150 * (attempt + 1)); }
            }
            return null;
        }
    }
}
