using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Island.PluginContracts;
using CheckBox = System.Windows.Controls.CheckBox;
using Control = System.Windows.Controls.Control;
using Size = System.Windows.Size;
using Color = System.Windows.Media.Color;
using Brushes = System.Windows.Media.Brushes;
using Slider = System.Windows.Controls.Slider;
namespace YoyoClawCompanion.Controls;
public partial class PluginSettingsCard : Border
{
    private readonly Dictionary<string, Control> values = new();
    private readonly Dictionary<string, TextBlock> labels = new();
    private bool syncing, expanded, expansionApplied;
    private int transition;
    private bool optionsVisible = true;
    public string PluginId { get; }
    public bool IsExpanded => expanded;
    public CheckBox EnableControl => EnableToggle;
    public FrameworkElement Options => OptionsPanel;
    public event Action? ExpansionRequested, InstallRequested, RemoveRequested;
    public event Action<bool>? EnableRequested;
    public event Action<string, JsonElement>? ValueRequested;
    public PluginSettingsCard(string id, PluginSettingDefinition[] definitions)
    {
        PluginId = id; InitializeComponent();
        HeaderButton.Click += (_, _) => ExpansionRequested?.Invoke();
        ExpandButton.Click += (_, _) => ExpansionRequested?.Invoke();
        EnableToggle.Click += (_, _) => { if (!syncing) EnableRequested?.Invoke(EnableToggle.IsChecked == true); };
        InstallButton.Click += (_, _) => InstallRequested?.Invoke();
        UpdateButton.Click += (_, _) => InstallRequested?.Invoke();
        RemoveButton.Click += (_, _) => RemoveRequested?.Invoke();
        foreach (var definition in definitions)
        {
            if (definition.Kind == "boolean")
            {
                var check = new CheckBox { Content = definition.Title, Margin = new Thickness(0,10,0,0) };
                check.Click += (_, _) => { if (!syncing) ValueRequested?.Invoke(definition.Key, JsonSerializer.SerializeToElement(check.IsChecked == true)); };
                values[definition.Key] = check; OptionsPanel.Children.Add(check);
            }
            else
            {
                var line = new Grid { Margin = new Thickness(0,12,0,0) }; line.ColumnDefinitions.Add(new()); line.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
                var title = new TextBlock { Text = definition.Title }; title.SetResourceReference(TextBlock.ForegroundProperty,"SettingsSecondaryForeground"); line.Children.Add(title);
                var value = new TextBlock { FontWeight = FontWeights.SemiBold, Margin = new Thickness(12,0,0,0) }; Grid.SetColumn(value,1); line.Children.Add(value); labels[definition.Key] = value;
                var slider = new Slider { Minimum = definition.Minimum, Maximum = definition.Maximum, TickFrequency = definition.Step, IsSnapToTickEnabled = true, SmallChange = definition.Step, Margin = new Thickness(0,8,0,0) };
                slider.ValueChanged += (_, _) => { value.Text = FormatValue(slider.Value,definition.Unit); if (!syncing) ValueRequested?.Invoke(definition.Key,JsonSerializer.SerializeToElement(slider.Value)); };
                values[definition.Key] = slider; OptionsPanel.Children.Add(line); OptionsPanel.Children.Add(slider);
            }
        }
        MetadataPanel.SizeChanged += (_, args) => { if (args.WidthChanged) NameText.MaxWidth = Math.Max(48, args.NewSize.Width - VersionText.ActualWidth - 22); };
        SizeChanged += (_, args) => { if (args.WidthChanged && expanded) ApplyExpansion(false); };
        Unloaded += (_, _) => { ++transition; DetailsHost.BeginAnimation(HeightProperty,null); DetailsHost.BeginAnimation(OpacityProperty,null); ChevronRotation.BeginAnimation(RotateTransform.AngleProperty,null); DetailsHost.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed; };
    }
    private static string FormatValue(double value,string? unit) => value.ToString("0.##") + (string.IsNullOrEmpty(unit) ? "" : " " + unit.Replace("（越短越快）"," · 越短越快"));
    public void UpdateHeader(string name, string version, string description, ImageSource icon, bool officialIcon, bool installed, bool busy, bool enabled, string installText, bool canInstall, bool updateAvailable)
    {
        syncing = true;
        try
        {
            NameText.Text = name; NameText.ToolTip = name; VersionText.Text = "v" + version; DescriptionText.Text = description;
            PluginIcon.Source = icon; IconTile.Background = officialIcon ? Brushes.Transparent : new SolidColorBrush(Color.FromRgb(67,168,120));
            EnableToggle.Visibility = installed ? Visibility.Visible : Visibility.Collapsed; InstallButton.Visibility = installed ? Visibility.Collapsed : Visibility.Visible;
            EnableToggle.IsChecked = enabled; EnableToggle.IsEnabled = !busy; InstallButton.Content = installText; InstallButton.IsEnabled = !busy && canInstall;
            ExpandButton.Visibility = installed ? Visibility.Visible : Visibility.Collapsed; HeaderButton.IsEnabled = installed;
            RemoveButton.IsEnabled = !busy; UpdateButton.Visibility = updateAvailable ? Visibility.Visible : Visibility.Collapsed; UpdateButton.Content = installText; UpdateButton.IsEnabled = !busy && canInstall;
            foreach (var check in values.Values.OfType<CheckBox>()) check.Tag = icon;
            AutomationProperties.SetName(EnableToggle, "启用 " + name); AutomationProperties.SetName(HeaderButton, name + " 参数");
        }
        finally { syncing = false; }
    }
    public void UpdateStatus(string status, bool showOptions, bool enabled, bool busy, PluginSettingDefinition[] definitions, IReadOnlyDictionary<string,JsonElement> saved, ISet<string> pending)
    {
        syncing = true;
        try
        {
            var heightChanged = StatusText.Text != status || optionsVisible != showOptions;
            StatusText.Text = status; optionsVisible = showOptions; OptionsPanel.Visibility = showOptions ? Visibility.Visible : Visibility.Collapsed;
            foreach (var definition in definitions)
            {
                var control = values[definition.Key]; control.IsEnabled = enabled && !busy;
                if (pending.Contains(definition.Key) || control.IsMouseCaptureWithin) continue;
                var value = saved.GetValueOrDefault(definition.Key);
                if (control is CheckBox check) check.IsChecked = value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : definition.Default != 0;
                else if (control is Slider slider) { slider.Value = value.ValueKind == JsonValueKind.Number ? value.GetDouble() : definition.Default; labels[definition.Key].Text = FormatValue(slider.Value,definition.Unit); }
            }
            if (expanded && heightChanged) ApplyExpansion(IsLoaded);
        }
        finally { syncing = false; }
    }
    public void SetExpanded(bool value, bool animate)
    {
        if (expanded == value && expansionApplied) return;
        expansionApplied = true; expanded = value; ApplyExpansion(animate && IsLoaded);
        ExpandButton.ToolTip = value ? "收起参数" : "展开参数";
        AutomationProperties.SetName(ExpandButton,(value ? "收起 " : "展开 ")+NameText.Text+" 参数");
    }
    private void ApplyExpansion(bool animate)
    {
        var revision = ++transition;
        var wasVisible = DetailsHost.Visibility == Visibility.Visible;
        DetailsHost.Visibility = Visibility.Visible;
        DetailsBody.Measure(new Size(Math.Max(180, ActualWidth > 0 ? ActualWidth - Padding.Left - Padding.Right - 2 : 540), double.PositiveInfinity));
        var target = expanded ? DetailsBody.DesiredSize.Height : 0;
        var from = !wasVisible ? 0 : double.IsNaN(DetailsHost.Height) ? DetailsHost.ActualHeight : DetailsHost.Height;
        var fromOpacity = DetailsHost.Opacity; var fromAngle = ChevronRotation.Angle;
        DetailsHost.BeginAnimation(HeightProperty,null); DetailsHost.BeginAnimation(OpacityProperty,null); ChevronRotation.BeginAnimation(RotateTransform.AngleProperty,null);
        DetailsHost.Height = target; DetailsHost.Opacity = expanded ? 1 : 0; ChevronRotation.Angle = expanded ? 0 : 180; DetailsHost.IsHitTestVisible = expanded;
        if (!animate) { DetailsHost.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed; return; }
        var height = new DoubleAnimation(from,target,TimeSpan.FromMilliseconds(200)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } };
        height.Completed += (_, _) => { if (revision != transition) return; DetailsHost.BeginAnimation(HeightProperty,null); DetailsHost.BeginAnimation(OpacityProperty,null); DetailsHost.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed; };
        DetailsHost.BeginAnimation(HeightProperty,height); DetailsHost.BeginAnimation(OpacityProperty,new DoubleAnimation(fromOpacity,expanded ? 1 : 0,TimeSpan.FromMilliseconds(160)));
        ChevronRotation.BeginAnimation(RotateTransform.AngleProperty,new DoubleAnimation(fromAngle,expanded ? 0 : 180,TimeSpan.FromMilliseconds(160)));
    }
}
