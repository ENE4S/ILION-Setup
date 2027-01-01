// ILION Setup 0.5.0 — D4R (countervolts, github.com/countervolts/d4r, GPL-3.0): DLSS 4 y DLSS 4.5 en Radeon RX 7000 y RX 9000.
// Se descarga SIN modificar de su publicación oficial. Necesita archivos de NVIDIA que Setup no lleva ni reparte: los descarga de NVIDIA
// el instalador de su autor, y solo después de que la persona acepte las licencias de NVIDIA en Setup (Accepted).
// Ese instalador trabaja aquí sobre una carpeta de preparación, nunca sobre el juego: el resultado se copia después como cualquier otro
// mod (operación restaurable) y el OptiScaler.ini del usuario no se toca. Su Frame Generation, el FSR RR y OptiPatcher quedan fuera:
// en ILION la generación de fotogramas y el Ray Reconstruction los hacen otros.
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace Ilion.Client;

public static class D4rPlugin
{
    public const string Folder = @"OptiScaler\plugins";
    public const string DlssLicense = "https://github.com/NVIDIA/DLSS/blob/v310.9.16/LICENSE.txt";
    public const string DriverLicense = "https://www.nvidia.com/en-us/drivers/nvidia-license/";
    /// <summary>Lo que ocupa prepararlo por primera vez: descargas, modelos y las dos copias.</summary>
    private const long NeededBytes = 5L << 30;

    /// <summary>La persona ha aceptado las licencias de NVIDIA en este Setup. Sin eso (o sin los archivos ya en el PC) no se descarga nada.</summary>
    public static bool Accepted { get; set; }

    /// <summary>La carpeta del propio D4R, compartida con el instalador de su autor: lo que se descarga o construye sirve para todos los juegos.</summary>
    private static string Cache => Environment.GetEnvironmentVariable("D4R_HOME") is { Length: > 0 } home ? home
        : Environment.GetEnvironmentVariable("D4R_CACHE_DIR") is { Length: > 0 } cache ? cache
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "d4r");

    /// <summary>¿Ya están en el PC los tres archivos de NVIDIA (de otra instalación)? Su instalador comprueba la huella de cada uno.</summary>
    public static bool NvidiaReady => new[] { "nvngx_dlss.dll", "nvngx_dlssd.dll", "_nvngx.dll" }.All(f => File.Exists(Path.Combine(Cache, "nvidia", f)));

    /// <summary>¿Hay que preguntar antes de instalar estos mods?</summary>
    public static bool NeedsConsent(IEnumerable<InstallableMod> mods) => !Accepted && !NvidiaReady && mods.Any(m => m.D4r);

    /// <summary>Del paquete y de su instalador, lo que no hace falta en el juego: guiones, su Python, las herramientas y los registros.</summary>
    public static bool Skip(string relative)
    {
        var r = relative.Replace('/', '\\');
        return !(r.Equals("d4r.asi", StringComparison.OrdinalIgnoreCase) || r.StartsWith(@"d4r\", StringComparison.OrdinalIgnoreCase))
            || Regex.IsMatch(r, @"^d4r\\(python|tools)\\|\.(cmd|ps1|log|pyc)$|^d4r\\(plugin-install\.txt|installed-files\.sha256|package-files\.sha256|d4r\.ini\.default)$|\.backup\.", RegexOptions.IgnoreCase);
    }

    public static async Task<ModDownload> PrepareAsync(ModDownload download, string exeDir, string gpuKey, IProgress<string>? progress, CancellationToken token)
    {
        var script = Path.GetFullPath(Path.Combine(download.Folder, "install.ps1"));
        if (!File.Exists(script) || !File.Exists(Path.Combine(download.Folder, "d4r.asi"))) throw new InvalidDataException("El paquete de D4R no trae su instalador: no se instala.");
        var package = Path.GetFullPath(Path.GetDirectoryName(download.Folder)!);
        var ready = Path.Combine(package, "preparado");
        var stamp = Path.Combine(package, "preparado.txt");
        if (!(File.Exists(stamp) && File.ReadAllText(stamp) == gpuKey && File.Exists(Path.Combine(ready, Folder, "d4r.asi"))))
        {
            if (!Accepted && !NvidiaReady) throw new InvalidOperationException("DLSS para AMD necesita archivos de NVIDIA: acepta sus licencias para descargarlos.");
            foreach (var path in new[] { package, Cache })
                if (new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!).AvailableFreeSpace < NeededBytes)
                    throw new IOException($"Hacen falta 5 GB libres en {Path.GetPathRoot(Path.GetFullPath(path))} para preparar DLSS para AMD.");
            var engine = OptiScalerInstaller.Proxies.Select(p => Path.Combine(exeDir, p)).FirstOrDefault(p => File.Exists(p) && OptiScalerInstaller.EditionOf(p) == OptiEdition.Ilion)
                ?? throw new InvalidOperationException("DLSS para AMD va encima de ILION: instálalo primero en este juego.");
            File.Delete(stamp);
            var work = Path.Combine(package, "trabajo");
            if (Directory.Exists(work)) Directory.Delete(work, true);
            Directory.CreateDirectory(Path.Combine(work, "OptiScaler"));
            File.Copy(engine, Path.Combine(work, "dxgi.dll")); // su instalador comprueba que OptiScaler admite plugins
            File.WriteAllText(Path.Combine(work, "OptiScaler.ini"), "[Upscalers]\r\nDx12Upscaler=auto\r\n\r\n[Plugins]\r\nPath=auto\r\nLoadAsiPlugins=auto\r\n");
            await RunAsync(script, work, progress, token);
            var plugins = Path.Combine(work, Folder);
            var wrong = new[] { "d4r.asi", @"d4r\nvngx.dll", @"d4r\nvngx_dlss.dll", @"d4r\nvngx_dlssd.dll", @"d4r\ngx\_nvngx.dll" }.Where(f => !File.Exists(Path.Combine(plugins, f))).ToArray();
            if (wrong.Length > 0) throw new InvalidOperationException("El instalador de D4R terminó, pero falta " + string.Join(", ", wrong) + ". No se instala.");
            if (Directory.Exists(ready)) Directory.Delete(ready, true);
            Directory.CreateDirectory(Path.Combine(ready, "OptiScaler"));
            Directory.Move(plugins, Path.Combine(ready, Folder));
            Directory.Delete(work, true);
            File.WriteAllText(stamp, gpuKey);
        }
        var root = Path.Combine(ready, Folder);
        return new(download.Tag, ready, [.. Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Where(f => !Skip(Path.GetRelativePath(root, f))).Select(f => Path.GetRelativePath(ready, f))]);
    }

    private static async Task RunAsync(string script, string game, IProgress<string>? progress, CancellationToken token)
    {
        progress?.Report("Preparando DLSS para AMD con el instalador de su autor…");
        var powershell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        var info = new ProcessStartInfo(powershell) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, WorkingDirectory = Path.GetDirectoryName(script)! };
        foreach (var a in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script, "-NoFrameGeneration", "-NoFsrRr", "-NoOptiPatcher", "-GamePath", game }) info.ArgumentList.Add(a);
        info.Environment.Remove("PSModulePath"); // heredada de PowerShell 7, el 5.1 no encuentra sus propios módulos
        var log = new StringBuilder(); var failedModels = false;
        using var process = Process.Start(info) ?? throw new InvalidOperationException("No se pudo iniciar PowerShell.");
        process.StandardInput.Close();
        void Line(string? l)
        {
            if (string.IsNullOrWhiteSpace(l)) return;
            lock (log) log.AppendLine(l);
            if (l.Contains("were not built")) failedModels = true;
            progress?.Report("D4R: " + l.Trim());
        }
        process.OutputDataReceived += (_, e) => Line(e.Data);
        process.ErrorDataReceived += (_, e) => Line(e.Data);
        process.BeginOutputReadLine(); process.BeginErrorReadLine();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromHours(3)); // 1 GB con una conexión lenta
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException) { try { process.Kill(true); } catch (InvalidOperationException) { } throw; }
        if (process.ExitCode == 0 && !failedModels) return;
        string tail; lock (log) tail = string.Join(" ", log.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()).TakeLast(6));
        throw new InvalidOperationException($"El instalador de D4R no terminó bien (código {process.ExitCode}): no se instala. {tail}");
    }

    /// <summary>Lo que se muestra en la ventana de progreso para cada línea de su instalador (en inglés).</summary>
    public static (string Stage, string Message) Describe(string line) =>
        line.Contains("driver", StringComparison.OrdinalIgnoreCase) && line.Contains("ownload") ? ("Descargando", "Descargando el controlador de NVIDIA (casi 1 GB, una sola vez)")
        : line.Contains("Downloading") ? ("Descargando", "Descargando los archivos de DLSS de NVIDIA")
        : ("Compilando", "Preparando los modelos de DLSS para tu GPU (varios minutos la primera vez)");
}
