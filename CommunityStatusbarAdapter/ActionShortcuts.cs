using System.IO;
using System.Runtime.InteropServices;
using Island.PluginContracts;

namespace CommunityStatusbarAdapter;

internal static class ActionShortcuts
{
    internal static readonly string[] Actions = ["codex", "workbuddy", "yoyo", "deepseek", "settings", "menu", "notice", "mute"];
    // Seelen's documented OpenFile action opens these fixed local shortcuts. Arguments
    // are serialized by the Shell Link COM API; no command interpreter or URI handler.
    internal static Dictionary<string, string> Create(string root, PluginActionRelay relay, IEnumerable<string>? requested = null)
    {
        Directory.CreateDirectory(root);
        if (requested == null) foreach (var old in Directory.EnumerateFiles(root, "*.lnk")) File.Delete(old);
        var shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
        var result = new Dictionary<string, string>();
        try
        {
            foreach (var action in requested ?? Actions)
            {
                var path = Path.Combine(root, action + ".lnk");
                dynamic link = shell.GetType().InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, [path])!;
                try
                {
                    link.TargetPath = Environment.ProcessPath!;
                    link.Arguments = $"--plugin-action {relay.PipeName} {relay.Token} {action}";
                    link.WindowStyle = 7; link.Description = "AI Dynamic Island plugin action"; link.Save(); result[action] = path;
                }
                finally { Marshal.FinalReleaseComObject(link); }
            }
        }
        finally { Marshal.FinalReleaseComObject(shell); }
        return result;
    }
}
