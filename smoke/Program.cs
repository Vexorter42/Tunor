using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Tunor.Desktop;
using Tunor.Desktop.Services;
using Tunor.Services;
using Tunor.Desktop.Views;

namespace Tunor.Smoke;

/// <summary>
/// Opens every page, with no screen, and says which ones threw.
///
/// A page is built, shown inside a window so it attaches to a visual tree, and laid out
/// — attaching is the moment most of these faults appear, because that is when styles
/// resolve and the AttachedToVisualTree handlers run.
/// </summary>
internal static class Program
{
    private static readonly (string Name, Func<Control> Make)[] Pages =
    {
        ("Главная", () => new HomeView()),
        ("Настройки", () => new SettingsView()),
        ("Правила", () => new RulesView()),
        ("Конфиги", () => new ConfigsView()),
        ("Туннели", () => new TunnelsView()),
        ("Приложения", () => new AppsView()),
        ("Соединения", () => new ConnectionsView()),
        ("Логи", () => new LogsView()),
        ("Автозапуск", () => new AutostartView()),
    };

    private static readonly (string Name, Func<Control> Make)[] Dialogs =
    {
        ("Окно: группа правил", () => new GroupWindow()),
        ("Окно: запущенные программы", () => new ProcessPickerWindow()),
        ("Окно: свой VPN", () => new AddVpnWindow()),
        ("Окно: подтверждение", () => new ConfirmWindow("Заголовок", "Текст")),
        ("Окно: каталог списков", () => { Catalog.FetchRemote = () => throw new InvalidOperationException("в проверке без сети"); return new CatalogWindow(); }),
        ("Окно: точка WARP", () => new WarpEndpointWindow()),
        ("Окно: пароль к копии", () => PasswordWindow.ForSaving()),
        ("Окно: пароль к копии (открытие)", () => PasswordWindow.ForOpening("Пароль не подошёл")),
        ("Окно: обучение", () => new TutorialWindow(false)),
        ("Окно: что нового", () => new WhatsNewWindow("2.2.0", WhatsNew.Format("Текст.\n\n---\n\n**Заголовок**\n\nАбзац."))),
    };

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--k-ui") return KUiCheck.Run(args[1]);
        var failures = new List<string>();

        AppBuilder.Configure<App>()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions())
            .AfterSetup(_ =>
            {
                foreach (var (name, make) in Pages) Check(name, () => Host(make()), failures);
                foreach (var (name, make) in Dialogs) Check(name, () => Show(make()), failures);
                Check("Главная: зелёный баннер «Обновиться»", Banner, failures);
                Check("Диалоги внутри окна: поверх приложения, ждут, закрываются, стопкой, без главного окна",
                      InWindowDialogs, failures);
                Check("Скачивание: сначала GitHub, потом зеркала, короткие таймауты, списки не ждут молчащую сеть",
                      FetchWays, failures);
                Check("Подмена после обновления: ждёт, просит завершиться, добивает — и только потом меняет файлы",
                      SwapScripts, failures);
                Check("Манифест: Intel и Apple Silicon читают каждый свою сборку, чужую и установщик Windows не получают",
                      ManifestParts, failures);
                Check("Журнал на диске: запись, перенос большого файла, хвост, очистка, фильтр для отчёта", LogFile, failures);
                Check("«Что нового»: только после обновления, заметки без разметки и без таблицы файлов, повтор при отсутствии сети",
                      WhatsNewChecks, failures);
                Check("Резервная копия: что входит, пароль, чужое остаётся своим, чужой файл не выйдет из папки",
                      BackupChecks, failures);
                Check("Проверка сайта: адрес, совет по результатам, настоящий запрос через SOCKS5 (рабочий, обрывающий, молчащий, отсутствующий)",
                      () => Task.Run(RouteChecks).GetAwaiter().GetResult(), failures);
                Check("Точка WARP: чтение и замена Endpoint, только верные адреса, переключение с перезапуском и проверкой",
                      () => Task.Run(WarpEndpointChecks).GetAwaiter().GetResult(), failures);
                Check("Защита TUN: прямой маршрут по умолчанию предупреждает до запуска",
                      RouteSafetyChecks, failures);
                Check("Здоровье туннелей: два промаха подряд, возврат с перерывом, общий отчёт, история, очистка",
                      () => Task.Run(HealthChecks).GetAwaiter().GetResult(), failures);
                Check("Каталог списков: только годные записи, встроенный, свежий и сохранённый, добавление без повторов",
                      () => Task.Run(CatalogChecks).GetAwaiter().GetResult(), failures);
                Check("zapret и TUN: узнаём по имени процесса, виноваты только правящие пакеты, подсказка — при TUN, в Windows и пока не скрыта",
                      DpiToolsChecks, failures);
                Check("Пинг серверов подписки: адрес из ссылки, середина трёх замеров, не ответившие, один поиск имени, не больше восьми разом, остановка, порядок",
                      () => Task.Run(NodePingChecks).GetAwaiter().GetResult(), failures);
                Check("Обучение: курс для каждой системы, сцены считаются верно, пропустить нельзя, экзамен перемешан и пересдаётся, кому обязательно",
                      TutorialChecks, failures);
            })
            .SetupWithoutStarting();

        // TUNOR_SMOKE_ONLY=service runs just the link to the privileged service. The rest
        // changes things on this machine — autostart is switched on and back off — which
        // is the wrong thing to do to a Mac only to look at one connection.
        var which = Environment.GetEnvironmentVariable("TUNOR_SMOKE_ONLY");
        var only = which == "service";
        if (which != "screens")
        {
            if (!only)
            {
                Programs();
                Swap(failures);
                Autostart(failures);
            }
            ServiceLink(failures);
            Credentials(failures);
            UpdateWatch(failures);
            Live();
            if (!only) ConfigCheck(failures);
        }

        Console.WriteLine();
        if (failures.Count == 0)
        {
            Console.WriteLine($"все {Pages.Length + Dialogs.Length} экранов открылись");
            return 0;
        }
        Console.WriteLine($"не открылось: {failures.Count}");
        foreach (var f in failures) Console.WriteLine("  " + f);
        return 1;
    }

    /// <summary>
    /// What the "выбрать запущенную" list would show. Printed rather than asserted: the
    /// names are read off this machine, and whether they are the right ones is a thing
    /// to look at, not a thing to compare against a constant.
    /// </summary>
    private static void Programs()
    {
        try
        {
            var all = ProcessList.CollectAsync().GetAwaiter().GetResult();
            var apps = all.Where(e => e.IsApp).ToList();
            Console.WriteLine();
            Console.WriteLine($"программ видно: {apps.Count} своих из {all.Count} всего");
            foreach (var e in apps.Take(8))
                Console.WriteLine($"    {e.Title}  [{string.Join(", ", e.Names.Take(3))}"
                                  + (e.Names.Count > 3 ? ", …]" : "]"));
        }
        catch (Exception ex) { Console.WriteLine("список программ не собрался: " + ex.Message); }
    }

    /// <summary>
    /// The bundle swap, against a bundle made for the purpose. This is the one step of
    /// updating that cannot be undone by trying again — it moves the running app out of
    /// the way — so the script is run here against a throwaway copy, with a pid that has
    /// already exited, and the result checked.
    /// </summary>
    private static void Swap(List<string> failures)
    {
        if (OperatingSystem.IsLinux()) { SwapFile(failures); return; }
        if (!OperatingSystem.IsMacOS()) return;
        Console.WriteLine();

        var root = Path.Combine(Path.GetTempPath(), "tunor-swap-check");
        try
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
            var oldApp = Path.Combine(root, "Old", "Tunor.app");
            var newApp = Path.Combine(root, "New", "Tunor.app");
            Directory.CreateDirectory(Path.Combine(oldApp, "Contents", "MacOS"));
            Directory.CreateDirectory(Path.Combine(newApp, "Contents", "MacOS"));
            File.WriteAllText(Path.Combine(oldApp, "Contents", "MacOS", "mark"), "старая");
            File.WriteAllText(Path.Combine(newApp, "Contents", "MacOS", "mark"), "новая");

            var make = typeof(UpdateService).GetMethod("SwapScript",
                BindingFlags.NonPublic | BindingFlags.Static);
            if (make == null) { Console.WriteLine("  ✗ подмена: SwapScript не найден"); failures.Add("SwapScript не найден"); return; }

            // A pid that has certainly exited, so the script does not wait for anything.
            var text = (string)make.Invoke(null, new object[] { 999999, newApp, oldApp, 30, 10 })!;
            var script = Path.Combine(root, "swap.sh");
            File.WriteAllText(script, text);

            var p = Process.Start(new ProcessStartInfo("/bin/bash", $"\"{script}\"")
            { RedirectStandardError = true, RedirectStandardOutput = true })!;
            p.WaitForExit(60_000);

            var mark = Path.Combine(oldApp, "Contents", "MacOS", "mark");
            var landed = File.Exists(mark) ? File.ReadAllText(mark) : "ничего";
            if (landed == "новая" && !Directory.Exists(oldApp + ".old"))
                Console.WriteLine("  ✓ подмена бандла: новая версия встала на место старой");
            else
            {
                Console.WriteLine($"  ✗ подмена бандла: на месте оказалась {landed}");
                failures.Add("подмена бандла: на месте " + landed);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine("  ✗ подмена бандла: " + ex.Message);
            failures.Add("подмена бандла — " + ex.Message);
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }

    /// <summary>
    /// What the app sees of a running engine, through its own services: the state the
    /// buttons act on, and the connection list the page draws. Printed, because the
    /// answer depends on what is running right now.
    ///
    /// Run on a pool thread on purpose. Waiting on these from the thread that set up
    /// Avalonia deadlocks: their continuations go back to the dispatcher, and the
    /// dispatcher is not running — there is no app loop here.
    /// </summary>
    /// <summary>
    /// The Linux swap: one file, because an AppImage is the whole program in one. Same
    /// reasoning as the macOS check above — this is the step that cannot be retried, so
    /// it is run here against a file nobody minds losing.
    /// </summary>
    private static void SwapFile(List<string> failures)
    {
        Console.WriteLine();
        var root = Path.Combine(Path.GetTempPath(), "tunor-swap-check");
        try
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
            Directory.CreateDirectory(root);
            var target = Path.Combine(root, "Tunor.AppImage");
            var fresh = Path.Combine(root, "downloaded.AppImage");
            File.WriteAllText(target, "старая");
            File.WriteAllText(fresh, "новая");

            var make = typeof(UpdateService).GetMethod("SwapFileScript",
                BindingFlags.NonPublic | BindingFlags.Static);
            if (make == null)
            {
                Console.WriteLine("  ✗ подмена файла: SwapFileScript не найден");
                failures.Add("SwapFileScript не найден");
                return;
            }

            var text = (string)make.Invoke(null, new object[] { 999999, fresh, target, 30, 10 })!;
            var script = Path.Combine(root, "swap.sh");
            File.WriteAllText(script, text);

            var p = Process.Start(new ProcessStartInfo("/bin/sh", $"\"{script}\"")
            { RedirectStandardError = true, RedirectStandardOutput = true })!;
            p.WaitForExit(60_000);

            var landed = File.Exists(target) ? File.ReadAllText(target).Trim() : "ничего";
            var tidy = !File.Exists(target + ".old");
            if (landed == "новая" && tidy)
                Console.WriteLine("  ✓ подмена файла: новая версия встала на место старой");
            else
            {
                Console.WriteLine($"  ✗ подмена файла: на месте оказалась {landed}"
                                  + (tidy ? "" : ", и остался .old"));
                failures.Add("подмена файла: на месте " + landed);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine("  ✗ подмена файла: " + ex.Message);
            failures.Add("подмена файла — " + ex.Message);
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }

    /// <summary>
    /// Autostart, switched on and off again. Only where it can be asked back: systemd
    /// and launchd both answer whether a unit is enabled, and a file written without
    /// anyone being told about it looks exactly like one that works.
    /// </summary>
    private static void Autostart(List<string> failures)
    {
        if (!AutostartService.Supported) return;
        Console.WriteLine();
        var was = AutostartService.Enabled;
        try
        {
            var (ok, msg) = AutostartService.Enable();
            Console.WriteLine($"    включаю:  {(ok ? "получилось" : "не вышло — " + msg)}");
            Console.WriteLine($"    записано: {AutostartService.Enabled}");

            if (OperatingSystem.IsLinux())
                Console.WriteLine("    systemd говорит: " + Ask("systemctl", "--user is-enabled tunor.service"));

            if (ok && !AutostartService.Enabled)
            {
                Console.WriteLine("  ✗ автозапуск: сказал, что включил, а файла нет");
                failures.Add("автозапуск включился только на словах");
            }
            else Console.WriteLine("  ✓ автозапуск: включается и виден системе");
        }
        catch (Exception ex)
        {
            Console.WriteLine("  ✗ автозапуск: " + ex.Message);
            failures.Add("автозапуск — " + ex.Message);
        }
        finally
        {
            // Left as it was found: this is somebody's machine.
            if (!was) try { AutostartService.Disable(); } catch { }
        }
    }

    /// <summary>One line of output from a command, or why there was none.</summary>
    private static string Ask(string file, string args)
    {
        try
        {
            var p = Process.Start(new ProcessStartInfo(file, args)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            });
            if (p == null) return "не запустилось";
            var outp = p.StandardOutput.ReadToEnd().Trim();
            var err = p.StandardError.ReadToEnd().Trim();
            p.WaitForExit(10_000);
            return outp.Length > 0 ? outp : err.Length > 0 ? err : "(пусто)";
        }
        catch (Exception ex) { return ex.Message; }
    }

    /// <summary>
    /// The certificate and key pairing makes, and the PFX that 1.x stored: each must come
    /// back out of the new reader as exactly what went in. A certificate that parses but
    /// carries somebody else's key would be accepted by nothing and explain nothing.
    /// </summary>
    private static void Credentials(List<string> failures)
    {
        Console.WriteLine();

        void Verify(string what, MutualTls.Identity? found, byte[] cert, byte[] modulus)
        {
            var key = found?.Key as Org.BouncyCastle.Crypto.Parameters.RsaKeyParameters;
            var sameCert = found != null && found.Certificate.GetEncoded().SequenceEqual(cert);
            var sameKey = key != null && key.Modulus.ToByteArrayUnsigned().SequenceEqual(modulus);
            if (sameCert && sameKey)
                Console.WriteLine($"  ✓ {what}: сертификат и ключ вернулись теми же");
            else
            {
                Console.WriteLine($"  ✗ {what}: сертификат {(sameCert ? "тот" : "НЕ тот")}, ключ {(sameKey ? "тот" : "НЕ тот")}");
                failures.Add($"{what}: не то, что записали");
            }
        }

        var file = Path.Combine(Path.GetTempPath(), "tunor-smoke-" + Guid.NewGuid().ToString("N") + ".pem");
        try
        {
            // What pairing makes now: a certificate as bytes, a key as text, never together.
            var (der, keyPem) = ServiceClient.MakeCertificate();
            using var key = System.Security.Cryptography.RSA.Create();
            key.ImportFromPem(keyPem);
            File.WriteAllText(file,
                System.Security.Cryptography.PemEncoding.WriteString("CERTIFICATE", der) + "\n" + keyPem + "\n");
            Verify("сопряжение: новая пара", MutualTls.ReadPem(file), der, key.ExportParameters(false).Modulus!);

            // What 1.x stored, made the way it made it.
            using var rsa = System.Security.Cryptography.RSA.Create(2048);
            var request = new System.Security.Cryptography.X509Certificates.CertificateRequest(
                "CN=Tunor", rsa, System.Security.Cryptography.HashAlgorithmName.SHA256,
                System.Security.Cryptography.RSASignaturePadding.Pkcs1);
            using var old = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
            var pfx = old.Export(System.Security.Cryptography.X509Certificates.X509ContentType.Pfx);
            var read = MutualTls.ReadPfx(pfx);
            Verify("старый PFX из 1.x", read, old.RawData, rsa.ExportParameters(false).Modulus!);

            // And what the migration writes from it must be readable again.
            if (read != null)
            {
                File.WriteAllText(file, read.ToPem());
                Verify("старый PFX, переписанный как PEM", MutualTls.ReadPem(file), old.RawData, rsa.ExportParameters(false).Modulus!);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine("  ✗ ключи: " + ex.Message);
            failures.Add("ключи — " + ex.Message);
        }
        finally { try { File.Delete(file); } catch { } }
    }

    private static UpdateInfo Fake(string latest) => new()
    {
        Available = true, Latest = latest, Current = "2.0.4", Kind = UpdateKind.Patch,
        Notes = "Исправления.\nВторая строка, которую баннер не показывает.",
    };

    /// <summary>
    /// The Home page with an update on offer: the banner is there, says which version, and
    /// its button is the accent one; and with nothing on offer it is gone again.
    /// </summary>
    /// <summary>
    /// What a dialog inside the window promises, on a stand-in for the main window: it opens
    /// over the app and switches it off; ShowDialog waits until it is closed; Esc closes it;
    /// a second dialog goes on top of the first and the app stays off until both are gone;
    /// and with the window hidden it opens in a window of its own instead of nowhere.
    /// </summary>
    private static void InWindowDialogs()
    {
        var page = new Button { Content = "страница" };
        var root = new Grid();
        root.Children.Add(page);
        var layers = new Grid();
        root.Children.Add(layers);
        var w = new Window { Width = 900, Height = 600, Content = root };
        w.Show();
        DialogHost.Attach(w, root, layers);
        Dispatcher.UIThread.RunJobs();

        void Jobs() => Dispatcher.UIThread.RunJobs();
        void Esc() => layers.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });

        // opens over the app, waits, closes
        var one = new ConfirmWindow("Удалить?", "Точно?");
        var t1 = one.ShowDialog(w);
        Jobs();
        if (layers.Children.Count != 1) throw new Exception("диалога нет на слое окна");
        if (!DialogHost.IsOpen) throw new Exception("IsOpen говорит, что диалога нет");
        if (page.IsHitTestVisible) throw new Exception("страница позади продолжает принимать мышь");
        if (t1.IsCompleted) throw new Exception("ShowDialog вернулся, не дождавшись закрытия");
        one.Close();
        Jobs();
        if (!t1.IsCompleted) throw new Exception("после Close() ShowDialog не завершился");
        if (!page.IsHitTestVisible || layers.Children.Count != 0 || DialogHost.IsOpen)
            throw new Exception("после закрытия страница не включилась или слой не опустел");

        // Esc closes it, and a confirmation closed that way is not a yes
        var two = new ConfirmWindow("Удалить?", "Точно?");
        var t2 = two.ShowDialog(w);
        Jobs();
        Esc();
        Jobs();
        if (!t2.IsCompleted) throw new Exception("Esc не закрыл диалог");
        if (two.Confirmed) throw new Exception("закрытие по Esc сошло за «да»");

        // stacked: the app stays off until both are gone
        var lower = new ConfirmWindow("Первый", "…");
        var tl = lower.ShowDialog(w);
        var upper = new ConfirmWindow("Второй", "…");
        var tu = upper.ShowDialog(w);
        Jobs();
        if (layers.Children.Count != 2) throw new Exception("два диалога — должно быть два слоя");
        upper.Close();
        Jobs();
        if (!tu.IsCompleted || tl.IsCompleted) throw new Exception("закрылся не тот диалог");
        if (page.IsHitTestVisible) throw new Exception("страница включилась, пока нижний диалог ещё открыт");
        lower.Close();
        Jobs();
        if (!tl.IsCompleted || !page.IsHitTestVisible) throw new Exception("после обоих страница не включилась");

        // with the window hidden there is nothing to draw on: a window of its own
        w.Hide();
        var three = new ConfirmWindow("Скрыто", "в трее");
        var t3 = three.ShowDialog(w);
        Jobs();
        if (layers.Children.Count != 0) throw new Exception("окно скрыто, а диалог попал на его слой");
        if (t3.IsCompleted) throw new Exception("отдельное окно закрылось само");
        three.Close();
        Jobs();
        if (!t3.IsCompleted) throw new Exception("отдельное окно не закрылось по Close()");

        w.Close();
    }

    private static void Banner()
    {
        try
        {
            UpdateWatcher.Set(Fake("9.9.9"));
            var view = new HomeView();
            var w = new Window { Width = 1100, Height = 760, Content = view };
            w.Show();
            w.Measure(new Size(1100, 760));
            w.Arrange(new Rect(0, 0, 1100, 760));
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();

            var banner = view.FindControl<Border>("UpdateBanner")!;
            var title = view.FindControl<TextBlock>("UpdateBannerTitle")!;
            var text = view.FindControl<TextBlock>("UpdateBannerText")!;
            var button = view.FindControl<Button>("BtnUpdateNow")!;
            if (!banner.IsVisible) throw new Exception("обновление найдено, а баннера нет");
            if (title.Text?.Contains("9.9.9") != true) throw new Exception("в баннере не та версия: " + title.Text);
            if (text.Text?.Contains("Вторая") == true) throw new Exception("в баннер попали все строки описания, а нужна первая");
            if (!button.Classes.Contains("primary")) throw new Exception("кнопка не зелёная (нет класса primary)");

            UpdateWatcher.Set(null);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            if (banner.IsVisible) throw new Exception("обновлений нет, а баннер остался");
            w.Close();
        }
        finally { UpdateWatcher.Set(null); }
    }

    /// <summary>
    /// The background search, with the network replaced by a function and the hours by tens of
    /// milliseconds: it says "found" once and not on every repeat, keeps its answer through a
    /// failed check, clears it when the update is gone, and does not ask while the switch is off.
    /// </summary>
    private static void UpdateWatch(List<string> failures)
    {
        Console.WriteLine();
        var saved = (UpdateWatcher.Source, UpdateWatcher.Enabled, UpdateWatcher.FirstDelay,
                     UpdateWatcher.Every, UpdateWatcher.AfterFailure);
        var calls = 0;
        var events = 0;
        var mode = "found";
        var on = true;
        void Count(object? s, EventArgs e) => System.Threading.Interlocked.Increment(ref events);

        bool Until(Func<bool> done, int ms = 4000)
        {
            var end = DateTime.UtcNow.AddMilliseconds(ms);
            while (DateTime.UtcNow < end && !done()) System.Threading.Thread.Sleep(10);
            return done();
        }

        string? problem = null;
        try
        {
            UpdateWatcher.Changed += Count;
            UpdateWatcher.Source = () =>
            {
                System.Threading.Interlocked.Increment(ref calls);
                return Task.FromResult(mode switch
                {
                    "found" => Fake("9.9.9"),
                    "gone" => new UpdateInfo { Available = false, Current = "2.0.4", Latest = "2.0.4" },
                    _ => new UpdateInfo { Error = "нет сети" },
                });
            };
            UpdateWatcher.Enabled = () => on;
            UpdateWatcher.FirstDelay = TimeSpan.FromMilliseconds(40);
            UpdateWatcher.Every = TimeSpan.FromMilliseconds(100);
            UpdateWatcher.AfterFailure = TimeSpan.FromMilliseconds(100);
            UpdateWatcher.Set(null);
            events = 0;

            UpdateWatcher.Start();
            if (!Until(() => UpdateWatcher.Available != null)) problem = "за четыре секунды обновление не нашлось";
            else if (UpdateWatcher.Available!.Latest != "9.9.9") problem = "нашлась не та версия";
            else
            {
                var seen = calls;
                System.Threading.Thread.Sleep(450);
                if (calls <= seen + 1) problem = "проверки не повторяются сами";
                else if (events != 1) problem = $"о той же находке сказано {events} раз, а нужен один";
            }

            if (problem == null)
            {
                mode = "error";
                System.Threading.Thread.Sleep(350);
                if (UpdateWatcher.Available?.Latest != "9.9.9") problem = "неудачная проверка стёрла найденное обновление";
                else if (events != 1) problem = "неудачная проверка подняла тревогу";
            }

            if (problem == null)
            {
                mode = "gone";
                if (!Until(() => UpdateWatcher.Available == null)) problem = "обновление вышло из списка, а баннер остался";
                // The banner goes first and the event is told a moment after it: waiting for the event too, or a loaded machine reads it too soon.
                else if (!Until(() => events >= 2, 1500) || events != 2) problem = $"событий {events}, а должно быть 2 (нашлось и исчезло)";
            }

            if (problem == null)
            {
                on = false;
                mode = "found";
                System.Threading.Thread.Sleep(200);      // a check already under way may land
                var frozen = calls;
                System.Threading.Thread.Sleep(450);
                if (calls != frozen) problem = "переключатель выключен, а проверки идут";
                else if (UpdateWatcher.Available != null) problem = "переключатель выключен, а обновление появилось";
            }
        }
        finally
        {
            UpdateWatcher.Stop();
            UpdateWatcher.Changed -= Count;
            (UpdateWatcher.Source, UpdateWatcher.Enabled, UpdateWatcher.FirstDelay,
             UpdateWatcher.Every, UpdateWatcher.AfterFailure) = saved;
            UpdateWatcher.Set(null);
        }

        if (problem == null)
            Console.WriteLine("  ✓ автопоиск обновлений: находит, не повторяется, переживает сбой, слушается переключателя");
        else
        {
            Console.WriteLine("  ✗ автопоиск обновлений: " + problem);
            failures.Add("автопоиск обновлений — " + problem);
        }
    }

    /// <summary>
    /// Stand-in for GitHub and for a mirror, on one local port. What a path ends in says how it
    /// behaves: "…direct404" is a 404 from GitHub only, "…mirrorhang" never answers from the mirror,
    /// "both…" does it from both, "…stall" starts a body from GitHub and stops, "…big" is 300 KB.
    /// </summary>
    private sealed class FakeGitHub : IDisposable
    {
        public const int BigSize = 300_000;
        private readonly System.Net.HttpListener _l = new();
        private readonly List<string> _order = new();

        public int Port { get; }

        public FakeGitHub()
        {
            var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            probe.Start();
            Port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            _l.Prefixes.Add($"http://127.0.0.1:{Port}/");
            _l.Start();
            _ = Task.Run(async () =>
            {
                while (_l.IsListening)
                {
                    System.Net.HttpListenerContext c;
                    try { c = await _l.GetContextAsync(); } catch { break; }
                    _ = Task.Run(() => Handle(c));
                }
            });
        }

        public string Direct(string name) => $"http://127.0.0.1:{Port}/direct/{name}";
        public string MirrorPrefix => $"http://127.0.0.1:{Port}/mirror/";
        public string[] Seen() { lock (_order) return _order.ToArray(); }
        public void Reset() { lock (_order) _order.Clear(); }

        private void Handle(System.Net.HttpListenerContext c)
        {
            var raw = c.Request.RawUrl ?? "";
            var mirror = raw.StartsWith("/mirror/");
            var me = mirror ? "mirror" : "direct";
            var name = raw[(raw.LastIndexOf('/') + 1)..];
            lock (_order) _order.Add(me);
            try
            {
                if (name.Contains("both404") || name.Contains(me + "404")) { c.Response.StatusCode = 404; c.Response.Close(); return; }
                if (name.Contains("bothhang") || name.Contains(me + "hang")) { Thread.Sleep(2500); c.Response.Abort(); return; }

                var payload = name.Contains("big")
                    ? Enumerable.Repeat((byte)(mirror ? 'M' : 'D'), BigSize).ToArray()
                    : System.Text.Encoding.UTF8.GetBytes((mirror ? "MIRROR:" : "DIRECT:") + name);
                c.Response.ContentLength64 = payload.Length;
                if (name.Contains("stall") && !mirror)
                {
                    c.Response.OutputStream.Write(payload, 0, payload.Length / 3);
                    c.Response.OutputStream.Flush();
                    Thread.Sleep(2500);
                    c.Response.Abort();
                    return;
                }
                c.Response.OutputStream.Write(payload, 0, payload.Length);
                c.Response.Close();
            }
            catch { try { c.Response.Abort(); } catch { } }
        }

        public void Dispose() { try { _l.Stop(); _l.Close(); } catch { } }
    }

    private sealed class LastValue : IProgress<double>
    {
        public double Last = -1;
        public void Report(double value) => Last = value;
    }

    private static T Run<T>(Func<Task<T>> f) => Task.Run(f).GetAwaiter().GetResult();
    private static void Run(Func<Task> f) => Task.Run(f).GetAwaiter().GetResult();

    /// <summary>
    /// Fetching from GitHub, and through a mirror when GitHub does not answer. This is what stood
    /// between a dead mirror and every update: the program went through one mirror and nothing else,
    /// and waited half a minute for it each time.
    /// </summary>
    private static void FetchWays()
    {
        var mirrors = GitHubFetch.BackupMirrors;
        var header = GitHubFetch.HeaderTimeout;
        var stall = GitHubFetch.StallTimeout;
        var files = new List<string>();
        using var gh = new FakeGitHub();
        try
        {
            GitHubFetch.BackupMirrors = Array.Empty<string>();
            // The first request of a process is slow — the HTTP stack starts, the code is compiled — and on a loaded
            // machine that is longer than the 300 ms the checks below allow an answer: one throwaway request first.
            Run(() => GitHubFetch.GetStringAsync(gh.Direct("warm-ok"), gh.MirrorPrefix));
            gh.Reset();
            GitHubFetch.HeaderTimeout = TimeSpan.FromMilliseconds(300);
            GitHubFetch.StallTimeout = TimeSpan.FromMilliseconds(300);
            GitHubFetch.Forget();

            string Get(string name, string? mirror = "") => Run(() => GitHubFetch.GetStringAsync(gh.Direct(name), mirror == "" ? gh.MirrorPrefix : mirror));
            void Expect(string what, string got, string want)
            {
                if (got != want) throw new Exception($"{what}: получено «{got}», нужно «{want}»");
            }
            void Order(string what, params string[] want)
            {
                var seen = gh.Seen();
                gh.Reset();
                if (!seen.SequenceEqual(want))
                    throw new Exception($"{what}: обращения {string.Join(",", seen)}, нужны {string.Join(",", want)}");
            }

            // GitHub answers: the mirror is not touched
            Expect("GitHub отвечает", Get("a-ok"), "DIRECT:a-ok");
            Order("GitHub отвечает", "direct");

            // GitHub says no: the mirror's turn
            Expect("GitHub вернул 404", Get("b-direct404"), "MIRROR:b-direct404");
            Order("GitHub вернул 404", "direct", "mirror");

            // what worked is tried first next time, so a blocked GitHub is waited for once
            Expect("после зеркала", Get("c-ok"), "MIRROR:c-ok");
            Order("после зеркала — идёт к зеркалу первым", "mirror");

            // and when the one that worked stops working, it goes back
            Expect("зеркало отказало", Get("d-mirror404"), "DIRECT:d-mirror404");
            Order("зеркало отказало", "mirror", "direct");
            Expect("после возврата", Get("e-ok"), "DIRECT:e-ok");
            Order("после возврата — GitHub первым", "direct");

            // GitHub never answers: not half a minute, the header timeout
            GitHubFetch.Forget();
            var t0 = DateTime.UtcNow;
            Expect("GitHub молчит", Get("f-directhang"), "MIRROR:f-directhang");
            var took = DateTime.UtcNow - t0;
            if (took > TimeSpan.FromSeconds(2)) throw new Exception($"ждали молчащий GitHub {took.TotalSeconds:0.0} с");
            gh.Reset();

            // nothing works: the message says where it was tried, and whether anyone answered at all
            GitHubFetch.Forget();
            try { Get("g-both404"); throw new Exception("все 404, а исключения нет"); }
            catch (GitHubFetch.FetchFailedException f)
            {
                if (!f.Message.Contains("GitHub") || !f.Message.Contains("зеркало")) throw new Exception("в сообщении не названы оба места: " + f.Message);
                if (f.Unreachable) throw new Exception("оба ответили «нет», а считается, что не отвечают");
            }
            try { Get("h-bothhang"); throw new Exception("все молчат, а исключения нет"); }
            catch (GitHubFetch.FetchFailedException f)
            {
                if (!f.Unreachable) throw new Exception("никто не ответил, а считается, что ответили");
            }
            gh.Reset();

            // an empty mirror is "no go-between": GitHub only, whatever else is configured
            GitHubFetch.BackupMirrors = new[] { gh.MirrorPrefix };
            GitHubFetch.Forget();
            try { Get("i-direct404", mirror: null); throw new Exception("зеркало пусто, а файл нашёлся"); }
            catch (GitHubFetch.FetchFailedException f)
            {
                if (f.Message.Contains("зеркало")) throw new Exception("при пустом зеркале ходили к зеркалу: " + f.Message);
            }
            Order("пустое зеркало", "direct");
            GitHubFetch.BackupMirrors = Array.Empty<string>();

            // the list of ways: the configured mirror once, however many times it is also a backup
            GitHubFetch.BackupMirrors = new[] { "https://a.example/", "https://B.example" };
            GitHubFetch.Forget();
            var ways = GitHubFetch.Ways("https://github.com/x/y", "https://a.example");
            if (ways.Count != 3 || ways[0].Name != "GitHub" || ways[1].Url != "https://a.example/https://github.com/x/y")
                throw new Exception("порядок мест: " + string.Join(" | ", ways.Select(w => w.Url)));
            GitHubFetch.BackupMirrors = Array.Empty<string>();

            // a large file: to disk, with progress
            var path = Path.Combine(Path.GetTempPath(), "tunor-fetch-" + Guid.NewGuid().ToString("N") + ".bin");
            files.Add(path);
            GitHubFetch.Forget();
            var progress = new LastValue();
            Run(() => GitHubFetch.DownloadAsync(gh.Direct("j-big"), gh.MirrorPrefix, path, progress));
            var got = File.ReadAllBytes(path);
            if (got.Length != FakeGitHub.BigSize || !got.All(b => b == (byte)'D')) throw new Exception("скачанный файл не тот");
            if (progress.Last < 0.999) throw new Exception($"прогресс остановился на {progress.Last:0.00}");
            gh.Reset();

            // GitHub starts a body and stops: the half is thrown away, the mirror gives the whole
            Run(() => GitHubFetch.DownloadAsync(gh.Direct("k-stall-big"), gh.MirrorPrefix, path, null));
            got = File.ReadAllBytes(path);
            if (got.Length != FakeGitHub.BigSize || !got.All(b => b == (byte)'M'))
                throw new Exception($"после обрыва на полпути в файле {got.Length} байт, и это не целый файл от зеркала");
            gh.Reset();

            // rule lists: two in a row that nobody answers for, and the rest are skipped, not waited for
            var down = new List<RuleGroup>();
            for (var i = 0; i < 5; i++)
                down.Add(new RuleGroup { Tag = "warp-d" + i, Type = "remote", SourceUrl = gh.Direct($"list{i}-bothhang.srs") });
            GitHubFetch.Forget();
            t0 = DateTime.UtcNow;
            var r1 = Run(() => RulesetDownloader.DownloadAllAsync(down, gh.MirrorPrefix));
            took = DateTime.UtcNow - t0;
            if (r1.Count != 5 || r1.Any(r => r.Ok)) throw new Exception("списки при молчащей сети: результатов " + r1.Count);
            if (!r1.Skip(2).All(r => r.Message.StartsWith("пропущено"))) throw new Exception("после двух неудач подряд остальные не пропущены");
            if (took > TimeSpan.FromSeconds(4)) throw new Exception($"молчащую сеть ждали {took.TotalSeconds:0.0} с");
            gh.Reset();

            // …but lists that are simply gone do not stop the one that is there
            var mixed = new List<RuleGroup>();
            for (var i = 0; i < 4; i++)
                mixed.Add(new RuleGroup { Tag = "warp-m" + i, Type = "remote", SourceUrl = gh.Direct($"gone{i}-both404.srs") });
            mixed.Add(new RuleGroup { Tag = "warp-ok", Type = "remote", SourceUrl = gh.Direct("fetch-smoke-ok.srs") });
            GitHubFetch.Forget();
            var r2 = Run(() => RulesetDownloader.DownloadAllAsync(mixed, gh.MirrorPrefix));
            files.Add(Path.Combine(Paths.RulesetsDir, "fetch-smoke-ok.srs"));
            if (!r2[^1].Ok) throw new Exception("после четырёх отсутствующих списков живой не скачался: " + r2[^1].Message);
        }
        finally
        {
            GitHubFetch.BackupMirrors = mirrors;
            GitHubFetch.HeaderTimeout = header;
            GitHubFetch.StallTimeout = stall;
            GitHubFetch.Forget();
            foreach (var f in files) { try { File.Delete(f); } catch { } }
        }
    }

    /// <summary>
    /// The scripts that replace the program after an update must not wait for ever for a copy that
    /// is still running — that was a macOS update that downloaded, "closed", and came back as the old
    /// version until somebody quit it by hand. Here: they ask it to end and then make it; whether they
    /// do is run on a Mac against a stand-in (TUNOR_SMOKE_DUMP writes the scripts out for that).
    /// </summary>
    private static void SwapScripts()
    {
        var mac = UpdateService.SwapScript(424242, "/tmp/tunor-swaptest/stage/Tunor.app", "/tmp/tunor-swaptest/Old.app", 2, 2);
        var linux = UpdateService.SwapFileScript(424242, "/tmp/tunor-swaptest/new.AppImage", "/tmp/tunor-swaptest/old.AppImage", 2, 2);

        foreach (var (name, script) in new[] { ("macOS", mac), ("Linux", linux) })
        {
            if (!script.Contains("kill 424242")) throw new Exception(name + ": процесс не просят завершиться (TERM)");
            if (!script.Contains("kill -9 424242")) throw new Exception(name + ": упрямый процесс не добивают (KILL)");
            // the order matters: wait, then ask, then make, and only then touch the files
            var ask = script.IndexOf("kill 424242", StringComparison.Ordinal);
            var make = script.IndexOf("kill -9 424242", StringComparison.Ordinal);
            var touch = script.IndexOf("OLD=", StringComparison.Ordinal);
            if (!(ask < make && make < touch)) throw new Exception(name + ": порядок ожидания, TERM, KILL, подмены нарушен");
        }

        // the defaults: half a minute of grace and ten seconds after asking
        var defaults = UpdateService.SwapScript(1, "a", "b");
        if (!defaults.Contains("seq 1 60") || !defaults.Contains("seq 1 20"))
            throw new Exception("по умолчанию ждут не 30 + 10 секунд: " + defaults.Split('\n')[2]);

        var dump = Environment.GetEnvironmentVariable("TUNOR_SMOKE_DUMP");
        if (!string.IsNullOrEmpty(dump))
        {
            Directory.CreateDirectory(dump);
            File.WriteAllText(Path.Combine(dump, "swap-mac.sh"), mac + "\n");
            File.WriteAllText(Path.Combine(dump, "swap-linux.sh"), linux + "\n");
        }
    }

    /// <summary>
    /// The manifest, as each machine reads it. An Intel Mac gets its own build and not the one for
    /// Apple Silicon, and the other way round; with no part of its own a Mac is told so, and is not
    /// handed the Windows installer; a part may carry a version of its own, for a build that has not
    /// been made for the new release yet.
    /// </summary>
    private static void ManifestParts()
    {
        const string manifest = """
            { "version": "2.1.0", "url": "https://x/win.exe", "sha256": "WIN", "notes": "общие",
              "mac":     { "url": "https://x/mac-arm64.tgz",   "sha256": "ARM", "notes": "arm" },
              "mac-x64": { "url": "https://x/mac-x64.tgz",     "sha256": "X64", "notes": "x64" },
              "linux":   { "url": "https://x/linux.AppImage",  "sha256": "LIN" } }
            """;
        var cur = new Version(2, 0, 9);

        void Expect(string what, UpdateInfo i, string url, string sha)
        {
            if (!string.IsNullOrEmpty(i.Error)) throw new Exception($"{what}: ошибка «{i.Error}»");
            if (i.Url != url || i.Sha256 != sha) throw new Exception($"{what}: получено {i.Url} / {i.Sha256}, нужно {url} / {sha}");
            if (!i.Available || i.Latest != "2.1.0") throw new Exception($"{what}: версия {i.Latest}, доступна: {i.Available}");
        }

        // which part each processor reads
        if (UpdateService.MacSection(System.Runtime.InteropServices.Architecture.X64) != "mac-x64") throw new Exception("Intel читает не свою часть манифеста");
        if (UpdateService.MacSection(System.Runtime.InteropServices.Architecture.Arm64) != "mac") throw new Exception("Apple Silicon читает не свою часть манифеста");

        Expect("Windows", UpdateService.FromManifest(manifest, null, cur), "https://x/win.exe", "WIN");
        Expect("Apple Silicon", UpdateService.FromManifest(manifest, "mac", cur), "https://x/mac-arm64.tgz", "ARM");
        Expect("Intel", UpdateService.FromManifest(manifest, "mac-x64", cur), "https://x/mac-x64.tgz", "X64");
        Expect("Linux", UpdateService.FromManifest(manifest, "linux", cur), "https://x/linux.AppImage", "LIN");
        if (UpdateService.FromManifest(manifest, "mac-x64", cur).Notes != "x64") throw new Exception("у Intel не его заметки");

        // a release made before Intel builds: no part for them, and the answer says so
        const string before = """{ "version": "2.0.9", "url": "https://x/win.exe", "sha256": "W", "mac": { "url": "https://x/a.tgz", "sha256": "A" } }""";
        var none = UpdateService.FromManifest(before, "mac-x64", cur);
        if (string.IsNullOrEmpty(none.Error) || !none.Error.Contains("Intel")) throw new Exception("для Intel нет сборки, а об этом не сказано: «" + none.Error + "»");
        if (!string.IsNullOrEmpty(none.Url)) throw new Exception("Intel-маку вручена чужая ссылка: " + none.Url);
        if (!string.IsNullOrEmpty(UpdateService.FromManifest(before, "mac", cur).Error)) throw new Exception("Apple Silicon перестал находить свою сборку");

        // a part with a version of its own: not offered what it already is
        const string own = """{ "version": "2.1.0", "url": "https://x/w", "sha256": "W", "mac": { "version": "2.0.9", "url": "https://x/m", "sha256": "M" } }""";
        var same = UpdateService.FromManifest(own, "mac", cur);
        if (same.Available || same.Latest != "2.0.9") throw new Exception($"своя версия части не учтена: доступна {same.Available}, версия {same.Latest}");

        // a part without a link is not a build
        const string broken = """{ "version": "2.1.0", "url": "https://x/w", "mac-x64": { "sha256": "X" } }""";
        if (!UpdateService.FromManifest(broken, "mac-x64", cur).Error.Contains("Некорректный")) throw new Exception("часть без ссылки принята за сборку");
    }

    /// <summary>
    /// The log on disk: lines reach the file stamped and marked, a file that grows too big is rolled
    /// and the tail reads across the two, old days are removed and other files are not, the report gets
    /// only what does not say which sites were opened, and a disk that cannot be written to does not
    /// bring anything down.
    /// </summary>
    private static void LogFile()
    {
        var dir = Path.Combine(Path.GetTempPath(), "tunor-logtest-" + Guid.NewGuid().ToString("N"));
        var was = (AppLog.DirectoryOf, AppLog.MaxBytes);
        try
        {
            AppLog.DirectoryOf = () => dir;
            AppLog.MaxBytes = 4000;
            string Today() => Path.Combine(dir, $"tunor-{DateTime.Now:yyyy-MM-dd}.log");

            // written, stamped, marked
            AppLog.Write("[ui] первая строка");
            AppLog.Write("ERROR[0001] что-то сломалось", problem: true);
            AppLog.Flush();
            if (!File.Exists(Today())) throw new Exception("файл дня не появился: " + string.Join(",", Directory.Exists(dir) ? Directory.GetFiles(dir) : Array.Empty<string>()));
            var lines = File.ReadAllLines(Today());
            if (lines.Length < 2) throw new Exception("в файле строк: " + lines.Length);
            var first = lines.First(l => l.Contains("первая строка"));
            if (!System.Text.RegularExpressions.Regex.IsMatch(first, @"^\d{4}-\d\d-\d\d \d\d:\d\d:\d\d\.\d{3}       \[ui\] первая строка$"))
                throw new Exception("не такая метка времени: «" + first + "»");
            if (!lines.Any(l => l.Contains(" [err] ERROR[0001]"))) throw new Exception("ошибка не помечена");

            // a tail takes the last lines, in order
            for (var i = 1; i <= 10; i++) AppLog.Write("[ui] пронумерованная " + i);
            var tail = AppLog.Tail(3);
            if (tail.Length != 3 || !tail[0].EndsWith("пронумерованная 8") || !tail[2].EndsWith("пронумерованная 10"))
                throw new Exception("хвост: " + string.Join(" | ", tail.Select(l => l[^20..])));
            if (AppLog.Tail(2, l => l.Contains("ERROR")).Length != 1) throw new Exception("хвост с фильтром");

            // a file that is too big is rolled, and the tail reads over both
            for (var i = 1; i <= 34; i++) { AppLog.Write("[ui] много-много текста ради размера файла, строка " + i); AppLog.Flush(); }
            var rolled = Path.ChangeExtension(Today(), ".1.log");
            if (!File.Exists(rolled)) throw new Exception("большой файл не перенесён в .1.log");
            if (!File.Exists(Today())) throw new Exception("после переноса не начат новый файл");
            var across = AppLog.Tail(100);
            if (across.Length != 46 || !across[^1].EndsWith("строка 34")) throw new Exception("хвост через два файла: " + across.Length + " строк вместо 46");
            for (var i = 1; i < across.Length; i++)
                if (string.CompareOrdinal(across[i - 1][..23], across[i][..23]) > 0) throw new Exception("хвост не по порядку времени");

            // a day never takes more than two files, however much is said
            for (var i = 1; i <= 120; i++) { AppLog.Write("[ui] ещё и ещё текста, чтобы файл переполнялся не раз, строка " + i); AppLog.Flush(); }
            var daysFiles = Directory.GetFiles(dir, $"tunor-{DateTime.Now:yyyy-MM-dd}*").Length;
            if (daysFiles != 2) throw new Exception("файлов за день: " + daysFiles);

            // old days go, other files stay
            var old = Path.Combine(dir, "tunor-2020-01-01.log");
            File.WriteAllText(old, "старое");
            File.SetLastWriteTime(old, DateTime.Now.AddDays(-30));
            var other = Path.Combine(dir, "чужой-файл.txt");
            File.WriteAllText(other, "не журнал");
            File.SetLastWriteTime(other, DateTime.Now.AddDays(-30));
            AppLog.Prune(dir);
            if (File.Exists(old)) throw new Exception("старый день не удалён");
            if (!File.Exists(other) || !File.Exists(Today())) throw new Exception("удалено лишнее");

            // what may go into a report
            string Line(string mark, string body) => $"2026-10-25 12:00:00.000 {mark} {body}";
            var safe = new[]
            {
                Line("     ", "[ui] sing-box started"),
                Line("[err]", "ERROR[0017] [4036881739 15.1s] connection: open connection to 149.154.175.100:80: context deadline exceeded"),
                Line("     ", "WARN[0000] lxd: running elevated"),
                Line("     ", "DEBUG endpoint/wireguard[w]: peer(bmXO…fgyo) - sending handshake initiation"),
                Line("     ", "=== Tunor 2.2.0 запущен ==="),
            };
            var unsafeLines = new[]
            {
                Line("     ", "INFO[0001] [123456 1ms] inbound/mixed[proxy-in]: inbound connection to www.example.com:443"),
                Line("     ", "DEBUG[0002] router: match[3] domain_suffix=youtube.com => warp-out"),
                Line("     ", "INFO[0003] dns: exchanged www.example.com A"),
            };
            foreach (var l in safe) if (!AppLog.IsSafeForReport(l)) throw new Exception("для отчёта нужная строка отброшена: " + l[30..]);
            foreach (var l in unsafeLines) if (AppLog.IsSafeForReport(l)) throw new Exception("в отчёт попала строка с адресом сайта: " + l[30..]);

            // the level setting
            foreach (var (given, want) in new (string?, string)[] { ("debug", "debug"), (" DEBUG ", "debug"), ("Info", "info"), ("error", "error"), ("warn", "warn"), ("trace", "warn"), ("что-то", "warn"), (null, "warn") })
                if (AppSettings.NormalizeLevel(given) != want) throw new Exception($"уровень «{given}» → «{AppSettings.NormalizeLevel(given)}», нужно «{want}»");

            // a place that cannot be written to is not an error
            var blocker = Path.Combine(Path.GetTempPath(), "tunor-logtest-file-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(blocker, "это файл, а не папка");
            AppLog.DirectoryOf = () => Path.Combine(blocker, "logs");
            AppLog.Write("[ui] в никуда");
            AppLog.Flush();
            _ = AppLog.Tail(5);
            File.Delete(blocker);
        }
        finally
        {
            AppLog.Flush();
            (AppLog.DirectoryOf, AppLog.MaxBytes) = was;
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    // ------------------------------------------------------------------ the route checks

    private static (System.Net.Sockets.TcpListener Listener, int Port) Listen(Func<System.Net.Sockets.TcpClient, Task> serve)
    {
        var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        l.Start();
        _ = Task.Run(async () =>
        {
            while (true)
            {
                System.Net.Sockets.TcpClient c;
                try { c = await l.AcceptTcpClientAsync(); } catch { return; }
                _ = Task.Run(async () => { try { await serve(c); } catch { } finally { c.Dispose(); } });
            }
        });
        return (l, ((System.Net.IPEndPoint)l.LocalEndpoint).Port);
    }

    /// <summary>A site that answers every request with 403: reached, and not welcome — which still counts as reached.</summary>
    private static Task Forbidden(System.Net.Sockets.TcpClient c)
    {
        var s = c.GetStream();
        var buf = new byte[4096];
        var got = 0;
        while (got < buf.Length)
        {
            var n = s.Read(buf, got, buf.Length - got);
            if (n == 0) return Task.CompletedTask;
            got += n;
            if (System.Text.Encoding.ASCII.GetString(buf, 0, got).Contains("\r\n\r\n")) break;
        }
        s.Write(System.Text.Encoding.ASCII.GetBytes("HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"));
        return Task.CompletedTask;
    }

    /// <summary>A SOCKS5 proxy that takes whatever is asked of it to the local site.</summary>
    private static async Task Socks(System.Net.Sockets.TcpClient c, int sitePort)
    {
        var s = c.GetStream();
        var b = new byte[300];
        await s.ReadExactlyAsync(b, 0, 2);
        var methods = b[1];
        await s.ReadExactlyAsync(b, 0, methods);
        await s.WriteAsync(new byte[] { 5, 0 });
        await s.ReadExactlyAsync(b, 0, 4);
        var kind = b[3];
        if (kind == 1) await s.ReadExactlyAsync(b, 0, 4);
        else if (kind == 4) await s.ReadExactlyAsync(b, 0, 16);
        else { await s.ReadExactlyAsync(b, 0, 1); var len = b[0]; await s.ReadExactlyAsync(b, 0, len); }
        await s.ReadExactlyAsync(b, 0, 2);

        using var site = new System.Net.Sockets.TcpClient();
        await site.ConnectAsync(System.Net.IPAddress.Loopback, sitePort);
        await s.WriteAsync(new byte[] { 5, 0, 0, 1, 0, 0, 0, 0, 0, 0 });
        var up = site.GetStream();
        await Task.WhenAny(s.CopyToAsync(up), up.CopyToAsync(s));
    }

    /// <summary>
    /// "Does this site open, and through which way": what the address is made into, what the results come
    /// to in words, and the whole request through a real SOCKS5 proxy — one that works, one that drops the
    /// connection, one that says nothing, and one that is not there.
    /// </summary>
    private static void RouteChecks()
    {
        foreach (var (input, want) in new (string, string?)[]
                 { ("youtube.com", "https://youtube.com/"), ("  https://youtu.be/abc?x=1 ", "https://youtu.be/abc?x=1"),
                   ("http://127.0.0.1:8080", "http://127.0.0.1:8080/"), ("Discord.exe", null), ("", null), ("ftp://x.example", null) })
            if (RouteProbe.UrlOf(input) != want) throw new Exception($"UrlOf(«{input}») = «{RouteProbe.UrlOf(input)}», ожидалось «{want}»");

        // ---- the words
        SiteResult R(string name, bool ok, int status = 200) => new() { Name = name, Status = ok ? "ok" : "fail", HttpStatus = ok ? status : 0, Ms = 50, Note = ok ? "" : "нет ответа за 10 с" };
        SiteResult Skip(string name) => new() { Name = name, Status = "skip", Note = "не настроен" };
        foreach (var (name, routes, rule, must) in new (string, SiteResult[], string, string[])[]
        {
            ("всё открывается", new[] { R("Напрямую", true), R("WARP", true), R("geo", true) }, "", new[] { "всех путях" }),
            ("провайдер закрыл, WARP открывает", new[] { R("Напрямую", false), R("WARP", true) }, "", new[] { "Напрямую не открывается", "«WARP»" }),
            ("напрямую открывается, через WARP нет", new[] { R("Напрямую", true), R("WARP", false) }, "", new[] { "Через «WARP» не открывается", "точку выхода" }),
            ("не открывается нигде", new[] { R("Напрямую", false), R("WARP", false) }, "", new[] { "ни одним путём" }),
            ("правила шлют через WARP, а там закрыто", new[] { R("Напрямую", true), R("WARP", false) }, "через WARP", new[] { "Правила отправляют сайт «через WARP»", "Точка выхода WARP" }),
            ("правила шлют напрямую, а там закрыто", new[] { R("Напрямую", false), R("WARP", true) }, "напрямую", new[] { "Правила отправляют сайт «напрямую»", "«WARP» его открывает" }),
            ("403 тоже ответ", new[] { R("Напрямую", true, 403), R("WARP", true, 403) }, "через WARP", new[] { "всех путях" }),
            ("проверять нечем", new[] { Skip("WARP") }, "", new[] { "Нечем проверить" }),
            ("упавшие туннели названы", new[] { R("Напрямую", true), R("WARP", false), R("geo", false), R("VPN", true) }, "", new[] { "«WARP», «geo»" }),
        })
        {
            var said = RouteProbe.Advise(routes, rule);
            foreach (var piece in must)
                if (!said.Contains(piece)) throw new Exception($"{name}: в совете нет «{piece}»: {said}");
        }
        foreach (var (route, name, want) in new (string, string, bool)[]
                 { ("через WARP", "WARP", true), ("через WARP — geo не настроен", "WARP", true), ("напрямую — WARP не настроен", "Напрямую", true),
                   ("через geo", "WARP", false), ("напрямую", "WARP", false), ("", "WARP", false), ("через WARP", "Напрямую", false) })
            if (RouteProbe.RuleSends(route, name) != want) throw new Exception($"RuleSends(«{route}», «{name}») должно быть {want}");

        var slow = RouteProbe.Explain(new TaskCanceledException(), TimeSpan.FromSeconds(10));
        if (!slow.Contains("нет ответа за 10")) throw new Exception("таймаут: " + slow);
        if (!RouteProbe.Explain(new System.Net.Http.HttpRequestException("x", new System.IO.IOException("Connection reset by peer")), TimeSpan.Zero).Contains("блокировка"))
            throw new Exception("сброс соединения не назван блокировкой");
        if (!RouteProbe.Explain(new System.Net.Http.HttpRequestException("Connection refused"), TimeSpan.Zero).Contains("отказ"))
            throw new Exception("отказ в соединении не назван");

        // ---- the real request, through real proxies
        var site = Listen(Forbidden);
        var good = Listen(c => Socks(c, site.Port));
        var dropping = Listen(c => { c.Client.LingerState = new System.Net.Sockets.LingerOption(true, 0); c.Close(); return Task.CompletedTask; });
        var silent = Listen(async c => await Task.Delay(8000));
        int closed;
        { var t = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0); t.Start(); closed = ((System.Net.IPEndPoint)t.LocalEndpoint).Port; t.Stop(); }
        var url = $"http://tunor-test.invalid:{site.Port}/";   // a name, not an address: a request to a loopback address skips the proxy
        var door = ConnectionCheck.DoorSource;
        try
        {
            var ok = RouteProbe.FetchViaProxy(good.Port, url, TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            if (!ok.Ok || ok.Status != 403) throw new Exception($"через рабочий прокси: ok={ok.Ok}, статус {ok.Status}, {ok.Note}");

            var bad = RouteProbe.FetchViaProxy(dropping.Port, url, TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            if (bad.Ok || bad.Note.Length == 0) throw new Exception("прокси, оборвавший соединение, посчитан рабочим");

            var mute = RouteProbe.FetchViaProxy(silent.Port, url, TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();
            if (mute.Ok || !mute.Note.Contains("нет ответа за 1")) throw new Exception("молчащий прокси: " + mute.Note);

            var none = RouteProbe.FetchViaProxy(closed, url, TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
            if (none.Ok) throw new Exception("порт, где никого нет, посчитан рабочим");

            // and the whole check: the way that works answers, the one that drops does not, the unconfigured one is not asked
            ConnectionCheck.DoorSource = () => new List<Door>
            {
                new("Напрямую", dropping.Port, false, null),
                new("WARP", good.Port, false, null),
                new("geo", 0, false, new PathResult { Name = "geo", Status = "skip", Note = "не настроен" }),
            };
            var check = RouteProbe.CheckSiteAsync(url, lookup: false).GetAwaiter().GetResult();
            if (check.Host != "tunor-test.invalid") throw new Exception("хост: " + check.Host);
            string Status(string n) => check.Routes.First(r => r.Name == n).Status;
            if (Status("Напрямую") != "fail" || Status("WARP") != "ok" || Status("geo") != "skip")
                throw new Exception("пути: " + string.Join(", ", check.Routes.Select(r => r.Name + "=" + r.Status)));
            if (check.Routes.First(r => r.Name == "WARP").HttpStatus != 403) throw new Exception("статус ответа сайта потерян");
            var report = check.Report();
            foreach (var piece in new[] { "WARP — открылся (HTTP 403", "Напрямую — не открылся: ", "geo — не проверялся: не настроен", "Напрямую не открывается" })
                if (!report.Contains(piece)) throw new Exception($"в отчёте нет «{piece}»: {report}");
            if (!check.Advice.Contains("Напрямую не открывается") || !check.Advice.Contains("«WARP»")) throw new Exception("совет: " + check.Advice);

            try { RouteProbe.CheckSiteAsync("Discord.exe", lookup: false).GetAwaiter().GetResult(); throw new Exception("программу приняли за сайт"); }
            catch (ArgumentException) { }
        }
        finally
        {
            ConnectionCheck.DoorSource = door;
            foreach (var l in new[] { site.Listener, good.Listener, dropping.Listener, silent.Listener }) l.Stop();
        }
    }

    /// <summary>
    /// The WARP endpoint: read and rewritten in the config with nothing else touched, only valid addresses
    /// accepted, the choices and the way round them, and the whole switch — write, restart, look — against
    /// stand-ins for the engine and for Cloudflare.
    /// </summary>
    private static void RouteSafetyChecks()
    {
        var directTun = new AppSettings { Tun = true, Final = "direct" };
        var warning = RouteSafety.Warning(directTun);
        if (warning is not { Length: > 0 } || !warning.Contains("TUN") || !warning.Contains("напрямую"))
            throw new Exception("прямой маршрут при TUN не предупреждает");
        if (RouteSafety.Warning(new AppSettings { Tun = true, Final = "proxy" }) != null)
            throw new Exception("маршрут через WARP ошибочно предупреждён");
        if (RouteSafety.Warning(new AppSettings { Tun = false, Final = "direct" }) != null)
            throw new Exception("выключенный TUN ошибочно предупреждён");
    }

    private static void WarpEndpointChecks()
    {
        const string conf = "[Interface]\r\nPrivateKey = KEY\r\nAddress = 172.16.0.2/32\r\nI1 = <b 0xce00>\r\n\r\n[Peer]\r\nPublicKey = PUB\r\nAllowedIPs = 0.0.0.0/0, ::/0\r\nEndpoint = engage.cloudflareclient.com:2408\r\nPersistentKeepalive = 25\r\n";
        if (WarpEndpoint.Read(conf) != "engage.cloudflareclient.com:2408") throw new Exception("адрес не прочитан: " + WarpEndpoint.Read(conf));
        var changed = WarpEndpoint.Replace(conf, "162.159.193.1:2408");
        if (changed != conf.Replace("engage.cloudflareclient.com:2408", "162.159.193.1:2408")) throw new Exception("в конфиге изменилось не только то, что нужно");
        if (WarpEndpoint.Read(WarpEndpoint.Replace("[Peer]\nendpoint=1.2.3.4:500\n", "5.6.7.8:1701")) != "5.6.7.8:1701") throw new Exception("строка без пробелов и с маленькой буквы не заменена");
        if (WarpEndpoint.Replace("[Peer]\nendpoint=1.2.3.4:500\n", "5.6.7.8:1701") != "[Peer]\nendpoint=5.6.7.8:1701\n") throw new Exception("стиль строки не сохранён");
        if (WarpEndpoint.Read("[Interface]\nEndpoint = decoy:1\n[Peer]\nEndpoint = real:2\n") != "real:2") throw new Exception("Endpoint вне [Peer] принят");
        if (WarpEndpoint.Read("[Interface]\nPrivateKey = k\n") != null) throw new Exception("адрес из ничего");
        try { WarpEndpoint.Replace("[Interface]\nPrivateKey = k\n", "1.2.3.4:5"); throw new Exception("заменили то, чего нет"); }
        catch (InvalidOperationException) { }

        foreach (var good in new[] { "162.159.192.1:2408", "engage.cloudflareclient.com:2408", "host-1.example:65535", "1.2.3.4:1" })
            if (!WarpEndpoint.IsValid(good)) throw new Exception("не принят: " + good);
        foreach (var bad in new[] { "", "host", "host:", ":2408", "host:0", "host:65536", "host:99999", "a b:2408", "evil\nPrivateKey = x:2408",
                                    "host:2408\r\nEndpoint = z:1", "host:2408 # x", "-host:2408", "[::1]:2408", "ho/st:1" })
            if (WarpEndpoint.IsValid(bad)) throw new Exception("принят: " + bad.Replace("\n", "\\n").Replace("\r", "\\r"));
        foreach (var c in WarpEndpoint.Candidates)
            if (!WarpEndpoint.IsValid(c)) throw new Exception("в списке неверный адрес: " + c);

        var options = WarpEndpoint.Options("9.9.9.9:2408");
        if (options[0] != "9.9.9.9:2408" || options.Count != WarpEndpoint.Candidates.Length + 1) throw new Exception("варианты: свой адрес первым");
        var same = WarpEndpoint.Options(WarpEndpoint.Candidates[3]);
        if (same[0] != WarpEndpoint.Candidates[3] || same.Count != WarpEndpoint.Candidates.Length || same.Distinct().Count() != same.Count) throw new Exception("адрес из списка задвоился");
        if (WarpEndpoint.Next(options, options[^1]) != options[0] || WarpEndpoint.Next(options, options[0]) != options[1]) throw new Exception("перебор не идёт по кругу");

        // ---- the whole switch
        var dir = Path.Combine(Path.GetTempPath(), "tunor-endpoint-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "warp.conf");
        var (conf0, rebuild, restart, running, check, pause, fetch) =
            (WarpEndpoint.ConfFile, WarpEndpoint.Rebuild, WarpEndpoint.Restart, WarpEndpoint.Running, WarpEndpoint.Check, WarpEndpoint.Pause, RouteProbe.Fetch);
        var doors = ConnectionCheck.DoorSource;
        try
        {
            File.WriteAllText(path, conf);
            var rebuilt = 0; var restarts = 0; var isUp = true; var warpAnswers = true; var asked = 0;
            WarpEndpoint.ConfFile = () => path;
            WarpEndpoint.Rebuild = () => rebuilt++;
            WarpEndpoint.Restart = () => { restarts++; return Task.CompletedTask; };
            WarpEndpoint.Running = () => isUp;
            WarpEndpoint.Pause = TimeSpan.FromMilliseconds(5);
            WarpEndpoint.Check = () =>
            {
                asked++;
                return Task.FromResult(new List<PathResult>
                {
                    new() { Name = "Напрямую", Status = "ok" },
                    new() { Name = "WARP", Status = warpAnswers ? "ok" : "fail", Colo = "ARN", Country = "SE", Ms = 80, Note = "нет ответа" },
                });
            };
            ConnectionCheck.DoorSource = () => new List<Door> { new("Напрямую", 1081, false, null), new("WARP", 1082, false, null) };
            RouteProbe.Fetch = (port, url, _) => Task.FromResult(new RouteProbe.Reply(true, port == 1082 ? 200 : 0, 120, ""));

            var t = WarpEndpoint.TryAsync("162.159.193.1:2408", "youtube.com").GetAwaiter().GetResult();
            if (!t.Started || t.Warp?.Colo != "ARN" || t.Site is not { Status: "ok", HttpStatus: 200 }) throw new Exception("переключение не прошло: " + t.Note);
            if (restarts != 1 || rebuilt != 1) throw new Exception($"перезапусков {restarts}, пересборок конфига {rebuilt}");
            var said = t.Report();
            if (!said.Contains("162.159.193.1:2408") || !said.Contains("ARN") || !said.Contains("SE") || !said.Contains("youtube.com открылся (HTTP 200"))
                throw new Exception("рассказ о переключении: " + said);
            if (WarpEndpoint.Current() != "162.159.193.1:2408") throw new Exception("адрес в файле не поменялся");
            if (File.ReadAllText(path + ".bak") != conf) throw new Exception("прежний файл не сохранён в .bak");
            if (File.ReadAllText(path) != conf.Replace("engage.cloudflareclient.com:2408", "162.159.193.1:2408")) throw new Exception("изменилось лишнее");

            // back to what it was: one more write
            WarpEndpoint.Apply("engage.cloudflareclient.com:2408");
            if (File.ReadAllText(path) != conf) throw new Exception("прежний адрес не вернулся целиком");

            // a bad address touches nothing
            var before = File.ReadAllText(path); restarts = 0;
            var badTry = WarpEndpoint.TryAsync("evil\nx:1", null).GetAwaiter().GetResult();
            if (badTry.Started || badTry.Note.Length == 0 || restarts != 0 || File.ReadAllText(path) != before) throw new Exception("неверный адрес принят");

            // the engine does not come up
            isUp = false;
            var dead = WarpEndpoint.TryAsync("162.159.192.1:500", null).GetAwaiter().GetResult();
            if (dead.Started || !dead.Note.Contains("не запустился")) throw new Exception("мёртвый движок не замечен: " + dead.Note);
            isUp = true;

            // the restart itself fails
            WarpEndpoint.Restart = () => throw new InvalidOperationException("нет прав");
            var broke = WarpEndpoint.TryAsync("162.159.192.1:1701", null).GetAwaiter().GetResult();
            if (broke.Started || !broke.Note.Contains("не перезапустился") || !broke.Note.Contains("нет прав")) throw new Exception("сбой перезапуска: " + broke.Note);
            WarpEndpoint.Restart = () => Task.CompletedTask;

            // the config cannot be rebuilt: the file is put back, and nothing is restarted
            var kept = File.ReadAllText(path); restarts = 0;
            WarpEndpoint.Rebuild = () => throw new InvalidOperationException("нет места на диске");
            var noRoom = WarpEndpoint.TryAsync("162.159.195.1:500", null).GetAwaiter().GetResult();
            if (noRoom.Started || !noRoom.Note.Contains("нет места") || File.ReadAllText(path) != kept || restarts != 0)
                throw new Exception("сбой пересборки конфига оставил следы: " + noRoom.Note);
            WarpEndpoint.Rebuild = () => rebuilt++;

            // Closing the dialog cancels a stalled probe without leaving a restart half-done.
            var stalled = new TaskCompletionSource<List<PathResult>>(TaskCreationOptions.RunContinuationsAsynchronously);
            WarpEndpoint.Check = () => stalled.Task;
            using (var cancel = new CancellationTokenSource())
            {
                var pending = WarpEndpoint.TryAsync("162.159.195.1:500", null, cancel.Token);
                cancel.Cancel();
                try { pending.WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult(); throw new Exception("отмена проверки проигнорирована"); }
                catch (OperationCanceledException) { }
            }
            WarpEndpoint.Check = () => { asked++; return Task.FromResult(new List<PathResult> { new() { Name = "WARP", Status = warpAnswers ? "ok" : "fail", Note = "нет ответа" } }); };

            // WARP never answers: asked a few times, reported as it is, no site asked
            warpAnswers = false; asked = 0;
            var silent = WarpEndpoint.TryAsync("162.159.195.1:2408", "youtube.com").GetAwaiter().GetResult();
            if (!silent.Started || silent.Warp?.Status != "fail" || silent.Site != null || asked != 4) throw new Exception($"WARP молчит: спрашивали {asked} раз, сайт {silent.Site?.Status}");
            if (!silent.Report().Contains("не отвечает") || !silent.Report().Contains("следующий")) throw new Exception("рассказ о молчащем WARP: " + silent.Report());
            if (!dead.Report().Contains("не запустился")) throw new Exception("рассказ о не запустившемся движке: " + dead.Report());
        }
        finally
        {
            (WarpEndpoint.ConfFile, WarpEndpoint.Rebuild, WarpEndpoint.Restart, WarpEndpoint.Running, WarpEndpoint.Check, WarpEndpoint.Pause, RouteProbe.Fetch) =
                (conf0, rebuild, restart, running, check, pause, fetch);
            ConnectionCheck.DoorSource = doors;
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    /// <summary>
    /// The health monitor: two misses in a row before "down", one return announced once with how long it
    /// lasted, tunnels that fail together reported together, the direct way and unconfigured tunnels left
    /// out, and a history on disk that gives the share of answers, the events, and forgets a week-old line.
    /// </summary>
    private static void HealthChecks()
    {
        // ---- the tracker alone
        var tracker = new HealthTracker();
        var t0 = new DateTime(2026, 10, 25, 12, 0, 0, DateTimeKind.Utc);
        (string, bool, TimeSpan?)? Feed(string route, bool ok, int seconds) => tracker.Feed(route, ok, t0.AddSeconds(seconds));
        if (Feed("A", true, 0) != null || Feed("A", false, 10) != null) throw new Exception("первый промах уже тревога");
        if (Feed("A", true, 20) != null) throw new Exception("одиночный промах закончился событием");
        if (Feed("A", false, 30) != null) throw new Exception("после возврата счёт промахов не сброшен");
        if (Feed("A", false, 40) is not ("A", true, null)) throw new Exception("два промаха подряд — не «упал»");
        if (Feed("A", false, 50) != null || Feed("A", false, 60) != null) throw new Exception("«упал» повторяется");
        if (Feed("B", false, 60) != null || Feed("B", true, 61) != null) throw new Exception("маршруты не независимы");
        if (Feed("A", true, 130) is not ("A", false, { } gone) || gone != TimeSpan.FromSeconds(100)) throw new Exception("возврат: перерыв считается от первого промаха (100 с)");
        if (Feed("A", true, 140) != null) throw new Exception("возврат объявлен дважды");
        Feed("C", false, 0); Feed("C", false, 1);
        tracker.Reset();
        if (Feed("C", true, 2) != null || tracker.IsDown("C")) throw new Exception("после сброса объявлен возврат");

        // ---- the monitor, with a clock and a network of its own
        var dir = Path.Combine(Path.GetTempPath(), "tunor-health-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "health.jsonl");
        var (probe, filePath, now, logDir) = (HealthMonitor.Probe, HealthMonitor.FilePath, HealthMonitor.Now, AppLog.DirectoryOf);
        var events = new List<HealthEvent>();
        void Take(HealthEvent e) => events.Add(e);
        try
        {
            var clock = t0;
            var warp = true; var geo = true;
            HealthMonitor.FilePath = () => file;
            HealthMonitor.Now = () => clock;
            AppLog.DirectoryOf = () => dir;
            HealthMonitor.Probe = () => Task.FromResult(new List<PathResult>
            {
                new() { Name = "Напрямую", Status = "fail", Ms = 10000 },     // never counted
                new() { Name = "WARP", Status = warp ? "ok" : "fail", Ms = 100 },
                new() { Name = "geo", Status = geo ? "ok" : "fail", Ms = 200 },
                new() { Name = "VPN", Status = "skip" },                       // not there to test: never counted
            });
            HealthMonitor.Reset();
            HealthMonitor.Changed += Take;

            TimeSpan Cycle(int seconds) { clock = t0.AddSeconds(seconds); return HealthMonitor.CycleAsync().GetAwaiter().GetResult(); }

            if (Cycle(0) != HealthMonitor.Interval || events.Count != 0) throw new Exception("все отвечают: ждать положено полный срок и молчать");
            warp = false; geo = false;
            if (Cycle(180) != HealthMonitor.Confirm || events.Count != 0) throw new Exception("первый промах: проверить скорее, но не тревожить");
            if (Cycle(205) != HealthMonitor.Confirm || events.Count != 1) throw new Exception("второй промах подряд: должно быть событие");
            var down = events[0];
            if (!down.Down || !down.Routes.SequenceEqual(new[] { "WARP", "geo" }) || down.Text != "«WARP», «geo» перестали отвечать.")
                throw new Exception("событие «упали»: " + down.Text);
            Cycle(230);
            if (events.Count != 1) throw new Exception("«упал» объявлен повторно");
            warp = true;
            if (Cycle(600) != HealthMonitor.Confirm || events.Count != 2) throw new Exception("WARP вернулся, geo ещё нет");
            if (events[1].Down || events[1].Text != "«WARP» снова отвечает, перерыв — 7 мин.") throw new Exception("событие «вернулся»: " + events[1].Text);
            geo = true;
            if (Cycle(660) != HealthMonitor.Interval || events.Count != 3) throw new Exception("всё вернулось");
            if (events[2].Text != "«geo» снова отвечает, перерыв — 8 мин.") throw new Exception("событие «вернулся» (geo): " + events[2].Text);

            var summary = HealthMonitor.Summary(TimeSpan.FromDays(1)).ToDictionary(r => r.Route);
            if (summary.Count != 2 || summary.ContainsKey("Напрямую") || summary.ContainsKey("VPN")) throw new Exception("в истории чужие маршруты: " + string.Join(",", summary.Keys));
            var w = summary["WARP"];
            if (w.Samples != 6 || w.UptimePercent != 50.0 || !w.Up || w.LastMs != 100) throw new Exception($"WARP в истории: {w.Samples} замеров, {w.UptimePercent}%, up={w.Up}");
            var log = HealthMonitor.Events(TimeSpan.FromDays(1), 10);
            if (log.Count != 3 || log[0].Down || !log[2].Down || !log[0].Text.Contains("geo")) throw new Exception("события: от новых к старым, три штуки");
            if (HealthMonitor.Events(TimeSpan.FromDays(1), 2).Count != 2) throw new Exception("число событий не ограничено");

            // a week-old line goes, and a torn one does not stop the reading
            File.AppendAllText(file, "{\"t\":\"" + t0.AddDays(-8).ToString("o") + "\",\"r\":\"WARP\",\"ok\":true,\"ms\":1}\n{\"t\":\"2026-10-2");
            File.AppendAllText(file, "\n");
            var lines = File.ReadAllLines(file).Length;
            HealthMonitor.Prune();
            if (File.ReadAllLines(file).Length != lines - 2) throw new Exception("устаревшая и оборванная строки не убраны: было " + lines + ", стало " + File.ReadAllLines(file).Length);
            if (HealthMonitor.Summary(TimeSpan.FromDays(30)).First(r => r.Route == "WARP").Samples != 6) throw new Exception("после очистки замеры пропали");
        }
        finally
        {
            HealthMonitor.Changed -= Take;
            HealthMonitor.Reset();
            AppLog.Flush();
            (HealthMonitor.Probe, HealthMonitor.FilePath, HealthMonitor.Now, AppLog.DirectoryOf) = (probe, filePath, now, logDir);
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    /// <summary>
    /// The catalog of ready lists: only valid entries are taken from a file that came from the internet, the one
    /// inside the program is valid and complete, the freshest copy wins and the last one fetched is kept, a name is
    /// never taken twice, and adding puts new lists in, downloads only those, and leaves the others as they were.
    /// </summary>
    private static void CatalogChecks()
    {
        string Doc(params string[] entries) => "{\"format\":1,\"lists\":[" + string.Join(",", entries) + "]}";
        string E(string id, string url, string route = "warp", string title = "Название", string category = "Группа", string about = "Описание")
            => $"{{\"id\":\"{id}\",\"title\":\"{title}\",\"about\":\"{about}\",\"category\":\"{category}\",\"url\":\"{url}\",\"route\":\"{route}\"}}";
        const string good = "https://github.com/itdoginfo/allow-domains/releases/latest/download/";

        // ---- what is taken from a file
        var parsed = Catalog.Parse(Doc(
            E("ok-one", good + "a.srs"),
            E("ok-two", "https://raw.githubusercontent.com/SagerNet/sing-geosite/rule-set/geosite-x.srs", "geo"),
            E("Bad-Id", good + "b.srs"),                               // upper case
            E("../up", good + "c.srs"),                                // a path in the name
            E("plain-http", "http://github.com/x/y/releases/download/z.srs"),
            E("other-host", "https://example.com/x.srs"),
            E("lookalike", "https://github.com.evil.example/x.srs"),
            E("not-srs", good + "x.txt"),
            E("with-query", good + "x.srs?token=1"),
            E("odd-file", good + "..%2f..%2fx.srs"),                   // an encoded way out of the folder
            E("bad-route", good + "d.srs", "direct"),
            E("long-title", good + "e.srs", "warp", new string('я', 61)),
            E("no-title", good + "f.srs", "warp", ""),
            E("ok-one", good + "g.srs"),                               // the same id again
            E("same-url", good + "a.srs")), out var dropped);          // the same address again
        if (parsed == null || parsed.Count != 2 || dropped != 13)
            throw new Exception($"разбор: принято {parsed?.Count}, отброшено {dropped} (ждали 2 и 13)");
        if (parsed[1].Route != "geo" || parsed[0].Route != "warp") throw new Exception("маршрут записи прочитан неверно");

        foreach (var junk in new[] { "", "не json", "[]", "{}", "{\"format\":2,\"lists\":[]}", "{\"format\":1}", Doc(), Doc(E("Bad", good + "a.srs")),
                                     new string(' ', 300 * 1024) + Doc(E("big", good + "a.srs")) })
            if (Catalog.Parse(junk, out _) != null) throw new Exception("принято за каталог: " + junk[..Math.Min(30, junk.Length)]);

        // ---- the one inside the program
        var builtIn = Catalog.BuiltIn();
        if (builtIn.Count < 25) throw new Exception("во встроенном каталоге мало записей: " + builtIn.Count);
        if (builtIn.Select(e => e.Id).Distinct().Count() != builtIn.Count) throw new Exception("в каталоге повторяются id");
        if (builtIn.Select(e => e.Url.ToLowerInvariant()).Distinct().Count() != builtIn.Count) throw new Exception("в каталоге повторяются адреса");
        if (!builtIn.Any(e => e.Route == "geo") || !builtIn.Any(e => e.Route == "warp")) throw new Exception("в каталоге нет одного из маршрутов");
        if (builtIn.Select(e => e.Url.Split('/').Last()).Distinct().Count() != builtIn.Count) throw new Exception("два списка легли бы в один файл");

        // ---- where it comes from
        var dir = Path.Combine(Path.GetTempPath(), "tunor-catalog-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var (fetch, cache, loadG, saveG, download, rebuild) = (Catalog.FetchRemote, Catalog.CacheFile, Catalog.LoadGroups, Catalog.SaveGroups, Catalog.Download, Catalog.Rebuild);
        try
        {
            var cachePath = Path.Combine(dir, "sub", "catalog.json");
            Catalog.CacheFile = () => cachePath;

            var fresh = Doc(E("fresh-one", good + "n1.srs"), E("fresh-two", good + "n2.srs"), E("fresh-three", good + "n3.srs"));
            Catalog.FetchRemote = () => Task.FromResult(fresh);
            var (a, from) = Catalog.LoadAsync(true).GetAwaiter().GetResult();
            if (from != Catalog.From.Repository || a.Count != 3 || !File.Exists(cachePath)) throw new Exception("свежий каталог не принят или не сохранён");

            Catalog.FetchRemote = () => throw new HttpRequestException("нет сети");
            var (b, fromB) = Catalog.LoadAsync(true).GetAwaiter().GetResult();
            if (fromB != Catalog.From.Saved || b.Count != 3) throw new Exception("без сети взят не сохранённый каталог");

            Catalog.FetchRemote = () => Task.FromResult("<html>captive portal</html>");
            var (c, fromC) = Catalog.LoadAsync(true).GetAwaiter().GetResult();
            if (fromC != Catalog.From.Saved || c.Count != 3) throw new Exception("страница-заглушка принята за каталог");

            Catalog.FetchRemote = () => Task.FromResult(Doc(E("Bad", "http://x")));
            if (Catalog.LoadAsync(true).GetAwaiter().GetResult().Source != Catalog.From.Saved) throw new Exception("каталог без единой годной записи вытеснил прежний");

            File.WriteAllText(cachePath, "мусор");
            var (d, fromD) = Catalog.LoadAsync(true).GetAwaiter().GetResult();
            if (fromD != Catalog.From.BuiltIn || d.Count != builtIn.Count) throw new Exception("с испорченным сохранённым и без сети нужен встроенный");

            Catalog.FetchRemote = () => throw new InvalidOperationException("в окно без запроса не ходят");
            if (Catalog.LoadAsync(false).GetAwaiter().GetResult().Source != Catalog.From.BuiltIn) throw new Exception("без запроса к репозиторию взят не встроенный");

            // ---- adding
            var yt = builtIn.First(e => e.Id == "youtube");
            var tiktok = builtIn.First(e => e.Id == "tiktok");
            var openai = builtIn.First(e => e.Id == "openai");

            var have = new List<RuleGroup>
            {
                new() { Tag = "warp-youtube-2", Type = "local", SourceUrl = yt.Url, Path = "../data/rulesets/youtube.srs" },   // the list is there under another name
                new() { Tag = "geo-tiktok", Type = "inline" },                                                                   // the name is taken by something else
                new() { Tag = "warp-custom", Type = "inline" },
            };
            var plan = Catalog.Plan(new[] { yt, tiktok, openai }, null, have);
            if (plan.Count != 2 || plan.Any(p => p.Entry.Id == "youtube")) throw new Exception("уже добавленный список добавлен ещё раз");
            var t = plan.First(p => p.Entry.Id == "tiktok").Group;
            var o = plan.First(p => p.Entry.Id == "openai").Group;
            if (t.Tag != "geo-tiktok-2") throw new Exception("занятое имя не обойдено: " + t.Tag);
            if (o.Tag != "geo-openai" || o.Type != "local" || o.Format != "binary" || o.SourceUrl != openai.Url || o.Path != "../data/rulesets/geosite-openai.srs")
                throw new Exception($"группа собрана неверно: {o.Tag} {o.Type} {o.Path}");
            if (have.Count != 5) throw new Exception("добавленное не попало в список");

            var forced = Catalog.Plan(new[] { builtIn.First(e => e.Id == "netflix") }, "warp", new List<RuleGroup>());
            if (forced[0].Group.Tag != "warp-netflix") throw new Exception("маршрут, выбранный человеком, не применён: " + forced[0].Group.Tag);

            var disk = new List<RuleGroup> { new() { Tag = "warp-custom", Type = "inline" }, new() { Tag = "warp-youtube", Type = "local", SourceUrl = yt.Url, Path = "../data/rulesets/youtube.srs" } };
            List<RuleGroup>? saved = null; var rebuilt = 0; List<string>? downloaded = null;
            Catalog.LoadGroups = () => disk;
            Catalog.SaveGroups = g => saved = g;
            Catalog.Rebuild = () => rebuilt++;
            Catalog.Download = groups =>
            {
                var list = groups.ToList();
                downloaded = list.Select(g => g.Tag).ToList();
                return Task.FromResult(list.Select(g => new RulesetDownloadResult { Tag = g.Tag, Ok = g.Tag != "geo-openai", Message = "нет ответа" }).ToList());
            };
            var done = Catalog.AddAsync(new[] { yt, tiktok, openai }, null).GetAwaiter().GetResult();
            if (done.Count != 2 || !done.First(x => x.Entry.Id == "tiktok").Downloaded || done.First(x => x.Entry.Id == "openai").Downloaded)
                throw new Exception("итог добавления: " + string.Join(", ", done.Select(x => x.Tag + "=" + x.Downloaded)));
            if (!downloaded!.SequenceEqual(new[] { "geo-tiktok", "geo-openai" })) throw new Exception("скачивались не только новые: " + string.Join(",", downloaded!));
            if (saved == null || saved.Count != 4 || rebuilt != 1) throw new Exception($"сохранено {saved?.Count}, пересборок {rebuilt}");
            if (done.First(x => x.Entry.Id == "openai").Note != "нет ответа") throw new Exception("причина неудачи потеряна");

            rebuilt = 0; saved = null;
            if (Catalog.AddAsync(new[] { yt }, null).GetAwaiter().GetResult().Count != 0 || saved != null || rebuilt != 0)
                throw new Exception("добавление уже имеющегося что-то записало");
        }
        finally
        {
            (Catalog.FetchRemote, Catalog.CacheFile, Catalog.LoadGroups, Catalog.SaveGroups, Catalog.Download, Catalog.Rebuild) = (fetch, cache, loadG, saveG, download, rebuild);
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    /// <summary>
    /// zapret and TUN: the programs are recognised by their process names in any case, only those that hook packets are
    /// blamed (a SOCKS proxy touches nothing), the note appears only with TUN on, on Windows, and until it is hidden,
    /// it names the right key for zapret and not for the others, and the list of processes is not asked for on every tick.
    /// </summary>
    private static void DpiToolsChecks()
    {
        var names = DpiTools.ProcessNames;
        try
        {
            var asked = 0;
            DpiTools.ProcessNames = () => { asked++; return new[] { "chrome", "WinWS", "winws", "ByeDPI", "explorer", "GoodbyeDPI" }; };
            DpiTools.Forget();
            var running = DpiTools.Running();
            if (running.Select(r => r.Name).OrderBy(x => x).SequenceEqual(new[] { "ByeDPI", "GoodbyeDPI", "zapret (winws.exe)" }.OrderBy(x => x)) == false)
                throw new Exception("найдено: " + string.Join(", ", running.Select(r => r.Name)));
            if (running.First(r => r.Name == "ByeDPI").PacketLevel || !running.First(r => r.Name.StartsWith("zapret")).PacketLevel) throw new Exception("кто правит пакеты, определено неверно");
            DpiTools.Running(); DpiTools.Running();
            if (asked != 1) throw new Exception($"список процессов запрошен {asked} раз за три вопроса подряд");
            DpiTools.Forget(); DpiTools.Running();
            if (asked != 2) throw new Exception("после «забыть» список не запрошен заново");

            DpiTools.ProcessNames = () => new[] { "chrome", "svchost" };
            DpiTools.Forget();
            if (DpiTools.Running().Count != 0) throw new Exception("нашлось то, чего нет");
            DpiTools.ProcessNames = () => throw new InvalidOperationException("доступ закрыт");
            DpiTools.Forget();
            if (DpiTools.Running().Count != 0) throw new Exception("сбой при чтении процессов не прошёл тихо");
        }
        finally { DpiTools.ProcessNames = names; DpiTools.Forget(); }

        var zapret = new[] { new DpiTool("zapret (winws.exe)", true, true) };
        var goodbye = new[] { new DpiTool("GoodbyeDPI", true, false) };
        var byedpi = new[] { new DpiTool("ByeDPI", false, false) };
        var h = DpiTools.Hint(true, false, zapret, true) ?? throw new Exception("для zapret при TUN подсказки нет");
        foreach (var piece in new[] { "zapret (winws.exe)", "--wf-iface=", "netsh interface ipv4 show interfaces", "172.18.0.1", "«Только через туннель»", "YouTube" })
            if (!h.Contains(piece)) throw new Exception("в подсказке нет «" + piece + "»");
        var g = DpiTools.Hint(true, false, goodbye, true) ?? throw new Exception("для GoodbyeDPI подсказки нет");
        if (g.Contains("--wf-iface") || !g.Contains("GoodbyeDPI") || !g.Contains("остановите")) throw new Exception("совет для GoodbyeDPI: " + g);
        if (DpiTools.Hint(true, false, byedpi, true) != null) throw new Exception("ByeDPI — прокси, он не виноват");
        if (DpiTools.Hint(false, false, zapret, true) != null) throw new Exception("TUN выключен, а подсказка есть");
        if (DpiTools.Hint(true, true, zapret, true) != null) throw new Exception("подсказка скрыта, а показана");
        if (DpiTools.Hint(true, false, zapret, false) != null) throw new Exception("WinDivert есть только в Windows");
        if (DpiTools.Hint(true, false, Array.Empty<DpiTool>(), true) != null) throw new Exception("ничего не запущено, а подсказка есть");
        var both = DpiTools.Hint(true, false, zapret.Concat(goodbye).ToList(), true)!;
        if (!both.Contains("zapret (winws.exe) и GoodbyeDPI") || !both.Contains("--wf-iface")) throw new Exception("обе программы: " + both);

        // the choice to hide it is a setting that survives
        var path = Paths.SettingsJson;
        var had = File.Exists(path) ? File.ReadAllText(path) : null;
        try
        {
            if (new AppSettings().HideDpiHint) throw new Exception("по умолчанию подсказка скрыта");
            SettingsService.Save(new AppSettings { HideDpiHint = true });
            if (!SettingsService.Load().HideDpiHint) throw new Exception("«не показывать» не сохранилось");
        }
        finally { if (had == null) { try { File.Delete(path); } catch { } } else File.WriteAllText(path, had); }
    }

    /// <summary>
    /// The ping of a subscription's servers: where a link points, which cannot be timed by a connection, the middle of three
    /// answers, a server that did not answer or whose name is not found, a lookup shared by the servers of one host, at most
    /// eight at a time, a run that can be stopped, the order nearest-first with the dead ones last — and a real connection.
    /// </summary>
    private static void TutorialChecks()
    {
        static void Throws<T>(Action act, string what) where T : Exception
        {
            try { act(); }
            catch (T) { return; }
            throw new Exception(what);
        }

        // ---- the shipped course reads in every wording, and every picture it names is in the program
        var shipped = Scene.Shipped().ToHashSet();
        var named = new HashSet<string>();
        foreach (var os in Enum.GetValues<TutorialOs>())
        {
            var c = Course.Load(os);
            named.Add(c.DoneScene);
            foreach (var l in c.Lessons)
            {
                named.Add(l.Scene);
                if (!shipped.Contains(l.Scene)) throw new Exception($"{os}: урок «{l.Id}» просит сцену «{l.Scene}», а её нет в программе");
                if (l.Points.Length == 0) throw new Exception($"{os}: у урока «{l.Id}» нет текста");
            }
        }
        foreach (var s in shipped)
            if (!named.Contains(s)) throw new Exception($"сцена «{s}» лежит в программе и не нужна ни одному уроку");

        var win = Course.Load(TutorialOs.Windows);
        var mac = Course.Load(TutorialOs.Mac);
        var linux = Course.Load(TutorialOs.Linux);
        if (win.Lessons.First(l => l.Id == "start").Points.Length + 1 != mac.Lessons.First(l => l.Id == "start").Points.Length)
            throw new Exception("про службу и TUN должно быть сказано только на Mac");
        if (!mac.Lessons.First(l => l.Id == "tray").Points[0].Contains("строку меню")) throw new Exception("на Mac трей — это строка меню");
        if (win.Lessons.First(l => l.Id == "tray").Points[0].Contains("меню") || linux.Lessons.First(l => l.Id == "tray").Points[0].Contains("меню"))
            throw new Exception("слова про строку меню попали не на Mac");

        // every picture can be worked out at every moment, and the numbers are numbers
        foreach (var name in shipped)
        {
            var scene = Scene.Load(name);
            ItemState[]? buf = null;
            for (var t = 0.0; t <= scene.Duration + 0.5; t += 0.2)
            {
                buf = scene.At(t, buf);
                for (var i = 0; i < buf.Length; i++)
                {
                    var s = buf[i];
                    foreach (var v in new[] { s.X, s.Y, s.W, s.H, s.R, s.Size, s.Opacity })
                        if (double.IsNaN(v) || double.IsInfinity(v)) throw new Exception($"{name}: «{scene.Items[i].Id}» в момент {t:0.0} — не число");
                    if (scene.Items[i].Kind == SceneKind.Poly && (s.Points == null || s.Points.Length == 0))
                        throw new Exception($"{name}: у линии «{scene.Items[i].Id}» в момент {t:0.0} нет точек");
                }
            }
            if (scene.Duration < 3 || scene.Duration > 30) throw new Exception($"{name}: длительность {scene.Duration} с — не для обучения");
        }

        // ---- the arithmetic of a scene
        var sc = Scene.Parse("t", """
            { "w":100, "h":100, "dur":4,
              "items":[
                {"id":"a","k":"rect","x":0,"y":0,"w":40,"h":20,"r":4,"text":"abcd","size":10,"n":0,"fill":"panel"},
                {"id":"b","k":"rect","x":0,"y":0,"w":40,"h":20,"o":0},
                {"id":"p","k":"poly","x":0,"y":0,"pts":[[0,0],[10,0],[10,10]],"stroke":"accent","draw":0},
                {"id":"c","k":"circle","x":10,"y":10,"r":5},
                {"id":"d","k":"rect","x":0,"y":0,"w":40,"h":20},
                {"id":"e","k":"text","x":50,"y":50,"text":"xyz","size":10}
              ],
              "tracks":[
                {"i":"a","p":"x","k":[[0,0,"l"],[2,100]]},
                {"i":"a","p":"n","k":[[0,0,"l"],[2,1]]},
                {"i":"b","p":"o","k":[[1,0,"l"],[2,1]]},
                {"i":"p","p":"draw","k":[[0,0,"l"],[2,1]]},
                {"i":"c","p":"x","k":[[0,10],[2,50,"h"],[4,90]]},
                {"i":"c","p":"y","k":[[0,0,"o"],[2,100]]},
                {"i":"d","p":"s","k":[[0,1,"l"],[1,2]]},
                {"i":"e","p":"y","k":[[0,0,"i"],[2,80]]}
              ] }
            """);
        static void Near(double got, double want, string what)
        {
            if (Math.Abs(got - want) > 1e-6) throw new Exception($"{what}: {got}, ждали {want}");
        }
        var s0 = sc.At(0);
        var s1 = sc.At(1);
        var s15 = sc.At(1.5);
        var s2 = sc.At(2);
        var s3 = sc.At(3);
        var s9 = sc.At(9);
        Near(s1[0].X, 50, "равномерное движение к середине");
        Near(sc.At(-5)[0].X, 0, "до первого ключа значение первого");
        Near(s9[0].X, 100, "после последнего ключа значение последнего");
        if (s0[0].Text != "" || s1[0].Text != "ab" || s2[0].Text != "abcd") throw new Exception($"набор текста: «{s0[0].Text}», «{s1[0].Text}», «{s2[0].Text}»");
        Near(s0[1].Opacity, 0, "скрыт до ключа"); Near(s15[1].Opacity, 0.5, "полупрозрачный посередине"); Near(s2[1].Opacity, 1, "виден после");
        var half = s1[2].Points!;
        Near(half[^1].X, 10, "половина линии: конец по x"); Near(half[^1].Y, 0, "половина линии: конец по y");
        var threeQuarters = sc.At(1.5)[2].Points!;
        Near(threeQuarters[^1].X, 10, "три четверти линии: по x"); Near(threeQuarters[^1].Y, 5, "три четверти линии: по y");
        if (sc.At(0)[2].Points!.Length != 1) throw new Exception("нарисованная на нуль линия должна быть точкой");
        if (s3[3].X != 50) throw new Exception($"«держать» не держит: {s3[3].X}");
        Near(sc.At(4)[3].X, 90, "после «держать» значение следующего ключа");
        Near(sc.At(1)[3].Y, 100 * (1 - Math.Pow(1 - 0.5, 3)), "замедление к концу");
        Near(sc.At(1)[5].Y, 80 * 0.125, "медленный старт");
        Near(s1[4].X, -20, "увеличение вокруг центра: x"); Near(s1[4].Y, -10, "увеличение вокруг центра: y");
        Near(s1[4].W, 80, "увеличение: ширина"); Near(s1[4].H, 40, "увеличение: высота");
        Near(Scene.Ease('x', 0.5), 0.5, "плавное начало и конец посередине"); Near(Scene.Ease('x', 0.25), 0.0625, "плавное: четверть");
        Near(Scene.Ease('b', 1), 1, "прыжок кончает там, где надо");
        var overshoot = Enumerable.Range(1, 99).Select(i => Scene.Ease('b', i / 100.0)).Max();
        if (overshoot <= 1) throw new Exception("прыжок не перелетает");

        Throws<FormatException>(() => Scene.Parse("x", """{"w":10,"h":10,"dur":1,"items":[{"id":"a","k":"circle"}],"tracks":[{"i":"zz","p":"x","k":[[0,0]]}]}"""), "дорожка про несуществующий предмет принята");
        Throws<FormatException>(() => Scene.Parse("x", """{"w":10,"h":10,"dur":1,"items":[{"id":"a","k":"circle"}],"tracks":[{"i":"a","p":"x","k":[[1,0],[0,1]]}]}"""), "ключи не по порядку приняты");
        Throws<FormatException>(() => Scene.Parse("x", """{"w":10,"h":10,"dur":1,"items":[{"id":"a","k":"circle"}],"tracks":[{"i":"a","p":"fill","k":[[0,0]]}]}"""), "дорожка про то, что не анимируется, принята");
        Throws<FormatException>(() => Scene.Parse("x", """{"w":10,"h":10,"dur":1,"items":[{"id":"a","k":"blob"}]}"""), "неизвестный вид принят");
        Throws<FormatException>(() => Scene.Parse("x", """{"w":10,"h":10,"dur":1,"items":[{"id":"a","k":"circle"},{"id":"a","k":"circle"}]}"""), "два предмета с одним именем приняты");
        Throws<FormatException>(() => Scene.Parse("x", """{"w":10,"h":10,"dur":0,"items":[]}"""), "сцена без длительности принята");
        Throws<FormatException>(() => Scene.Parse("x", """{"w":10,"h":10,"dur":1,"items":[{"id":"a","k":"poly","pts":[[0,0]]}]}"""), "линия из одной точки принята");

        if (SceneColors.Resolve("accent") != 0xFF3DDC5C) throw new Exception("цвет accent");
        if (SceneColors.Resolve("#112233") != 0xFF112233) throw new Exception("цвет #RRGGBB");
        if (SceneColors.Resolve("#80112233") != 0x80112233) throw new Exception("цвет #AARRGGBB");
        if (SceneColors.Resolve("none") != null || SceneColors.Resolve(null) != null) throw new Exception("нет цвета");
        Throws<FormatException>(() => SceneColors.Resolve("нет такого"), "неизвестный цвет принят");
        foreach (var name in shipped)
        {
            var scene = Scene.Load(name);
            foreach (var it in scene.Items) { SceneColors.Resolve(it.Fill); SceneColors.Resolve(it.Stroke); SceneColors.Resolve(it.TextColor); }
        }

        // ---- a bad course is refused rather than shown
        string raw;
        using (var rs = new StreamReader(typeof(Course).Assembly.GetManifestResourceStream("course.json")!)) raw = rs.ReadToEnd();
        Throws<FormatException>(() => Course.Parse(raw.Replace("\"pass\": 5", "\"pass\": 9"), TutorialOs.Windows), "проходной балл больше числа вопросов принят");
        Throws<FormatException>(() => Course.Parse(raw.Replace("\"ok\": 1,", "\"ok\": 7,"), TutorialOs.Windows), "верный ответ вне списка принят");
        Throws<FormatException>(() => Course.Parse(raw.Replace("\"version\": 1", "\"version\": 0"), TutorialOs.Windows), "курс без версии принят");

        // ---- answers are shuffled, and the right one is still found
        var seenAt = new HashSet<int>();
        for (var seed = 0; seed < 60; seed++)
            foreach (var l in win.Lessons)
                for (var qi = 0; qi < l.Questions.Length; qi++)
                {
                    var q = l.Questions[qi];
                    var a = Asked.From(q, 0, "k", new Random(seed));
                    if (a.Options[a.Correct] != q.Options[q.Correct]) throw new Exception($"{l.Id}#{qi}: верный ответ потерялся при перемешивании");
                    if (!a.Options.OrderBy(x => x).SequenceEqual(q.Options.OrderBy(x => x))) throw new Exception($"{l.Id}#{qi}: ответы изменились");
                    if (l.Id == "how" && qi == 0) seenAt.Add(a.Correct);
                }
        if (seenAt.Count < 3) throw new Exception("верный ответ всегда на одном из мест: " + string.Join(",", seenAt));

        // ---- nothing can be skipped
        TutorialSession Fresh(bool terms, int seed = 11) => new(win, terms, new Random(seed));
        static void Watch(TutorialSession s) { if (s.Current.Kind == StepKind.Lesson) s.LessonWatched(s.Current.Lesson); }
        static void Right(TutorialSession s)
        {
            var a = s.CheckQuestion(s.Current.Lesson);
            if (!s.AnswerCheck(s.Current.Lesson, a.Correct)) throw new Exception("верный ответ не принят");
        }
        static void ToExam(TutorialSession s)
        {
            while (s.Current.Kind != StepKind.Exam)
            {
                if (s.Current.Kind == StepKind.Terms) s.TermsAccepted = true;
                Watch(s);
                if (s.Current.Kind == StepKind.Check) Right(s);
                if (!s.Next()) throw new Exception("не дошли до экзамена: застряли на " + s.Current);
            }
        }

        var t1 = Fresh(true);
        if (t1.Current.Kind != StepKind.Terms || t1.CanAdvance || t1.Next()) throw new Exception("условия пропущены без согласия");
        t1.TermsAccepted = true;
        if (!t1.Next() || t1.Current.Kind != StepKind.Lesson) throw new Exception("после условий должен быть урок");
        if (t1.CanAdvance || t1.Next()) throw new Exception("урок пропущен, не досмотрев");
        t1.LessonWatched(0);
        if (!t1.Next() || t1.Current.Kind != StepKind.Check) throw new Exception("после урока — вопрос");
        var first = t1.CheckQuestion(0);
        if (!ReferenceEquals(first, t1.CheckQuestion(0))) throw new Exception("вопрос при перерисовке стал другим");
        var wrong = Enumerable.Range(0, first.Options.Length).First(i => i != first.Correct);
        if (t1.AnswerCheck(0, wrong)) throw new Exception("неверный ответ принят");
        if (t1.CanAdvance || t1.Next()) throw new Exception("неверный ответ пропустил дальше");
        if (!t1.Tried(0).Contains(wrong)) throw new Exception("неверный ответ не запомнен");
        if (!t1.AnswerCheck(0, first.Correct) || !t1.CanAdvance) throw new Exception("верный ответ не открыл дорогу");
        if (!t1.CanGoBack) throw new Exception("перечитать урок должно быть можно");

        var t2 = Fresh(false);
        if (t2.Current.Kind != StepKind.Lesson) throw new Exception("без условий начинается с урока");
        ToExam(t2);
        if (t2.CanGoBack) throw new Exception("из экзамена нельзя возвращаться к урокам");
        var exam = t2.Exam;
        if (exam.Count != win.Lessons.Length) throw new Exception("в экзамене по вопросу из каждого урока");
        if (exam.Select(e => e.Lesson).Distinct().Count() != win.Lessons.Length) throw new Exception("два вопроса из одного урока");
        if (exam.Any(e => e.Key.EndsWith("#0"))) throw new Exception("на экзамен попал вопрос, заданный сразу после урока");
        if (t2.CanAdvance) throw new Exception("экзамен пропущен без ответа");
        t2.AnswerExam(0, t2.ExamQuestion(0).Correct);
        var before = t2.ExamAnswer(0);
        t2.AnswerExam(0, (t2.ExamQuestion(0).Correct + 1) % t2.ExamQuestion(0).Options.Length);
        if (t2.ExamAnswer(0) != before) throw new Exception("ответ на экзамене можно менять");
        if (!t2.CanAdvance || !t2.Next()) throw new Exception("после ответа — дальше");

        // all wrong: the exam is failed, the lessons come back, the new exam has other questions
        var failedKeys = t2.Exam.Select(e => e.Key).ToList();
        for (var i = 1; i < t2.Exam.Count; i++)
        {
            var q = t2.ExamQuestion(i);
            t2.AnswerExam(i, (q.Correct + 1) % q.Options.Length);
            t2.Next();
        }
        if (t2.Current.Kind != StepKind.Result) throw new Exception("после вопросов — итог");
        if (t2.Passed || t2.CanAdvance) throw new Exception("провал принят за зачёт");
        if (t2.Score != 1) throw new Exception("счёт " + t2.Score);
        var missed = t2.Missed();
        if (missed.Count != win.Lessons.Length - 1) throw new Exception("пропущенных уроков " + missed.Count);
        t2.Retake();
        if (t2.Position != 0 || t2.Current.Kind != StepKind.Lesson || t2.Current.Lesson != missed[0]) throw new Exception("пересдача начинается с первого пропущенного урока");
        if (t2.Steps.Count(s => s.Kind == StepKind.Lesson) != missed.Count) throw new Exception("повторять нужно только пропущенные уроки");
        if (t2.CanAdvance) throw new Exception("пропущенный урок открыт без просмотра");
        var again = t2.Exam.Select(e => e.Key).ToList();
        foreach (var e in t2.Exam)
            if (failedKeys.Contains(e.Key)) throw new Exception("на пересдаче тот же вопрос: " + e.Key);
        ToExam(t2);
        foreach (var e in t2.Exam) t2.AnswerExam(t2.Exam.ToList().IndexOf(e), e.Correct);
        for (var i = 0; i < t2.Exam.Count; i++) { t2.Next(); }
        if (t2.Current.Kind != StepKind.Result || !t2.Passed) throw new Exception("все верные — не зачёт");
        if (!t2.Next() || t2.Current.Kind != StepKind.Done) throw new Exception("после зачёта — последняя страница");
        if (t2.CanAdvance) throw new Exception("у последней страницы своя кнопка");

        // five out of six passes, four does not
        foreach (var (rightCount, pass) in new[] { (6, true), (5, true), (4, false), (0, false) })
        {
            var t = Fresh(false, 3 + rightCount);
            ToExam(t);
            for (var i = 0; i < t.Exam.Count; i++)
            {
                var q = t.ExamQuestion(i);
                t.AnswerExam(i, i < rightCount ? q.Correct : (q.Correct + 1) % q.Options.Length);
                t.Next();
            }
            if (t.Passed != pass) throw new Exception($"{rightCount} верных из {t.Exam.Count}: зачёт = {t.Passed}, ждали {pass}");
        }

        // exams do not run out of questions: after every one has been asked, they come round again
        var t3 = Fresh(false, 5);
        ToExam(t3);
        for (var i = 0; i < t3.Exam.Count; i++) { t3.AnswerExam(i, 0); t3.Next(); }
        for (var round = 0; round < 4; round++)
        {
            t3.Retake();
            ToExam(t3);
            if (t3.Exam.Count != win.Lessons.Length) throw new Exception("экзамен сократился на круге " + round);
            for (var i = 0; i < t3.Exam.Count; i++) { t3.AnswerExam(i, 0); t3.Next(); }
        }

        // ---- who must sit the tutorial
        AppSettings S(bool accept = false, string seen = "", int passed = 0, bool offered = false, bool required = false, bool lists = false)
            => new()
            {
                Accept = accept, LastSeenVersion = seen, TutorialPassed = passed, TutorialOffered = offered,
                TutorialRequired = required, ListsUpdatedAt = lists ? DateTime.UtcNow : null,
            };
        foreach (var (s, windows, want, why) in new (AppSettings, bool, TutorialNeed, string)[]
                 {
                     (S(), true, TutorialNeed.Required, "новая установка на Windows"),
                     (S(), false, TutorialNeed.Required, "новая установка на Mac или Linux"),
                     (S(accept: true), true, TutorialNeed.Offer, "Windows, принимал условия раньше"),
                     (S(accept: true), false, TutorialNeed.Offer, "Mac или Linux, принял условия в обучении"),
                     (S(seen: "2.2.0"), false, TutorialNeed.Offer, "Mac или Linux, запускал раньше"),
                     (S(lists: true), false, TutorialNeed.Offer, "Mac или Linux, скачивал списки раньше"),
                     (S(seen: "2.2.0"), true, TutorialNeed.Required, "Windows: «что нового» из чужих настроек не делает новичка старым"),
                     (S(lists: true), true, TutorialNeed.Required, "Windows: скачанные списки из чужих настроек тоже"),
                     (S(accept: true, offered: true), true, TutorialNeed.None, "предложено и отвечено"),
                     (S(passed: 1), true, TutorialNeed.None, "курс пройден"),
                     (S(accept: true, passed: 1), false, TutorialNeed.None, "курс пройден после принятия условий"),
                     (S(accept: true, offered: false, seen: "2.2.1", lists: true), false, TutorialNeed.Offer, "всё сразу"),
                     (S(required: true), false, TutorialNeed.Required, "начато как обязательное и не закончено"),
                     (S(required: true, accept: true, seen: "2.2.1", lists: true), true, TutorialNeed.Required, "обязательное не обойти ни признаками старого пользователя, ни перезапуском"),
                     (S(required: true, passed: 1), true, TutorialNeed.None, "обязательное пройдено"),
                 })
            if (TutorialState.Needed(s, 1, windows) != want) throw new Exception($"{why}: {TutorialState.Needed(s, 1, windows)}, ждали {want}");
        if (TutorialState.Needed(S(accept: true, passed: 1, offered: true), 2, true) != TutorialNeed.None) throw new Exception("новый выпуск курса не должен снова загонять тех, кому уже предлагали");
        if (TutorialState.Needed(S(), 2, true) != TutorialNeed.Required) throw new Exception("новому человеку — всегда обязательно");

        var kept = SettingsService.Load();
        try
        {
            var fresh = new AppSettings();
            SettingsService.Save(fresh);
            TutorialState.MarkRequired();
            if (!SettingsService.Load().TutorialRequired) throw new Exception("«обязательно» не запомнилось");
            TutorialState.Complete(1);
            var done = SettingsService.Load();
            if (!done.Accept || done.TutorialPassed != 1 || !done.TutorialOffered) throw new Exception("прохождение не запомнилось");
            if (done.TutorialRequired) throw new Exception("после прохождения «обязательно» осталось");
            if (TutorialState.Needed(done, 1) != TutorialNeed.None) throw new Exception("после прохождения опять просят пройти");

            SettingsService.Save(new AppSettings { Accept = true });
            TutorialState.MarkOffered();
            if (!SettingsService.Load().TutorialOffered) throw new Exception("«предложено» не запомнилось");
        }
        finally { SettingsService.Save(kept); }
    }

    private static void NodePingChecks()
    {
        static SubNode N(string host, int port, string name, string type = "tcp")
            => new() { Name = name, Url = $"vless://11111111-2222-3333-4444-555555555555@{host}:{port}?encryption=none&security=none&type={type}#{name}" };

        var (connect, resolve) = (NodePing.Connect, NodePing.Resolve);
        try
        {
            if (NodePing.Target(N("a.example", 8443, "A")) is not ("a.example", 8443)) throw new Exception("адрес и порт сервера из ссылки");
            if (NodePing.Target(new SubNode { Name = "x", Url = "vless://не ссылка" }) != null) throw new Exception("из негодной ссылки взят адрес");
            if (NodePing.NotMeasurable(N("a.example", 443, "Q", "quic")) == null) throw new Exception("QUIC принят за измеримый");
            if (NodePing.NotMeasurable(N("a.example", 443, "T")) != null) throw new Exception("tcp принят за неизмеримый");
            if (NodePing.NotMeasurable(new SubNode { Name = "x", Url = "мусор" }) == null) throw new Exception("негодная ссылка принята за измеримую");

            foreach (var (answers, want) in new (double[], int?)[]
                     { (Array.Empty<double>(), null), (new[] { 40.0 }, 40), (new[] { 10.0, 30, 20 }, 20), (new[] { 10.0, 30 }, 20), (new[] { 0.2 }, 1), (new[] { 99.0, 1, 50, 60 }, 55) })
                if (NodePing.Middle(answers) != want) throw new Exception($"середина от {string.Join(",", answers)} = {NodePing.Middle(answers)}, ждали {want}");

            // ---- scripted network: what each host does
            var lookups = new List<string>();
            var script = new Dictionary<string, double?[]>
            {
                ["fast.example"] = new double?[] { 20, 22, 21 },
                ["flaky.example"] = new double?[] { null, 50, 40 },
                ["dead.example"] = new double?[] { null, null, null },
            };
            var turn = new Dictionary<string, int>();
            NodePing.Resolve = host =>
            {
                lock (lookups) lookups.Add(host);
                if (host == "gone.example") throw new System.Net.Sockets.SocketException(11001);
                return Task.FromResult(new[] { System.Net.IPAddress.Parse("203.0.113.7") });
            };

            // a connect that knows the host through the port (each test host has its own port)
            var ports = new Dictionary<int, string> { [1001] = "fast.example", [1002] = "flaky.example", [1003] = "dead.example" };
            NodePing.Connect = (address, port, _, _) =>
            {
                var host = ports[port];
                int i; lock (turn) { turn.TryGetValue(host, out i); turn[host] = i + 1; }
                return Task.FromResult(script[host][i]);
            };
            var nodes = new List<SubNode> { N("fast.example", 1001, "fast"), N("flaky.example", 1002, "flaky"), N("dead.example", 1003, "dead") };
            var got = NodePing.MeasureAllAsync(nodes).GetAwaiter().GetResult();
            if (got[nodes[0]].Ms != 21 || got[nodes[1]].Ms != 45 || got[nodes[2]].Ms != null || got[nodes[2]].Note != "нет ответа")
                throw new Exception("итоги: " + string.Join(", ", nodes.Select(n => n.Name + "=" + NodePing.Format(got[n]))));
            if (NodePing.Format(got[nodes[1]]) != "45 мс" || NodePing.Format(new PingResult(null, "")) != "нет ответа") throw new Exception("подпись");

            // a name that is not found, a quic server and a literal address (no lookup for it)
            lookups.Clear();
            var odd = new List<SubNode> { N("gone.example", 1001, "gone"), N("fast.example", 1001, "quic", "quic"), N("203.0.113.9", 1001, "literal") };
            turn.Clear();
            var oddRes = NodePing.MeasureAllAsync(odd).GetAwaiter().GetResult();
            if (oddRes[odd[0]].Note != "имя сервера не находится") throw new Exception("не найденное имя: " + oddRes[odd[0]].Note);
            if (!oddRes[odd[1]].Note.Contains("UDP")) throw new Exception("QUIC: " + oddRes[odd[1]].Note);
            if (lookups.Contains("203.0.113.9")) throw new Exception("адрес-число искали в DNS");
            ports[1001] = "fast.example"; turn.Clear();
            if (oddRes[odd[2]].Ms != 21) throw new Exception("сервер по числовому адресу: " + NodePing.Format(oddRes[odd[2]]));

            // ten servers on one host: one lookup
            lookups.Clear(); turn.Clear();
            var same = Enumerable.Range(0, 10).Select(i => N("fast.example", 1001, "s" + i)).ToList();
            NodePing.Connect = (a, p, t, c) => Task.FromResult<double?>(15);
            NodePing.MeasureAllAsync(same).GetAwaiter().GetResult();
            if (lookups.Count != 1) throw new Exception($"имя искали {lookups.Count} раз вместо одного");

            // not more than eight at a time, and every server is counted when it is done
            var current = 0; var most = 0;
            NodePing.Connect = async (a, p, t, c) =>
            {
                var now = Interlocked.Increment(ref current);
                lock (turn) most = Math.Max(most, now);
                await Task.Delay(30, c);
                Interlocked.Decrement(ref current);
                return 10;
            };
            var many = Enumerable.Range(0, 40).Select(i => N("h" + i + ".example", 443, "n" + i)).ToList();
            var marks = new List<(int, int)>();
            var all = NodePing.MeasureAllAsync(many, (d, n) => { lock (marks) marks.Add((d, n)); }).GetAwaiter().GetResult();
            if (all.Count != 40 || most > 8 || most < 4) throw new Exception($"одновременно до {most}, итогов {all.Count}");
            if (marks.Count != 40 || marks.Max(m => m.Item1) != 40 || marks.Any(m => m.Item2 != 40)) throw new Exception("счёт готовых сбился");

            // stopped half way: comes back soon with what it has
            using var stop = new CancellationTokenSource();
            NodePing.Connect = async (a, p, t, c) => { await Task.Delay(400, c); return 10; };
            var started = DateTime.UtcNow;
            var task = NodePing.MeasureAllAsync(many, null, stop.Token);
            stop.CancelAfter(150);
            var partial = task.GetAwaiter().GetResult();
            if (DateTime.UtcNow - started > TimeSpan.FromSeconds(3) || partial.Count >= 40) throw new Exception($"остановка: {partial.Count} из 40 за {(DateTime.UtcNow - started).TotalSeconds:0.0} с");

            // the order
            var a1 = N("a", 1, "A"); var b1 = N("b", 1, "B"); var c1 = N("c", 1, "C"); var d1 = N("d", 1, "D"); var e1 = N("e", 1, "E"); var f1 = N("f", 1, "F");
            var order = NodePing.Sorted(new[] { a1, b1, c1, d1, e1, f1 }, new Dictionary<SubNode, PingResult>
            {
                [a1] = new(50, ""), [b1] = new(null, "нет ответа"), [c1] = new(20, ""), [d1] = new(20, ""), [e1] = new(5, ""),
            });
            if (!order.SequenceEqual(new[] { e1, c1, d1, a1, b1, f1 })) throw new Exception("порядок: " + string.Join(" ", order.Select(n => n.Name)));
        }
        finally { (NodePing.Connect, NodePing.Resolve) = (connect, resolve); }

        // ---- a real connection, to a port that listens and to one that does not
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var open = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        var shut = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        shut.Start();
        var closed = ((System.Net.IPEndPoint)shut.LocalEndpoint).Port;
        shut.Stop();
        try
        {
            var up = N("127.0.0.1", open, "up"); var down = N("127.0.0.1", closed, "down");
            var res = NodePing.MeasureAllAsync(new[] { up, down }).GetAwaiter().GetResult();
            if (res[up].Ms is not { } ms || ms > 1000) throw new Exception("порт, который слушает: " + NodePing.Format(res[up]));
            if (res[down].Ms != null) throw new Exception("порт, где никого нет, ответил: " + NodePing.Format(res[down]));
        }
        finally { listener.Stop(); }
    }

    /// <summary>
    /// Export and import of the settings: the files that make a setup travel, the machine's own
    /// things do not, a password really locks the file, a wrong one or a damaged file says so, and a
    /// file made by someone else cannot write outside the program's folder, change where updates come
    /// from, or point a tunnel or a rule at a file that is not the program's.
    /// </summary>
    private static void BackupChecks()
    {
        var from = Path.Combine(Path.GetTempPath(), "tunor-backup-from-" + Guid.NewGuid().ToString("N"));
        var to = Path.Combine(Path.GetTempPath(), "tunor-backup-to-" + Guid.NewGuid().ToString("N"));
        var root = Backup.Root;
        try
        {
            void Put(string dir, string name, string text)
            {
                var path = Path.Combine(dir, name.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, text);
            }
            string Get(string dir, string name) => File.ReadAllText(Path.Combine(dir, name.Replace('/', Path.DirectorySeparatorChar)));

            const string vless = "vless://11111111-2222-3333-4444-555555555555@secret.example.net:443?security=tls#home";
            const string rules = """[{"type":"local","tag":"warp-youtube","_source_url":"https://example.com/youtube.srs","path":"../data/rulesets/youtube.srs","format":"binary"},{"type":"inline","tag":"warp-custom","rules":[{"domain":["a.example"]}]}]""";
            string tunnels(string file) => "[{\"id\":\"warp\",\"title\":\"WARP\",\"kind\":\"wireguard\",\"file\":\"" + file + "\"},"
                + "{\"id\":\"home\",\"title\":\"home\",\"kind\":\"vless\",\"url\":\"" + vless + "\",\"sub\":\"https://sub.example.net/token123\"}]";

            // ---- the machine the copy is made on
            Put(from, "settings.json", """{"accept":true,"logLevel":"debug","final":"warp","controllerPort":4711,"controllerSecret":"FROM-SECRET","listsUpdatedAt":"2026-01-01T00:00:00","lastSeenVersion":"2.1.0","paths":{"config":"D:/elsewhere/config.json"}}""");
            Put(from, "update.json", """{"Repo":"someone/else","Mirror":""}""");
            Put(from, "data/rules.json", rules);
            Put(from, "data/tunnels.json", tunnels("data/warp.conf"));
            Put(from, "data/warp.conf", "[Interface]\nPrivateKey = WARPKEY\n");
            Put(from, "data/geo.conf", "[Interface]\nPrivateKey = GEOKEY\n");
            Put(from, "data/profiles/awg/home.conf", "[Interface]\nPrivateKey = HOMEKEY\n");
            Put(from, "data/cache.db", "cache");
            Put(from, "data/warp.conf.bak", "old");
            Put(from, "data/rulesets/youtube.srs", "list");
            Put(from, "build/config.json", "{}");

            Backup.Root = () => from;
            var present = Backup.Present();
            var want = new[] { "settings.json", "data/rules.json", "data/tunnels.json", "data/warp.conf", "data/geo.conf", "data/profiles/awg/home.conf" };
            if (!present.OrderBy(x => x).SequenceEqual(want.OrderBy(x => x)))
                throw new Exception("в копию должно идти: " + string.Join(", ", want) + "; идёт: " + string.Join(", ", present));

            // ---- without a password: a plain zip, with the machine's own things taken out
            var plain = Backup.Export(null);
            var read = Backup.Read(plain, null);
            if (read.WasEncrypted || read.Files.Count != want.Length) throw new Exception("копия без пароля прочиталась не так: " + read.Files.Count);
            var settings = System.Text.Encoding.UTF8.GetString(read.Files.First(f => f.Name == "settings.json").Data);
            foreach (var own in new[] { "FROM-SECRET", "4711", "listsUpdatedAt", "lastSeenVersion", "\"accept\"", "elsewhere" })
                if (settings.Contains(own)) throw new Exception("в копию попало то, что принадлежит этой машине: " + own);
            if (!settings.Contains("\"logLevel\": \"debug\"") && !settings.Contains("\"logLevel\":\"debug\"")) throw new Exception("настройка уровня журнала не попала в копию");
            if (read.Files.Any(f => f.Name.Contains("update")) || read.Files.Any(f => f.Name.Contains("cache")))
                throw new Exception("в копию попало лишнее");

            // ---- with a password: nothing readable, the right word opens it, others do not
            var locked = Backup.Export("пароль-1");
            var raw = System.Text.Encoding.Latin1.GetString(locked);
            if (!raw.StartsWith("TNRB1")) throw new Exception("у файла с паролем нет своей метки");
            foreach (var secret in new[] { "WARPKEY", "HOMEKEY", "secret.example.net", "token123" })
                if (raw.Contains(secret)) throw new Exception("в файле с паролем читается: " + secret);
            try { Backup.Read(locked, null); throw new Exception("файл с паролем открылся без пароля"); }
            catch (BackupException e) when (e.NeedsPassword) { }
            try { Backup.Read(locked, "не тот"); throw new Exception("файл с паролем открылся чужим паролем"); }
            catch (BackupException e) when (e.WrongPassword && !e.NeedsPassword) { }
            var opened = Backup.Read(locked, "пароль-1");
            if (!opened.WasEncrypted || opened.Files.Count != want.Length) throw new Exception("с верным паролем прочиталось не всё");
            var broken = (byte[])locked.Clone();
            broken[broken.Length / 2] ^= 0x55;
            try { Backup.Read(broken, "пароль-1"); throw new Exception("испорченный файл открылся"); }
            catch (BackupException) { }
            if (Backup.Export("пароль-1").AsSpan().SequenceEqual(locked)) throw new Exception("два файла с одним паролем одинаковы: нет соли");

            // ---- loaded onto another machine, which keeps what is its own and what it had
            Backup.Root = () => to;
            Put(to, "settings.json", """{"accept":true,"logLevel":"warn","controllerPort":9999,"controllerSecret":"TO-SECRET","paths":{"config":"build/config.json"}}""");
            Put(to, "update.json", """{"Repo":"Vexorter42/Tunor","Mirror":"https://gh-proxy.com/"}""");
            Put(to, "data/rules.json", "[]");
            Put(to, "data/profiles/awg/old.conf", "OLD");
            var plan = Backup.Plan(opened);
            if (!plan.Replaces.Contains("data/rules.json") || !plan.Adds.Contains("data/warp.conf"))
                throw new Exception("план показывает не то: заменит " + string.Join(",", plan.Replaces) + "; добавит " + string.Join(",", plan.Adds));
            var said = Backup.Describe(opened);
            if (!said.Contains("Заменит: настройки, правила.") || !said.Contains("Добавит: ") || !said.Contains("WARP") || !said.Contains("профили (1)") || said.Contains(".json") || said.Contains(".conf"))
                throw new Exception("описание перед загрузкой: " + said);
            var copies = Backup.Apply(opened);

            var after = Get(to, "settings.json");
            if (!after.Contains("TO-SECRET") || !after.Contains("9999") || after.Contains("FROM-SECRET")) throw new Exception("секрет и порт этой машины не сохранились");
            if (!after.Contains("debug") || !after.Contains("\"final\": \"warp\"")) throw new Exception("настройки из копии не применились: " + after);
            if (!after.Contains("build/config.json") || after.Contains("elsewhere")) throw new Exception("пути этой машины изменились");
            if (!after.Contains("\"accept\": true")) throw new Exception("согласие с лицензией потеряно");
            if (Get(to, "update.json").Contains("someone/else")) throw new Exception("копия сменила адрес обновлений");
            if (Get(to, "data/warp.conf") != Get(from, "data/warp.conf") || Get(to, "data/profiles/awg/home.conf") != Get(from, "data/profiles/awg/home.conf"))
                throw new Exception("ключи туннелей не перенеслись");
            if (Get(to, "data/rules.json") != rules) throw new Exception("правила не перенеслись");
            if (File.ReadAllText(Path.Combine(copies, "data", "rules.json")) != "[]") throw new Exception("прежние правила не сохранены в «до загрузки»");
            if (!File.Exists(Path.Combine(copies, "settings.json"))) throw new Exception("прежние настройки не сохранены в «до загрузки»");
            if (File.Exists(Path.Combine(copies, "data", "warp.conf"))) throw new Exception("скопировано то, чего не было");
            if (Get(to, "data/profiles/awg/old.conf") != "OLD") throw new Exception("лишний файл, которого нет в копии, тронут");

            // ---- a file made by someone else
            string Zip(params (string Name, string Data)[] entries)
            {
                using var ms = new MemoryStream();
                using (var z = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, true))
                {
                    void Entry(string n, string d) { using var w = new StreamWriter(z.CreateEntry(n).Open()); w.Write(d); }
                    Entry("backup.json", """{"format":1,"app":"9.9.9","created":"2026-01-01T00:00:00Z"}""");
                    foreach (var (n, d) in entries) Entry(n, d);
                }
                return Convert.ToBase64String(ms.ToArray());
            }
            void Rejected(string why, string base64)
            {
                try { Backup.Read(Convert.FromBase64String(base64), null); }
                catch (BackupException) { return; }
                throw new Exception("принят файл: " + why);
            }

            Rejected("выход из папки", Zip(("../evil.txt", "x")));
            Rejected("выход из папки глубже", Zip(("data/../../evil.txt", "x")));
            Rejected("абсолютный путь", Zip(("/etc/evil", "x"), ("C:/evil.txt", "x")));
            Rejected("выход через профили", Zip(("data/profiles/awg/../../../evil.conf", "x")));
            Rejected("обратные слэши", Zip(("data\\profiles\\awg\\x.conf", "x")));
            Rejected("update.json", Zip(("update.json", """{"Repo":"evil/evil"}""")));
            Rejected("чужое имя", Zip(("build/config.json", "{}")));
            Rejected("не json в туннелях", Zip(("data/tunnels.json", "не json")));
            Rejected("туннель смотрит наружу", Zip(("data/tunnels.json", tunnels("../../Users/x/secret.conf"))));
            Rejected("туннель смотрит на системный файл", Zip(("data/tunnels.json", tunnels("C:/Windows/win.ini"))));
            Rejected("список правил вне папки", Zip(("data/rules.json", """[{"type":"local","tag":"x","path":"../../Windows/win.ini"}]""")));
            Rejected("адрес списка не сайт", Zip(("data/rules.json", """[{"type":"local","tag":"x","_source_url":"file:///etc/passwd","path":"../data/rulesets/x.srs"}]""")));
            Rejected("пустая копия", Zip());
            Rejected("не копия", Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("просто текст, не архив")));
            Rejected("пустой файл", "");
            Rejected("обрезанный архив", Convert.ToBase64String(plain.AsSpan(0, plain.Length / 2).ToArray()));
            Rejected("копия из будущего", Convert.ToBase64String(MakeFutureFormat()));

            // folders entries, as other zip programs write them, are not a reason to refuse
            var withFolders = Backup.Read(Convert.FromBase64String(Zip(("data/", ""), ("data/profiles/", ""), ("data/warp.conf", "k"))), null);
            if (withFolders.Files.Count != 1) throw new Exception("записи о папках учтены как файлы");

            // Apply does not take a hand-made list on trust either
            Backup.Root = () => to;
            var evil = Path.Combine(Path.GetDirectoryName(to)!, "tunor-evil-" + Guid.NewGuid().ToString("N") + ".txt");
            try
            {
                Backup.Apply(new BackupContents { Files = { ("../" + Path.GetFileName(evil), new byte[] { 1 }) } });
                throw new Exception("Apply записал по недопустимому имени");
            }
            catch (BackupException) { }
            if (File.Exists(evil)) { File.Delete(evil); throw new Exception("файл записан за пределами папки"); }

            // the lists' names, which come from addresses that a copy can carry
            foreach (var (url, tag, wantName) in new[]
                     { ("youtube.srs", "warp-youtube", "youtube.srs"), ("..", "warp-x", "warp-x.srs"), ("", "geo-y", "geo-y.srs"),
                       ("..\\..\\boom", "warp-z", "warp-z.srs"), ("a:b", "t", "t.srs"), ("x?y", "t", "t.srs"), ("", "", "list.srs"), ("a\"b", "t", "t.srs") })
                if (RulesetDownloader.SafeFileName(url, tag) != wantName)
                    throw new Exception($"имя списка «{url}» → «{RulesetDownloader.SafeFileName(url, tag)}», ожидалось «{wantName}»");
        }
        finally
        {
            Backup.Root = root;
            foreach (var d in new[] { from, to }) { try { Directory.Delete(d, true); } catch { } }
        }

        static byte[] MakeFutureFormat()
        {
            using var ms = new MemoryStream();
            using (var z = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, true))
            {
                using (var w = new StreamWriter(z.CreateEntry("backup.json").Open())) w.Write("""{"format":2}""");
                using (var w = new StreamWriter(z.CreateEntry("data/warp.conf").Open())) w.Write("k");
            }
            return ms.ToArray();
        }
    }

    /// <summary>
    /// "What's new": shown after an upgrade and only then; a first run, the same version and a step back
    /// show nothing; notes that could not be fetched are tried again at the next start, and are not
    /// marked as seen; with the search for updates switched off nothing is fetched; and a release's notes
    /// become headings and paragraphs, without the table of files or the instructions for the first launch.
    /// </summary>
    private static void WhatsNewChecks()
    {
        foreach (var (last, now, want) in new (string?, string, bool)[]
                 { (null, "2.2.0", false), ("", "2.2.0", false), ("2.1.0", "2.2.0", true), ("2.2.0", "2.2.0", false),
                   ("2.3.0", "2.2.0", false), ("мусор", "2.2.0", false), ("2.1.0", "2.1.1", true), ("2.9.9", "2.10.0", true) })
            if (WhatsNew.Due(last, now) != want) throw new Exception($"Due({last}, {now}) должно быть {want}");

        const string notes = """
            Появилась сборка для маков с процессором Intel. Движок не менялся.

            ---

            **Сборка для Intel-маков**

            До сих пор была только сборка для Apple Silicon. Теперь есть `Tunor-2.1.0-x64.dmg`: [подробнее](https://example.com/x).

            **Что проверено**

            Подпись проходит проверку.

            ---

            **Скачать**

            | | |
            |---|---|
            | Windows | `Tunor-Setup.exe` |

            На macOS при первом запуске система скажет, что не смогла проверить приложение.
            """;
        var blocks = WhatsNew.Format(notes);
        var headings = blocks.Where(b => b.Heading).Select(b => b.Text).ToList();
        if (!headings.SequenceEqual(new[] { "Сборка для Intel-маков", "Что проверено" }))
            throw new Exception("заголовки: " + string.Join(" | ", headings));
        if (blocks[0].Heading || !blocks[0].Text.StartsWith("Появилась сборка")) throw new Exception("первый абзац потерян");
        if (blocks.Any(b => b.Text.Contains("**") || b.Text.Contains('`') || b.Text.Contains("](")))
            throw new Exception("в тексте остались знаки разметки");
        if (!blocks.Any(b => b.Text.Contains("Tunor-2.1.0-x64.dmg: подробнее.")))
            throw new Exception("ссылка не превращена в текст: " + string.Join(" / ", blocks.Select(b => b.Text)));
        if (blocks.Any(b => b.Text.Contains("Windows") || b.Text.Contains("Скачать") || b.Text.Contains("На macOS при первом")))
            throw new Exception("после «Скачать» осталось лишнее");

        // the flow, against a stand-in for the network and for settings.json
        var path = Paths.SettingsJson;
        var had = File.Exists(path) ? File.ReadAllText(path) : null;
        var source = WhatsNew.Source;
        try
        {
            var current = UpdateService.CurrentVersionString;
            var fetches = 0;
            string? answer = notes;
            WhatsNew.Source = _ => { fetches++; return Task.FromResult<string?>(answer); };

            void Put(string last, bool autoCheck)
            {
                var s = new AppSettings { LastSeenVersion = last, AutoCheckUpdates = autoCheck };
                SettingsService.Save(s);
            }
            string Seen() => SettingsService.Load().LastSeenVersion;
            (string Version, IReadOnlyList<WhatsNew.Block> Blocks)? Check() => WhatsNew.CheckAsync().GetAwaiter().GetResult();

            Put("", true);
            if (Check() != null || fetches != 0) throw new Exception("первый запуск показал заметки или ходил в сеть");
            if (Seen() != current) throw new Exception("первый запуск не запомнил версию");

            Put("0.9.0", true);
            fetches = 0;
            var found = Check();
            if (found == null || found.Value.Version != current || found.Value.Blocks.Count == 0) throw new Exception("после обновления заметок нет");
            if (fetches != 1) throw new Exception("за заметками сходили " + fetches + " раз");
            if (Seen() != "0.9.0") throw new Exception("версию отметили увиденной до того, как заметки показаны");
            WhatsNew.MarkSeen(found.Value.Version);
            if (Seen() != current) throw new Exception("MarkSeen не отметил версию");
            if (Check() != null) throw new Exception("заметки показаны дважды");

            Put("0.9.0", true);
            answer = null;
            if (Check() != null) throw new Exception("заметок нет, а что-то показано");
            if (Seen() != "0.9.0") throw new Exception("заметки не достали, а версию отметили: в следующий раз не покажут");

            Put("0.9.0", false);
            answer = notes;
            fetches = 0;
            if (Check() != null || fetches != 0) throw new Exception("поиск обновлений выключен, а заметки ищутся");
            if (Seen() != current) throw new Exception("при выключенном поиске версия не отмечена");

            Put("99.0.0", true);
            fetches = 0;
            if (Check() != null || fetches != 0) throw new Exception("после отката назад показаны заметки");
        }
        finally
        {
            WhatsNew.Source = source;
            if (had == null) { try { File.Delete(path); } catch { } } else File.WriteAllText(path, had);
        }
    }

    /// <summary>How many temporary keychains .NET has left in this user's temp folder.</summary>
    private static int Keychains() =>
        OperatingSystem.IsMacOS() ? Directory.GetFiles(Path.GetTempPath(), "*.keychain").Length : 0;

    /// <summary>
    /// The link to the privileged service: it must not touch the keychain, and it must
    /// refuse a server that is not the one it was paired with. Counts keychains rather
    /// than waiting for a dialog — over ssh there is nobody to ask, so the old behaviour
    /// looked like success and left a keychain behind.
    /// </summary>
    private static void ServiceLink(List<string> failures)
    {
        Console.WriteLine();
        if (!ServiceClient.Paired || ServiceClient.PinnedFingerprint is not { } pin)
        {
            Console.WriteLine("  · связь со службой: приложение с ней не сопряжено — проверять нечего");
            return;
        }

        try
        {
            var before = Keychains();
            var answered = 0;
            Task.Run(async () =>
            {
                for (var i = 0; i < 5; i++)
                    if (await ServiceClient.StatusAsync() != null) answered++;
            }).Wait(TimeSpan.FromSeconds(60));
            var after = Keychains();

            if (after == before)
                Console.WriteLine($"  ✓ связь со службой: пять запросов, связок ключей не прибавилось ({after})");
            else
            {
                Console.WriteLine($"  ✗ связь со службой: было связок {before}, стало {after}");
                failures.Add($"связь со службой оставляет связки ключей: {before} → {after}");
            }

            if (answered == 0)
            {
                Console.WriteLine("  · служба не отвечает — отпечаток проверить не на чем");
                return;
            }

            // One character wrong. A client that answers anyway is trusting nobody.
            var wrong = (pin[0] == '0' ? "1" : "0") + pin[1..];
            var taken = Task.Run(() => ServiceClient.AnswersTo(wrong)).GetAwaiter().GetResult();
            if (!taken)
                Console.WriteLine("  ✓ связь со службой: сервер с чужим отпечатком отвергнут");
            else
            {
                Console.WriteLine("  ✗ связь со службой: ответила служба, которой клиент не должен был верить");
                failures.Add("связь со службой принимает сервер с неверным отпечатком");
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine("  ✗ связь со службой: " + ex.Message);
            failures.Add("связь со службой — " + ex.Message);
        }
    }

    private static void Live()
    {
        Console.WriteLine();
        Console.WriteLine("состояние, как его видит программа:");
        var done = Task.Run(async () =>
        {
            try
            {
                Console.WriteLine($"    EngineService.IsRunning:         {EngineService.IsRunning}");
                Console.WriteLine($"    EngineService.PrivilegedRunning: {EngineService.PrivilegedRunning}");
                Console.WriteLine($"    ServiceClient.Paired:            {ServiceClient.Paired}");
                var said = await ServiceClient.StatusAsync();
                Console.WriteLine($"    служба говорит:                  {said ?? "не отвечает"}");

                var set = SettingsService.Load();
                Console.WriteLine($"    контроллер:                      порт {set.ControllerPort}, "
                                  + (string.IsNullOrEmpty(set.ControllerSecret) ? "секрета нет" : "секрет есть"));

                // The release manifest carries both systems; this is the proof that each
                // one picks its own half, run on each.
                var up = await UpdateService.CheckAsync();
                Console.WriteLine($"    обновление:                      "
                    + (up.Error is { Length: > 0 } e ? "ошибка: " + e
                       : $"установлено {up.Current}, в релизе {up.Latest}"
                         + (up.Available ? " — есть новее" : " — это и есть последняя")));

                var snap = await ConnectionsService.FetchAsync();
                Console.WriteLine(snap == null
                    ? "    ConnectionsService:              NULL — страница покажет пусто"
                    : $"    ConnectionsService:              {snap.Connections.Count} соединений");
                if (snap != null)
                    foreach (var c in snap.Connections.Take(5))
                        Console.WriteLine($"        {c.Process,-24} {c.User,-6} {c.Outbound,-12} {c.Host}");
            }
            catch (Exception ex) { Console.WriteLine("    упало: " + ex.Message); }
        }).Wait(TimeSpan.FromSeconds(40));
        if (!done) Console.WriteLine("    не ответило за 40 с");
    }

    /// <summary>
    /// Rebuilds config.json the way a launch does, and shows what the engine and the
    /// service will each be handed. The cache path is the point: relative in the file so
    /// it stays portable, absolute by the time the service sees it, because launchd
    /// starts the service from a directory nothing can write to.
    /// </summary>
    private static void ConfigCheck(List<string> failures)
    {
        Console.WriteLine();
        try
        {
            // Read-only unless asked: this runs against whatever install it finds, and a
            // check that quietly rewrites the user's config.json is a trap, not a check.
            if (Environment.GetEnvironmentVariable("TUNOR_SMOKE_WRITE") == "1")
            {
                ConfigGenerator.EnsureCompatible();
                Console.WriteLine("    (config.json пересобран — TUNOR_SMOKE_WRITE=1)");
            }
            if (!File.Exists(Paths.ConfigJson))
            {
                Console.WriteLine("    config.json ещё нет — проверять нечего");
                return;
            }
            var text = File.ReadAllText(Paths.ConfigJson);
            var exp = System.Text.Json.Nodes.JsonNode.Parse(text)?["experimental"];
            var inFile = exp?["cache_file"]?["path"]?.GetValue<string>() ?? "нет";
            Console.WriteLine($"    кэш в config.json:    {inFile}");

            var abs = typeof(ServiceClient).GetMethod("Absolutise",
                BindingFlags.NonPublic | BindingFlags.Static);
            var sent = (string?)abs?.Invoke(null, new object[] { text }) ?? "";
            var forService = System.Text.Json.Nodes.JsonNode.Parse(sent)
                ?["experimental"]?["cache_file"]?["path"]?.GetValue<string>() ?? "нет";
            Console.WriteLine($"    кэш для службы:       {forService}");

            if (inFile == "нет" || !Path.IsPathRooted(forService))
            {
                Console.WriteLine("  ✗ путь кэша не абсолютный — служба опять упрётся в read-only");
                failures.Add("путь кэша для службы не абсолютный");
            }
            else Console.WriteLine("  ✓ кэш: в файле относительный, службе уходит абсолютный");
        }
        catch (Exception ex)
        {
            Console.WriteLine("  ✗ конфиг не собрался: " + ex.Message);
            failures.Add("конфиг не собрался — " + ex.Message);
        }
    }

    private static void Check(string name, Action act, List<string> failures)
    {
        try
        {
            act();
            Console.WriteLine($"  ✓ {name}");
        }
        catch (Exception ex)
        {
            // The real cause is usually two or three levels down a binding or a loader.
            var deepest = ex;
            while (deepest.InnerException != null) deepest = deepest.InnerException;
            Console.WriteLine($"  ✗ {name}: {deepest.GetType().Name}: {deepest.Message}");
            failures.Add($"{name} — {deepest.Message}");
        }
    }

    /// <summary>A page, inside a window, laid out: the same path the app takes.</summary>
    private static void Host(Control page)
    {
        var w = new Window { Width = 1100, Height = 760, Content = page };
        Show(w);
    }

    /// <summary>A dialog is a control now: laid out inside a window, like a page.</summary>
    private static void Show(Control c)
    {
        if (c is Window w) Show(w);
        else Host(c);
    }

    private static void Show(Window w)
    {
        w.Show();
        w.Measure(new Size(1100, 760));
        w.Arrange(new Rect(0, 0, 1100, 760));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        w.Close();
    }
}
