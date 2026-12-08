// ProjTaskTool - 复用 Proj 官方 BLL 层登记任务
// 默认试运行（不写库），必须显式传 --commit 才真正写入。
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ProjTaskTool
{
    internal static class Program
    {
        private static string _baseDir = @"D:\Proj";

        // 本机默认值配置：与 exe 同目录的 proj-defaults.json（不入库，各人自己填）。
        // 支持的键：base_dir / oper / tele / client / leader / category / status / days / conn
        private static Dictionary<string, string> _defaults = LoadDefaults();

        private static Dictionary<string, string> LoadDefaults()
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var p = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "proj-defaults.json");
                if (!System.IO.File.Exists(p)) return d;
                var json = System.IO.File.ReadAllText(p);
                foreach (System.Text.RegularExpressions.Match m in
                         System.Text.RegularExpressions.Regex.Matches(json, "\"([A-Za-z_]+)\"\\s*:\\s*\"([^\"]*)\""))
                    d[m.Groups[1].Value] = m.Groups[2].Value;
            }
            catch { }
            return d;
        }

        // 取默认值：配置文件 > 内置兜底
        private static string Def(string key, string fallback)
        {
            string v;
            return _defaults.TryGetValue(key, out v) && !string.IsNullOrWhiteSpace(v) ? v : fallback;
        }

        // WPF 富文本要求 STA 线程，这里包一层
        [STAThread]
        private static int Main(string[] rawArgs)
        {
            int code = 1;
            var t = new System.Threading.Thread(() => { code = Run(rawArgs); });
            t.SetApartmentState(System.Threading.ApartmentState.STA);
            t.Start();
            t.Join();
            return code;
        }

        private static int Run(string[] rawArgs)
        {
            try { return RunInner(rawArgs); }
            catch (Exception ex)
            {
                var e = ex; while (e.InnerException != null) e = e.InnerException;
                Console.Error.WriteLine("EX: " + e.GetType().Name + " | " + e.Message);
                Console.Error.WriteLine("ST: " + e.StackTrace);
                return 9;
            }
        }

        private static int RunInner(string[] rawArgs)
        {
            try { Console.OutputEncoding = Encoding.UTF8; } catch { }
            var args = ParseArgs(rawArgs);
            if (args.ContainsKey("help") || args.ContainsKey("h") || rawArgs.Length == 0) { PrintHelp(); return 0; }
            if (args.ContainsKey("base")) _baseDir = args["base"];

            AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
            {
                try {
                    var an = new AssemblyName(e.Name).Name;
                    var p = System.IO.Path.Combine(_baseDir, an + ".dll");
                    if (System.IO.File.Exists(p)) return Assembly.LoadFrom(p);
                } catch { }
                return null;
            };
            foreach (var dll in System.IO.Directory.GetFiles(_baseDir, "*.dll")) { try { Assembly.LoadFrom(dll); } catch { } }

            var asmBll = Assembly.LoadFrom(System.IO.Path.Combine(_baseDir, "BLL.dll"));
            var asmCore = Assembly.LoadFrom(System.IO.Path.Combine(_baseDir, "Core.dll"));
            var tBllTask = asmBll.GetType("BLL.Task", true);
            var tBllText = asmBll.GetType("BLL.Text", true);
            var tEnv = asmCore.GetType("Core.EnvironmentParameter", true);
            var tTask = asmCore.GetType("Core.Model.Task", true);
            var tText = asmCore.GetType("Core.Model.Text", true);

            string connStr = args.ContainsKey("conn") ? args["conn"]
                             : (!string.IsNullOrWhiteSpace(Def("conn", null)) ? Def("conn", null) : ReadConn(_baseDir));
            if (string.IsNullOrWhiteSpace(connStr)) { Console.Error.WriteLine("无法获得连接串，请用 --conn 指定"); return 2; }

            // 操作人默认写「林岳森」（用户本人），而不是 Windows 登录名
            string oper = args.ContainsKey("oper") ? args["oper"] : Def("oper", Environment.UserName);
            string machine = args.ContainsKey("machine") ? args["machine"] : Environment.MachineName;

            // --name 只在新建模式必填，--id 改字段模式不需要
            bool isEditMode = args.ContainsKey("id");
            bool isShowMode = args.ContainsKey("show");
            if (!isEditMode && !isShowMode && (!args.ContainsKey("name") || string.IsNullOrWhiteSpace(args["name"])))
            { Console.Error.WriteLine("缺少必填 --name"); return 2; }
            bool commit = args.ContainsKey("commit");

            tEnv.GetField("DBConnStr", BindingFlags.Public | BindingFlags.Static).SetValue(null, connStr);
            tEnv.GetField("Oper", BindingFlags.Public | BindingFlags.Static).SetValue(null, oper);

            var taskSvc = Activator.CreateInstance(tBllTask);
            var textSvc = Activator.CreateInstance(tBllText);
            // ---- 只读查看任务需求（--show 模式）：不写库，输出 Markdown 后结束 ----
            if (args.ContainsKey("show"))
                return RunShow(tBllTask, tTask, taskSvc, connStr, args);
            // ---- 改已有任务的字段（--id 模式）：在新建流程之前分流 ----
            if (isEditMode)
                return RunSet(tBllTask, tTask, taskSvc, connStr, args, rawArgs, commit);

            var task = tBllTask.GetMethod("NewTask").Invoke(taskSvc, null);
            var text = tBllText.GetMethod("NewText").Invoke(textSvc, null);

            Set(tTask, task, "parent_id", 0);
            Set(tTask, task, "oper", oper);
            Set(tTask, task, "machine", machine);
            string name = args["name"].Trim();
            if (name.Length > 50) name = name.Substring(0, 50);
            Set(tTask, task, "name", name);

            // 默认值：状态固定「开发中」，分类默认「开发」（用户约定）
            Set(tTask, task, "status", Def("status", "开发中"));
            Set(tTask, task, "category", Def("category", "开发"));

            if (args.ContainsKey("category")) Set(tTask, task, "category", args["category"]);
            if (args.ContainsKey("status")) Set(tTask, task, "status", args["status"]);
            if (args.ContainsKey("priority")) Set(tTask, task, "priority", args["priority"]);
            if (args.ContainsKey("score")) Set(tTask, task, "score", int.Parse(args["score"]));
            // 负责人默认与操作人一致（看板按负责人分列，留空会导致任务在新任务区/看板不可见）
            Set(tTask, task, "leader", args.ContainsKey("leader") ? args["leader"] : Def("leader", oper));
            // 客户默认 AIR，联系方式默认 陈诗韵（用户约定）
            Set(tTask, task, "client", args.ContainsKey("client") ? args["client"] : Def("client", ""));
            if (args.ContainsKey("requestor")) Set(tTask, task, "requestor", args["requestor"]);
            if (args.ContainsKey("ontop")) Set(tTask, task, "ontop", args["ontop"]);
            Set(tTask, task, "tele", args.ContainsKey("tele") ? args["tele"] : Def("tele", ""));
            if (args.ContainsKey("equipment")) Set(tTask, task, "equipment", args["equipment"]);
            // 设备类型勾选框对应关系（实测确认）：
            //   界面「单机」= isToplink（NULL 表示不勾，不要写 True）
            //   界面「激光」= isAIR
            //   界面「数据」= isData
            //   界面「AI」  = isAI
            // 默认只勾激光：isAIR=True，其余一律 False/NULL。
            Set(tTask, task, "isToplink", null);
            Set(tTask, task, "isAIR", "True");
            Set(tTask, task, "isData", "False");
            Set(tTask, task, "isAI", "False");

            if (args.ContainsKey("dev1")) Set(tTask, task, "dev1", args["dev1"]);
            if (args.ContainsKey("dev2")) Set(tTask, task, "dev2", args["dev2"]);
            if (args.ContainsKey("tester")) Set(tTask, task, "tester", args["tester"]);
            if (args.ContainsKey("task_admin")) Set(tTask, task, "task_admin", args["task_admin"]);

            foreach (var flag in new[] { "isAIR", "isData", "isAI", "isToplink" })
            {
                if (args.ContainsKey(flag))
                {
                    var v = args[flag].Trim().ToLowerInvariant();
                    bool b = v == "1" || v == "true" || v == "yes" || v == "y";
                    Set(tTask, task, flag, b ? "True" : "False");
                }
            }

            // 计划完成时间：显式 --plan_time 优先；否则用 --days（默认 7 天）从今天推算
            var baseDt = DateTime.Now;
            int days = 7;
            if (args.ContainsKey("days")) days = int.Parse(args["days"]);
            if (args.ContainsKey("plan_time")) Set(tTask, task, "plan_time", ParseDt(args["plan_time"]));
            else Set(tTask, task, "plan_time", baseDt.AddDays(days).Date);
            // ---- 描述：--note 纯文本 / --image 图片路径(多个用;分隔) / --imageDir 目录 ----
            string note = args.ContainsKey("note") ? args["note"] : null;
            var imgPaths = new List<string>();
            if (args.ContainsKey("image"))
                imgPaths.AddRange(args["image"].Split(';', '|'));
            if (args.ContainsKey("imageDir"))
            {
                var idir = args["imageDir"];
                if (System.IO.Directory.Exists(idir))
                {
                    var found = new List<string>();
                    found.AddRange(System.IO.Directory.GetFiles(idir, "*.png"));
                    found.AddRange(System.IO.Directory.GetFiles(idir, "*.jpg"));
                    found.Sort();
                    imgPaths.AddRange(found);
                }
            }
            var imgList = new List<string>();
            foreach (var ip in imgPaths)
                if (!string.IsNullOrWhiteSpace(ip) && System.IO.File.Exists(ip.Trim())) imgList.Add(ip.Trim());

            string rtfBase64 = null;
            string briefText = null;
            if (!string.IsNullOrWhiteSpace(note) || imgList.Count > 0)
            {
                var builder = new RtfDoc();
                if (!string.IsNullOrWhiteSpace(note)) builder.AddText(note);
                foreach (var ip in imgList) builder.AddImage(ip, 900);
                rtfBase64 = builder.ToRtfBase64();
                briefText = builder.PlainText;
            }

            if (!string.IsNullOrWhiteSpace(rtfBase64))
            {
                Set(tText, text, "oper", oper);
                Set(tText, text, "machine", machine);
                Set(tText, text, "text", rtfBase64);
                string brief = (briefText == null ? "" : briefText).Replace("\r", "").Replace("\n", " ").Trim();
                if (brief.Length > 1000) brief = brief.Substring(0, 1000);
                Set(tText, text, "brief", brief);
            }

            Console.WriteLine(commit ? "== 正式写入 ==" : "== 试运行，不写库 ==");
            Dump(tTask, task, new[] { "parent_id","name","category","status","priority","score","leader","oper",
                "machine","client","requestor","ontop","tele","equipment","dev1","dev2","tester","task_admin",
                "isAIR","isData","isAI","isToplink","request_time","reqired_time","plan_time","finish_time" });

            // 描述摘要
            if (!string.IsNullOrWhiteSpace(rtfBase64))
            {
                Console.WriteLine("--- 描述（富文本）---");
                Console.WriteLine("  图片数量   = " + imgList.Count);
                foreach (var ip in imgList) Console.WriteLine("    · " + System.IO.Path.GetFileName(ip));
                Console.WriteLine("  RTF base64 长度 = " + rtfBase64.Length);
                var bs = System.Text.Encoding.ASCII.GetString(Convert.FromBase64String(rtfBase64));
                Console.WriteLine("  含图片标记 = " + bs.Contains("\\pict"));
            }
            else Console.WriteLine("--- 描述 ---  （留空，不写 ttext）");

            int warn = 0;
            warn += CheckDict(connStr, "task_category", (string)Get(tTask, task, "category"), "category");
            warn += CheckDict(connStr, "task_status", (string)Get(tTask, task, "status"), "status");
            warn += CheckDict(connStr, "task_priority", (string)Get(tTask, task, "priority"), "priority");
            warn += CheckDict(connStr, "developer", (string)Get(tTask, task, "leader"), "leader");
            if (warn > 0) Console.WriteLine("  !!! 以上取值不在字典内，程序下拉框可能显示不出来");

            // 附件预检
            var preAttach = new List<string>();
            if (args.ContainsKey("attach"))
                foreach (var s in args["attach"].Split('|')) if (!string.IsNullOrWhiteSpace(s) && System.IO.File.Exists(s.Trim())) preAttach.Add(s.Trim());
            if (args.ContainsKey("attachDir") && System.IO.Directory.Exists(args["attachDir"]))
                preAttach.AddRange(System.IO.Directory.GetFiles(args["attachDir"]));
            if (preAttach.Count > 0)
            {
                Console.WriteLine("--- 附件 ---");
                foreach (var af in preAttach) Console.WriteLine("  · " + System.IO.Path.GetFileName(af) + "  (" + new System.IO.FileInfo(af).Length + " 字节)");
                string sfPreview = args.ContainsKey("shared") ? args["shared"] : GetSharedFolder(connStr);
                Console.WriteLine("  目标目录: " + System.IO.Path.Combine(System.IO.Path.Combine(sfPreview, DateTime.Now.ToString("yyyyMM")), "【任务号】 " + oper));
            }
            else Console.WriteLine("--- 附件 ---  （无）");

            if (!commit) { Console.WriteLine(); Console.WriteLine("试运行结束。加 --commit 正式登记。"); return 0; }

            object saved;
            try { saved = tBllTask.GetMethod("Save").Invoke(taskSvc, new[] { task }); }
            catch (Exception ex) { Console.Error.WriteLine("写入 ttask 失败: " + Flat(ex)); return 3; }

            int id = (int)Get(tTask, saved, "id");
            Console.WriteLine("已创建任务 id = " + id);

            if (!string.IsNullOrWhiteSpace(note))
            {
                try {
                    Set(tText, text, "task_id", id);
                    tBllText.GetMethod("Save").Invoke(textSvc, new[] { text });
                    Console.WriteLine("已写入描述 ttext");
                } catch (Exception ex) {
                    Console.Error.WriteLine("任务已建但描述写入失败: " + Flat(ex));
                    return 4;
                }
            }
            // ---- 附件：复制到共享目录 + 写 tattach ----
            var attachFiles = new List<string>();
            if (args.ContainsKey("attach"))
                attachFiles.AddRange(args["attach"].Split('|'));
            if (args.ContainsKey("attachDir"))
            {
                var adir = args["attachDir"];
                if (System.IO.Directory.Exists(adir))
                {
                    var found = new List<string>(System.IO.Directory.GetFiles(adir));
                    found.Sort();
                    attachFiles.AddRange(found);
                }
            }
            var attachList = new List<string>();
            foreach (var af in attachFiles)
                if (!string.IsNullOrWhiteSpace(af) && System.IO.File.Exists(af.Trim())) attachList.Add(af.Trim());

            if (attachList.Count > 0)
            {
                string shared = args.ContainsKey("shared") ? args["shared"] : GetSharedFolder(connStr);
                if (string.IsNullOrWhiteSpace(shared))
                {
                    Console.Error.WriteLine("未配置共享目录（tconfig.SharedFolder），无法上传附件");
                    return 5;
                }
                // 目录规则与程序一致：共享目录\\yyyyMM\\<任务号> <操作人>\\
                string monthDir = System.IO.Path.Combine(shared, DateTime.Now.ToString("yyyyMM"));
                string taskDir = System.IO.Path.Combine(monthDir, id + " " + oper);
                try
                {
                    if (!System.IO.Directory.Exists(taskDir)) System.IO.Directory.CreateDirectory(taskDir);
                }
                catch (Exception ex) { Console.Error.WriteLine("创建共享目录失败: " + ex.Message); return 5; }

                foreach (var af in attachList)
                {
                    var fn = System.IO.Path.GetFileName(af);
                    var dest = System.IO.Path.Combine(taskDir, fn);
                    try { System.IO.File.Copy(af, dest, true); Console.WriteLine("  已复制: " + fn); }
                    catch (Exception ex) { Console.Error.WriteLine("复制失败 " + fn + ": " + ex.Message); return 6; }
                }

                try
                {
                    var tBllAttach = asmBll.GetType("BLL.Attach", true);
                    var attachSvc = Activator.CreateInstance(tBllAttach);
                    var mSave = tBllAttach.GetMethod("Save", new Type[] { typeof(string[]), typeof(string), typeof(int) });
                    object ok = mSave.Invoke(attachSvc, new object[] { attachList.ToArray(), taskDir, id });
                    if (ok is bool && (bool)ok) Console.WriteLine("已写入附件记录 " + attachList.Count + " 个 -> " + taskDir);
                    else { Console.Error.WriteLine("附件记录写入返回失败"); return 6; }
                }
                catch (Exception ex) { Console.Error.WriteLine("写入附件记录失败: " + Flat(ex)); return 6; }
            }

            Console.WriteLine("完成。id = " + id + "  名称 = " + name);
            return 0;
        }

        // 从 tconfig.SharedFolder 读取附件共享根目录
        private static string GetSharedFolder(string connStr)
        {
            try
            {
                using (var cn = new MySql.Data.MySqlClient.MySqlConnection(connStr))
                {
                    cn.Open();
                    using (var cmd = cn.CreateCommand())
                    {
                        cmd.CommandText = "SELECT val FROM tconfig WHERE cat='SharedFolder' ORDER BY sn LIMIT 1";
                        object v = cmd.ExecuteScalar();
                        return v == null ? null : v.ToString();
                    }
                }
            }
            catch { return null; }
        }

        private static string ReadConn(string baseDir)
        {
            var cfg = System.IO.Path.Combine(baseDir, "Proj.exe.config");
            if (!System.IO.File.Exists(cfg)) return null;
            try {
                var doc = new System.Xml.XmlDocument();
                doc.Load(cfg);
                var n = doc.SelectSingleNode("//appSettings/add[@key='DBConnStr']");
                return n == null ? null : n.Attributes["value"].Value;
            } catch { return null; }
        }

        private static object Get(Type t, object o, string p)
        {
            var pi = t.GetProperty(p);
            return pi == null ? null : pi.GetValue(o, null);
        }

        private static void Set(Type t, object o, string p, object v)
        {
            var pi = t.GetProperty(p);
            if (pi == null) return;
            // v 为 null 时直接置空，供 isToplink 这类“不勾选”标志使用
            if (v == null) { if (!pi.PropertyType.IsValueType) pi.SetValue(o, null, null); return; }
            var pt = Nullable.GetUnderlyingType(pi.PropertyType) ?? pi.PropertyType;
            object val = v;
            if (val.GetType() != pt)
            {
                if (pt == typeof(DateTime)) val = Convert.ToDateTime(v);
                else if (pt == typeof(int)) val = Convert.ToInt32(v);
                else val = Convert.ChangeType(v, pt);
            }
            pi.SetValue(o, val, null);
        }

        private static DateTime ParseDt(string s)
        {
            DateTime dt;
            var fmts = new[] { "yyyy-MM-dd", "yyyy-M-d", "yyyy-MM-dd HH:mm", "yyyy-MM-dd HH:mm:ss", "yyyy/M/d" };
            if (DateTime.TryParseExact(s, fmts, CultureInfo.InvariantCulture, DateTimeStyles.None, out dt)) return dt;
            if (DateTime.TryParse(s, out dt)) return dt;
            throw new ArgumentException("无法解析日期: " + s);
        }

        private static void Dump(Type t, object o, string[] ps)
        {
            Console.WriteLine("--- 将登记的字段 ---");
            foreach (var p in ps)
            {
                var v = Get(t, o, p);
                Console.WriteLine("  {0,-14} = {1}", p, v == null ? "NULL" : v.ToString());
            }
        }

        private static int CheckDict(string connStr, string cat, string val, string label)
        {
            if (string.IsNullOrEmpty(val)) return 0;
            var all = Query(connStr, cat);
            if (all == null || all.Contains(val)) return 0;
            Console.WriteLine("  警告: " + label + " = \"" + val + "\" 不在字典 " + cat + "。可用: " + string.Join("/", all.OrderBy(x => x).ToArray()));
            return 1;
        }

        private static List<string> Query(string connStr, string cat)
        {
            try {
                using (var c = new MySql.Data.MySqlClient.MySqlConnection(connStr)) {
                    c.Open();
                    using (var cmd = c.CreateCommand()) {
                        cmd.CommandText = "SELECT val FROM tconfig WHERE cat=@c ORDER BY sn";
                        cmd.Parameters.AddWithValue("@c", cat);
                        var list = new List<string>();
                        using (var r = cmd.ExecuteReader()) { while (r.Read()) if (!r.IsDBNull(0)) list.Add(r.GetString(0)); }
                        return list;
                    }
                }
            } catch { return null; }
        }

        private static string Flat(Exception ex)
        {
            var sb = new StringBuilder();
            var e = ex;
            while (e != null) { sb.Append(e.GetType().Name).Append(": ").AppendLine(e.Message); e = e.InnerException; }
            return sb.ToString();
        }

        // ==================== 改已有任务字段（--id + --set） ====================

        // 界面上的人员格子与字段的对应关系（从 TaskDetail.dll 的 BAML 实测，不是按字面猜的）：
        //   负责人=leader  开发=dev1/dev2  测试=tester  验收=task_admin  需求=requirement
        private static readonly string[] PersonFields =
            { "leader", "requirement", "dev1", "dev2", "tester", "task_admin" };

        // 允许 --set 修改的字段白名单，拒绝未知字段名，避免写错列
        private static readonly string[] SettableFields =
        {
            "name", "status", "category", "priority", "score", "client", "tele", "requestor", "equipment",
            "leader", "requirement", "dev1", "dev2", "tester", "task_admin",
            "plan_time", "reqired_time", "request_time", "finish_time",
            "leader_finish_time", "requirement_finish_time", "dev1_finish_time", "dev2_finish_time",
            "tester_finish_time", "task_admin_finish_time",
            "is_leader_finish", "is_requirement_finish", "is_dev1_finish", "is_dev2_finish",
            "is_tester_finish", "is_task_admin_finish",
            "isAIR", "isData", "isAI", "isToplink", "ontop"
        };

        // --set 允许多次出现，ParseArgs 的字典会互相覆盖，所以单独按顺序扫一遍原始参数
        private static List<string[]> ExtractSets(string[] rawArgs)
        {
            var list = new List<string[]>();
            for (int i = 0; i < rawArgs.Length; i++)
            {
                if (!string.Equals(rawArgs[i].TrimStart('-'), "set", StringComparison.OrdinalIgnoreCase)) continue;
                if (i + 1 >= rawArgs.Length) continue;
                var pair = rawArgs[i + 1];
                int eq = pair.IndexOf('=');
                if (eq <= 0) { list.Add(new[] { pair.Trim(), "" }); continue; }
                list.Add(new[] { pair.Substring(0, eq).Trim(), pair.Substring(eq + 1) });
            }
            return list;
        }

        private static bool IsBoolField(string field)
        {
            return field.StartsWith("is_", StringComparison.Ordinal)
                || field == "isAIR" || field == "isData" || field == "isAI" || field == "isToplink";
        }

        // 库里 is_xxx_finish 的取值是 True / False / NULL，统一成这个口径
        private static string NormalizeBool(string s)
        {
            var v = s.Trim().ToLowerInvariant();
            if (v == "1" || v == "true" || v == "yes" || v == "y" || v == "是") return "True";
            if (v == "0" || v == "false" || v == "no" || v == "n" || v == "否") return "False";
            return s;
        }

        private static int RunSet(Type tBllTask, Type tTask, object taskSvc, string connStr,
                                  Dictionary<string, string> args, string[] rawArgs, bool commit)
        {
            int id;
            if (!int.TryParse(args["id"], out id)) { Console.Error.WriteLine("--id 必须是数字"); return 2; }

            var sets = ExtractSets(rawArgs);
            if (sets.Count == 0) { Console.Error.WriteLine("--id 模式至少要给一个 --set 字段=值"); return 2; }

            foreach (var kv in sets)
            {
                if (Array.IndexOf(SettableFields, kv[0]) < 0)
                {
                    Console.Error.WriteLine("不支持修改的字段: " + kv[0]);
                    Console.Error.WriteLine("可用字段: " + string.Join(", ", SettableFields));
                    return 2;
                }
            }

            var getM = tBllTask.GetMethod("Get", new Type[] { typeof(int) });
            var updM = tBllTask.GetMethod("Update", new Type[] { tTask });

            object task;
            try { task = getM.Invoke(taskSvc, new object[] { id }); }
            catch (Exception ex) { Console.Error.WriteLine("读取任务失败: " + Flat(ex)); return 3; }
            // BLL.Task.Get 对不存在的 id 不返回 null，而是返回空白对象，所以用 id 属性回校验
            var loadedId = Get(tTask, task, "id");
            if (task == null || loadedId == null || Convert.ToInt32(loadedId) != id)
            { Console.Error.WriteLine("任务不存在: " + id); return 3; }

            Console.WriteLine(commit ? "== 正式修改 ==" : "== 试运行，不写库 ==");
            Console.WriteLine("  任务 id = " + id + "  " + (string)Get(tTask, task, "name"));

            int warn = 0;
            foreach (var kv in sets)
            {
                var field = kv[0];
                var raw = IsBoolField(field) ? NormalizeBool(kv[1]) : kv[1];
                var before = Get(tTask, task, field);
                string err;
                if (!Assign(tTask, task, field, raw, out err))
                {
                    Console.Error.WriteLine("  字段 " + field + " 赋值失败: " + err);
                    return 4;
                }
                Console.WriteLine("  {0,-22} {1} -> {2}", field, Fmt(before), Fmt(Get(tTask, task, field)));

                if (field == "status") warn += CheckDict(connStr, "task_status", raw, "status");
                else if (field == "category") warn += CheckDict(connStr, "task_category", raw, "category");
                else if (field == "priority") warn += CheckDict(connStr, "task_priority", raw, "priority");
                else if (Array.IndexOf(PersonFields, field) >= 0)
                {
                    warn += CheckDict(connStr, "developer", raw, field);
                    if (raw.Length == 0)
                        Console.WriteLine("  提示: 清空 " + field + " 会同时清掉 is_" + field
                            + "_finish 与 " + field + "_finish_time（BLL 内置规则，非本工具所为）");
                }
            }
            if (warn > 0) Console.WriteLine("  !!! 以上取值不在字典内，程序下拉框可能显示不出来");

            if (!commit) { Console.WriteLine(); Console.WriteLine("试运行结束。加 --commit 正式修改。"); return 0; }

            object saved;
            try { saved = updM.Invoke(taskSvc, new object[] { task }); }
            catch (Exception ex) { Console.Error.WriteLine("写入失败: " + Flat(ex)); return 5; }

            Console.WriteLine("已更新任务 id = " + id);
            foreach (var kv in sets)
                Console.WriteLine("  {0,-22} = {1}", kv[0], Fmt(Get(tTask, saved, kv[0])));
            return 0;
        }

        // 按属性真实类型赋值；空字符串表示清空（引用类型与可空类型可直接置 NULL）
        private static bool Assign(Type t, object o, string field, string raw, out string err)
        {
            err = null;
            var pi = t.GetProperty(field);
            if (pi == null) { err = "属性不存在"; return false; }
            var pt = pi.PropertyType;
            var under = Nullable.GetUnderlyingType(pt);

            if (raw.Length == 0)
            {
                if (!pt.IsValueType || under != null) { pi.SetValue(o, null, null); return true; }
                err = "非可空值类型不能清空";
                return false;
            }

            var target = under ?? pt;
            try
            {
                if (target == typeof(string)) pi.SetValue(o, raw, null);
                else if (target == typeof(DateTime)) pi.SetValue(o, ParseDt(raw), null);
                else if (target == typeof(int)) pi.SetValue(o, int.Parse(raw), null);
                else pi.SetValue(o, Convert.ChangeType(raw, target), null);
                return true;
            }
            catch (Exception ex) { err = ex.Message; return false; }
        }

        private static string Fmt(object v)
        {
            if (v == null) return "NULL";
            var s = v.ToString();
            return s.Length == 0 ? "(空)" : s;
        }

        private static Dictionary<string, string> ParseArgs(string[] arr)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < arr.Length; i++)
            {
                var a = arr[i];
                if (!a.StartsWith("-")) continue;
                var key = a.TrimStart('-');
                string val = "true";
                if (key.Contains("=")) { var p = key.Split(new[] { '=' }, 2); key = p[0]; val = p[1]; }
                else if (i + 1 < arr.Length && !arr[i + 1].StartsWith("-")) { val = arr[++i]; }
                d[key] = val;
            }
            return d;
        }

        // ==================== 只读查看任务（--show）：输出需求 Markdown，不写库 ====================

        // 任务正文以 base64(RTF) 存在 ttext.text 里，图片是内嵌对象。
        // 直接提取纯文本时图片位置会被吃掉，所以图片单独导成 PNG，Markdown 里按原段落顺序插回引用。
        private sealed class DocPart
        {
            public bool IsImage;
            public string Text;
            public BitmapSource Image;
        }

        // 把 base64(RTF) 还原成「文字片段 / 图片」的有序列表。必须在 STA 线程中调用。
        private static List<DocPart> ParseRtf(string base64)
        {
            var parts = new List<DocPart>();
            byte[] bytes;
            try { bytes = Convert.FromBase64String(base64); }
            catch { parts.Add(new DocPart { Text = "（描述不是有效的 base64，无法还原）" }); return parts; }

            var rtb = new RichTextBox();
            rtb.Document = new FlowDocument();
            try
            {
                using (var ms = new System.IO.MemoryStream(bytes))
                {
                    var tr = new TextRange(rtb.Document.ContentStart, rtb.Document.ContentEnd);
                    tr.Load(ms, DataFormats.Rtf);
                }
            }
            catch
            {
                // 个别老描述可能直接存纯文本，退回原文
                parts.Add(new DocPart { Text = Encoding.UTF8.GetString(bytes) });
                return parts;
            }

            foreach (var block in rtb.Document.Blocks)
            {
                var para = block as Paragraph;
                if (para == null)
                {
                    // 列表、表格等其它块：直接取纯文本
                    var t = new TextRange(block.ContentStart, block.ContentEnd).Text.TrimEnd();
                    if (t.Length > 0) parts.Add(new DocPart { Text = t });
                    continue;
                }

                // 段落里图片与文字可能混排，按 inline 顺序切开
                var buf = new StringBuilder();
                foreach (var inline in para.Inlines)
                {
                    var ui = inline as InlineUIContainer;
                    if (ui != null)
                    {
                        var img = ui.Child as Image;
                        if (img != null && img.Source is BitmapSource)
                        {
                            var pending = buf.ToString().TrimEnd();
                            if (pending.Length > 0) { parts.Add(new DocPart { Text = pending }); buf.Clear(); }
                            parts.Add(new DocPart { IsImage = true, Image = (BitmapSource)img.Source });
                            continue;
                        }
                    }
                    var run = inline as Run;
                    if (run != null) { buf.Append(run.Text); continue; }
                    var lb = inline as LineBreak;
                    if (lb != null) { buf.AppendLine(); continue; }
                    // 其它 inline（超链接等）：取纯文本
                    try { buf.Append(new TextRange(inline.ContentStart, inline.ContentEnd).Text); } catch { }
                }
                var rest = buf.ToString().TrimEnd();
                if (rest.Length > 0) parts.Add(new DocPart { Text = rest });
            }
            return parts;
        }

        private static void AppendRow(StringBuilder md, string key, string val)
        {
            md.Append("| ").Append(key).Append(" | ").Append((val ?? "").Replace("|", "\\|"))
              .Append(" |").AppendLine();
        }

        private static int RunShow(Type tBllTask, Type tTask, object taskSvc, string connStr,
                                   Dictionary<string, string> args)
        {
            int id;
            if (!int.TryParse(args["show"], out id)) { Console.Error.WriteLine("--show 必须是任务号数字"); return 2; }

            var getM = tBllTask.GetMethod("Get", new Type[] { typeof(int) });
            object task;
            try { task = getM.Invoke(taskSvc, new object[] { id }); }
            catch (Exception ex) { Console.Error.WriteLine("读取任务失败: " + Flat(ex)); return 3; }
            var loadedId = Get(tTask, task, "id");
            if (task == null || loadedId == null || Convert.ToInt32(loadedId) != id)
            { Console.Error.WriteLine("任务不存在: " + id); return 3; }

            // ---- 输出位置：给了 --out 就写文件，否则打印到标准输出 ----
            string outFile = null;
            if (args.ContainsKey("out") && !string.IsNullOrWhiteSpace(args["out"]))
                outFile = System.IO.Path.GetFullPath(args["out"]);
            string outDir = outFile != null
                ? System.IO.Path.GetDirectoryName(outFile)
                : System.IO.Path.Combine(System.IO.Path.GetTempPath(), "proj-show");
            if (!System.IO.Directory.Exists(outDir)) System.IO.Directory.CreateDirectory(outDir);

            string imgDirName = id + "-img";
            string imgDir = args.ContainsKey("imgout") && !string.IsNullOrWhiteSpace(args["imgout"])
                ? System.IO.Path.GetFullPath(args["imgout"])
                : System.IO.Path.Combine(outDir, imgDirName);

            // ---- 正文：一个任务可能有多条 ttext 记录，按时间顺序全取 ----
            var texts = new List<string>();
            try
            {
                using (var c = new MySql.Data.MySqlClient.MySqlConnection(connStr))
                {
                    c.Open();
                    using (var cmd = c.CreateCommand())
                    {
                        cmd.CommandText = "SELECT text FROM ttext WHERE task_id=@t ORDER BY created_dt, id";
                        cmd.Parameters.AddWithValue("@t", id);
                        using (var r = cmd.ExecuteReader())
                            while (r.Read()) if (!r.IsDBNull(0)) texts.Add(r.GetString(0));
                    }
                }
            }
            catch (Exception ex) { Console.Error.WriteLine("读取描述失败: " + Flat(ex)); return 5; }

            var md = new StringBuilder();
            md.Append("# 任务 ").Append(id).Append(' ').Append(Fmt(Get(tTask, task, "name"))).AppendLine();
            md.AppendLine();
            md.AppendLine("| 项 | 值 |");
            md.AppendLine("|---|---|");
            AppendRow(md, "状态", Fmt(Get(tTask, task, "status")));
            AppendRow(md, "任务类别", Fmt(Get(tTask, task, "category")));
            AppendRow(md, "负责人", Fmt(Get(tTask, task, "leader")));
            AppendRow(md, "客户", Fmt(Get(tTask, task, "client")));
            AppendRow(md, "联系方式", Fmt(Get(tTask, task, "tele")));
            AppendRow(md, "需求人", Fmt(Get(tTask, task, "requestor")));
            AppendRow(md, "申请时间", Fmt(Get(tTask, task, "request_time")));
            AppendRow(md, "计划完成", Fmt(Get(tTask, task, "plan_time")));
            md.AppendLine();

            // ---- 需求正文 ----
            md.AppendLine("## 需求正文");
            md.AppendLine();
            int imgNo = 0;
            if (texts.Count == 0)
            {
                md.AppendLine("（该任务没有填写描述正文，需求可能在附件里）");
                md.AppendLine();
            }
            foreach (var raw in texts)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                foreach (var p in ParseRtf(raw))
                {
                    if (!p.IsImage)
                    {
                        var body = p.Text.Replace("\r\n", "\n").TrimEnd();
                        if (body.Trim().Length > 0) { md.AppendLine(body); md.AppendLine(); }
                        continue;
                    }
                    imgNo++;
                    if (!System.IO.Directory.Exists(imgDir)) System.IO.Directory.CreateDirectory(imgDir);
                    var png = System.IO.Path.Combine(imgDir, "img" + imgNo + ".png");
                    try
                    {
                        var enc = new PngBitmapEncoder();
                        enc.Frames.Add(BitmapFrame.Create(p.Image));
                        using (var fs = System.IO.File.Create(png)) enc.Save(fs);
                        md.Append("![图 ").Append(imgNo).Append("](").Append(imgDirName)
                          .Append("/img").Append(imgNo).Append(".png)").AppendLine();
                        md.AppendLine();
                    }
                    catch (Exception ex)
                    {
                        md.AppendLine("（第 " + imgNo + " 张图片导出失败：" + ex.Message + "）");
                        md.AppendLine();
                    }
                }
            }

            // ---- 附件：走 BLL.Task.GetAttachList，文件是否真实存在一并标出 ----
            var attaches = new List<object>();
            try
            {
                var am = tBllTask.GetMethod("GetAttachList", new Type[] { tTask });
                if (am != null)
                {
                    var raw = am.Invoke(taskSvc, new object[] { task }) as System.Collections.IEnumerable;
                    if (raw != null) foreach (var a in raw) if (a != null) attaches.Add(a);
                }
            }
            catch { }

            if (attaches.Count > 0)
            {
                md.AppendLine("## 附件");
                md.AppendLine();
                md.AppendLine("| 文件名 | 目录 | 文件状态 |");
                md.AppendLine("|---|---|---|");
                var tAttach = attaches[0].GetType();
                foreach (var a in attaches)
                {
                    var fn = Convert.ToString(Get(tAttach, a, "fileName"));
                    var fp = Convert.ToString(Get(tAttach, a, "filePath"));
                    var state = "文件缺失";
                    try
                    {
                        if (!string.IsNullOrWhiteSpace(fp) && !string.IsNullOrWhiteSpace(fn)
                            && System.IO.File.Exists(System.IO.Path.Combine(fp, fn))) state = "存在";
                    }
                    catch { }
                    md.Append("| ").Append((fn ?? "").Replace("|", "\\|"))
                      .Append(" | ").Append((fp ?? "").Replace("|", "\\|"))
                      .Append(" | ").Append(state).AppendLine(" |");
                }
                md.AppendLine();
            }

            var text = md.ToString();
            if (outFile != null)
            {
                System.IO.File.WriteAllText(outFile, text, new UTF8Encoding(false));
                Console.WriteLine("已写出: " + outFile);
                if (imgNo > 0) Console.WriteLine("图片目录: " + imgDir);
            }
            else Console.Write(text);
            return 0;
        }

        private static void PrintHelp()
        {
            Console.WriteLine("ProjTaskTool - 用 Proj 官方 BLL 层登记任务");
            Console.WriteLine("");
            Console.WriteLine("试运行:  ProjTaskTool --name \"任务名\" 选项...");
            Console.WriteLine("正式写入: 追加 --commit");
            Console.WriteLine("");
            Console.WriteLine("必填: --name <任务名>  最长50字");
            Console.WriteLine("默认值: 来自 exe 同目录的 proj-defaults.json，缺省则 状态=开发中 分类=开发");
            Console.WriteLine("        设备只勾激光(isAIR)  计划完成=今天+7天");
            Console.WriteLine("");
            Console.WriteLine("常用: --category <分类>  --status <状态>  --priority <1-7>  --score <分值>");
            Console.WriteLine("      --days <N>            工期天数，默认7（决定计划完成时间）");
            Console.WriteLine("      --client <客户>       默认 AIR");
            Console.WriteLine("      --tele <联系方式>     proj-defaults.json 里的 tele");
            Console.WriteLine("      --leader <负责人>  默认同操作人  --oper <操作人>  --client <客户>  --requestor <需求人>");
            Console.WriteLine("      --dev1/--dev2/--tester/--task_admin <人名>");
            Console.WriteLine("      --isAIR/--isData/--isAI/--isToplink <true|false>");
            Console.WriteLine("      --plan_time/--reqired_time/--request_time/--finish_time <日期>");
            Console.WriteLine("      --note <描述文本>     写入 ttext 正文");
            Console.WriteLine("      --image <图片路径>    插入图片，多个用 ; 分隔");
            Console.WriteLine("      --imageDir <目录>     插入目录下所有 png/jpg");
            Console.WriteLine("                            (描述与图片一起生成富文本 RTF)");
            Console.WriteLine("      --attach <文件路径>   上传附件，多个用 | 分隔");
            Console.WriteLine("      --attachDir <目录>    上传目录下所有文件");
            Console.WriteLine("      --shared <共享目录>   覆盖 tconfig 里的附件根目录");
            Console.WriteLine("      --conn <连接串>  --base <BLL目录>  --machine <机器名>");
            Console.WriteLine("");
            Console.WriteLine("");
            Console.WriteLine("改已有任务: ProjTaskTool --id <任务号> --set 字段=值 [--set 字段=值 ...] [--commit]");
            Console.WriteLine("  例: --id 3441 --set status=待测试 --set tester=张三 --commit");
            Console.WriteLine("  人员格子: leader=负责人  dev1/dev2=开发  tester=测试  task_admin=验收");
            Console.WriteLine("  布尔字段: is_tester_finish=1/0 等，统一写成 True/False");
            Console.WriteLine("  清空人员字段会连带清掉对应的完成标志与完成时间（BLL 规则）");
            Console.WriteLine("");
            Console.WriteLine("注意: parent_id 强制写 0，否则看板列表看不到该任务。");
            Console.WriteLine("");
            Console.WriteLine("只读查看需求: ProjTaskTool --show <任务号> [--out <md路径>] [--imgout <图片目录>]");
            Console.WriteLine("  输出任务字段、需求正文(Markdown)、正文内图片(导出 PNG)、附件清单");
            Console.WriteLine("  图片默认导出到 md 同目录的 <任务号>-img 下，不导出则读不到图的内容");
            Console.WriteLine("  只读，不写库，不改任何字段");
        }
    }

    /// <summary>把文字与图片组装成 Proj 可识别的 base64(RTF)。必须在 STA 线程中使用。</summary>
    internal sealed class RtfDoc
    {
        private readonly RichTextBox _rtb = new RichTextBox();

        public RtfDoc()
        {
            _rtb.Document = new FlowDocument();
        }

        public void AddText(string text)
        {
            var lines = text.Replace("\r\n", "\n").Split('\n');
            var para = new Paragraph();
            for (int i = 0; i < lines.Length; i++)
            {
                if (i > 0) para.Inlines.Add(new LineBreak());
                para.Inlines.Add(new Run(lines[i]));
            }
            _rtb.Document.Blocks.Add(para);
        }

        public void AddImage(string path, double maxWidth)
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(path, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();

            var img = new Image { Source = bmp };
            img.Stretch = Stretch.Uniform;
            if (bmp.PixelWidth > maxWidth) img.Width = maxWidth;
            else img.Width = bmp.PixelWidth;

            var para = new Paragraph();
            para.Inlines.Add(new InlineUIContainer(img));
            _rtb.Document.Blocks.Add(para);
        }

        public string PlainText
        {
            get
            {
                var tr = new TextRange(_rtb.Document.ContentStart, _rtb.Document.ContentEnd);
                return tr.Text;
            }
        }

        public string ToRtfBase64()
        {
            var tr = new TextRange(_rtb.Document.ContentStart, _rtb.Document.ContentEnd);
            using (var ms = new System.IO.MemoryStream())
            {
                tr.Save(ms, DataFormats.Rtf);
                return Convert.ToBase64String(ms.ToArray());
            }
        }
    }
}
