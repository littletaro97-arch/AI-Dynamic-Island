using Island.PluginContracts;
namespace PluginFixture;
public sealed class Fixture : IIslandPlugin {
    private IPluginContext? context;
    public void Start(IPluginContext context){this.context=context;_ = Activate();}
    private async Task Activate(){
        if (context == null) return;
        if (context.Configuration.HostSettings == "{\"slowMount\":true}")
        {
            context.ReportPresentationStage("published");
            context.ReportPresentationStage("connected");
            await Task.Delay(2100);
            context.ReportPresentationStage("mounted");
        }
        if(await context.AcquirePresentationAsync(PresentationConstraints.Position))context.SetStatus("fixture-active");
    }
    public void Configure(PluginConfiguration config){
        if(config.Values.TryGetValue("failureMode",out var mode)){
            if(mode.GetInt32()==3){context?.ReleasePresentation(); context?.SetStatus("fixture-sleep");}
            if(mode.GetInt32()==1)Environment.Exit(77);
            if(mode.GetInt32()==2)Thread.Sleep(Timeout.Infinite);
        }
    }
    public void Update(string json){}
    public void Notify(PluginNotice notice){}
    public void Question(QuestionRequest question){Mark("questionMarker",question.Id??"cleared");}
    private void Mark(string key,string text){if(context!=null){using var data=System.Text.Json.JsonDocument.Parse(context.Configuration.HostSettings);if(data.RootElement.TryGetProperty(key,out var path))System.IO.File.WriteAllText(path.GetString()!,text);}}
    public Task StopAsync(){Mark("cleanupMarker","stopped");context?.ReleasePresentation();return Task.CompletedTask;}
}

public sealed class Broken : IIslandPlugin {
 public void Start(IPluginContext context)=>throw new InvalidOperationException("fixture startup failure");
 public void Configure(PluginConfiguration config){}
 public void Update(string json){}
 public void Notify(PluginNotice notice){}
 public void Question(QuestionRequest question){}
 public Task StopAsync()=>Task.CompletedTask;
}
