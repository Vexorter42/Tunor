using Tunor.Services;

// This task has no triggers and cannot run. It is uniquely named and removed.
var name = "Tunor-Battery-Test-" + Guid.NewGuid().ToString("N");
dynamic scheduler = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!)!;
scheduler.Connect();
dynamic folder = scheduler.GetFolder("\\");
dynamic definition = scheduler.NewTask(0);
var user = System.Security.Principal.WindowsIdentity.GetCurrent().Name;
definition.Principal.UserId = user;
definition.Principal.LogonType = 3;
definition.Principal.RunLevel = 0;
definition.Settings.DisallowStartIfOnBatteries = true;
definition.Settings.StopIfGoingOnBatteries = true;
dynamic action = definition.Actions.Create(0);
action.Path = Path.Combine(Environment.SystemDirectory, "cmd.exe");
action.Arguments = "/c exit 0";
var created = false;
try
{
    dynamic task = folder.RegisterTaskDefinition(name, definition, 2, user, null, 3, null);
    created = true;
    string acl = task.GetSecurityDescriptor(7);
    var result = TaskService.ConfigureBattery(name);
    if (!result.ok) throw new Exception(result.output);
    task = folder.GetTask(name);
    dynamic updated = task.Definition;
    if ((bool)updated.Settings.DisallowStartIfOnBatteries || (bool)updated.Settings.StopIfGoingOnBatteries
        || (int)updated.Principal.LogonType != 3 || (int)updated.Actions.Count != 1 || (int)updated.Triggers.Count != 0
        || (string)updated.Actions.Item(1).Path != (string)action.Path
        || (string)updated.Actions.Item(1).Arguments != "/c exit 0" || (string)task.GetSecurityDescriptor(7) != acl)
        throw new Exception("Battery repair failed or changed unrelated task properties.");
    Console.WriteLine("battery_scheduler=pass power_settings=true action_principal_acl_preserved=true no_trigger=true");
}
finally { if (created) folder.DeleteTask(name, 0); }

namespace Tunor.Services
{
    internal static class Paths { internal static string UiExe => "unused"; }
    internal static class ProcessService { internal static void Note(string message, bool error) { } }
}
