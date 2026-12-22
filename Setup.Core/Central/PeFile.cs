using System.Reflection.PortableExecutable;

namespace Ilion.Client;

/// <summary>Setup 0.4.7: PEReader rechaza con ArgumentException los archivos de más de 2 GB (hay juegos con el .exe así de grande y
/// Setup no terminaba de cargar). Las cabeceras y las importaciones están al principio: basta con darle los primeros 2 GB.</summary>
internal static class PeFile
{
    public static PEReader Open(Stream stream) => stream.Length > int.MaxValue
        ? new PEReader(stream, PEStreamOptions.Default, int.MaxValue)
        : new PEReader(stream);
}
