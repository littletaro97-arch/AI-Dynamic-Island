using System.Globalization;
using System.Text.RegularExpressions;
namespace Island.NativeSettings;

// Geometry copied from the frozen settings XAML; parsed once, with no WPF dependency.
internal static class BaselineIcons
{
    private static readonly Dictionary<string, string> Paths = new()
    {
        ["position"] = "M12,2 L9,5 M12,2 L15,5 M12,22 L9,19 M12,22 L15,19 M2,12 L5,9 M2,12 L5,15 M22,12 L19,9 M22,12 L19,15 M12,6 L12,18 M6,12 L18,12",
        ["appearance"] = "M4,6 L20,6 M8,3 L8,9 M4,12 L20,12 M16,9 L16,15 M4,18 L20,18 M10,15 L10,21",
        ["grid"] = "M3,3 L10,3 L10,10 L3,10 Z M14,3 L21,3 L21,10 L14,10 Z M3,14 L10,14 L10,21 L3,21 Z M14,14 L21,14 L21,21 L14,21 Z",
        ["behavior"] = "M13,2 L5,13 L11,13 L10,22 L19,10 L13,10 Z",
        ["bell"] = "M6,17 L18,17 L16,14 L16,9 C16,4 8,4 8,9 L8,14 Z M10,20 C11,22 13,22 14,20",
        ["check"] = "M3,12 L9,18 L21,5",
        ["launch"] = "M5,19 L19,5 M11,5 L19,5 L19,13",
        ["spark"] = "M12,1 L14.5,8.5 L22,11 L14.5,13.5 L12,21 L9.5,13.5 L2,11 L9.5,8.5 Z",
        ["pin"] = "M8,2 L16,2 L15,8 L19,12 L13,12 L13,21 L11,21 L11,12 L5,12 L9,8 Z",
        ["screen"] = "M3,5 L9,5 M3,5 L3,11 M21,5 L15,5 M21,5 L21,11 M3,19 L9,19 M3,19 L3,13 M21,19 L15,19 M21,19 L21,13",
        ["github"] = "M12,0.5 C5.73,0.5 0.75,5.48 0.75,11.75 C0.75,16.76 3.99,21.01 8.49,22.51 C9.05,22.61 9.25,22.27 9.25,21.97 C9.25,21.7 9.24,20.81 9.23,19.87 C6.08,20.55 5.41,18.53 5.41,18.53 C4.9,17.23 4.16,16.88 4.16,16.88 C3.14,16.18 4.24,16.19 4.24,16.19 C5.37,16.27 5.97,17.35 5.97,17.35 C6.97,19.07 8.6,18.57 9.24,18.28 C9.34,17.55 9.63,17.05 9.95,16.77 C7.44,16.48 4.8,15.51 4.8,11.2 C4.8,9.97 5.24,8.96 5.96,8.17 C5.84,7.88 5.46,6.7 6.07,5.17 C6.07,5.17 7.02,4.87 9.18,6.33 C10.08,6.08 11.05,5.95 12,5.95 C12.95,5.95 13.92,6.08 14.82,6.33 C16.98,4.87 17.93,5.17 17.93,5.17 C18.54,6.7 18.16,7.88 18.04,8.17 C18.76,8.96 19.2,9.97 19.2,11.2 C19.2,15.52 16.55,16.47 14.03,16.76 C14.44,17.11 14.8,17.8 14.8,18.86 C14.8,20.38 14.79,21.6 14.79,21.97 C14.79,22.27 14.99,22.62 15.56,22.51 C20.06,21.01 23.25,16.76 23.25,11.75 C23.25,5.48 18.27,0.5 12,0.5 Z",
        ["chart"] = "M3,19 L3,4 M3,19 L21,19 M6,15 L10,11 L14,13 L20,6",
    };
    internal static readonly Dictionary<string, Segment[]> Parsed = Paths.ToDictionary(pair => pair.Key, pair => Parse(pair.Value));
    private static Segment[] Parse(string path)
    {
        var tokens = Regex.Matches(path, @"[MLCZ]|-?\d+(?:\.\d+)?").Select(match => match.Value).ToArray();
        var segments = new List<Segment>(); var index = 0;
        while (index < tokens.Length)
        {
            var command = tokens[index++][0]; var length = command == 'C' ? 6 : command == 'Z' ? 0 : 2;
            var numbers = new double[length];
            for (var i = 0; i < length; i++) numbers[i] = double.Parse(tokens[index++], CultureInfo.InvariantCulture);
            segments.Add(new(command, numbers));
        }
        return segments.ToArray();
    }
    internal sealed record Segment(char Command, double[] Points);
}
