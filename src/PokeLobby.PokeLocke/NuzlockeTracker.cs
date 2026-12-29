using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using PKHeX.Core;

namespace PokeLobby.PokeLocke;

/// <summary>Estados posibles de una entrada del Nuzlocke Tracker.</summary>
public static class TrackerEstado
{
    public const string Vivo = "vivo";
    public const string Muerto = "muerto";
    public const string Fallada = "fallada";
    public const string Robado = "robado";
}

/// <summary>Origen de obtención de un Pokémon en el Nuzlocke Tracker.</summary>
public static class TrackerOrigen
{
    public const string Captura = "captura";
    public const string Gachapon = "gachapon";
    public const string Intercambio = "intercambio";
}

/// <summary>Registro individual de un Pokémon (o ruta fallada) en el Tracker local de una ROM.</summary>
public sealed class EntradaTracker
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];

    [JsonPropertyName("pid")]
    public uint Pid { get; set; }

    [JsonPropertyName("species")]
    public ushort Species { get; set; }

    [JsonPropertyName("initialSpecies")]
    public ushort InitialSpecies { get; set; }

    [JsonPropertyName("speciesName")]
    public string SpeciesName { get; set; } = "";

    [JsonPropertyName("nickname")]
    public string Nickname { get; set; } = "";

    [JsonPropertyName("level")]
    public int Level { get; set; }

    [JsonPropertyName("shiny")]
    public bool Shiny { get; set; }

    [JsonPropertyName("metLocationId")]
    public int MetLocationId { get; set; }

    [JsonPropertyName("ruta")]
    public string Ruta { get; set; } = "";

    [JsonPropertyName("estado")]
    public string Estado { get; set; } = TrackerEstado.Vivo;

    [JsonPropertyName("motivoMuerte")]
    public string? MotivoMuerte { get; set; }

    [JsonPropertyName("evoluciones")]
    public int Evoluciones { get; set; }

    [JsonPropertyName("capturadoEn")]
    public long CapturadoEn { get; set; }

    [JsonPropertyName("muertoEn")]
    public long? MuertoEn { get; set; }

    [JsonPropertyName("enEquipo")]
    public bool EnEquipo { get; set; }

    [JsonPropertyName("box")]
    public int Box { get; set; } = -1;

    /// <summary>Si el usuario pulsó «Deshacer baja», evita volver a marcarlo caído hasta que cure y salga del cementerio.</summary>
    [JsonPropertyName("muerteDeshecha")]
    public bool MuerteDeshecha { get; set; }

    /// <summary>Origen del Pokémon: captura, gachapon o intercambio.</summary>
    [JsonPropertyName("origen")]
    public string Origen { get; set; } = TrackerOrigen.Captura;
}

/// <summary>
/// Resumen NUMÉRICO compartido en Firebase (<c>/lockes/{id}/players/{tag}/trackerSummary</c>).
/// Cero spoilers: no incluye especies, motes ni rutas.
/// </summary>
public sealed class TrackerSummary
{
    [JsonPropertyName("medallas")]
    public int Medallas { get; set; }

    [JsonPropertyName("capturas")]
    public int Capturas { get; set; }

    [JsonPropertyName("vivos")]
    public int Vivos { get; set; }

    [JsonPropertyName("muertes")]
    public int Muertes { get; set; }

    [JsonPropertyName("rutasFalladas")]
    public int RutasFalladas { get; set; }

    [JsonPropertyName("evoluciones")]
    public int Evoluciones { get; set; }

    [JsonPropertyName("updatedAt")]
    public long UpdatedAt { get; set; }
}

/// <summary>Estado persistente del Nuzlocke Tracker para una ROM concreta.</summary>
public sealed class TrackerRun
{
    [JsonPropertyName("romPath")]
    public string RomPath { get; set; } = "";

    /// <summary>Índice 0-based de la caja de cementerio. -1 = última caja automática.</summary>
    [JsonPropertyName("cajaCementerio")]
    public int CajaCementerio { get; set; } = -1;

    [JsonPropertyName("totalCajas")]
    public int TotalCajas { get; set; }

    [JsonPropertyName("medallas")]
    public int Medallas { get; set; }

    [JsonPropertyName("inicializado")]
    public bool Inicializado { get; set; }

    [JsonPropertyName("actualizadoEn")]
    public long ActualizadoEn { get; set; }

    [JsonPropertyName("entradas")]
    public List<EntradaTracker> Entradas { get; set; } = [];

    [JsonPropertyName("pidsRobados")]
    public List<uint> PidsRobados { get; set; } = [];

    public int CajaCementerioEfectiva(int boxCount)
    {
        if (boxCount <= 0) return -1;
        return CajaCementerio >= 0 && CajaCementerio < boxCount
            ? CajaCementerio
            : boxCount - 1;
    }

    public TrackerSummary Resumen() => new()
    {
        Medallas = Medallas,
        Capturas = Entradas.Count(e => e.Estado is TrackerEstado.Vivo or TrackerEstado.Muerto),
        Vivos = Entradas.Count(e => e.Estado == TrackerEstado.Vivo),
        Muertes = Entradas.Count(e => e.Estado == TrackerEstado.Muerto),
        RutasFalladas = Entradas.Count(e => e.Estado == TrackerEstado.Fallada),
        Evoluciones = Entradas.Sum(e => e.Evoluciones),
        UpdatedAt = ActualizadoEn > 0 ? ActualizadoEn : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
    };
}

/// <summary>Resultado incremental de comparar el .sav con el estado anterior del Tracker.</summary>
public sealed class TrackerDiff
{
    public bool EsLineaBase { get; set; }
    public int NuevasCapturas { get; set; }
    public int NuevasMuertes { get; set; }
    public int NuevasEvoluciones { get; set; }
    public int MedallasAnteriores { get; set; }
    public int MedallasNuevas { get; set; }
    public List<string> Eventos { get; set; } = [];
    public bool HayCambios => EsLineaBase || NuevasCapturas > 0 || NuevasMuertes > 0 || NuevasEvoluciones > 0 || MedallasNuevas != MedallasAnteriores;
}

/// <summary>
/// Motor de sincronización del Nuzlocke Tracker: compara un <see cref="SaveFile"/> contra un
/// <see cref="TrackerRun"/> para detectar capturas + ruta (Met Location), evoluciones, medallas
/// y muertes (caja de cementerio o 0 HP al guardar).
/// </summary>
public static class NuzlockeTrackerService
{
    public static TrackerDiff SincronizarConSave(TrackerRun run, SaveFile sav)
    {
        var diff = new TrackerDiff
        {
            EsLineaBase = !run.Inicializado,
            MedallasAnteriores = run.Medallas,
        };

        var ahora = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var strings = GameInfo.GetStrings("es");
        run.TotalCajas = sav.BoxCount;
        var cajaRip = run.CajaCementerioEfectiva(sav.BoxCount);

        var medallas = ContarMedallas(sav);
        if (medallas > run.Medallas || !run.Inicializado)
            run.Medallas = medallas;
        diff.MedallasNuevas = run.Medallas;
        if (run.Inicializado && diff.MedallasNuevas > diff.MedallasAnteriores)
            diff.Eventos.Add($"🏅 Medallas: {diff.MedallasAnteriores} → {diff.MedallasNuevas}");

        var porClave = run.Entradas
            .Where(e => e.Estado != TrackerEstado.Fallada && e.Pid != 0)
            .GroupBy(e => e.Pid)
            .ToDictionary(g => g.Key, g => g.ToList());
        var emparejadosEnPase = new HashSet<string>(StringComparer.Ordinal);

        var procesados = new List<(PKM Pkm, bool EnEquipo, int Box)>();
        for (var i = 0; i < 6; i++)
        {
            var p = sav.GetPartySlotAtIndex(i);
            if (p.Species == 0 || p.IsEgg) continue;
            procesados.Add((p, true, -1));
        }
        if (sav.HasBox)
        {
            for (var b = 0; b < sav.BoxCount; b++)
            {
                for (var s = 0; s < sav.BoxSlotCount; s++)
                {
                    var p = sav.GetBoxSlotAtIndex(b, s);
                    if (p.Species == 0 || p.IsEgg) continue;
                    procesados.Add((p, false, b));
                }
            }
        }

        foreach (var (p, enEquipo, box) in procesados)
        {
            var nombreEspecie = p.Species < strings.Species.Count ? strings.Species[p.Species] : "#" + p.Species;
            var mote = string.IsNullOrWhiteSpace(p.Nickname) ? nombreEspecie : p.Nickname;
            var enCementerio = !enEquipo && cajaRip >= 0 && box == cajaRip;
            var debilitado = enEquipo && p.Stat_HPCurrent <= 0;
            var clave = ClaveTracker(p);

            EntradaTracker? existente = null;
            if (porClave.TryGetValue(clave, out var candidatas))
            {
                existente = candidatas.FirstOrDefault(c => !emparejadosEnPase.Contains(c.Id) && c.Species == p.Species)
                    ?? candidatas.FirstOrDefault(c => !emparejadosEnPase.Contains(c.Id));
            }

            if (existente is not null)
            {
                emparejadosEnPase.Add(existente.Id);
                existente.Level = p.CurrentLevel;
                existente.Nickname = mote;
                existente.Shiny = p.IsShiny;
                existente.EnEquipo = enEquipo;
                existente.Box = box;
                var origenDetectado = DetectarOrigen(p, sav);
                if (origenDetectado != TrackerOrigen.Captura)
                    existente.Origen = origenDetectado;
                else if (string.IsNullOrWhiteSpace(existente.Origen))
                    existente.Origen = TrackerOrigen.Captura;
                if (existente.Origen == TrackerOrigen.Gachapon && (string.IsNullOrWhiteSpace(existente.Ruta) || existente.Ruta == "Inicial / Regalo"))
                    existente.Ruta = "Gachapón";
                else if (existente.Origen == TrackerOrigen.Intercambio && (string.IsNullOrWhiteSpace(existente.Ruta) || existente.Ruta == "Inicial / Regalo"))
                    existente.Ruta = "Intercambio";

                if (p.Species != existente.Species)
                {
                    var antes = string.IsNullOrWhiteSpace(existente.SpeciesName) ? "#" + existente.Species : existente.SpeciesName;
                    existente.Species = p.Species;
                    existente.SpeciesName = nombreEspecie;
                    existente.Evoluciones++;
                    if (run.Inicializado)
                    {
                        diff.NuevasEvoluciones++;
                        diff.Eventos.Add($"✨ Evolución: {mote} ({antes} → {nombreEspecie})");
                    }
                }

                if (existente.Estado == TrackerEstado.Vivo)
                {
                    if (!debilitado && !enCementerio)
                    {
                        existente.MuerteDeshecha = false;
                    }
                    else if (!existente.MuerteDeshecha)
                    {
                        if (debilitado)
                        {
                            existente.Estado = TrackerEstado.Muerto;
                            existente.MotivoMuerte = "0 HP al guardar";
                            existente.MuertoEn = ahora;
                            if (run.Inicializado)
                            {
                                diff.NuevasMuertes++;
                                diff.Eventos.Add($"💀 Caído (0 HP): {mote} Nv{p.CurrentLevel}");
                            }
                        }
                        else if (enCementerio)
                        {
                            existente.Estado = TrackerEstado.Muerto;
                            existente.MotivoMuerte = $"Caja {cajaRip + 1} (cementerio)";
                            existente.MuertoEn = ahora;
                            if (run.Inicializado)
                            {
                                diff.NuevasMuertes++;
                                diff.Eventos.Add($"💀 Cementerio (Caja {cajaRip + 1}): {mote} Nv{p.CurrentLevel}");
                            }
                        }
                    }
                }
            }
            else
            {
                var origen = DetectarOrigen(p, sav);
                var ruta = NombreRuta(p, origen);
                var estadoInicial = (debilitado || enCementerio) ? TrackerEstado.Muerto : TrackerEstado.Vivo;
                var motivoInicial = debilitado ? "0 HP al guardar"
                    : enCementerio ? $"Caja {cajaRip + 1} (cementerio)"
                    : null;
                var nueva = new EntradaTracker
                {
                    Pid = clave,
                    Species = p.Species,
                    InitialSpecies = p.Species,
                    SpeciesName = nombreEspecie,
                    Nickname = mote,
                    Level = p.CurrentLevel,
                    Shiny = p.IsShiny,
                    MetLocationId = p.MetLocation,
                    Ruta = ruta,
                    Origen = origen,
                    Estado = estadoInicial,
                    MotivoMuerte = motivoInicial,
                    CapturadoEn = ahora,
                    MuertoEn = estadoInicial == TrackerEstado.Muerto ? ahora : null,
                    EnEquipo = enEquipo,
                    Box = box,
                };
                run.Entradas.Add(nueva);
                emparejadosEnPase.Add(nueva.Id);
                if (!porClave.TryGetValue(clave, out var listaClave))
                    porClave[clave] = listaClave = [];
                listaClave.Add(nueva);

                if (run.Inicializado)
                {
                    diff.NuevasCapturas++;
                    diff.Eventos.Add($"📍 {ruta}: capturado {mote} ({nombreEspecie}) Nv{p.CurrentLevel}");
                    if (estadoInicial == TrackerEstado.Muerto)
                    {
                        diff.NuevasMuertes++;
                        diff.Eventos.Add($"💀 Caído ({motivoInicial}): {mote} Nv{p.CurrentLevel}");
                    }
                }
            }
        }

        if (!run.Inicializado)
        {
            run.Inicializado = true;
            diff.Eventos.Add($"📊 Línea base importada: {run.Entradas.Count} Pokémon · {run.Medallas} medalla(s).");
        }

        run.ActualizadoEn = ahora;
        return diff;
    }

    public static bool MarcarCaido(TrackerRun run, uint pid, string motivo = "Manual")
    {
        var e = run.Entradas.FirstOrDefault(x => x.Pid == pid && x.Estado != TrackerEstado.Muerto);
        if (e is null) return false;
        e.Estado = TrackerEstado.Muerto;
        e.MotivoMuerte = motivo;
        e.MuertoEn = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        run.ActualizadoEn = e.MuertoEn.Value;
        return true;
    }

    public static bool DeshacerMuerte(TrackerRun run, uint pid)
    {
        var e = run.Entradas.FirstOrDefault(x => x.Pid == pid && x.Estado == TrackerEstado.Muerto);
        if (e is null) return false;
        e.Estado = TrackerEstado.Vivo;
        e.MotivoMuerte = null;
        e.MuertoEn = null;
        e.MuerteDeshecha = true;
        run.ActualizadoEn = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        return true;
    }

    public static EntradaTracker RegistrarRutaFallada(TrackerRun run, string nombreRuta, string? nota = null)
    {
        var ahora = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var entrada = new EntradaTracker
        {
            Pid = 0,
            Species = 0,
            InitialSpecies = 0,
            SpeciesName = string.IsNullOrWhiteSpace(nota) ? "Encuentro fallado" : nota.Trim(),
            Nickname = string.IsNullOrWhiteSpace(nota) ? "Sin captura" : nota.Trim(),
            Ruta = nombreRuta.Trim(),
            Estado = TrackerEstado.Fallada,
            CapturadoEn = ahora,
        };
        run.Entradas.Add(entrada);
        run.ActualizadoEn = ahora;
        return entrada;
    }

    public static bool EliminarRutaFallada(TrackerRun run, string id)
    {
        var idx = run.Entradas.FindIndex(e => e.Estado == TrackerEstado.Fallada && string.Equals(e.Id, id, StringComparison.Ordinal));
        if (idx < 0) return false;
        run.Entradas.RemoveAt(idx);
        run.ActualizadoEn = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        return true;
    }

    public static bool EliminarRutaFallada(TrackerRun run, long capturadoEn)
    {
        var idx = run.Entradas.FindIndex(e => e.Estado == TrackerEstado.Fallada && e.CapturadoEn == capturadoEn);
        if (idx < 0) return false;
        run.Entradas.RemoveAt(idx);
        run.ActualizadoEn = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        return true;
    }

    private static uint ClaveTracker(PKM p)
        => p.PID != 0 ? p.PID : HashDeterministaSinPid(p);

    private static uint HashDeterministaSinPid(PKM p)
    {
        unchecked
        {
            uint h = 2166136261u;
            h = (h ^ p.EncryptionConstant) * 16777619u;
            h = (h ^ p.TID16) * 16777619u;
            h = (h ^ p.SID16) * 16777619u;
            h = (h ^ (uint)p.MetLocation) * 16777619u;
            h = (h ^ (uint)p.MetLevel) * 16777619u;
            h = (h ^ (uint)p.IV_HP) * 16777619u;
            h = (h ^ (uint)p.IV_ATK) * 16777619u;
            h = (h ^ (uint)p.IV_DEF) * 16777619u;
            h = (h ^ (uint)p.IV_SPA) * 16777619u;
            h = (h ^ (uint)p.IV_SPD) * 16777619u;
            h = (h ^ (uint)p.IV_SPE) * 16777619u;
            h = (h ^ (uint)p.Ball) * 16777619u;
            h = (h ^ (uint)p.Gender) * 16777619u;
            return h == 0 ? 1u : h;
        }
    }

    private static string DetectarOrigen(PKM p, SaveFile sav)
    {
        var otDistinto = (!string.IsNullOrWhiteSpace(sav.OT) && !string.Equals(p.OriginalTrainerName, sav.OT, StringComparison.Ordinal))
            || p.TID16 != sav.TID16
            || (p.Format >= 3 && p.SID16 != sav.SID16);
        if (otDistinto || p.MetLocation == 30001 || p.MetLocation == 30002)
            return TrackerOrigen.Intercambio;

        if (p.MetLocation == 0 && p.MetLevel == 1 && p.Format >= 3)
            return TrackerOrigen.Gachapon;

        return TrackerOrigen.Captura;
    }

    private static string NombreRuta(PKM p, string origen)
    {
        try
        {
            if (p.MetLocation == 0)
            {
                return origen switch
                {
                    TrackerOrigen.Gachapon => "Gachapón",
                    TrackerOrigen.Intercambio => "Intercambio",
                    _ => "Inicial / Regalo",
                };
            }
            var loc = GameInfo.GetLocationName(false, p.MetLocation, p.Format, p.Format, p.Version);
            if (!string.IsNullOrWhiteSpace(loc)) return loc;
        }
        catch { }
        return $"Zona #{p.MetLocation}";
    }

    private static int ContarMedallas(SaveFile sav) => sav switch
    {
        SAV4 s4 => BitOperations.PopCount((uint)s4.Badges),
        SAV3 s3 => BitOperations.PopCount((uint)s3.Badges),
        SAV2 s2 => BitOperations.PopCount((uint)s2.Badges),
        SAV1 s1 => BitOperations.PopCount((uint)s1.Badges),
        SAV5 s5 => BitOperations.PopCount((uint)s5.Misc.Badges),
        SAV6 s6 => BitOperations.PopCount((uint)s6.Badges),
        SAV8SWSH s8 => BitOperations.PopCount((uint)s8.Badges),
        _ => 0,
    };
}

/// <summary>Persistencia local por ROM de <see cref="TrackerRun"/> en <c>datos\tracker_*.json</c>.</summary>
public static class TrackerStore
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    private static string RutaArchivo(string datosDir, string romPath)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(romPath.Trim().ToLowerInvariant())))[..12];
        return Path.Combine(datosDir, $"tracker_{hash}.json");
    }

    public static TrackerRun Cargar(string datosDir, string romPath)
    {
        try
        {
            var ruta = RutaArchivo(datosDir, romPath);
            if (!File.Exists(ruta))
                return new TrackerRun { RomPath = romPath };
            var run = JsonSerializer.Deserialize<TrackerRun>(File.ReadAllText(ruta), Json) ?? new TrackerRun();
            run.RomPath = romPath;
            return run;
        }
        catch
        {
            return new TrackerRun { RomPath = romPath };
        }
    }

    public static void Guardar(string datosDir, TrackerRun run)
    {
        Directory.CreateDirectory(datosDir);
        File.WriteAllText(RutaArchivo(datosDir, run.RomPath), JsonSerializer.Serialize(run, Json));
    }
}
