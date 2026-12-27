using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.IO;
using YoyoClawCompanion;
using YoyoClawCompanion.Services;

partial class Program
{
    static void OfficeChecks(string[] args)
    {
        var app=new DiagnosticApp {ShutdownMode=ShutdownMode.OnExplicitShutdown};
        typeof(App).GetMethod("InitializeComponent",Flags)?.Invoke(app,null);
        var settings=new IslandSettings {ShowTrayIcon=false,EnableSystemNotifications=false,ShowDeepSeek=true,
            ShowCodex=true,ShowWorkBuddy=true,ShowYoyo=true,Topmost=false,AutoCheckForUpdates=false};
        var main=new MainWindow(settings);
        app.MainWindow=main;
        try
        {
            if(args.Contains("--live"))
            {
                Assert(ApplicationLocator.FindDoubaoExecutable(null)!=null,"installed Doubao located");
                Assert(ApplicationLocator.FindQwenExecutable(null)!=null,"installed Qwen located");
                foreach(var key in new[]{"doubao","qwen"})
                    Assert(ProviderIconService.Load(key,settings)!=null,key+" installed icon");
                var plugin=Assembly.LoadFrom(args[1]);
                var png=plugin.GetType("MagicStatusbarAdapter.MagicIconService")!.GetMethod("CommunityIcon",BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(null,null) as byte[];
                Assert(png is {Length: >24 and <=65536} && png[0]==137,"community icon available as PNG");
            }
            foreach(var field in new[]{"_codexInstalled","_workBuddyInstalled","_yoyoInstalled","_deepSeekInstalled","_doubaoInstalled","_qwenInstalled"}) Set(main,field,true);
            Set(main,"_refreshing",true);
            main.ApplySettings(settings,false);
            var names=new[]{"Codex","WorkBuddy","Yoyo","DeepSeek","Doubao","Qwen"};
            Assert(names.Select(n=>Grid.GetRow((UIElement)main.FindName(n+"RowButton"))).Distinct().Count()==6,"six distinct expanded rows");
            foreach(var n in names) Assert(((UIElement)main.FindName(n+"IndicatorButton")).Visibility==Visibility.Visible,n+" indicator");
            Assert(main.GetProviderMenuEntries().Count==6,"all six menu entries");
            settings.ShowDoubao=false;settings.ShowQwen=false;main.ApplySettings(settings,false);
            foreach(var n in names.Skip(4)) Assert(((UIElement)main.FindName(n+"IndicatorButton")).Visibility==Visibility.Collapsed &&
                ((UIElement)main.FindName(n+"RowButton")).Visibility==Visibility.Collapsed,n+" disabled");
            Assert(!NativeSettingsBinding.Read(settings).Where(x=>x.Key is "ShowDoubao" or "ShowQwen").Any(x=>(bool)x.Value),"native switches synchronized");
            settings.ShowDoubao=true;settings.ShowQwen=true;main.ApplySettings(settings,false);
            using var popup=(RoundedTrayMenu)Call(main,"BuildPluginMenu","千问办公")!;
            var rows=popup.Items.OfType<System.Windows.Forms.ToolStripMenuItem>().ToArray();
            Assert(rows.Length==8 && rows[0].Text=="打开 千问办公" && rows.Any(r=>r.Text=="打开 豆包工作"),"plugin menu contains providers before opening");
            Assert(rows[^2].Text=="设置" && rows[^1].Text=="停用呈现插件","management actions retained");
            using var tray=new RoundedTrayMenu{ShowImageMargin=true,ShowCheckMargin=false,Font=new System.Drawing.Font("Microsoft YaHei UI",9.5f)};
            typeof(App).GetMethod("RebuildTrayMenu",Flags)!.Invoke(app,[tray]);
            tray.PerformLayout();
            Assert(!tray.Region!.IsVisible(0,0),"rounded tray corner");
            foreach(var item in tray.Items.OfType<System.Windows.Forms.ToolStripMenuItem>())
            {
                var width=System.Windows.Forms.TextRenderer.MeasureText(item.Text,item.Font).Width;
                Console.WriteLine($"{item.Text}: {width}/{item.Width} {tray.DeviceDpi}dpi");
                Assert(item.Width>=width+40 && item.Bounds.Right<=tray.Width && item.Height>item.Font.Height,"text fits "+item.Text);
            }
            if(args.Length>2){
                using var image=new System.Drawing.Bitmap(tray.Width,tray.Height);
                tray.DrawToBitmap(image,tray.ClientRectangle);
                image.Save(args[2],System.Drawing.Imaging.ImageFormat.Png);
            }
        }
        finally{main.Close();app.Shutdown();}
    }
}
