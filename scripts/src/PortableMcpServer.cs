using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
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

    /// <summary>
    /// The agent skills (SKILL.md folders) on this computer. OpenCode would put the name and description of each one into every request;
    /// this finds the few that fit a task, so that the model reads only those.
    /// </summary>
    internal sealed class SkillLibrary
    {
        public sealed class Skill
        {
            public string Name;
            public string Description;
            public string Root;
            public string Folder;
            public string File;
            public Dictionary<string, double> Words; // word -> how much it says about this skill
            public HashSet<string> NameWords;
        }

        private const int MaxDepth = 4;
        private const int PartChars = 20000;
        private const int DescriptionChars = 180;
        private const int MaxNamesChars = 5000;
        // Words of a task that say nothing about which skill it needs.
        private static readonly HashSet<string> Ignored = new HashSet<string>((
            "a about above add after again all also am an and any app application are as at be because been before build but by can change code could create did do does each every file files find " +
            "fix for from get give go had has have help her here his how i if in into is it its just let like line list look make may me more most must my need new no not now of off on one only or " +
            "our out over own please project put run same set she should so some something such task tasks than that the their them then there these they this those through to too under until up " +
            "update us use used user using very want was way we were what when where which while who why will with work working works would write you your " +
            "skill skills agent guide best practices practice expert comprehensive patterns pattern hello say thing things").Split(' '));
        // Everyday words for what skills call by another name. One direction: the word on the left also searches for those on the right.
        private static readonly Dictionary<string, string[]> AlsoMeans = new Dictionary<string, string[]>
        {
            { "powerpoint", new[] { "pptx", "presentation", "slide" } }, { "slide", new[] { "pptx", "presentation" } }, { "presentation", new[] { "pptx", "slide" } },
            { "excel", new[] { "xlsx", "spreadsheet" } }, { "spreadsheet", new[] { "xlsx" } }, { "word", new[] { "docx" } }, { "docx", new[] { "word" } },
            { "resume", new[] { "cv" } }, { "cv", new[] { "resume" } },
            { "postgres", new[] { "postgresql" } }, { "postgresql", new[] { "postgres" } }, { "db", new[] { "database" } }, { "table", new[] { "database", "schema" } },
            { "js", new[] { "javascript" } }, { "ts", new[] { "typescript" } }, { "py", new[] { "python" } }, { "k8s", new[] { "kubernetes" } },
            { "container", new[] { "docker" } }, { "login", new[] { "auth", "authentication" } }, { "signin", new[] { "auth", "authentication" } }, { "auth", new[] { "authentication" } },
            { "ugly", new[] { "design", "ui", "redesign" } }, { "beautiful", new[] { "design", "ui" } }, { "modern", new[] { "design" } }, { "ui", new[] { "interface", "design" } },
            { "crash", new[] { "bug", "debug" } }, { "bug", new[] { "debug" } }, { "broken", new[] { "bug", "debug" } }, { "error", new[] { "debug" } },
            { "slow", new[] { "performance", "optimize" } }, { "fast", new[] { "performance", "optimize" } }, { "speed", new[] { "performance", "optimize" } },
            { "scrape", new[] { "scraper", "scraping" } }, { "keyboard", new[] { "accessibility" } }, { "reader", new[] { "accessibility" } },
            { "payment", new[] { "stripe" } }, { "subscription", new[] { "stripe", "payment" } }, { "vram", new[] { "memory", "gguf" } }, { "quantized", new[] { "gguf" } },
            { "transcribe", new[] { "transcription", "audio" } }, { "recording", new[] { "audio" } }, { "caption", new[] { "transcript", "subtitle" } },
            { "3d", new[] { "threejs", "webgl" } }, { "json", new[] { "structured" } }, { "holes", new[] { "vulnerability" } }, { "hole", new[] { "vulnerability", "security" } },
            { "pipeline", new[] { "ci", "workflow" } }, { "embedding", new[] { "rag", "vector" } }, { "video", new[] { "remotion" } }, { "conflict", new[] { "merge" } }
        };

        private readonly List<Skill> _skills = new List<Skill>();
        private readonly Dictionary<string, double> _rarity = new Dictionary<string, double>();

        /// <summary>Folders that hold skills, the project's own first. PORTABLE_SKILL_DIRS (separated by ;) replaces the user's folders.</summary>
        public static List<string> Roots(string workspace)
        {
            var roots = new List<string>();
            if (!string.IsNullOrWhiteSpace(workspace))
                foreach (var d in new[] { ".opencode", ".agents", ".claude" }) roots.Add(Path.Combine(workspace, d, "skills"));
            string set = Environment.GetEnvironmentVariable("PORTABLE_SKILL_DIRS");
            if (!string.IsNullOrWhiteSpace(set))
            {
                foreach (var d in set.Split(';')) if (d.Trim() != "") roots.Add(d.Trim());
                return roots;
            }
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); // not %USERPROFILE%: the launcher points that at the kit
            roots.Add(Path.Combine(home, ".agents", "skills"));
            roots.Add(Path.Combine(home, ".claude", "skills"));
            roots.Add(Path.Combine(home, ".config", "opencode", "skills"));
            return roots;
        }

        public SkillLibrary(IEnumerable<string> roots)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var root in roots) Collect(root, root, 0, names);
            foreach (var s in _skills)
                foreach (var w in s.Words.Keys) { double n; _rarity.TryGetValue(w, out n); _rarity[w] = n + 1; }
            foreach (var w in new List<string>(_rarity.Keys)) _rarity[w] = Math.Log(1 + _skills.Count / _rarity[w]);
        }

        private void Collect(string root, string dir, int depth, HashSet<string> names)
        {
            try
            {
                string file = Path.Combine(dir, "SKILL.md");
                if (File.Exists(file)) { if (depth > 0) Add(root, file, names); return; }
                if (depth >= MaxDepth || !Directory.Exists(dir)) return;
                foreach (var d in Directory.GetDirectories(dir)) Collect(root, d, depth + 1, names);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private void Add(string root, string file, HashSet<string> names)
        {
            string header, body;
            Split(File.ReadAllText(file, Encoding.UTF8), out header, out body);
            if (Regex.IsMatch(header, @"(?im)^disable-model-invocation:\s*[""']?true")) return;
            string folder = Path.GetDirectoryName(file);
            string name = Field(header, "name");
            if (!Regex.IsMatch(name, @"^[\w.:-]+$")) name = Path.GetFileName(folder);
            if (!names.Add(name)) return;

            var s = new Skill { Name = name, Description = Field(header, "description"), Root = root.TrimEnd('\\', '/'), Folder = folder, File = file, Words = new Dictionary<string, double>() };
            s.NameWords = new HashSet<string>(WordsOf(name));
            string start = body.Length > 6000 ? body.Substring(0, 6000) : body;
            Weigh(s, start, 0.25, 1.0);
            foreach (Match h in Regex.Matches(start, @"(?m)^#{1,3}\s+(.+)$")) Weigh(s, h.Groups[1].Value, 0.6, 1.2);
            Weigh(s, s.Description, 2.0, 3.0);
            Weigh(s, name, 4.0, 4.0);
            _skills.Add(s);
        }

        // Adds `weight` for each time a word occurs, up to `most` for this part of the skill.
        private static void Weigh(Skill s, string text, double weight, double most)
        {
            var here = new Dictionary<string, double>();
            foreach (var w in WordsOf(text)) { double n; here.TryGetValue(w, out n); here[w] = Math.Min(most, n + weight); }
            foreach (var kv in here) { double n; s.Words.TryGetValue(kv.Key, out n); s.Words[kv.Key] = n + kv.Value; }
        }

        private static void Split(string text, out string header, out string body)
        {
            var m = Regex.Match(text, @"\A\uFEFF?---[ \t]*\r?\n(.*?)\r?\n---[ \t]*(?:\r?\n|\z)", RegexOptions.Singleline);
            header = m.Success ? m.Groups[1].Value : "";
            body = m.Success ? text.Substring(m.Length) : text;
        }

        // One field of the header: plain, in quotes, or a block over several lines (> or |).
        private static string Field(string header, string key)
        {
            var m = Regex.Match(header, @"(?m)^" + key + @":[ \t]*(.*(?:\r?\n[ \t]+.*)*)");
            if (!m.Success) return "";
            string v = Regex.Replace(m.Groups[1].Value, @"^[>|][+-]?(?=\s)", "");
            v = Regex.Replace(v, @"\s+", " ").Trim();
            if (v.Length > 1 && (v[0] == '"' || v[0] == '\'') && v[v.Length - 1] == v[0]) v = v.Substring(1, v.Length - 2).Replace("\\\"", "\"").Replace("''", "'");
            return v;
        }

        // Next.js, Node.js, Three.js...: one word, as in the names of skills (nextjs).
        private static string JoinJs(string text)
        {
            return Regex.Replace(text ?? "", @"(?i)\b(next|node|three|vue|nuxt|nest|express|react|discord|chart|d3|p5)\.js\b", "$1js");
        }

        private static IEnumerable<string> WordsOf(string text)
        {
            foreach (Match m in Regex.Matches(JoinJs(text).ToLowerInvariant(), @"[\p{L}\p{Nd}]+(?:[+#]+)?"))
                if (!Ignored.Contains(m.Value) && (m.Length > 1 || m.Value == "c")) yield return Stem(m.Value);
        }

        // Cuts common endings, so that "merging", "merged" and "merges" are one word.
        private static string Stem(string w)
        {
            if (w.Length > 4 && w.EndsWith("ies")) w = w.Substring(0, w.Length - 3) + "y";
            else if (w.Length > 3 && w.EndsWith("s") && !w.EndsWith("ss") && !w.EndsWith("us") && !w.EndsWith("is") && !w.EndsWith("js")) w = w.Substring(0, w.Length - 1);
            foreach (var end in new[] { "ization", "isation", "izing", "ising", "ized", "ised", "ation", "ing", "ed", "er" })
                if (w.Length - end.Length >= 4 && w.EndsWith(end)) { w = w.Substring(0, w.Length - end.Length); break; }
            if (w.Length > 4 && w[w.Length - 1] == w[w.Length - 2] && w[w.Length - 1] != 's' && w[w.Length - 1] != 'l') w = w.Substring(0, w.Length - 1);
            if (w.Length > 4 && w.EndsWith("ize")) return w.Substring(0, w.Length - 3);
            return w.Length > 4 && w.EndsWith("e") ? w.Substring(0, w.Length - 1) : w;
        }

        private static readonly Dictionary<string, string[]> AlsoMeansStemmed = StemAll();
        private static Dictionary<string, string[]> StemAll()
        {
            var all = new Dictionary<string, string[]>();
            foreach (var kv in AlsoMeans) all[Stem(kv.Key)] = Array.ConvertAll(kv.Value, Stem);
            return all;
        }

        /// <summary>The best matches, best first. With `sure`, only those that clearly belong to the text.</summary>
        public List<Skill> Find(string text, int most, bool sure)
        {
            // "main.ts" names a file; it does not ask for TypeScript advice. Document endings such as .pdf stay.
            text = Regex.Replace(JoinJs(text), @"(?i)[\w-]+\.(?:[cm]?[jt]sx?|py|json|ya?ml|toml|cs|rs|cpp|c|h|java|go|css|html?|md|txt|ps1|sh|env|ini|log)\b", " ");
            var asked = new Dictionary<string, double>();
            foreach (var w in WordsOf(text)) asked[w] = 1;
            foreach (var w in new List<string>(asked.Keys))
            {
                string[] others;
                if (!AlsoMeansStemmed.TryGetValue(w, out others)) continue;
                foreach (var o in others) if (!asked.ContainsKey(o)) asked[o] = 0.8;
            }

            var hits = new List<KeyValuePair<double, Skill>>();
            foreach (var s in _skills)
            {
                double score = 0, strong = 0;
                foreach (var kv in asked)
                {
                    double weight;
                    if (!s.Words.TryGetValue(kv.Key, out weight)) continue;
                    double points = kv.Value * _rarity[kv.Key] * weight * 2.5 / (weight + 1.5);
                    score += points;
                    if (weight >= 2) strong += points; // it is in the name or description, not only somewhere in the text
                }
                if (score <= 0) continue;
                int covered = 0;
                foreach (var w in s.NameWords) if (asked.ContainsKey(w)) covered++;
                if (s.NameWords.Count > 0) score *= 1 + 0.3 * covered / s.NameWords.Count;
                if (sure && (strong < SureScore || covered == 0)) continue;
                hits.Add(new KeyValuePair<double, Skill>(score, s));
            }
            hits.Sort((a, b) => { int c = b.Key.CompareTo(a.Key); return c != 0 ? c : string.CompareOrdinal(a.Value.Name, b.Value.Name); });

            var best = new List<Skill>();
            foreach (var h in hits)
            {
                if (best.Count == most || h.Key < hits[0].Key * (sure ? 0.55 : 0.25)) break;
                best.Add(h.Value);
            }
            return best;
        }
        private const double SureScore = 5.0;

        private static string Lines(List<Skill> skills, bool withFile = false)
        {
            var text = new StringBuilder();
            foreach (var s in skills)
            {
                string d = s.Description.Length > DescriptionChars ? s.Description.Substring(0, DescriptionChars).TrimEnd() + "..." : s.Description;
                text.Append("- ").Append(s.Name).Append(": ").Append(d);
                if (withFile) text.Append(" -> ").Append(s.File);
                text.Append('\n');
            }
            return text.ToString();
        }

        /// <summary>For find_skill, or with `withFile` for the command: a model without use_skill reads the file itself.</summary>
        public string FindText(string query, bool withFile = false)
        {
            if (string.IsNullOrWhiteSpace(query)) return "find_skill needs a query: a few words about the work, such as: merge pdf files";
            var found = Find(query, 5, false);
            if (found.Count == 0) return "No skill matches. Try other words once, or continue without one.";
            return Lines(found, withFile) + (withFile ? "Read the file of one that fits, then follow it." : "Load one with use_skill if it fits.");
        }

        /// <summary>
        /// What the launcher adds to a task: the skills that clearly fit, with descriptions, and the names of the others. A model can tell from
        /// a name what a search for words misses. Names of a large collection would fill the request, so then there is only the search.
        /// </summary>
        public string SuggestText(string task)
        {
            if (_skills.Count == 0) return "";
            var found = Find(task, 3, true);
            var text = new StringBuilder("## Skills\nThis computer has " + _skills.Count + " skills: tested instructions for a kind of work, each a folder with a SKILL.md. If one fits the task, read its SKILL.md before you start and follow it; " +
                "paths in it start at its folder. Small edits need none. To see what skills are for, search in the shell: portable-mcp --find-skill \"a few words\"\n");
            if (found.Count > 0) text.Append("May fit this task:\n").Append(Lines(found, true));

            var names = new StringBuilder();
            foreach (var root in _skills.ConvertAll(s => s.Root).Distinct())
            {
                var here = new List<string>();
                foreach (var s in _skills) if (s.Root == root && !found.Contains(s)) here.Add(s.Folder.Substring(root.Length + 1));
                here.Sort(StringComparer.OrdinalIgnoreCase);
                if (here.Count > 0) names.Append("Names in " + root + ": " + string.Join(", ", here.ToArray()) + "\n");
            }
            return text.ToString() + (names.Length <= MaxNamesChars ? names.ToString() : "");
        }

        public string UseText(string name, int part)
        {
            name = (name ?? "").Trim();
            var s = _skills.Find(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
            if (s == null)
            {
                var near = Find(name, 3, false);
                return "No skill named '" + name + "'." + (near.Count > 0 ? " Closest:\n" + Lines(near) : " Search with find_skill.");
            }
            string header, body;
            Split(File.ReadAllText(s.File, Encoding.UTF8), out header, out body);
            body = body.Trim();
            int parts = Math.Max(1, (body.Length + PartChars - 1) / PartChars);
            if (part < 1) part = 1;
            if (part > parts) return "Skill '" + s.Name + "' has no part " + part + ", only " + parts + ".";

            var text = new StringBuilder("Skill: " + s.Name + (parts > 1 ? " (part " + part + " of " + parts + ")" : "") + "\n");
            if (part == 1)
            {
                text.Append("Folder: ").Append(s.Folder).Append(" (paths in the text start here)\n");
                var files = OtherFiles(s);
                if (files.Count > 0) text.Append("Files: ").Append(string.Join(", ", files.ToArray())).Append('\n');
            }
            text.Append('\n').Append(body.Substring((part - 1) * PartChars, Math.Min(PartChars, body.Length - (part - 1) * PartChars)));
            if (part < parts) text.Append("\n\n[The skill goes on: call use_skill with name=" + s.Name + " and part=" + (part + 1) + " if you need the rest.]");
            return text.ToString();
        }

        private static List<string> OtherFiles(Skill s)
        {
            var files = new List<string>();
            try
            {
                foreach (var f in Directory.GetFiles(s.Folder, "*", SearchOption.AllDirectories))
                {
                    if (string.Equals(f, s.File, StringComparison.OrdinalIgnoreCase)) continue;
                    if (files.Count == 20) { files.Add("..."); break; }
                    files.Add(f.Substring(s.Folder.Length + 1));
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return files;
        }
    }

    internal sealed class McpServer
    {
        private readonly string _kitRoot;
        private readonly string _defaultWorkspace;
        private readonly string _logPath;
        private readonly bool _debugStderr;
        private readonly string _jarvisRoot;
        private readonly string _coreExe;
        private readonly string _coreUrl;
        private readonly bool _jarvisMode;
        private readonly string _jarvisWorkspacesRoot;
        private readonly object _outLock = new object();
        private readonly object _logLock = new object();
        private StreamWriter _stdout;

        public McpServer(string kitRoot, string defaultWorkspace, string logPath, bool debugStderr, string coreUrl, bool forceJarvis)
        {
            _kitRoot = kitRoot;
            _defaultWorkspace = defaultWorkspace;
            _logPath = logPath;
            _debugStderr = debugStderr;
            _coreUrl = string.IsNullOrWhiteSpace(coreUrl) ? "http://127.0.0.1:11440" : coreUrl.TrimEnd('/');

            string parent = null;
            string grandParent = null;
            try { parent = Directory.GetParent(_kitRoot).FullName; } catch { }
            try { grandParent = string.IsNullOrEmpty(parent) ? null : Directory.GetParent(parent).FullName; } catch { }

            string outerCore2 = string.IsNullOrEmpty(grandParent) ? "" : Path.Combine(grandParent, "core", "bin", "jarvis-core.exe");
            string outerCore1 = string.IsNullOrEmpty(parent) ? "" : Path.Combine(parent, "core", "bin", "jarvis-core.exe");
            string localCoreExe = Path.Combine(_kitRoot, "core", "bin", "jarvis-core.exe");
            string candidateCoreExe = File.Exists(outerCore2) ? outerCore2 : (File.Exists(outerCore1) ? outerCore1 : (File.Exists(localCoreExe) ? localCoreExe : ""));
            bool hasCore = !string.IsNullOrEmpty(candidateCoreExe) && File.Exists(candidateCoreExe);

            string outerWs2 = string.IsNullOrEmpty(grandParent) ? "" : Path.Combine(grandParent, "workspaces");
            string outerWs1 = string.IsNullOrEmpty(parent) ? "" : Path.Combine(parent, "workspaces");
            string outerWsRoot = (!string.IsNullOrEmpty(outerWs2) && Directory.Exists(outerWs2)) ? outerWs2 : ((!string.IsNullOrEmpty(outerWs1) && Directory.Exists(outerWs1)) ? outerWs1 : "");
            bool hasOuterWorkspaces = !string.IsNullOrEmpty(outerWsRoot);

            _jarvisRoot = hasOuterWorkspaces
                ? Path.GetDirectoryName(outerWsRoot)
                : (hasCore && candidateCoreExe == localCoreExe ? _kitRoot : (forceJarvis && !string.IsNullOrEmpty(grandParent) ? grandParent : ""));
            _coreExe = candidateCoreExe;
            _jarvisMode = forceJarvis || hasCore || (Environment.GetEnvironmentVariable("JARVIS_USE_CORE") == "1");
            _jarvisWorkspacesRoot = hasOuterWorkspaces
                ? Path.Combine(outerWsRoot, "agentic-dev-kit")
                : (_jarvisMode ? Path.Combine(_kitRoot, "workspace", "mcp_tasks") : "");
            if (!string.IsNullOrEmpty(_defaultWorkspace) && !Directory.Exists(_defaultWorkspace))
            {
                try { Directory.CreateDirectory(_defaultWorkspace); } catch { }
            }
            if (!string.IsNullOrEmpty(_jarvisWorkspacesRoot) && !Directory.Exists(_jarvisWorkspacesRoot))
            {
                try { Directory.CreateDirectory(_jarvisWorkspacesRoot); } catch { }
            }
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
            string raw = JsonUtil.GetStr(args, "workspace", "");
            string taskId = SanitizeTaskId(JsonUtil.GetStr(args, "task_id", ""));
            if (string.IsNullOrWhiteSpace(raw) || string.Equals(raw.Trim(), "auto", StringComparison.OrdinalIgnoreCase))
            {
                if (_jarvisMode && !string.IsNullOrEmpty(_jarvisWorkspacesRoot))
                {
                    if (string.IsNullOrWhiteSpace(taskId)) taskId = GenerateTaskId();
                    raw = Path.Combine(_jarvisWorkspacesRoot, taskId, "work");
                }
                else
                {
                    raw = _defaultWorkspace;
                }
            }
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

        private static string SanitizeTaskId(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "";
            return Regex.Replace(s.Trim(), "[^a-zA-Z0-9._-]", "-").Trim('-');
        }

        private static string GenerateTaskId()
        {
            return "task-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 4);
        }

        private static string TryHttpPost(string url, string jsonBody, int timeoutMs)
        {
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "POST";
                req.Timeout = timeoutMs;
                req.Proxy = null;
                byte[] b = Encoding.UTF8.GetBytes(jsonBody ?? "{}");
                req.ContentType = "application/json; charset=utf-8";
                req.ContentLength = b.Length;
                using (var s = req.GetRequestStream()) s.Write(b, 0, b.Length);
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    return sr.ReadToEnd();
                }
            }
            catch { return null; }
        }

        private string ComputeMemoryDir(string workspaceFullPath, string taskId = "")
        {
            if (_jarvisMode && !string.IsNullOrEmpty(_jarvisWorkspacesRoot))
            {
                string wsNorm = workspaceFullPath.TrimEnd('\\', '/');
                if (wsNorm.StartsWith(_jarvisWorkspacesRoot + "\\", StringComparison.OrdinalIgnoreCase) &&
                    wsNorm.EndsWith("\\work", StringComparison.OrdinalIgnoreCase))
                {
                    return Path.Combine(Path.GetDirectoryName(wsNorm), "meta");
                }
                if (!string.IsNullOrWhiteSpace(taskId))
                {
                    return Path.Combine(_jarvisWorkspacesRoot, SanitizeTaskId(taskId), "meta");
                }
            }
            string leaf = Path.GetFileName(workspaceFullPath.TrimEnd('\\', '/'));
            if (string.IsNullOrWhiteSpace(leaf)) leaf = "workspace";
            leaf = Regex.Replace(leaf, "[^a-zA-Z0-9._-]", "_");
            using (var sha = SHA256.Create())
            {
                byte[] bytes = Encoding.UTF8.GetBytes(workspaceFullPath.ToLowerInvariant());
                byte[] hash = sha.ComputeHash(bytes);
                var sb = new StringBuilder();
                for (int i = 0; i < 4; i++) sb.Append(hash[i].ToString("x2"));
                string baseRoot = (_jarvisMode && !string.IsNullOrEmpty(_jarvisWorkspacesRoot))
                    ? Path.Combine(_jarvisWorkspacesRoot, "_external_memory")
                    : Path.Combine(_kitRoot, "agent", "workspace_memory");
                return Path.Combine(baseRoot, leaf + "_" + sb.ToString());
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

        private Dictionary<string, string> BuildWorkspaceEnv(string workspaceFullPath, string taskId = "")
        {
            string memDir = ComputeMemoryDir(workspaceFullPath, taskId);
            if (!Directory.Exists(memDir)) Directory.CreateDirectory(memDir);
            string qaDb = Path.Combine(memDir, "qa.db");
            var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "PORTABLE_WORKDIR", workspaceFullPath },
                { "PORTABLE_MEMORY_DIR", memDir },
                { "PORTABLE_MEMORY_DIR_OVERRIDE", memDir },
                { "PORTABLE_QA_DB", qaDb },
                { "JARVIS_CORE_URL", _coreUrl },
                { "JARVIS_USE_CORE", _jarvisMode ? "1" : "0" },
                { "NO_PROXY", "127.0.0.1,localhost" }
            };
            if (_jarvisMode)
            {
                string tmpDir = Path.Combine(Path.GetDirectoryName(memDir) ?? memDir, "tmp");
                if (!Directory.Exists(tmpDir)) Directory.CreateDirectory(tmpDir);
                env["PORTABLE_TEMP_DIR_OVERRIDE"] = tmpDir;
            }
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

        private SkillLibrary _skills;
        private SkillLibrary Skills()
        {
            return _skills ?? (_skills = new SkillLibrary(SkillLibrary.Roots(_defaultWorkspace)));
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
                    "find_skill",
                    "Search the skills on this computer: tested instructions for a kind of work (documents, design, frameworks, databases, testing, research...). Search before you start work in a field that has its own rules; not needed for small edits.",
                    MakeSchema(
                        new Dictionary<string, object>
                        {
                            { "query", Prop("string", "What the work is, in a few words.") }
                        },
                        new[] { "query" }
                    )
                ),
                ToolDef(
                    "use_skill",
                    "Load the instructions of one skill by its name, then follow them.",
                    MakeSchema(
                        new Dictionary<string, object>
                        {
                            { "name", Prop("string", "Name from find_skill.") },
                            { "part", Prop("integer", "For long skills: which part (default 1).") }
                        },
                        new[] { "name" }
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
                    "list_models",
                    "List available local models from Jarvis Core (models/ index) and/or standalone portable kit manifests, enriched with domain, size, estimated VRAM, uncensored status, and -think variant tags for routing.",
                    MakeSchema(new Dictionary<string, object>(), null)
                ),
                ToolDef(
                    "run_agent_task",
                    "Delegate a bounded autonomous coding, testing, QA, or bug-fixing task via OpenCode or isolated Claude Code inside a sandboxed workspace. Supports local Core-leased Ollama models (backend='local', opencode), Cloud Dual Router / Fixed API key (backend='cloud', harness='opencode'|'claude_code'|'auto'), or automatic selection (backend='auto'). Returns a structured execution report.",
                    MakeSchema(
                        new Dictionary<string, object>
                        {
                            { "goal", Prop("string", "Clear task instructions or /plan-task /qa /tdd-fullstack workflow goal.") },
                            { "task_id", Prop("string", "Optional task identifier (auto-generated if omitted). Used to isolate workspace/meta/tmp under workspaces/agentic-dev-kit/<task_id>/.") },
                            { "workspace", Prop("string", "Optional workspace directory. Omit or pass 'auto' in Jarvis mode to automatically provision workspaces/agentic-dev-kit/<task_id>/work/.") },
                            { "backend", EnumProp("Execution backend: 'local' (default, local Ollama via Core/Standalone), 'cloud' (headless via Dual Cloud Router or Fixed Key in api_config.json), or 'auto' (prefers cloud when configured/available, else local).", "local", "cloud", "auto") },
                            { "harness", EnumProp("Coding harness for cloud tasks: 'opencode' (default), 'claude_code' (isolated Anthropic Messages harness), or 'auto' (prefers claude_code when installed in cloud mode). Local 6GB VRAM tasks stay on 'opencode'.", "opencode", "claude_code", "auto") },
                            { "router_engine", EnumProp("When backend uses cloud router mode: 'builtin' | 'freellmapi' | 'auto'.", "builtin", "freellmapi", "auto") },
                            { "model", Prop("string", "For backend='local': model tag from list_models (default 'qwen3.5:9b'). For backend='cloud': optional route/tier/model (e.g. 'route/coding', 'freellmapi/auto:smart', tier ID, or omit for smart coding default).") },
                            { "endpoint", Prop("object", "Optional. Run this one task on a model at an OpenAI-style address instead of the configured backend: { base_url, api_key, model, context_limit, output_limit }. Uses the opencode harness and needs no api_config.json. The key is passed on in memory only.") },
                            { "use_core", EnumProp("Runtime provider mode for local backend: 'auto' (default, uses Core if available), 'core', or 'standalone'.", "auto", "core", "standalone") },
                            { "runtime_preference", EnumProp("Intelligent runtime allocation preference for local backend: 'auto' (default: gpu -> gpu_cpu_offload -> cpu_ram), 'gpu', 'gpu_cpu_offload', 'cpu_ram', or 'wait'.", "auto", "gpu", "gpu_cpu_offload", "cpu_ram", "wait") },
                            { "wait_timeout_sec", Prop("integer", "Seconds to wait for GPU if runtime_preference='wait' before falling back to cpu_ram (default 30).") },
                            { "context_files", ArrayProp("Optional external or workspace file paths for read-only context reference.") },
                            { "timeout_sec", Prop("integer", "Hard timeout in seconds (default 300, max 1800).") },
                            { "keep_warm", Prop("boolean", "Keep leased local model/proxy warm after completion (default false in Core mode to return VRAM to Master, true in standalone mode).") }
                        },
                        new[] { "goal" }
                    )
                ),
                ToolDef(
                    "inspect_task_result",
                    "Inspect the saved task_report.json, workspace files, and PLAN/TASKS/NOTES artifacts for a completed or in-progress task_id or workspace without invoking an LLM.",
                    MakeSchema(
                        new Dictionary<string, object>
                        {
                            { "task_id", Prop("string", "Task ID under workspaces/agentic-dev-kit/<task_id>/.") },
                            { "workspace", Prop("string", "Optional explicit workspace directory path.") }
                        },
                        null
                    )
                ),
                ToolDef(
                    "portable_stop",
                    "Cleanly stop portable Ollama (11435), Tool Proxy, any tracked qa-env dev servers, lingering agent-browser processes, and release active agentic-dev-kit leases on Jarvis Core.",
                    MakeSchema(new Dictionary<string, object>(), null)
                ),
                ToolDef(
                    "web_search",
                    "Search the live web through the Jarvis research-engine module (multi-engine metasearch with key pools; woken via Core). Falls back to a built-in zero-key DuckDuckGo/Bing search when research-engine is unavailable.",
                    MakeSchema(
                        new Dictionary<string, object>
                        {
                            { "query", Prop("string", "Search query string.") },
                            { "max_results", Prop("integer", "Maximum number of search results to return (default 8, max 15).") }
                        },
                        new[] { "query" }
                    )
                ),
                ToolDef(
                    "web_fetch",
                    "Fetch a web page or API doc URL and extract clean readable text/markdown (supports Firecrawl key if configured, plus built-in HTML-to-text extraction with offset pagination).",
                    MakeSchema(
                        new Dictionary<string, object>
                        {
                            { "url", Prop("string", "HTTP/HTTPS URL to fetch.") },
                            { "max_chars", Prop("integer", "Maximum characters to return (default 16000).") },
                            { "offset", Prop("integer", "Character offset for paginating long pages (default 0).") }
                        },
                        new[] { "url" }
                    )
                ),
                ToolDef(
                    "deep_web_research",
                    "Deep web research via the Jarvis research-engine module: plans sub-questions, researches them in parallel across many sites, and returns a cited report with verified citations (can take several minutes). Falls back to a simple built-in multi-query search + fetch when research-engine is unavailable.",
                    MakeSchema(
                        new Dictionary<string, object>
                        {
                            { "topic", Prop("string", "Main research topic or question.") },
                            { "queries", ArrayProp("Optional list of specific search queries (1-4 queries). If omitted, searches topic directly.") },
                            { "max_pages", Prop("integer", "Maximum top pages to fetch & extract (default 5, max 8).") },
                            { "max_chars_per_page", Prop("integer", "Max extracted chars per fetched page (default 8000).") }
                        },
                        new[] { "topic" }
                    )
                )
            };

            var merged = new List<object>(tools);
            foreach (var rt in FetchRouterMcpTools())
            {
                merged.Add(rt);
            }
            return new Dictionary<string, object> { { "tools", merged.ToArray() } };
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
                    case "list_models":
                        return ToolListModels(args);
                    case "find_skill":
                        return ToolResult(Skills().FindText(JsonUtil.GetStr(args, "query")), false);
                    case "use_skill":
                        return ToolResult(Skills().UseText(JsonUtil.GetStr(args, "name"), JsonUtil.GetInt(args, "part", 1)), false);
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
                    case "inspect_task_result":
                        return ToolInspectTaskResult(args);
                    case "portable_stop":
                        return ToolStop(args);
                    case "web_search":
                        return ToolWebSearch(args);
                    case "web_fetch":
                        return ToolWebFetch(args);
                    case "deep_web_research":
                        return ToolDeepWebResearch(args);
                    default:
                        if (name.StartsWith("route_", StringComparison.OrdinalIgnoreCase))
                            return ToolProxyCloudRoute(name, args);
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
                models = ScanStandaloneManifestTags();
            }

            var coreHealth = JsonUtil.TryParseAny(TryHttpGet(_coreUrl + "/health", 1200)) as Dictionary<string, object>;
            bool coreOnline = coreHealth != null && JsonUtil.GetBool(coreHealth, "ok", false);
            var coreHardware = coreOnline ? (JsonUtil.TryParseAny(TryHttpGet(_coreUrl + "/v1/system/hardware", 2000)) as Dictionary<string, object>) : null;
            var coreModels = coreOnline ? (JsonUtil.TryParseAny(TryHttpGet(_coreUrl + "/v1/models", 2000)) as Dictionary<string, object>) : null;
            var coreLeases = coreOnline ? (JsonUtil.TryParseAny(TryHttpGet(_coreUrl + "/v1/leases", 2000)) as Dictionary<string, object>) : null;

            var result = new Dictionary<string, object>
            {
                { "ok", true },
                { "kit_root", _kitRoot },
                { "jarvis_mode", _jarvisMode },
                { "jarvis_workspaces_root", _jarvisWorkspacesRoot },
                { "core_exe_found", !string.IsNullOrEmpty(_coreExe) },
                { "core_url", _coreUrl },
                { "core_online", coreOnline },
                { "core_hardware", coreHardware },
                { "core_models", coreModels },
                { "core_leases", coreLeases },
                { "ollama_port_11435", ollamaUp },
                { "proxy_port_11436", proxyUp },
                { "browser_exe", FindBrowserExe() },
                { "binaries", binStatus },
                { "standalone_models", models }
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

        private static bool IsUncensoredTag(string tag)
        {
            if (string.IsNullOrWhiteSpace(tag)) return false;
            string l = tag.ToLowerInvariant();
            return l.Contains("rana") || l.Contains("abliterated") || l.Contains("uncensored") ||
                   l.Contains("obliterated") || l.Contains("izumx") || l.Contains("ornith") ||
                   l.Contains("heretic");
        }

        private static bool SupportsDualThinkTag(string tag)
        {
            if (string.IsNullOrWhiteSpace(tag)) return false;
            string l = tag.ToLowerInvariant();
            if (l.EndsWith("-think")) return false;
            if (l.Contains("qwen2.5") || l.Contains("qwen3-coder") || l.Contains("deepseek")) return false;
            return l.StartsWith("qwen3.5:") || l.StartsWith("qwen3:") || l.Contains("qwen3.5") ||
                   l.Contains("qwen3-") || l.Contains("rana") || l.Contains("omnicoder") ||
                   l.Contains("izumx") || l.Contains("ornith");
        }

        private static string InferModelProfile(string tag, bool uncensored)
        {
            string l = (tag ?? "").ToLowerInvariant();
            if (uncensored)
            {
                if (l.Contains("izumx") || l.Contains("cyber")) return "uncensored-cyber";
                if (l.Contains("omnicoder") || l.Contains("ornith")) return "uncensored-coding";
                return "uncensored-general";
            }
            if (l.Contains("coder") || l.Contains("devstral") || l.Contains("qwen3.5")) return "standard-coding";
            return "standard-general";
        }

        private static void EnrichModelMetadata(Dictionary<string, object> md)
        {
            if (md == null) return;
            string tag = JsonUtil.GetStr(md, "tag", "");
            bool unc = IsUncensoredTag(tag);
            bool dual = SupportsDualThinkTag(tag);
            md["uncensored"] = unc;
            md["supports_think"] = dual;
            md["think_tag"] = dual ? (tag + "-think") : null;
            md["profile"] = InferModelProfile(tag, unc);
        }

        private List<string> ScanStandaloneManifestTags()
        {
            var list = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string[] mRoots = new[]
            {
                Path.Combine(_kitRoot, "models", "manifests-v2"),
                Path.Combine(_kitRoot, "models", "manifests")
            };
            foreach (var mRoot in mRoots)
            {
                if (!Directory.Exists(mRoot)) continue;
                foreach (var mf in Directory.GetFiles(mRoot, "*", SearchOption.AllDirectories))
                {
                    if (mf.EndsWith("schema.json", StringComparison.OrdinalIgnoreCase)) continue;
                    string rel = mf.Substring(mRoot.Length).TrimStart('\\', '/');
                    var parts = rel.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
                    string tag = parts.Length >= 4
                        ? (string.Equals(parts[1], "library", StringComparison.OrdinalIgnoreCase)
                            ? (parts[2] + ":" + parts[3])
                            : (parts[1] + "/" + parts[2] + ":" + parts[3]))
                        : (parts.Length >= 2 ? string.Join(":", parts) : Path.GetFileName(mf));
                    if (seen.Add(tag)) list.Add(tag);
                }
            }
            string importsDir = Path.Combine(_kitRoot, "models", "imports");
            if (Directory.Exists(importsDir))
            {
                foreach (var gf in Directory.GetFiles(importsDir, "*.gguf"))
                {
                    string stem = Regex.Replace(Path.GetFileNameWithoutExtension(gf).ToLowerInvariant(), @"[^a-z0-9_\-\.]", "-").Trim('-');
                    string t = "custom-" + stem;
                    if (seen.Add(t)) list.Add(t);
                }
            }
            return list;
        }

        private Dictionary<string, object> ToolListModels(Dictionary<string, object> args)
        {
            var outMap = new Dictionary<string, object>
            {
                { "ok", true },
                { "jarvis_mode", _jarvisMode },
                { "core_url", _coreUrl }
            };
            var coreModels = JsonUtil.TryParseAny(TryHttpGet(_coreUrl + "/v1/models", 2500)) as Dictionary<string, object>;
            if (coreModels != null)
            {
                var rawModels = coreModels.ContainsKey("models") ? coreModels["models"] as object[] : null;
                if (rawModels != null && rawModels.Length > 0)
                {
                    outMap["source"] = "core";
                    foreach (var item in rawModels)
                    {
                        var md = item as Dictionary<string, object>;
                        if (md != null) EnrichModelMetadata(md);
                    }
                    outMap["models"] = rawModels;
                    outMap["domains"] = coreModels.ContainsKey("domains") ? coreModels["domains"] : new object[0];
                    return ToolResult(outMap, false);
                }
            }

            if (!string.IsNullOrEmpty(_coreExe) && File.Exists(_coreExe))
            {
                var scan = ProcUtil.RunCapture(_coreExe, new[] { "scan" }, _kitRoot, null, 10000);
                var scanObj = JsonUtil.TryParseAny(JsonUtil.GetStr(scan, "stdout")) as Dictionary<string, object>;
                if (scanObj != null)
                {
                    var rawModels = scanObj.ContainsKey("models") ? scanObj["models"] as object[] : null;
                    if (rawModels != null && rawModels.Length > 0)
                    {
                        outMap["source"] = "core_scan_cli";
                        foreach (var item in rawModels)
                        {
                            var md = item as Dictionary<string, object>;
                            if (md != null) EnrichModelMetadata(md);
                        }
                        outMap["models"] = rawModels;
                        outMap["domains"] = scanObj.ContainsKey("domains") ? scanObj["domains"] : new object[0];
                        return ToolResult(outMap, false);
                    }
                }
            }

            var standaloneTags = ScanStandaloneManifestTags();
            var standaloneEntries = new List<Dictionary<string, object>>();
            foreach (var t in standaloneTags)
            {
                var md = new Dictionary<string, object>
                {
                    { "tag", t },
                    { "domain", "agentic-coding" },
                    { "format", "ollama" }
                };
                EnrichModelMetadata(md);
                standaloneEntries.Add(md);
            }
            outMap["source"] = "standalone";
            outMap["models"] = standaloneEntries.ToArray();
            return ToolResult(outMap, false);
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

        private static string ReadTrimmedFile(string path, int maxChars)
        {
            try
            {
                if (!File.Exists(path)) return "";
                string txt = File.ReadAllText(path, Encoding.UTF8);
                if (txt.Length <= maxChars) return txt;
                return txt.Substring(0, maxChars) + "\n...[truncated]...";
            }
            catch { return ""; }
        }

        private static string ExtractAgentOutput(string rawOut)
        {
            if (string.IsNullOrEmpty(rawOut)) return "";
            string marker = "Tools:    read, write, edit, glob, grep, shell (offline mode)";
            int idx = rawOut.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
            {
                int lineEnd = rawOut.IndexOf('\n', idx);
                if (lineEnd >= 0)
                {
                    string after = rawOut.Substring(lineEnd + 1);
                    // Skip the closing banner line of '=' if present
                    string trimmed = after.TrimStart('\r', '\n');
                    if (trimmed.StartsWith("========"))
                    {
                        int nl = trimmed.IndexOf('\n');
                        if (nl >= 0) trimmed = trimmed.Substring(nl + 1);
                    }
                    int stopIdx = trimmed.IndexOf("\nReleasing Jarvis Core runtime lease", StringComparison.OrdinalIgnoreCase);
                    if (stopIdx < 0) stopIdx = trimmed.IndexOf("\nStopping portable Ollama services", StringComparison.OrdinalIgnoreCase);
                    if (stopIdx >= 0) trimmed = trimmed.Substring(0, stopIdx);
                    return TailString(trimmed.Trim(), 16000);
                }
            }
            return TailString(rawOut, 16000);
        }

        /// <summary>
        /// The remote model, when Core says it is Jarvis's master for coding tasks: its address, key and how much it holds.
        /// Without Core, or with a local master, or with coding switched off for it, this is null and nothing changes.
        /// </summary>
        private Dictionary<string, object> MasterEndpoint()
        {
            var found = JsonUtil.TryParseAny(TryHttpGet(_coreUrl + "/v1/master?module=agentic-dev-kit", 2000)) as Dictionary<string, object>;
            var far = found != null && JsonUtil.GetStr(found, "who") == "remote" ? JsonUtil.GetDict(found, "remote") : null;
            if (far == null) return null;
            try
            {
                return new Dictionary<string, object>
                {
                    { "base_url", JsonUtil.GetStr(far, "url") },
                    { "api_key", File.ReadAllText(JsonUtil.GetStr(far, "key_file")).Trim() },
                    { "model", JsonUtil.GetStr(far, "model") },
                    { "context_limit", JsonUtil.GetInt(far, "module_context", JsonUtil.GetInt(far, "context", 0)) }
                };
            }
            catch (Exception) { return null; }
        }

        private Dictionary<string, object> ToolRunAgentTask(Dictionary<string, object> args)
        {
            string taskId = SanitizeTaskId(JsonUtil.GetStr(args, "task_id", ""));
            if (string.IsNullOrWhiteSpace(taskId)) taskId = GenerateTaskId();

            var endpoint = JsonUtil.GetDict(args, "endpoint");
            // a task that may run off this computer follows the master; one that asked for the local model stays local
            string asked = JsonUtil.GetStr(args, "backend", "local").Trim().ToLowerInvariant();
            if (endpoint == null && (asked == "cloud" || asked == "auto")) endpoint = MasterEndpoint();
            if (endpoint != null)
            {
                Uri address;
                bool usable = Uri.TryCreate(JsonUtil.GetStr(endpoint, "base_url", ""), UriKind.Absolute, out address)
                    && (address.Scheme == "http" || address.Scheme == "https")
                    && !string.IsNullOrWhiteSpace(JsonUtil.GetStr(endpoint, "model", ""));
                if (!usable) throw new ArgumentException("endpoint needs an http(s) base_url and a model");
            }

            var argsWithTask = new Dictionary<string, object>(args);
            argsWithTask["task_id"] = taskId;
            string ws = ResolveWorkspace(argsWithTask, true);

            string goal = JsonUtil.GetStr(args, "goal");
            if (string.IsNullOrWhiteSpace(goal)) throw new ArgumentException("goal is required");
            string model = JsonUtil.GetStr(args, "model", "qwen3.5:9b");
            string backend = JsonUtil.GetStr(args, "backend", "local").Trim().ToLowerInvariant();
            if (backend != "local" && backend != "cloud" && backend != "auto") backend = "local";
            string harness = JsonUtil.GetStr(args, "harness", "opencode").Trim().ToLowerInvariant();
            if (harness != "opencode" && harness != "claude_code" && harness != "auto") harness = "opencode";
            string routerEngine = JsonUtil.GetStr(args, "router_engine", "").Trim().ToLowerInvariant();
            if (!string.IsNullOrEmpty(routerEngine) && routerEngine != "builtin" && routerEngine != "freellmapi" && routerEngine != "auto")
                routerEngine = "";
            int timeoutSec = Math.Max(30, Math.Min(1800, JsonUtil.GetInt(args, "timeout_sec", 300)));
            string useCoreMode = JsonUtil.GetStr(args, "use_core", "auto").ToLowerInvariant();
            string runtimePref = JsonUtil.GetStr(args, "runtime_preference", "auto").ToLowerInvariant();
            int waitTimeoutSec = Math.Max(0, Math.Min(120, JsonUtil.GetInt(args, "wait_timeout_sec", 30)));
            bool willUseCore = useCoreMode == "core" || (useCoreMode == "auto" && _jarvisMode);
            bool keepWarm = JsonUtil.GetBool(args, "keep_warm", !willUseCore);
            var ctxFiles = JsonUtil.GetStrList(args, "context_files");

            string resolvedBackend = backend;
            if (endpoint != null)
            {
                resolvedBackend = "cloud";
                harness = "opencode";
                routerEngine = "";
                model = "";
            }
            if (resolvedBackend == "auto")
            {
                var apiCfg = LoadApiConfigDict();
                string apiMode = apiCfg != null ? JsonUtil.GetStr(apiCfg, "mode", "unconfigured").ToLowerInvariant() : "unconfigured";
                if (apiMode == "fixed_key")
                {
                    var fk = JsonUtil.GetDict(apiCfg, "fixed_key");
                    bool fkOk = fk != null && !string.IsNullOrWhiteSpace(JsonUtil.GetStr(fk, "api_key")) && !string.IsNullOrWhiteSpace(JsonUtil.GetStr(fk, "model"));
                    resolvedBackend = fkOk ? "cloud" : "local";
                }
                else if (apiMode == "router")
                {
                    bool hasExtRouter = !string.IsNullOrEmpty(ResolveExternalRouterModRoot(apiCfg));
                    bool routerUp = hasExtRouter || !string.IsNullOrEmpty(DiscoverCloudRouterUrl(false));
                    resolvedBackend = routerUp ? "cloud" : "local";
                }
                else
                {
                    resolvedBackend = "local";
                }
            }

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

            var env = BuildWorkspaceEnv(ws, taskId);
            if (endpoint != null) env["PORTABLE_TASK_ENDPOINT"] = JsonUtil.Serialize(endpoint); // not on the command line: other programs can read that
            string memDir = env["PORTABLE_MEMORY_DIR"];
            string tmpDir = env.ContainsKey("PORTABLE_TEMP_DIR_OVERRIDE") ? env["PORTABLE_TEMP_DIR_OVERRIDE"] : "";
            string launchMetaPath = Path.Combine(memDir, "launch_meta.json");
            string reportPath = Path.Combine(memDir, "task_report.json");

            var before = SnapshotFiles(ws);

            string promptB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(fullPrompt.ToString()));
            string psCmd;
            if (resolvedBackend == "cloud")
            {
                string cloudLauncher = ScriptPath("cloud-launcher.ps1");
                psCmd =
                    "& { $ErrorActionPreference='Continue'; " +
                    "$p=[System.Text.Encoding]::UTF8.GetString([System.Convert]::FromBase64String('" + promptB64 + "')); " +
                    "& " + PsQuote(cloudLauncher) +
                    " -TargetDir " + PsQuote(ws) +
                    " -Harness " + PsQuote(harness) +
                    (string.IsNullOrEmpty(routerEngine) ? "" : " -RouterEngine " + PsQuote(routerEngine)) +
                    (!string.IsNullOrWhiteSpace(model) && !string.Equals(model, "qwen3.5:9b", StringComparison.OrdinalIgnoreCase) ? " -TierId " + PsQuote(model) : "") +
                    " -MemoryDirOverride " + PsQuote(memDir) +
                    (string.IsNullOrEmpty(tmpDir) ? "" : " -TempDirOverride " + PsQuote(tmpDir)) +
                    " -ResultMetaPath " + PsQuote(launchMetaPath) +
                    " -TaskId " + PsQuote(taskId) +
                    " -KeepRouterOnExit" +
                    " -Prompt $p; exit $LASTEXITCODE }";
            }
            else
            {
                string launcher = ScriptPath("launcher.ps1");
                string warmFlags = keepWarm ? " -ReuseWarmServices -KeepWarmOnExit" : "";
                string providerArg = useCoreMode == "core" ? "Core" : (useCoreMode == "standalone" ? "Standalone" : "Auto");
                psCmd =
                    "& { $ErrorActionPreference='Continue'; " +
                    "$p=[System.Text.Encoding]::UTF8.GetString([System.Convert]::FromBase64String('" + promptB64 + "')); " +
                    "& " + PsQuote(launcher) +
                    " -Mode LOCAL -LaunchTarget Agent" +
                    " -ModelTag " + PsQuote(model) +
                    " -TargetDir " + PsQuote(ws) +
                    " -RuntimeProvider " + PsQuote(providerArg) +
                    " -RuntimePreference " + PsQuote(runtimePref) +
                    " -WaitTimeoutSec " + waitTimeoutSec +
                    " -CoreUrl " + PsQuote(_coreUrl) +
                    " -MemoryDirOverride " + PsQuote(memDir) +
                    (string.IsNullOrEmpty(tmpDir) ? "" : " -TempDirOverride " + PsQuote(tmpDir)) +
                    " -ResultMetaPath " + PsQuote(launchMetaPath) +
                    " -TaskId " + PsQuote(taskId) +
                    warmFlags +
                    " -Prompt $p; exit $LASTEXITCODE }";
            }

            var run = ProcUtil.RunCapture(
                "powershell.exe",
                new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-OutputFormat", "Text", "-Command", psCmd },
                _kitRoot,
                env,
                timeoutSec * 1000
            );

            var after = SnapshotFiles(ws);
            var createdFiles = new List<string>();
            var modifiedFiles = new List<string>();
            var changedFiles = new List<string>();
            foreach (var kv in after)
            {
                string rel = kv.Key.Substring(ws.Length).TrimStart('\\', '/');
                long oldSig;
                if (!before.TryGetValue(kv.Key, out oldSig))
                {
                    createdFiles.Add(rel);
                    changedFiles.Add(rel);
                }
                else if (oldSig != kv.Value)
                {
                    modifiedFiles.Add(rel);
                    changedFiles.Add(rel);
                }
            }
            createdFiles.Sort(StringComparer.OrdinalIgnoreCase);
            modifiedFiles.Sort(StringComparer.OrdinalIgnoreCase);
            changedFiles.Sort(StringComparer.OrdinalIgnoreCase);

            string rawOut = StripAnsi(JsonUtil.GetStr(run, "stdout"));
            string rawErr = StripAnsi(JsonUtil.GetStr(run, "stderr"));
            int exitCode = JsonUtil.GetInt(run, "exit_code", -1);
            bool timedOut = JsonUtil.GetBool(run, "timed_out", false);
            bool ok = !timedOut && exitCode == 0;

            if ((timedOut || !ok) && resolvedBackend == "local" && willUseCore)
            {
                // Ensure Core lease and any orphaned tool proxy are released even on timeout/kill
                TryHttpPost(_coreUrl + "/v1/runtime/release", "{\"module\":\"agentic-dev-kit\",\"unload\":true}", 5000);
            }

            Dictionary<string, object> launchMeta = null;
            if (File.Exists(launchMetaPath))
            {
                launchMeta = JsonUtil.TryParseAny(File.ReadAllText(launchMetaPath, Encoding.UTF8)) as Dictionary<string, object>;
            }

            var artifacts = new Dictionary<string, object>
            {
                { "plan_md", ReadTrimmedFile(Path.Combine(memDir, "PLAN.md"), 4000) },
                { "tasks_md", ReadTrimmedFile(Path.Combine(memDir, "TASKS.md"), 4000) },
                { "notes_md", ReadTrimmedFile(Path.Combine(memDir, "NOTES.md"), 4000) }
            };

            string reportedModel = (resolvedBackend == "cloud" && launchMeta != null && !string.IsNullOrWhiteSpace(JsonUtil.GetStr(launchMeta, "selected_model")))
                ? JsonUtil.GetStr(launchMeta, "selected_model")
                : (endpoint != null ? JsonUtil.GetStr(endpoint, "model", "") : model);
            string defaultRuntimeMode = resolvedBackend == "cloud" ? "cloud-router" : (willUseCore ? "core-leased" : "standalone");

            var payload = new Dictionary<string, object>
            {
                { "ok", ok },
                { "task_id", taskId },
                { "backend", resolvedBackend },
                { "harness", launchMeta != null && !string.IsNullOrWhiteSpace(JsonUtil.GetStr(launchMeta, "harness")) ? JsonUtil.GetStr(launchMeta, "harness") : (resolvedBackend == "local" ? "opencode" : harness) },
                { "router_engine", launchMeta != null && !string.IsNullOrWhiteSpace(JsonUtil.GetStr(launchMeta, "router_engine")) ? JsonUtil.GetStr(launchMeta, "router_engine") : routerEngine },
                { "model", reportedModel },
                { "runtime_mode", launchMeta != null ? JsonUtil.GetStr(launchMeta, "runtime_mode", defaultRuntimeMode) : defaultRuntimeMode },
                { "execution_mode", launchMeta != null ? JsonUtil.GetStr(launchMeta, "execution_mode", "") : "" },
                { "runtime_tier_reason", launchMeta != null ? JsonUtil.GetStr(launchMeta, "runtime_tier_reason", "") : "" },
                { "error", launchMeta != null ? JsonUtil.GetStr(launchMeta, "error", "") : "" },
                { "core_lease", launchMeta },
                { "workspace", ws },
                { "memory_dir", memDir },
                { "qa_db", env["PORTABLE_QA_DB"] },
                { "report_file", reportPath },
                { "exit_code", exitCode },
                { "timed_out", timedOut },
                { "elapsed_ms", run["elapsed_ms"] },
                { "created_files", createdFiles },
                { "modified_files", modifiedFiles },
                { "changed_files", changedFiles },
                { "artifacts", artifacts },
                { "agent_output", ExtractAgentOutput(rawOut) },
                { "launcher_output_tail", TailString(rawOut, 4000) },
                { "stderr", TailString(rawErr, 4000) }
            };

            try
            {
                File.WriteAllText(reportPath, JsonUtil.Serialize(payload), new UTF8Encoding(false));
            }
            catch { }

            return ToolResult(payload, !ok);
        }

        private Dictionary<string, object> ToolInspectTaskResult(Dictionary<string, object> args)
        {
            string taskId = SanitizeTaskId(JsonUtil.GetStr(args, "task_id", ""));
            string wsRaw = JsonUtil.GetStr(args, "workspace", "");
            string ws = "";
            string memDir = "";
            if (!string.IsNullOrWhiteSpace(wsRaw))
            {
                ws = Path.GetFullPath(wsRaw.Trim());
                memDir = ComputeMemoryDir(ws, taskId);
            }
            else if (!string.IsNullOrWhiteSpace(taskId) && !string.IsNullOrEmpty(_jarvisWorkspacesRoot))
            {
                string taskRoot = Path.Combine(_jarvisWorkspacesRoot, taskId);
                ws = Path.Combine(taskRoot, "work");
                memDir = Path.Combine(taskRoot, "meta");
            }
            else
            {
                throw new ArgumentException("Provide either task_id or workspace");
            }

            string reportPath = Path.Combine(memDir, "task_report.json");
            object reportObj = File.Exists(reportPath) ? JsonUtil.TryParseAny(File.ReadAllText(reportPath, Encoding.UTF8)) : null;

            var files = new List<Dictionary<string, object>>();
            if (Directory.Exists(ws))
            {
                foreach (var f in Directory.GetFiles(ws, "*", SearchOption.AllDirectories))
                {
                    if (f.Contains("\\.git\\") || f.Contains("\\node_modules\\") || f.Contains("\\__pycache__\\")) continue;
                    var fi = new FileInfo(f);
                    files.Add(new Dictionary<string, object>
                    {
                        { "path", f.Substring(ws.Length).TrimStart('\\', '/') },
                        { "bytes", fi.Length }
                    });
                }
            }

            return ToolResult(new Dictionary<string, object>
            {
                { "ok", true },
                { "task_id", taskId },
                { "workspace", ws },
                { "memory_dir", memDir },
                { "report_exists", File.Exists(reportPath) },
                { "report", reportObj },
                { "workspace_files", files },
                { "artifacts", new Dictionary<string, object>
                    {
                        { "plan_md", ReadTrimmedFile(Path.Combine(memDir, "PLAN.md"), 4000) },
                        { "tasks_md", ReadTrimmedFile(Path.Combine(memDir, "TASKS.md"), 4000) },
                        { "notes_md", ReadTrimmedFile(Path.Combine(memDir, "NOTES.md"), 4000) }
                    }
                }
            }, false);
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
            string coreReleaseResp = null;
            if (_jarvisMode)
            {
                coreReleaseResp = TryHttpPost(_coreUrl + "/v1/runtime/release", "{\"module\":\"agentic-dev-kit\",\"unload\":true}", 5000);
            }
            bool ok = !JsonUtil.GetBool(run, "timed_out", false) && JsonUtil.GetInt(run, "exit_code", -1) == 0;
            return ToolResult(new Dictionary<string, object>
            {
                { "ok", ok },
                { "stopped", ok },
                { "core_release", JsonUtil.TryParseAny(coreReleaseResp) ?? coreReleaseResp },
                { "elapsed_ms", run["elapsed_ms"] },
                { "stderr", JsonUtil.GetStr(run, "stderr") }
            }, !ok);
        }

        private Dictionary<string, object> LoadApiConfigDict()
        {
            try
            {
                string envP = Environment.GetEnvironmentVariable("PORTABLE_API_CONFIG_PATH");
                string p = !string.IsNullOrWhiteSpace(envP) ? envP : Path.Combine(_kitRoot, "agent", "config", "api_config.json");
                if (File.Exists(p)) return JsonUtil.TryParseAny(File.ReadAllText(p, Encoding.UTF8)) as Dictionary<string, object>;
            }
            catch { }
            return null;
        }

        private string ResolveExternalRouterModRoot(Dictionary<string, object> apiCfg)
        {
            try
            {
                var rDict = apiCfg != null ? JsonUtil.GetDict(apiCfg, "router") : null;
                string rel = rDict != null ? JsonUtil.GetStr(rDict, "module_rel_path", "../cloud-router") : "../cloud-router";
                if (!string.IsNullOrWhiteSpace(rel))
                {
                    string cand = Path.GetFullPath(Path.Combine(_kitRoot, rel));
                    if (Directory.Exists(cand) && File.Exists(Path.Combine(cand, "bin", "cloud-router.exe"))) return cand;
                }
                string sib = Path.GetFullPath(Path.Combine(_kitRoot, "..", "cloud-router"));
                if (Directory.Exists(sib) && File.Exists(Path.Combine(sib, "bin", "cloud-router.exe"))) return sib;
            }
            catch { }
            return null;
        }

        private List<Dictionary<string, string>> LoadOrderedSearchKeys()
        {
            var list = new List<Dictionary<string, string>>();
            try
            {
                var cfgCandidates = new List<string>
                {
                    Path.Combine(_kitRoot, "agent", "config", "cloud_tiers.json")
                };
                string extMod = ResolveExternalRouterModRoot(LoadApiConfigDict());
                if (!string.IsNullOrEmpty(extMod))
                    cfgCandidates.Insert(0, Path.Combine(extMod, "config", "cloud_tiers.json"));
                else
                    cfgCandidates.Add(Path.GetFullPath(Path.Combine(_kitRoot, "..", "cloud-router", "config", "cloud_tiers.json")));

                string cfgPath = null;
                foreach (string c in cfgCandidates)
                {
                    if (File.Exists(c)) { cfgPath = c; break; }
                }
                if (cfgPath != null)
                {
                    var doc = JsonUtil.TryParseAny(File.ReadAllText(cfgPath, Encoding.UTF8)) as Dictionary<string, object>;
                    if (doc != null && doc.ContainsKey("search_keys"))
                    {
                        var arr = doc["search_keys"] as object[];
                        if (arr == null && doc["search_keys"] is System.Collections.ArrayList)
                            arr = ((System.Collections.ArrayList)doc["search_keys"]).ToArray();
                        if (arr != null)
                        {
                            foreach (var item in arr)
                            {
                                var sd = item as Dictionary<string, object>;
                                if (sd == null) continue;
                                if (!JsonUtil.GetBool(sd, "enabled", true)) continue;
                                string prov = JsonUtil.GetStr(sd, "provider", "").Trim().ToLowerInvariant();
                                string key = JsonUtil.GetStr(sd, "api_key", "").Trim();
                                string label = JsonUtil.GetStr(sd, "label", prov);
                                if (!string.IsNullOrWhiteSpace(prov) && !string.IsNullOrWhiteSpace(key))
                                {
                                    list.Add(new Dictionary<string, string>
                                    {
                                        { "provider", prov },
                                        { "api_key", key },
                                        { "label", label }
                                    });
                                }
                            }
                        }
                    }
                    if (list.Count == 0 && doc != null)
                    {
                        var search = JsonUtil.GetDict(doc, "search");
                        if (search != null)
                        {
                            var map = new[] {
                                new[] { "tavily_api_key", "tavily" },
                                new[] { "exa_api_key", "exa" },
                                new[] { "brave_api_key", "brave" },
                                new[] { "serper_api_key", "serper" },
                                new[] { "firecrawl_api_key", "firecrawl" }
                            };
                            foreach (var m in map)
                            {
                                string v = JsonUtil.GetStr(search, m[0], "").Trim();
                                if (!string.IsNullOrWhiteSpace(v))
                                {
                                    list.Add(new Dictionary<string, string>
                                    {
                                        { "provider", m[1] },
                                        { "api_key", v },
                                        { "label", m[1] }
                                    });
                                }
                            }
                        }
                    }
                }
            }
            catch { }
            return list;
        }

        private static string HttpDo(string method, string url, string jsonBody, Dictionary<string, string> headers, int timeoutMs, out int statusCode)
        {
            statusCode = 0;
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = method;
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            req.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";
            req.AllowAutoRedirect = true;
            if (headers != null)
            {
                foreach (var kv in headers)
                {
                    try { req.Headers[kv.Key] = kv.Value; } catch { }
                }
            }
            if (jsonBody != null)
            {
                req.ContentType = "application/json; charset=utf-8";
                byte[] b = Encoding.UTF8.GetBytes(jsonBody);
                req.ContentLength = b.Length;
                using (var s = req.GetRequestStream()) s.Write(b, 0, b.Length);
            }
            try
            {
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    statusCode = (int)resp.StatusCode;
                    return sr.ReadToEnd();
                }
            }
            catch (WebException wex)
            {
                if (wex.Response is HttpWebResponse)
                {
                    using (var r = (HttpWebResponse)wex.Response)
                    using (var sr = new StreamReader(r.GetResponseStream(), Encoding.UTF8))
                    {
                        statusCode = (int)r.StatusCode;
                        return sr.ReadToEnd();
                    }
                }
                throw;
            }
        }

        private List<Dictionary<string, object>> ExecuteSearchWaterfall(string query, int maxResults, out string usedProvider, out List<string> warnings)
        {
            usedProvider = "none";
            warnings = new List<string>();
            var orderedKeys = LoadOrderedSearchKeys();

            foreach (var sk in orderedKeys)
            {
                string prov = sk["provider"];
                string apiKey = sk["api_key"];
                string label = sk["label"];
                if (prov == "firecrawl") continue;

                try
                {
                    if (prov == "tavily")
                    {
                        int st;
                        string body = JsonUtil.Serialize(new Dictionary<string, object>
                        {
                            { "api_key", apiKey },
                            { "query", query },
                            { "max_results", maxResults },
                            { "search_depth", "advanced" }
                        });
                        string raw = HttpDo("POST", "https://api.tavily.com/search", body, null, 20000, out st);
                        var doc = JsonUtil.TryParseAny(raw) as Dictionary<string, object>;
                        var arr = doc != null && doc.ContainsKey("results") ? doc["results"] as object[] : null;
                        if (st >= 200 && st < 300 && arr != null)
                        {
                            var outList = new List<Dictionary<string, object>>();
                            foreach (var item in arr)
                            {
                                var d = item as Dictionary<string, object>;
                                if (d == null) continue;
                                outList.Add(new Dictionary<string, object>
                                {
                                    { "title", JsonUtil.GetStr(d, "title") },
                                    { "url", JsonUtil.GetStr(d, "url") },
                                    { "snippet", JsonUtil.GetStr(d, "content") }
                                });
                            }
                            usedProvider = "tavily (" + label + ")";
                            return outList;
                        }
                        warnings.Add(label + " HTTP " + st);
                    }
                    else if (prov == "exa")
                    {
                        int st;
                        string body = JsonUtil.Serialize(new Dictionary<string, object>
                        {
                            { "query", query },
                            { "numResults", maxResults },
                            { "type", "auto" },
                            { "contents", new Dictionary<string, object> { { "text", new Dictionary<string, object> { { "maxCharacters", 800 } } } } }
                        });
                        var hdr = new Dictionary<string, string> { { "x-api-key", apiKey } };
                        string raw = HttpDo("POST", "https://api.exa.ai/search", body, hdr, 20000, out st);
                        var doc = JsonUtil.TryParseAny(raw) as Dictionary<string, object>;
                        var arr = doc != null && doc.ContainsKey("results") ? doc["results"] as object[] : null;
                        if (st >= 200 && st < 300 && arr != null)
                        {
                            var outList = new List<Dictionary<string, object>>();
                            foreach (var item in arr)
                            {
                                var d = item as Dictionary<string, object>;
                                if (d == null) continue;
                                outList.Add(new Dictionary<string, object>
                                {
                                    { "title", JsonUtil.GetStr(d, "title") },
                                    { "url", JsonUtil.GetStr(d, "url") },
                                    { "snippet", JsonUtil.GetStr(d, "text") }
                                });
                            }
                            usedProvider = "exa (" + label + ")";
                            return outList;
                        }
                        warnings.Add(label + " HTTP " + st);
                    }
                    else if (prov == "brave")
                    {
                        int st;
                        var hdr = new Dictionary<string, string> { { "X-Subscription-Token", apiKey }, { "Accept", "application/json" } };
                        string url = "https://api.search.brave.com/res/v1/web/search?q=" + Uri.EscapeDataString(query) + "&count=" + maxResults;
                        string raw = HttpDo("GET", url, null, hdr, 20000, out st);
                        var doc = JsonUtil.TryParseAny(raw) as Dictionary<string, object>;
                        var web = doc != null ? JsonUtil.GetDict(doc, "web") : null;
                        var arr = web != null && web.ContainsKey("results") ? web["results"] as object[] : null;
                        if (st >= 200 && st < 300 && arr != null)
                        {
                            var outList = new List<Dictionary<string, object>>();
                            foreach (var item in arr)
                            {
                                var d = item as Dictionary<string, object>;
                                if (d == null) continue;
                                outList.Add(new Dictionary<string, object>
                                {
                                    { "title", JsonUtil.GetStr(d, "title") },
                                    { "url", JsonUtil.GetStr(d, "url") },
                                    { "snippet", JsonUtil.GetStr(d, "description") }
                                });
                            }
                            usedProvider = "brave (" + label + ")";
                            return outList;
                        }
                        warnings.Add(label + " HTTP " + st);
                    }
                    else if (prov == "serper")
                    {
                        int st;
                        var hdr = new Dictionary<string, string> { { "X-API-KEY", apiKey } };
                        string body = JsonUtil.Serialize(new Dictionary<string, object> { { "q", query }, { "num", maxResults } });
                        string raw = HttpDo("POST", "https://google.serper.dev/search", body, hdr, 20000, out st);
                        var doc = JsonUtil.TryParseAny(raw) as Dictionary<string, object>;
                        var arr = doc != null && doc.ContainsKey("organic") ? doc["organic"] as object[] : null;
                        if (st >= 200 && st < 300 && arr != null)
                        {
                            var outList = new List<Dictionary<string, object>>();
                            foreach (var item in arr)
                            {
                                var d = item as Dictionary<string, object>;
                                if (d == null) continue;
                                outList.Add(new Dictionary<string, object>
                                {
                                    { "title", JsonUtil.GetStr(d, "title") },
                                    { "url", JsonUtil.GetStr(d, "link") },
                                    { "snippet", JsonUtil.GetStr(d, "snippet") }
                                });
                            }
                            usedProvider = "serper (" + label + ")";
                            return outList;
                        }
                        warnings.Add(label + " HTTP " + st);
                    }
                }
                catch (Exception ex) { warnings.Add(label + ": " + ex.Message); }
            }

            // Zero-key DuckDuckGo HTML fallback
            try
            {
                int st;
                string ddgUrl = "https://html.duckduckgo.com/html/?q=" + Uri.EscapeDataString(query);
                string html = HttpDo("GET", ddgUrl, null, null, 20000, out st);
                if (st >= 200 && st < 300 && !string.IsNullOrEmpty(html))
                {
                    var ddgResults = ParseDuckDuckGoHtml(html, maxResults);
                    if (ddgResults.Count > 0)
                    {
                        usedProvider = "duckduckgo-free";
                        return ddgResults;
                    }
                }
                warnings.Add("duckduckgo HTTP " + st + " (0 parsed results)");
            }
            catch (Exception ex) { warnings.Add("duckduckgo: " + ex.Message); }

            // Zero-key Bing HTML secondary fallback
            try
            {
                int st;
                string bingUrl = "https://www.bing.com/search?q=" + Uri.EscapeDataString(query);
                string html = HttpDo("GET", bingUrl, null, null, 20000, out st);
                if (st >= 200 && st < 300 && !string.IsNullOrEmpty(html))
                {
                    var bingResults = ParseBingHtml(html, maxResults);
                    if (bingResults.Count > 0)
                    {
                        usedProvider = "bing-free";
                        return bingResults;
                    }
                }
                warnings.Add("bing HTTP " + st);
            }
            catch (Exception ex) { warnings.Add("bing: " + ex.Message); }

            return new List<Dictionary<string, object>>();
        }

        private static List<Dictionary<string, object>> ParseDuckDuckGoHtml(string html, int maxResults)
        {
            var list = new List<Dictionary<string, object>>();
            var linkRx = new Regex("<a[^>]*class=\"[^\"]*result__a[^\"]*\"[^>]*href=\"([^\"]+)\"[^>]*>(.*?)</a>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            var snipRx = new Regex("<a[^>]*class=\"[^\"]*result__snippet[^\"]*\"[^>]*>(.*?)</a>|<div[^>]*class=\"[^\"]*result__snippet[^\"]*\"[^>]*>(.*?)</div>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            var links = linkRx.Matches(html);
            var snips = snipRx.Matches(html);
            for (int i = 0; i < links.Count && list.Count < maxResults; i++)
            {
                string rawHref = WebUtility.HtmlDecode(links[i].Groups[1].Value);
                string title = CleanHtmlInline(links[i].Groups[2].Value);
                string url = UnwrapDdgUrl(rawHref);
                if (string.IsNullOrWhiteSpace(url) || url.StartsWith("/")) continue;
                string snippet = i < snips.Count ? CleanHtmlInline(!string.IsNullOrEmpty(snips[i].Groups[1].Value) ? snips[i].Groups[1].Value : snips[i].Groups[2].Value) : "";
                list.Add(new Dictionary<string, object>
                {
                    { "title", title },
                    { "url", url },
                    { "snippet", snippet }
                });
            }
            return list;
        }

        private static string UnwrapDdgUrl(string href)
        {
            if (href.StartsWith("//")) href = "https:" + href;
            int idx = href.IndexOf("uddg=", StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
            {
                string sub = href.Substring(idx + 5);
                int amp = sub.IndexOf('&');
                if (amp >= 0) sub = sub.Substring(0, amp);
                return Uri.UnescapeDataString(sub);
            }
            return href;
        }

        private static List<Dictionary<string, object>> ParseBingHtml(string html, int maxResults)
        {
            var list = new List<Dictionary<string, object>>();
            var blockRx = new Regex("<li class=\"b_algo\"[^>]*>(.*?)</li>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            var aRx = new Regex("<h2[^>]*>\\s*<a[^>]*href=\"(https?://[^\"]+)\"[^>]*>(.*?)</a>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            var pRx = new Regex("<p[^>]*>(.*?)</p>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            foreach (Match bm in blockRx.Matches(html))
            {
                if (list.Count >= maxResults) break;
                var am = aRx.Match(bm.Groups[1].Value);
                if (!am.Success) continue;
                var pm = pRx.Match(bm.Groups[1].Value);
                list.Add(new Dictionary<string, object>
                {
                    { "title", CleanHtmlInline(am.Groups[2].Value) },
                    { "url", WebUtility.HtmlDecode(am.Groups[1].Value) },
                    { "snippet", pm.Success ? CleanHtmlInline(pm.Groups[1].Value) : "" }
                });
            }
            return list;
        }

        private static string CleanHtmlInline(string s)
        {
            string noTags = Regex.Replace(s ?? "", "<[^>]+>", " ");
            return Regex.Replace(WebUtility.HtmlDecode(noTags), "\\s+", " ").Trim();
        }

        private static string HtmlToCleanText(string html, out string title)
        {
            title = "";
            if (string.IsNullOrEmpty(html)) return "";
            var tm = Regex.Match(html, "<title[^>]*>(.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            if (tm.Success) title = CleanHtmlInline(tm.Groups[1].Value);

            string s = Regex.Replace(html, "<(script|style|noscript|svg|iframe)[^>]*>.*?</\\1>", " ", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            s = Regex.Replace(s, "<!--.*?-->", " ", RegexOptions.Singleline);
            s = Regex.Replace(s, "<(h[1-6])[^>]*>(.*?)</\\1>", "\n## $2\n", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            s = Regex.Replace(s, "<li[^>]*>(.*?)</li>", "\n- $1", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            s = Regex.Replace(s, "<a[^>]*href=\"(https?://[^\"]+)\"[^>]*>(.*?)</a>", " $2 ($1) ", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            s = Regex.Replace(s, "<(br|p|div|tr|section|article|header|footer)[^>]*>", "\n", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, "<[^>]+>", " ");
            s = WebUtility.HtmlDecode(s);
            s = Regex.Replace(s, "[ \\t\\r]+", " ");
            s = Regex.Replace(s, "\\n\\s*\\n+", "\n\n");
            return s.Trim();
        }

        private Dictionary<string, object> FetchSingleUrl(string url, int maxChars, int offset)
        {
            var orderedKeys = LoadOrderedSearchKeys();
            string title = "";
            string fullText = "";
            string methodUsed = "direct-http";

            foreach (var sk in orderedKeys)
            {
                if (sk["provider"] != "firecrawl") continue;
                try
                {
                    int st;
                    var hdr = new Dictionary<string, string> { { "Authorization", "Bearer " + sk["api_key"] } };
                    string body = JsonUtil.Serialize(new Dictionary<string, object>
                    {
                        { "url", url },
                        { "formats", new[] { "markdown" } }
                    });
                    string raw = HttpDo("POST", "https://api.firecrawl.dev/v1/scrape", body, hdr, 25000, out st);
                    var doc = JsonUtil.TryParseAny(raw) as Dictionary<string, object>;
                    var data = doc != null ? JsonUtil.GetDict(doc, "data") : null;
                    if (st >= 200 && st < 300 && data != null && !string.IsNullOrEmpty(JsonUtil.GetStr(data, "markdown")))
                    {
                        fullText = JsonUtil.GetStr(data, "markdown");
                        var meta = JsonUtil.GetDict(data, "metadata");
                        if (meta != null) title = JsonUtil.GetStr(meta, "title");
                        methodUsed = "firecrawl (" + sk["label"] + ")";
                        break;
                    }
                }
                catch { }
            }

            if (string.IsNullOrEmpty(fullText))
            {
                int st;
                string raw = HttpDo("GET", url, null, null, 20000, out st);
                if (st < 200 || st >= 400)
                {
                    return new Dictionary<string, object>
                    {
                        { "ok", false },
                        { "url", url },
                        { "status", st },
                        { "error", "HTTP " + st }
                    };
                }
                if (raw.TrimStart().StartsWith("{") || raw.TrimStart().StartsWith("["))
                    fullText = raw;
                else
                    fullText = HtmlToCleanText(raw, out title);
            }

            int totalLen = fullText.Length;
            if (offset < 0) offset = 0;
            if (offset >= totalLen) offset = 0;
            int take = Math.Min(maxChars, Math.Max(0, totalLen - offset));
            string slice = fullText.Substring(offset, take);

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "url", url },
                { "title", title },
                { "method", methodUsed },
                { "total_chars", totalLen },
                { "offset", offset },
                { "returned_chars", slice.Length },
                { "has_more", (offset + slice.Length) < totalLen },
                { "content", slice }
            };
        }

        private Dictionary<string, object> DeepResearchViaEngine(string topic, List<string> queries, int maxPages)
        {
            string question = topic;
            if (queries != null && queries.Count > 0) question += " (consider: " + string.Join("; ", queries.ToArray()) + ")";
            var body = new Dictionary<string, object> { { "question", question }, { "depth", "auto" } };
            if (maxPages > 0) body["max_pages"] = Math.Min(300, maxPages);
            var start = ResearchEngineCall("POST", "/v1/research", body, 90000);
            string jobId = start == null ? "" : JsonUtil.GetStr(start, "job_id");
            if (string.IsNullOrEmpty(jobId)) return null;
            var deadline = DateTime.UtcNow.AddMinutes(25);
            while (DateTime.UtcNow < deadline)
            {
                System.Threading.Thread.Sleep(5000);
                var st = ResearchEngineCall("GET", "/v1/jobs/" + jobId + "?events=0", null, 30000);
                if (st == null) continue;
                string state = JsonUtil.GetStr(st, "state");
                if (state == "done")
                {
                    var r = JsonUtil.GetDict(st, "result") ?? new Dictionary<string, object>();
                    return new Dictionary<string, object> { { "ok", true }, { "provider", "research-engine" }, { "job_id", jobId }, { "topic", topic }, { "report", JsonUtil.GetStr(r, "answer") }, { "sources", r.ContainsKey("sources") ? r["sources"] : new object[0] }, { "citation_report", r.ContainsKey("citation_report") ? r["citation_report"] : null }, { "result_id", JsonUtil.GetStr(r, "result_id") } };
                }
                if (state == "error" || state == "cancelled") return new Dictionary<string, object> { { "ok", false }, { "provider", "research-engine" }, { "job_id", jobId }, { "error", JsonUtil.GetStr(st, "error", state) } };
            }
            return new Dictionary<string, object> { { "ok", false }, { "provider", "research-engine" }, { "job_id", jobId }, { "error", "still running after 25 min; poll GET /modules/research-engine/v1/jobs/" + jobId } };
        }

        // ---- research-engine delegation (decoupled web search / deep research; see modules/research-engine) ----
        private Dictionary<string, object> ResearchEngineCall(string method, string subPath, Dictionary<string, object> body, int timeoutMs)
        {
            string url = _coreUrl + "/modules/research-engine" + subPath;
            string raw = method == "GET" ? TryHttpGet(url, timeoutMs) : TryHttpPost(url, JsonUtil.Serialize(body ?? new Dictionary<string, object>()), timeoutMs);
            if (string.IsNullOrWhiteSpace(raw)) return null;
            var d = JsonUtil.ParseObject(raw);
            if (d == null || d.ContainsKey("error") && !d.ContainsKey("hits") && !d.ContainsKey("job_id") && !d.ContainsKey("state")) return null;
            return d;
        }

        private Dictionary<string, object> ToolWebSearch(Dictionary<string, object> args)
        {
            string query = JsonUtil.GetStr(args, "query");
            if (string.IsNullOrWhiteSpace(query)) throw new ArgumentException("query is required");
            int maxResults = Math.Min(15, Math.Max(1, JsonUtil.GetInt(args, "max_results", 8)));
            var re = ResearchEngineCall("POST", "/v1/search", new Dictionary<string, object> { { "query", query }, { "max_results", maxResults } }, 90000);
            var reHits = re != null && re.ContainsKey("hits") ? re["hits"] as object[] : null;
            if (reHits == null && re != null && re.ContainsKey("hits") && re["hits"] is System.Collections.ArrayList) reHits = ((System.Collections.ArrayList)re["hits"]).ToArray();
            if (reHits != null && reHits.Length > 0)
            {
                var mapped = new List<object>();
                foreach (var o in reHits)
                {
                    var h = o as Dictionary<string, object>;
                    if (h == null) continue;
                    mapped.Add(new Dictionary<string, object> { { "title", JsonUtil.GetStr(h, "title") }, { "url", JsonUtil.GetStr(h, "url") }, { "snippet", JsonUtil.GetStr(h, "snippet") }, { "published", JsonUtil.GetStr(h, "published") } });
                    if (mapped.Count >= maxResults) break;
                }
                return ToolResult(new Dictionary<string, object> { { "ok", true }, { "provider", "research-engine" }, { "query", query }, { "count", mapped.Count }, { "results", mapped.ToArray() }, { "warnings", new string[0] } }, false);
            }
            string provider;
            List<string> warnings;
            var results = ExecuteSearchWaterfall(query, maxResults, out provider, out warnings);
            return ToolResult(new Dictionary<string, object>
            {
                { "ok", results.Count > 0 },
                { "provider", provider },
                { "query", query },
                { "count", results.Count },
                { "results", results },
                { "warnings", warnings }
            }, results.Count == 0);
        }

        private Dictionary<string, object> ToolWebFetch(Dictionary<string, object> args)
        {
            string url = JsonUtil.GetStr(args, "url");
            if (string.IsNullOrWhiteSpace(url)) throw new ArgumentException("url is required");
            int maxChars = Math.Min(64000, Math.Max(500, JsonUtil.GetInt(args, "max_chars", 16000)));
            int offset = Math.Max(0, JsonUtil.GetInt(args, "offset", 0));
            var res = FetchSingleUrl(url, maxChars, offset);
            return ToolResult(res, !JsonUtil.GetBool(res, "ok", false));
        }

        private Dictionary<string, object> ToolDeepWebResearch(Dictionary<string, object> args)
        {
            string topic = JsonUtil.GetStr(args, "topic");
            if (string.IsNullOrWhiteSpace(topic)) throw new ArgumentException("topic is required");
            var reDeep = DeepResearchViaEngine(topic, JsonUtil.GetStrList(args, "queries"), JsonUtil.GetInt(args, "max_pages", 0));
            if (reDeep != null) return ToolResult(reDeep, false);
            var queries = JsonUtil.GetStrList(args, "queries");
            if (queries.Count == 0) queries.Add(topic);
            if (queries.Count > 4) queries = queries.GetRange(0, 4);

            int maxPages = Math.Min(8, Math.Max(1, JsonUtil.GetInt(args, "max_pages", 5)));
            int maxCharsPerPage = Math.Min(20000, Math.Max(1000, JsonUtil.GetInt(args, "max_chars_per_page", 8000)));

            var allResults = new List<Dictionary<string, object>>();
            var seenUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var providersUsed = new List<string>();
            var warnings = new List<string>();

            foreach (var q in queries)
            {
                string prov;
                List<string> warns;
                var rList = ExecuteSearchWaterfall(q, 6, out prov, out warns);
                if (!providersUsed.Contains(prov)) providersUsed.Add(prov);
                warnings.AddRange(warns);
                foreach (var r in rList)
                {
                    string u = JsonUtil.GetStr(r, "url");
                    if (!string.IsNullOrWhiteSpace(u) && seenUrls.Add(u))
                    {
                        r["query"] = q;
                        allResults.Add(r);
                    }
                }
            }

            int toFetch = Math.Min(maxPages, allResults.Count);
            var fetchedPages = new Dictionary<string, object>[toFetch];
            if (toFetch > 0)
            {
                using (var done = new CountdownEvent(toFetch))
                {
                    for (int i = 0; i < toFetch; i++)
                    {
                        int idx = i;
                        ThreadPool.QueueUserWorkItem(delegate
                        {
                            try
                            {
                                string u = JsonUtil.GetStr(allResults[idx], "url");
                                var f = FetchSingleUrl(u, maxCharsPerPage, 0);
                                f["search_title"] = JsonUtil.GetStr(allResults[idx], "title");
                                f["search_snippet"] = JsonUtil.GetStr(allResults[idx], "snippet");
                                fetchedPages[idx] = f;
                            }
                            catch (Exception ex)
                            {
                                fetchedPages[idx] = new Dictionary<string, object>
                                {
                                    { "ok", false },
                                    { "url", JsonUtil.GetStr(allResults[idx], "url") },
                                    { "error", ex.Message }
                                };
                            }
                            finally { done.Signal(); }
                        });
                    }
                    done.Wait(45000);
                }
            }

            return ToolResult(new Dictionary<string, object>
            {
                { "ok", allResults.Count > 0 },
                { "topic", topic },
                { "queries_run", queries },
                { "providers", providersUsed },
                { "total_unique_results", allResults.Count },
                { "fetched_pages", fetchedPages },
                { "additional_links", allResults.Count > toFetch ? allResults.GetRange(toFetch, allResults.Count - toFetch) : new List<Dictionary<string, object>>() },
                { "warnings", warnings }
            }, allResults.Count == 0);
        }

        private string DiscoverCloudRouterUrl(bool autoStart)
        {
            var apiCfg = LoadApiConfigDict();
            string mode = apiCfg != null ? JsonUtil.GetStr(apiCfg, "mode", "").Trim().ToLowerInvariant() : "";
            if (mode == "fixed_key") return null;

            string envUrl = Environment.GetEnvironmentVariable("PORTABLE_CLOUD_ROUTER_URL");
            if (!string.IsNullOrWhiteSpace(envUrl))
            {
                string u = envUrl.TrimEnd('/');
                if (TryHttpGet(u + "/health", 800) != null) return u;
            }

            string extMod = ResolveExternalRouterModRoot(apiCfg);
            if (!string.IsNullOrEmpty(extMod))
            {
                string extPortFile = Path.Combine(extMod, "logs", "cloud_router.port");
                if (File.Exists(extPortFile))
                {
                    try
                    {
                        int p;
                        if (int.TryParse(File.ReadAllText(extPortFile, Encoding.UTF8).Trim(), out p) && p > 0)
                        {
                            string u = "http://127.0.0.1:" + p;
                            if (TryHttpGet(u + "/health", 800) != null) return u;
                        }
                    }
                    catch { }
                }
            }

            string portFile = Path.Combine(_kitRoot, "logs", "cloud_router.port");
            if (File.Exists(portFile))
            {
                try
                {
                    int p;
                    if (int.TryParse(File.ReadAllText(portFile, Encoding.UTF8).Trim(), out p) && p > 0)
                    {
                        string u = "http://127.0.0.1:" + p;
                        if (TryHttpGet(u + "/health", 800) != null) return u;
                    }
                }
                catch { }
            }

            for (int p = 11437; p <= 11441; p++)
            {
                if (p == 11440) continue;
                string u = "http://127.0.0.1:" + p;
                string hr = TryHttpGet(u + "/health", 450);
                if (hr != null && hr.Contains("\"port\"")) return u;
            }

            if (autoStart)
            {
                if (!string.IsNullOrWhiteSpace(_coreUrl))
                {
                    string ensureRaw = TryHttpPost(_coreUrl + "/v1/services/cloud-router/ensure", "{}", 15000);
                    if (!string.IsNullOrWhiteSpace(ensureRaw))
                    {
                        var ed = JsonUtil.TryParseAny(ensureRaw) as Dictionary<string, object>;
                        string ep = ed != null ? JsonUtil.GetStr(ed, "endpoint_url", "") : "";
                        if (!string.IsNullOrWhiteSpace(ep) && TryHttpGet(ep.TrimEnd('/') + "/health", 800) != null) return ep.TrimEnd('/');
                    }
                }
                string routerExe = !string.IsNullOrEmpty(extMod) ? Path.Combine(extMod, "bin", "cloud-router.exe") : Path.Combine(_kitRoot, "agent", "bin", "cloud-router.exe");
                string workDir = !string.IsNullOrEmpty(extMod) ? extMod : _kitRoot;
                if (File.Exists(routerExe))
                {
                    for (int p = 11437; p <= 11441; p++)
                    {
                        if (p == 11440) continue;
                        try
                        {
                            var psi = new ProcessStartInfo
                            {
                                FileName = routerExe,
                                Arguments = "--port " + p,
                                UseShellExecute = false,
                                CreateNoWindow = true,
                                WorkingDirectory = workDir
                            };
                            Process.Start(psi);
                            for (int attempt = 0; attempt < 20; attempt++)
                            {
                                Thread.Sleep(150);
                                string u = "http://127.0.0.1:" + p;
                                if (TryHttpGet(u + "/health", 400) != null) return u;
                            }
                        }
                        catch { }
                    }
                }
            }
            return null;
        }

        private List<object> FetchRouterMcpTools()
        {
            var result = new List<object>();
            string baseUrl = DiscoverCloudRouterUrl(false);
            if (!string.IsNullOrEmpty(baseUrl))
            {
                string rpc = JsonUtil.Serialize(new Dictionary<string, object>
                {
                    { "jsonrpc", "2.0" },
                    { "id", 1 },
                    { "method", "tools/list" },
                    { "params", new Dictionary<string, object>() }
                });
                string raw = TryHttpPost(baseUrl + "/mcp", rpc, 2000);
                var doc = JsonUtil.TryParseAny(raw) as Dictionary<string, object>;
                var resDict = doc != null ? JsonUtil.GetDict(doc, "result") : null;
                if (resDict != null && resDict.ContainsKey("tools"))
                {
                    var arr = resDict["tools"] as object[];
                    if (arr != null) { result.AddRange(arr); return result; }
                    var al = resDict["tools"] as System.Collections.ArrayList;
                    if (al != null) { foreach (var it in al) result.Add(it); return result; }
                }
            }

            // Fallback static declarations when CloudRouterProxy isn't running yet (also picks up custom lists from cloud_tiers.json)
            var chatSchema = MakeSchema(new Dictionary<string, object>
            {
                { "prompt", Prop("string", "User prompt text (alternative to messages).") },
                { "system", Prop("string", "Optional system prompt.") },
                { "messages", ArrayProp("OpenAI-style message objects (supports multimodal image_url, input_audio, file/document parts).") },
                { "attachments", ArrayProp("Optional attachments [{type:'image'|'document'|'audio'|'video', data, mime_type, url, filename}].") },
                { "complexity", Prop("string", "Optional task complexity: low | medium | high | xhigh.") },
                { "preferred_model", Prop("string", "Optional preferred model ID or club name.") }
            }, null);

            result.Add(ToolDef("route_list_endpoints", "List all Cloud Router endpoints, slugs, supported modalities, latency stats, and health.", MakeSchema(new Dictionary<string, object>(), null)));
            result.Add(ToolDef("route_chat", "Route conversational or multimodal requests through the Chat list.", chatSchema));
            result.Add(ToolDef("route_coding", "Route coding/debugging requests through the Coding list.", chatSchema));
            result.Add(ToolDef("route_embeddings", "Generate embedding vectors through the Embeddings list.", MakeSchema(new Dictionary<string, object>
            {
                { "input", Prop("string", "Input text or array to embed.") },
                { "preferred_model", Prop("string", "Optional preferred embeddings model.") }
            }, new[] { "input" })));
            result.Add(ToolDef("route_rerank", "Rerank candidate documents against a search query through the Rerank list.", MakeSchema(new Dictionary<string, object>
            {
                { "query", Prop("string", "Search query to rank documents against.") },
                { "documents", ArrayProp("List of candidate document strings.") },
                { "top_n", Prop("integer", "Optional maximum results to return.") },
                { "preferred_model", Prop("string", "Optional preferred rerank model.") }
            }, new[] { "query", "documents" })));
            result.Add(ToolDef("route_audio", "Route audio tasks (task='tts' speech synthesis or task='transcription' audio->text).", MakeSchema(new Dictionary<string, object>
            {
                { "task", Prop("string", "tts | transcription") },
                { "input", Prop("string", "Text for speech synthesis (tts).") },
                { "voice", Prop("string", "Voice name (tts).") },
                { "output_path", Prop("string", "Optional file path to save generated TTS audio.") },
                { "audio_base64", Prop("string", "Base64 audio bytes (transcription).") },
                { "audio_path", Prop("string", "Local audio file path (transcription).") },
                { "preferred_model", Prop("string", "Optional preferred model.") }
            }, null)));
            result.Add(ToolDef("route_video", "Route video generation requests through the Video list.", MakeSchema(new Dictionary<string, object>
            {
                { "prompt", Prop("string", "Video generation prompt.") },
                { "preferred_model", Prop("string", "Optional preferred video model.") }
            }, new[] { "prompt" })));
            result.Add(ToolDef("route_fusion", "Fan out prompt to k (2-5, default 3) distinct top models in parallel and synthesize one answer.", MakeSchema(new Dictionary<string, object>
            {
                { "prompt", Prop("string", "Prompt to synthesize across models.") },
                { "system", Prop("string", "Optional system prompt.") },
                { "k", Prop("integer", "Panel size 2-5 (default 3).") },
                { "endpoint", Prop("string", "Base list slug (default 'coding').") }
            }, new[] { "prompt" })));
            result.Add(ToolDef("route_invoke", "Invoke any built-in or custom routing list by slug.", MakeSchema(new Dictionary<string, object>
            {
                { "endpoint", Prop("string", "Target routing slug (e.g. roleplay-chatbot).") },
                { "prompt", Prop("string", "User prompt text.") },
                { "messages", ArrayProp("Optional OpenAI messages.") },
                { "complexity", Prop("string", "Optional complexity: low | medium | high | xhigh.") },
                { "preferred_model", Prop("string", "Optional preferred model.") }
            }, new[] { "endpoint" })));

            try
            {
                var cfgCandidates = new List<string>
                {
                    Path.Combine(_kitRoot, "agent", "config", "cloud_tiers.json")
                };
                string extMod = ResolveExternalRouterModRoot(LoadApiConfigDict());
                if (!string.IsNullOrEmpty(extMod)) cfgCandidates.Insert(0, Path.Combine(extMod, "config", "cloud_tiers.json"));
                string cfgFile = null;
                foreach (string c in cfgCandidates) { if (File.Exists(c)) { cfgFile = c; break; } }
                if (cfgFile != null)
                {
                    var cfgDoc = JsonUtil.TryParseAny(File.ReadAllText(cfgFile, Encoding.UTF8)) as Dictionary<string, object>;
                    if (cfgDoc != null && cfgDoc.ContainsKey("routing_lists"))
                    {
                        var listsObj = cfgDoc["routing_lists"] as System.Collections.IEnumerable;
                        if (listsObj != null)
                        {
                            foreach (var item in listsObj)
                            {
                                var ld = item as Dictionary<string, object>;
                                if (ld == null || JsonUtil.GetBool(ld, "is_builtin", false)) continue;
                                string sl = JsonUtil.GetStr(ld, "slug", "");
                                string nm = JsonUtil.GetStr(ld, "name", sl);
                                if (!string.IsNullOrWhiteSpace(sl))
                                    result.Add(ToolDef("route_" + sl.Replace('-', '_'), "Custom routing list '" + nm + "' (slug: " + sl + ").", chatSchema));
                            }
                        }
                    }
                }
            }
            catch { }

            return result;
        }

        private Dictionary<string, object> CallFixedKeyChat(Dictionary<string, object> fk, Dictionary<string, object> args)
        {
            string bUrl = JsonUtil.GetStr(fk, "base_url", "").Trim().TrimEnd('/');
            string apiKey = JsonUtil.GetStr(fk, "api_key", "").Trim();
            string model = JsonUtil.GetStr(fk, "model", "").Trim();
            string dialect = JsonUtil.GetStr(fk, "dialect", "openai").Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(bUrl) || string.IsNullOrEmpty(apiKey) || string.IsNullOrEmpty(model))
                return ToolResult(new Dictionary<string, object> { { "ok", false }, { "error", "Fixed API key in api_config.json is incomplete." } }, true);

            object msgsObj;
            if (args != null && args.ContainsKey("messages") && args["messages"] != null) msgsObj = args["messages"];
            else
            {
                var ml = new List<object>();
                string sys = JsonUtil.GetStr(args, "system", "");
                if (!string.IsNullOrWhiteSpace(sys)) ml.Add(new Dictionary<string, object> { { "role", "system" }, { "content", sys } });
                ml.Add(new Dictionary<string, object> { { "role", "user" }, { "content", JsonUtil.GetStr(args, "prompt", "") } });
                msgsObj = ml.ToArray();
            }

            if (dialect != "openai")
                return ToolResult(new Dictionary<string, object> { { "ok", false }, { "error", "Direct MCP route_* in fixed_key mode currently supports OpenAI-compatible endpoints (dialect='openai'); use OpenCode directly for anthropic/gemini." } }, true);

            string endpoint = bUrl.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase) ? bUrl : (bUrl + "/chat/completions");
            var body = JsonUtil.Serialize(new Dictionary<string, object> { { "model", model }, { "messages", msgsObj }, { "stream", false } });
            var hdrs = new Dictionary<string, string> { { "Authorization", "Bearer " + apiKey } };
            int st;
            string raw = HttpDo("POST", endpoint, body, hdrs, 120000, out st);
            return ToolResult(raw, st < 200 || st >= 300);
        }

        private Dictionary<string, object> ToolProxyCloudRoute(string toolName, Dictionary<string, object> args)
        {
            var apiCfg = LoadApiConfigDict();
            string mode = apiCfg != null ? JsonUtil.GetStr(apiCfg, "mode", "").Trim().ToLowerInvariant() : "";
            if (mode == "fixed_key")
            {
                var fk = JsonUtil.GetDict(apiCfg, "fixed_key");
                if (toolName == "route_chat" || toolName == "route_coding" || toolName == "route_invoke")
                    return CallFixedKeyChat(fk, args);
                return ToolResult(new Dictionary<string, object> { { "ok", false }, { "error", "Tool '" + toolName + "' requires router mode (api_config.json mode='router')." } }, true);
            }

            // Respect requested router engine ('freellmapi' | 'builtin' | 'auto') via args -> PORTABLE_ROUTER_ENGINE -> api_config.json
            var rDict = apiCfg != null ? JsonUtil.GetDict(apiCfg, "router") : null;
            string reqRouter = JsonUtil.GetStr(args, "router", "").Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(reqRouter)) reqRouter = (Environment.GetEnvironmentVariable("PORTABLE_ROUTER_ENGINE") ?? "").Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(reqRouter) && rDict != null) reqRouter = JsonUtil.GetStr(rDict, "default_engine", "builtin").Trim().ToLowerInvariant();

            string baseUrl = DiscoverCloudRouterUrl(true);
            if (!string.IsNullOrEmpty(baseUrl) && (toolName == "route_chat" || toolName == "route_coding" || toolName == "route_invoke" || toolName == "route_fusion") &&
                (reqRouter == "freellmapi" || reqRouter == "auto"))
            {
                string slug = toolName == "route_invoke" ? JsonUtil.GetStr(args, "endpoint", JsonUtil.GetStr(args, "slug", "chat")) : toolName.Substring(6).Replace('_', '-');
                var sendArgs = new Dictionary<string, object>(args ?? new Dictionary<string, object>());
                sendArgs.Remove("router");
                var hdrs = new Dictionary<string, string> { { "X-Router-Engine", reqRouter } };
                int st;
                string rawHttp = HttpDo("POST", baseUrl + "/route/" + Uri.EscapeDataString(slug), JsonUtil.Serialize(sendArgs), hdrs, 185000, out st);
                if (st >= 200 && st < 300) return ToolResult(rawHttp, false);
            }

            if (string.IsNullOrEmpty(baseUrl))
            {
                return ToolResult(new Dictionary<string, object>
                {
                    { "ok", false },
                    { "error", "Cloud Router proxy is not running and could not be started automatically. Start modules\\cloud-router\\START.bat or configure api_config.json." }
                }, true);
            }

            string rpc = JsonUtil.Serialize(new Dictionary<string, object>
            {
                { "jsonrpc", "2.0" },
                { "id", 1 },
                { "method", "tools/call" },
                { "params", new Dictionary<string, object>
                    {
                        { "name", toolName },
                        { "arguments", args ?? new Dictionary<string, object>() }
                    }
                }
            });

            string raw = TryHttpPost(baseUrl + "/mcp", rpc, 185000);
            if (string.IsNullOrEmpty(raw))
            {
                return ToolResult(new Dictionary<string, object>
                {
                    { "ok", false },
                    { "error", "No response from Cloud Router HTTP MCP endpoint at " + baseUrl + "/mcp" }
                }, true);
            }
            var doc = JsonUtil.TryParseAny(raw) as Dictionary<string, object>;
            var res = doc != null ? JsonUtil.GetDict(doc, "result") : null;
            if (res != null) return res;

            return ToolResult(new Dictionary<string, object>
            {
                { "ok", false },
                { "raw_response", raw }
            }, true);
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
            try
            {
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | (SecurityProtocolType)3072 | (SecurityProtocolType)12288;
            }
            catch
            {
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            }
            string explicitRoot = "";
            string defaultWs = "";
            string logPath = "";
            string coreUrl = Environment.GetEnvironmentVariable("JARVIS_CORE_URL") ?? "http://127.0.0.1:11440";
            bool debugStderr = false;
            bool forceJarvis = false;
            bool suggestSkills = false;
            string findSkill = null;

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (a == "--help" || a == "-h")
                {
                    Console.Error.WriteLine("Portable Agentic Dev Kit MCP Server (stdio JSON-RPC 2.0)");
                    Console.Error.WriteLine("Usage: portable-mcp.exe [--kit-root DIR] [--workspace DIR] [--log FILE] [--core-url URL] [--jarvis] [--debug-stderr]");
                    Console.Error.WriteLine("       portable-mcp.exe --find-skill WORDS [--workspace DIR]   prints the skills that match");
                    Console.Error.WriteLine("       portable-mcp.exe --suggest-skills [--workspace DIR]   reads a task from stdin, prints the skills that fit it");
                    return 0;
                }
                if (a == "--kit-root" && i + 1 < args.Length) { explicitRoot = args[++i]; continue; }
                if (a == "--workspace" && i + 1 < args.Length) { defaultWs = args[++i]; continue; }
                if (a == "--log" && i + 1 < args.Length) { logPath = args[++i]; continue; }
                if (a == "--core-url" && i + 1 < args.Length) { coreUrl = args[++i]; continue; }
                if (a == "--find-skill" && i + 1 < args.Length) { findSkill = args[++i]; continue; }
                if (a == "--suggest-skills") { suggestSkills = true; continue; }
                if (a == "--jarvis") { forceJarvis = true; continue; }
                if (a == "--debug-stderr") { debugStderr = true; continue; }
            }

            if (suggestSkills || findSkill != null)
            {
                var utf8 = new UTF8Encoding(false);
                if (defaultWs == "") defaultWs = Environment.GetEnvironmentVariable("PORTABLE_WORKDIR") ?? "";
                var skills = new SkillLibrary(SkillLibrary.Roots(defaultWs));
                string answer = findSkill != null ? skills.FindText(findSkill, true) + "\n" : skills.SuggestText(new StreamReader(Console.OpenStandardInput(), utf8).ReadToEnd());
                using (var o = new StreamWriter(Console.OpenStandardOutput(), utf8)) o.Write(answer);
                return 0;
            }

            string kitRoot = DetectKitRoot(explicitRoot);
            if (string.IsNullOrWhiteSpace(logPath))
            {
                logPath = Path.Combine(kitRoot, "logs", "portable-mcp.log");
            }
            var server = new McpServer(kitRoot, defaultWs, logPath, debugStderr, coreUrl, forceJarvis);
            return server.Run();
        }
    }
}
