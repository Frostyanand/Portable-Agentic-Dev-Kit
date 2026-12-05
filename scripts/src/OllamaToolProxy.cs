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
        private static string _logPath = null;
        private static readonly object _logLock = new object();

        static int Main(string[] args)
        {
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--port" && i + 1 < args.Length) int.TryParse(args[++i], out _listenPort);
                else if (args[i] == "--upstream" && i + 1 < args.Length) _upstreamBase = args[++i].TrimEnd('/');
                else if (args[i] == "--log" && i + 1 < args.Length) _logPath = args[++i];
            }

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
            catch (Exception ex)
            {
                Log("HandleRequest error: " + ex);
                try
                {
                    resp.StatusCode = 502;
                    byte[] err = Encoding.UTF8.GetBytes("{\"error\":{\"message\":\"Proxy error: " + EscapeJson(ex.Message) + "\"}}");
                    resp.ContentType = "application/json";
                    resp.OutputStream.Write(err, 0, err.Length);
                    resp.Close();
                }
                catch { }
            }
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
                    upResp = (HttpWebResponse)wex.Response;
                else
                    throw;
            }

            using (upResp)
            {
                resp.StatusCode = (int)upResp.StatusCode;
                if (!string.IsNullOrEmpty(upResp.ContentType))
                    resp.ContentType = upResp.ContentType;
                using (var inStream = upResp.GetResponseStream())
                {
                    if (inStream != null)
                        inStream.CopyTo(resp.OutputStream);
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
            if (!reqModelName.ToLowerInvariant().Contains("deepseek-r1"))
            {
                double curTemp = 1.0;
                bool hasTemp = reqJson.ContainsKey("temperature") && reqJson["temperature"] != null &&
                               double.TryParse(Convert.ToString(reqJson["temperature"]), out curTemp);
                if (!hasTemp || curTemp >= 0.89)
                    reqJson["temperature"] = 0.25;

                double curTopP = 1.0;
                bool hasTopP = reqJson.ContainsKey("top_p") && reqJson["top_p"] != null &&
                               double.TryParse(Convert.ToString(reqJson["top_p"]), out curTopP);
                if (!hasTopP || curTopP >= 0.98)
                    reqJson["top_p"] = 0.85;

                if (!reqJson.ContainsKey("frequency_penalty") || reqJson["frequency_penalty"] == null)
                    reqJson["frequency_penalty"] = 0.05;

                // Disable slow multi-thousand-token <think> blocks on non-tool utility calls (e.g. session title generation)
                if (!hasTools)
                {
                    reqJson["think"] = false;
                    reqJson["reasoning_effort"] = "none";
                }
            }

            // Normalize assistant tool_calls history & prune oversized historical tool outputs
            if (reqJson.ContainsKey("messages") && reqJson["messages"] is object[])
            {
                var msgs = (object[])reqJson["messages"];
                var toolMsgIndices = new List<int>();
                for (int mi = 0; mi < msgs.Length; mi++)
                {
                    var mDict = msgs[mi] as Dictionary<string, object>;
                    if (mDict == null || !mDict.ContainsKey("role")) continue;
                    string role = Convert.ToString(mDict["role"]);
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
                for (int ti = 0; ti < toolMsgIndices.Count - keepRecentTools; ti++)
                {
                    var tDict = msgs[toolMsgIndices[ti]] as Dictionary<string, object>;
                    if (tDict != null && tDict.ContainsKey("content") && tDict["content"] is string)
                    {
                        string tc = (string)tDict["content"];
                        if (tc.Length > 1200)
                        {
                            int omitted = tc.Length - 1000;
                            tDict["content"] = tc.Substring(0, 750) +
                                "\n... [truncated " + omitted + " chars of older tool output] ...\n" +
                                tc.Substring(tc.Length - 250);
                            prunedCount++;
                        }
                    }
                }
                if (prunedCount > 0)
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
                string reqModel = reqJson.ContainsKey("model") ? Convert.ToString(reqJson["model"]) : "qwen2.5-coder:7b";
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

            try
            {
                byte[] initPing = Encoding.UTF8.GetBytes(": keepalive\n\n");
                resp.OutputStream.Write(initPing, 0, initPing.Length);
                resp.OutputStream.Flush();
            }
            catch { }

            var pingTimer = new Timer(delegate
            {
                if (finishedReading) return;
                lock (outLock)
                {
                    if (finishedReading) return;
                    try
                    {
                        byte[] ping = Encoding.UTF8.GetBytes(": keepalive\n\n");
                        resp.OutputStream.Write(ping, 0, ping.Length);
                        resp.OutputStream.Flush();
                    }
                    catch { }
                }
            }, null, 3000, 3000);

            var rawSseLines = new List<string>();
            string modelName = string.IsNullOrEmpty(defaultModel) ? "qwen2.5-coder:7b" : defaultModel;
            string chatId = "chatcmpl-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            long created = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalSeconds;
            var contentBuilder = new StringBuilder();
            var reasoningBuilder = new StringBuilder();
            bool upstreamNativeToolCalls = false;
            bool sawFinishReason = false;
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
                            rawSseLines.Add(line);
                            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
                            string data = line.Substring(5).Trim();
                            if (data == "[DONE]") continue;

                            try
                            {
                                var chunk = ser.DeserializeObject(data) as Dictionary<string, object>;
                                if (chunk == null) continue;
                                if (chunk.ContainsKey("id")) chatId = Convert.ToString(chunk["id"]);
                                if (chunk.ContainsKey("model")) modelName = Convert.ToString(chunk["model"]);
                                if (chunk.ContainsKey("created")) created = Convert.ToInt64(chunk["created"]);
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
                                            sawFinishReason = true;
                                        }
                                        var delta = ch != null && ch.ContainsKey("delta") ? ch["delta"] as Dictionary<string, object> : null;
                                        if (delta != null)
                                        {
                                            var tcs = delta.ContainsKey("tool_calls") ? delta["tool_calls"] as object[] : null;
                                            if (tcs != null && tcs.Length > 0)
                                            {
                                                upstreamNativeToolCalls = true;
                                            }
                                            if (delta.ContainsKey("content") && delta["content"] != null)
                                            {
                                                contentBuilder.Append(Convert.ToString(delta["content"]));
                                            }
                                            if (delta.ContainsKey("reasoning") && delta["reasoning"] != null)
                                            {
                                                reasoningBuilder.Append(Convert.ToString(delta["reasoning"]));
                                            }
                                            if (delta.ContainsKey("reasoning_content") && delta["reasoning_content"] != null)
                                            {
                                                reasoningBuilder.Append(Convert.ToString(delta["reasoning_content"]));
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
                if (!string.IsNullOrEmpty(streamErrMsg) && rawSseLines.Count == 0)
                {
                    Log("Emitting SSE error chunk: " + streamErrMsg);
                    WriteSseChunk(resp.OutputStream, ser, chatId, created, modelName,
                        new Dictionary<string, object> { { "role", "assistant" }, { "content", "[Proxy Error] " + streamErrMsg } }, "stop", null);
                    byte[] errDone = Encoding.UTF8.GetBytes("data: [DONE]\n\n");
                    resp.OutputStream.Write(errDone, 0, errDone.Length);
                    resp.OutputStream.Flush();
                    resp.Close();
                    return;
                }

                if (upstreamNativeToolCalls)
                {
                    Log("Upstream emitted native tool_calls; forwarding SSE untouched.");
                    var sb = new StringBuilder();
                    foreach (var l in rawSseLines)
                    {
                        if (l.Trim() == "data: [DONE]") continue;
                        sb.Append(l).Append('\n');
                    }
                    byte[] rawOut = Encoding.UTF8.GetBytes(sb.ToString());
                    resp.OutputStream.Write(rawOut, 0, rawOut.Length);
                    if (!sawFinishReason)
                    {
                        WriteSseChunk(resp.OutputStream, ser, chatId, created, modelName,
                            new Dictionary<string, object>(), "tool_calls", usageObj);
                    }
                    byte[] doneBytes = Encoding.UTF8.GetBytes("data: [DONE]\n\n");
                    resp.OutputStream.Write(doneBytes, 0, doneBytes.Length);
                    resp.OutputStream.Flush();
                    resp.Close();
                    return;
                }

                string fullContent = contentBuilder.ToString();
                string leadingReasoning = reasoningBuilder.ToString();
                string remainingText;
                var extracted = TryExtractToolCalls(fullContent, allowedTools, ser, out remainingText);

                if (extracted.Count > 0)
                {
                    Log("Normalized " + extracted.Count + " streamed tool call(s) from model content.");

                    var firstDelta = new Dictionary<string, object> { { "role", "assistant" } };
                    if (!string.IsNullOrEmpty(leadingReasoning))
                        firstDelta["reasoning_content"] = leadingReasoning;

                    WriteSseChunk(resp.OutputStream, ser, chatId, created, modelName, firstDelta, null, null);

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

                    byte[] doneBytes = Encoding.UTF8.GetBytes("data: [DONE]\n\n");
                    resp.OutputStream.Write(doneBytes, 0, doneBytes.Length);
                    resp.OutputStream.Flush();
                    resp.Close();
                    return;
                }

                var plainSb = new StringBuilder();
                foreach (var l in rawSseLines)
                {
                    if (l.Trim() == "data: [DONE]") continue;
                    plainSb.Append(l).Append('\n');
                }
                byte[] plainOut = Encoding.UTF8.GetBytes(plainSb.ToString());
                resp.OutputStream.Write(plainOut, 0, plainOut.Length);
                if (!sawFinishReason)
                {
                    WriteSseChunk(resp.OutputStream, ser, chatId, created, modelName,
                        new Dictionary<string, object>(), "stop", usageObj);
                }
                byte[] plainDone = Encoding.UTF8.GetBytes("data: [DONE]\n\n");
                resp.OutputStream.Write(plainDone, 0, plainDone.Length);
                resp.OutputStream.Flush();
                resp.Close();
            }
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
}
