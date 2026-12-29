using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using PokeLobby.Watcher;

namespace PokeLobby.PokeLocke;

/// <summary>
/// Soporte para variantes de PKHeX (forks personalizados como USUM Gen7 Expansion de Aqua-0).
/// La variante se ejecuta como proceso aparte (bridge) porque tiene el mismo nombre de ensamblado
/// que el PKHeX oficial pero contenido distinto, y no pueden cargarse ambos en el mismo proceso.
/// </summary>
public static class PkhexVariants
{
    /// <summary>
    /// Nombre de la variante incluida en el vendor para USUM Expanded (Gen7 Expansion de Aqua-0).
    /// </summary>
    public const string USUM_GEN7_EXPANSION = "USUM-Gen7Expansion";

    /// <summary>
    /// Megapiedras añadidas por USUM Gen7 Expansion (extraídas de PKHeX.Core.Gen7Expansion.ItemNames).
    /// </summary>
    private static readonly (int Id, string NombreEs, string NombreEn)[] MegapiedrasUsumExpansion =
    [
        (505,  "Golurkita",      "Golurkite"),
        (506,  "Crabominablita", "Crabominite"),
        (507,  "Golisopodita",   "Golisopite"),
        (508,  "Zeraoranita",    "Zeraorite"),
        (509,  "Scovillainita",  "Scovillainite"),
        (510,  "Baxcaliburita",  "Baxcalibrite"),
        (511,  "Glimmoranita",   "Glimmoranite"),
        (512,  "Absolita Z",     "Absolite Z"),
        (513,  "Garchompita Z",  "Garchompite Z"),
        (514,  "Lucarita Z",     "Lucarionite Z"),
        (515,  "Greninjanita",   "Greninjite"),
        (516,  "Floettita",      "Floettite"),
        (517,  "Zygardita",      "Zygardite"),
        (518,  "Meowsticita",    "Meowsticite"),
        (519,  "Magearnita",     "Magearnite"),
        (520,  "Tatsugirita",    "Tatsugirinite"),
        (961,  "Eternatusita",   "Eternatusite"),
        (995,  "Raichunita X",   "Raichunite X"),
        (996,  "Raichunita Y",   "Raichunite Y"),
        (997,  "Clefablita",     "Clefablite"),
        (998,  "Victreebelita",  "Victreebelite"),
        (999,  "Starmita",       "Starminite"),
        (1000, "Dragonitita",    "Dragoninite"),
        (1001, "Meganiumita",    "Meganiumite"),
        (1002, "Feraligatrita",  "Feraligite"),
        (1003, "Skarmorita",     "Skarmorite"),
        (1004, "Froslassita",    "Froslassite"),
        (1005, "Emboarita",      "Emboarite"),
        (1006, "Excadrillita",   "Excadrite"),
        (1007, "Scolipedita",    "Scolipite"),
        (1008, "Scraftita",      "Scraftinite"),
        (1009, "Eelektrossita",  "Eelektrossite"),
        (1010, "Chandelurita",   "Chandelurite"),
        (1011, "Chesnaughtita",  "Chesnaughtite"),
        (1012, "Delphoxita",     "Delphoxite"),
        (1013, "Pyroarita",      "Pyroarite"),
        (1014, "Malamarita",     "Malamarite"),
        (1015, "Barbaraclita",   "Barbaracite"),
        (1016, "Dragalgita",     "Dragalgite"),
        (1017, "Hawluchanita",   "Hawluchanite"),
        (1018, "Drampanita",     "Drampanite"),
        (1019, "Falinksita",     "Falinksite"),
        (1020, "Chimechita",     "Chimechite"),
        (1021, "Staraptorita",   "Staraptite"),
        (1022, "Heatranita",     "Heatranite"),
        (1023, "Darkrainita",    "Darkranite"),
    ];

    /// <summary>Megapiedras adicionales que incorpora la variante indicada.</summary>
    public static IReadOnlyList<(int Id, string NombreEs, string NombreEn)> MegapiedrasExtra(string? variante)
        => string.Equals(variante, USUM_GEN7_EXPANSION, StringComparison.OrdinalIgnoreCase)
            ? MegapiedrasUsumExpansion
            : Array.Empty<(int, string, string)>();

    /// <summary>¿El ID de objeto pertenece a los añadidos/remapeados por la variante y requiere el bridge?</summary>
    public static bool EsObjetoDeVariante(string? variante, int itemId)
        => string.Equals(variante, USUM_GEN7_EXPANSION, StringComparison.OrdinalIgnoreCase)
           && itemId is (>= 505 and <= 520) or (>= 960 and <= 1023);

    /// <summary>Busca por nombre (ES/EN) un objeto específico de la variante.</summary>
    public static int? BuscarObjetoDeVariante(string? variante, string? nombre)
    {
        if (string.IsNullOrWhiteSpace(nombre)) return null;
        var extra = MegapiedrasExtra(variante);
        if (extra.Count == 0) return null;
        var n = JuegosApp.Normalizar(nombre);
        foreach (var (id, es, en) in extra)
        {
            if (JuegosApp.Normalizar(es) == n || JuegosApp.Normalizar(en) == n)
                return id;
        }
        return null;
    }

    /// <summary>
    /// Busca el ejecutable del bridge para una variante concreta dentro de la carpeta vendor.
    /// Devuelve null si no se encuentra.
    /// </summary>
    public static string? BuscarBridge(string vendorDir, string variante)
    {
        if (string.IsNullOrWhiteSpace(vendorDir) || !Directory.Exists(vendorDir))
            return null;

        var ruta = Path.Combine(vendorDir, "PKHeX-Variantes", variante, "PKHeXVariantBridge.exe");
        return File.Exists(ruta) ? ruta : null;
    }

    /// <summary>
    /// Inyecta un objeto en el save usando el bridge de la variante especificada.
    /// Contrato del bridge: PKHeXVariantBridge.exe inject-item <savePath> <canonicalItemId> <amount>
    /// Exit code 0 = éxito, 1 = fallo (mensaje por stderr).
    /// </summary>
    public static async Task<ResultadoAccion> InyectarObjetoConVarianteAsync(
        string vendorDir,
        string variante,
        string savePath,
        ushort itemId,
        int cantidad)
    {
        var bridge = BuscarBridge(vendorDir, variante);
        if (bridge is null)
            return new ResultadoAccion("", AccionEstado.Fallida,
                $"No se encuentra el bridge PKHeX para la variante '{variante}' en {vendorDir}\\PKHeX-Variantes\\{variante}\\PKHeXVariantBridge.exe");

        var args = $"inject-item \"{savePath}\" {itemId} {cantidad}";

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = bridge,
                Arguments = args,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };

            using var proceso = Process.Start(psi)
                ?? throw new InvalidOperationException($"No se pudo iniciar {bridge}");

            var tareaSalida = proceso.StandardOutput.ReadToEndAsync();
            var tareaError = proceso.StandardError.ReadToEndAsync();
            await Task.WhenAll(tareaSalida, tareaError, proceso.WaitForExitAsync());
            var salida = await tareaSalida;
            var error = await tareaError;

            if (proceso.ExitCode == 0)
                return new ResultadoAccion("", AccionEstado.Aplicada,
                    $"Objeto inyectado vía variante {variante}");

            return new ResultadoAccion("", AccionEstado.Fallida,
                $"Bridge PKHeX ({variante}) falló (exit {proceso.ExitCode}): {error}");
        }
        catch (Exception ex)
        {
            return new ResultadoAccion("", AccionEstado.Fallida,
                $"Error ejecutando bridge PKHeX ({variante}): {ex.Message}");
        }
    }

    /// <summary>
    /// Determina si una ROM debe usar una variante de PKHeX basándose en su campo PkhexVariant
    /// o detectando automáticamente USUM Expanded por juego/nombre/archivo.
    /// </summary>
    public static string? ObtenerVarianteParaRom(RomEntry rom)
    {
        if (!string.IsNullOrWhiteSpace(rom.PkhexVariant))
            return rom.PkhexVariant;

        foreach (var campo in new[] { rom.DetectedGame, rom.Name, Path.GetFileNameWithoutExtension(rom.RomPath) })
        {
            if (string.IsNullOrWhiteSpace(campo)) continue;
            var n = JuegosApp.Normalizar(campo.Replace('_', ' ').Replace('-', ' '));
            if (n.Contains("usumexpanded") || n.Contains("usum expanded")
                || n.Contains("gen7expansion") || n.Contains("gen7 expansion")
                || n.Contains("ultrasol expanded") || n.Contains("ultraluna expanded")
                || n.Contains("ultra sun expanded") || n.Contains("ultra moon expanded"))
                return USUM_GEN7_EXPANSION;
        }

        return null;
    }
}