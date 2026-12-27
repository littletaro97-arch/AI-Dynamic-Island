namespace Island.NativeSettings;

internal sealed partial class SessionValues
{
    internal NativeSettingsSnapshot? Host { get; private set; }
    private readonly Dictionary<string, Field> dynamicFields = [];
    internal Field Field(string key)
    {
        if (dynamicFields.TryGetValue(key, out var field)) return field;
        field = Catalog.Fields[key];
        return Host is not null && key == "ExpandedIslandWidth" ? field with { Min = Convert.ToInt32(values["IslandWidth"]), Max = Math.Min(500, Convert.ToInt32(values["IslandWidth"]) + 100) } : field;
    }
    internal void LoadHost(NativeSettingsSnapshot snapshot, bool preserveEdits = false)
    {
        Host = snapshot; dynamicFields.Clear();
        foreach (var plugin in snapshot.Plugins)
        {
            var enabledKey = "plugin.enabled." + plugin.Id;
            dynamicFields[enabledKey] = new(enabledKey, "启用 " + plugin.Name, FieldKind.Toggle, plugin.Enabled);
            if (!preserveEdits || !values.ContainsKey(enabledKey)) values[enabledKey] = plugin.Enabled;
            foreach (var setting in plugin.Settings)
            {
                var key = "plugin.value." + plugin.Id + "." + setting.Key;
                var boolean = setting.Kind == "boolean";
                var step = setting.Step > 0 ? setting.Step : 1;
                var ticks = (int)Math.Clamp(Math.Round((setting.Maximum - setting.Minimum) / step), 1, 10000);
                dynamicFields[key] = boolean ? new(key, setting.Title, FieldKind.Toggle, setting.Value is true) :
                    new(key, setting.Title, FieldKind.Slider, 0, 0, ticks, setting.Unit, Step: step, Offset: setting.Minimum);
                if (!preserveEdits || !values.ContainsKey(key))
                    values[key] = boolean ? setting.Value is true : (int)Math.Clamp(Math.Round((Convert.ToDouble(setting.Value) - setting.Minimum) / step), 0, ticks);
            }
        }
        if (!preserveEdits)
            foreach (var (key, value) in snapshot.Values)
            {
                if (!Catalog.Fields.TryGetValue(key, out var field)) continue;
                if (field.Kind == FieldKind.Slider && (field.Step != 1 || field.Offset != 0)) Set(field, (Convert.ToDouble(value) - field.Offset) / field.Step);
                else Set(Field(key), value);
            }
        for (var i = 0; i < 3; i++)
        {
            var preset = snapshot.Presets.FirstOrDefault(preset => preset.Slot == i + 1);
            if (!preserveEdits) values[i == 0 ? "PresetName" : "PresetName" + (i + 1)] = preset?.Name ?? "方案 " + (i + 1);
        }
    }
    internal string DisplayValue(string key)
    {
        var field = Field(key);
        return field.Step != 1 || field.Offset != 0 ? (field.Offset + Convert.ToDouble(values[key]) * field.Step).ToString("0.##") : values[key].ToString()!;
    }
    internal object HostValue(string key)
    {
        var field = Field(key);
        return field.Kind == FieldKind.Slider && (field.Step != 1 || field.Offset != 0) ? field.Offset + Convert.ToDouble(values[key]) * field.Step : values[key];
    }
    internal bool Visible(string key)
    {
        if (Host is null) return true;
        if (key == "EnableConfirmationNotifications") return Host.Providers.Any(p => p.Installed && p.Key is "workbuddy" or "deepseek");
        var provider = key switch { "ResetReminder" => "codex", "YoyoCheckin" or "YoyoLaunch" => "yoyo", _ => NativeAppIcons.ProviderFor(key) };
        return provider is null || Host.Providers.Any(p => p.Key.Equals(provider, StringComparison.OrdinalIgnoreCase) && p.Installed);
    }
    internal bool Available(string key) => Host?.DisabledFields.Contains(key) != true &&
        (key != "YoyoLaunch" || Enabled("YoyoCheckin")) && (key != "EnableCodexConfirmationNotifications" || Enabled("CodexActivity"));
}
