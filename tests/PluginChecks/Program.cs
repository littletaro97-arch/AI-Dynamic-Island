using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Island.PluginContracts;
using YoyoClawCompanion.Plugins;
var root=Path.Combine(Path.GetTempPath(),"IslandPluginChecks-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);int count=0;
void Check(bool value,string name){if(!value)throw new Exception(name);count++;Console.WriteLine("PASS "+name);}
async Task Reject(Func<Task> action,string name){try{await action();}catch(InvalidDataException){Check(true,name);return;}throw new Exception("Accepted invalid package: "+name);}
string Package(string version="0.1.0",int api=1,string path="fixture.dll",string? extra=null,bool badHash=false){
 var bytes=new byte[]{1,2,3,4};var manifest=new PluginManifest{Id="fixture-plugin",Name="Fixture",Version=version,ApiVersion=api,EntryAssembly="fixture.dll",EntryType="PluginFixture.Fixture",Settings=[new("sample","Sample","number",8,3,30)]};
 manifest.Files[path]=badHash?new string('0',64):Convert.ToHexString(SHA256.HashData(bytes));
 var file=Path.Combine(root,Guid.NewGuid().ToString("N")+".zip");using var zip=ZipFile.Open(file,ZipArchiveMode.Create);
 using(var writer=new StreamWriter(zip.CreateEntry("plugin.json").Open()))writer.Write(JsonSerializer.Serialize(manifest,PluginApi.Json));
 using(var stream=zip.CreateEntry(path).Open())stream.Write(bytes);
 if(extra!=null)using(zip.CreateEntry(extra).Open()){}
 return file;
}
try{
 var store=new PluginStore(Path.Combine(root,"store"));Check((await store.ReadAsync()).Count==0,"empty registry loads no plugins");
 await Reject(()=>store.InstallAsync(Package(api:2),"0.9.0"),"API major mismatch rejected");
 await Reject(()=>store.InstallAsync(Package(),"0.8.0"),"older host rejected");
 await Reject(()=>store.InstallAsync(Package(badHash:true),"0.9.0"),"file digest mismatch rejected");
 await Reject(()=>store.InstallAsync(Package(),"0.9.0",new string('0',64)),"archive digest mismatch rejected");
 await Reject(()=>store.InstallAsync(Package(path:"../fixture.dll"),"0.9.0"),"path traversal rejected");
 await Reject(()=>store.InstallAsync(Package(extra:"unexpected.dll"),"0.9.0"),"undeclared file rejected");
 await Reject(()=>store.InstallAsync(Package(),"0.9.0",expectedId:"other-plugin"),"catalog identity mismatch rejected");
 var installed=await store.InstallAsync(Package(),"0.9.0");Check(installed.Preference.Enabled&&File.Exists(Path.Combine(installed.Directory,"fixture.dll")),"validated install enables plugin");
 installed.Preference.Values["sample"]=JsonSerializer.SerializeToElement(12);await store.UpdateAsync(installed);
 var upgrade=await store.InstallAsync(Package(version:"0.2.5"),"0.9.0");Check(upgrade.Preference.Values["sample"].GetInt32()==12&&upgrade.Preference.PreviousVersion=="0.1.0","upgrade preserves values and rollback version");
 var previous=await store.RollbackAsync(upgrade);Check(previous?.Manifest.Version=="0.1.0"&&previous.Preference.PreviousVersion==null,"rollback atomically restores prior version once");
 await store.RemoveAsync(previous!);Check((await store.ReadAsync()).Count==0,"uninstall removes registry and package versions");
 File.WriteAllText(Path.Combine(root,"store","registry.json"),"broken");Check((await store.ReadAsync()).Count==0,"corrupt registry cannot crash ordinary host");
 var framed=new MemoryStream(new byte[]{255,255,255,127});await using(var pipe=new PluginPipe(framed)){await Reject(async()=>{await pipe.ReadAsync();},"oversized frame rejected before allocation");}
 var truncated=new MemoryStream(new byte[]{5,0,0,0,123});await using(var pipe=new PluginPipe(truncated)){try{await pipe.ReadAsync();throw new Exception("Accepted truncated frame");}catch(EndOfStreamException){Check(true,"truncated frame rejected");}}
 var directoryEntry=new PluginCatalogEntry("fixture-plugin","Fixture","Description","0.1.0","https://github.com/littletaro97-arch/AI-Dynamic-Island-Plugin-Fixture/releases/download/v0.1.0/fixture.zip",new string('a',64),"littletaro97-arch/AI-Dynamic-Island-Plugin-Fixture");
 Check(PluginCatalog.Parse(JsonSerializer.SerializeToUtf8Bytes(new[]{directoryEntry})).Length==1,"independent plugin repository supported");
 await Reject(()=>Task.Run(()=>PluginCatalog.ValidateDownload(directoryEntry with{DownloadUrl="https://github.com/littletaro97-arch/AI-Dynamic-Island/releases/download/v0.1.0/fixture.zip"})),"download must match declared repository");
 await Reject(()=>Task.Run(()=>PluginCatalog.ValidateDownload(directoryEntry with{Repository="other-owner/AI-Dynamic-Island-Plugin-Fixture"})),"untrusted publisher rejected");
 await Reject(()=>Task.Run(()=>PluginCatalog.Parse(JsonSerializer.SerializeToUtf8Bytes(new[]{directoryEntry,directoryEntry}))),"duplicate catalog identity rejected");
 await Reject(()=>Task.Run(()=>PluginCatalog.Parse(JsonSerializer.SerializeToUtf8Bytes(new[]{directoryEntry with{DownloadUrl="preview:fixture.zip"}}))),"normal catalog cannot load local preview package");
 Check(PluginCatalog.Parse(JsonSerializer.SerializeToUtf8Bytes(new[]{directoryEntry with{DownloadUrl="",Sha256=""}})).Length==1,"unpublished metadata is listable without an install link");
 var localPackage=Package();var digest=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(localPackage)));
 var localEntry=directoryEntry with{DownloadUrl="preview:"+Path.GetFileName(localPackage),Sha256=digest};
 var localCatalog=new PluginCatalog(true,baseDirectory:root);
 var copy=await localCatalog.DownloadAsync(localEntry);Check(File.Exists(copy),"preview list stages a verified local acceptance package");File.Delete(copy);
 await Reject(()=>localCatalog.DownloadAsync(localEntry with{DownloadUrl="preview:../outside.zip"}),"preview list path traversal rejected");
 await Reject(()=>localCatalog.DownloadAsync(localEntry with{Sha256=new string('0',64)}),"preview package digest mismatch rejected");
 if(args.Length>0){var actual=await new PluginStore(Path.Combine(root,"actual-magic")).InstallAsync(args[0],"0.9.0");Check(actual.Manifest.Id=="magic-view"&&actual.Manifest.WakeWindowTitle=="Magictopbar","actual delivered Magic archive imports with effective 0.9.0 host version");}
 if(args.Length>1){
  await Reject(()=>new PluginStore(Path.Combine(root,"old-community")).InstallAsync(args[1],"0.9.0"),"new shell action plugin rejects hosts without relay support");
  var community=await new PluginStore(Path.Combine(root,"actual-community")).InstallAsync(args[1],"0.9.1");
  Check(community.Manifest.Id=="magic-community"&&community.Manifest.Version=="0.3.8","actual community archive imports with its required host");
  Check(community.Manifest.StartupProcess=="MagicCommunity","actual plugin declares the native host startup hint");
  Check(!community.Manifest.Files.Keys.Any(p=>p.Contains("MagicBarLayout")),"community package contains no original HONOR native adapter");
 }
 Console.WriteLine($"{count} plugin package and protocol checks passed");
}finally{Directory.Delete(root,true);}
