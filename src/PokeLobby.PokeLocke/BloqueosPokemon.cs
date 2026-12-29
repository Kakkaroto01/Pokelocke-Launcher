using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using PKHeX.Core;

namespace PokeLobby.PokeLocke;

/// <summary>
/// Resumen mínimo de un Pokémon de un jugador para el selector visual del rival.
/// NO incluye IVs, EVs, ataques, habilidad ni naturaleza (cero spoilers).
/// </summary>
public sealed class RosterPokemonDto
{
    [JsonPropertyName("pid")]
    public uint Pid { get; set; }

    [JsonPropertyName("partyIndex")]
    public int PartyIndex { get; set; } = -1;

    [JsonPropertyName("box")]
    public int Box { get; set; } = -1;

    [JsonPropertyName("slot")]
    public int Slot { get; set; } = -1;

    [JsonPropertyName("species")]
    public ushort Species { get; set; }

    [JsonPropertyName("nickname")]
    public string Nickname { get; set; } = "";

    [JsonPropertyName("level")]
    public int Level { get; set; }

    [JsonPropertyName("shiny")]
    public bool Shiny { get; set; }

    [JsonPropertyName("fainted")]
    public bool Fainted { get; set; }

    [JsonIgnore]
    public bool EsEquipo => PartyIndex >= 0;

    [JsonIgnore]
    public UbicacionPkm Ubicacion => new(PartyIndex, Box, Slot);

    public string Etiqueta()
    {
        var strings = GameInfo.GetStrings("es");
        var nombre = string.IsNullOrWhiteSpace(Nickname)
            ? (Species > 0 && Species < strings.Species.Count ? strings.Species[Species] : "#" + Species)
            : Nickname;
        var lugar = EsEquipo
            ? $"Equipo {PartyIndex + 1}"
            : $"Caja {Box + 1} · slot {Slot + 1}";
        return $"{lugar} — {nombre} Nv{Level}";
    }
}

/// <summary>
/// Instantánea del equipo + cajas de un jugador subida a
/// <c>/lockes/{lockeId}/players/{playerTag}/rosterSnapshot</c>.
/// </summary>
public sealed class RosterSnapshot
{
    [JsonPropertyName("updatedAt")]
    public long UpdatedAt { get; set; }

    [JsonPropertyName("gameName")]
    public string GameName { get; set; } = "";

    [JsonPropertyName("pokemon")]
    public List<RosterPokemonDto> Pokemon { get; set; } = [];

    /// <summary>Construye la instantánea sin datos competitivos a partir de un SaveFile.</summary>
    public static RosterSnapshot Construir(SaveFile sav, string gameName = "")
    {
        var strings = GameInfo.GetStrings("es");
        var lista = new List<RosterPokemonDto>();

        for (var i = 0; i < 6; i++)
        {
            var p = sav.GetPartySlotAtIndex(i);
            if (p.Species == 0 || p.IsEgg) continue;
            var nombre = string.IsNullOrWhiteSpace(p.Nickname)
                ? (p.Species < strings.Species.Count ? strings.Species[p.Species] : "#" + p.Species)
                : p.Nickname;
            lista.Add(new RosterPokemonDto
            {
                Pid = p.PID,
                PartyIndex = i,
                Box = -1,
                Slot = -1,
                Species = p.Species,
                Nickname = nombre,
                Level = p.CurrentLevel,
                Shiny = p.IsShiny,
                Fainted = p.Stat_HPCurrent <= 0,
            });
        }

        if (sav.HasBox)
        {
            for (var box = 0; box < sav.BoxCount; box++)
            {
                for (var slot = 0; slot < sav.BoxSlotCount; slot++)
                {
                    var p = sav.GetBoxSlotAtIndex(box, slot);
                    if (p.Species == 0 || p.IsEgg) continue;
                    var nombre = string.IsNullOrWhiteSpace(p.Nickname)
                        ? (p.Species < strings.Species.Count ? strings.Species[p.Species] : "#" + p.Species)
                        : p.Nickname;
                    lista.Add(new RosterPokemonDto
                    {
                        Pid = p.PID,
                        PartyIndex = -1,
                        Box = box,
                        Slot = slot,
                        Species = p.Species,
                        Nickname = nombre,
                        Level = p.CurrentLevel,
                        Shiny = p.IsShiny,
                        Fainted = false,
                    });
                }
            }
        }

        return new RosterSnapshot
        {
            UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            GameName = gameName,
            Pokemon = lista,
        };
    }
}

/// <summary>
/// Bloqueos persistentes por PID de un jugador dentro de un locke:
/// · <see cref="ShieldedPids"/>: Pokémon protegidos permanentemente por Escudo (carta 92).
/// · <see cref="RejectedPids"/>: Pokémon bloqueados por Rechazo (carta 91) — el propietario no puede mejorarlos con cartas.
/// </summary>
public sealed class PokemonLocks
{
    [JsonPropertyName("shieldedPids")]
    public List<uint> ShieldedPids { get; set; } = [];

    [JsonPropertyName("rejectedPids")]
    public List<uint> RejectedPids { get; set; } = [];

    public bool TieneEscudo(uint pid) => pid != 0 && ShieldedPids.Contains(pid);

    public bool TieneRechazo(uint pid) => pid != 0 && RejectedPids.Contains(pid);

    public bool AnadirEscudo(uint pid)
    {
        if (pid == 0 || ShieldedPids.Contains(pid)) return false;
        ShieldedPids.Add(pid);
        return true;
    }

    public bool AnadirRechazo(uint pid)
    {
        if (pid == 0 || RejectedPids.Contains(pid)) return false;
        RejectedPids.Add(pid);
        return true;
    }

    public bool QuitarPid(uint pid)
    {
        if (pid == 0) return false;
        var a = ShieldedPids.Remove(pid);
        var b = RejectedPids.Remove(pid);
        return a || b;
    }

    /// <summary>
    /// En Gen 3/4 cambiar naturaleza o shiny regenera el PID: migra Escudo y Rechazo al nuevo PID.
    /// </summary>
    public bool MigrarPid(uint anterior, uint nuevo)
    {
        if (anterior == 0 || nuevo == 0 || anterior == nuevo) return false;
        var cambio = false;
        if (ShieldedPids.Remove(anterior))
        {
            if (!ShieldedPids.Contains(nuevo)) ShieldedPids.Add(nuevo);
            cambio = true;
        }
        if (RejectedPids.Remove(anterior))
        {
            if (!RejectedPids.Contains(nuevo)) RejectedPids.Add(nuevo);
            cambio = true;
        }
        return cambio;
    }

    /// <summary>Une los bloqueos locales con los remotos de Firebase sin perder ninguno.</summary>
    public void MezclarCon(PokemonLocks? otro)
    {
        if (otro is null) return;
        foreach (var pid in otro.ShieldedPids) AnadirEscudo(pid);
        foreach (var pid in otro.RejectedPids) AnadirRechazo(pid);
    }
}

/// <summary>Persistencia local en JSON de <see cref="PokemonLocks"/> (respaldo + uso offline).</summary>
public static class BloqueosStore
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    private static string Ruta(string datosDir, string lockeId, string playerTag)
    {
        var limpioLocke = Limpiar(lockeId);
        var limpioTag = Limpiar(playerTag);
        return Path.Combine(datosDir, $"locks_{limpioLocke}_{limpioTag}.json");
    }

    private static string Limpiar(string s)
    {
        var invalidos = Path.GetInvalidFileNameChars();
        return new string(s.Select(c => invalidos.Contains(c) ? '_' : c).ToArray());
    }

    public static PokemonLocks Cargar(string datosDir, string lockeId, string playerTag)
    {
        try
        {
            var ruta = Ruta(datosDir, lockeId, playerTag);
            if (!File.Exists(ruta)) return new PokemonLocks();
            return JsonSerializer.Deserialize<PokemonLocks>(File.ReadAllText(ruta), Json) ?? new PokemonLocks();
        }
        catch
        {
            return new PokemonLocks();
        }
    }

    public static void Guardar(string datosDir, string lockeId, string playerTag, PokemonLocks locks)
    {
        Directory.CreateDirectory(datosDir);
        File.WriteAllText(Ruta(datosDir, lockeId, playerTag), JsonSerializer.Serialize(locks, Json));
    }
}
