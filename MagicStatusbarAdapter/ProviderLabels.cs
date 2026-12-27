namespace MagicStatusbarAdapter;

internal static class ProviderLabels
{
    internal static string Short(string name)=>name switch{"豆包工作"=>"豆包","千问办公"=>"千问","WorkBuddy"=>"WB","DeepSeek Harness"=>"DSH",_=>name};
    internal static string? ProcessName(string name)=>name switch{"Codex"=>"ChatGPT","WorkBuddy"=>"WorkBuddy","YOYO"=>"HnMagicClawUI","DeepSeek Harness"=>"DeepSeek Harness",_=>null};
}
