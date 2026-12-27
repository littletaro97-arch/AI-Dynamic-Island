using System.Text.Json;
namespace Island.PluginContracts;

[Flags]
public enum PresentationConstraints { None = 0, Position = 1, Appearance = 2, Typography = 4, Scrolling = 8, Expansion = 16, Clock = 32, NotificationTiming = 64, FullscreenPolicy = 128 }
public sealed record PluginSettingDefinition(string Key, string Title, string Kind, double Default = 0, double Minimum = 0, double Maximum = 0, double Step = 1, string? Unit = null);
public sealed class PluginManifest
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Version { get; set; } = "";
    public int ApiVersion { get; set; } = PluginApi.Version;
    public string MinimumHostVersion { get; set; } = "0.9.0";
    public string? StartupProcess { get; set; }
    public string? WakeWindowTitle { get; set; }
    public bool RequiresTargetApplication { get; set; }
    public string EntryAssembly { get; set; } = "";
    public string EntryType { get; set; } = "";
    public PluginSettingDefinition[] Settings { get; set; } = [];
    public Dictionary<string, string> Files { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}
public sealed record PluginNotice(string Source, string Title, string Body, string Id, string? AppId = null);
public sealed record PluginConfiguration(string HostSettings, Dictionary<string, JsonElement> Values);
public sealed record PresentationRequest(PresentationConstraints Constraints);
public sealed record PluginRuntimeStatus(string Text);
public sealed record ProviderRequest(string Name);
public sealed record MenuRequest(string Selected, int X, int Y);
public sealed record NoticeOpenRequest(string AppId);
public sealed record NoticeMuteRequest(string AppId, string Title, string Source);
public sealed record QuestionRequest(string? Id, string? Text);
public sealed record IconMessage(string PngBase64);
public sealed record RpcReply(bool Success, string? Text = null);
public sealed record PluginPacket(string Type, string? RequestId = null, string? Json = null)
{
    public static PluginPacket Create<T>(string type, T value, string? id = null) => new(type, id, JsonSerializer.Serialize(value, PluginApi.Json));
    public T Read<T>() => JsonSerializer.Deserialize<T>(Json ?? "null", PluginApi.Json) ?? throw new InvalidDataException("Missing plugin packet payload");
}
public static class PluginApi
{
    public const int Version = 1;
    public static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
}
// All methods run on the worker UI dispatcher. The host owns data collectors and application launching.
public interface IIslandPlugin
{
    void Start(IPluginContext context);
    void Configure(PluginConfiguration configuration);
    void Update(string snapshotJson);
    void Notify(PluginNotice notice);
    void Question(QuestionRequest question);
    Task StopAsync();
}
public interface IPluginContext
{
    PluginConfiguration Configuration { get; }
    Task<bool> AcquirePresentationAsync(PresentationConstraints constraints);
    void ReleasePresentation();
    void SetStatus(string status);
    // Optional additive API: older plugins keep their existing behavior.
    void SetTargetAvailability(bool installed) { }
    // Progress is informational only. An explicit acquire is still mandatory.
    void ReportPresentationStage(string stage) { }
    void InitializeSettings(Dictionary<string, JsonElement> values);
    void SetIcon(byte[] png);
    void OpenProvider(string name);
    void OpenSettings();
    void OpenContextMenu(string selected, int x, int y);
    Task<string?> OpenNotificationAsync(string appId);
    Task IgnoreNotificationAsync(string appId, string title, string source);
    void Disable();
}
