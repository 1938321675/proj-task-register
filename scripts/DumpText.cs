using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;

// 只读列出任务描述的段落结构，不写库
// 用法: DumpText.exe <任务号>
class DumpText
{
    [STAThread]
    static int Main(string[] a)
    {
        int code = 1;
        var t = new System.Threading.Thread(() => { code = Run(a); });
        t.SetApartmentState(System.Threading.ApartmentState.STA);
        t.Start(); t.Join();
        return code;
    }

    static int Run(string[] a)
    {
        try { return RunInner(a); }
        catch (Exception ex)
        {
            var e = ex; while (e.InnerException != null) e = e.InnerException;
            Console.Error.WriteLine("EX: " + e.GetType().Name + " | " + e.Message);
            return 9;
        }
    }

    static int RunInner(string[] a)
    {
        try { Console.OutputEncoding = Encoding.UTF8; } catch { }
        string baseDir = @"D:\Proj";
        AppDomain.CurrentDomain.AssemblyResolve += (s, e) => {
            try { var an = new AssemblyName(e.Name).Name;
                  var p = Path.Combine(baseDir, an + ".dll");
                  if (File.Exists(p)) return Assembly.LoadFrom(p); } catch { }
            return null; };
        foreach (var dll in Directory.GetFiles(baseDir, "*.dll")) { try { Assembly.LoadFrom(dll); } catch { } }

        var asmBll = Assembly.LoadFrom(Path.Combine(baseDir, "BLL.dll"));
        var asmCore = Assembly.LoadFrom(Path.Combine(baseDir, "Core.dll"));
        var tBllText = asmBll.GetType("BLL.Text", true);
        var tEnv = asmCore.GetType("Core.EnvironmentParameter", true);
        var tText = asmCore.GetType("Core.Model.Text", true);

        var doc = new System.Xml.XmlDocument();
        doc.Load(Path.Combine(baseDir, "Proj.exe.config"));
        string connStr = doc.SelectSingleNode("//appSettings/add[@key='DBConnStr']").Attributes["value"].Value;

        int taskId = int.Parse(a[0]);
        tEnv.GetField("DBConnStr", BindingFlags.Public | BindingFlags.Static).SetValue(null, connStr);

        var svc = Activator.CreateInstance(tBllText);
        var bllTask = Activator.CreateInstance(asmBll.GetType("BLL.Task", true));
        var task = bllTask.GetType().GetMethod("Get", new Type[] { typeof(int) }).Invoke(bllTask, new object[] { taskId });
        var tTaskModel = asmCore.GetType("Core.Model.Task", true);
        var txt = tBllText.GetMethod("Get", new Type[] { tTaskModel }).Invoke(svc, new object[] { task });
        if (txt == null || Convert.ToInt32(tText.GetProperty("id").GetValue(txt, null)) <= 0)
        {
            Console.WriteLine("没有描述记录");
            return 3;
        }

        Console.WriteLine("ttext id = " + tText.GetProperty("id").GetValue(txt, null));
        string oldB64 = Convert.ToString(tText.GetProperty("text").GetValue(txt, null));
        var rtb = new RichTextBox();
        rtb.Document = new FlowDocument();
        using (var ms = new MemoryStream(Convert.FromBase64String(oldB64)))
        {
            new TextRange(rtb.Document.ContentStart, rtb.Document.ContentEnd).Load(ms, DataFormats.Rtf);
        }

        Console.WriteLine("段落总数 = " + rtb.Document.Blocks.Count);
        Console.WriteLine("=== 段落明细 ===");
        int idx = 0;
        foreach (var b in rtb.Document.Blocks)
        {
            idx++;
            var p = b as Paragraph;
            if (p != null)
            {
                var r = new TextRange(p.ContentStart, p.ContentEnd);
                string t = r.Text.Replace("\r", "").Replace("\n", " ").Trim();
                int imgCount = 0;
                foreach (var inline in p.Inlines)
                    if (inline is InlineUIContainer) imgCount++;
                string kind = imgCount > 0 ? ("[图片 x" + imgCount + "]") : (string.IsNullOrWhiteSpace(t) ? "[空段落]" : "[文字]");
                string preview = t.Length > 70 ? t.Substring(0, 70) + "..." : t;
                Console.WriteLine("  #" + idx + " " + kind + " " + preview);
            }
            else
            {
                Console.WriteLine("  #" + idx + " [" + b.GetType().Name + "]");
            }
        }
        return 0;
    }
}
