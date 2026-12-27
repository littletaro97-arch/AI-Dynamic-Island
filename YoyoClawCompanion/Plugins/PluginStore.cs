using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Island.PluginContracts;
namespace YoyoClawCompanion.Plugins;

internal sealed class PluginPreference {
    public string Version {get;set;}="";
    public bool Enabled {get;set;}=true;
    public string? PreviousVersion {get;set;}
    public Dictionary<string,JsonElement> Values {get;set;}=new();
    internal PluginPreference Clone()=>new(){Version=Version,Enabled=Enabled,PreviousVersion=PreviousVersion,Values=Values.ToDictionary(p=>p.Key,p=>p.Value.Clone())};
}
internal sealed record InstalledPlugin(PluginManifest Manifest,string Directory,PluginPreference Preference);
internal sealed class PluginStore {
    private const long MaximumBytes=32*1024*1024;
    private readonly string root,registry;
    private readonly SemaphoreSlim writes=new(1,1);
    private readonly Dictionary<string,PluginPreference> preferences=new(StringComparer.Ordinal);
    internal PluginStore(string root){this.root=Path.GetFullPath(root);registry=Path.Combine(this.root,"registry.json");}
    internal async Task<IReadOnlyList<InstalledPlugin>> ReadAsync()=>await Task.Run(()=>{
        if(!File.Exists(registry))return (IReadOnlyList<InstalledPlugin>)Array.Empty<InstalledPlugin>();
        Dictionary<string,PluginPreference> saved;try{saved=JsonSerializer.Deserialize<Dictionary<string,PluginPreference>>(File.ReadAllText(registry),PluginApi.Json)??new();}catch{return (IReadOnlyList<InstalledPlugin>)Array.Empty<InstalledPlugin>();}
        var installed=new List<InstalledPlugin>();
        foreach(var pair in saved){
            try{ValidateIdentity(pair.Key,pair.Value.Version);var directory=Inside(pair.Key,pair.Value.Version);var manifest=ReadManifest(File.ReadAllBytes(Path.Combine(directory,"plugin.json")));ValidateManifest(manifest);if(manifest.Id!=pair.Key||manifest.Version!=pair.Value.Version)continue;
                preferences[pair.Key]=pair.Value.Clone();installed.Add(new(manifest,directory,pair.Value));}catch{ /* Ignore malformed registry entries without loading code. */ }
        }
        return (IReadOnlyList<InstalledPlugin>)installed;
    });
    internal async Task<InstalledPlugin> InstallAsync(string archive,string hostVersion,string? expectedSha256=null,string? expectedId=null,string? expectedVersion=null){
        return await Task.Run(async()=>{
            if(new FileInfo(archive).Length>MaximumBytes)throw new InvalidDataException("插件压缩包超过大小限制。");
            if(expectedSha256!=null&&!Hash(File.ReadAllBytes(archive)).Equals(expectedSha256,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("插件下载校验失败。");
            using var zip=ZipFile.OpenRead(archive);if(zip.Entries.Count>64)throw new InvalidDataException("插件文件数量超过限制。");
            var entries=new Dictionary<string,ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);long total=0;
            foreach(var entry in zip.Entries){
                var name=entry.FullName.Replace('\\','/');if(name.EndsWith('/'))continue;ValidateFile(name);
                if(((entry.ExternalAttributes>>16)&0xF000)==0xA000)throw new InvalidDataException("插件包不允许符号链接。");
                total+=entry.Length;if(total>MaximumBytes||entry.Length>MaximumBytes)throw new InvalidDataException("插件解压后超过大小限制。");
                if(!entries.TryAdd(name,entry))throw new InvalidDataException("插件包包含重复文件路径。");
            }
            if(!entries.TryGetValue("plugin.json",out var manifestEntry)||manifestEntry.Length>65536)throw new InvalidDataException("插件清单缺失或过大。");
            byte[] Read(ZipArchiveEntry entry){using var input=entry.Open();using var memory=new MemoryStream();var buffer=new byte[65536];int count;while((count=input.Read(buffer))>0){if(memory.Length+count>MaximumBytes)throw new InvalidDataException("插件文件解压超限。");memory.Write(buffer,0,count);}return memory.ToArray();}
            var manifestBytes=Read(manifestEntry);var manifest=ReadManifest(manifestBytes);ValidateManifest(manifest);
            if((expectedId!=null&&manifest.Id!=expectedId)||(expectedVersion!=null&&manifest.Version!=expectedVersion))throw new InvalidDataException("插件内容与目录条目不一致。");
            if(manifest.ApiVersion!=PluginApi.Version||ParseVersion(hostVersion)<ParseVersion(manifest.MinimumHostVersion))throw new InvalidDataException($"插件需要主程序 {manifest.MinimumHostVersion} / API {manifest.ApiVersion}，当前为 {hostVersion} / API {PluginApi.Version}。");
            if(!entries.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(manifest.Files.Keys.Append("plugin.json")))throw new InvalidDataException("插件文件列表与清单不一致。");
            var staging=Inside(".staging-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(staging);
            try{
                foreach(var pair in manifest.Files){var bytes=Read(entries[pair.Key]);if(!Hash(bytes).Equals(pair.Value,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("插件文件校验失败。");
                    var path=Path.GetFullPath(Path.Combine(staging,pair.Key));if(!path.StartsWith(staging+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("插件路径越界。");Directory.CreateDirectory(Path.GetDirectoryName(path)!);File.WriteAllBytes(path,bytes);}
                File.WriteAllBytes(Path.Combine(staging,"plugin.json"),manifestBytes);
                var destination=Inside(manifest.Id,manifest.Version);Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                if(Directory.Exists(destination)){
                    var existing=ReadManifest(File.ReadAllBytes(Path.Combine(destination,"plugin.json")));if(!JsonSerializer.Serialize(existing,PluginApi.Json).Equals(JsonSerializer.Serialize(manifest,PluginApi.Json),StringComparison.Ordinal))throw new InvalidDataException("同版本插件内容不同，请提高插件版本号。");
                    VerifyFiles(destination,manifest);
                }else Directory.Move(staging,destination);
                var preference=preferences.TryGetValue(manifest.Id,out var previous)?previous.Clone():new PluginPreference();if(preference.Version.Length>0&&preference.Version!=manifest.Version)preference.PreviousVersion=preference.Version;preference.Version=manifest.Version;preference.Enabled=true;
                preferences[manifest.Id]=preference;await SaveAsync();return new InstalledPlugin(manifest,destination,preference);
            }finally{if(Directory.Exists(staging))Directory.Delete(staging,true);}
        });
    }
    internal async Task<InstalledPlugin?> RollbackAsync(InstalledPlugin plugin){
        var previous=plugin.Preference.PreviousVersion;if(previous==null)return null;
        ValidateIdentity(plugin.Manifest.Id,previous);var directory=Inside(plugin.Manifest.Id,previous);
        var manifest=ReadManifest(await File.ReadAllBytesAsync(Path.Combine(directory,"plugin.json")));ValidateManifest(manifest);await Task.Run(()=>VerifyFiles(directory,manifest));
        var preference=plugin.Preference.Clone();preference.Version=previous;preference.PreviousVersion=null;preferences[manifest.Id]=preference;await SaveAsync();return new(manifest,directory,preference);
    }
    internal Task UpdateAsync(InstalledPlugin plugin){preferences[plugin.Manifest.Id]=plugin.Preference.Clone();return SaveAsync();}
    internal async Task RemoveAsync(InstalledPlugin plugin){
        preferences.Remove(plugin.Manifest.Id);await SaveAsync();
        await Task.Run(()=>{var directory=Inside(plugin.Manifest.Id);if(Directory.Exists(directory))Directory.Delete(directory,true);});
    }
    private async Task SaveAsync(){
        var json=JsonSerializer.Serialize(preferences.ToDictionary(p=>p.Key,p=>p.Value.Clone()),PluginApi.Json);
        await writes.WaitAsync();try{Directory.CreateDirectory(root);var temp=registry+".tmp";await File.WriteAllTextAsync(temp,json);File.Move(temp,registry,true);}finally{writes.Release();}
    }
    internal static void VerifyFiles(string directory,PluginManifest manifest){foreach(var pair in manifest.Files){var path=Path.GetFullPath(Path.Combine(directory,pair.Key));if(!path.StartsWith(Path.GetFullPath(directory)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)||!File.Exists(path)||!Hash(File.ReadAllBytes(path)).Equals(pair.Value,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("已安装插件文件校验失败。");}}
    private string Inside(params string[] parts){var result=Path.GetFullPath(Path.Combine([root,..parts]));if(!result.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("插件路径越界。");return result;}
    private static PluginManifest ReadManifest(byte[] bytes)=>JsonSerializer.Deserialize<PluginManifest>(bytes,PluginApi.Json)??throw new InvalidDataException("插件清单无效。");
    private static Version ParseVersion(string value)=>Version.Parse(value.Split('+')[0].Split('-')[0]);
    private static string Hash(byte[] bytes)=>Convert.ToHexString(SHA256.HashData(bytes));
    private static void ValidateIdentity(string id,string version){if(!Regex.IsMatch(id,"^[a-z0-9][a-z0-9-]{1,63}$")||!Regex.IsMatch(version,"^[0-9]+\\.[0-9]+\\.[0-9]+(?:-[a-zA-Z0-9.-]+)?$"))throw new InvalidDataException("插件 ID 或版本无效。");}
    private static void ValidateFile(string name){if(string.IsNullOrWhiteSpace(name)||Path.IsPathRooted(name)||name.Contains(':')||name.Split('/','\\').Any(p=>p is ".." or "." or "")||name.EndsWith(' ')||name.EndsWith('.'))throw new InvalidDataException("插件文件路径无效。");}
    private static void ValidateManifest(PluginManifest manifest){
        ValidateIdentity(manifest.Id,manifest.Version);ValidateFile(manifest.EntryAssembly);ParseVersion(manifest.MinimumHostVersion);
        if(!manifest.EntryAssembly.EndsWith(".dll",StringComparison.OrdinalIgnoreCase)||!manifest.Files.ContainsKey(manifest.EntryAssembly)||manifest.Files.ContainsKey("Island.PluginContracts.dll")||manifest.Files.Count>63||manifest.Files.Keys.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=manifest.Files.Count||manifest.Name.Length is <1 or >80||manifest.Description.Length>1000||manifest.Settings.Length>20||!Regex.IsMatch(manifest.EntryType,"^[A-Za-z_][A-Za-z0-9_.]+$"))throw new InvalidDataException("插件清单内容无效。");
        foreach(var pair in manifest.Files){ValidateFile(pair.Key);if(!Regex.IsMatch(pair.Value,"^[a-fA-F0-9]{64}$"))throw new InvalidDataException("插件摘要无效。");}
        var keys=new HashSet<string>();foreach(var setting in manifest.Settings){if(!keys.Add(setting.Key)||!Regex.IsMatch(setting.Key,"^[a-zA-Z][a-zA-Z0-9_]{0,63}$")||setting.Title.Length>120||setting.Kind is not ("number" or "boolean")||!double.IsFinite(setting.Default)||!double.IsFinite(setting.Minimum)||!double.IsFinite(setting.Maximum)||setting.Minimum>setting.Maximum||setting.Step<=0||!double.IsFinite(setting.Step))throw new InvalidDataException("插件设置定义无效。");}
    }
}
