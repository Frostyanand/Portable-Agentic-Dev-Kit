using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace PortableMcp
{
    internal static class JsonUtil
    {
        private static JavaScriptSerializer CreateSerializer()
        {
            var js = new JavaScriptSerializer();
            js.MaxJsonLength = 64 * 1024 * 1024;
            return js;
        }

        public static Dictionary<string, object> ParseObject(string json)
        {
            var js = CreateSerializer();
            var obj = js.DeserializeObject(json) as Dictionary<string, object>;
            if (obj == null)
            {
                throw new ArgumentException("Expected JSON object");
            }
            return obj;
        }

        public static object TryParseAny(string json)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(json)) return null;
                return CreateSerializer().DeserializeObject(json);
            }
            catch
            {
                return null;
            }
        }

        public static string Serialize(object obj)
        {
            return CreateSerializer().Serialize(obj);
        }

        public static string GetStr(Dictionary<string, object> d, string key, string defVal = "")
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return defVal;
            return Convert.ToString(d[key]);
        }

        public static int GetInt(Dictionary<string, object> d, string key, int defVal)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return defVal;
            try { return Convert.ToInt32(d[key]); } catch { return defVal; }
        }

        public static bool GetBool(Dictionary<string, object> d, string key, bool defVal)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return defVal;
            try
            {
                if (d[key] is bool) return (bool)d[key];
                return string.Equals(Convert.ToString(d[key]), "true", StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return defVal;
            }
        }

        public static List<string> GetStrList(Dictionary<string, object> d, string key)
        {
            var list = new List<string>();
            if (d == null || !d.ContainsKey(key) || d[key] == null) return list;
            var arr = d[key] as object[];
            if (arr != null)
            {
                foreach (var item in arr)
                {
                    if (item != null) list.Add(Convert.ToString(item));
                }
                return list;
            }
            var al = d[key] as System.Collections.ArrayList;
            if (al != null)
            {
                foreach (var item in al)
                {
                    if (item != null) list.Add(Convert.ToString(item));
                }
            }
            return list;
        }

        public static Dictionary<string, object> GetDict(Dictionary<string, object> d, string key)
        {
            if (d == null || !d.ContainsKey(key)) return null;
            return d[key] as Dictionary<string, object>;
        }
    }

    internal static class ProcUtil
    {
        public static string QuoteArg(string arg)
        {
            if (arg == null) return "\"\"";
            if (arg.Length == 0) return "\"\"";
            bool needsQuotes = false;
            foreach (char c in arg)
            {
                if (char.IsWhiteSpace(c) || c == '"' || c == '\\')
                {
                    needsQuotes = true;
                    break;
                }
            }
            if (!needsQuotes) return arg;

            var sb = new StringBuilder();
            sb.Append('"');
            int backslashes = 0;
            foreach (char c in arg)
            {
                if (c == '\\')
                {
                    backslashes++;
                }
                else if (c == '"')
                {
                    sb.Append('\\', backslashes * 2 + 1);
                    sb.Append('"');
                    backslashes = 0;
                }
                else
                {
                    if (backslashes > 0)
                    {
                        sb.Append('\\', backslashes);
                        backslashes = 0;
                    }
                    sb.Append(c);
                }
            }
            if (backslashes > 0) sb.Append('\\', backslashes * 2);
            sb.Append('"');
            return sb.ToString();
        }

        public static string JoinArgs(IEnumerable<string> args)
        {
            var parts = new List<string>();
            foreach (var a in args) parts.Add(QuoteArg(a));
            return string.Join(" ", parts.ToArray());
        }

        public static void KillTree(int pid)
        {
            try
            {
                var psi = new ProcessStartInfo("taskkill.exe", "/F /T /PID " + pid)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                using (var p = Process.Start(psi))
                {
                    p.WaitForExit(5000);
                }
            }
            catch
            {
                try
                {
                    using (var p = Process.GetProcessById(pid))
                    {
                        p.Kill();
                    }
                }
                catch { }
            }
        }

        public static Dictionary<string, object> RunCapture(
            string exe,
            IEnumerable<string> args,
            string workDir,
            Dictionary<string, string> envVars,
            int timeoutMs)
        {
            var sw = Stopwatch.StartNew();
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = JoinArgs(args),
                WorkingDirectory = string.IsNullOrWhiteSpace(workDir) ? Environment.CurrentDirectory : workDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = new UTF8Encoding(false),
                StandardErrorEncoding = new UTF8Encoding(false)
            };

            if (envVars != null)
            {
                foreach (var kv in envVars)
                {
                    psi.EnvironmentVariables[kv.Key] = kv.Value;
                }
            }

            var outSb = new StringBuilder();
            var errSb = new StringBuilder();
            bool timedOut = false;
            int exitCode = -1;

            using (var proc = new Process { StartInfo = psi })
            using (var outDone = new ManualResetEventSlim(false))
            using (var errDone = new ManualResetEventSlim(false))
            {
                proc.OutputDataReceived += (s, e) =>
                {
                    if (e.Data == null) outDone.Set();
                    else lock (outSb) { if (outSb.Length < 512 * 1024) outSb.AppendLine(e.Data); }
                };
                proc.ErrorDataReceived += (s, e) =>
                {
                    if (e.Data == null) errDone.Set();
                    else lock (errSb) { if (errSb.Length < 256 * 1024) errSb.AppendLine(e.Data); }
                };

                proc.Start();
                proc.BeginOutputReadLine();
                proc.BeginErrorReadLine();

                if (!proc.WaitForExit(timeoutMs))
                {
                    timedOut = true;
                    KillTree(proc.Id);
                    proc.WaitForExit(3000);
                }
                else
                {
                    exitCode = proc.ExitCode;
                }

                outDone.Wait(2000);
                errDone.Wait(2000);
            }

            sw.Stop();
            return new Dictionary<string, object>
            {
                { "exit_code", exitCode },
                { "timed_out", timedOut },
                { "elapsed_ms", sw.ElapsedMilliseconds },
                { "stdout", outSb.ToString().TrimEnd('\r', '\n') },
                { "stderr", errSb.ToString().TrimEnd('\r', '\n') }
            };
        }
    }

    internal sealed class McpServer
    {
        private readonly string _kitRoot;
        private readonly string _defaultWorkspace;
        private readonly string _logPath;
        private readonly bool _debugStderr;
        private readonly object _outLock = new object();
        private readonly object _logLock = new object();
        private StreamWriter _stdout;

        public McpServer(string kitRoot, string defaultWorkspace, string logPath, bool debugStderr)
        {
            _kitRoot = kitRoot;
            _defaultWorkspace = defaultWorkspace;
            _logPath = logPath;
            _debugStderr = debugStderr;
        }

        private string BinPath(string name)
        {
            return Path.Combine(_kitRoot, "agent", "bin", name);
        }

        private string ScriptPath(string name)
        {
            return Path.Combine(_kitRoot, "scripts", name);
        }

        private void Log(string msg)
        {
            var line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + msg;
            lock (_logLock)
            {
                try
                {
                    var dir = Path.GetDirectoryName(_logPath);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                    File.AppendAllText(_logPath, line + Environment.NewLine, new UTF8Encoding(false));
                }
                catch { }
                if (_debugStderr)
                {
                    try { Console.Error.WriteLine(line); } catch { }
                }
            }
        }

        private void WriteJsonLine(object payload)
        {
            var line = JsonUtil.Serialize(payload);
            lock (_outLock)
            {
                _stdout.WriteLine(line);
                _stdout.Flush();
            }
        }

        private void SendResult(object id, object result)
        {
            WriteJsonLine(new Dictionary<string, object>
            {
                { "jsonrpc", "2.0" },
                { "id", id },
                { "result", result }
            });
        }

        private void SendError(object id, int code, string message, object data = null)
        {
            var err = new Dictionary<string, object>
            {
                { "code", code },
                { "message", message }
            };
            if (data != null) err["data"] = data;
            WriteJsonLine(new Dictionary<string, object>
            {
                { "jsonrpc", "2.0" },
                { "id", id },
                { "error", err }
            });
        }

        private string ResolveWorkspace(Dictionary<string, object> args, bool createIfMissing)
        {
            string raw = JsonUtil.GetStr(args, "workspace", _defaultWorkspace);
            if (string.IsNullOrWhiteSpace(raw))
            {
                raw = Path.Combine(_kitRoot, "workspace");
            }
            string full = Path.GetFullPath(raw.Trim());
            string norm = full.TrimEnd('\\', '/');

            // Reject drive roots and OS critical directories
            if (norm.Length <= 3 && norm.EndsWith(":"))
            {
                throw new ArgumentException("Refusing drive root as workspace: " + full);
            }
            string[] forbidden = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
            };
            foreach (var f in forbidden)
            {
                if (!string.IsNullOrWhiteSpace(f))
                {
                    string ff = Path.GetFullPath(f).TrimEnd('\\', '/');
                    if (string.Equals(norm, ff, StringComparison.OrdinalIgnoreCase) ||
                        norm.StartsWith(ff + "\\", StringComparison.OrdinalIgnoreCase))
                    {
                        throw new ArgumentException("Refusing system directory as workspace: " + full);
                    }
                }
            }

            if (!Directory.Exists(full))
            {
                if (createIfMissing) Directory.CreateDirectory(full);
                else throw new DirectoryNotFoundException("Workspace does not exist: " + full);
            }
            return full;
        }

        private string ComputeMemoryDir(string workspaceFullPath)
        {
            string leaf = Path.GetFileName(workspaceFullPath.TrimEnd('\\', '/'));
            if (string.IsNullOrWhiteSpace(leaf)) leaf = "workspace";
            leaf = Regex.Replace(leaf, "[^a-zA-Z0-9._-]", "_");
            using (var sha = SHA256.Create())
            {
                byte[] bytes = Encoding.UTF8.GetBytes(workspaceFullPath.ToLowerInvariant());
                byte[] hash = sha.ComputeHash(bytes);
                var sb = new StringBuilder();
                for (int i = 0; i < 4; i++) sb.Append(hash[i].ToString("x2"));
                return Path.Combine(_kitRoot, "agent", "workspace_memory", leaf + "_" + sb.ToString());
            }
        }

        private static string FindBrowserExe()
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string pfx86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            string[] candidates = new[]
            {
                Path.Combine(local, "Google", "Chrome", "Application", "chrome.exe"),
                Path.Combine(pf, "Google", "Chrome", "Application", "chrome.exe"),
                Path.Combine(pfx86, "Microsoft", "Edge", "Application", "msedge.exe"),
                Path.Combine(pf, "Microsoft", "Edge", "Application", "msedge.exe")
            };
            foreach (var c in candidates)
            {
                if (!string.IsNullOrWhiteSpace(c) && File.Exists(c)) return c;
            }
            return "";
        }

        private Dictionary<string, string> BuildWorkspaceEnv(string workspaceFullPath)
        {
            string memDir = ComputeMemoryDir(workspaceFullPath);
            if (!Directory.Exists(memDir)) Directory.CreateDirectory(memDir);
            string qaDb = Path.Combine(memDir, "qa.db");
            var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "PORTABLE_WORKDIR", workspaceFullPath },
                { "PORTABLE_MEMORY_DIR", memDir },
                { "PORTABLE_QA_DB", qaDb },
                { "NO_PROXY", "127.0.0.1,localhost" }
            };
            string browser = FindBrowserExe();
            if (!string.IsNullOrEmpty(browser))
            {
                env["AGENT_BROWSER_EXECUTABLE_PATH"] = browser;
            }
            return env;
        }

        private static bool IsTcpListening(string host, int port)
        {
            try
            {
                using (var client = new TcpClient())
                {
                    var res = client.BeginConnect(host, port, null, null);
                    bool ok = res.AsyncWaitHandle.WaitOne(TimeSpan.FromMilliseconds(350));
                    if (!ok) return false;
                    client.EndConnect(res);
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        private static string TryHttpGet(string url, int timeoutMs)
        {
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "GET";
                req.Timeout = timeoutMs;
                req.Proxy = null;
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    return sr.ReadToEnd();
                }
            }
            catch
            {
                return null;
            }
        }

        private Dictionary<string, object> ToolResult(object payload, bool isError)
        {
            string text = payload is string ? (string)payload : JsonUtil.Serialize(payload);
            return new Dictionary<string, object>
            {
                {
                    "content",
                    new object[]
                    {
                        new Dictionary<string, object>
                        {
                            { "type", "text" },
                            { "text", text }
                        }
                    }
                },
                { "isError", isError }
            };
        }

        private static Dictionary<string, object> MakeSchema(
            Dictionary<string, object> props,
            string[] required)
        {
            var schema = new Dictionary<string, object>
            {
                { "type", "object" },
                { "properties", props ?? new Dictionary<string, object>() }
            };
            if (required != null && required.Length > 0)
            {
                schema["required"] = required;
            }
            return schema;
        }

        private static Dictionary<string, object> Prop(string type, string desc)
        {
            return new Dictionary<string, object>
            {
                { "type", type },
                { "description", desc }
            };
        }

        private static Dictionary<string, object> EnumProp(string desc, params string[] values)
        {
            return new Dictionary<string, object>
            {
                { "type", "string" },
                { "enum", values },
                { "description", desc }
            };
        }

        private static Dictionary<string, object> ArrayProp(string desc)
        {
            return new Dictionary<string, object>
            {
                { "type", "array" },
                { "items", new Dictionary<string, object> { { "type", "string" } } },
                { "description", desc }
            };
        }

        private Dictionary<string, object> ToolDef(string name, string desc, Dictionary<string, object> schema)
        {
            return new Dictionary<string, object>
            {
                { "name", name },
                { "description", desc },
                { "inputSchema", schema }
            };
        }

        private object HandleToolsList()
        {
            var tools = new object[]
            {
                ToolDef(
                    "portable_status",
                    "Inspect Portable Agentic Dev Kit readiness: binaries, local Ollama/proxy ports (11435/11436), downloaded models, browser executable, and optional workspace QA state.",
                    MakeSchema(
                        new Dictionary<string, object>
                        {
                            { "workspace", Prop("string", "Optional project workspace directory to inspect its qa.db and qa-env server state.") }
                        },
                        null
                    )
                ),
                ToolDef(
                    "read_external",
                    "Read-only bounded inspection of any host file outside the workspace via safe-shell read-external.",
                    MakeSchema(
                        new Dictionary<string, object>
                        {
                            { "path", Prop("string", "Absolute or kit-relative path to a readable text file.") },
                            { "start_line", Prop("integer", "1-based start line (default 1).") },
                            { "end_line", Prop("integer", "1-based inclusive end line (default 200).") }
                        },
                        new[] { "path" }
                    )
                ),
                ToolDef(
                    "find_external",
                    "Read-only file discovery across a host directory using a glob pattern via safe-shell find-external.",
                    MakeSchema(
                        new Dictionary<string, object>
                        {
                            { "root", Prop("string", "Root directory to search.") },
                            { "pattern", Prop("string", "Glob pattern such as *.py, *config*, *.json.") },
                            { "max_results", Prop("integer", "Maximum matches to return (default 50).") }
                        },
                        new[] { "root", "pattern" }
                    )
                ),
                ToolDef(
                    "copy_to_workspace",
                    "Safely copy a read-only external file into a project workspace (enforcing destination path stays inside workspace).",
                    MakeSchema(
                        new Dictionary<string, object>
                        {
                            { "workspace", Prop("string", "Target workspace directory.") },
                            { "src", Prop("string", "External source file path.") },
                            { "dest", Prop("string", "Relative destination path inside workspace.") }
                        },
                        new[] { "workspace", "src", "dest" }
                    )
                ),
                ToolDef(
                    "run_safe_command",
                    "Execute a shell command locked inside workspace with destructive-command and external-write bans enforced by safe-shell.exe.",
                    MakeSchema(
                        new Dictionary<string, object>
                        {
                            { "workspace", Prop("string", "Working directory to execute inside.") },
                            { "command", Prop("string", "Command string to run (cmd.exe by default, or PowerShell if powershell=true).") },
                            { "powershell", Prop("boolean", "Use PowerShell instead of cmd.exe (default false).") },
                            { "timeout_sec", Prop("integer", "Execution timeout in seconds (default 60).") }
                        },
                        new[] { "workspace", "command" }
                    )
                ),
                ToolDef(
                    "qa_env_control",
                    "Manage non-blocking local dev server processes scoped to a workspace (start, status, logs, stop) via qa-env.exe.",
                    MakeSchema(
                        new Dictionary<string, object>
                        {
                            { "workspace", Prop("string", "Workspace directory where server code lives.") },
                            { "action", EnumProp("Lifecycle action.", "start", "status", "logs", "stop") },
                            { "cmd", Prop("string", "Command to start server (required for action=start).") },
                            { "port", Prop("integer", "TCP port the server listens on (required for action=start).") },
                            { "health_path", Prop("string", "HTTP health path to probe on start (default '/').") },
                            { "wait_sec", Prop("integer", "Startup readiness timeout in seconds (default 20).") },
                            { "tail", Prop("integer", "Number of log lines to return for action=logs (default 60).") },
                            { "errors_only", Prop("boolean", "Filter logs to error/traceback lines only (default false).") }
                        },
                        new[] { "workspace", "action" }
                    )
                ),
                ToolDef(
                    "qa_api_call",
                    "Send a REST/HTTP request through qa-api.exe with per-project SQLite auth tokens, Base64-safe JSON bodies, and status/substring assertions.",
                    MakeSchema(
                        new Dictionary<string, object>
                        {
                            { "workspace", Prop("string", "Workspace directory for shared qa.db token store.") },
                            { "method", Prop("string", "HTTP method (GET, POST, PUT, PATCH, DELETE).") },
                            { "url", Prop("string", "Target URL (e.g., http://127.0.0.1:18950/api/tasks).") },
                            { "body_json", Prop("string", "Optional JSON request payload.") },
                            { "headers", ArrayProp("Optional HTTP headers in 'Key: Value' format.") },
                            { "login_role", Prop("string", "Synthesize login JSON body from qa.db account for this role.") },
                            { "role", Prop("string", "Attach saved Bearer token for this role from qa.db.") },
                            { "save_token_role", Prop("string", "Extract token from JSON response and persist for this role.") },
                            { "expect_status", Prop("integer", "Expected HTTP status code.") },
                            { "expect_contains", Prop("string", "Expected substring in response body.") }
                        },
                        new[] { "workspace", "method", "url" }
                    )
                ),
                ToolDef(
                    "qa_api_suite",
                    "Run all saved REST API test cases stored in workspace's qa.db against base_url and record the run in qa_runs.",
                    MakeSchema(
                        new Dictionary<string, object>
                        {
                            { "workspace", Prop("string", "Workspace directory whose qa.db holds api_cases.") },
                            { "base_url", Prop("string", "Base URL of running app (e.g., http://127.0.0.1:18950).") }
                        },
                        new[] { "workspace", "base_url" }
                    )
                ),
                ToolDef(
                    "qa_db_op",
                    "Manage per-project SQLite QA state (test accounts, fixtures, API cases, QA run logs, SQL queries) in workspace's qa.db via qa-db.exe.",
                    MakeSchema(
                        new Dictionary<string, object>
                        {
                            { "workspace", Prop("string", "Workspace directory whose qa.db is targeted.") },
                            { "action", EnumProp("SQLite QA operation.", "init", "set-account", "get-account", "list-accounts", "set-fixture", "get-fixture", "add-api-case", "log-run", "query") },
                            { "role", Prop("string", "Account role (set-account, get-account, add-api-case).") },
                            { "email", Prop("string", "Account email (set-account).") },
                            { "password", Prop("string", "Account password (set-account).") },
                            { "username", Prop("string", "Optional username (set-account).") },
                            { "login_url", Prop("string", "Optional login URL (set-account).") },
                            { "notes", Prop("string", "Optional notes (set-account, set-fixture).") },
                            { "name", Prop("string", "Fixture or API case name.") },
                            { "category", Prop("string", "Fixture category (set-fixture).") },
                            { "json_data", Prop("string", "JSON string for set-fixture or request body for add-api-case.") },
                            { "method", Prop("string", "HTTP method for add-api-case.") },
                            { "path", Prop("string", "Endpoint path for add-api-case (e.g., /api/tasks).") },
                            { "expect_status", Prop("integer", "Expected HTTP status for add-api-case.") },
                            { "expect_contains", Prop("string", "Expected substring for add-api-case.") },
                            { "run_type", Prop("string", "Run type for log-run (e.g., browser, unit, api).") },
                            { "target", Prop("string", "Target URL/suite for log-run.") },
                            { "passed", Prop("integer", "Passed count for log-run.") },
                            { "total", Prop("integer", "Total count for log-run.") },
                            { "summary", Prop("string", "Summary text for log-run.") },
                            { "sql", Prop("string", "SELECT SQL query for action=query.") }
                        },
                        new[] { "workspace", "action" }
                    )
                ),
                ToolDef(
                    "qa_browser_cmd",
                    "Run fast headless Chromium/Edge QA via agent-browser.exe (open, snapshot -i, fill, click, eval, errors, console, network, batch, close).",
                    MakeSchema(
                        new Dictionary<string, object>
                        {
                            { "workspace", Prop("string", "Workspace directory context.") },
                            { "args", ArrayProp("Arguments passed directly to agent-browser.exe, e.g. [\"open\", \"http://127.0.0.1:18950/\"] or [\"snapshot\", \"-i\"].") },
                            { "timeout_sec", Prop("integer", "Timeout in seconds (default 60).") }
                        },
                        new[] { "workspace", "args" }
                    )
                ),
                ToolDef(
                    "run_agent_task",
                    "Delegate a bounded autonomous coding, testing, QA, or bug-fixing task to the local model via OpenCode inside a sandboxed workspace. Returns structured output and modified files.",
                    MakeSchema(
                        new Dictionary<string, object>
                        {
                            { "workspace", Prop("string", "Workspace directory to create/run the agent inside (all writes restricted here).") },
                            { "goal", Prop("string", "Clear task instructions or /qa /tdd-fullstack workflow goal.") },
                            { "model", Prop("string", "Ollama model tag (default 'qwen3.5:9b', e.g. 'qwen3.5:9b-think', 'qwen3-coder-next:q4_K_M').") },
                            { "context_files", ArrayProp("Optional external or workspace file paths for read-only context reference.") },
                            { "timeout_sec", Prop("integer", "Hard timeout in seconds (default 300, max 1800).") },
                            { "keep_warm", Prop("boolean", "Keep warm Ollama/Proxy and active qa-env servers alive across calls for faster chained workflows (default true).") }
                        },
                        new[] { "workspace", "goal" }
                    )
                ),
                ToolDef(
                    "portable_stop",
                    "Cleanly stop portable Ollama (11435), Tool Proxy (11436), any tracked qa-env dev servers, and lingering agent-browser processes inside this kit without affecting host services.",
                    MakeSchema(new Dictionary<string, object>(), null)
                )
            };

            return new Dictionary<string, object> { { "tools", tools } };
        }

        private Dictionary<string, object> HandleToolsCall(Dictionary<string, object> p)
        {
            string name = JsonUtil.GetStr(p, "name");
            var args = JsonUtil.GetDict(p, "arguments") ?? new Dictionary<string, object>();
            Log("tools/call " + name);

            try
            {
                switch (name)
                {
                    case "portable_status":
                        return ToolStatus(args);
                    case "read_external":
                        return ToolReadExternal(args);
                    case "find_external":
                        return ToolFindExternal(args);
                    case "copy_to_workspace":
                        return ToolCopyToWorkspace(args);
                    case "run_safe_command":
                        return ToolRunSafeCommand(args);
                    case "qa_env_control":
                        return ToolQaEnvControl(args);
                    case "qa_api_call":
                        return ToolQaApiCall(args);
                    case "qa_api_suite":
                        return ToolQaApiSuite(args);
                    case "qa_db_op":
                        return ToolQaDbOp(args);
                    case "qa_browser_cmd":
                        return ToolQaBrowserCmd(args);
                    case "run_agent_task":
                        return ToolRunAgentTask(args);
                    case "portable_stop":
                        return ToolStop(args);
                    default:
                        return ToolResult(new Dictionary<string, object>
                        {
                            { "ok", false },
                            { "error", "Unknown tool: " + name }
                        }, true);
                }
            }
            catch (Exception ex)
            {
                Log("tools/call ERROR " + name + ": " + ex);
                return ToolResult(new Dictionary<string, object>
                {
                    { "ok", false },
                    { "tool", name },
                    { "error", ex.Message }
                }, true);
            }
        }

        private Dictionary<string, object> ToolStatus(Dictionary<string, object> args)
        {
            string[] bins = new[]
            {
                "opencode.exe", "agent-browser.exe", "sqlite3.exe", "ollama-tool-proxy.exe",
                "safe-shell.exe", "qa-env.exe", "qa-api.exe", "qa-db.exe", "portable-mcp.exe"
            };
            var binStatus = new Dictionary<string, object>();
            foreach (var b in bins)
            {
                binStatus[b] = File.Exists(BinPath(b));
            }
            binStatus["ollama.exe"] = File.Exists(Path.Combine(_kitRoot, "runtime", "ollama.exe"));

            bool ollamaUp = IsTcpListening("127.0.0.1", 11435);
            bool proxyUp = IsTcpListening("127.0.0.1", 11436);

            var models = new List<string>();
            if (ollamaUp)
            {
                var tagsJson = TryHttpGet("http://127.0.0.1:11435/api/tags", 1500);
                var parsed = JsonUtil.TryParseAny(tagsJson) as Dictionary<string, object>;
                if (parsed != null && parsed.ContainsKey("models"))
                {
                    var arr = parsed["models"] as object[];
                    if (arr != null)
                    {
                        foreach (var item in arr)
                        {
                            var md = item as Dictionary<string, object>;
                            if (md != null && md.ContainsKey("name")) models.Add(Convert.ToString(md["name"]));
                        }
                    }
                }
            }
            if (models.Count == 0)
            {
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                string[] libRoots = new[]
                {
                    Path.Combine(_kitRoot, "models", "manifests", "registry.ollama.ai", "library"),
                    Path.Combine(_kitRoot, "models", "manifests-v2", "ollama.com", "library")
                };
                foreach (var libRoot in libRoots)
                {
                    if (!Directory.Exists(libRoot)) continue;
                    foreach (var modelDir in Directory.GetDirectories(libRoot))
                    {
                        string modelName = Path.GetFileName(modelDir);
                        foreach (var tagFile in Directory.GetFiles(modelDir))
                        {
                            string tag = modelName + ":" + Path.GetFileName(tagFile);
                            if (seen.Add(tag)) models.Add(tag);
                        }
                    }
                }
            }

            var result = new Dictionary<string, object>
            {
                { "ok", true },
                { "kit_root", _kitRoot },
                { "ollama_port_11435", ollamaUp },
                { "proxy_port_11436", proxyUp },
                { "browser_exe", FindBrowserExe() },
                { "binaries", binStatus },
                { "models", models }
            };

            string wsRaw = JsonUtil.GetStr(args, "workspace", _defaultWorkspace);
            if (!string.IsNullOrWhiteSpace(wsRaw))
            {
                string ws = ResolveWorkspace(args, false);
                var env = BuildWorkspaceEnv(ws);
                result["workspace"] = ws;
                result["memory_dir"] = env["PORTABLE_MEMORY_DIR"];
                result["qa_db_exists"] = File.Exists(env["PORTABLE_QA_DB"]);
                var st = ProcUtil.RunCapture(BinPath("qa-env.exe"), new[] { "status", "--workdir", ws }, ws, env, 5000);
                var stJson = JsonUtil.TryParseAny(JsonUtil.GetStr(st, "stdout"));
                result["qa_env_status"] = stJson ?? JsonUtil.GetStr(st, "stdout");
            }
            return ToolResult(result, false);
        }

        private Dictionary<string, object> WrapJsonCli(string exe, IEnumerable<string> cliArgs, string workDir, Dictionary<string, string> env, int timeoutMs)
        {
            var run = ProcUtil.RunCapture(exe, cliArgs, workDir, env, timeoutMs);
            string stdout = JsonUtil.GetStr(run, "stdout");
            string stderr = JsonUtil.GetStr(run, "stderr");
            int exitCode = JsonUtil.GetInt(run, "exit_code", -1);
            bool timedOut = JsonUtil.GetBool(run, "timed_out", false);

            var parsed = JsonUtil.TryParseAny(stdout) as Dictionary<string, object>;
            if (parsed != null)
            {
                if (!parsed.ContainsKey("exit_code")) parsed["exit_code"] = exitCode;
                if (timedOut) parsed["timed_out"] = true;
                if (!string.IsNullOrEmpty(stderr) && !parsed.ContainsKey("stderr")) parsed["stderr"] = stderr;
                bool ok = JsonUtil.GetBool(parsed, "ok", exitCode == 0) && !timedOut;
                return ToolResult(parsed, !ok);
            }

            bool isErr = timedOut || exitCode != 0;
            return ToolResult(run, isErr);
        }

        private Dictionary<string, object> ToolReadExternal(Dictionary<string, object> args)
        {
            string path = JsonUtil.GetStr(args, "path");
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("path is required");
            int start = JsonUtil.GetInt(args, "start_line", 1);
            int end = JsonUtil.GetInt(args, "end_line", 200);
            var cli = new[] { "read-external", "--path", path, "--start", start.ToString(), "--end", end.ToString() };
            return WrapJsonCli(BinPath("safe-shell.exe"), cli, _kitRoot, null, 15000);
        }

        private Dictionary<string, object> ToolFindExternal(Dictionary<string, object> args)
        {
            string root = JsonUtil.GetStr(args, "root");
            string pattern = JsonUtil.GetStr(args, "pattern");
            if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(pattern))
                throw new ArgumentException("root and pattern are required");
            int max = JsonUtil.GetInt(args, "max_results", 50);
            var cli = new[] { "find-external", "--root", root, "--pattern", pattern, "--max", max.ToString() };
            return WrapJsonCli(BinPath("safe-shell.exe"), cli, _kitRoot, null, 20000);
        }

        private Dictionary<string, object> ToolCopyToWorkspace(Dictionary<string, object> args)
        {
            string ws = ResolveWorkspace(args, true);
            string src = JsonUtil.GetStr(args, "src");
            string dest = JsonUtil.GetStr(args, "dest");
            if (string.IsNullOrWhiteSpace(src) || string.IsNullOrWhiteSpace(dest))
                throw new ArgumentException("src and dest are required");
            var env = BuildWorkspaceEnv(ws);
            var cli = new[] { "copy-in", "--workdir", ws, "--src", src, "--dest", dest };
            return WrapJsonCli(BinPath("safe-shell.exe"), cli, ws, env, 15000);
        }

        private Dictionary<string, object> ToolRunSafeCommand(Dictionary<string, object> args)
        {
            string ws = ResolveWorkspace(args, true);
            string cmd = JsonUtil.GetStr(args, "command");
            if (string.IsNullOrWhiteSpace(cmd)) throw new ArgumentException("command is required");
            bool ps = JsonUtil.GetBool(args, "powershell", false);
            int timeoutSec = Math.Max(1, Math.Min(600, JsonUtil.GetInt(args, "timeout_sec", 60)));
            var env = BuildWorkspaceEnv(ws);
            var cli = new List<string> { "exec", "--workdir", ws, "--timeout", timeoutSec.ToString() };
            if (ps) cli.Add("--ps");
            cli.Add("--cmd");
            cli.Add(cmd);
            return WrapJsonCli(BinPath("safe-shell.exe"), cli, ws, env, (timeoutSec + 10) * 1000);
        }

        private Dictionary<string, object> ToolQaEnvControl(Dictionary<string, object> args)
        {
            string ws = ResolveWorkspace(args, true);
            string action = JsonUtil.GetStr(args, "action").ToLowerInvariant();
            var env = BuildWorkspaceEnv(ws);
            var cli = new List<string> { action, "--workdir", ws };

            if (action == "start")
            {
                string cmd = JsonUtil.GetStr(args, "cmd");
                int port = JsonUtil.GetInt(args, "port", 0);
                if (string.IsNullOrWhiteSpace(cmd) || port <= 0)
                    throw new ArgumentException("cmd and port > 0 are required for action=start");
                cli.Add("--cmd"); cli.Add(cmd);
                cli.Add("--port"); cli.Add(port.ToString());
                string hp = JsonUtil.GetStr(args, "health_path", "/");
                int waitSec = JsonUtil.GetInt(args, "wait_sec", 20);
                cli.Add("--health-path"); cli.Add(hp);
                cli.Add("--wait"); cli.Add(waitSec.ToString());
                return WrapJsonCli(BinPath("qa-env.exe"), cli, ws, env, (waitSec + 15) * 1000);
            }
            if (action == "logs")
            {
                int tail = JsonUtil.GetInt(args, "tail", 60);
                cli.Add("--tail"); cli.Add(tail.ToString());
                if (JsonUtil.GetBool(args, "errors_only", false)) cli.Add("--errors-only");
            }
            return WrapJsonCli(BinPath("qa-env.exe"), cli, ws, env, 15000);
        }

        private Dictionary<string, object> ToolQaApiCall(Dictionary<string, object> args)
        {
            string ws = ResolveWorkspace(args, true);
            string method = JsonUtil.GetStr(args, "method");
            string url = JsonUtil.GetStr(args, "url");
            if (string.IsNullOrWhiteSpace(method) || string.IsNullOrWhiteSpace(url))
                throw new ArgumentException("method and url are required");

            var env = BuildWorkspaceEnv(ws);
            ProcUtil.RunCapture(BinPath("qa-db.exe"), new[] { "init", "--db", env["PORTABLE_QA_DB"] }, ws, env, 10000);

            var cli = new List<string> { "call", "--db", env["PORTABLE_QA_DB"], "--method", method, "--url", url };
            string bodyJson = JsonUtil.GetStr(args, "body_json");
            if (!string.IsNullOrEmpty(bodyJson))
            {
                cli.Add("--body-b64");
                cli.Add(Convert.ToBase64String(Encoding.UTF8.GetBytes(bodyJson)));
            }
            foreach (var h in JsonUtil.GetStrList(args, "headers"))
            {
                cli.Add("--header"); cli.Add(h);
            }
            string loginRole = JsonUtil.GetStr(args, "login_role");
            if (!string.IsNullOrEmpty(loginRole)) { cli.Add("--login-role"); cli.Add(loginRole); }
            string role = JsonUtil.GetStr(args, "role");
            if (!string.IsNullOrEmpty(role)) { cli.Add("--role"); cli.Add(role); }
            string saveRole = JsonUtil.GetStr(args, "save_token_role");
            if (!string.IsNullOrEmpty(saveRole)) { cli.Add("--save-token-role"); cli.Add(saveRole); }
            int expectStatus = JsonUtil.GetInt(args, "expect_status", 0);
            if (expectStatus > 0) { cli.Add("--expect-status"); cli.Add(expectStatus.ToString()); }
            string expectContains = JsonUtil.GetStr(args, "expect_contains");
            if (!string.IsNullOrEmpty(expectContains)) { cli.Add("--expect-contains"); cli.Add(expectContains); }

            return WrapJsonCli(BinPath("qa-api.exe"), cli, ws, env, 30000);
        }

        private Dictionary<string, object> ToolQaApiSuite(Dictionary<string, object> args)
        {
            string ws = ResolveWorkspace(args, true);
            string baseUrl = JsonUtil.GetStr(args, "base_url");
            if (string.IsNullOrWhiteSpace(baseUrl)) throw new ArgumentException("base_url is required");
            var env = BuildWorkspaceEnv(ws);
            ProcUtil.RunCapture(BinPath("qa-db.exe"), new[] { "init", "--db", env["PORTABLE_QA_DB"] }, ws, env, 10000);
            var cli = new[] { "suite", "--db", env["PORTABLE_QA_DB"], "--base-url", baseUrl };
            return WrapJsonCli(BinPath("qa-api.exe"), cli, ws, env, 60000);
        }

        private Dictionary<string, object> ToolQaDbOp(Dictionary<string, object> args)
        {
            string ws = ResolveWorkspace(args, true);
            string action = JsonUtil.GetStr(args, "action").ToLowerInvariant();
            var env = BuildWorkspaceEnv(ws);
            string db = env["PORTABLE_QA_DB"];

            if (action != "init")
            {
                ProcUtil.RunCapture(BinPath("qa-db.exe"), new[] { "init", "--db", db }, ws, env, 10000);
            }

            var cli = new List<string> { action, "--db", db };
            Action<string, string> opt = (flag, key) =>
            {
                string val = JsonUtil.GetStr(args, key);
                if (!string.IsNullOrEmpty(val)) { cli.Add(flag); cli.Add(val); }
            };

            switch (action)
            {
                case "init":
                case "list-accounts":
                    break;
                case "set-account":
                    opt("--role", "role"); opt("--email", "email"); opt("--password", "password");
                    opt("--username", "username"); opt("--login-url", "login_url"); opt("--notes", "notes");
                    break;
                case "get-account":
                    opt("--role", "role");
                    break;
                case "set-fixture":
                    opt("--name", "name"); opt("--category", "category"); opt("--notes", "notes");
                    string fj = JsonUtil.GetStr(args, "json_data");
                    if (!string.IsNullOrEmpty(fj)) { cli.Add("--json"); cli.Add(fj); }
                    break;
                case "get-fixture":
                    opt("--name", "name");
                    break;
                case "add-api-case":
                    opt("--name", "name"); opt("--method", "method"); opt("--path", "path");
                    opt("--role", "role"); opt("--expect-contains", "expect_contains");
                    int es = JsonUtil.GetInt(args, "expect_status", 0);
                    if (es > 0) { cli.Add("--expect-status"); cli.Add(es.ToString()); }
                    string cj = JsonUtil.GetStr(args, "json_data");
                    if (!string.IsNullOrEmpty(cj))
                    {
                        cli.Add("--body-b64");
                        cli.Add(Convert.ToBase64String(Encoding.UTF8.GetBytes(cj)));
                    }
                    break;
                case "log-run":
                    opt("--type", "run_type"); opt("--target", "target"); opt("--summary", "summary");
                    cli.Add("--passed"); cli.Add(JsonUtil.GetInt(args, "passed", 0).ToString());
                    cli.Add("--total"); cli.Add(JsonUtil.GetInt(args, "total", 0).ToString());
                    break;
                case "query":
                    opt("--sql", "sql");
                    break;
                default:
                    throw new ArgumentException("Unsupported qa_db_op action: " + action);
            }

            return WrapJsonCli(BinPath("qa-db.exe"), cli, ws, env, 20000);
        }

        private Dictionary<string, object> ToolQaBrowserCmd(Dictionary<string, object> args)
        {
            string ws = ResolveWorkspace(args, true);
            var bArgs = JsonUtil.GetStrList(args, "args");
            if (bArgs.Count == 0) throw new ArgumentException("args array is required");
            int timeoutSec = Math.Max(5, Math.Min(300, JsonUtil.GetInt(args, "timeout_sec", 60)));
            var env = BuildWorkspaceEnv(ws);
            var run = ProcUtil.RunCapture(BinPath("agent-browser.exe"), bArgs, ws, env, timeoutSec * 1000);
            bool ok = !JsonUtil.GetBool(run, "timed_out", false) && JsonUtil.GetInt(run, "exit_code", -1) == 0;
            return ToolResult(run, !ok);
        }

        private static Dictionary<string, long> SnapshotFiles(string dir)
        {
            var map = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var file in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
                {
                    if (file.Contains("\\__pycache__\\") || file.Contains("\\.git\\") || file.Contains("\\node_modules\\"))
                        continue;
                    var fi = new FileInfo(file);
                    map[file] = fi.LastWriteTimeUtc.Ticks ^ (fi.Length * 397L);
                }
            }
            catch { }
            return map;
        }

        private Dictionary<string, object> ToolRunAgentTask(Dictionary<string, object> args)
        {
            string ws = ResolveWorkspace(args, true);
            string goal = JsonUtil.GetStr(args, "goal");
            if (string.IsNullOrWhiteSpace(goal)) throw new ArgumentException("goal is required");
            string model = JsonUtil.GetStr(args, "model", "qwen3.5:9b");
            int timeoutSec = Math.Max(30, Math.Min(1800, JsonUtil.GetInt(args, "timeout_sec", 300)));
            bool keepWarm = JsonUtil.GetBool(args, "keep_warm", true);
            var ctxFiles = JsonUtil.GetStrList(args, "context_files");

            var fullPrompt = new StringBuilder();
            fullPrompt.AppendLine(goal.Trim());
            if (ctxFiles.Count > 0)
            {
                fullPrompt.AppendLine();
                fullPrompt.AppendLine("Read-only reference context files (inspect via safe-shell read-external or copy into workspace via safe-shell copy-in if editing):");
                foreach (var cf in ctxFiles)
                {
                    fullPrompt.AppendLine("- " + cf);
                }
            }

            var env = BuildWorkspaceEnv(ws);
            var before = SnapshotFiles(ws);

            string promptB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(fullPrompt.ToString()));
            string launcher = ScriptPath("launcher.ps1");
            string warmFlags = keepWarm ? " -ReuseWarmServices -KeepWarmOnExit" : "";
            string psScript =
                "$ErrorActionPreference='Continue';" +
                "$p=[System.Text.Encoding]::UTF8.GetString([System.Convert]::FromBase64String('" + promptB64 + "'));" +
                "& " + PsQuote(launcher) + " -Mode LOCAL -LaunchTarget Agent -ModelTag " + PsQuote(model) + " -TargetDir " + PsQuote(ws) + warmFlags + " -Prompt $p;" +
                "exit $LASTEXITCODE";

            string encodedCmd = Convert.ToBase64String(Encoding.Unicode.GetBytes(psScript));
            var run = ProcUtil.RunCapture(
                "powershell.exe",
                new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-EncodedCommand", encodedCmd },
                _kitRoot,
                env,
                timeoutSec * 1000
            );

            var after = SnapshotFiles(ws);
            var changedFiles = new List<string>();
            foreach (var kv in after)
            {
                long oldSig;
                if (!before.TryGetValue(kv.Key, out oldSig) || oldSig != kv.Value)
                {
                    changedFiles.Add(kv.Key.Substring(ws.Length).TrimStart('\\', '/'));
                }
            }
            changedFiles.Sort(StringComparer.OrdinalIgnoreCase);

            string rawOut = StripAnsi(JsonUtil.GetStr(run, "stdout"));
            string rawErr = StripAnsi(JsonUtil.GetStr(run, "stderr"));
            int exitCode = JsonUtil.GetInt(run, "exit_code", -1);
            bool timedOut = JsonUtil.GetBool(run, "timed_out", false);
            bool ok = !timedOut && exitCode == 0;

            var payload = new Dictionary<string, object>
            {
                { "ok", ok },
                { "model", model },
                { "workspace", ws },
                { "qa_db", env["PORTABLE_QA_DB"] },
                { "exit_code", exitCode },
                { "timed_out", timedOut },
                { "elapsed_ms", run["elapsed_ms"] },
                { "changed_files", changedFiles },
                { "output", TailString(rawOut, 16000) },
                { "stderr", TailString(rawErr, 4000) }
            };
            return ToolResult(payload, !ok);
        }

        private Dictionary<string, object> ToolStop(Dictionary<string, object> args)
        {
            string stopScript = ScriptPath("stop.ps1");
            var run = ProcUtil.RunCapture(
                "powershell.exe",
                new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", stopScript, "-Quiet" },
                _kitRoot,
                null,
                20000
            );
            bool ok = !JsonUtil.GetBool(run, "timed_out", false) && JsonUtil.GetInt(run, "exit_code", -1) == 0;
            return ToolResult(new Dictionary<string, object>
            {
                { "ok", ok },
                { "stopped", ok },
                { "elapsed_ms", run["elapsed_ms"] },
                { "stderr", JsonUtil.GetStr(run, "stderr") }
            }, !ok);
        }

        private static string PsQuote(string s)
        {
            return "'" + (s ?? "").Replace("'", "''") + "'";
        }

        private static string StripAnsi(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return Regex.Replace(s, "\x1B\\[[0-9;]*[a-zA-Z]", "");
        }

        private static string TailString(string s, int maxChars)
        {
            if (string.IsNullOrEmpty(s) || s.Length <= maxChars) return s ?? "";
            return "...[truncated]...\n" + s.Substring(s.Length - maxChars);
        }

        public int Run()
        {
            var utf8NoBom = new UTF8Encoding(false);
            Console.InputEncoding = utf8NoBom;
            Console.OutputEncoding = utf8NoBom;
            _stdout = new StreamWriter(Console.OpenStandardOutput(), utf8NoBom) { AutoFlush = true };
            var stdin = new StreamReader(Console.OpenStandardInput(), utf8NoBom);

            Log("Portable MCP Server started. kit_root=" + _kitRoot);

            string line;
            while ((line = stdin.ReadLine()) != null)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;

                Dictionary<string, object> req = null;
                object id = null;
                try
                {
                    req = JsonUtil.ParseObject(line);
                    if (req.ContainsKey("id")) id = req["id"];
                    string method = JsonUtil.GetStr(req, "method");
                    var prms = JsonUtil.GetDict(req, "params") ?? new Dictionary<string, object>();

                    // Notifications have no "id" (except null-id edge cases); handle without replying
                    if (!req.ContainsKey("id"))
                    {
                        Log("Notification: " + method);
                        continue;
                    }

                    switch (method)
                    {
                        case "initialize":
                        {
                            string reqProto = JsonUtil.GetStr(prms, "protocolVersion", "2024-11-05");
                            if (string.IsNullOrWhiteSpace(reqProto)) reqProto = "2024-11-05";
                            var initRes = new Dictionary<string, object>
                            {
                                { "protocolVersion", reqProto },
                                {
                                    "capabilities",
                                    new Dictionary<string, object>
                                    {
                                        { "tools", new Dictionary<string, object> { { "listChanged", false } } }
                                    }
                                },
                                {
                                    "serverInfo",
                                    new Dictionary<string, object>
                                    {
                                        { "name", "portable-agentic-dev-kit" },
                                        { "version", "1.0.0" }
                                    }
                                },
                                {
                                    "instructions",
                                    "Portable Agentic Dev Kit MCP Portal. Use surgical tools (read_external, find_external, copy_to_workspace, run_safe_command, qa_env_control, qa_api_call, qa_api_suite, qa_db_op, qa_browser_cmd) for deterministic operations, or run_agent_task to delegate bounded full-stack coding/QA workflows to local models inside a sandboxed workspace."
                                }
                            };
                            SendResult(id, initRes);
                            break;
                        }
                        case "ping":
                            SendResult(id, new Dictionary<string, object>());
                            break;
                        case "tools/list":
                            SendResult(id, HandleToolsList());
                            break;
                        case "tools/call":
                            SendResult(id, HandleToolsCall(prms));
                            break;
                        case "resources/list":
                            SendResult(id, new Dictionary<string, object> { { "resources", new object[0] } });
                            break;
                        case "prompts/list":
                            SendResult(id, new Dictionary<string, object> { { "prompts", new object[0] } });
                            break;
                        default:
                            SendError(id, -32601, "Method not found: " + method);
                            break;
                    }
                }
                catch (Exception ex)
                {
                    Log("Dispatch error: " + ex);
                    if (id != null || (req != null && req.ContainsKey("id")))
                    {
                        SendError(id, -32603, ex.Message);
                    }
                }
            }

            Log("Portable MCP Server stdin EOF, exiting cleanly.");
            return 0;
        }
    }

    internal static class Program
    {
        private static string DetectKitRoot(string explicitRoot)
        {
            if (!string.IsNullOrWhiteSpace(explicitRoot)) return Path.GetFullPath(explicitRoot);
            string envRoot = Environment.GetEnvironmentVariable("PORTABLE_KIT_ROOT");
            if (!string.IsNullOrWhiteSpace(envRoot) && Directory.Exists(envRoot)) return Path.GetFullPath(envRoot);

            string exeDir = AppDomain.CurrentDomain.BaseDirectory;
            DirectoryInfo cur = new DirectoryInfo(exeDir);
            for (int i = 0; i < 5 && cur != null; i++)
            {
                if (File.Exists(Path.Combine(cur.FullName, "scripts", "launcher.ps1")))
                {
                    return cur.FullName;
                }
                cur = cur.Parent;
            }
            return Environment.CurrentDirectory;
        }

        public static int Main(string[] args)
        {
            string explicitRoot = "";
            string defaultWs = "";
            string logPath = "";
            bool debugStderr = false;

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (a == "--help" || a == "-h")
                {
                    Console.Error.WriteLine("Portable Agentic Dev Kit MCP Server (stdio JSON-RPC 2.0)");
                    Console.Error.WriteLine("Usage: portable-mcp.exe [--kit-root DIR] [--workspace DIR] [--log FILE] [--debug-stderr]");
                    return 0;
                }
                if (a == "--kit-root" && i + 1 < args.Length) { explicitRoot = args[++i]; continue; }
                if (a == "--workspace" && i + 1 < args.Length) { defaultWs = args[++i]; continue; }
                if (a == "--log" && i + 1 < args.Length) { logPath = args[++i]; continue; }
                if (a == "--debug-stderr") { debugStderr = true; continue; }
            }

            string kitRoot = DetectKitRoot(explicitRoot);
            if (string.IsNullOrWhiteSpace(logPath))
            {
                logPath = Path.Combine(kitRoot, "logs", "portable-mcp.log");
            }
            var server = new McpServer(kitRoot, defaultWs, logPath, debugStderr);
            return server.Run();
        }
    }
}
