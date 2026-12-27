using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Island.PluginContracts;
namespace YoyoClawCompanion.Plugins;
internal sealed record PluginCatalogEntry(string Id, string Name, string Description, string Version, string DownloadUrl, string Sha256, string Repository = "littletaro97-arch/AI-Dynamic-Island", string MinimumHostVersion = "0.9.0");
internal sealed class PluginCatalog
{
    private static readonly HttpClient shared = new() { Timeout = TimeSpan.FromSeconds(20) };
    private readonly HttpClient http;
    private readonly bool preview;
    private readonly string baseDirectory;
    internal PluginCatalog(bool preview = false, HttpClient? client = null, string? baseDirectory = null)
    { this.preview = preview; http = client ?? shared; this.baseDirectory = Path.GetFullPath(baseDirectory ?? AppContext.BaseDirectory); }
    internal static PluginCatalogEntry[] Bundled()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Island.PluginCatalog.json");
        return stream == null ? [] : Parse(ReadBounded(stream));
    }
    internal async Task<PluginCatalogEntry[]> ReadAsync()
    {
        // Acceptance-only directory is never loaded by a normal build/start.
        var local = Path.Combine(baseDirectory, "plugin-preview-catalog.json");
        if (preview && File.Exists(local)) return Parse(await Task.Run(() => { using var stream = File.OpenRead(local); return ReadBounded(stream); }), true);
        using var response = await http.GetAsync("https://raw.githubusercontent.com/littletaro97-arch/AI-Dynamic-Island/main/docs/plugin-catalog.json", HttpCompletionOption.ResponseHeadersRead);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) throw new InvalidDataException("在线插件列表尚未发布；已显示随程序提供的列表。");
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > 65536) throw new InvalidDataException("插件目录超过限制。");
        using var input = await response.Content.ReadAsStreamAsync(); using var memory = new MemoryStream(); var buffer = new byte[8192]; int count;
        while ((count = await input.ReadAsync(buffer)) > 0) { if (memory.Length + count > 65536) throw new InvalidDataException("插件目录超过限制。"); await memory.WriteAsync(buffer.AsMemory(0, count)); }
        return Parse(memory.ToArray());
    }
    private static byte[] ReadBounded(Stream stream)
    { using var memory = new MemoryStream(); var buffer = new byte[8192]; int count; while ((count = stream.Read(buffer)) > 0) { if (memory.Length + count > 65536) throw new InvalidDataException("插件目录超过限制。"); memory.Write(buffer, 0, count); } return memory.ToArray(); }
    internal static PluginCatalogEntry[] Parse(byte[] bytes, bool allowPreview = false)
    {
        var result = JsonSerializer.Deserialize<PluginCatalogEntry[]>(bytes, PluginApi.Json) ?? [];
        if (result.Length > 32) throw new InvalidDataException("插件目录过大。"); var ids = new HashSet<string>();
        foreach (var item in result)
        {
            if (!ids.Add(item.Id) || !Regex.IsMatch(item.Id, "^[a-z0-9][a-z0-9-]{1,63}$") || item.Name.Length is < 1 or > 80 || item.Description.Length > 1000 || !Version.TryParse(item.Version.Split('-')[0], out _) || !Version.TryParse(item.MinimumHostVersion, out _)) throw new InvalidDataException("插件目录条目无效。");
            ValidateRepository(item.Repository);
            if (item.DownloadUrl.Length == 0) { if (item.Sha256.Length != 0) throw new InvalidDataException("未发布条目不应包含摘要。"); continue; }
            if (!Regex.IsMatch(item.Sha256, "^[a-fA-F0-9]{64}$")) throw new InvalidDataException("插件摘要无效。");
            if (allowPreview && item.DownloadUrl.StartsWith("preview:", StringComparison.Ordinal)) continue;
            ValidateDownload(item);
        }
        return result;
    }
    private static void ValidateRepository(string repository)
    {
        if (!Regex.IsMatch(repository, "^littletaro97-arch/AI-Dynamic-Island(?:-Plugin-[A-Za-z0-9-]+)?$")) throw new InvalidDataException("插件仓库不受支持。");
    }
    internal static Uri ValidateDownload(PluginCatalogEntry entry)
    {
        ValidateRepository(entry.Repository);
        if (!Uri.TryCreate(entry.DownloadUrl, UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.Host != "github.com" || !uri.IsDefaultPort || uri.UserInfo.Length > 0 || !uri.AbsolutePath.StartsWith("/" + entry.Repository + "/releases/download/", StringComparison.Ordinal) || !uri.AbsolutePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || uri.Query.Length > 0 || uri.Fragment.Length > 0) throw new InvalidDataException("插件下载地址与仓库不一致。");
        return uri;
    }
    internal async Task<string> DownloadAsync(PluginCatalogEntry entry)
    {
        // Validate even if invoked outside the directory UI.
        Parse(JsonSerializer.SerializeToUtf8Bytes(new[] { entry }, PluginApi.Json), preview);
        if (entry.DownloadUrl.Length == 0) throw new InvalidDataException("插件包尚未发布。");
        var path = Path.Combine(Path.GetTempPath(), "island-plugin-" + Guid.NewGuid().ToString("N") + ".zip");
        try
        {
            if (preview && entry.DownloadUrl.StartsWith("preview:", StringComparison.Ordinal))
            {
                var relative = entry.DownloadUrl[8..];
                if (Path.IsPathRooted(relative) || relative.Contains(':') || relative.Split('/', '\\').Any(p => p is ".." or "." or "")) throw new InvalidDataException("验收包路径无效。");
                var source = Path.GetFullPath(Path.Combine(baseDirectory, relative));
                if (!source.StartsWith(baseDirectory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || new FileInfo(source).Length > 32 * 1024 * 1024) throw new InvalidDataException("验收包路径或大小无效。");
                await Task.Run(() => File.Copy(source, path));
            }
            else
            {
                var uri = ValidateDownload(entry);
                using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead); response.EnsureSuccessStatusCode();
                if (response.Content.Headers.ContentLength > 32 * 1024 * 1024) throw new InvalidDataException("插件下载过大。");
                using var input = await response.Content.ReadAsStreamAsync(); await using var output = File.Create(path); var buffer = new byte[65536]; long total = 0; int count;
                while ((count = await input.ReadAsync(buffer)) > 0) { total += count; if (total > 32 * 1024 * 1024) throw new InvalidDataException("插件下载过大。"); await output.WriteAsync(buffer.AsMemory(0, count)); }
            }
            await using var check = File.OpenRead(path);
            if (!Convert.ToHexString(await SHA256.HashDataAsync(check)).Equals(entry.Sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("插件下载校验失败。");
            return path;
        }
        catch { if (File.Exists(path)) File.Delete(path); throw; }
    }
}
