// ILION Setup 0.4.8 — NoExcuse-FG (versodv, github.com/versodv/noexcuse-fg): generación de fotogramas ML de FSR 4 para RDNA 2, 3 y 4.
// Permiso escrito de su autor (issue 6 de su repositorio, 2026-12-23): se descarga SIN modificar de sus Releases oficiales, con crédito,
// enlace y licencia. Setup no lleva ninguno de sus archivos ni los vuelve a publicar.
// Lo que falta se prepara en este PC, con el guion de su autor y sin tocar ningún juego:
//   · fsr402_core.dll: la FSR Frame Generation 4.0.2 oficial de AMD, la misma que ya va en la base de ILION.
//   · Los programas de sombreado de RDNA 2 y RDNA 3 salen de esa DLL (setup_shaders.ps1 + compilador DXC de Microsoft). RDNA 4 no los usa.
//   · ilion_provider.ini: archivo propio de ILION que le dice qué necesita este generador (misc/CustomProviderManifest.h en ILION).
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace Ilion.Client;

public static class NoExcuseFg
{
    public const string Folder = @"OptiScaler\custom\NoExcuse-FG";
    public const string CoreSha = "e6843252f58b0341a0d80f6a20bc0d840643ee95bc48c22cac08745344577bb6";
    private const string CoreInGame = @"OptiScaler\amd_fidelityfx_framegeneration_dx12.dll";
    private static readonly Uri CoreUrl = new("https://raw.githubusercontent.com/GPUOpen-LibrariesAndSDKs/FidelityFX-SDK/v2.4.0/Kits/FidelityFX/signedbin/amd_fidelityfx_framegeneration_dx12.dll");
    // El mismo compilador que descargaría el guion de su autor, aquí con su huella comprobada
    private static readonly Uri DxcUrl = new("https://github.com/microsoft/DirectXShaderCompiler/releases/download/v1.8.2502/dxc_2025_02_20.zip");
    private const string DxcSha = "70b1913a1bfce4a3e1a5311d16246f4ecdf3a3e613abec8aa529e57668426f85";
    /// <summary>Programas que usa cada arquitectura y los primeros bytes que ILION exige.</summary>
    private static readonly (string File, string Magic)[] Shaders = [("rdna3_island.bin", "R3IS"), ("rdna2_shaders.bin", "R2SH")];

    /// <summary>¿Hacen falta los programas de RDNA 2/3? Solo sobran cuando la única Radeon reconocida es RDNA 4.</summary>
    public static bool NeedsShaders(IEnumerable<string?> archs)
    {
        var known = archs.OfType<string>().ToArray();
        return !known.Contains("rdna4") || known.Any(a => a is "rdna2" or "rdna3");
    }

    /// <summary>Deja en la caché la carpeta tal como va en el juego. Los programas se construyen una vez por versión.</summary>
    public static async Task<ModDownload> PrepareAsync(HttpClient http, ModDownload download, string dataDirectory, string exeDir, bool shaders, IProgress<string>? progress, CancellationToken token)
    {
        dataDirectory = Path.GetFullPath(dataDirectory); // el guion corre en otra carpeta
        string Source(string name) => download.Files.Where(f => f.Replace('\\', '/').Split('/')[^1].Equals(name, StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f.Length).Select(f => Path.GetFullPath(Path.Combine(download.Folder, f))).FirstOrDefault() ?? throw new InvalidDataException($"El paquete de NoExcuse-FG no trae {name}: no se instala.");
        var dll = Source("amd_fidelityfx_framegeneration_dx12.dll");
        var license = Source("LICENSE");
        var settings = Source("rdna3_mlfg.ini");
        var script = Source("setup_shaders.ps1");

        var core = await CoreAsync(http, dataDirectory, exeDir, progress, token);
        var package = Path.GetFullPath(Path.GetDirectoryName(download.Folder)!);
        var cache = Path.Combine(package, "programas");
        if (shaders && !Shaders.All(s => HasMagic(Path.Combine(cache, s.File), s.Magic)))
            await BuildAsync(http, dataDirectory, script, core, cache, progress, token);

        var ready = Path.Combine(package, "preparado");
        if (Directory.Exists(ready)) Directory.Delete(ready, true);
        var root = Directory.CreateDirectory(Path.Combine(ready, Folder)).FullName;
        var target = Directory.CreateDirectory(Path.Combine(root, "dlssg")).FullName;
        File.Copy(dll, Path.Combine(target, "nvngx_dlssg.dll")); // sin modificar, con el nombre que carga OptiScaler
        File.Copy(core, Path.Combine(target, "fsr402_core.dll"));
        if (shaders) foreach (var (file, _) in Shaders) File.Copy(Path.Combine(cache, file), Path.Combine(target, file));
        File.WriteAllText(Path.Combine(target, "rdna3_mlfg.ini"), Settings(File.ReadAllText(settings)), new UTF8Encoding(false));
        File.Copy(license, Path.Combine(root, "LICENSE-NoExcuse.txt"));
        File.WriteAllText(Path.Combine(root, "ilion_provider.ini"), Manifest(download.Tag, ComponentUpdateService.Sha256(dll)), new UTF8Encoding(false));
        return new(download.Tag, ready, [.. Directory.EnumerateFiles(ready, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(ready, f))]);
    }

    /// <summary>Sus ajustes de partida con ILION: el multiplicador lo elige ILION (empieza en ×2) y el límite VRR automático queda apagado.
    /// Son dos valores de su archivo de configuración, que el usuario puede cambiar.</summary>
    public static string Settings(string original) =>
        Regex.Replace(Regex.Replace(original, @"(?m)^FrameGenMode=\w+", "FrameGenMode=2"), @"(?m)^AutoVrrCap=\d+", "AutoVrrCap=2");

    /// <summary>Lo que ILION tiene que saber de este generador. No es un archivo de NoExcuse-FG.</summary>
    public static string Manifest(string tag, string dllSha) => $"""
        ; Written by ILION Setup, read by ILION 1.5.6 before loading NoExcuse-FG. This file isn't part of NoExcuse-FG.
        ; NoExcuse-FG by versodv: https://github.com/versodv/noexcuse-fg (license in LICENSE-NoExcuse.txt)
        [Provider]
        Version = {tag.TrimStart('v')}
        DllSha256 = {dllSha.ToLowerInvariant()}
        Gpu = rdna2,rdna3,rdna4

        [Requires]
        1 = AMD FSR Frame Generation 4.0.2 | fsr402_core.dll;%LOCALAPPDATA%\RDNA3-MLFG\fsr402_core.dll | sha256={CoreSha}
        2 = RDNA 3 shader pack | rdna3_island.bin;%LOCALAPPDATA%\RDNA3-MLFG\rdna3_island.bin | magic=52334953 | gpu=rdna3
        3 = RDNA 2 shader pack | rdna2_shaders.bin;%LOCALAPPDATA%\RDNA3-MLFG\rdna2_shaders.bin | magic=52325348 | gpu=rdna2

        [Compat]
        ; Its bridge configures AMD's library without a swapchain and without saying so: every frame came out as a copy of the current one
        FfxNoSwapchain = fsr402_core.dll
        ; It never answers Streamline whether to show each frame, and Streamline could drop them all: ILION answers for it
        WriteDisableInterpolation = 1
        ; It never fills the rendered frame Streamline shows, so old ones came back between the new ones: ILION fills it
        WriteOutputReal = 1

        [Menu]
        Hide = FSR 4 ML Frame Generation;NoExcuse-FG — Multi-Frame Generation;Live:;FG Mode;Auto Target Monitor Hz;Target Output FPS;VRR Cap;Manual VRR Hz;Tear-Free

        """.ReplaceLineEndings("\r\n");

    private static bool HasMagic(string file, string magic)
    {
        if (!File.Exists(file)) return false;
        using var s = File.OpenRead(file);
        var head = new byte[4];
        return s.Length > 100_000 && s.ReadAtLeast(head, 4, false) == 4 && Encoding.ASCII.GetString(head) == magic;
    }

    /// <summary>La DLL oficial de AMD: la del propio juego (base de ILION), la ya guardada o la del GitHub de AMD. Siempre la misma huella.</summary>
    private static async Task<string> CoreAsync(HttpClient http, string dataDirectory, string exeDir, IProgress<string>? progress, CancellationToken token)
    {
        var cached = Path.Combine(dataDirectory, "Packages", "AMD", CoreSha[..16], "amd_fidelityfx_framegeneration_dx12.dll");
        foreach (var file in new[] { Path.GetFullPath(Path.Combine(exeDir, CoreInGame)), cached })
            if (File.Exists(file) && ComponentUpdateService.Sha256(file).Equals(CoreSha, StringComparison.OrdinalIgnoreCase)) return file;
        progress?.Report("Descargando la FSR Frame Generation 4.0.2 oficial de AMD…");
        await FetchAsync(http, CoreUrl, CoreSha, cached, token);
        return cached;
    }

    private static async Task BuildAsync(HttpClient http, string dataDirectory, string script, string core, string output, IProgress<string>? progress, CancellationToken token)
    {
        var dxcFolder = Path.Combine(dataDirectory, "Packages", "DXC", DxcSha[..16]);
        var dxc = Path.Combine(dxcFolder, "bin", "x64", "dxc.exe");
        if (!File.Exists(dxc))
        {
            var zip = Path.Combine(dxcFolder, "dxc.zip");
            if (!File.Exists(zip) || !ComponentUpdateService.Sha256(zip).Equals(DxcSha, StringComparison.OrdinalIgnoreCase))
            {
                progress?.Report("Descargando el compilador de shaders de Microsoft (DXC)…");
                await FetchAsync(http, DxcUrl, DxcSha, zip, token);
            }
            System.IO.Compression.ZipFile.ExtractToDirectory(zip, dxcFolder, overwriteFiles: true);
            File.Delete(zip);
            if (!File.Exists(dxc)) throw new InvalidDataException("El paquete de DXC de Microsoft no trae dxc.exe.");
        }
        progress?.Report("Preparando los programas de NoExcuse-FG para tu GPU (alrededor de un minuto, una sola vez)…");
        var partial = output + ".parcial";
        if (Directory.Exists(partial)) Directory.Delete(partial, true);
        Directory.CreateDirectory(partial);
        var powershell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        // Los mismos parámetros que admite su autor: sin ventanas y sin escribir fuera de esta carpeta de la caché
        var info = new ProcessStartInfo(powershell) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, WorkingDirectory = Path.GetDirectoryName(script)! };
        foreach (var a in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script, "-OrigDll", core, "-DxcPath", dxc, "-OutDir", partial, "-Jobs", Math.Clamp(Environment.ProcessorCount / 2, 2, 8).ToString(), "-NoCacheCopy", "-NoGui" })
            info.ArgumentList.Add(a);
        info.Environment.Remove("PSModulePath"); // heredada de PowerShell 7, el 5.1 no encuentra sus propios módulos
        var log = new StringBuilder();
        using var process = Process.Start(info) ?? throw new InvalidOperationException("No se pudo iniciar PowerShell.");
        process.StandardInput.Close();
        void Line(string? l)
        {
            if (l is null) return;
            lock (log) log.AppendLine(l);
            if (Regex.IsMatch(l, @"^\[\d\w?/\d\]")) progress?.Report("NoExcuse-FG: " + l.Trim());
        }
        process.OutputDataReceived += (_, e) => Line(e.Data);
        process.ErrorDataReceived += (_, e) => Line(e.Data);
        process.BeginOutputReadLine(); process.BeginErrorReadLine();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(20));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException) { try { process.Kill(true); } catch (InvalidOperationException) { } throw; }
        if (process.ExitCode != 0 || !Shaders.All(s => HasMagic(Path.Combine(partial, s.File), s.Magic)))
        {
            string tail; lock (log) tail = string.Join("\n", log.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).TakeLast(8));
            throw new InvalidOperationException($"El preparador de NoExcuse-FG no terminó bien (código {process.ExitCode}). No se instala.\n" + tail);
        }
        if (Directory.Exists(output)) Directory.Delete(output, true);
        Directory.Move(partial, output);
    }

    private static async Task FetchAsync(HttpClient http, Uri url, string sha, string file, CancellationToken token)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var partial = file + ".parcial";
        using (var net = await http.GetStreamAsync(url, token))
        using (var output = File.Create(partial)) await net.CopyToAsync(output, token);
        if (!ComponentUpdateService.Sha256(partial).Equals(sha, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(partial);
            throw new InvalidDataException($"{Path.GetFileName(file)}: la huella SHA-256 no coincide con la aprobada: descartado.");
        }
        File.Move(partial, file, overwrite: true);
    }
}
