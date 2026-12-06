using System.Diagnostics;
using System.Threading.Tasks;

namespace Tunor.Services;

public static class TaskService
{
    public const string TaskName = "Tunor";
    // Task names used by previous versions — cleaned up on (re)install.
    public static readonly string[] LegacyTaskNames = { "Nyx", "SSnet-UI", "SSnet" };
    public const string AutostartArg = "--autostart";

    // Keep an existing task's action, triggers, principal and ACL. Only the two
    // power conditions change; never replace a task needing stored credentials.
    internal static (bool ok, string output) ConfigureBattery(string name)
    {
        try
        {
            dynamic service = System.Activator.CreateInstance(System.Type.GetTypeFromProgID("Schedule.Service")!)!;
            service.Connect();
            dynamic folder = service.GetFolder("\\");
            dynamic task = folder.GetTask(name);
            dynamic definition = task.Definition;
            dynamic settings = definition.Settings;
            if (!(bool)settings.DisallowStartIfOnBatteries && !(bool)settings.StopIfGoingOnBatteries)
                return (true, "ok");
            dynamic principal = definition.Principal;
            if ((int)principal.LogonType != 3 || string.IsNullOrWhiteSpace((string)principal.UserId))
                return (false, "Не удалось безопасно изменить условия питания задачи: неподдерживаемый тип учётной записи.");
            string security = task.GetSecurityDescriptor(7);
            settings.DisallowStartIfOnBatteries = false;
            settings.StopIfGoingOnBatteries = false;
            folder.RegisterTaskDefinition(name, definition, 36, principal.UserId, null, 3, security);
            return (true, "ok");
        }
        catch (System.Exception ex) { return (false, "Не удалось настроить запуск от батареи: " + ex.Message); }
    }

    public static Task RepairBatteryAsync() => Task.Run(() =>
    {
        if (!IsInstalled()) return;
        var result = ConfigureBattery(TaskName);
        if (!result.ok) ProcessService.Note(result.output, true);
    });

    public static bool IsInstalled() => QueryExists(TaskName);

    /// <summary>
    /// Carries autostart across a rename. A task made under the old name still points at
    /// the old executable, which this version's installer removes — so autostart would
    /// quietly stop working, and the switch in the app would show it as off. Re-creates
    /// it under the current name, pointing at this build.
    /// </summary>
    public static async Task MigrateLegacyAsync()
    {
        try
        {
            if (IsInstalled()) return;
            if (!System.Array.Exists(LegacyTaskNames, QueryExists)) return;

            var (ok, output) = await InstallAsync();
            ProcessService.Note(ok
                ? "автозапуск перенесён на новое имя программы"
                : "не удалось перенести автозапуск: " + output, !ok);
        }
        catch { /* autostart is a convenience; never let it break startup */ }
    }

    private static bool QueryExists(string name)
    {
        var (ok, _) = RunSchtasks("/query", "/tn", name);
        return ok;
    }

    public static Task<(bool ok, string output)> InstallAsync() => Task.Run<(bool, string)>(() =>
    {
        try
        {
            foreach (var legacy in LegacyTaskNames)
                if (QueryExists(legacy)) RunSchtasks("/delete", "/tn", legacy, "/f");

            var exe = Paths.UiExe;
            if (string.IsNullOrEmpty(exe))
                return (false, "Не удалось определить путь к Tunor.exe");

            var trValue = $"\"{exe}\" {AutostartArg}";
            var created = RunSchtasks("/create", "/tn", TaskName, "/tr", trValue,
                "/sc", "onlogon", "/rl", "highest", "/f");
            return created.ok ? ConfigureBattery(TaskName) : created;
        }
        catch (System.Exception ex)
        {
            return (false, ex.Message);
        }
    });

    public static Task<(bool ok, string output)> DeleteAsync() => Task.Run<(bool, string)>(() =>
    {
        try
        {
            var (ok, out1) = RunSchtasks("/delete", "/tn", TaskName, "/f");
            foreach (var legacy in LegacyTaskNames)
                if (QueryExists(legacy)) RunSchtasks("/delete", "/tn", legacy, "/f");
            return (ok, out1);
        }
        catch (System.Exception ex)
        {
            return (false, ex.Message);
        }
    });

    private static (bool ok, string output) RunSchtasks(params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "schtasks.exe",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = OemEncoding,
                StandardErrorEncoding = OemEncoding,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);

            using var p = Process.Start(psi);
            if (p == null) return (false, "failed to start schtasks.exe");
            var stdout = p.StandardOutput.ReadToEnd();
            var stderr = p.StandardError.ReadToEnd();
            p.WaitForExit(5000);
            var msg = (stderr + "\n" + stdout).Trim();
            return (p.ExitCode == 0, msg);
        }
        catch (System.Exception ex)
        {
            return (false, ex.Message);
        }
    }

    private static readonly System.Text.Encoding OemEncoding = ResolveOemEncoding();

    private static System.Text.Encoding ResolveOemEncoding()
    {
        try
        {
            System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
            var cp = System.Globalization.CultureInfo.CurrentCulture.TextInfo.OEMCodePage;
            return System.Text.Encoding.GetEncoding(cp);
        }
        catch { return System.Text.Encoding.UTF8; }
    }
}
