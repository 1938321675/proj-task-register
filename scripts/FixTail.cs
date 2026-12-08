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

// 修正任务描述末尾：删掉最后若干个段落，再追加正确的内容
// 用法: FixTail.exe <任务号> <note.txt路径> [图片路径1;图片路径2] <删除段落数>
class FixTail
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
        if (a.Length < 4)
        {
            Console.Error.WriteLine("用法: FixTail.exe <任务号> <note.txt路径> <图片路径|空> <删除段落数>");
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
        int dropCount = int.Parse(a[3]);

        var imgs = new List<string>();
        if (!string.IsNullOrWhiteSpace(a[2]) && a[2] != "-")
            foreach (var s in a[2].Split(';', '|'))
                if (!string.IsNullOrWhiteSpace(s) && File.Exists(s.Trim())) imgs.Add(s.Trim());

        tEnv.GetField("DBConnStr", BindingFlags.Public | BindingFlags.Static).SetValue(null, connStr);
        tEnv.GetField("Oper", BindingFlags.Public | BindingFlags.Static).SetValue(null, "林岳森");

        var svc = Activator.CreateInstance(tBllText);
        var bllTask = Activator.CreateInstance(asmBll.GetType("BLL.Task", true));
        var task = bllTask.GetType().GetMethod("Get", new Type[] { typeof(int) }).Invoke(bllTask, new object[] { taskId });

        var tTaskModel = asmCore.GetType("Core.Model.Task", true);
        var txt = tBllText.GetMethod("Get", new Type[] { tTaskModel }).Invoke(svc, new object[] { task });
        if (txt == null || Convert.ToInt32(tText.GetProperty("id").GetValue(txt, null)) <= 0)
        {
            Console.Error.WriteLine("任务 " + taskId + " 没有描述记录");
            return 3;
        }

        string oldB64 = Convert.ToString(tText.GetProperty("text").GetValue(txt, null));
        var rtb = new RichTextBox();
        rtb.Document = new FlowDocument();
        using (var ms = new MemoryStream(Convert.FromBase64String(oldB64)))
        {
            new TextRange(rtb.Document.ContentStart, rtb.Document.ContentEnd).Load(ms, DataFormats.Rtf);
        }

        int before = rtb.Document.Blocks.Count;
        Console.WriteLine("删除前段落数 = " + before);
        for (int i = 0; i < dropCount && rtb.Document.Blocks.Count > 0; i++)
        {
            var last = rtb.Document.Blocks.LastBlock;
            Console.WriteLine("  删除: " + DescribeBlock(last));
            rtb.Document.Blocks.Remove(last);
        }
        Console.WriteLine("删除后段落数 = " + rtb.Document.Blocks.Count);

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

        tText.GetProperty("text").SetValue(txt, b64out, null);
        tText.GetProperty("brief").SetValue(txt, brief, null);
        tBllText.GetMethod("Save").Invoke(svc, new[] { txt });

        Console.WriteLine("任务 " + taskId + " 描述末尾已修正");
        Console.WriteLine("  追加图片数 = " + imgs.Count);
        foreach (var p in imgs) Console.WriteLine("    · " + Path.GetFileName(p));
        Console.WriteLine("  RTF base64 长度 = " + b64out.Length);
        Console.WriteLine("  brief 尾部 = " + brief.Substring(Math.Max(0, brief.Length - 60)));
        return 0;
    }

    static string DescribeBlock(Block b)
    {
        var p = b as Paragraph;
        if (p != null)
        {
            var r = new TextRange(p.ContentStart, p.ContentEnd);
            string t = r.Text.Replace("\r", "").Replace("\n", " ").Trim();
            bool hasImg = false;
            foreach (var inline in p.Inlines)
                if (inline is InlineUIContainer) hasImg = true;
            if (hasImg) return "[图片段落]";
            if (string.IsNullOrWhiteSpace(t)) return "[空段落]";
            return "[文字] " + (t.Length > 50 ? t.Substring(0, 50) : t);
        }
        return "[" + b.GetType().Name + "]";
    }
}
