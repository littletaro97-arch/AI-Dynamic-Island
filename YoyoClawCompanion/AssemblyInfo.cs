using System.Windows;
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("ActivityChecks")]
[assembly: InternalsVisibleTo("PerformanceChecks")]
[assembly: InternalsVisibleTo("WorkBuddyCompletionChecks")]
[assembly: InternalsVisibleTo("DisplayNotificationChecks")]
[assembly: InternalsVisibleTo("SettingsCardChecks")]

[assembly:ThemeInfo(
    ResourceDictionaryLocation.None,            //where theme specific resource dictionaries are located
                                                //(used if a resource is not found in the page,
                                                // or application resource dictionaries)
    ResourceDictionaryLocation.SourceAssembly   //where the generic resource dictionary is located
                                                //(used if a resource is not found in the page,
                                                // app, or any theme specific resource dictionaries)
)]

[assembly: InternalsVisibleTo("SettingsInteractionChecks")]
[assembly: InternalsVisibleTo("RenderingChecks")]
[assembly: InternalsVisibleTo("NativeSettingsChecks")]
[assembly: InternalsVisibleTo("SettingsChecks")]
