using System.Globalization;
using System.Reflection;

namespace YoyoClawCompanion.Services;

// Only these known visual preferences can cross the native UI boundary. Do not
// deserialize/replace the complete settings file: paths, plugin data and future
// extension fields must survive changing a slider or interface preference.
internal static class NativeSettingsBinding
{
    private static readonly Dictionary<string, string> Aliases = new(StringComparer.Ordinal)
    {
        ["ReadyClock"] = nameof(IslandSettings.ShowClockWhenReady), ["CodexActivity"] = nameof(IslandSettings.EnableCodexActivityDetection),
        ["CodexLimits"] = nameof(IslandSettings.ShowCodexLimits), ["YoyoCredits"] = nameof(IslandSettings.ShowYoyoCredits),
        ["WorkBuddyCredits"] = nameof(IslandSettings.ShowWorkBuddyCredits), ["AppLaunch"] = nameof(IslandSettings.EnableAppLaunch),
        ["ResetReminder"] = nameof(IslandSettings.EnableCodexResetReminder), ["YoyoCheckin"] = nameof(IslandSettings.EnableYoyoAutoCheckin),
        ["YoyoLaunch"] = nameof(IslandSettings.LaunchYoyoForAutoCheckin), ["FullscreenActive"] = nameof(IslandSettings.EnableFullscreenActiveOnly),
        ["UnchangedAutoHide"] = nameof(IslandSettings.EnableUnchangedAutoHide), ["UnchangedMinutes"] = nameof(IslandSettings.UnchangedAutoHideMinutes),
        ["ResetReminderMinutes"] = nameof(IslandSettings.CodexResetReminderMinutes), ["SettingsInterface"] = nameof(IslandSettings.SettingsInterfaceMode)
    };
    private static readonly string[] Direct = ["CornerRadius", "Opacity", "IslandWidth", "ExpandedIslandWidth", "IslandHeight", "TextSize", "Topmost", "ShowShadow",
        "ShowYoyo", "ShowCodex", "ShowWorkBuddy", "ShowDeepSeek", "ShowDoubao", "ShowQwen", "ShowTrayIcon", "StartWithWindows", "UseSoftwareRendering", "ThemeMode", "DisplayMode",
        "PutReplyFirstWhenExpandedUp", "AllowExpandedBeyondScreen", "EnableReverseHover", "EnableHoverExpansion", "HoverDelayMs", "QuotaScrollSpeed",
        "EnableCompletionNotifications", "EnableSystemNotifications", "EnableCodexConfirmationNotifications", "EnableConfirmationNotifications",
        "CompletionDisplaySeconds", "SystemNotificationDisplaySeconds", "MaxResponseLines", "AutoCheckForUpdates"];
    private static readonly Dictionary<string, PropertyInfo> Properties = Direct.Concat(Aliases.Keys).Distinct().ToDictionary(
        key => key, key => typeof(IslandSettings).GetProperty(Aliases.GetValueOrDefault(key, key))!, StringComparer.Ordinal);
    internal static IReadOnlyCollection<string> Keys => Properties.Keys;
    internal static IReadOnlyDictionary<string, PropertyInfo> EditableFields => Properties;
    internal static Dictionary<string, object> Read(IslandSettings settings)
    {
        var result = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var (key, property) in Properties)
        {
            var value = property.GetValue(settings);
            result[key] = key switch
            {
                "Opacity" => (int)Math.Round(settings.Opacity * 100),
                "ExpandedIslandWidth" => settings.ExpandedIslandWidth ?? Math.Min(500, settings.IslandWidth + 100),
                "ThemeMode" => settings.ThemeMode == "dark" ? "深色" : settings.ThemeMode == "light" ? "浅色" : "系统",
                "DisplayMode" => settings.DisplayMode == "activeOnly" ? "仅任务活动时显示" : "始终显示",
                "SettingsInterface" => settings.SettingsInterfaceMode == "native" ? "Windows 原生界面" : "经典界面",
                "MaxResponseLines" => settings.MaxResponseLines + " 行",
                _ => value ?? 0
            };
        }
        return result;
    }
    internal static bool Apply(IslandSettings settings, string key, object? value)
    {
        if (value is null || !Properties.TryGetValue(key, out var property)) return false;
        var targetType = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
        object converted = key switch
        {
            "Opacity" => Convert.ToDouble(value, CultureInfo.InvariantCulture) / 100,
            "ThemeMode" => value.ToString() == "深色" ? "dark" : value.ToString() == "浅色" ? "light" : "system",
            "DisplayMode" => value.ToString() == "仅任务活动时显示" ? "activeOnly" : "always",
            "SettingsInterface" => value.ToString() == "Windows 原生界面" ? "native" : "classic",
            "MaxResponseLines" => int.Parse(value.ToString()!.Split(' ')[0], CultureInfo.InvariantCulture),
            _ => Convert.ChangeType(value, targetType, CultureInfo.InvariantCulture)
        };
        if (converted is double number && !double.IsFinite(number)) throw new ArgumentOutOfRangeException(key);
        property.SetValue(settings, converted); return true;
    }
    internal static bool UiOnly(string key) => key == "SettingsInterface";
    internal static bool RefreshesStatus(string key) => key is "CodexActivity" or "YoyoCredits" or "CodexLimits" or "WorkBuddyCredits" or
        "EnableConfirmationNotifications" or "ReadyClock" or "EnableCodexConfirmationNotifications";
    internal static readonly string[] PositionNames = ["左上", "顶部", "右上", "左下", "底部", "右下"];
    internal static readonly string[] PositionIds = ["topLeft", "topCenter", "topRight", "bottomLeft", "bottomCenter", "bottomRight"];
    internal static string PositionName(string? id) { var index = Array.IndexOf(PositionIds, id); return index < 0 ? "自定义" : PositionNames[index]; }
}
