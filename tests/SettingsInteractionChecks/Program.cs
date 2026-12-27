using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Island.PluginContracts;
using YoyoClawCompanion;
using YoyoClawCompanion.Controls;
using YoyoClawCompanion.Plugins;
using YoyoClawCompanion.Services;
internal static class Program
{
    private sealed class TestApp : App { protected override void OnStartup(StartupEventArgs e) { } }
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private static int checks;
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); Console.WriteLine("PASS " + message); checks++; }
    private static void Set(object target, string name, object value) => target.GetType().GetField(name, Flags)!.SetValue(target, value);
    private static object? Get(object target, string name) => target.GetType().GetField(name, Flags)!.GetValue(target);
    private static object? Call(object target, string name, params object[] args) => target.GetType().GetMethod(name, Flags)!.Invoke(target, args);
    private static void Layout(FrameworkElement root) { root.Measure(new Size(920,720)); root.Arrange(new Rect(0,0,920,720)); root.UpdateLayout(); }
    private static async Task Until(Func<bool> condition) { var until=Environment.TickCount64+4000; while(!condition()) { if(Environment.TickCount64>until) throw new TimeoutException(); await Task.Delay(10); } }
    [STAThread] private static void Main()
    {
        AppSettings.TestDirectoryOverride = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "IslandSettingsInteractionConfig-" + Guid.NewGuid().ToString("N"));
        var app = new TestApp { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        typeof(App).GetProperty("IsPreviewMode", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, true);
        typeof(App).GetMethod("InitializeComponent",Flags)?.Invoke(app,null);
        app.Dispatcher.BeginInvoke(async () => { try { await Run(); app.Shutdown(); } catch(Exception error) { Console.Error.WriteLine(error); app.Shutdown(1); } });
        app.Run();
    }
    private static async Task Run()
    {
        var temporary=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"IslandSettingsInteractions-"+Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(temporary);
        var main=new MainWindow(); Set(main,"_settings",new IslandSettings());
        var manager=new PluginManager(Application.Current.Dispatcher,temporary,"unused.exe","0.9.0",()=>"{}",(_,_)=>Task.CompletedTask);
        Set(main,"_plugins",manager);
        var preference=new PluginPreference{Version="0.1.0",Enabled=true};
        var manifest=new PluginManifest{Id="fixture-plugin",Name="Fixture",Version="0.1.0",RequiresTargetApplication=true,Settings=[new("sample","Sample","number",8,3,30)]};
        var entry=new PluginRuntimeEntry(new InstalledPlugin(manifest,temporary,preference)){Status="普通模式 · 等待进入目标应用"};
        ((IList)Get(manager,"entries")!).Add(entry);
        var window=new SettingsWindow(main); Set(window,"_loading",true);
        try
        {
            var panel=(StackPanel)window.FindName("PluginListPanel");
            var fixtureCard=panel.Children.OfType<PluginSettingsCard>().Single(c=>c.PluginId=="fixture-plugin");
            var enable=fixtureCard.EnableControl;
            enable.IsChecked=false; enable.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            await Until(()=>!(bool)Get(window,"_pluginBusy")!);
            Check(!preference.Enabled && enable.IsChecked==false,"plugin can be disabled after presentation release despite busy-state refresh");
            var persisted=JsonDocument.Parse(await System.IO.File.ReadAllTextAsync(System.IO.Path.Combine(temporary,"registry.json")));
            Check(!persisted.RootElement.GetProperty("fixture-plugin").GetProperty("Enabled").GetBoolean(),"disabled plugin choice is persisted");
            var optionPanel=fixtureCard.Options;
            Check(optionPanel.Visibility==Visibility.Collapsed,"target-dependent plugin settings start hidden before availability is known");
            entry.TargetInstalled=true;Call(window,"RefreshPluginRows");Check(optionPanel.Visibility==Visibility.Visible,"installed target reveals plugin-specific settings");
            entry.TargetInstalled=false;Call(window,"RefreshPluginRows");Check(optionPanel.Visibility==Visibility.Collapsed&&enable.IsEnabled,"uninstalled target hides parameters while plugin disable/uninstall remains available");
            string[] fields={"_yoyoInstalled","_codexInstalled","_workBuddyInstalled","_deepSeekInstalled"};
            for(int mask=0; mask<16; mask++)
            {
                for(int bit=0;bit<4;bit++) Set(main,fields[bit],(mask&(1<<bit))!=0);
                Call(window,"UpdateDependencyStates"); Layout((FrameworkElement)window.Content);
                foreach(var (name,bit) in new[]{("YoyoCheck",0),("YoyoCreditsCheck",0),("YoyoAutoCheckinCheck",0),("YoyoLaunchForCheckinCheck",0),("CodexCheck",1),("CodexActivityCheck",1),("CodexLimitsCheck",1),("CodexResetReminderCard",1),("CodexConfirmationNotificationsCheck",1),("WorkBuddyCheck",2),("WorkBuddyCreditsCheck",2),("DeepSeekCheck",3)})
                    Check(((FrameworkElement)window.FindName(name)).Visibility==(((mask&(1<<bit))!=0)?Visibility.Visible:Visibility.Collapsed),"provider setting visibility mask="+mask+" "+name);
                foreach(var (name,bit) in new[]{("YoyoInstallStatus",0),("CodexInstallStatus",1),("WorkBuddyInstallStatus",2),("DeepSeekInstallStatus",3)})
                    Check(((FrameworkElement)((FrameworkElement)window.FindName(name)).Parent).Visibility==(((mask&(1<<bit))!=0)?Visibility.Visible:Visibility.Collapsed),"provider install row visibility mask="+mask+" "+name);
                var switches=(SettingsSwitchPanel)window.FindName("YoyoCheckSettingsPanel");
                Check(Math.Abs(switches.DesiredSize.Height-Math.Ceiling(switches.Children.Cast<FrameworkElement>().Count(p=>p.Visibility!=Visibility.Collapsed)/2d)*72)<.1,"collapsed provider settings leave no empty slots mask="+mask);
            }
            var standalone=new SettingsSwitchPanel();
            var hiddenA=new CheckBox{Name="HiddenA",Visibility=Visibility.Collapsed};
            var visibleA=new CheckBox{Name="VisibleA"};
            var hiddenB=new CheckBox{Name="HiddenB",Visibility=Visibility.Collapsed};
            var visibleB=new CheckBox{Name="VisibleB"};
            foreach(var child in new[]{hiddenA,visibleA,hiddenB,visibleB})standalone.Children.Add(child);
            standalone.Measure(new Size(400,200));standalone.Arrange(new Rect(0,0,400,72));standalone.UpdateLayout();
            Check(visibleA.TranslatePoint(new Point(),standalone).X==0&&visibleB.TranslatePoint(new Point(),standalone).X==200,"hidden slots are excluded from actual arrangement");
            standalone.SetEditing(true);Set(standalone,"_grabbed",visibleA);Set(standalone,"_dragMoved",true);
            Call(standalone,"FinishPointerDrag",new Point(300,30),true);
            Check(standalone.Children.Cast<FrameworkElement>().Where(p=>p.Visibility!=Visibility.Collapsed).Select(p=>p.Name).SequenceEqual(new[]{"VisibleB","VisibleA"}),"pointer drop maps visible slots to full saved order");
            standalone.SetEditing(false);
            var executable=System.IO.Path.Combine(temporary,"HnMagicClawUI.exe");System.IO.File.WriteAllBytes(executable,new byte[]{0});
            Check(ApplicationLocator.IsExpectedProviderExecutable("yoyo",executable),"remembered installed executable is recognized");System.IO.File.Delete(executable);
            Check(!ApplicationLocator.IsExpectedProviderExecutable("yoyo",executable),"removed executable cannot keep provider installed");
            var smooth=new CubicEase{EasingMode=EasingMode.EaseOut};
            Check(window.FindName("SpringAnimationCheck")==null&&typeof(IslandSettings).GetProperty("EnableSpringAnimation")==null,"spring control and option are removed");
            var legacy=JsonSerializer.Deserialize<IslandSettings>("{\"EnableSpringAnimation\":true}")!;legacy.NormalizeInteraction();Check(legacy.AdditionalOptions?.ContainsKey("EnableSpringAnimation")!=true,"legacy spring choice is discarded");
            Check(Enumerable.Range(1,1000).All(i=>smooth.Ease(i/1000d)>=smooth.Ease((i-1)/1000d)),"disabled spring is monotonic smooth easing");
            var scroll=(ScrollViewer)window.FindName("SettingsScroll"); var root=(FrameworkElement)window.Content;
            foreach(var scale in new[]{1d,1.5d,2d})
            {
                VisualTreeHelper.SetRootDpi(window,new DpiScale(scale,scale)); Layout(root);
                scroll.ScrollToVerticalOffset(0);Layout(root);var destination=Math.Min(600,scroll.ScrollableHeight);
                Check(destination>100,"hidden settings layout has scrollable content dpi="+scale);
                Call(window,"AnimateSettingsScroll",destination,240d,smooth); Layout(root);
                Check(scroll.VerticalOffset<.1,"starting a scroll never queues its final destination dpi="+scale);
                var offsets=new List<double>();
                foreach(var elapsed in new[]{30,75,120,180,250})
                {
                    Set(window,"_scrollMotionStart",Stopwatch.GetTimestamp()-(long)(Stopwatch.Frequency*elapsed/1000d));
                    Call(window,"AdvanceSettingsScroll");Layout(root);offsets.Add(scroll.VerticalOffset);
                }
                Check(offsets.Take(4).All(v=>v>0&&v<destination)&&offsets.Distinct().Count()==5,"scroll has distinct intermediate offsets dpi="+scale);
                Check(Math.Abs(scroll.VerticalOffset-destination)<.1&&!((DispatcherTimer)Get(window,"_scrollMotionTimer")!).IsEnabled,"scroll settles and releases timer dpi="+scale);
                Call(window,"AnimateSettingsScroll",0d,240d,smooth);Set(window,"_scrollMotionStart",Stopwatch.GetTimestamp()-(long)(Stopwatch.Frequency*.06));Call(window,"AdvanceSettingsScroll");Layout(root);var reversedFrom=scroll.VerticalOffset;
                Call(window,"AnimateSettingsScroll",destination,240d,smooth);Layout(root);
                Check(Math.Abs(scroll.VerticalOffset-reversedFrom)<.1,"rapid direction reversal preserves current offset dpi="+scale);
                Call(window,"StopSettingsScrollMotion");
            }
            Check(!((DispatcherTimer)Get(window,"_scrollMotionTimer")!).IsEnabled,"idle settings have no running scroll timer");
            var catalog=Enumerable.Range(0,10).Select(i=>new PluginCatalogEntry(i==0?"fixture-plugin":"fixture-extra-"+i,"测试插件 "+i,"仅用于隐藏测试","0.1.0","","" )).ToArray();
            Set(window,"_availablePlugins",catalog);Call(window,"RefreshPluginRows");Layout(root);
            Check(panel.Children.OfType<PluginSettingsCard>().Count()==10,"ten catalog plugins render without a second list");
            Check(panel.Children.OfType<PluginSettingsCard>().Select(p=>p.PluginId).Distinct().Count()==10,"installed and available identities are deduplicated");
            Check(ReferenceEquals(fixtureCard,panel.Children.OfType<PluginSettingsCard>().Single(c=>c.PluginId=="fixture-plugin")),"catalog/status refresh preserves existing controls");
            var extraEntry=new PluginRuntimeEntry(new InstalledPlugin(new PluginManifest{Id="fixture-extra-1",Name="第二个测试插件",Version="0.1.0"},temporary,new PluginPreference{Version="0.1.0",Enabled=false}));
            ((IList)Get(manager,"entries")!).Add(extraEntry);Call(window,"RefreshPluginRows");
            Call(window,"SetExpandedPlugin","fixture-plugin",true);Call(window,"SetExpandedPlugin","fixture-extra-1",true);
            var cards=panel.Children.OfType<PluginSettingsCard>().ToArray();
            Check(cards.Count(p=>p.IsExpanded)==1&&cards.Single(p=>p.IsExpanded).PluginId=="fixture-extra-1","only the most recently selected plugin expands");
            Call(window,"SetExpandedPlugin",null!,true);Check(cards.All(p=>!p.IsExpanded),"the selected plugin can return to compact form");
            Check(cards.All(p=>((FrameworkElement)p.FindName("DetailsHost")).Visibility==Visibility.Collapsed),"collapsed parameters leave keyboard navigation and layout");
            var second=cards.Single(c=>c.PluginId=="fixture-extra-1");
            second.SetExpanded(true,false);var details=(FrameworkElement)second.FindName("DetailsHost");details.Height=0;
            Call(second,"ApplyExpansion",true);Check(details.HasAnimatedProperties,"card expansion uses height and opacity transitions");
            await Task.Delay(30);Set(second,"expanded",false);Call(second,"ApplyExpansion",true);await Task.Delay(30);Set(second,"expanded",true);Call(second,"ApplyExpansion",true);
            await Until(()=>!details.HasAnimatedProperties);
            Check(second.IsExpanded&&details.Visibility==Visibility.Visible&&details.Height>0,"rapid expand collapse reversal settles at the latest state");
            Check(((Button)second.FindName("RemoveButton")).IsEnabled,"disabled plugins retain a reachable uninstall action");
            ((Button)second.FindName("RemoveButton")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));await Until(()=>!(bool)Get(window,"_pluginBusy")!);
            Check(manager.Entries.All(e=>e.Installed.Manifest.Id!="fixture-extra-1")&&panel.Children.OfType<PluginSettingsCard>().Count()==10,"uninstall returns to one available card without duplication");
            Check(window.FindName("PluginOperationText")==null&&((FrameworkElement)window.FindName("PluginFeedbackNotice")).Visibility==Visibility.Collapsed,"operation feedback is not a persistent page row");
            if(Environment.GetEnvironmentVariable("ISLAND_PLUGIN_EVIDENCE_DIR") is {Length:>0} evidence)
            {
                // Offline native-control render only: no window is shown and no real plugin is started.
                var manifestFile=System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"YoyoClawCompanion","plugins","magic-view","0.1.1","plugin.json");
                var magicManifest=JsonSerializer.Deserialize<PluginManifest>(await System.IO.File.ReadAllTextAsync(manifestFile),PluginApi.Json)!;
                var magic=new PluginRuntimeEntry(new InstalledPlugin(magicManifest,temporary,new PluginPreference{Version="0.1.1",Enabled=true})){Status="普通模式 · 等待进入 Magic 视界",TargetInstalled=true};
                var module=Assembly.LoadFrom(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(manifestFile)!,"MagicStatusbarAdapter.dll"));
                magic.Icon=(ImageSource?)module.GetType("MagicStatusbarAdapter.MagicIconService")!.GetMethod("Load",BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic)!.Invoke(null,null);
                ((IList)Get(manager,"entries")!).Clear();((IList)Get(manager,"entries")!).Add(magic);Set(window,"_availablePlugins",PluginCatalog.Bundled());
                var theme=(ComboBox)window.FindName("ThemeCombo");theme.SelectedItem=theme.Items.OfType<ComboBoxItem>().Single(i=>(string?)i.Tag=="light");Call(window,"ApplyPanelTheme");
                Call(window,"RefreshPluginRows");Call(window,"SetExpandedPlugin","magic-view",false);
                VisualTreeHelper.SetRootDpi(window,new DpiScale(1,1));root.Measure(new Size(1080,820));root.Arrange(new Rect(0,0,1080,820));root.UpdateLayout();
                var pluginSection=(FrameworkElement)window.FindName("PluginCard");scroll.ScrollToVerticalOffset(scroll.VerticalOffset+pluginSection.TransformToAncestor(scroll).Transform(new Point()).Y-18);root.UpdateLayout();
                ((RadioButton)window.FindName("PluginNav")).IsChecked=true;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);root.UpdateLayout();
                var renderedCard=panel.Children.OfType<PluginSettingsCard>().Single();
                Check(renderedCard.EnableControl.IsChecked==true,"rendered installed card keeps its true enable state");
                var image=new System.Windows.Media.Imaging.RenderTargetBitmap(2160,1640,192,192,PixelFormats.Pbgra32);image.Render(root);
                var encoder=new System.Windows.Media.Imaging.PngBitmapEncoder();encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));System.IO.Directory.CreateDirectory(evidence);
                using(var file=System.IO.File.Create(System.IO.Path.Combine(evidence,"plugins-native-light.png")))encoder.Save(file);
                theme.SelectedItem=theme.Items.OfType<ComboBoxItem>().Single(i=>(string?)i.Tag=="dark");Call(window,"ApplyPanelTheme");
                root.Measure(new Size(780,820));root.Arrange(new Rect(0,0,780,820));root.UpdateLayout();
                scroll.ScrollToVerticalOffset(scroll.VerticalOffset+pluginSection.TransformToAncestor(scroll).Transform(new Point()).Y-12);root.UpdateLayout();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var header=(FrameworkElement)renderedCard.FindName("HeaderGrid");
                var toggle=(FrameworkElement)renderedCard.FindName("EnableToggle");var expand=(FrameworkElement)renderedCard.FindName("ExpandButton");
                Check(toggle.TransformToAncestor(header).TransformBounds(new Rect(toggle.RenderSize)).Right<=expand.TransformToAncestor(header).TransformBounds(new Rect(expand.RenderSize)).Left,"minimum width header actions do not overlap");
                var dark=new System.Windows.Media.Imaging.RenderTargetBitmap(1560,1640,192,192,PixelFormats.Pbgra32);dark.Render(root);var darkEncoder=new System.Windows.Media.Imaging.PngBitmapEncoder();darkEncoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(dark));
                using(var file=System.IO.File.Create(System.IO.Path.Combine(evidence,"plugins-native-dark-780.png")))darkEncoder.Save(file);
                Console.WriteLine("OFFLINE native control renders saved; these are not desktop screenshots or live acceptance.");
            }
            Console.WriteLine(checks+" hidden settings interaction checks passed; simulated DPI is not physical display acceptance.");
        }
        finally { window.Close(); main.Close(); if(System.IO.Directory.Exists(temporary))System.IO.Directory.Delete(temporary,true); }
    }
}
