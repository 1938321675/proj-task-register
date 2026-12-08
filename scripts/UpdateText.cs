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

class UpdateText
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
        var imgPaths = new List<string>(); if (a.Length > 2 && !string.IsNullOrWhiteSpace(a[2])) foreach (var s in a[2].Split(';','|')) if (!string.IsNullOrWhiteSpace(s) && File.Exists(s.Trim())) imgPaths.Add(s.Trim());

        // ---- 组装富文本 ----
        var rtb = new RichTextBox();
        rtb.Document = new FlowDocument();
        var para = new Paragraph();
        var lines = noteText.Replace("\r\n", "\n").Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            if (i > 0) para.Inlines.Add(new LineBreak());
            para.Inlines.Add(new Run(lines[i]));
        }
        rtb.Document.Blocks.Add(para);

        foreach (var ip0 in imgPaths)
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
        string b64;
        using (var ms = new MemoryStream()) { tr.Save(ms, DataFormats.Rtf); b64 = Convert.ToBase64String(ms.ToArray()); }
        string brief = tr.Text.Replace("\r", "").Replace("\n", " ").Trim();
        if (brief.Length > 1000) brief = brief.Substring(0, 1000);

        tEnv.GetField("DBConnStr", BindingFlags.Public | BindingFlags.Static).SetValue(null, connStr);
        tEnv.GetField("Oper", BindingFlags.Public | BindingFlags.Static).SetValue(null, "林岳森");

        var svc = Activator.CreateInstance(tBllText);
        // 查该任务是否已有 ttext

        var bllTask = Activator.CreateInstance(asmBll.GetType("BLL.Task", true));
        var task = bllTask.GetType().GetMethod("Get").Invoke(bllTask, new object[] { taskId });

        var tTaskModel = asmCore.GetType("Core.Model.Task", true);
        var txt = tBllText.GetMethod("Get", new Type[] { tTaskModel }).Invoke(svc, new object[] { task });
        bool isNew = txt == null || (int)tText.GetProperty("id").GetValue(txt, null) <= 0;

        if (isNew)
        {
            txt = tBllText.GetMethod("NewText").Invoke(svc, null);
            tText.GetProperty("task_id").SetValue(txt, taskId, null);
            tText.GetProperty("oper").SetValue(txt, "林岳森", null);
        }
        tText.GetProperty("text").SetValue(txt, b64, null);
        tText.GetProperty("brief").SetValue(txt, brief, null);

        object saved = tBllText.GetMethod("Save").Invoke(svc, new[] { txt });
        Console.WriteLine("任务 " + taskId + " 描述已" + (isNew ? "新建" : "更新"));
        Console.WriteLine("  RTF base64 长度 = " + b64.Length);
        Console.WriteLine("  图片数量 = " + imgPaths.Count);
        Console.WriteLine("  brief = " + brief.Substring(0, Math.Min(80, brief.Length)));
        return 0;
    }
}