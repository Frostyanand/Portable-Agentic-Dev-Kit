using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace PortableQaKit
{
    internal static class Program
    {
        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 64 * 1024 * 1024 };

        static int Main(string[] args)
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            ServicePointManager.DefaultConnectionLimit = 32;
            ServicePointManager.Expect100Continue = false;

            string exeName = "";
            try { exeName = Path.GetFileNameWithoutExtension(Environment.GetCommandLineArgs()[0]).ToLowerInvariant(); } catch { }

            string tool = "";
            int offset = 0;
            if (exeName == "safe-shell" || exeName == "qa-env" || exeName == "qa-api" || exeName == "qa-db")
            {
                tool = exeName;
            }
            else if (args.Length > 0)
            {
                tool = args[0].ToLowerInvariant();
                offset = 1;
            }
            else
            {
                PrintRootHelp();
                return 1;
            }

            var rest = new List<string>();
            for (int i = offset; i < args.Length; i++) rest.Add(args[i]);

            try
            {
                switch (tool)
                {
                    case "safe-shell": return SafeShellTool.Run(rest.ToArray());
                    case "qa-env":     return QaEnvTool.Run(rest.ToArray());
                    case "qa-api":     return QaApiTool.Run(rest.ToArray());
                    case "qa-db":      return QaDbTool.Run(rest.ToArray());
                    default:
                        PrintRootHelp();
                        return 1;
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(Json.Serialize(new Dictionary<string, object>
                {
                    { "ok", false },
                    { "tool", tool },
                    { "error", ex.Message }
                }));
                return 1;
            }
        }

        private static void PrintRootHelp()
        {
            Console.WriteLine("PortableQaKit CLI: safe-shell | qa-env | qa-api | qa-db");
        }

        internal static string GetArg(string[] args, string key, string def = "")
        {
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (args[i] == key) return args[i + 1];
            }
            return def;
        }

        internal static string GetArgAny(string[] args, string def, params string[] keys)
        {
            foreach (string k in keys)
            {
                string val = GetArg(args, k, null);
                if (val != null) return val;
            }
            return def;
        }

        internal static List<string> GetMultiArg(string[] args, string key)
        {
            var list = new List<string>();
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (args[i] == key) list.Add(args[i + 1]);
            }
            return list;
        }

        internal static bool HasFlag(string[] args, string flag)
        {
            foreach (var a in args) if (a == flag) return true;
            return false;
        }

        internal static string ResolveWorkdir(string explicitWorkdir)
        {
            string raw = !string.IsNullOrWhiteSpace(explicitWorkdir)
                ? explicitWorkdir
                : (Environment.GetEnvironmentVariable("PORTABLE_WORKDIR") ?? Environment.CurrentDirectory);
            return Path.GetFullPath(raw).TrimEnd('\\', '/');
        }

        internal static bool IsPathInside(string candidateFull, string rootFull)
        {
            string c = Path.GetFullPath(candidateFull).TrimEnd('\\', '/');
            string r = Path.GetFullPath(rootFull).TrimEnd('\\', '/');
            if (string.Equals(c, r, StringComparison.OrdinalIgnoreCase)) return true;
            return c.StartsWith(r + "\\", StringComparison.OrdinalIgnoreCase);
        }

        internal static string Truncate(string s, int maxLen)
        {
            if (string.IsNullOrEmpty(s) || s.Length <= maxLen) return s ?? "";
            int head = (int)(maxLen * 0.6);
            int tail = maxLen - head - 80;
            if (tail < 0) tail = 0;
            return s.Substring(0, head) + "\n... [truncated " + (s.Length - head - tail) + " chars] ...\n" + s.Substring(s.Length - tail);
        }

        internal static string FindExeBesideSelf(string fileName)
        {
            string dir = Path.GetDirectoryName(typeof(Program).Assembly.Location);
            string cand = Path.Combine(dir, fileName);
            if (File.Exists(cand)) return cand;
            return fileName;
        }
    }

    internal static class SafeShellTool
    {
        public static int Run(string[] args)
        {
            if (args.Length == 0 || args[0] == "--help" || args[0] == "-h" || Program.HasFlag(args, "--help") || Program.HasFlag(args, "-h"))
            {
                Console.WriteLine("Usage:");
                Console.WriteLine("  safe-shell exec [--workdir DIR] [--timeout SEC] [--ps] --cmd \"COMMAND\"");
                Console.WriteLine("  safe-shell read-external --path FILE [--start 1] [--end 200]");
                Console.WriteLine("  safe-shell find-external --root DIR --pattern GLOB [--max 50]");
                Console.WriteLine("  safe-shell copy-in [--workdir DIR] --src EXTERNAL_FILE --dest REL_PATH_IN_WORKDIR");
                return args.Length == 0 ? 1 : 0;
            }

            string sub = args[0].ToLowerInvariant();
            string workdir = Program.ResolveWorkdir(Program.GetArg(args, "--workdir"));

            switch (sub)
            {
                case "read-external": return DoReadExternal(args);
                case "find-external": return DoFindExternal(args);
                case "copy-in":       return DoCopyIn(args, workdir);
                case "exec":          return DoExec(args, workdir);
                default:
                    Console.Error.WriteLine("Unknown safe-shell subcommand: " + sub);
                    return 1;
            }
        }

        private static int DoReadExternal(string[] args)
        {
            string path = Program.GetArg(args, "--path");
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("--path is required");
            string full = Path.GetFullPath(path);
            if (!File.Exists(full)) throw new FileNotFoundException("File not found: " + full);

            int start = 1, end = 250;
            int.TryParse(Program.GetArg(args, "--start", "1"), out start);
            int.TryParse(Program.GetArg(args, "--end", "250"), out end);
            if (start < 1) start = 1;
            if (end < start) end = start + 249;

            var lines = File.ReadAllLines(full, Encoding.UTF8);
            int actualEnd = Math.Min(end, lines.Length);
            var sb = new StringBuilder();
            for (int i = start - 1; i < actualEnd; i++)
            {
                sb.Append(i + 1).Append(": ").AppendLine(lines[i]);
            }

            Console.WriteLine(new JavaScriptSerializer().Serialize(new Dictionary<string, object>
            {
                { "ok", true },
                { "path", full },
                { "total_lines", lines.Length },
                { "start", start },
                { "end", actualEnd },
                { "content", Program.Truncate(sb.ToString(), 12000) }
            }));
            return 0;
        }

        private static int DoFindExternal(string[] args)
        {
            string root = Program.GetArg(args, "--root", ".");
            string pattern = Program.GetArg(args, "--pattern", "*");
            int max = 50;
            int.TryParse(Program.GetArg(args, "--max", "50"), out max);
            if (max < 1) max = 50;

            string fullRoot = Path.GetFullPath(root);
            if (!Directory.Exists(fullRoot)) throw new DirectoryNotFoundException("Directory not found: " + fullRoot);

            var matches = new List<string>();
            var stack = new Stack<string>();
            stack.Push(fullRoot);
            while (stack.Count > 0 && matches.Count < max)
            {
                string cur = stack.Pop();
                try
                {
                    foreach (string f in Directory.GetFiles(cur, pattern))
                    {
                        matches.Add(f);
                        if (matches.Count >= max) break;
                    }
                    foreach (string d in Directory.GetDirectories(cur))
                    {
                        string name = Path.GetFileName(d);
                        if (name.Equals(".git", StringComparison.OrdinalIgnoreCase) ||
                            name.Equals("node_modules", StringComparison.OrdinalIgnoreCase) ||
                            name.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase) ||
                            name.Equals("$Recycle.Bin", StringComparison.OrdinalIgnoreCase))
                            continue;
                        stack.Push(d);
                    }
                }
                catch { }
            }

            Console.WriteLine(new JavaScriptSerializer().Serialize(new Dictionary<string, object>
            {
                { "ok", true },
                { "root", fullRoot },
                { "pattern", pattern },
                { "count", matches.Count },
                { "files", matches.ToArray() }
            }));
            return 0;
        }

        private static int DoCopyIn(string[] args, string workdir)
        {
            string src = Program.GetArg(args, "--src");
            string destRel = Program.GetArg(args, "--dest");
            if (string.IsNullOrWhiteSpace(src) || string.IsNullOrWhiteSpace(destRel))
                throw new ArgumentException("--src and --dest are required");

            string srcFull = Path.GetFullPath(src);
            if (!File.Exists(srcFull)) throw new FileNotFoundException("Source file not found: " + srcFull);

            if (Path.IsPathRooted(destRel))
                throw new UnauthorizedAccessException("--dest must be a relative path inside workdir: " + workdir);

            string destFull = Path.GetFullPath(Path.Combine(workdir, destRel));
            if (!Program.IsPathInside(destFull, workdir))
                throw new UnauthorizedAccessException("Blocked path escape outside workdir: " + destFull);

            string parent = Path.GetDirectoryName(destFull);
            if (!Directory.Exists(parent)) Directory.CreateDirectory(parent);
            File.Copy(srcFull, destFull, true);

            Console.WriteLine(new JavaScriptSerializer().Serialize(new Dictionary<string, object>
            {
                { "ok", true },
                { "src", srcFull },
                { "dest", destFull },
                { "bytes", new FileInfo(destFull).Length }
            }));
            return 0;
        }

        internal static bool ValidateCommandSafety(string cmd, string workdir, out string reason)
        {
            reason = "";
            if (string.IsNullOrWhiteSpace(cmd)) { reason = "Empty command"; return false; }

            string[] hardBanned = new[]
            {
                @"(?i)\bformat(?:\.com)?\s+[a-z]:",
                @"(?i)\bdiskpart\b",
                @"(?i)\bbcdedit\b",
                @"(?i)\bvssadmin\b",
                @"(?i)\bcipher\s+/w",
                @"(?i)\btakeown\b",
                @"(?i)\bicacls\b",
                @"(?i)\breg(?:\.exe)?\s+(?:delete|add)\b",
                @"(?i)\bschtasks\b",
                @"(?i)\bshutdown\b",
                @"(?i)\b(?:restart|stop)-computer\b",
                @"(?i)\bnet\s+(?:user|localgroup)\b",
                @"(?i)\bwmic\b.*\bdelete\b",
                @"(?i)\bsc(?:\.exe)?\s+delete\b",
                @"(?i)\bpowershell(?:\.exe)?\b[^\r\n]*\s-(?:enc|encodedcommand)\b",
                @"(?i)\brm\s+-[a-z]*[rf][a-z]*\s+(?:/|~|\*|[a-z]:[/\\]|\.\.)",
                @"(?i)\b(?:rmdir|rd)\s+/s\b[^\r\n]*(?:[/\\]|\.\.|[a-z]:)",
                @"(?i)\bdel\s+/(?:f|s|q)[^\r\n]*(?:[a-z]:[/\\]|\.\.)",
                @"(?i)\bremove-item\b[^\r\n]*(?:\.\.|[a-z]:[/\\]|\$env:|\$home|~)",
                @"(?i)\b(?:erase|cleanmgr|sfc|chkdsk)\b",
                @"(?i)\b(?:python|python3|py)\b[^\r\n]*\s-c\b",
                @"(?i)\bnode(?:\.exe)?\b[^\r\n]*\s(?:-e|--eval)\b",
                @"(?i)\\\\[^\s\\]+\\[^\s\\]+",
                @"(?i)\b(?:ri|mi|cpi|sc|rm)\b\s+[^\r\n]*(?:\.\.|[a-z]:[/\\]|\$env:|\$home|%[a-z_]+%|~)"
            };

            foreach (string pat in hardBanned)
            {
                if (Regex.IsMatch(cmd, pat))
                {
                    reason = "Blocked destructive or privileged command pattern: " + pat;
                    return false;
                }
            }

            // Detect explicit absolute Windows drive targets in destructive/write operations pointing outside workdir
            var writeCmdMatch = Regex.Match(cmd, @"(?i)\b(del|erase|rmdir|rd|move|ren|rename|copy|xcopy|robocopy|remove-item|move-item|copy-item|set-content|add-content|out-file|new-item|ri|mi|cpi|sc)\b");
            bool hasRedirect = Regex.IsMatch(cmd, @"(?:^|[^0-9])>>?\s*(?:""([a-zA-Z]:[/\\][^""]+)""|'([a-zA-Z]:[/\\][^']+)'|([a-zA-Z]:[/\\][^""'\s;|&>]+)|(\.\.))");
            if (hasRedirect)
            {
                foreach (Match m in Regex.Matches(cmd, @"(?:^|[^0-9])>>?\s*(?:""([a-zA-Z]:[/\\][^""]+)""|'([a-zA-Z]:[/\\][^']+)'|([a-zA-Z]:[/\\][^""'\s;|&>]+)|(\.\.[^""'\s]*))"))
                {
                    string tgt = m.Groups[1].Success ? m.Groups[1].Value : (m.Groups[2].Success ? m.Groups[2].Value : (m.Groups[3].Success ? m.Groups[3].Value : m.Groups[4].Value));
                    string resolved = tgt;
                    try { resolved = Path.IsPathRooted(tgt) ? Path.GetFullPath(tgt) : Path.GetFullPath(Path.Combine(workdir, tgt)); } catch { reason = "Blocked invalid redirect path: " + tgt; return false; }
                    if (!Program.IsPathInside(resolved, workdir))
                    {
                        reason = "Blocked output redirection outside working directory: " + resolved;
                        return false;
                    }
                }
            }

            if (writeCmdMatch.Success)
            {
                if (Regex.IsMatch(cmd, @"(?<!\S)\.\.[/\\]") || Regex.IsMatch(cmd, @"\bcd\s+\.\."))
                {
                    reason = "Blocked parent-directory traversal (..) in file-mutating command.";
                    return false;
                }
                foreach (Match dm in Regex.Matches(cmd, @"""([a-zA-Z]:[/\\][^""]+)""|'([a-zA-Z]:[/\\][^']+)'|([a-zA-Z]:[/\\][^""'\s;|&>]+)"))
                {
                    string rawPath = dm.Groups[1].Success ? dm.Groups[1].Value : (dm.Groups[2].Success ? dm.Groups[2].Value : dm.Groups[3].Value);
                    string sanitized = rawPath.Replace("*", "x").Replace("?", "x");
                    string resolved;
                    try { resolved = Path.GetFullPath(sanitized); } catch { reason = "Blocked invalid path in mutating command: " + rawPath; return false; }
                    string memDir = Environment.GetEnvironmentVariable("PORTABLE_MEMORY_DIR") ?? "";
                    bool inMem = !string.IsNullOrEmpty(memDir) && Program.IsPathInside(resolved, memDir);
                    if (!Program.IsPathInside(resolved, workdir) && !inMem)
                    {
                        reason = "Blocked mutating command referencing path outside workdir (" + workdir + "): " + rawPath + ". Use 'safe-shell copy-in' first if copying an external file into the workspace.";
                        return false;
                    }
                }
            }

            return true;
        }

        private static int DoExec(string[] args, string workdir)
        {
            string cmd = Program.GetArg(args, "--cmd");
            if (string.IsNullOrWhiteSpace(cmd))
            {
                int sep = Array.IndexOf(args, "--");
                if (sep >= 0 && sep + 1 < args.Length)
                {
                    var slice = new string[args.Length - sep - 1];
                    Array.Copy(args, sep + 1, slice, 0, slice.Length);
                    cmd = string.Join(" ", slice);
                }
            }

            int timeoutSec = 60;
            int.TryParse(Program.GetArg(args, "--timeout", "60"), out timeoutSec);
            if (timeoutSec < 1) timeoutSec = 60;
            bool usePs = Program.HasFlag(args, "--ps");

            string reason;
            if (!ValidateCommandSafety(cmd, workdir, out reason))
            {
                Console.WriteLine(new JavaScriptSerializer().Serialize(new Dictionary<string, object>
                {
                    { "ok", false },
                    { "blocked", true },
                    { "reason", reason },
                    { "workdir", workdir }
                }));
                return 2;
            }

            if (!Directory.Exists(workdir)) Directory.CreateDirectory(workdir);

            var psi = new ProcessStartInfo
            {
                FileName = usePs ? "powershell.exe" : "cmd.exe",
                Arguments = usePs
                    ? "-NoProfile -ExecutionPolicy Bypass -Command \"" + cmd.Replace("\"", "\\\"") + "\""
                    : "/c " + cmd,
                WorkingDirectory = workdir,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            var outSb = new StringBuilder();
            var errSb = new StringBuilder();
            var sw = Stopwatch.StartNew();
            bool timedOut = false;
            int exitCode = -1;

            using (var proc = new Process { StartInfo = psi })
            {
                proc.OutputDataReceived += (s, e) => { if (e.Data != null) lock (outSb) outSb.AppendLine(e.Data); };
                proc.ErrorDataReceived  += (s, e) => { if (e.Data != null) lock (errSb) errSb.AppendLine(e.Data); };
                proc.Start();
                proc.BeginOutputReadLine();
                proc.BeginErrorReadLine();

                if (!proc.WaitForExit(timeoutSec * 1000))
                {
                    timedOut = true;
                    try { QaEnvTool.KillProcessTree(proc.Id); } catch { }
                }
                else
                {
                    proc.WaitForExit();
                    exitCode = proc.ExitCode;
                }
            }

            Console.WriteLine(new JavaScriptSerializer().Serialize(new Dictionary<string, object>
            {
                { "ok", !timedOut && exitCode == 0 },
                { "blocked", false },
                { "timed_out", timedOut },
                { "exit_code", exitCode },
                { "elapsed_ms", sw.ElapsedMilliseconds },
                { "workdir", workdir },
                { "stdout", Program.Truncate(outSb.ToString(), 8000) },
                { "stderr", Program.Truncate(errSb.ToString(), 4000) }
            }));
            return (!timedOut && exitCode == 0) ? 0 : 1;
        }
    }

    internal static class QaEnvTool
    {
        private static string GetStateDir(string[] args, string workdir)
        {
            string explicitDir = Program.GetArg(args, "--state-dir");
            if (!string.IsNullOrWhiteSpace(explicitDir)) return Path.GetFullPath(explicitDir);
            string memDir = Environment.GetEnvironmentVariable("PORTABLE_MEMORY_DIR");
            if (!string.IsNullOrWhiteSpace(memDir)) return Path.Combine(memDir, "qa_runtime");
            return Path.Combine(workdir, ".qa_runtime");
        }

        public static int Run(string[] args)
        {
            if (args.Length == 0 || args[0] == "--help" || args[0] == "-h" || Program.HasFlag(args, "--help") || Program.HasFlag(args, "-h"))
            {
                Console.WriteLine("Usage:");
                Console.WriteLine("  qa-env start --cmd \"CMD\" --port PORT [--wait 20] [--health-path /] [--workdir DIR]");
                Console.WriteLine("  qa-env status [--workdir DIR]");
                Console.WriteLine("  qa-env logs [--tail 60] [--errors-only] [--workdir DIR]");
                Console.WriteLine("  qa-env stop [--workdir DIR]");
                return args.Length == 0 ? 1 : 0;
            }

            string sub = args[0].ToLowerInvariant();
            string workdir = Program.ResolveWorkdir(Program.GetArg(args, "--workdir"));
            string stateDir = GetStateDir(args, workdir);
            if (!Directory.Exists(stateDir)) Directory.CreateDirectory(stateDir);
            string stateFile = Path.Combine(stateDir, "qa_server.json");

            switch (sub)
            {
                case "start":  return DoStart(args, workdir, stateDir, stateFile);
                case "status": return DoStatus(stateFile);
                case "logs":   return DoLogs(args, stateFile);
                case "stop":   return DoStop(stateFile);
                default:
                    Console.Error.WriteLine("Unknown qa-env subcommand: " + sub);
                    return 1;
            }
        }

        internal static void KillProcessTree(int pid)
        {
            if (pid <= 0) return;
            try
            {
                var tk = Process.Start(new ProcessStartInfo
                {
                    FileName = "taskkill.exe",
                    Arguments = "/F /T /PID " + pid,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                });
                if (tk != null) tk.WaitForExit(4000);
            }
            catch { }
            try { var p = Process.GetProcessById(pid); if (!p.HasExited) p.Kill(); } catch { }
        }

        private static bool IsPortListening(int port)
        {
            try
            {
                using (var client = new TcpClient())
                {
                    var ar = client.BeginConnect("127.0.0.1", port, null, null);
                    bool ok = ar.AsyncWaitHandle.WaitOne(250);
                    if (ok && client.Connected) { client.EndConnect(ar); return true; }
                }
            }
            catch { }
            return false;
        }

        private static int DoStart(string[] args, string workdir, string stateDir, string stateFile)
        {
            string cmd = Program.GetArg(args, "--cmd");
            int port = 0;
            int.TryParse(Program.GetArg(args, "--port", "0"), out port);
            int waitSec = 20;
            int.TryParse(Program.GetArg(args, "--wait", "20"), out waitSec);
            string healthPath = Program.GetArg(args, "--health-path");
            if (string.IsNullOrWhiteSpace(cmd) || port <= 0)
                throw new ArgumentException("--cmd and --port (> 0) are required");

            string reason;
            if (!SafeShellTool.ValidateCommandSafety(cmd, workdir, out reason))
                throw new UnauthorizedAccessException(reason);

            if (File.Exists(stateFile)) DoStopSilent(stateFile);

            string outLog = Path.Combine(stateDir, "app_stdout.log");
            string errLog = Path.Combine(stateDir, "app_stderr.log");
            File.WriteAllText(outLog, "", new UTF8Encoding(false));
            File.WriteAllText(errLog, "", new UTF8Encoding(false));

            // Use cmd /c with output redirected cleanly at OS level so detached server survives qa-env.exe exit!
            string wrapped = cmd + " > \"" + outLog + "\" 2> \"" + errLog + "\"";
            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = "/c " + wrapped,
                WorkingDirectory = workdir,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.EnvironmentVariables["NO_PROXY"] = "127.0.0.1,localhost";
            psi.EnvironmentVariables["PORTABLE_WORKDIR"] = workdir;

            var proc = Process.Start(psi);
            if (proc == null) throw new Exception("Failed to spawn dev server process");

            var ser = new JavaScriptSerializer();
            var info = new Dictionary<string, object>
            {
                { "pid", proc.Id },
                { "port", port },
                { "cmd", cmd },
                { "workdir", workdir },
                { "stdout_log", outLog },
                { "stderr_log", errLog },
                { "started_at", DateTime.Now.ToString("o") }
            };
            File.WriteAllText(stateFile, ser.Serialize(info), new UTF8Encoding(false));

            bool ready = false;
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed.TotalSeconds < waitSec)
            {
                if (proc.HasExited) break;
                if (IsPortListening(port))
                {
                    if (string.IsNullOrEmpty(healthPath)) { ready = true; break; }
                    try
                    {
                        var wr = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + port + healthPath);
                        wr.Proxy = null;
                        wr.Timeout = 1000;
                        using (var r = (HttpWebResponse)wr.GetResponse())
                        {
                            if ((int)r.StatusCode < 500) { ready = true; break; }
                        }
                    }
                    catch (WebException wex)
                    {
                        if (wex.Response is HttpWebResponse && (int)((HttpWebResponse)wex.Response).StatusCode < 500)
                        {
                            ready = true; break;
                        }
                    }
                    catch { }
                }
                Thread.Sleep(250);
            }

            if (!ready)
            {
                string errTail = ReadTail(errLog, 40, false);
                string outTail = ReadTail(outLog, 30, false);
                bool exited = false;
                try { exited = proc.HasExited; } catch { exited = true; }
                KillProcessTree(proc.Id);
                Console.WriteLine(ser.Serialize(new Dictionary<string, object>
                {
                    { "ok", false },
                    { "error", exited ? "Server exited prematurely during startup." : "Timed out waiting for port " + port },
                    { "port", port },
                    { "stderr_tail", errTail },
                    { "stdout_tail", outTail }
                }));
                return 1;
            }

            Console.WriteLine(ser.Serialize(new Dictionary<string, object>
            {
                { "ok", true },
                { "pid", proc.Id },
                { "port", port },
                { "url", "http://127.0.0.1:" + port },
                { "elapsed_ms", sw.ElapsedMilliseconds },
                { "stdout_tail", ReadTail(outLog, 15, false) }
            }));
            return 0;
        }

        private static int DoStatus(string stateFile)
        {
            var ser = new JavaScriptSerializer();
            if (!File.Exists(stateFile))
            {
                Console.WriteLine(ser.Serialize(new Dictionary<string, object> { { "ok", true }, { "running", false } }));
                return 0;
            }
            var info = ser.DeserializeObject(File.ReadAllText(stateFile, Encoding.UTF8)) as Dictionary<string, object>;
            int pid = info != null && info.ContainsKey("pid") ? Convert.ToInt32(info["pid"]) : 0;
            int port = info != null && info.ContainsKey("port") ? Convert.ToInt32(info["port"]) : 0;
            bool alive = false;
            try { var p = Process.GetProcessById(pid); alive = !p.HasExited; } catch { }
            bool listening = port > 0 && IsPortListening(port);
            Console.WriteLine(ser.Serialize(new Dictionary<string, object>
            {
                { "ok", true },
                { "running", alive || listening },
                { "pid", pid },
                { "port", port },
                { "port_listening", listening },
                { "cmd", info != null && info.ContainsKey("cmd") ? info["cmd"] : "" }
            }));
            return 0;
        }

        private static string ReadTail(string filePath, int linesCount, bool errorsOnly)
        {
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath)) return "";
            try
            {
                using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var sr = new StreamReader(fs, Encoding.UTF8))
                {
                    var all = sr.ReadToEnd().Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
                    var selected = new List<string>();
                    foreach (string l in all)
                    {
                        if (string.IsNullOrEmpty(l)) continue;
                        if (!errorsOnly || Regex.IsMatch(l, @"(?i)(error|exception|traceback|failed|warn|critical|status=5\d\d)"))
                            selected.Add(l);
                    }
                    int start = Math.Max(0, selected.Count - linesCount);
                    return string.Join("\n", selected.GetRange(start, selected.Count - start).ToArray());
                }
            }
            catch (Exception ex) { return "[log read error: " + ex.Message + "]"; }
        }

        private static int DoLogs(string[] args, string stateFile)
        {
            var ser = new JavaScriptSerializer();
            if (!File.Exists(stateFile))
            {
                Console.WriteLine(ser.Serialize(new Dictionary<string, object> { { "ok", false }, { "error", "No server state found." } }));
                return 1;
            }
            int tail = 60;
            int.TryParse(Program.GetArg(args, "--tail", "60"), out tail);
            bool errOnly = Program.HasFlag(args, "--errors-only");
            var info = ser.DeserializeObject(File.ReadAllText(stateFile, Encoding.UTF8)) as Dictionary<string, object>;
            string outLog = info != null && info.ContainsKey("stdout_log") ? Convert.ToString(info["stdout_log"]) : "";
            string errLog = info != null && info.ContainsKey("stderr_log") ? Convert.ToString(info["stderr_log"]) : "";

            Console.WriteLine(ser.Serialize(new Dictionary<string, object>
            {
                { "ok", true },
                { "errors_only", errOnly },
                { "stderr", ReadTail(errLog, tail, errOnly) },
                { "stdout", ReadTail(outLog, tail, errOnly) }
            }));
            return 0;
        }

        private static void DoStopSilent(string stateFile)
        {
            try
            {
                if (!File.Exists(stateFile)) return;
                var ser = new JavaScriptSerializer();
                var info = ser.DeserializeObject(File.ReadAllText(stateFile, Encoding.UTF8)) as Dictionary<string, object>;
                int pid = info != null && info.ContainsKey("pid") ? Convert.ToInt32(info["pid"]) : 0;
                if (pid > 0) KillProcessTree(pid);
                File.Delete(stateFile);
            }
            catch { }
        }

        private static int DoStop(string stateFile)
        {
            DoStopSilent(stateFile);
            Console.WriteLine("{\"ok\":true,\"stopped\":true}");
            return 0;
        }
    }

    internal static class QaApiTool
    {
        public static int Run(string[] args)
        {
            if (args.Length == 0 || args[0] == "--help" || args[0] == "-h" || Program.HasFlag(args, "--help") || Program.HasFlag(args, "-h"))
            {
                Console.WriteLine("Usage:");
                Console.WriteLine("  qa-api call --method GET|POST|... --url URL [--body JSON | --body-file FILE | --body-b64 B64 | --login-role ROLE] [--header \"K: V\"] [--db PATH --role ROLE] [--save-token-role ROLE] [--expect-status 200] [--expect-contains TEXT]");
                Console.WriteLine("  qa-api suite --db PATH [--base-url http://127.0.0.1:8000]");
                return args.Length == 0 ? 1 : 0;
            }

            string sub = args[0].ToLowerInvariant();
            if (sub == "call") return DoCall(args);
            if (sub == "suite") return DoSuite(args);
            Console.Error.WriteLine("Unknown qa-api subcommand: " + sub);
            return 1;
        }

        private static Dictionary<string, object> ExecuteHttp(
            string method, string url, string body, List<string> headers, string authToken, int expectStatus, string expectContains, string saveTokenRole, string dbPath)
        {
            var ser = new JavaScriptSerializer { MaxJsonLength = 32 * 1024 * 1024 };
            var sw = Stopwatch.StartNew();
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = method.ToUpperInvariant();
            req.Proxy = null;
            req.Timeout = 30000;
            req.ReadWriteTimeout = 30000;

            bool hasContentType = false;
            foreach (string h in headers)
            {
                int colon = h.IndexOf(':');
                if (colon <= 0) continue;
                string k = h.Substring(0, colon).Trim();
                string v = h.Substring(colon + 1).Trim();
                if (k.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)) { req.ContentType = v; hasContentType = true; }
                else { try { req.Headers[k] = v; } catch { } }
            }
            if (!string.IsNullOrEmpty(authToken))
            {
                if (authToken.StartsWith("Cookie:", StringComparison.OrdinalIgnoreCase))
                    req.Headers["Cookie"] = authToken.Substring(7).Trim();
                else if (authToken.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                    req.Headers["Authorization"] = authToken;
                else
                    req.Headers["Authorization"] = "Bearer " + authToken;
            }

            if (req.Method != "GET" && req.Method != "HEAD")
            {
                if (!hasContentType) req.ContentType = "application/json";
                byte[] b = Encoding.UTF8.GetBytes(body ?? "");
                req.ContentLength = b.Length;
                if (b.Length > 0)
                {
                    using (var s = req.GetRequestStream()) s.Write(b, 0, b.Length);
                }
            }

            int status = 0;
            string respBody = "";
            var respHeaders = new Dictionary<string, string>();
            string netErr = "";

            try
            {
                using (var resp = (HttpWebResponse)req.GetResponse())
                {
                    status = (int)resp.StatusCode;
                    foreach (string hk in resp.Headers.AllKeys) respHeaders[hk] = resp.Headers[hk];
                    using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8)) respBody = sr.ReadToEnd();
                }
            }
            catch (WebException wex)
            {
                if (wex.Response is HttpWebResponse)
                {
                    using (var er = (HttpWebResponse)wex.Response)
                    {
                        status = (int)er.StatusCode;
                        foreach (string hk in er.Headers.AllKeys) respHeaders[hk] = er.Headers[hk];
                        using (var sr = new StreamReader(er.GetResponseStream(), Encoding.UTF8)) respBody = sr.ReadToEnd();
                    }
                }
                else
                {
                    netErr = wex.Message;
                }
            }

            sw.Stop();

            if (!string.IsNullOrEmpty(saveTokenRole) && status >= 200 && status < 300)
            {
                string tok = "";
                try
                {
                    var obj = ser.DeserializeObject(respBody) as Dictionary<string, object>;
                    if (obj != null)
                    {
                        if (obj.ContainsKey("access_token") && obj["access_token"] != null) tok = Convert.ToString(obj["access_token"]);
                        else if (obj.ContainsKey("token") && obj["token"] != null) tok = Convert.ToString(obj["token"]);
                    }
                }
                catch { }
                if (string.IsNullOrEmpty(tok) && respHeaders.ContainsKey("Set-Cookie") && !string.IsNullOrEmpty(respHeaders["Set-Cookie"]))
                {
                    string sc = respHeaders["Set-Cookie"].Split(';')[0].Trim();
                    if (!string.IsNullOrEmpty(sc)) tok = "Cookie: " + sc;
                }
                if (!string.IsNullOrEmpty(tok) && !string.IsNullOrEmpty(dbPath))
                {
                    QaDbTool.SaveTokenForRole(dbPath, saveTokenRole, tok);
                }
            }

            bool statusOk = string.IsNullOrEmpty(netErr) && (expectStatus <= 0 ? (status >= 200 && status < 400) : (status == expectStatus));
            bool bodyOk = string.IsNullOrEmpty(expectContains) || (respBody.IndexOf(expectContains, StringComparison.OrdinalIgnoreCase) >= 0);
            bool passed = statusOk && bodyOk;

            return new Dictionary<string, object>
            {
                { "ok", passed },
                { "passed", passed },
                { "status", status },
                { "elapsed_ms", sw.ElapsedMilliseconds },
                { "error", netErr },
                { "status_match", statusOk },
                { "contains_match", bodyOk },
                { "headers", respHeaders },
                { "body", Program.Truncate(respBody, 4000) }
            };
        }

        private static int DoCall(string[] args)
        {
            string method = Program.GetArg(args, "--method", "GET");
            string url = Program.GetArg(args, "--url");
            if (string.IsNullOrWhiteSpace(url)) throw new ArgumentException("--url is required");

            string body = Program.GetArg(args, "--body");
            string bodyFile = Program.GetArg(args, "--body-file");
            string bodyB64 = Program.GetArg(args, "--body-b64");
            if (string.IsNullOrEmpty(body) && !string.IsNullOrEmpty(bodyFile))
                body = File.ReadAllText(bodyFile, Encoding.UTF8);
            if (string.IsNullOrEmpty(body) && !string.IsNullOrEmpty(bodyB64))
                body = Encoding.UTF8.GetString(Convert.FromBase64String(bodyB64));

            var headers = Program.GetMultiArg(args, "--header");
            string dbPath = QaDbTool.ResolveDbPath(Program.GetArg(args, "--db"));
            string role = Program.GetArg(args, "--role");
            string loginRole = Program.GetArg(args, "--login-role");
            string saveTokenRole = Program.GetArg(args, "--save-token-role");
            if (string.IsNullOrEmpty(body) && !string.IsNullOrEmpty(loginRole) && File.Exists(dbPath))
            {
                body = QaDbTool.GetLoginJsonForRole(dbPath, loginRole);
            }
            int expectStatus = 0;
            int.TryParse(Program.GetArgAny(args, "0", "--expect-status", "--expected-status", "--status"), out expectStatus);
            string expectContains = Program.GetArgAny(args, "", "--expect-contains", "--expect-body", "--expected-body");

            string tok = "";
            if (!string.IsNullOrEmpty(role) && File.Exists(dbPath))
                tok = QaDbTool.GetTokenForRole(dbPath, role);

            var res = ExecuteHttp(method, url, body, headers, tok, expectStatus, expectContains, saveTokenRole, dbPath);
            Console.WriteLine(new JavaScriptSerializer().Serialize(res));
            return (bool)res["passed"] ? 0 : 1;
        }

        private static int DoSuite(string[] args)
        {
            string dbPath = QaDbTool.ResolveDbPath(Program.GetArg(args, "--db"));
            string baseUrl = Program.GetArg(args, "--base-url", "http://127.0.0.1:8000").TrimEnd('/');
            if (!File.Exists(dbPath)) throw new FileNotFoundException("QA SQLite DB not found: " + dbPath);

            var ser = new JavaScriptSerializer();
            var cases = QaDbTool.QueryJson(dbPath, "SELECT id, name, method, path, role, headers_json, body_json, expect_status, expect_contains FROM api_cases ORDER BY id;");
            int passedCount = 0;
            var results = new List<object>();

            foreach (var item in cases)
            {
                var c = item as Dictionary<string, object>;
                if (c == null) continue;
                string name = Convert.ToString(c["name"]);
                string method = Convert.ToString(c["method"]);
                string path = Convert.ToString(c["path"]);
                string role = c.ContainsKey("role") && c["role"] != null ? Convert.ToString(c["role"]) : "";
                string hdrJson = c.ContainsKey("headers_json") && c["headers_json"] != null ? Convert.ToString(c["headers_json"]) : "";
                string bodyJson = c.ContainsKey("body_json") && c["body_json"] != null ? Convert.ToString(c["body_json"]) : "";
                int expStatus = c.ContainsKey("expect_status") && c["expect_status"] != null ? Convert.ToInt32(c["expect_status"]) : 200;
                string expContains = c.ContainsKey("expect_contains") && c["expect_contains"] != null ? Convert.ToString(c["expect_contains"]) : "";

                var hdrList = new List<string>();
                if (!string.IsNullOrWhiteSpace(hdrJson))
                {
                    try
                    {
                        var hd = ser.DeserializeObject(hdrJson) as Dictionary<string, object>;
                        if (hd != null) foreach (var kv in hd) hdrList.Add(kv.Key + ": " + Convert.ToString(kv.Value));
                    }
                    catch { }
                }

                string fullUrl = path.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? path : baseUrl + (path.StartsWith("/") ? "" : "/") + path;
                string tok = !string.IsNullOrEmpty(role) ? QaDbTool.GetTokenForRole(dbPath, role) : "";

                var res = ExecuteHttp(method, fullUrl, bodyJson, hdrList, tok, expStatus, expContains, "", dbPath);
                res["name"] = name;
                res["method"] = method;
                res["url"] = fullUrl;
                if ((bool)res["passed"]) passedCount++;
                results.Add(res);
            }

            int total = results.Count;
            int failed = total - passedCount;
            QaDbTool.InsertRun(dbPath, "api", baseUrl, passedCount, total, failed, "API suite: " + passedCount + "/" + total + " passed", ser.Serialize(results));

            Console.WriteLine(ser.Serialize(new Dictionary<string, object>
            {
                { "ok", failed == 0 && total > 0 },
                { "total", total },
                { "passed", passedCount },
                { "failed", failed },
                { "results", results.ToArray() }
            }));
            return (failed == 0 && total > 0) ? 0 : 1;
        }
    }

    internal static class QaDbTool
    {
        internal static string ResolveDbPath(string explicitDb)
        {
            if (!string.IsNullOrWhiteSpace(explicitDb)) return Path.GetFullPath(explicitDb);
            string envDb = Environment.GetEnvironmentVariable("PORTABLE_QA_DB");
            if (!string.IsNullOrWhiteSpace(envDb)) return Path.GetFullPath(envDb);
            string memDir = Environment.GetEnvironmentVariable("PORTABLE_MEMORY_DIR");
            if (!string.IsNullOrWhiteSpace(memDir)) return Path.Combine(memDir, "qa.db");
            return Path.Combine(Environment.CurrentDirectory, ".qa_runtime", "qa.db");
        }

        private static string SqlEsc(string s) { return "'" + (s ?? "").Replace("'", "''") + "'"; }

        private static string RunSqlite(string dbPath, string sql, bool jsonOutput)
        {
            string dir = Path.GetDirectoryName(dbPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
            string sqliteExe = Program.FindExeBesideSelf("sqlite3.exe");

            string flags = "-safe " + (jsonOutput ? "-json " : "");
            if (Regex.IsMatch(sql ?? "", @"(?im)(?:^\s*\.(?:shell|system|load|import|output|open|save|backup|restore)\b|\bATTACH\s+DATABASE\b|\bload_extension\s*\()"))
                throw new Exception("Blocked unsafe SQLite meta-command or ATTACH/load_extension.");
            var psi = new ProcessStartInfo
            {
                FileName = sqliteExe,
                Arguments = flags + "\"" + dbPath + "\"",
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            using (var p = Process.Start(psi))
            {
                using (var sw = new StreamWriter(p.StandardInput.BaseStream, new UTF8Encoding(false)))
                {
                    sw.WriteLine(sql);
                }
                string outStr = p.StandardOutput.ReadToEnd();
                string errStr = p.StandardError.ReadToEnd();
                p.WaitForExit(10000);
                if (p.ExitCode != 0) throw new Exception("sqlite3 error: " + errStr + " " + outStr);
                return outStr.Trim();
            }
        }

        internal static void EnsureSchema(string dbPath)
        {
            string schema = @"
CREATE TABLE IF NOT EXISTS dev_accounts (
    role TEXT PRIMARY KEY,
    email TEXT,
    username TEXT,
    password TEXT,
    login_url TEXT,
    auth_header TEXT,
    cached_token TEXT,
    notes TEXT,
    updated_at TEXT
);
CREATE TABLE IF NOT EXISTS test_fixtures (
    name TEXT PRIMARY KEY,
    category TEXT,
    payload_json TEXT,
    notes TEXT,
    updated_at TEXT
);
CREATE TABLE IF NOT EXISTS api_cases (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    name TEXT UNIQUE,
    method TEXT,
    path TEXT,
    role TEXT,
    headers_json TEXT,
    body_json TEXT,
    expect_status INTEGER,
    expect_contains TEXT,
    updated_at TEXT
);
CREATE TABLE IF NOT EXISTS qa_runs (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    run_type TEXT,
    target TEXT,
    passed INTEGER,
    total INTEGER,
    failed INTEGER,
    summary TEXT,
    details_json TEXT,
    created_at TEXT
);";
            RunSqlite(dbPath, schema, false);
        }

        internal static object[] QueryJson(string dbPath, string sql)
        {
            EnsureSchema(dbPath);
            string raw = RunSqlite(dbPath, sql, true);
            if (string.IsNullOrWhiteSpace(raw)) return new object[0];
            return (new JavaScriptSerializer { MaxJsonLength = 32 * 1024 * 1024 }).DeserializeObject(raw) as object[] ?? new object[0];
        }

        internal static string GetTokenForRole(string dbPath, string role)
        {
            var rows = QueryJson(dbPath, "SELECT cached_token FROM dev_accounts WHERE role=" + SqlEsc(role) + " LIMIT 1;");
            if (rows.Length > 0)
            {
                var d = rows[0] as Dictionary<string, object>;
                if (d != null && d.ContainsKey("cached_token") && d["cached_token"] != null)
                    return Convert.ToString(d["cached_token"]);
            }
            return "";
        }

        internal static string GetLoginJsonForRole(string dbPath, string role)
        {
            var rows = QueryJson(dbPath, "SELECT email, username, password FROM dev_accounts WHERE role=" + SqlEsc(role) + " LIMIT 1;");
            if (rows.Length > 0)
            {
                var d = rows[0] as Dictionary<string, object>;
                if (d != null)
                {
                    var creds = new Dictionary<string, object>();
                    string email = d.ContainsKey("email") && d["email"] != null ? Convert.ToString(d["email"]) : "";
                    string user = d.ContainsKey("username") && d["username"] != null ? Convert.ToString(d["username"]) : "";
                    string pass = d.ContainsKey("password") && d["password"] != null ? Convert.ToString(d["password"]) : "";
                    if (!string.IsNullOrEmpty(email)) creds["email"] = email;
                    if (!string.IsNullOrEmpty(user)) creds["username"] = user;
                    creds["password"] = pass;
                    return new JavaScriptSerializer().Serialize(creds);
                }
            }
            return "{}";
        }

        internal static void SaveTokenForRole(string dbPath, string role, string token)
        {
            EnsureSchema(dbPath);
            string sql = "INSERT INTO dev_accounts(role, cached_token, updated_at) VALUES(" + SqlEsc(role) + ", " + SqlEsc(token) + ", " + SqlEsc(DateTime.Now.ToString("o")) + ") " +
                         "ON CONFLICT(role) DO UPDATE SET cached_token=excluded.cached_token, updated_at=excluded.updated_at;";
            RunSqlite(dbPath, sql, false);
        }

        internal static void InsertRun(string dbPath, string runType, string target, int passed, int total, int failed, string summary, string detailsJson)
        {
            EnsureSchema(dbPath);
            string sql = "INSERT INTO qa_runs(run_type, target, passed, total, failed, summary, details_json, created_at) VALUES(" +
                SqlEsc(runType) + "," + SqlEsc(target) + "," + passed + "," + total + "," + failed + "," +
                SqlEsc(summary) + "," + SqlEsc(Program.Truncate(detailsJson, 16000)) + "," + SqlEsc(DateTime.Now.ToString("o")) + ");";
            RunSqlite(dbPath, sql, false);
        }

        public static int Run(string[] args)
        {
            if (args.Length == 0 || args[0] == "--help" || args[0] == "-h" || Program.HasFlag(args, "--help") || Program.HasFlag(args, "-h"))
            {
                Console.WriteLine("Usage:");
                Console.WriteLine("  qa-db init [--db PATH]");
                Console.WriteLine("  qa-db set-account --role ROLE --email E --password P [--username U] [--login-url URL] [--notes N]");
                Console.WriteLine("  qa-db get-account --role ROLE  |  qa-db list-accounts");
                Console.WriteLine("  qa-db set-fixture --name N --category CAT (--json JSON | --json-file FILE) [--notes TEXT]  |  qa-db get-fixture --name N");
                Console.WriteLine("  qa-db add-api-case --name N --method M --path P --expect-status S [--role R] [--body JSON | --body-file FILE | --body-b64 B64] [--expect-contains TEXT]");
                Console.WriteLine("  qa-db log-run --type T --target TGT --passed P --total N --summary TEXT");
                Console.WriteLine("  qa-db query --sql \"SELECT ...\"");
                return args.Length == 0 ? 1 : 0;
            }

            string sub = args[0].ToLowerInvariant();
            string dbPath = ResolveDbPath(Program.GetArg(args, "--db"));
            EnsureSchema(dbPath);
            var ser = new JavaScriptSerializer { MaxJsonLength = 32 * 1024 * 1024 };
            string now = DateTime.Now.ToString("o");

            switch (sub)
            {
                case "init":
                    Console.WriteLine(ser.Serialize(new Dictionary<string, object> { { "ok", true }, { "db", dbPath } }));
                    return 0;

                case "set-account":
                    {
                        string role = Program.GetArg(args, "--role");
                        string email = Program.GetArg(args, "--email");
                        string user = Program.GetArg(args, "--username");
                        string pass = Program.GetArg(args, "--password");
                        string loginUrl = Program.GetArg(args, "--login-url");
                        string notes = Program.GetArg(args, "--notes");
                        if (string.IsNullOrWhiteSpace(role)) throw new ArgumentException("--role required");
                        string sql = "INSERT INTO dev_accounts(role,email,username,password,login_url,notes,updated_at) VALUES(" +
                            SqlEsc(role) + "," + SqlEsc(email) + "," + SqlEsc(user) + "," + SqlEsc(pass) + "," + SqlEsc(loginUrl) + "," + SqlEsc(notes) + "," + SqlEsc(now) + ") " +
                            "ON CONFLICT(role) DO UPDATE SET email=excluded.email, username=excluded.username, password=excluded.password, login_url=excluded.login_url, notes=excluded.notes, updated_at=excluded.updated_at;";
                        RunSqlite(dbPath, sql, false);
                        Console.WriteLine(ser.Serialize(new Dictionary<string, object> { { "ok", true }, { "role", role }, { "db", dbPath } }));
                        return 0;
                    }

                case "get-account":
                    {
                        string role = Program.GetArg(args, "--role");
                        var rows = QueryJson(dbPath, "SELECT * FROM dev_accounts WHERE role=" + SqlEsc(role) + ";");
                        Console.WriteLine(ser.Serialize(new Dictionary<string, object> { { "ok", rows.Length > 0 }, { "account", rows.Length > 0 ? rows[0] : null } }));
                        return rows.Length > 0 ? 0 : 1;
                    }

                case "list-accounts":
                    {
                        var rows = QueryJson(dbPath, "SELECT role, email, username, login_url, CASE WHEN cached_token IS NOT NULL AND cached_token!='' THEN 1 ELSE 0 END AS has_token, notes, updated_at FROM dev_accounts;");
                        Console.WriteLine(ser.Serialize(new Dictionary<string, object> { { "ok", true }, { "accounts", rows } }));
                        return 0;
                    }

                case "set-fixture":
                    {
                        string name = Program.GetArg(args, "--name");
                        string cat = Program.GetArg(args, "--category", "form");
                        string json = Program.GetArg(args, "--json", "{}");
                        string notes = Program.GetArg(args, "--notes");
                        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("--name required");
                        string sql = "INSERT INTO test_fixtures(name,category,payload_json,notes,updated_at) VALUES(" +
                            SqlEsc(name) + "," + SqlEsc(cat) + "," + SqlEsc(json) + "," + SqlEsc(notes) + "," + SqlEsc(now) + ") " +
                            "ON CONFLICT(name) DO UPDATE SET category=excluded.category, payload_json=excluded.payload_json, notes=excluded.notes, updated_at=excluded.updated_at;";
                        RunSqlite(dbPath, sql, false);
                        Console.WriteLine(ser.Serialize(new Dictionary<string, object> { { "ok", true }, { "name", name } }));
                        return 0;
                    }

                case "get-fixture":
                    {
                        string name = Program.GetArg(args, "--name");
                        var rows = QueryJson(dbPath, "SELECT * FROM test_fixtures WHERE name=" + SqlEsc(name) + ";");
                        Console.WriteLine(ser.Serialize(new Dictionary<string, object> { { "ok", rows.Length > 0 }, { "fixture", rows.Length > 0 ? rows[0] : null } }));
                        return rows.Length > 0 ? 0 : 1;
                    }

                case "add-api-case":
                    {
                        string name = Program.GetArg(args, "--name");
                        string method = Program.GetArg(args, "--method", "GET");
                        string path = Program.GetArg(args, "--path", "/");
                        string role = Program.GetArg(args, "--role");
                        string hdr = Program.GetArg(args, "--headers");
                        string body = Program.GetArg(args, "--body");
                        string bodyFile = Program.GetArg(args, "--body-file");
                        string bodyB64 = Program.GetArg(args, "--body-b64");
                        if (string.IsNullOrEmpty(body) && !string.IsNullOrEmpty(bodyFile))
                            body = File.ReadAllText(bodyFile, Encoding.UTF8);
                        if (string.IsNullOrEmpty(body) && !string.IsNullOrEmpty(bodyB64))
                            body = Encoding.UTF8.GetString(Convert.FromBase64String(bodyB64));
                        int expStatus = 200;
                        int.TryParse(Program.GetArgAny(args, "200", "--expect-status", "--expected-status", "--status"), out expStatus);
                        string expContains = Program.GetArgAny(args, "", "--expect-contains", "--expect-body", "--expected-body");
                        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("--name required");
                        string sql = "INSERT INTO api_cases(name,method,path,role,headers_json,body_json,expect_status,expect_contains,updated_at) VALUES(" +
                            SqlEsc(name) + "," + SqlEsc(method.ToUpperInvariant()) + "," + SqlEsc(path) + "," + SqlEsc(role) + "," + SqlEsc(hdr) + "," + SqlEsc(body) + "," + expStatus + "," + SqlEsc(expContains) + "," + SqlEsc(now) + ") " +
                            "ON CONFLICT(name) DO UPDATE SET method=excluded.method, path=excluded.path, role=excluded.role, headers_json=excluded.headers_json, body_json=excluded.body_json, expect_status=excluded.expect_status, expect_contains=excluded.expect_contains, updated_at=excluded.updated_at;";
                        RunSqlite(dbPath, sql, false);
                        Console.WriteLine(ser.Serialize(new Dictionary<string, object> { { "ok", true }, { "name", name } }));
                        return 0;
                    }

                case "log-run":
                    {
                        string rtype = Program.GetArg(args, "--type", "qa");
                        string target = Program.GetArg(args, "--target", "");
                        int p = 0, t = 0;
                        int.TryParse(Program.GetArg(args, "--passed", "0"), out p);
                        int.TryParse(Program.GetArg(args, "--total", "0"), out t);
                        string summary = Program.GetArg(args, "--summary", "");
                        InsertRun(dbPath, rtype, target, p, t, Math.Max(0, t - p), summary, "{}");
                        Console.WriteLine(ser.Serialize(new Dictionary<string, object> { { "ok", true } }));
                        return 0;
                    }

                case "query":
                    {
                        string sql = Program.GetArg(args, "--sql");
                        if (string.IsNullOrWhiteSpace(sql)) throw new ArgumentException("--sql required");
                        var rows = QueryJson(dbPath, sql);
                        Console.WriteLine(ser.Serialize(new Dictionary<string, object> { { "ok", true }, { "rows", rows } }));
                        return 0;
                    }

                default:
                    Console.Error.WriteLine("Unknown qa-db subcommand: " + sub);
                    return 1;
            }
        }
    }
}
