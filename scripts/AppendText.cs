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

// 把新内容追加到任务已有描述的末尾（文字 + 多张图片）
// 用法: AppendText.exe <任务号> <note.txt路径> [图片路径1;图片路径2;...]
//
// 为什么是"追加到第一条记录的末尾"而不是"新增一条 ttext"：
// Proj 软件用 BLL.Text.Get(Task) 读描述，该方法只返回该任务的第一条 ttext 记录，
// 界面上看到的就是这一条。新增第二条记录界面读不到，只有 ProjTaskTool --show 会全取拼接。
class AppendText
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
        Console.Error.WriteLine("ST: " + e.StackTrace);
        return 9;
      }
    }

    static int RunInner(string[] a)
    {
        try { Console.OutputEncoding = Encoding.UTF8; } catch { }
        if (a.Length < 2)
        {
            Console.Error.WriteLine("用法: AppendText.exe <任务号> <note.txt路径> [图片路径1;图片路径2]");
            return 2;
        }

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
        string noteText = File.Exists(a[1]) ? File.ReadAllText(a[1]) : a[1];

        var imgs = new List<string>();
        if (a.Length > 2 && !string.IsNullOrWhiteSpace(a[2]))
            foreach (var s in a[2].Split(';', '|'))
                if (!string.IsNullOrWhiteSpace(s) && File.Exists(s.Trim())) imgs.Add(s.Trim());

        tEnv.GetField("DBConnStr", BindingFlags.Public | BindingFlags.Static).SetValue(null, connStr);
        tEnv.GetField("Oper", BindingFlags.Public | BindingFlags.Static).SetValue(null, "林岳森");

        var svc = Activator.CreateInstance(tBllText);

        // ---- 取任务与它当前的那条描述 ----
        var bllTask = Activator.CreateInstance(asmBll.GetType("BLL.Task", true));
        var getTask = bllTask.GetType().GetMethod("Get", new Type[] { typeof(int) });
        var task = getTask.Invoke(bllTask, new object[] { taskId });
        if (task == null || Convert.ToInt32(task.GetType().GetProperty("id").GetValue(task, null)) != taskId)
        {
            Console.Error.WriteLine("任务 " + taskId + " 不存在");
            return 3;
        }

        var tTaskModel = asmCore.GetType("Core.Model.Task", true);
        var txt = tBllText.GetMethod("Get", new Type[] { tTaskModel }).Invoke(svc, new object[] { task });
        bool isNew = txt == null || Convert.ToInt32(tText.GetProperty("id").GetValue(txt, null)) <= 0;

        // ---- 把已有 RTF 载入 FlowDocument，再在末尾追加 ----
        var rtb = new RichTextBox();
        rtb.Document = new FlowDocument();

        if (!isNew)
        {
            string oldB64 = Convert.ToString(tText.GetProperty("text").GetValue(txt, null));
            if (!string.IsNullOrWhiteSpace(oldB64))
            {
                try
                {
                    byte[] rtfBytes = Convert.FromBase64String(oldB64);
                    using (var ms = new MemoryStream(rtfBytes))
                    {
                        var oldRange = new TextRange(rtb.Document.ContentStart, rtb.Document.ContentEnd);
                        oldRange.Load(ms, DataFormats.Rtf);
                    }
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine("已有描述解析失败，将按新建处理: " + ex.Message);
                    rtb.Document = new FlowDocument();
                }
            }
        }

        // 空一行再写新内容，避免和上一段粘在一起
        rtb.Document.Blocks.Add(new Paragraph());

        var para = new Paragraph();
        var lines = noteText.Replace("\r\n", "\n").Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            if (i > 0) para.Inlines.Add(new LineBreak());
            para.Inlines.Add(new Run(lines[i]));
        }
        rtb.Document.Blocks.Add(para);

        foreach (var ip0 in imgs)
        {
            var bmp = new BitmapImage();
            bmp.BeginInit(); bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(ip0, UriKind.Absolute); bmp.EndInit(); bmp.Freeze();
            var img = new Image { Source = bmp, Stretch = Stretch.Uniform };
            img.Width = bmp.PixelWidth > 900 ? 900 : bmp.PixelWidth;
            var ip = new Paragraph();
            ip.Inlines.Add(new InlineUIContainer(img));
            rtb.Document.Blocks.Add(ip);
        }

        var tr = new TextRange(rtb.Document.ContentStart, rtb.Document.ContentEnd);
        string b64out;
        using (var ms = new MemoryStream()) { tr.Save(ms, DataFormats.Rtf); b64out = Convert.ToBase64String(ms.ToArray()); }
        string brief = tr.Text.Replace("\r", "").Replace("\n", " ").Trim();
        if (brief.Length > 1000) brief = brief.Substring(0, 1000);

        if (isNew)
        {
            txt = tBllText.GetMethod("NewText").Invoke(svc, null);
            tText.GetProperty("task_id").SetValue(txt, taskId, null);
            tText.GetProperty("oper").SetValue(txt, "林岳森", null);
        }
        tText.GetProperty("text").SetValue(txt, b64out, null);
        tText.GetProperty("brief").SetValue(txt, brief, null);

        tBllText.GetMethod("Save").Invoke(svc, new[] { txt });

        Console.WriteLine("任务 " + taskId + " 描述已" + (isNew ? "新建" : "追加"));
        Console.WriteLine("  图片数量 = " + imgs.Count);
        foreach (var p in imgs) Console.WriteLine("    · " + Path.GetFileName(p));
        Console.WriteLine("  RTF base64 长度 = " + b64out.Length);
        Console.WriteLine("  brief 尾部 = " + brief.Substring(Math.Max(0, brief.Length - 60)));
        return 0;
    }
}
