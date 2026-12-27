namespace Island.NativeSettings;

internal sealed partial class SceneBuilder
{
    private void HostNotificationFilters()
    {
        var filters = values.Host!.NotificationFilters; var p = state.ProgressOf("panel.filters"); if (p < .001) return;
        var fullHeight = Math.Max(48, filters.Count * 48); var bounds = new Box(x + 22, y, inner, fullHeight * p);
        var start = items.Count; Add(VisualKind.Card, bounds, style: "input");
        if (filters.Count == 0) Text("暂无屏蔽的通知标题", x + 34, y + 8, inner - 24, 32, 12, style: "secondary");
        for (var i = 0; i < filters.Count; i++)
        {
            Text(filters[i].Source + " · " + filters[i].Title, x + 34, y + i * 48 + 6, inner - 120, 36, 12);
            Action("notification.restore." + filters[i].Id, "恢复", new(x + cw - 112, y + i * 48 + 7, 78, 34));
        }
        for (var i = start; i < items.Count; i++) items[i] = items[i] with { NativeHost = p > .98, Clip = bounds };
        y += bounds.H + 10;
    }
    private void HostPlugins()
    {
        var host = values.Host!; anchors[7] = y;
        Text("插件", x, y, cw - 250, 36, 24, true);
        Text("按需安装和启用，未安装的插件不影响普通灵动岛。", x, y + 40, cw, 36, 12, style: "secondary");
        Action("plugins.file", "从文件安装", new(x + cw - 224, y + 4, 114, 36), enabled: !host.PluginBusy);
        Action("plugins.refresh", "刷新列表", new(x + cw - 100, y + 4, 100, 36), enabled: !host.PluginBusy); y += 100;
        foreach (var plugin in host.Plugins)
        {
            var top = y; var progress = state.ProgressOf("plugin." + plugin.Id);
            var parameters = plugin.ParametersVisible ? plugin.Settings : [];
            var detailHeight = 116 + parameters.Sum(p => p.Kind == "boolean" ? 72 : 68);
            var bounds = new Box(x, top, cw, 112 + detailHeight * progress);
            Add(VisualKind.Card, bounds, id: "plugin.card." + plugin.Id, style: "plugin");
            Action("plugin.expand." + plugin.Id, plugin.Name, new(x + 20, top + 20, cw - 132, 72), "plugin.header", plugin.Installed, plugin.IconPng is null ? plugin.Icon : "plugin:" + plugin.Id);
            items[^1] = items[^1] with { Detail = plugin.Description, Badge = "v" + plugin.Version };
            if (plugin.Installed)
            {
                var key = "plugin.enabled." + plugin.Id;
                Add(VisualKind.BareToggle, new(x + cw - 102, top + 32, 48, 30), "启用 " + plugin.Name, key, key, enabled: !host.PluginBusy);
                Action("plugin.chevron." + plugin.Id, "展开或收起 " + plugin.Name, new(x + cw - 44, top + 28, 28, 38), "chevron.down");
            }
            else Action("plugin.install." + plugin.Id, plugin.InstallText, new(x + cw - 110, top + 32, 88, 36), enabled: plugin.CanInstall && !host.PluginBusy);
            if (progress > .001)
            {
                var start = items.Count; y = top + 112;
                Add(VisualKind.Line, new(x + 20, y, cw - 40, 1)); y += 12;
                Text(plugin.Status, x + 22, y, inner, 34, 12, style: "secondary.wrap"); y += 42;
                foreach (var parameter in parameters)
                {
                    var key = "plugin.value." + plugin.Id + "." + parameter.Key;
                    if (parameter.Kind == "boolean")
                    { Add(VisualKind.Toggle, new(x + 22, y, inner, 62), parameter.Title, key, key, "grid", enabled: plugin.Enabled && !host.PluginBusy); y += 72; }
                    else { Slider(key, x + 22, y, inner, enabled: plugin.Enabled && !host.PluginBusy); y += 68; }
                }
                Action("plugin.remove." + plugin.Id, "卸载", new(x + cw - 90, y, 68, 34), "danger", !host.PluginBusy);
                for (var i = start; i < items.Count; i++) items[i] = items[i] with { NativeHost = progress > .98, Clip = bounds };
            }
            y = top + bounds.H + 16;
        }
        Text($"共 {host.Plugins.Count} 个插件 · 从文件安装可添加本地插件", x, y, cw, 36, 12, style: "secondary"); y += 50;
    }
}
