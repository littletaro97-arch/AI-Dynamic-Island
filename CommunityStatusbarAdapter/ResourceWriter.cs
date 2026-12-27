using System.IO;
using System.Reflection;
using System.Text.Json;

namespace CommunityStatusbarAdapter;

internal static class ResourceWriter
{
    internal const string ToolbarId = "@ai-dynamic-island/community-status";
    internal static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    internal static string Embedded(string name)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("CommunityStatusbarAdapter.frontend." + name) ?? throw new IOException("Missing Seelen bridge asset");
        using var reader = new StreamReader(stream); return reader.ReadToEnd();
    }
    internal static async Task WriteAsync(string root, string endpoint, string token)
    {
        Directory.CreateDirectory(root);
        var metadata = new { displayName = "AI Dynamic Island · 社区版顶栏", description = "由独立插件提供的原生顶栏项目" };
        var plugin = new {
            id = ToolbarId, metadata = new { displayName = "AI Dynamic Island", description = "AI 助手状态和通知 · 原生顶栏模块" }, icon = "PiDotsThreeCircleBold", target = "@seelen/fancy-toolbar",
            plugin = new {
                id = ToolbarId, scopes = Array.Empty<string>(), template = "try { return JSON.parse(island || '{}').content || ''; } catch (error) { return ''; }",
                tooltip = "return 'AI Dynamic Island · 左键打开应用，右键设置';", onClick = (string?)null,
                style = new Dictionary<string, object> { ["minWidth"] = 0, ["maxWidth"] = "min(680px, 46vw)", ["overflow"] = "hidden", ["color"] = "inherit" },
                remoteData = new { island = new { url = endpoint + "/state", requestInit = new { headers = new { Authorization = "Bearer " + token } }, updateIntervalSeconds = 1 } }
            }
        };
        var theme = new { id = "@ai-dynamic-island/community-status-style", metadata,
            styles = new Dictionary<string, string> { ["@seelen/fancy-toolbar"] = Embedded("toolbar.css") } };
        foreach (var (name, value) in new (string, object)[] { ("toolbar.json", plugin), ("style.json", theme) })
        {
            var path = Path.Combine(root, name); var temp = path + ".tmp";
            await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(value, Json)); File.Move(temp, path, true);
        }
    }
}
