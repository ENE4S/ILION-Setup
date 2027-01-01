// Pruebas de ILION Setup en un laboratorio aislado. Nunca escribe en juegos reales: el «juego» es una carpeta del laboratorio.
// Uso: Setup.Tests <carpeta-de-laboratorio> <paquete-ILION-de-referencia> [--sin-red]
#pragma warning disable CA1416
using System.Net;
using System.Text.Json;
using Ilion.Client;
using Ilion.Setup;

var lab = Path.GetFullPath(args[0]);
var reference = Path.GetFullPath(args[1]);
var noNetwork = args.Contains("--sin-red");
// La versión de Setup que se prueba (la ventana la toma de su ensamblado): sin ella, las entradas con «setupMinimo» no tendrían receta
SetupEngine.SetupVersion = System.Xml.Linq.XDocument.Load(Path.Combine(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..")), "Setup", "Setup.csproj")).Descendants("Version").First().Value;
var fuente = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
var fails = 0; var count = 0;
void Check(bool ok, string what) { count++; Console.WriteLine($"[{(ok ? "OK" : "FALLO")}] {what}"); if (!ok) fails++; }
string[] Snap(string d) => Directory.Exists(d) ? [.. Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(d, f) + "|" + ComponentUpdateService.Sha256(f)).Order()] : [];

var baseJson = File.ReadAllText(Path.Combine(fuente, "Manifiestos", "base-congelada.json"));
var catalogJson = File.ReadAllText(Path.Combine(fuente, "Setup", "Assets", "catalogo-2.json"));
var baseManifest = Manifests.Parse<BaseManifest>(baseJson);
var catalog = Manifests.Parse<Catalog>(catalogJson);
Manifests.PublicKey = File.ReadAllText(Path.Combine(fuente, "Setup", "Assets", "clave-publica.txt")).Trim();
var referenceBefore = Snap(reference);

// Diagnóstico: Setup.Tests <lab> <paquete> --reparar <carpeta-de-datos> → instala como un usuario, cambia archivos de la base y prueba «Sustituir lo distinto»
if (Array.IndexOf(args, "--reparar") is var ri and > 0)
{
    var rData = Path.GetFullPath(args[ri + 1]);
    var rEngine = new SetupEngine(rData, new HttpClient(), baseManifest, catalog);
    var rRoot = Path.Combine(lab, "JuegoReparar");
    if (Directory.Exists(rRoot)) { foreach (var f in Directory.EnumerateFiles(rRoot, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal); Directory.Delete(rRoot, true); }
    var rDir = Directory.CreateDirectory(Path.Combine(rRoot, "bin", "x64")).FullName;
    var rExe = Path.Combine(rDir, "JuegoReparar.exe");
    File.Copy(Path.Combine(reference, "OptiScaler", "plugins", "OptiPatcher.asi"), rExe);
    var rManual = new ManualSource(Path.Combine(rData, "manual-reparar.json")); rManual.Add(rExe);
    var rGame = rManual.Scan().Games.Single(x => x.Executable == rExe);
    var rArch = Gpu.Load(File.OpenRead(Path.Combine(fuente, "Setup", "Assets", "arquitecturas.json"))).Arquitecturas.Single(a => a.Id == "rdna3");
    var inst = await rEngine.NewInstallAsync(rGame, rDir, rEngine.RemoteEngine, "dxgi.dll", new HashSet<string> { "streamline", "variantes" }, [], rArch, [reference], null, default);
    Console.WriteLine($"Instalación: {(inst.Error ?? "correcta")}");
    // Diferencias típicas: un plugin de otra versión, una variante de FSR 4 cambiada, un archivo de Streamline y uno de la base
    foreach (var rel in new[] { @"OptiScaler\plugins\OptiPatcher.asi", @"ILION\Escaladores\FSR4\Lossy\amd_fidelityfx_upscaler_dx12.dll", @"OptiScaler\streamline\sl.common.dll", @"OptiScaler\libxess.dll" })
        File.AppendAllText(Path.Combine(rDir, rel), "x");
    File.Delete(Path.Combine(rDir, @"OptiScaler\libxell.dll"));
    if (args.Contains("--solo-lectura")) foreach (var rel in new[] { @"OptiScaler\libxess.dll", @"OptiScaler\streamline\sl.common.dll" })
        File.SetAttributes(Path.Combine(rDir, rel), FileAttributes.ReadOnly); // como los que salen de algunos .rar/.7z o de copias antiguas
    var before = rEngine.Verify(rGame, rDir, OptiScalerDetection.Inspect(rRoot, rExe));
    Console.WriteLine($"Antes: {before.Count(i => i.Area == "Base" && i.State == Level.Warn)} distintos, {before.Count(i => i.Area == "Base" && i.Detail == "Falta.")} faltan");
    foreach (var replace in new[] { false, true })
        try
        {
            var op = await rEngine.RepairBaseAsync(rGame, rDir, replace, [reference], null, default);
            Console.WriteLine($"Reparar (sustituir distinto: {replace}): {op?.Label ?? "nada que hacer"}");
        }
        catch (Exception e) { Console.WriteLine($"EXCEPCIÓN ({replace}): {e.GetType().FullName}: {e.Message}\n{e.StackTrace}"); }
    var after = rEngine.Verify(rGame, rDir, OptiScalerDetection.Inspect(rRoot, rExe));
    Console.WriteLine($"Después: {after.Count(i => i.Area == "Base" && i.State != Level.Ok)} sin corregir: {string.Join(", ", after.Where(i => i.Area == "Base" && i.State != Level.Ok).Select(i => i.What))}");
    return 0;
}

// Diagnóstico: Setup.Tests <lab> <paquete> --nr-delta <red-de-NVIDIA.bin> <diferencias.delta> <sha256-esperado> → comprueba el puerto de
// delta_weights de Mochizuki (las redes «Optimized» se construyen en el PC del usuario y deben salir idénticas bit a bit)
if (Array.IndexOf(args, "--nr-delta") is var di and > 0)
{
    var built = MochiModels.ApplyDelta(File.ReadAllBytes(args[di + 1]), File.ReadAllBytes(args[di + 2]));
    var sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(built));
    var ok = sha.Equals(args[di + 3], StringComparison.OrdinalIgnoreCase);
    Console.WriteLine($"[{(ok ? "OK" : "FALLO")}] {Path.GetFileName(args[di + 2])}: {built.Length} bytes, SHA {sha}");
    return ok ? 0 : 1;
}

// Diagnóstico: Setup.Tests <lab> <paquete> --firmas <carpeta> → descarga los manifiestos publicados en GitHub y dice si su firma es válida
if (Array.IndexOf(args, "--firmas") is var fi and > 0)
{
    using var fhttp = new HttpClient();
    foreach (var note in await RemoteManifests.RefreshAsync(fhttp, Path.GetFullPath(args[fi + 1]), default)) Console.WriteLine("FIRMA: " + note);
    var fb = Manifests.Choose<BaseManifest>(baseJson, Path.Combine(Path.GetFullPath(args[fi + 1]), "base-congelada.json"), m => m.Date, m => m.Format);
    Console.WriteLine($"Base elegida: {fb.Origin} · ILION {fb.Manifest.Engine.Version}");
    return 0;
}

// Diagnóstico: Setup.Tests <lab> <paquete> --lote <carpeta-de-datos> id1,id2,…  → instala esos mods en un juego del laboratorio e imprime cada fallo
if (Array.IndexOf(args, "--lote") is var li and > 0)
{
    var loteData = Path.GetFullPath(args[li + 1]);
    var ids = args[li + 2].Split(',');
    var loteEngine = new SetupEngine(loteData, new HttpClient(), baseManifest, catalog);
    var loteRoot = Path.Combine(lab, "JuegoLote");
    if (Directory.Exists(loteRoot)) Directory.Delete(loteRoot, true);
    var loteDir = Directory.CreateDirectory(Path.Combine(loteRoot, "bin", "x64")).FullName;
    var loteExe = Path.Combine(loteDir, "JuegoLote.exe");
    File.Copy(Path.Combine(reference, File.Exists(Path.Combine(reference, "OptiScaler", "plugins", "OptiPatcher.asi")) ? @"OptiScaler\plugins\OptiPatcher.asi" : "dxgi.dll"), loteExe); // cualquier PE sirve de «juego»
    var loteManual = new ManualSource(Path.Combine(loteData, "manual-lote.json"));
    loteManual.Add(loteExe);
    var loteGame = loteManual.Scan().Games.Single(x => x.Executable == loteExe);
    var archs = Gpu.Load(File.OpenRead(Path.Combine(fuente, "Setup", "Assets", "arquitecturas.json")));
    var reqs = ids.Select(id => new BatchRequest(SetupEngine.RecipeFor(catalog.Mods.Single(m => m.Id == id))!)).ToList();
    var r = await loteEngine.NewInstallAsync(loteGame, loteDir, loteEngine.RemoteEngine, "dxgi.dll", new HashSet<string> { "streamline", "variantes" }, reqs,
        archs.Arquitecturas.Single(a => a.Id == "rdna3"), [reference], new Sync<ModProgress>(p => { if (p.Stage is not "Descargando") Console.WriteLine($"   · {p.Mod} {p.Stage} {p.Message} {p.Detail}"); }), default);
    Console.WriteLine($"ERROR GENERAL: {r.Error ?? "-"}");
    foreach (var ok in r.Mods?.Installed ?? []) Console.WriteLine($"INSTALADO: {ok}");
    foreach (var (mod, why) in r.Mods?.Failed ?? []) Console.WriteLine($"FALLO: {mod}: {why}");
    foreach (var p in r.Mods?.Pending ?? []) Console.WriteLine($"PENDIENTE: {p}");
    // --quitar: cada mod instalado se quita solo («Mods instalados › Quitar»): no deben quedar sus archivos ni carpetas vacías
    // --simular-ilion: lo que ILION 1.5.2 crea al usar el Neural Rendering (enlace del juego, ajustes, registro, redes enlazadas, marca)
    var nrRoot = Path.Combine(loteDir, "ILION", "NR", "Mochizuki");
    if (args.Contains("--simular-ilion") && Directory.Exists(nrRoot))
    {
        var ver = Directory.EnumerateDirectories(nrRoot).First(v => File.Exists(Path.Combine(v, "dlssnr-amd.asi")));
        foreach (var bin in Directory.EnumerateFiles(Path.Combine(nrRoot, "Modelos"), "*.bin"))
            NativeLinksTest.CreateHardLinkW(Path.Combine(ver, "dlssnr-amd", Path.GetFileName(bin)), bin, IntPtr.Zero);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{Path.Combine(loteDir, "dlssnr-amd")}\" \"{Path.Combine(ver, "dlssnr-amd")}\"")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!.WaitForExit(); // la misma unión que crea ILION
        File.WriteAllText(Path.Combine(loteDir, "dlssnr-amd.ini"), "[RenoDX]\nNeuralUplift=0\n");
        File.WriteAllText(Path.Combine(loteDir, "dlssnr-amd.log"), "registro\n");
        File.WriteAllText(Path.Combine(nrRoot, "ilion-configurado.txt"), "x");
        Console.WriteLine($"SIMULADO: enlace, ini, log, marca y {Directory.EnumerateFiles(Path.Combine(ver, "dlssnr-amd"), "*.bin").Count()} redes enlazadas en {Path.GetFileName(ver)}");
    }
    if (args.Contains("--quitar"))
    {
        var gid = SetupEngine.GameId(loteGame);
        foreach (var req in reqs)
        {
            var op = ModBatch.InstallOf(loteEngine.Operations, gid, req.Mod);
            if (op is null) { Console.WriteLine($"QUITAR {req.Mod.Name}: sin registro de instalación"); continue; }
            var done = ModBatch.RestoreMod(loteEngine.Operations, gid, loteDir, op, req.Mod);
            var left = op.Entries.Where(e => e.OriginalSha256 is null && File.Exists(Path.Combine(loteDir, e.RelativePath))).Select(e => e.RelativePath).ToArray();
            var emptyDirs = op.Entries.Select(e => Path.GetDirectoryName(Path.Combine(loteDir, e.RelativePath))!).Distinct()
                .Where(d => Directory.Exists(d) && !Directory.EnumerateFileSystemEntries(d).Any()).ToArray();
            Console.WriteLine($"QUITAR {req.Mod.Name}: {string.Join(", ", done)} · archivos que quedan {left.Length} · carpetas vacías {emptyDirs.Length} · sigue detectado {ModInstaller.Installed(req.Mod, loteDir)}");
            foreach (var d in emptyDirs) Console.WriteLine($"   vacía: {Path.GetRelativePath(loteDir, d)}");
        }
        Console.WriteLine($"ILION sigue: {File.Exists(Path.Combine(loteDir, "dxgi.dll"))} · plugins: {Directory.Exists(Path.Combine(loteDir, "OptiScaler", "plugins"))}");
        if (args.Contains("--simular-ilion"))
        {
            // Tras una actualización: la versión vieja ya sin plugin, con las redes que ILION enlazó y el enlace del juego apuntándola
            var stale = Directory.CreateDirectory(Path.Combine(nrRoot, "0.0.9", "dlssnr-amd")).FullName;
            var keep = Directory.CreateDirectory(Path.Combine(nrRoot, "0.1.0", "dlssnr-amd")).FullName;
            File.WriteAllText(Path.Combine(nrRoot, "0.1.0", "dlssnr-amd.asi"), "plugin");
            File.WriteAllText(Path.Combine(stale, "CC_SMALL_FP8.bin"), "red");
            File.WriteAllText(Path.Combine(keep, "CC_SMALL_FP8.bin"), "red");
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{Path.Combine(loteDir, "dlssnr-amd")}\" \"{stale}\"")
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!.WaitForExit();
            var cleaned = MochiModels.CleanStaleVersions(loteDir);
            Console.WriteLine($"LIMPIEZA TRAS ACTUALIZAR: {string.Join(", ", cleaned)} · vieja borrada {!Directory.Exists(Path.Combine(nrRoot, "0.0.9"))} · actual intacta {File.Exists(Path.Combine(keep, "CC_SMALL_FP8.bin"))} · enlace retirado {!Directory.Exists(Path.Combine(loteDir, "dlssnr-amd"))}");
            Directory.Delete(nrRoot, true);
            // Restos de los Neural Rendering anteriores: con ILION 1.5.1 se dejan (aún los usa); con 1.5.2 se borran
            foreach (var old in SetupEngine.OldNeuralRendering) File.WriteAllText(Path.Combine(loteDir, old), "viejo");
            var with151 = SetupEngine.RetireOldNeuralRendering(loteDir, "1.5.1");
            var with152 = SetupEngine.RetireOldNeuralRendering(loteDir, "1.5.2");
            Console.WriteLine($"NR ANTERIOR: con 1.5.1 se retiran {with151.Length} · con 1.5.2 se retiran {with152.Length}/{SetupEngine.OldNeuralRendering.Length} · quedan {SetupEngine.OldNeuralRendering.Count(o => File.Exists(Path.Combine(loteDir, o)))}");
        }
    }
    return 0;
}

// ---------------------------------------------------------------- 1. Base congelada
Check(baseManifest.Files.Length >= 30 && baseManifest.Files.All(f => f.Sha256.Length == 64), $"Manifiesto de la base: {baseManifest.Files.Length} archivos con SHA-256");
var pkgMatches = baseManifest.Files.Where(f => FrozenBase.Group(f) is "core" or "streamline")
    .Select(f => (f, path: Path.Combine(reference, f.Destination))).Select(x => (x.f, ok: File.Exists(x.path) && ComponentUpdateService.Sha256(x.path) == x.f.Sha256)).ToArray();
Check(pkgMatches.All(x => x.ok), $"Correspondencia: los {pkgMatches.Length} archivos de base y streamline son idénticos en el paquete funcional de referencia"
    + (pkgMatches.Any(x => !x.ok) ? " · distintos: " + string.Join(", ", pkgMatches.Where(x => !x.ok).Select(x => x.f.Destination)) : ""));
Check(File.Exists(Path.Combine(reference, "dxgi.dll")) && ComponentUpdateService.Sha256(Path.Combine(reference, "dxgi.dll")) == baseManifest.Engine.Sha256,
    $"Motor aprobado = dxgi.dll del paquete de referencia ({baseManifest.Engine.Sha256[..12]}…)");

// ILION_PUBLICACION_LOCAL=<carpeta>: los archivos de esa carpeta se sirven como si ya estuvieran en GitHub (para probar antes de publicar)
using var http = new HttpClient(new LocalRelease(Environment.GetEnvironmentVariable("ILION_PUBLICACION_LOCAL"))) { Timeout = TimeSpan.FromMinutes(20) };
http.DefaultRequestHeaders.UserAgent.ParseAdd("ILION-Setup-Tests");
using var offline = new HttpClient(new NoNetwork());
var dataDir = Path.Combine(lab, "Datos");
if (Directory.Exists(dataDir)) Directory.Delete(dataDir, true);

// Sin conexión: base y streamline salen del paquete local por su huella
{
    var fb = new FrozenBase(offline, Path.Combine(lab, "DatosSinRed"), baseManifest);
    var staging = Path.Combine(lab, "staging-sin-red");
    if (Directory.Exists(staging)) Directory.Delete(staging, true);
    var sources = await fb.PrepareAsync(staging, new HashSet<string> { "streamline" }, [reference], null, default);
    Check(sources.All(s => s.EndsWith("paquete local")) && fb.Verify(staging, new HashSet<string> { "streamline" }).All(c => c.State == BaseState.Ok),
        $"Sin conexión: base + streamline preparados desde el paquete local por SHA-256 ({sources.Length} archivos, sin red)");
    Directory.Delete(staging, true);
    var failed = false;
    try { await fb.PrepareAsync(Path.Combine(lab, "staging-x"), new HashSet<string> { "agility" }, [reference], null, default); } catch (HttpRequestException) { failed = true; }
    Check(failed, "Sin conexión: lo que el paquete local no tiene (D3D12Core) falla con un error de red claro, sin instalar nada a medias");
}
// Con red: la compilación oficial de f6f75dd y FidelityFX 2.4.0 de AMD, verificados
if (!noNetwork)
{
    var fb = new FrozenBase(http, dataDir, baseManifest);
    var staging = Path.Combine(lab, "staging-red");
    if (Directory.Exists(staging)) Directory.Delete(staging, true);
    var sources = await fb.PrepareAsync(staging, new HashSet<string> { "agility", "ini" }, [], null, default);
    Check(sources.Any(s => s.Contains("nightly-20261009")) && sources.Any(s => s.Contains("FidelityFX-SDK/v2.4.0")) && fb.Verify(staging, new HashSet<string> { "agility" }).All(c => c.State == BaseState.Ok),
        $"Descarga real: nightly-20261009 (f6f75dd) + FidelityFX SDK v2.4.0, todos con su SHA-256 ({sources.Length} archivos)");
    // Huella falsa: se rechaza y no queda nada
    var bad = baseManifest with { Files = [baseManifest.Files.First(f => f.Url is not null) with { Sha256 = new string('0', 64) }] };
    var rejected = false;
    try { await new FrozenBase(http, Path.Combine(lab, "DatosHuella"), bad).PrepareAsync(Path.Combine(lab, "staging-huella"), new HashSet<string>(), [], null, default); }
    catch (InvalidDataException e) { rejected = e.Message.Contains("huella"); }
    Check(rejected && !Directory.EnumerateFiles(Path.Combine(lab, "DatosHuella"), "*", SearchOption.AllDirectories).Any(f => !f.EndsWith(".part")), "Una huella que no coincide se rechaza y la descarga se descarta");
    Directory.Delete(staging, true);
}

// ---------------------------------------------------------------- 2. GPU y catálogo
Check(Gpu.Classify("AMD Radeon RX 7900 XTX") == "rdna3" && Gpu.Classify("NVIDIA GeForce RTX 3080") == "rtx30" && Gpu.Classify("Intel(R) Arc(TM) B580 Graphics") == "arc_b"
      && Gpu.Classify("NVIDIA GeForce GTX 1660 SUPER") == "nv_gtx" && Gpu.Classify("AMD Radeon RX 9070 XT") == "rdna4", "Clasificación de GPU (RDNA 3/4, RTX 30, GTX, Arc B)");
using var archStream = File.OpenRead(Path.Combine(fuente, "Setup", "Assets", "arquitecturas.json"));
var table = Gpu.Load(archStream);
var detected = Gpu.Detect(table, Gpu.Installed());
Console.WriteLine($"   GPU de este equipo: {detected.Name} → {detected.Arch?.Id ?? "no reconocida"}");
Check(detected.Arch is not null, "Detección de la GPU de este equipo");
// Una tarjeta retirada sigue en el registro: solo cuentan las activas (caso real: RX 9070 que salía como 6700 XT)
var regEntries = new[] { ("AMD Radeon RX 6700 XT", @"pci\ven_1002&dev_73df&rev_c1"), ("AMD Radeon RX 9070", @"pci\ven_1002&dev_7550&rev_c0"), ("Honor Virtual Display Device", @"IndirectDSP\VirtualDisplayDriver") };
var onlyActive = Gpu.OnlyActive(regEntries, [(0x1002u, 0x7550u)]);
Check(onlyActive.SequenceEqual(["AMD Radeon RX 9070"]) && Gpu.Detect(table, onlyActive).Arch?.Id == "rdna4" && Gpu.Detect(table, regEntries.Select(r => r.Item1)).Arch?.Id == "rdna2",
    "GPU: una tarjeta retirada que sigue en el registro ya no tapa a la activa (RX 9070, no 6700 XT)");
Check(Gpu.OnlyActive(regEntries, []).Length == 0 && Gpu.ActiveDeviceIds().Any(a => a.Vendor is 0x1002 or 0x10DE or 0x8086), $"GPU: Windows da los adaptadores activos ({string.Join(", ", Gpu.ActiveDeviceIds().Select(a => $"{a.Vendor:X4}:{a.Device:X4}"))}); sin ninguno se usa el registro");
var engine = new SetupEngine(dataDir, noNetwork ? offline : http, baseManifest, catalog);
var rdna3 = table.Arquitecturas.Single(a => a.Id == "rdna3"); var rtx30 = table.Arquitecturas.Single(a => a.Id == "rtx30");
var r3 = engine.Resolve(rdna3, "DirectX 12", "1.4.1.2 beta");
Check(r3.Where(i => i.Preselect).Select(i => i.Entry.Id).Order().SequenceEqual(["helix19", "xmx"]), "RDNA 3 + DX12: se preseleccionan XeMFG XMX y HelixSR 1.9 (combinación verificada)");
Check(r3.Single(i => i.Entry.Id == "sm86").Compat == Compat.Incompatible && r3.Single(i => i.Entry.Id == "anr").Compat == Compat.Warning, "RDNA 3: DLSS for SM86 no compatible; ANR con aviso (experimental)");
var vk = engine.Resolve(rdna3, "Vulkan", "1.4.1.2 beta");
Check(vk.Single(i => i.Entry.Id == "xmx").Compat == Compat.Incompatible && !vk.Any(i => i.Preselect && i.Entry.Id == "xmx") && vk.Single(i => i.Entry.Id == "fakemichau").Compat == Compat.Compatible,
    "Juego Vulkan: XMX no se ofrece (solo DX12) y DLSSG-XeFG sí");
Check(engine.Resolve(rtx30, "DirectX 12", "1.4.1.2 beta").Single(i => i.Entry.Id == "sm86").Compat == Compat.Warning
      && engine.Resolve(rdna3, "DirectX 12", "1.4.1").Single(i => i.Entry.Id == "fakemichau").Compat == Compat.Incompatible, "RTX 30: SM86 disponible (sin verificar); con ILION 1.4.1, DLSSG-XeFG se bloquea (necesita 1.4.1.2)");
Check(catalog.Mods.Select(m => m.Id).Distinct().Count() == catalog.Mods.Length && catalog.Mods.Where(m => m.Recipe is not null).All(m => m.Sha256?.Length == 64 && m.Version is not null)
      && !catalog.Mods.Any(m => m.Name.Contains("Nightly", StringComparison.OrdinalIgnoreCase))
      && !catalog.Mods.Any(m => m.Id is "nr-daniel" or "lmxxf" or "amdnr") && catalog.Mods.Any(m => m.Id == "nr-mochizuki"),
    "Catálogo: sin repetidos, cada mod instalable con versión y SHA-256 aprobados, sin Nightly; Neural Rendering solo Mochizuki");

// ---------------------------------------------------------------- 3. Juegos
var scan = LibraryDiscovery.Scan(WindowsLibraryLocations.DefaultSources());
Console.WriteLine($"   Juegos de este PC (solo lectura): {string.Join(", ", scan.Games.GroupBy(g => g.Platform).Select(g => $"{g.Key} {g.Count()}"))}");
Check(scan.Games.Length > 0, "Detección de juegos (Steam, Epic, GOG, Xbox, EA, Ubisoft, Battle.net, Rockstar)");
var gameRoot = Path.Combine(lab, "JuegoSetup");
if (Directory.Exists(gameRoot)) Directory.Delete(gameRoot, true);
var exeDir = Directory.CreateDirectory(Path.Combine(gameRoot, "bin", "x64")).FullName;
var exe = Path.Combine(exeDir, "JuegoSetup.exe");
File.Copy(Path.Combine(reference, "OptiScaler", "plugins", "OptiPatcher.asi"), exe); // un PE cualquiera hace de ejecutable
File.WriteAllText(Path.Combine(exeDir, "partida-del-usuario.sav"), "mío");
var manual = new ManualSource(Path.Combine(lab, "Datos", "manual.json"));
manual.Add(exe);
var game = manual.Scan().Games.Single();
Check(game.Executable == exe, "Ruta manual: ejecutable elegido a mano");
var clean = Snap(gameRoot);

// ---------------------------------------------------------------- 4. Instalación nueva
var src = engine.InspectEngine(reference);
Check(src.Problem is null && src.Approved && src.Version == baseManifest.Engine.Version, $"Motor desde el paquete local: ILION {src.Version}, aprobado");
var picks = new[] { "xmx", "mfg-unlocker", "fakemichau", "helix19" }.Select(id => new BatchRequest(SetupEngine.RecipeFor(catalog.Mods.Single(m => m.Id == id))!)).ToList();
// Cancelación en la preparación: nada escrito
using (var cts = new CancellationTokenSource())
{
    cts.Cancel();
    var c = await engine.NewInstallAsync(game, exeDir, src, "dxgi.dll", new HashSet<string> { "streamline" }, picks, rdna3, [reference], null, cts.Token);
    Check(c.Cancelled && Snap(gameRoot).SequenceEqual(clean), "Cancelar durante la preparación: el juego queda intacto");
}
if (noNetwork)
{
    // Sin conexión y sin caché de mods: con mods falla antes de escribir; sin mods, base + motor salen del paquete local
    var withMods = await engine.NewInstallAsync(game, exeDir, src, "dxgi.dll", new HashSet<string> { "streamline" }, picks, rdna3, [reference], null, default);
    Console.WriteLine($"   sin red, con mods: {withMods.Error}");
    var untouched = Snap(gameRoot).SequenceEqual(clean);
    var afterMods = withMods.Mods is { } m ? m.Installed.Length + "/" + picks.Count : "-";
    Check(withMods.Error is not null && withMods.Engine is null && untouched, $"Sin conexión con mods sin caché: falla al preparar, antes de escribir nada (juego intacto: {untouched})");
    if (withMods.Engine is not null) engine.Installer.Uninstall(SetupEngine.GameId(game), keepIni: false);
    var bare = await engine.NewInstallAsync(game, exeDir, src, "dxgi.dll", new HashSet<string> { "streamline" }, [], rdna3, [reference], null, default);
    Console.WriteLine($"   sin red, sin mods: {bare.Error}");
    Check(bare.Error is null && bare.Engine is not null && engine.Frozen.Verify(exeDir, new HashSet<string> { "streamline" }).All(c => c.State == BaseState.Ok)
          && ComponentUpdateService.Sha256(Path.Combine(exeDir, "dxgi.dll")) == baseManifest.Engine.Sha256, "Sin conexión, sin mods: base + Streamline + motor instalados solo desde el paquete local");
    engine.Installer.Uninstall(SetupEngine.GameId(game), keepIni: false);
    Check(Snap(gameRoot).SequenceEqual(clean), "Sin conexión: desinstalar deja el juego como estaba");
    Console.WriteLine(fails == 0 ? $"ILION SETUP (sin red): {count}/{count} CORRECTO" : $"ILION SETUP (sin red): {fails} FALLOS de {count}");
    return fails == 0 ? 0 : 1;
}
var stages = new List<ModProgress>();
var started = DateTime.Now;
var result = await engine.NewInstallAsync(game, exeDir, src, "dxgi.dll", new HashSet<string> { "streamline", "variantes" }, picks, rdna3, [reference], new Sync<ModProgress>(stages.Add), default);
Console.WriteLine($"   instalación nueva en {(DateTime.Now - started).TotalSeconds:0} s · error: {result.Error} · fallos: {string.Join(" | ", result.Mods?.Failed.Select(f => f.Mod + ": " + f.Error) ?? [])}");
Check(result.Engine is not null && result.Error is null, "Instalación nueva: base congelada + motor ILION escritos");
Check(ComponentUpdateService.Sha256(Path.Combine(exeDir, "dxgi.dll")) == baseManifest.Engine.Sha256, "dxgi.dll del juego = DLL aprobada");
Check(engine.Frozen.Verify(exeDir, new HashSet<string> { "streamline" }).All(c => c.State == BaseState.Ok), "Base del juego idéntica a la congelada (incluida Streamline)");
Check(result.Mods is { } mr && mr.Installed.Length == 4 && mr.Failed.Length == 0, "Mods del lote instalados: " + string.Join(", ", result.Mods?.Installed ?? []));
Check(picks.All(p => ModRequirements.Missing(p.Mod, exeDir).Length == 0), "Todos completos (XMX con su propia libxess_fg: prefiere la 1.3.4 firmada del paquete local)");
Check(File.Exists(Path.Combine(exeDir, "ILION", "Escaladores", "HelixSR", "helix1.9", "helixsr_upscaler.dll")) && !File.Exists(Path.Combine(exeDir, "LmxxfNrRuntime.dll"))
      && Directory.Exists(Path.Combine(exeDir, "ILION", "Escaladores", "DLSS4")) && File.Exists(Path.Combine(exeDir, "OptiScaler", "plugins", "XeMFG", "Clasica", "XeFGUnlock.asi")),
    "Del paquete: ILION\\ (d4r en RDNA 3) y variantes XeMFG; sin el runtime NR de lmxxf (retirado en ILION 1.5.2)");
Check(File.ReadAllText(Path.Combine(exeDir, "partida-del-usuario.sav")) == "mío", "Archivos del usuario intactos");
Check(stages.All(s => s.Fraction is null or (>= 0 and <= 1)) && stages.Any(s => s.Stage == "Instalando"), "Progreso: etapas reales, porcentajes siempre entre 0 y 100");
var again = await engine.NewInstallAsync(game, exeDir, src, "dxgi.dll", new HashSet<string>(), [], rdna3, [], null, default);
Check(again.Error?.Contains("Actualizar") == true, "Una segunda instalación nueva en el mismo juego se rechaza y remite a Actualizar");

var variants = engine.Frozen.Verify(exeDir, new HashSet<string> { "variantes" }).Where(c => FrozenBase.Group(c.File) is "variantes").ToArray();
Check(variants.Length == 9 && variants.All(c => c.State == BaseState.Ok),
    $"Variantes de ILION instaladas y verificadas: FSR 4 (oficial, 4.1.1B, Exact, Lossy, Lossy2), XeMFG Clásica/WMMA, OptiPatcher v0.42 e Instalar_ReShade.bat ({variants.Count(c => c.State == BaseState.Ok)}/{variants.Length})");

// ---------------------------------------------------------------- 4b. Motor desde la publicación oficial de GitHub + DLSS 4 local
{
    var remote = engine.RemoteEngine;
    Check(remote is { Remote: true, Problem: null, Approved: true }, $"Motor por defecto: publicación oficial ILION {remote.Version} en GitHub");
    var downloaded = await engine.DownloadEngineAsync([], null, default);
    var iniSha = baseManifest.Files.Single(f => f.GroupName == "motor" && f.Destination == "OptiScaler.ini").Sha256;
    Check(downloaded.Approved && downloaded.PackageFolder is { } mf && ComponentUpdateService.Sha256(Path.Combine(mf, "OptiScaler.ini")) == iniSha,
        $"Descarga real de ILION {baseManifest.Engine.Version}: dxgi.dll e INI con su SHA-256");
    var gitRoot = Path.Combine(lab, "JuegoGitHub");
    if (Directory.Exists(gitRoot)) Directory.Delete(gitRoot, true);
    var gitDir = Directory.CreateDirectory(Path.Combine(gitRoot, "Binaries", "Win64")).FullName;
    var gitExe = Path.Combine(gitDir, "JuegoGitHub.exe");
    File.Copy(Path.Combine(reference, "OptiScaler", "plugins", "OptiPatcher.asi"), gitExe);
    manual.Add(gitExe);
    var gitGame = manual.Scan().Games.Single(x => x.Executable == gitExe);
    var gitClean = Snap(gitRoot);
    var r = await engine.NewInstallAsync(gitGame, gitDir, remote, "dxgi.dll", new HashSet<string>(), [], rdna3, [], null, default);
    Check(r.Error is null && r.Engine is not null && ComponentUpdateService.Sha256(Path.Combine(gitDir, "dxgi.dll")) == baseManifest.Engine.Sha256
          && ComponentUpdateService.Sha256(Path.Combine(gitDir, "OptiScaler.ini")) == iniSha,
        "Instalación nueva con el motor de GitHub: DLL e INI publicados en el juego" + (r.Error is null ? "" : " · " + r.Error));
    engine.Installer.Uninstall(SetupEngine.GameId(gitGame), keepIni: false);
    Check(Snap(gitRoot).SequenceEqual(gitClean), "Motor de GitHub: desinstalar deja el juego como estaba");
}

// ---------------------------------------------------------------- 5. Descarga no aprobada
var tampered = catalog.Mods.Single(m => m.Id == "anr") with { Sha256 = new string('a', 64), Name = "ANR no aprobado" };
var batchBad = await ModBatch.RunAsync(new ModInstaller(noNetwork ? offline : http, dataDir, engine.Operations), engine.Operations, engine.Updates, SetupEngine.GameId(game), exeDir,
    [new(SetupEngine.RecipeFor(tampered)!)], [], null, default);
Check(batchBad.Installed.Length == 0 && batchBad.Failed.Single().Error.Contains(noNetwork ? "conectar" : "aprobada"), "Un paquete que no es la versión aprobada no se instala: " + batchBad.Failed.FirstOrDefault().Error);

// ---------------------------------------------------------------- 6. Actualizar ILION (solo la DLL)
var info = OptiScalerDetection.Inspect(gameRoot, exe);
var other = Environment.GetEnvironmentVariable("ILION_SETUP_OTRA_DLL") ?? ""; // otra DLL de ILION (no aprobada) para probar «Actualizar»
if (File.Exists(other))
{
    var otherSrc = engine.InspectEngine(other);
    var (ok, notes) = engine.CheckUpdate(exeDir, info, otherSrc);
    Check(ok && notes.Any(n => n.Contains("no es la aprobada")), "Actualizar: base completa → se puede cambiar solo la DLL; avisa de que esa DLL no es la aprobada");
    var op = engine.UpdateEngine(game, exeDir, info, otherSrc);
    Check(ComponentUpdateService.Sha256(Path.Combine(exeDir, "dxgi.dll")) == ComponentUpdateService.Sha256(other) && engine.Frozen.Verify(exeDir, new HashSet<string> { "streamline" }).All(c => c.State == BaseState.Ok),
        "Actualizar: cambia solo dxgi.dll; base y mods intactos");
    engine.Operations.Restore(op);
    Check(ComponentUpdateService.Sha256(Path.Combine(exeDir, "dxgi.dll")) == baseManifest.Engine.Sha256, "Actualizar: restaurable (vuelve la DLL aprobada)");
}

// ---------------------------------------------------------------- 7. Verificar y reparar
var items = engine.Verify(game, exeDir, OptiScalerDetection.Inspect(gameRoot, exe));
Check(items.All(i => i.State is Level.Ok or Level.Info), "Verificar: todo correcto tras la instalación");
var libxess = Path.Combine(exeDir, "OptiScaler", "libxess.dll"); var vkdll = Path.Combine(exeDir, "OptiScaler", "amd_fidelityfx_vk.dll");
File.Delete(libxess); File.AppendAllText(vkdll, "x");
items = engine.Verify(game, exeDir, OptiScalerDetection.Inspect(gameRoot, exe));
Check(items.Any(i => i.What.EndsWith("libxess.dll") && i.State == Level.Error) && items.Any(i => i.What.EndsWith("amd_fidelityfx_vk.dll") && i.State == Level.Warn), "Verificar: detecta un archivo que falta y uno distinto");
await engine.RepairBaseAsync(game, exeDir, false, [reference], null, default);
Check(File.Exists(libxess) && ComponentUpdateService.Sha256(vkdll) != baseManifest.Files.Single(f => f.Destination.EndsWith("amd_fidelityfx_vk.dll")).Sha256, "Reparar: repone lo que falta y NO toca lo distinto sin permiso");
await engine.RepairBaseAsync(game, exeDir, true, [reference], null, default);
Check(engine.Frozen.Verify(exeDir, new HashSet<string> { "streamline" }).All(c => c.State == BaseState.Ok), "Reparar con permiso: lo distinto vuelve a la base congelada");

// ---------------------------------------------------------------- 8. Restaurar
var id = SetupEngine.GameId(game);
foreach (var repair in engine.Operations.All(id).Where(o => o.Completed && o.Kind == "Reparar base").OrderByDescending(o => o.When)) engine.Operations.Restore(repair);
var vkBase = baseManifest.Files.Single(f => f.Destination.EndsWith("amd_fidelityfx_vk.dll")).Sha256;
Check(ComponentUpdateService.Sha256(vkdll) != vkBase, "Restaurar las reparaciones: vuelve lo que había (incluido el archivo cambiado por el usuario)");
File.Copy(Path.Combine(reference, "OptiScaler", "amd_fidelityfx_vk.dll"), vkdll, true); // el «usuario» deshace su cambio
// El paquete del motor ya trae ILION\Escaladores\HelixSR\helix1.9: restaurar el mod devuelve la versión del paquete, no la borra
var helix = SetupEngine.RecipeFor(catalog.Mods.Single(m => m.Id == "helix19"))!;
var helixFile = Path.Combine(exeDir, helix.Marker); var helixPackage = Path.Combine(reference, helix.Marker);
ModBatch.RestoreMod(engine.Operations, id, exeDir, ModBatch.LastInstall(engine.Operations, id, helix)!, helix);
var helixBack = File.Exists(helixPackage) ? File.Exists(helixFile) && ComponentUpdateService.Sha256(helixFile) == ComponentUpdateService.Sha256(helixPackage) : !File.Exists(helixFile);
Check(helixBack && ModBatch.LastInstall(engine.Operations, id, helix) is null && ModInstaller.Installed(picks[0].Mod, exeDir),
    "Restaurar un mod suelto (HelixSR 1.9): se deshace solo ese (vuelve la versión del paquete); el resto del lote sigue");
ModBatch.RestoreBatch(engine.Operations, id, result.Mods!.BatchId);
engine.Installer.Uninstall(id, keepIni: false);
var leftovers = Snap(gameRoot).Except(clean).ToArray();
Check(Snap(gameRoot).SequenceEqual(clean), "Restaurar el lote y desinstalar: el juego queda byte a byte como antes" + (leftovers.Length > 0 ? " · sobran: " + string.Join(", ", leftovers.Take(5)) : ""));

// ---------------------------------------------------------------- 8b. Versión mostrada y manifiestos de GitHub
Check(OptiScalerInstaller.PublicVersion(Path.Combine(reference, "dxgi.dll")) == baseManifest.Engine.Version, $"Versión del motor: «{OptiScalerInstaller.PublicVersion(Path.Combine(reference, "dxgi.dll"))}» (sin etiquetas añadidas)");
if (!noNetwork)
{
    var remoteDir = Path.Combine(lab, "ManifiestosGitHub");
    if (Directory.Exists(remoteDir)) Directory.Delete(remoteDir, true);
    var remoteNotes = await RemoteManifests.RefreshAsync(http, remoteDir, default);
    var fromGitHub = Manifests.Choose<BaseManifest>(baseJson, Path.Combine(remoteDir, "base-congelada.json"), m => m.Date, m => m.Format).Manifest;
    Check(remoteNotes.All(n => n.Contains("firmado") || n.StartsWith("catalogo-2.json: aún no publicado")) && File.Exists(Path.Combine(remoteDir, "catalogo.json.firma")) && fromGitHub.Engine.Sha256 == baseManifest.Engine.Sha256,
        "Manifiestos firmados de GitHub (rama setup-manifiestos): descargados, firma válida, ILION " + fromGitHub.Engine.Version);
    var tamperedDir = Path.Combine(lab, "ManifiestosAlterados");
    if (Directory.Exists(tamperedDir)) Directory.Delete(tamperedDir, true);
    var tamperedNotes = await RemoteManifests.RefreshAsync(new HttpClient(new Tamper(http)), tamperedDir, default);
    Check(tamperedNotes.Where(n => !n.StartsWith("catalogo-2.json: aún no publicado")).All(n => n.Contains("firma no es válida")) && !File.Exists(Path.Combine(tamperedDir, "base-congelada.json")),
        "Manifiesto de GitHub alterado por el camino: firma no válida, no se guarda ni se usa");
    using var noRedirect = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
    var latest = await RemoteManifests.LatestTagAsync(noRedirect, "dashdogy/MFG-Unlocker", default);
    Check(latest is { Length: > 0 }, $"Versión más nueva publicada por un autor, sin la API de GitHub: dashdogy/MFG-Unlocker → {latest}");
}

// ---------------------------------------------------------------- 9. Manifiestos firmados
var privateKey = Path.Combine(fuente, "..", "..", "Compartido", "Claves", "clave-manifiestos-PRIVADA.pem");
if (File.Exists(privateKey))
{
    var ext = Path.Combine(lab, "Manifiestos", "catalogo.json");
    Directory.CreateDirectory(Path.GetDirectoryName(ext)!);
    var newer = JsonSerializer.Serialize(catalog with { Date = "2099-01-01" });
    File.WriteAllText(ext, newer);
    File.WriteAllText(ext + ".firma", Manifests.Sign(File.ReadAllBytes(ext), File.ReadAllText(privateKey)));
    Check(Manifests.Choose<Catalog>(catalogJson, ext, c => c.Date, c => c.Format).Origin.StartsWith("externo firmado"), "Manifiesto externo firmado y más nuevo: se usa");
    File.AppendAllText(ext, " ");
    Check(Manifests.Choose<Catalog>(catalogJson, ext, c => c.Date, c => c.Format).Origin.Contains("firma válida"), "Manifiesto externo alterado: se ignora (firma no válida)");
    File.WriteAllText(ext, JsonSerializer.Serialize(catalog with { Date = "2099-01-01", Format = 9 }));
    File.WriteAllText(ext + ".firma", Manifests.Sign(File.ReadAllBytes(ext), File.ReadAllText(privateKey)));
    Check(Manifests.Choose<Catalog>(catalogJson, ext, c => c.Date, c => c.Format).Origin.Contains("más nueva de Setup"), "Manifiesto de un formato que esta versión no entiende: se ignora");
}

// ---------------------------------------------------------------- 10. ILION Setup 0.4: catálogo 2, recetas por datos, actualizaciones y API
// Un catálogo con una receta que este Setup no trae no lo tumba (en la 0.3.x lo cerraba): la entrada queda informativa y explica por qué
var unknown = catalog with { Mods = [.. catalog.Mods, catalog.Mods.Single(m => m.Id == "xmx") with { Id = "futuro", Name = "Mod del futuro", Recipe = "Receta que no existe" }] };
var tolerant = new SetupEngine(Path.Combine(lab, "DatosV04"), http, baseManifest, unknown);
var futureItem = tolerant.Resolve(rdna3, "DirectX 12", "1.4.1.2 beta").Single(i => i.Entry.Id == "futuro");
Check(SetupEngine.RecipeFor(unknown.Mods[^1]) is null && futureItem.Recipe is null && futureItem.Why?.Contains("actualiza ILION Setup") == true,
    "Catálogo con una receta desconocida: Setup arranca y la muestra como no instalable, con el motivo");
var needsNewer = catalog.Mods.Single(m => m.Id == "xmx") with { Id = "x2", MinSetup = "9.0" };
Check(SetupEngine.RecipeFor(needsNewer) is null && SetupEngine.Unusable(needsNewer)!.Contains("9.0"), "Entrada con «setupMinimo» más alto que este Setup: no se ofrece y lo dice");

// Receta por datos: la misma de Apex ANR que trae Setup, descrita en el catálogo 2
var anrEntry = catalog.Mods.Single(m => m.Id == "anr");
var anrData = new RecipeData("apex-compute/ANR", [new("Apex Neural Rendering FG/**", @"OptiScaler\custom\Apex Neural Rendering FG")],
    [@"OptiScaler\custom\Apex Neural Rendering FG\dlssg\nvngx_dlssg.dll", @"OptiScaler\custom\Apex Neural Rendering FG\dlssg\path_table.json"],
    @"OptiScaler\custom\Apex Neural Rendering FG\dlssg\nvngx_dlssg.dll", KeepIfPresent: [@"OptiScaler\custom\Apex Neural Rendering FG\dlssg\nr_fg.ini"],
    MinIlion: "1.4.1.1", Slot: "Implementación DLSS FG", Dx12Only: true);
var anrByData = anrEntry with { Recipe = null, Definition = anrData };
Check(SetupEngine.Unusable(anrByData) is null && SetupEngine.RecipeFor(anrByData) is { } dataRecipe && dataRecipe.Tag == anrEntry.Version && dataRecipe.ApprovedSha256 == anrEntry.Sha256,
    "Receta por datos válida: se acepta con la versión y la huella aprobadas");
string? Bad(RecipeData d) => Recipes.Validate(anrEntry, d);
Check(Bad(anrData with { Files = [new("x.dll", @"..\fuera.dll")] }) is not null && Bad(anrData with { Files = [new("x.exe", "x.exe")] }) is not null
      && Bad(anrData with { Files = [new("x.dll", "dxgi.dll")] }) is not null && Recipes.Validate(anrEntry with { Sha256 = null }, anrData) is not null
      && Bad(anrData with { Marker = "otro.dll" }) is not null && Bad(anrData with { Dependencies = ["no-existe"] }) is not null,
    "Recetas por datos peligrosas o incompletas se rechazan: fuera de la carpeta, ejecutables, archivos de ILION, sin huella, marcador ajeno, dependencia desconocida");

// API: DirectX 12 por el Agility SDK aunque el ejecutable no lo importe; en Unity no se adivina
var apiRoot = Path.Combine(lab, "JuegoApi");
if (Directory.Exists(apiRoot)) Directory.Delete(apiRoot, true);
Directory.CreateDirectory(Path.Combine(apiRoot, "D3D12"));
var apiExe = Path.Combine(apiRoot, "JuegoApi.exe");
File.Copy(Path.Combine(reference, "OptiScaler", "plugins", "OptiPatcher.asi"), apiExe);
File.WriteAllText(Path.Combine(apiRoot, "D3D12", "D3D12Core.dll"), "prueba");
var unityRoot = Path.Combine(lab, "JuegoUnity");
if (Directory.Exists(unityRoot)) Directory.Delete(unityRoot, true);
Directory.CreateDirectory(Path.Combine(unityRoot, "JuegoUnity_Data"));
var unityExe = Path.Combine(unityRoot, "JuegoUnity.exe");
File.WriteAllBytes(unityExe, [.. File.ReadAllBytes(apiExe), .. System.Text.Encoding.ASCII.GetBytes("d3d12.dll")]);
Check(ApiDetection.InspectGame(apiExe).Any(a => a.Name == "DirectX 12") && !ApiDetection.InspectGame(unityExe).Any(a => a.Name == "DirectX 12"),
    "API: DirectX 12 por el Agility SDK junto al ejecutable; en un juego Unity no se deduce de un texto del ejecutable");

if (!noNetwork)
{
    // Actualizar un mod: Apex ANR FG-V.B15 (aprobada) → FG-V.B19 (encaja con la receta: comprobado con Setup.Tools comparar)
    var upData = Path.Combine(lab, "DatosActualizar");
    if (Directory.Exists(upData)) Directory.Delete(upData, true);
    var upRoot = Path.Combine(lab, "JuegoActualizar");
    if (Directory.Exists(upRoot)) { foreach (var f in Directory.EnumerateFiles(upRoot, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal); Directory.Delete(upRoot, true); }
    var upDir = Directory.CreateDirectory(Path.Combine(upRoot, "bin")).FullName;
    var upExe = Path.Combine(upDir, "JuegoActualizar.exe");
    File.Copy(Path.Combine(reference, "OptiScaler", "plugins", "OptiPatcher.asi"), upExe);
    var upManual = new ManualSource(Path.Combine(upData, "manual.json")); upManual.Add(upExe);
    var upGame = upManual.Scan().Games.Single(x => x.Executable == upExe);
    var oldEngine = new SetupEngine(upData, http, baseManifest, catalog);
    var anrOld = SetupEngine.RecipeFor(anrEntry)!;
    var first = await ModBatch.RunAsync(new ModInstaller(http, upData, oldEngine.Operations), oldEngine.Operations, oldEngine.Updates, SetupEngine.GameId(upGame), upDir, [new BatchRequest(anrOld)], [], null, default);
    var dlssg = Path.Combine(upDir, @"OptiScaler\custom\Apex Neural Rendering FG\dlssg\nvngx_dlssg.dll");
    var shaB15 = File.Exists(dlssg) ? ComponentUpdateService.Sha256(dlssg) : "";
    File.WriteAllText(Path.Combine(upDir, @"OptiScaler\custom\Apex Neural Rendering FG\dlssg\nr_fg.ini"), "ajuste del usuario");
    var cleanB15 = Snap(upRoot);
    var b19 = catalog with { Mods = [.. catalog.Mods.Select(m => m.Id == "anr" ? m with { Version = "FG-V.B19", Sha256 = "70107373e0f9744875fcbb7f46133432202ce7f132fdfff14259b8a85fba3f13", Asset = "anr-fg-V.B19-addon.zip" } : m)] };
    var newEngine = new SetupEngine(upData, http, baseManifest, b19);
    var pending = newEngine.ModUpdates(upGame, upDir);
    Check(first.Installed.Length == 1 && oldEngine.ModUpdates(upGame, upDir).Length == 0 && pending.Length == 1 && pending[0].Installed == anrEntry.Version && pending[0].Approved == "FG-V.B19",
        $"Actualizaciones: con la versión aprobada no hay aviso; al aprobarse otra, el juego la ofrece ({anrEntry.Version} → FG-V.B19)");
    var up = await newEngine.UpdateModAsync(upGame, upDir, pending[0], [], null, default);
    Check(up.Ok && ComponentUpdateService.Sha256(dlssg) != shaB15 && newEngine.ModUpdates(upGame, upDir).Length == 0
          && File.ReadAllText(Path.Combine(upDir, @"OptiScaler\custom\Apex Neural Rendering FG\dlssg\nr_fg.ini")) == "ajuste del usuario",
        $"Actualizar: {up.Message} Sin aviso pendiente y el nr_fg.ini del usuario se conserva");
    ModBatch.RestoreBatch(newEngine.Operations, SetupEngine.GameId(upGame), up.Batch!.BatchId);
    Check(Snap(upRoot).SequenceEqual(cleanB15) && newEngine.ModUpdates(upGame, upDir).Length == 1, "Deshacer la actualización: vuelve la versión anterior byte a byte");
    var wrong = b19 with { Mods = [.. b19.Mods.Select(m => m.Id == "anr" ? m with { Sha256 = new string('0', 64) } : m)] };
    var wrongEngine = new SetupEngine(upData, http, baseManifest, wrong);
    var failedUp = await wrongEngine.UpdateModAsync(upGame, upDir, wrongEngine.ModUpdates(upGame, upDir).Single(), [], null, default);
    Check(!failedUp.Ok && Snap(upRoot).SequenceEqual(cleanB15), "Actualización con un paquete que no es el aprobado: no se instala y el juego queda igual");
    // Dos actualizaciones seguidas del mismo mod (FG-V.B15 → FG-V.B18 → FG-V.B19): la segunda parte de la primera, y deshacer la
    // segunda devuelve exactamente la intermedia
    Catalog WithAnr(string tag, string sha) => catalog with { Mods = [.. catalog.Mods.Select(m => m.Id == "anr" ? m with { Version = tag, Sha256 = sha, Asset = $"anr-fg-V.{tag[5..]}-addon.zip" } : m)] };
    var e18 = new SetupEngine(upData, http, baseManifest, WithAnr("FG-V.B18", "6dfce1ce2240f6ce8d820a7eb66b4d7d349655e9238c30df820297d70b9963f3"));
    var up18 = await e18.UpdateModAsync(upGame, upDir, e18.ModUpdates(upGame, upDir).Single(), [], null, default);
    var clean18 = Snap(upRoot);
    var e19 = new SetupEngine(upData, http, baseManifest, b19);
    var second = e19.ModUpdates(upGame, upDir);
    var up19 = second.Length == 1 ? await e19.UpdateModAsync(upGame, upDir, second[0], [], null, default) : null;
    var afterBoth = e19.ModUpdates(upGame, upDir).Length;
    if (up19?.Batch is { } b2) ModBatch.RestoreBatch(e19.Operations, SetupEngine.GameId(upGame), b2.BatchId);
    Check(up18.Ok && second.Length == 1 && second[0].Installed == "FG-V.B18" && up19 is { Ok: true } && afterBoth == 0 && Snap(upRoot).SequenceEqual(clean18),
        "Dos actualizaciones seguidas (B15 → B18 → B19): la segunda parte de la versión intermedia y deshacerla devuelve la B18 byte a byte");
    // Setup 0.4.7: una versión nueva que pide un ILION más nuevo que el del juego no se ofrece hasta actualizar ILION
    var engineDll = Path.Combine(upDir, "dxgi.dll"); var hadDll = File.Exists(engineDll);
    if (!hadDll) File.Copy(Path.Combine(reference, "dxgi.dll"), engineDll);
    var has = SetupEngine.InstalledIlion(upDir);
    Catalog Needs(string min) => b19 with { Mods = [.. b19.Mods.Select(m => m.Id == "anr" ? m with { Definition = anrData with { MinIlion = min } } : m)] };
    var blockedUp = new SetupEngine(upData, http, baseManifest, Needs("9.0")).ModUpdates(upGame, upDir).Length;
    var openUp = new SetupEngine(upData, http, baseManifest, Needs(baseManifest.Engine.Version)).ModUpdates(upGame, upDir).Length;
    if (!hadDll) File.Delete(engineDll);
    Check(has == baseManifest.Engine.Version && blockedUp == 0 && openUp == 1, $"Actualización que pide otro ILION: con ILION {has} en el juego, la que pide 9.0 no se ofrece y la que pide {baseManifest.Engine.Version}, sí");
    // La receta por datos produce exactamente el mismo plan que la integrada
    var dl = await new ModInstaller(http, upData, oldEngine.Operations).DownloadAsync(anrOld, default);
    var planBuiltIn = ModInstaller.Plan(anrOld, dl, upDir, null, updating: true).Select(i => i.Relative).Order().ToArray();
    var planData = ModInstaller.Plan(SetupEngine.RecipeFor(anrByData)!, dl, upDir, null, updating: true).Select(i => i.Relative).Order().ToArray();
    Check(planBuiltIn.Length > 0 && planBuiltIn.SequenceEqual(planData, StringComparer.OrdinalIgnoreCase), $"Receta por datos = receta integrada: mismo plan de {planData.Length} archivos");
    // Una receta por datos nunca escribe encima de ILION ni de su base congelada (aunque pase la validación de rutas)
    var intruder = anrByData with { Definition = anrData with { Files = [new("Apex Neural Rendering FG/dlssg/nvngx_dlssg.dll", @"OptiScaler\libxess.dll")],
        Required = [@"OptiScaler\libxess.dll"], Marker = @"OptiScaler\libxess.dll", KeepIfPresent = [] } };
    var refused = false;
    try { ModInstaller.Plan(SetupEngine.RecipeFor(intruder)!, dl, upDir, null, updating: true); }
    catch (InvalidDataException e) when (e.Message.Contains("de ILION o de su base")) { refused = true; }
    Check(SetupEngine.Unusable(intruder) is null && refused, "Receta por datos que escribiría un archivo de la base de ILION (OptiScaler\\libxess.dll): se rechaza antes de escribir");
}

// Catálogo: el más nuevo entre el integrado (formato 2) y los externos firmados (formato 1 de la 0.3.x y formato 2)
if (File.Exists(privateKey))
{
    var folder2 = Path.Combine(lab, "Manifiestos2");
    Directory.CreateDirectory(folder2);
    var pem = File.ReadAllText(privateKey);
    void Signed(string name, Catalog c) { var f = Path.Combine(folder2, name); File.WriteAllText(f, JsonSerializer.Serialize(c)); File.WriteAllText(f + ".firma", Manifests.Sign(File.ReadAllBytes(f), pem)); }
    var embedded2 = JsonSerializer.Serialize(catalog with { Format = 2 });
    Signed("catalogo.json", catalog with { Date = "2099-01-02" });
    Signed("catalogo-2.json", catalog with { Format = 2, Date = "2099-01-01" });
    var pick1 = Manifests.ChooseCatalog(embedded2, (Path.Combine(folder2, "catalogo-2.json"), "externo"), (Path.Combine(folder2, "catalogo.json"), "externo"));
    Signed("catalogo-2.json", catalog with { Format = 2, Date = "2099-01-03" });
    var pick2 = Manifests.ChooseCatalog(embedded2, (Path.Combine(folder2, "catalogo-2.json"), "externo"), (Path.Combine(folder2, "catalogo.json"), "externo"));
    File.AppendAllText(Path.Combine(folder2, "catalogo-2.json"), " ");
    var pick3 = Manifests.ChooseCatalog(embedded2, (Path.Combine(folder2, "catalogo-2.json"), "externo"), (Path.Combine(folder2, "catalogo.json"), "externo"));
    Check(pick1.Catalog.Date == "2099-01-02" && pick2.Catalog is { Date: "2099-01-03", Format: 2 } && pick3.Catalog.Date == "2099-01-02",
        "Catálogo: gana el más nuevo firmado (formato 1 o 2); uno alterado se ignora");
}
// XeMFG XMX: su propia libxess_fg de Intel (1.3.1 o 1.3.4, nunca 1.4 o más). Sin 1.3.4 en el PC usa la 1.3.1 de OptiScaler del propio
// juego; sin ninguna, la 1.3.1 del SDK oficial de Intel (v3.0.2). Prueba de laboratorio previa: XMX build-10 arranca con las dos en AMD
{
    var dep = ModInstaller.XmxXeFg;
    var v131 = Path.Combine(reference, "OptiScaler", "libxess_fg.dll");
    var v134 = Path.Combine(reference, "OptiScaler", "custom", "XeMFG XMX", "dlssg", "libxess_fg.dll");
    Check(ModRequirements.Problem(dep, v131) is null && ModRequirements.Problem(dep, v134) is null, "XMX acepta su libxess_fg 1.3.1 oficial y la 1.3.4");
    Check(ModRequirements.Problem(dep with { BelowVersion = "1.3.2" }, v134) is { } why && why.Contains("anterior a la 1.3.2"), "Una versión por encima del techo no se da por buena");
    var xRoot = Path.Combine(lab, "JuegoXmx");
    if (Directory.Exists(xRoot)) Directory.Delete(xRoot, true);
    var xDir = Path.Combine(xRoot, "bin");
    Directory.CreateDirectory(Path.Combine(xDir, "OptiScaler"));
    File.Copy(v131, Path.Combine(xDir, "OptiScaler", "libxess_fg.dll"));
    var xmxMod = ModInstaller.Known.Single(m => m.Name == "XeMFG XMX");
    var own = await DependencyResolver.PlanAsync(xmxMod, xDir, null, [], default);
    Check(own.Pending.Length == 0 && own.Items.Length == 1 && own.Items[0].Relative == dep.Relative
          && Path.GetFullPath(own.Items[0].Source) == Path.GetFullPath(Path.Combine(xDir, "OptiScaler", "libxess_fg.dll")),
        "XMX sin 1.3.4 en el PC: usa la 1.3.1 de OptiScaler del propio juego, sin descargar");
    var games = await DependencyResolver.PlanAsync(xmxMod, xDir, null, [reference], default);
    Check(games.Items.Length == 1 && ComponentUpdateService.VersionOf(games.Items[0].Source).StartsWith("1.3.4"), "XMX con una 1.3.4 firmada en el PC: la prefiere");
    if (!noNetwork)
    {
        File.Delete(Path.Combine(xDir, "OptiScaler", "libxess_fg.dll"));
        var official = await DependencyResolver.PlanAsync(xmxMod, xDir, engine.Updates, [], default);
        Check(official.Pending.Length == 0 && official.Items.Length == 1 && ComponentUpdateService.Sha256(official.Items[0].Source) == ComponentUpdateService.Sha256(v131),
            "XMX sin ninguna copia: descarga la 1.3.1 del SDK oficial de Intel v3.0.2 (idéntica a la de ILION) · " + string.Join(" | ", official.Sources));
    }
    Directory.Delete(xRoot, true);
}
// Setup 0.4.8 — NoExcuse-FG: paquete oficial sin modificar, programas preparados en el PC con el guion de su autor, crédito y licencia
{
    var entry = catalog.Mods.Single(m => m.Id == "noexcuse-fg");
    var recipe = SetupEngine.RecipeFor(entry)!;
    var neRoot = Path.Combine(lab, "JuegoNoExcuse");
    if (Directory.Exists(neRoot)) Directory.Delete(neRoot, true);
    var neDir = Directory.CreateDirectory(Path.Combine(neRoot, "bin")).FullName;
    var neExe = Path.Combine(neDir, "JuegoNoExcuse.exe");
    File.Copy(Path.Combine(reference, "OptiScaler", "plugins", "OptiPatcher.asi"), neExe);
    Directory.CreateDirectory(Path.Combine(neDir, "OptiScaler"));
    File.Copy(Path.Combine(reference, "dxgi.dll"), Path.Combine(neDir, "dxgi.dll"));
    File.Copy(Path.Combine(reference, "OptiScaler", "amd_fidelityfx_framegeneration_dx12.dll"), Path.Combine(neDir, "OptiScaler", "amd_fidelityfx_framegeneration_dx12.dll"));
    manual.Add(neExe);
    var neGame = manual.Scan().Games.Single(x => x.Executable == neExe);
    var neId = SetupEngine.GameId(neGame);
    var before = Snap(neRoot);
    var steps = new List<ModProgress>();
    var t0 = DateTime.Now;
    var run = await ModBatch.RunAsync(new ModInstaller(http, dataDir, engine.Operations), engine.Operations, engine.Updates, neId, neDir, [new BatchRequest(recipe)], [], new Sync<ModProgress>(steps.Add), default);
    Console.WriteLine($"   NoExcuse-FG en {(DateTime.Now - t0).TotalSeconds:0} s · {string.Join(" | ", run.Failed.Select(f => f.Error))}");
    var neFolder = Path.Combine(neDir, @"OptiScaler\custom\NoExcuse-FG");
    var ini = File.Exists(Path.Combine(neFolder, "ilion_provider.ini")) ? File.ReadAllText(Path.Combine(neFolder, "ilion_provider.ini")) : "";
    var providerSha = File.Exists(Path.Combine(neFolder, @"dlssg\nvngx_dlssg.dll")) ? ComponentUpdateService.Sha256(Path.Combine(neFolder, @"dlssg\nvngx_dlssg.dll")).ToLowerInvariant() : "-";
    var package = Directory.EnumerateFiles(Path.Combine(dataDir, "Packages", "Mods", "versodv_noexcuse-fg"), "paquete.zip", SearchOption.AllDirectories).Single();
    using (var zip = System.IO.Compression.ZipFile.OpenRead(package))
    using (var original = zip.Entries.Single(x => x.Name == "amd_fidelityfx_framegeneration_dx12.dll").Open())
        Check(run.Failed.Length == 0 && Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(original)).Equals(providerSha, StringComparison.OrdinalIgnoreCase)
              && ComponentUpdateService.Sha256(package).Equals(entry.Sha256, StringComparison.OrdinalIgnoreCase), "NoExcuse-FG: la DLL instalada es la del paquete oficial, byte a byte");
    Check(ini.Contains("DllSha256 = " + providerSha) && ini.Contains("Version = " + entry.Version!.TrimStart('v')) && ini.Contains("github.com/versodv/noexcuse-fg")
          && File.Exists(Path.Combine(neFolder, "LICENSE-NoExcuse.txt")) && ComponentUpdateService.Sha256(Path.Combine(neFolder, @"dlssg\fsr402_core.dll")).Equals(NoExcuseFg.CoreSha, StringComparison.OrdinalIgnoreCase),
        "NoExcuse-FG: manifiesto de ILION con versión y huella, crédito, licencia y la FSR FG 4.0.2 de AMD");
    Check(ModRequirements.Missing(recipe, neDir).Length == 0 && ModInstaller.Installed(recipe, neDir), "NoExcuse-FG: completo para ILION (" + string.Join(", ", Directory.EnumerateFiles(Path.Combine(neFolder, "dlssg")).Select(f => $"{Path.GetFileName(f)} {new FileInfo(f).Length}")) + ")");
    Check(NoExcuseFg.NeedsShaders(["rdna3"]) && NoExcuseFg.NeedsShaders(["rdna2"]) && NoExcuseFg.NeedsShaders(["rdna4", "rdna3"]) && NoExcuseFg.NeedsShaders([null]) && !NoExcuseFg.NeedsShaders(["rdna4", null]), "NoExcuse-FG: los programas se preparan salvo que la única Radeon sea RDNA 4");
    // El nombre que se muestra puede cambiar: la instalación hecha con el de antes se sigue reconociendo y se le ofrece la versión nueva
    var renamed = new SetupEngine(dataDir, http, baseManifest, catalog with { Mods = [entry with { Title = "Un título nuevo", Version = "v9.9.9" }] });
    Check(renamed.ModUpdates(neGame, neDir) is [{ Installed: var old, Recipe.Name: "Un título nuevo" }] && old == entry.Version, "Cambiar el título de un mod no pierde su instalación ni sus actualizaciones");
    ModBatch.RestoreBatch(engine.Operations, neId, run.BatchId);
    Check(Snap(neRoot).SequenceEqual(before), "NoExcuse-FG: quitarlo deja el juego como estaba");
    Check(engine.Resolve(rdna3, "Vulkan", "1.5.6").Single(i => i.Entry.Id == "noexcuse-fg").Compat == Compat.Incompatible
          && engine.Resolve(rdna3, "DirectX 12", "1.5.5").Single(i => i.Entry.Id == "noexcuse-fg").Compat == Compat.Incompatible
          && engine.Resolve(rtx30, "DirectX 12", "1.5.6").Single(i => i.Entry.Id == "noexcuse-fg").Compat == Compat.Incompatible
          && engine.Resolve(rdna3, "DirectX 12", "1.5.6").Single(i => i.Entry.Id == "noexcuse-fg") is { Compat: not Compat.Incompatible, Preselect: false }, "NoExcuse-FG: solo Radeon RX 6000 a 9000, DirectX 12 e ILION 1.5.6; nunca marcado de antemano");
}
// Setup 0.5.0 — ÓRBITA (receta por datos), una versión de Mochizuki por arquitectura, DLSSG-XeFG build-37 y DLSS para AMD (D4R)
{
    var rdna4 = new GpuArch("rdna4", "amd", "RDNA 4", "");
    string[] Nr(GpuArch? a) => [.. engine.Resolve(a, "DirectX 12", "1.5.9").Where(i => i.Entry.Id.StartsWith("nr-")).Select(i => i.Entry.Id)];
    Check(Nr(rdna3) is ["nr-mochizuki-012"] && Nr(rdna4) is ["nr-mochizuki"] && Nr(null) is ["nr-mochizuki"] && Nr(rtx30).Length == 0, "Neural Rendering: 0.1.2 en RDNA 3, 0.1.1 en RDNA 4, nada en RTX");
    Check(engine.Resolve(rtx30, "DirectX 12", "1.5.9").Single(i => i.Entry.Id == "orbita") is { Compat: Compat.Compatible, Preselect: true }
          && engine.Resolve(rdna3, "DirectX 12", "1.5.8").Single(i => i.Entry.Id == "orbita").Compat == Compat.Incompatible
          && engine.Resolve(rdna3, "Vulkan", "1.5.9").Single(i => i.Entry.Id == "orbita").Compat == Compat.Incompatible, "ÓRBITA: recomendada en cualquier GPU con ILION 1.5.9 y DirectX 12");
    Check(engine.Resolve(rtx30, "DirectX 12", "1.5.9").Single(i => i.Entry.Id == "d4r").Compat == Compat.Incompatible && engine.Resolve(rdna3, "DirectX 12", "1.5.9").Single(i => i.Entry.Id == "d4r") is { Compat: Compat.Warning, Preselect: false },
        "DLSS para AMD: opcional en RDNA 3 y 4, no en NVIDIA");
    D4rPlugin.Accepted = false;
    Check(!D4rPlugin.NeedsConsent([SetupEngine.RecipeFor(catalog.Mods.Single(m => m.Id == "xmx"))!]) && D4rPlugin.Skip(@"d4r\install.ps1") && D4rPlugin.Skip(@"d4r\python\a.zip") && !D4rPlugin.Skip(@"d4r\licenses\d4r-LICENSE.txt") && !D4rPlugin.Skip("d4r.asi") && D4rPlugin.Skip("OptiPatcher.asi"), "DLSS para AMD: solo se copia lo que usa el juego");
    if (!noNetwork)
    {
        var nRoot = Path.Combine(lab, "JuegoNuevos");
        if (Directory.Exists(nRoot)) Directory.Delete(nRoot, true);
        var nDir = Directory.CreateDirectory(Path.Combine(nRoot, "bin")).FullName;
        var nExe = Path.Combine(nDir, "JuegoNuevos.exe");
        File.Copy(Path.Combine(reference, "OptiScaler", "plugins", "OptiPatcher.asi"), nExe);
        File.Copy(Path.Combine(reference, "dxgi.dll"), Path.Combine(nDir, "dxgi.dll"));
        File.WriteAllText(Path.Combine(nDir, "OptiScaler.ini"), "[Upscalers]\r\nDx12Upscaler=auto\r\n");
        manual.Add(nExe);
        var nGame = manual.Scan().Games.Single(x => x.Executable == nExe); var nId = SetupEngine.GameId(nGame);
        var nBefore = Snap(nRoot);
        engine.Arch = rdna3;
        Check(engine.MissingOrbita(nDir, "DirectX 12", "1.5.9") is not null, "ÓRBITA: al actualizar ILION se añade si falta");
        var ids = new List<string> { "orbita", "fakemichau" }; if (D4rPlugin.NvidiaReady) ids.Add("d4r"); else Console.WriteLine("[--] D4R: sin los archivos de NVIDIA aceptados en este PC; instalación omitida");
        // La red de NVIDIA, de una copia de este PC (ILION_NVNGX_DLSSNR): las redes de Mochizuki 0.1.2 se construyen con su propia herramienta
        var nrDll = Environment.GetEnvironmentVariable("ILION_NVNGX_DLSSNR") ?? ""; if (File.Exists(nrDll)) ids.Add("nr-mochizuki-012");
        var t1 = DateTime.Now; var nSteps = new List<ModProgress>();
        var nRun = await ModBatch.RunAsync(new ModInstaller(http, dataDir, engine.Operations), engine.Operations, engine.Updates, nId, nDir, [.. ids.Select(id => new BatchRequest(SetupEngine.RecipeFor(catalog.Mods.Single(m => m.Id == id))!))], File.Exists(nrDll) ? [reference, Path.GetDirectoryName(nrDll)!] : [reference], new Sync<ModProgress>(nSteps.Add), default);
        Console.WriteLine($"   {string.Join(", ", nRun.Installed)} en {(DateTime.Now - t1).TotalSeconds:0} s · {string.Join(" | ", nRun.Failed.Select(f => f.Error))}");
        Check(nRun.Installed.Length == ids.Count && File.Exists(Path.Combine(nDir, @"OptiScaler\custom\ORBITA\dlssg\nvngx_dlssg.dll")) && File.Exists(Path.Combine(nDir, @"OptiScaler\custom\ORBITA\LICENCIA-ORBITA.txt"))
              && File.Exists(Path.Combine(nDir, @"OptiScaler\custom\DLSSG-XeFG\dlssg\dlssg_to_xefg_intel_is_better.dll")) && engine.MissingOrbita(nDir, "DirectX 12", "1.5.9") is null, "ÓRBITA y DLSSG-XeFG build-37: cada uno en la carpeta que lee ILION");
        if (ids.Contains("nr-mochizuki-012"))
            Check(File.Exists(Path.Combine(nDir, @"ILION\NR\Mochizuki\0.1.2-alpha-hotfix\dlssnr-amd.asi")) && Directory.GetFiles(Path.Combine(nDir, MochiModels.GameFolder), "*OPTIMIZED.bin").Length == 2 && !File.Exists(Path.Combine(nDir, "nvngx_dlssnr.dll")), "Mochizuki 0.1.2: sus redes se construyen en este PC y quedan en su carpeta");
        if (ids.Contains("d4r"))
        {
            var d = Path.Combine(nDir, @"OptiScaler\plugins");
            Check(new[] { "d4r.asi", @"d4r\nvngx.dll", @"d4r\nvngx_dlss.dll", @"d4r\ngx\_nvngx.dll", @"d4r\d4r.ini", @"d4r\licenses\d4r-LICENSE.txt" }.All(f => File.Exists(Path.Combine(d, f))) && Directory.Exists(Path.Combine(d, @"d4r\engine\k"))
                  && !File.Exists(Path.Combine(d, @"d4r\install.ps1")) && !Directory.Exists(Path.Combine(d, @"d4r\python")), "DLSS para AMD: completo, con sus modelos y sin las herramientas de instalación");
            Check(File.ReadAllText(Path.Combine(nDir, "OptiScaler.ini")) == "[Upscalers]\r\nDx12Upscaler=auto\r\n" && !Directory.EnumerateFiles(nDir, "*.d4r-backup*").Any(), "DLSS para AMD: la configuración del usuario no se toca");
            File.WriteAllText(Path.Combine(d, @"d4r\d4r_nvngx.log"), "x");
            var dMod = SetupEngine.RecipeFor(catalog.Mods.Single(m => m.Id == "d4r"))!;
            ModBatch.RestoreMod(engine.Operations, nId, nDir, ModBatch.InstallOf(engine.Operations, nId, dMod)!, dMod);
            Check(!Directory.Exists(Path.Combine(d, "d4r")) && !File.Exists(Path.Combine(d, "d4r.asi")) && ModInstaller.Installed(SetupEngine.RecipeFor(catalog.Mods.Single(m => m.Id == "orbita"))!, nDir), "DLSS para AMD: «Quitar» lo retira entero y deja los demás mods");
        }
        ModBatch.RestoreBatch(engine.Operations, nId, nRun.BatchId);
        Directory.CreateDirectory(Path.Combine(nDir, "OptiScaler"));
        Check(Snap(nRoot).SequenceEqual(nBefore), "Los mods nuevos se deshacen y el juego queda como estaba");
    }
}
Check(Snap(reference).SequenceEqual(referenceBefore), "El paquete de referencia no se modificó");
// Setup 0.4.6: la nvngx_dlssnr.dll de Neural Rendering por huella exacta (la extracción de Mochizuki sale con «código 1» con otra)
{
    var nvSpec = new MochiModelSpec("310.9.16", [], []);
    var nvDep = MochiModels.Dll(nvSpec);
    // La DLL de NVIDIA no va en el repositorio: la ruta de una copia 310.9.16 exacta se da con ILION_NVNGX_DLSSNR (y la 310.8.0, con ILION_NVNGX_DLSSNR_3108)
    var goodDll = Environment.GetEnvironmentVariable("ILION_NVNGX_DLSSNR") ?? "";
    if (!File.Exists(goodDll)) Console.WriteLine("[--] NR 0.4.6: sin ILION_NVNGX_DLSSNR (nvngx_dlssnr.dll 310.9.16); pruebas de huella omitidas");
    else
    {
        Check(ModRequirements.Problem(nvDep, goodDll) is null, "NR 0.4.6: la nvngx_dlssnr.dll 310.9.16 exacta vale (versión, firma y huella)");
        var nvLab = Path.Combine(lab, "nr-huella");
        if (Directory.Exists(nvLab)) Directory.Delete(nvLab, true);
        Directory.CreateDirectory(nvLab);
        // Misma versión, otra compilación: un byte cambiado. Sin exigir firma, solo la huella la delata
        var bytes = File.ReadAllBytes(goodDll);
        bytes[bytes.Length / 2] ^= 0x5A;
        var otherBuild = Path.Combine(nvLab, "otra", "nvngx_dlssnr.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(otherBuild)!);
        File.WriteAllBytes(otherBuild, bytes);
        var why = ModRequirements.Problem(nvDep with { Signer = null }, otherBuild);
        Check(why is not null && why.Contains("compilación exacta"), "NR 0.4.6: otra compilación que dice 310.9.16 se rechaza por su huella, con motivo claro");
        Check(ModRequirements.Problem(nvDep, otherBuild) is not null, "NR 0.4.6: con firma exigida, la copia alterada también se rechaza");
        var amsterdam = Environment.GetEnvironmentVariable("ILION_NVNGX_DLSSNR_3108") ?? "";
        if (File.Exists(amsterdam))
            Check(ModRequirements.Problem(nvDep, amsterdam) is not null, "NR 0.4.6: la 310.8.0 (solo una red) no se admite");
        // La copia mala que Setup guardó antes se descarta y se encuentra la buena en otra carpeta
        var data = Path.Combine(nvLab, "datos");
        Directory.CreateDirectory(Path.Combine(data, "NVIDIA"));
        File.Copy(otherBuild, Path.Combine(data, "NVIDIA", "nvngx_dlssnr.dll"));
        var nvExe = Path.Combine(nvLab, "juego");
        Directory.CreateDirectory(nvExe);
        var rejected = new List<string>();
        var found = MochiModels.FindDll(nvSpec, nvExe, data, [Path.GetDirectoryName(goodDll)!, Path.Combine(nvLab, "otra")], CancellationToken.None, rejected);
        Check(found is not null && ModRequirements.Problem(nvDep, found) is null, $"NR 0.4.6: encuentra una copia exacta ({found ?? "ninguna"})");
        Check(!File.Exists(Path.Combine(data, "NVIDIA", "nvngx_dlssnr.dll")) && rejected.Any(r => r.Contains(@"datos\NVIDIA")),
              "NR 0.4.6: la copia guardada que no vale se descarta (Verificar y reparar no la reutiliza)");
        // Sin ninguna buena: el error dice qué hace falta y qué copias no valen
        var none = MochiModels.FindDll(nvSpec, nvExe, Path.Combine(nvLab, "datos2"), [Path.Combine(nvLab, "otra")], CancellationToken.None, rejected = []);
        Check(none is null || ModRequirements.Problem(nvDep, none) is null, "NR 0.4.6: nunca devuelve una copia que no vale");
        Directory.Delete(nvLab, true);
    }
}

// Setup 0.4.7: un .exe de más de 2 GB (issue #1): antes PEReader lanzaba ArgumentException y Setup no terminaba de cargar
{
    var bigRoot = Path.Combine(Path.GetTempPath(), "ilion-exe-grande-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(bigRoot);
    try
    {
        var bigExe = Path.Combine(bigRoot, "JuegoGrande.exe");
        // Un .exe del sistema que importe DirectX, para que la comparación de importaciones diga algo
        var model = Directory.EnumerateFiles(Environment.SystemDirectory, "*.exe").First(f => ApiDetection.Inspect(f).Length > 0);
        File.Copy(model, bigExe);
        var small = ApiDetection.Inspect(bigExe);
        using (var fsctl = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("fsutil", $"sparse setflag \"{bigExe}\"") { CreateNoWindow = true, UseShellExecute = false })!) fsctl.WaitForExit();
        using (var grow = new FileStream(bigExe, FileMode.Open, FileAccess.Write)) grow.SetLength(2600L * 1024 * 1024);
        var found = ExecutableResolver.Find(bigRoot, "Juego Grande");
        Check(found?.Path == bigExe && found.Score > 0, $"Exe de más de 2 GB: se encuentra sin error (puntuación {found?.Score})");
        Check(ApiDetection.Inspect(bigExe).Select(a => a.Name).SequenceEqual(small.Select(a => a.Name)) && small.Length > 0, $"Exe de más de 2 GB: mismas importaciones que el original ({small.Length})");
    }
    finally { Directory.Delete(bigRoot, true); }
}

Console.WriteLine(fails == 0 ? $"ILION SETUP: {count}/{count} CORRECTO" : $"ILION SETUP: {fails} FALLOS de {count}");
return fails == 0 ? 0 : 1;

/// <summary>Descarga real, pero cambia un byte de cada manifiesto (no de su firma): simula una manipulación por el camino.</summary>
internal sealed class Tamper(HttpClient real) : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var bytes = await real.GetByteArrayAsync(request.RequestUri, token);
        if (request.RequestUri!.AbsolutePath.EndsWith(".json")) bytes[bytes.Length / 2] ^= 0x01;
        return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
    }
}

internal sealed class LocalRelease(string? folder) : DelegatingHandler(new HttpClientHandler())
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var uri = request.RequestUri!;
        if (folder is null || !uri.AbsolutePath.Contains("/releases/download/") || Path.Combine(folder, Path.GetFileName(uri.LocalPath)) is var file && !File.Exists(file)) return base.SendAsync(request, token);
        Console.WriteLine($"   [local] {Path.GetFileName(uri.LocalPath)}");
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(File.OpenRead(Path.Combine(folder, Path.GetFileName(uri.LocalPath)))), RequestMessage = request });
    }
}

internal sealed class NoNetwork : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => throw new HttpRequestException("Sin conexión (prueba).");
}
internal sealed class Sync<T>(Action<T> report) : IProgress<T> { public void Report(T value) { lock (this) report(value); } }

internal static class NativeLinksTest
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    internal static extern bool CreateHardLinkW(string link, string target, IntPtr security);
}
