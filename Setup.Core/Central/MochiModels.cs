// ILION Setup 0.4.5 — Neural Rendering de ILION (Mochizuki, DLSSNR-AMD de mochizuki0323, MIT).
// El paquete de ILION trae solo lo que es MIT: el plugin, sus datos, su herramienta de extracción y las diferencias de pesos de las
// redes «Optimized» (cada entrada XOR la de NVIDIA: no contienen pesos de NVIDIA). Los pesos de NVIDIA NUNCA se descargan ni se publican:
// se sacan aquí, en el PC del usuario, de SU nvngx_dlssnr.dll firmada por NVIDIA, con la herramienta del propio Mochizuki, igual que hace
// su install.ps1, y cada resultado se comprueba por SHA-256 con los valores que fija el paquete (modelos.json).
// Se hace una vez por PC: los modelos quedan en la caché de Setup y las siguientes instalaciones (otro juego, otra versión) los reutilizan.
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ilion.Client;

/// <summary>Qué fija el paquete: la versión de nvngx_dlssnr.dll de la que salen los modelos y la huella de cada uno.</summary>
public sealed record MochiModelSpec(
    [property: JsonPropertyName("nvngx")] string NvngxVersion,
    [property: JsonPropertyName("extraer")] Dictionary<string, string> Extracted,
    [property: JsonPropertyName("diferencias")] Dictionary<string, MochiDelta> Deltas)
{
    /// <summary>Huellas de la DLL admitidas (Setup 0.4.6). Si el paquete no las trae, las que conoce Setup.</summary>
    [JsonPropertyName("nvngx_sha256")] public string[]? NvngxSha256 { get; init; }
}

/// <summary>Una red «Optimized»: su archivo de diferencias (en el paquete), la red de NVIDIA a la que se aplica y la huella del resultado.</summary>
public sealed record MochiDelta(
    [property: JsonPropertyName("de")] string From,
    [property: JsonPropertyName("archivo")] string File,
    [property: JsonPropertyName("sha256")] string Sha256);

public static class MochiModels
{
    /// <summary>Carpeta del paquete con la herramienta, las diferencias y modelos.json (no se copia al juego).</summary>
    public const string ToolsFolder = "modelos";
    /// <summary>Destino de los modelos en el juego (ILION los enlaza en la versión activa).</summary>
    public const string GameFolder = @"ILION\NR\Mochizuki\Modelos";

    /// <summary>La ventana de Setup la fija al arrancar: pide al usuario su nvngx_dlssnr.dll cuando no se encuentra en el PC.
    /// Recibe el texto de la pregunta y devuelve la ruta elegida (null = cancelado). Null en las pruebas: no se pregunta.</summary>
    public static Func<string, string?>? AskForDll { get; set; }

    /// <summary>La nvngx_dlssnr.dll 310.9.16 que acepta dlssnr_extract_model.exe de Mochizuki 0.1.0-hotfix: comprueba la huella del
    /// archivo ENTERO y rechaza cualquier otra compilación (sale con código 1). La 310.8.0 no se admite a propósito: solo trae una red.</summary>
    public static readonly string[] KnownNvngxSha256 = ["2bc19bc09a7b89dd44f73e2ac0108fcc586e2154bdd0830f242f4f040e28789f"];

    public static MochiModelSpec ReadSpec(string packageRoot)
    {
        var json = Path.Combine(packageRoot, ToolsFolder, "modelos.json");
        if (!File.Exists(json)) throw new InvalidDataException("El paquete de Neural Rendering no trae modelos.json.");
        return JsonSerializer.Deserialize<MochiModelSpec>(File.ReadAllText(json)) ?? throw new InvalidDataException("modelos.json no es válido.");
    }

    /// <summary>La DLL de NVIDIA que sirve: exactamente la versión que fija el paquete y firmada por NVIDIA.</summary>
    public static ModDependency Dll(MochiModelSpec spec) => new("nvngx_dlssnr.dll", "DLSS Neural Rendering de NVIDIA " + spec.NvngxVersion, "NVIDIA",
        $"De ella salen las redes de Neural Rendering, en tu PC (solo se leen sus datos; nunca se carga ni se ejecuta). NVIDIA no la publica suelta: viene con los juegos que traen DLSS Neural Rendering.")
    {
        MinVersion = spec.NvngxVersion, BelowVersion = NextPatch(spec.NvngxVersion), Signer = "NVIDIA Corporation",
        Sha256 = spec.NvngxSha256 is { Length: > 0 } listed ? listed : KnownNvngxSha256,
    };

    private static string NextPatch(string version)
    {
        var parts = version.Split('.');
        parts[^1] = (int.Parse(parts[^1]) + 1).ToString();
        return string.Join('.', parts);
    }

    /// <summary>Deja los modelos en «root»\ILION\NR\Mochizuki\Modelos (la copia del paquete que se instala). Devuelve el registro.</summary>
    public static async Task<string> BuildAsync(string root, string dataDirectory, string exeDir, IEnumerable<string> gameRoots,
        IProgress<string>? progress, CancellationToken token)
    {
        var spec = ReadSpec(root);
        var log = new StringBuilder();
        var all = spec.Extracted.Select(e => (Name: e.Key, Sha: e.Value)).Concat(spec.Deltas.Select(d => (Name: d.Key, Sha: d.Value.Sha256))).ToArray();
        var cache = Path.Combine(dataDirectory, "NR-Modelos", spec.NvngxVersion);
        Directory.CreateDirectory(cache);
        bool Good(string name, string sha) { var p = Path.Combine(cache, name); return File.Exists(p) && ComponentUpdateService.Sha256(p).Equals(sha, StringComparison.OrdinalIgnoreCase); }

        if (!all.All(m => Good(m.Name, m.Sha)))
        {
            // 1) Las redes de NVIDIA, de la DLL del usuario
            if (!spec.Extracted.All(e => Good(e.Key, e.Value)))
            {
                var rejected = new List<string>();
                var dll = FindDll(spec, exeDir, dataDirectory, gameRoots, token, rejected, log)
                          ?? Ask(spec, dataDirectory)
                          ?? throw new InvalidDataException($"Falta la nvngx_dlssnr.dll {spec.NvngxVersion} exacta de NVIDIA. " +
                                                            "Sin ella no se pueden construir las redes de Neural Rendering en tu PC. ILION no puede incluirla y NVIDIA no la publica suelta: " +
                                                            "viene con los juegos que traen DLSS Neural Rendering, y solo vale esa compilación exacta (no basta con que diga «310.9.16»). " +
                                                            $"Cópiala en {Path.Combine(dataDirectory, "NVIDIA")} o elígela cuando Setup la pida, y vuelve a instalar." +
                                                            (rejected.Count == 0 ? "" : "\n\nCopias encontradas que no valen:\n" + string.Join("\n", rejected.Take(6))));
                log.AppendLine("nvngx_dlssnr.dll: " + dll);
                progress?.Report("Extrayendo las redes de NVIDIA de tu nvngx_dlssnr.dll (en tu PC)…");
                var tool = Path.Combine(root, ToolsFolder, "dlssnr_extract_model.exe");
                if (!File.Exists(tool)) throw new InvalidDataException("El paquete no trae dlssnr_extract_model.exe.");
                var work = Path.Combine(cache, "extraccion-" + Guid.NewGuid().ToString("N")[..8]);
                Directory.CreateDirectory(work);
                try
                {
                    var code = await Run(tool, [dll, work], log, token);
                    if (code != 0)
                    {
                        // La herramienta rechaza la DLL por su huella (lo que Setup ya comprueba, por si un paquete fijara otra)
                        if (log.ToString().Contains("This is not nvngx_dlssnr", StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException($"La nvngx_dlssnr.dll elegida ({dll}) no es la compilación exacta {spec.NvngxVersion} que acepta Mochizuki. " +
                                                           "Hace falta la de un juego que traiga DLSS Neural Rendering en esa versión.\n" + Tail(log));
                        throw new InvalidOperationException($"La extracción de las redes falló (código {code}).\n" + Tail(log));
                    }
                    foreach (var (name, sha) in spec.Extracted)
                    {
                        var made = Path.Combine(work, name);
                        if (!File.Exists(made)) throw new InvalidOperationException($"La extracción no produjo {name}.\n" + Tail(log));
                        if (!ComponentUpdateService.Sha256(made).Equals(sha, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException($"{name} no tiene la huella esperada: esa nvngx_dlssnr.dll no es la {spec.NvngxVersion}. No se instala nada.");
                        File.Move(made, Path.Combine(cache, name), overwrite: true);
                    }
                }
                finally { try { Directory.Delete(work, true); } catch (IOException) { } }
            }
            // 2) Las redes «Optimized» de Mochizuki: la de NVIDIA más su archivo de diferencias
            foreach (var (name, delta) in spec.Deltas)
            {
                token.ThrowIfCancellationRequested();
                if (Good(name, delta.Sha256)) continue;
                progress?.Report($"Preparando {Path.GetFileNameWithoutExtension(name)}…");
                var bytes = ApplyDelta(File.ReadAllBytes(Path.Combine(cache, delta.From)), File.ReadAllBytes(Path.Combine(root, ToolsFolder, delta.File)));
                var outPath = Path.Combine(cache, name);
                File.WriteAllBytes(outPath, bytes);
                if (!ComponentUpdateService.Sha256(outPath).Equals(delta.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(outPath);
                    throw new InvalidDataException($"{name} no tiene la huella esperada (paquete incompleto). No se instala nada.");
                }
            }
        }
        else log.AppendLine("Redes ya construidas en este PC: " + cache);

        // 3) En la copia del paquete que se instala
        var target = Path.Combine(root, GameFolder);
        Directory.CreateDirectory(target);
        foreach (var (name, _) in all)
        {
            var dst = Path.Combine(target, name);
            if (File.Exists(dst)) File.Delete(dst);
            File.Copy(Path.Combine(cache, name), dst);
        }
        log.AppendLine("Redes listas: " + string.Join(", ", all.Select(a => a.Name)));
        return log.ToString();
    }

    /// <summary>Una nvngx_dlssnr.dll válida (versión, firma de NVIDIA y huella exacta) en el juego, en la carpeta NVIDIA de Setup, en los demás
    /// juegos del PC o en Descargas, Escritorio y Documentos. Una copia mala que Setup guardó antes se descarta (si no, «Verificar y reparar»
    /// la volvería a usar siempre). «rejected» recibe las copias encontradas que no valen, con el motivo.</summary>
    public static string? FindDll(MochiModelSpec spec, string exeDir, string dataDirectory, IEnumerable<string> gameRoots, CancellationToken token,
        List<string>? rejected = null, StringBuilder? log = null)
    {
        var dep = Dll(spec);
        var stored = Path.Combine(dataDirectory, "NVIDIA", "nvngx_dlssnr.dll");
        foreach (var direct in new[] { Path.Combine(exeDir, "nvngx_dlssnr.dll"), stored })
        {
            if (!File.Exists(direct)) continue;
            if (ModRequirements.Problem(dep, direct) is not { } why) return direct;
            rejected?.Add($"{direct}: {why}");
            if (direct == stored)
            {
                try { File.Delete(stored); log?.AppendLine("Descartada la copia guardada por Setup (no era la compilación exacta): " + why); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
        var roots = gameRoots.Concat(UserFolders()).Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var found = ModRequirements.FindLocalCopy(dep, roots, null, token);
        if (found is null && rejected is not null)
            foreach (var root in roots)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 6, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Offline };
                    foreach (var f in Directory.EnumerateFiles(root, "nvngx_dlssnr.dll", options))
                        if (ModRequirements.Problem(dep, f) is { } why) rejected.Add($"{f}: {why}");
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        return found;
    }

    /// <summary>Descargas, Escritorio y Documentos del usuario: donde suele dejar una DLL que alguien le pasó.</summary>
    public static IEnumerable<string> UserFolders()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(profile)) yield return Path.Combine(profile, "Downloads");
        foreach (var folder in new[] { Environment.SpecialFolder.Desktop, Environment.SpecialFolder.MyDocuments })
            if (Environment.GetFolderPath(folder) is { Length: > 0 } path) yield return path;
    }

    /// <summary>Pregunta al usuario (si la ventana lo permite). Una DLL válida se guarda en la carpeta NVIDIA de Setup para no volver a pedirla.</summary>
    private static string? Ask(MochiModelSpec spec, string dataDirectory)
    {
        if (AskForDll is null) return null;
        var dep = Dll(spec);
        var chosen = AskForDll($"Elige tu nvngx_dlssnr.dll {spec.NvngxVersion} de NVIDIA (la traen los juegos con DLSS Neural Rendering)");
        if (chosen is null) return null;
        if (ModRequirements.Problem(dep, chosen) is { } why) throw new InvalidDataException(why);
        var keep = Path.Combine(dataDirectory, "NVIDIA", "nvngx_dlssnr.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(keep)!);
        File.Copy(chosen, keep, overwrite: true);
        return keep;
    }

    /// <summary>delta_weights «apply» de Mochizuki (New-DeltaWeights de su install.ps1): cada entrada del archivo de diferencias es XOR de la
    /// entrada del paquete de NVIDIA del mismo nombre; una entrada que el paquete no tiene («nivel/nombre») se AÑADE, XOR la entrada «nombre».</summary>
    public static byte[] ApplyDelta(byte[] pack, byte[] d)
    {
        if (Encoding.ASCII.GetString(pack, 0, 8) != "NRMODEL1") throw new InvalidDataException("No es un paquete de modelo de Mochizuki.");
        var countPack = BitConverter.ToUInt32(pack, 8);
        var index = new Dictionary<string, (long Off, long Size)>(StringComparer.Ordinal);
        var at = 16;
        for (var k = 0; k < countPack; k++)
        {
            var n = (int)BitConverter.ToUInt32(pack, at);
            index[Encoding.UTF8.GetString(pack, at + 4, n)] = ((long)BitConverter.ToUInt64(pack, at + 4 + n), (long)BitConverter.ToUInt64(pack, at + 12 + n));
            at += 4 + n + 16;
        }
        var indexEnd = at;
        if (Encoding.ASCII.GetString(d, 0, 8) != "NRXDIFF1") throw new InvalidDataException("No es un archivo de diferencias de pesos.");
        var count = BitConverter.ToUInt32(d, 8);
        byte[]? orig = null;
        long p = 12;
        for (var k = 0; k < count; k++)
        {
            var n = (int)BitConverter.ToUInt32(d, (int)p);
            if (!index.ContainsKey(Encoding.UTF8.GetString(d, (int)p + 4, n))) { orig = (byte[])pack.Clone(); break; }
            p += 4 + n + 8 + (long)BitConverter.ToUInt64(d, (int)p + 4 + n);
        }
        var added = new List<(string Name, byte[] Bytes)>();
        p = 12;
        for (var k = 0; k < count; k++)
        {
            var n = (int)BitConverter.ToUInt32(d, (int)p);
            var name = Encoding.UTF8.GetString(d, (int)p + 4, n);
            var size = (long)BitConverter.ToUInt64(d, (int)p + 4 + n);
            p += 4 + n + 8;
            if (!index.TryGetValue(name, out var entry))
            {
                var slash = name.IndexOf('/');
                var baseName = slash >= 0 ? name[(slash + 1)..] : "";
                if (!index.TryGetValue(baseName, out var b) || b.Size != size) throw new InvalidDataException($"{name}: entrada añadida sin {baseName} de {size} bytes.");
                var bytes = new byte[size];
                for (long i = 0; i < size; i++) bytes[i] = (byte)(orig![b.Off + i] ^ d[p + i]);
                added.Add((name, bytes));
            }
            else
            {
                if (entry.Size != size) throw new InvalidDataException($"{name}: no está en el paquete con {size} bytes.");
                for (long i = 0; i < size; i++) pack[entry.Off + i] ^= d[p + i];
            }
            p += size;
        }
        if (p != d.Length) throw new InvalidDataException($"El archivo de diferencias tiene {d.Length - p} bytes de más.");
        if (added.Count == 0) return pack;
        var grow = (ulong)added.Sum(e => 4 + Encoding.UTF8.GetByteCount(e.Name) + 16);
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms);
        bw.Write(pack, 0, 8); bw.Write((uint)(countPack + added.Count)); bw.Write(pack, 12, 4);
        at = 16;
        for (var k = 0; k < countPack; k++)
        {
            var n = (int)BitConverter.ToUInt32(pack, at);
            bw.Write(pack, at, 4 + n);
            bw.Write(BitConverter.ToUInt64(pack, at + 4 + n) + grow);
            bw.Write(BitConverter.ToUInt64(pack, at + 12 + n));
            at += 4 + n + 16;
        }
        var end = (ulong)pack.Length + grow;
        foreach (var (name, bytes) in added)
        {
            var nb = Encoding.UTF8.GetBytes(name);
            bw.Write((uint)nb.Length); bw.Write(nb); bw.Write(end); bw.Write((ulong)bytes.Length); end += (ulong)bytes.Length;
        }
        bw.Write(pack, indexEnd, pack.Length - indexEnd);
        foreach (var (_, bytes) in added) bw.Write(bytes);
        bw.Flush();
        return ms.ToArray();
    }

    /// <summary>Al quitar el Neural Rendering de un juego: lo que ILION crea al usarlo y que la instalación no escribió (el enlace dlssnr-amd
    /// del juego, sus ajustes y registro, los modelos enlazados dentro de cada versión y la marca de primera configuración). El enlace se
    /// retira como enlace: nunca se borra a través de él.</summary>
    public static string[] CleanAfterRemoval(string exeDir)
    {
        var done = new List<string>();
        var link = Path.Combine(exeDir, "dlssnr-amd");
        try
        {
            var info = new DirectoryInfo(link);
            if (info.Exists && info.Attributes.HasFlag(FileAttributes.ReparsePoint)) { info.Delete(); done.Add("dlssnr-amd (enlace)"); }
        }
        catch (IOException) { }
        foreach (var f in new[] { "dlssnr-amd.ini", "dlssnr-amd.log", "dlssnr-amd.ini.ilion-tmp" })
        {
            var path = Path.Combine(exeDir, f);
            try { if (File.Exists(path)) { File.Delete(path); done.Add(f); } } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        var root = Path.Combine(exeDir, "ILION", "NR", "Mochizuki");
        if (Directory.Exists(root))
        {
            foreach (var version in Directory.EnumerateDirectories(root))
            {
                var data = Path.Combine(version, "dlssnr-amd");
                if (!Directory.Exists(data)) continue;
                foreach (var bin in Directory.EnumerateFiles(data, "*.bin", SearchOption.TopDirectoryOnly))
                    try { File.Delete(bin); done.Add(Path.GetRelativePath(exeDir, bin)); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
            var marker = Path.Combine(root, "ilion-configurado.txt");
            try { if (File.Exists(marker)) { File.Delete(marker); done.Add(Path.GetRelativePath(exeDir, marker)); } } catch (IOException) { }
        }
        return [.. done];
    }

    /// <summary>Tras actualizar: carpetas de versión sin su plugin (las retiró la actualización) que solo conservan lo que ILION enlazó al
    /// usarlas. Se borran sus modelos enlazados y las carpetas vacías; el enlace del juego, si apuntaba allí, se retira (ILION lo recrea).</summary>
    public static string[] CleanStaleVersions(string exeDir)
    {
        var done = new List<string>();
        var root = Path.Combine(exeDir, "ILION", "NR", "Mochizuki");
        if (!Directory.Exists(root)) return [];
        foreach (var version in Directory.EnumerateDirectories(root))
        {
            if (Path.GetFileName(version).Equals("Modelos", StringComparison.OrdinalIgnoreCase) || File.Exists(Path.Combine(version, "dlssnr-amd.asi"))) continue;
            try
            {
                var link = new DirectoryInfo(Path.Combine(exeDir, "dlssnr-amd"));
                if (link.Exists && link.LinkTarget is { } target &&
                    Path.GetFullPath(target).StartsWith(Path.GetFullPath(version), StringComparison.OrdinalIgnoreCase)) { link.Delete(); done.Add("dlssnr-amd (enlace)"); }
                var data = Path.Combine(version, "dlssnr-amd");
                if (Directory.Exists(data))
                    foreach (var bin in Directory.EnumerateFiles(data, "*.bin", SearchOption.TopDirectoryOnly)) { File.Delete(bin); done.Add(Path.GetRelativePath(exeDir, bin)); }
                foreach (var dir in Directory.EnumerateDirectories(version, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length).Append(version))
                    if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return [.. done];
    }

    private static async Task<int> Run(string exe, IEnumerable<string> args, StringBuilder log, CancellationToken token)
    {
        var info = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
        foreach (var a in args) info.ArgumentList.Add(a);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("No se pudo iniciar la herramienta de extracción.");
        process.StandardInput.Close();
        void Line(string? l) { if (l is null) return; lock (log) log.AppendLine(l); }
        process.OutputDataReceived += (_, e) => Line(e.Data);
        process.ErrorDataReceived += (_, e) => Line(e.Data);
        process.BeginOutputReadLine(); process.BeginErrorReadLine();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException) { try { process.Kill(true); } catch (InvalidOperationException) { } throw; }
        return process.ExitCode;
    }

    private static string Tail(StringBuilder log) => string.Join("\n", log.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).TakeLast(8));
}

internal static class NativeLinks
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    internal static extern bool CreateHardLinkW(string link, string target, IntPtr security);
}
