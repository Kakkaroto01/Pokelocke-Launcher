using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using PKHeX.Core;

namespace PokeLobby.PokeLocke;

/// <summary>Resultado de una sincronización hacia Hall of Fame en RTDB.</summary>
public sealed record ResultadoEnvioHof(
    bool Enviado,
    string Motivo,
    int PokemonCreados,
    int PokemonActualizados,
    bool SaveSubido,
    int SaveBytesComprimidos);

/// <summary>Resultado de reparar etapas/Pokémon ya subidos en Firebase a partir de sus `.sav`.</summary>
public sealed record ResultadoReparacionHof(int EtapasReparadas, int PokemonReparados, int OmitidasSinSave);

/// <summary>Representación neutra (sin dependencias de PKHeX) de un Pokémon extraído para HOF.</summary>
public sealed class ExtraidoMonHof
{
    public string Huella { get; set; } = "";
    public int Species { get; set; }
    public string FormId { get; set; } = "";
    public int FormIndex { get; set; }
    public string? FormName { get; set; }
    public string?[] Types { get; set; } = [];
    public string? Nickname { get; set; }
    public int Level { get; set; }
    public string Gender { get; set; } = "N";
    public string? Nature { get; set; }
    public string? Ability { get; set; }
    public string? HeldItem { get; set; }
    public string[] Moves { get; set; } = [];
    public bool IsShiny { get; set; }
    public Dictionary<string, int> Stats { get; set; } = new();
    public Dictionary<string, int> Ivs { get; set; } = new();
    public Dictionary<string, int> Evs { get; set; } = new();
}

/// <summary>
/// Sincroniza el equipo actual del `.sav`, un snapshot de la etapa (`stage_snapshot`) y una copia
/// comprimida (Gzip + Base64) del archivo de guardado hacia `/hof/...` en Firebase RTDB (`pokelocke-orion`).
/// </summary>
public sealed class HallOfFameSyncService
{
    public const int MaxSaveBytes = 2 * 1024 * 1024;

    private static readonly string[] TypeNamesEn =
    [
        "normal", "fighting", "flying", "poison", "ground", "rock",
        "bug", "ghost", "steel", "fire", "water", "grass",
        "electric", "psychic", "ice", "dragon", "dark", "fairy",
    ];

    private sealed class EstadoLocke
    {
        public string? UltimoSha { get; set; }
        public int UltimasMedallas { get; set; } = -1;
        public string? UltimaFirmaEquipo { get; set; }
    }

    private readonly Dictionary<string, EstadoLocke> _estados = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    /// <summary>
    /// Etapas sugeridas en orden cronológico real:
    /// - 7.ª gen (Alola): Dominantes por isla, Kahuna y un combate tras cada Kahuna.
    /// - Resto: un combate PvP cada 2 medallas, Liga Pokémon y Combate Final.
    /// </summary>
    public static IReadOnlyList<string> EtapasSugeridas(SaveFile sav)
    {
        if (sav is SAV7)
        {
            return
            [
                "1º Dominante", "1º Kahuna", "1º Combate",
                "2º Dominante", "3º Dominante", "4º Dominante", "2º Kahuna", "2º Combate",
                "5º Dominante", "6º Dominante", "3º Kahuna", "3º Combate",
                "7º Dominante", "8º Dominante", "4º Kahuna", "4º Combate",
                "Liga Pokémon", "Combate Final",
            ];
        }

        return
        [
            "1ª Medalla", "2ª Medalla", "1º Combate",
            "3ª Medalla", "4ª Medalla", "2º Combate",
            "5ª Medalla", "6ª Medalla", "3º Combate",
            "7ª Medalla", "8ª Medalla", "4º Combate",
            "Liga Pokémon", "Combate Final",
        ];
    }

    /// <summary>Etapa preseleccionada al pulsar Enviar a Hall of Fame.</summary>
    public static string EtapaPorDefecto(SaveFile sav)
    {
        if (sav is SAV7) return "1º Dominante";
        var medallas = ContarMedallas(sav);
        return medallas switch
        {
            >= 1 and <= 8 => $"{medallas}ª Medalla",
            > 8 => "Liga Pokémon",
            _ => "1ª Medalla",
        };
    }

    /// <summary>
    /// Evalúa si un guardado representa un hito automático (primer guardado o nueva medalla)
    /// y, solo en ese caso, envía Pokémon + snapshot + copia `.sav` a Hall of Fame.
    /// </summary>
    public Task<ResultadoEnvioHof> SincronizarSiHitoAsync(
        FirebaseRtdbClient firebase,
        string lockeId,
        string rutaSave,
        string? sha256Conocido = null,
        CancellationToken ct = default)
        => SincronizarAsync(firebase, lockeId, rutaSave, forzar: false, etiquetaManual: null, sha256Conocido, ct);

    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Extrae el equipo completo de un archivo `.sav` en formato JSON neutro usando el PKHeX activo
    /// (oficial en el Launcher o USUM Gen7 Expansion dentro del motor aislado).
    /// </summary>
    public static string? ExtraerEquipoJson(string rutaSave, string lockeId)
    {
        if (string.IsNullOrWhiteSpace(rutaSave) || !File.Exists(rutaSave))
            return null;

        SaveFile? sav;
        try
        {
            sav = SaveUtil.GetSaveFile(rutaSave);
        }
        catch
        {
            return null;
        }
        if (sav is null || !sav.ChecksumsValid)
            return null;

        var lista = ExtraerEquipo(sav, lockeId);
        return JsonSerializer.Serialize(lista, JsonOpts);
    }

    /// <summary>Extrae la lista tipada de Pokémon del equipo actual usando PKHeX activo.</summary>
    public static List<ExtraidoMonHof> ExtraerEquipo(SaveFile sav, string lockeId)
    {
        var strings = GameInfo.GetStrings("es");
        var equipo = sav.PartyData.Where(p => p.Species > 0).ToList();
        var lista = new List<ExtraidoMonHof>(equipo.Count);

        foreach (var pkm in equipo)
        {
            var huella = CalcularHuellaPokemon(lockeId, pkm);
            var formId = pkm.Form == 0 ? $"{pkm.Species}:base" : $"{pkm.Species}:form-{pkm.Form}";
            var formName = NombreForma(pkm, sav.Context, strings);
            var types = TiposDe(pkm);
            var moves = new[] { pkm.Move1, pkm.Move2, pkm.Move3, pkm.Move4 }
                .Where(m => m > 0)
                .Select(m => NombreSeguro(strings.Move, m))
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .ToArray();

            var stats = new Dictionary<string, int>
            {
                ["hp"] = pkm.Stat_HPMax,
                ["atk"] = pkm.Stat_ATK,
                ["def"] = pkm.Stat_DEF,
                ["spa"] = pkm.Stat_SPA,
                ["spd"] = pkm.Stat_SPD,
                ["spe"] = pkm.Stat_SPE,
            };
            var ivs = new Dictionary<string, int>
            {
                ["hp"] = pkm.IV_HP,
                ["atk"] = pkm.IV_ATK,
                ["def"] = pkm.IV_DEF,
                ["spa"] = pkm.IV_SPA,
                ["spd"] = pkm.IV_SPD,
                ["spe"] = pkm.IV_SPE,
            };
            var evs = new Dictionary<string, int>
            {
                ["hp"] = pkm.EV_HP,
                ["atk"] = pkm.EV_ATK,
                ["def"] = pkm.EV_DEF,
                ["spa"] = pkm.EV_SPA,
                ["spd"] = pkm.EV_SPD,
                ["spe"] = pkm.EV_SPE,
            };

#if USUM_GEN7_EXPANSION_ENGINE
            var naturaleza = NombreSeguro(strings.Natures, (int)pkm.Nature);
#else
            var naturaleza = NombreSeguro(strings.Natures, (int)pkm.StatNature);
#endif
            var habilidad = NombreHabilidad(pkm, strings);
            var objeto = pkm.HeldItem > 0 ? NombreSeguro(strings.Item, pkm.HeldItem) : null;
            var genero = pkm.Gender switch { 0 => "M", 1 => "F", _ => "N" };
            var apodo = pkm.IsNicknamed && !string.IsNullOrWhiteSpace(pkm.Nickname) ? pkm.Nickname : null;

            lista.Add(new ExtraidoMonHof
            {
                Huella = huella,
                Species = pkm.Species,
                FormId = formId,
                FormIndex = (int)pkm.Form,
                FormName = formName,
                Types = types,
                Nickname = apodo,
                Level = pkm.Stat_Level,
                Gender = genero,
                Nature = string.IsNullOrWhiteSpace(naturaleza) ? null : naturaleza,
                Ability = string.IsNullOrWhiteSpace(habilidad) ? null : habilidad,
                HeldItem = string.IsNullOrWhiteSpace(objeto) ? null : objeto,
                Moves = moves,
                IsShiny = pkm.IsShiny,
                Stats = stats,
                Ivs = ivs,
                Evs = evs,
            });
        }

        return lista;
    }

    /// <summary>Envía los Pokémon del equipo actual, el snapshot de etapa y el `.sav` comprimido a `/hof/...` en RTDB.</summary>
    public async Task<ResultadoEnvioHof> SincronizarAsync(
        FirebaseRtdbClient firebase,
        string lockeId,
        string rutaSave,
        bool forzar = false,
        string? etiquetaManual = null,
        string? sha256Conocido = null,
        CancellationToken ct = default,
        string? equipoPreextraidoJson = null)
    {
        if (!firebase.SesionIniciada || string.IsNullOrWhiteSpace(firebase.Uid))
            return new ResultadoEnvioHof(false, "Sin sesión iniciada en Firebase.", 0, 0, false, 0);
        if (string.IsNullOrWhiteSpace(lockeId))
            return new ResultadoEnvioHof(false, "No hay ningún locke conectado.", 0, 0, false, 0);
        if (!File.Exists(rutaSave))
            return new ResultadoEnvioHof(false, $"No existe el archivo de partida: {rutaSave}", 0, 0, false, 0);

        var rawBytes = await File.ReadAllBytesAsync(rutaSave, ct);
        var sha = string.IsNullOrWhiteSpace(sha256Conocido)
            ? CalcularSha256Hex(rawBytes)
            : sha256Conocido.ToLowerInvariant();

        SaveFile? sav;
        try
        {
            sav = SaveUtil.GetSaveFile(rutaSave);
            if (sav is null)
                return new ResultadoEnvioHof(false, $"PKHeX no reconoce el archivo de partida: {rutaSave}", 0, 0, false, 0);
        }
        catch (Exception ex)
        {
            return new ResultadoEnvioHof(false, $"No se pudo leer con PKHeX: {ex.Message}", 0, 0, false, 0);
        }

        if (!sav.ChecksumsValid)
            return new ResultadoEnvioHof(false, "El archivo .sav tiene checksums inválidos; se omite el envío.", 0, 0, false, 0);

        var medallas = ContarMedallas(sav);
        List<ExtraidoMonHof> mons;
        if (!string.IsNullOrWhiteSpace(equipoPreextraidoJson))
        {
            mons = JsonSerializer.Deserialize<List<ExtraidoMonHof>>(equipoPreextraidoJson, JsonOpts) ?? [];
        }
        else
        {
            mons = ExtraerEquipo(sav, lockeId);
        }

        var firmaEquipo = string.Join("|", mons.Select(m => $"{m.FormId}:{m.Huella}"));
        var (debeEnviar, etiqueta) = EvaluarHito(lockeId, sha, medallas, firmaEquipo, forzar, etiquetaManual);
        if (!debeEnviar)
            return new ResultadoEnvioHof(false, "Sin hito nuevo de medalla.", 0, 0, false, 0);

        var uid = firebase.Uid!;
        var ahora = DateTime.UtcNow.ToString("O");

        var existentesJson = await firebase.LeerJsonAsync($"hof/pokemon_entry/{uid}", ct);
        var existentesPorHuella = IndexarPorHuella(existentesJson, lockeId);

        var creados = 0;
        var actualizados = 0;
        var snapshotEntryIds = new List<string>();
        var snapshotTeam = new List<Dictionary<string, object?>>();

        foreach (var mon in mons)
        {
            string entryId;
            if (existentesPorHuella.TryGetValue(mon.Huella, out var previa))
            {
                entryId = previa.Id;
                var evoluciono = !string.Equals(previa.FormId, mon.FormId, StringComparison.Ordinal);
                var cambioNivel = previa.Level != mon.Level;
                var registrarVersion = evoluciono || cambioNivel || forzar;
                var nextSeq = registrarVersion ? previa.Version + 1 : previa.Version;
                var patch = new Dictionary<string, object?>
                {
                    ["form_id"] = mon.FormId,
                    ["form_index"] = mon.FormIndex,
                    ["form_name"] = mon.FormName,
                    ["types"] = mon.Types,
                    ["level"] = mon.Level,
                    ["gender"] = mon.Gender,
                    ["nature"] = mon.Nature,
                    ["ability"] = mon.Ability,
                    ["held_item"] = mon.HeldItem,
                    ["moves"] = mon.Moves,
                    ["is_shiny"] = mon.IsShiny,
                    ["stats"] = mon.Stats,
                    ["ivs"] = mon.Ivs,
                    ["evs"] = mon.Evs,
                    ["stage_label"] = etiqueta,
                    ["version"] = nextSeq,
                    ["updated_at"] = ahora,
                };
                await firebase.ParchearJsonAsync($"hof/pokemon_entry/{uid}/{entryId}", patch, ct);
                actualizados++;

                if (registrarVersion)
                {
                    await firebase.GuardarJsonAsync($"hof/entry_version/{uid}/{entryId}/{nextSeq}", new
                    {
                        id = $"{entryId}:{nextSeq}",
                        entry_id = entryId,
                        seq = nextSeq,
                        @event = evoluciono ? "evolved" : "edited",
                        form_id = mon.FormId,
                        snapshot = patch,
                        created_at = ahora,
                    }, ct);
                }
            }
            else
            {
                entryId = Guid.NewGuid().ToString();
                var nueva = new Dictionary<string, object?>
                {
                    ["id"] = entryId,
                    ["locke_id"] = lockeId,
                    ["owner_id"] = uid,
                    ["form_id"] = mon.FormId,
                    ["form_index"] = mon.FormIndex,
                    ["form_name"] = mon.FormName,
                    ["types"] = mon.Types,
                    ["nickname"] = mon.Nickname,
                    ["level"] = mon.Level,
                    ["gender"] = mon.Gender,
                    ["nature"] = mon.Nature,
                    ["ability"] = mon.Ability,
                    ["held_item"] = mon.HeldItem,
                    ["moves"] = mon.Moves,
                    ["is_shiny"] = mon.IsShiny,
                    ["stats"] = mon.Stats,
                    ["ivs"] = mon.Ivs,
                    ["evs"] = mon.Evs,
                    ["status"] = "alive",
                    ["visibility"] = "friends",
                    ["source"] = "launcher",
                    ["import_fingerprint"] = mon.Huella,
                    ["stage_label"] = etiqueta,
                    ["created_at"] = ahora,
                    ["updated_at"] = ahora,
                    ["version"] = 1,
                };
                await firebase.GuardarJsonAsync($"hof/pokemon_entry/{uid}/{entryId}", nueva, ct);
                await firebase.GuardarJsonAsync($"hof/entry_version/{uid}/{entryId}/1", new
                {
                    id = $"{entryId}:1",
                    entry_id = entryId,
                    seq = 1,
                    @event = "imported",
                    form_id = mon.FormId,
                    snapshot = nueva,
                    created_at = ahora,
                }, ct);
                creados++;
            }

            snapshotEntryIds.Add(entryId);
            snapshotTeam.Add(new Dictionary<string, object?>
            {
                ["id"] = entryId,
                ["locke_id"] = lockeId,
                ["owner_id"] = uid,
                ["form_id"] = mon.FormId,
                ["form_index"] = mon.FormIndex,
                ["form_name"] = mon.FormName,
                ["types"] = mon.Types,
                ["nickname"] = mon.Nickname,
                ["level"] = mon.Level,
                ["gender"] = mon.Gender,
                ["nature"] = mon.Nature,
                ["ability"] = mon.Ability,
                ["held_item"] = mon.HeldItem,
                ["moves"] = mon.Moves,
                ["is_shiny"] = mon.IsShiny,
                ["stats"] = mon.Stats,
                ["ivs"] = mon.Ivs,
                ["evs"] = mon.Evs,
                ["status"] = "alive",
                ["stage_label"] = etiqueta,
                ["version"] = 1,
            });
        }

        // 2) Subir copia comprimida (Gzip + Base64) del .sav si no existe ese SHA-256 aún
        var (saveSubido, bytesComprimidos, fileId) = await SubirSaveSiNuevoAsync(
            firebase, uid, lockeId, rutaSave, rawBytes, sha, etiqueta, ahora, ct);

        // 3) Guardar snapshot independiente de esta etapa vinculado al archivo .sav
        var snapshotId = Guid.NewGuid().ToString();
        await firebase.GuardarJsonAsync($"hof/stage_snapshot/{uid}/{snapshotId}", new
        {
            id = snapshotId,
            locke_id = lockeId,
            owner_id = uid,
            label = etiqueta,
            badges = medallas,
            file_id = fileId,
            file_name = Path.GetFileName(rutaSave),
            created_at = ahora,
            entry_ids = snapshotEntryIds,
            team = snapshotTeam,
        }, ct);

        RegistrarEstadoEnviado(lockeId, sha, medallas, firmaEquipo);

        return new ResultadoEnvioHof(
            Enviado: true,
            Motivo: etiqueta,
            PokemonCreados: creados,
            PokemonActualizados: actualizados,
            SaveSubido: saveSubido,
            SaveBytesComprimidos: bytesComprimidos);
    }

    /// <summary>
    /// Descarga cada copia `.sav` guardada de este locke en RTDB, la lee con el extractor indicado
    /// (por ejemplo el PKHeX específico de USUM Expanded) y corrige habilidades, objetos, movimientos y tipos
    /// tanto en los snapshots de etapas como en `pokemon_entry`.
    /// </summary>
    public async Task<ResultadoReparacionHof> RepararDatosDesdeSavesAsync(
        FirebaseRtdbClient firebase,
        string lockeId,
        Func<string, string?> extractorJsonDesdeSave,
        CancellationToken ct = default)
    {
        if (!firebase.SesionIniciada || string.IsNullOrWhiteSpace(firebase.Uid))
            throw new InvalidOperationException("Sin sesión iniciada en Firebase.");

        var uid = firebase.Uid!;
        var snapsRaw = await firebase.LeerJsonAsync($"hof/stage_snapshot/{uid}", ct);
        if (string.IsNullOrWhiteSpace(snapsRaw) || snapsRaw == "null")
            return new ResultadoReparacionHof(0, 0, 0);

        var snapsObj = JsonNode.Parse(snapsRaw) as JsonObject;
        if (snapsObj is null)
            return new ResultadoReparacionHof(0, 0, 0);

        var entriesRaw = await firebase.LeerJsonAsync($"hof/pokemon_entry/{uid}", ct);
        var entriesObj = (string.IsNullOrWhiteSpace(entriesRaw) || entriesRaw == "null")
            ? null
            : JsonNode.Parse(entriesRaw) as JsonObject;

        // Mapa huella -> entryId y entryId -> huella para emparejar cada Pokémon del snapshot con su pokemon_entry
        var entryIdPorHuella = new Dictionary<string, string>(StringComparer.Ordinal);
        var huellaPorEntryId = new Dictionary<string, string>(StringComparer.Ordinal);
        if (entriesObj is not null)
        {
            foreach (var (eid, node) in entriesObj)
            {
                if (node is not JsonObject eObj) continue;
                if (!string.Equals((string?)eObj["locke_id"], lockeId, StringComparison.Ordinal)) continue;
                var h = (string?)eObj["import_fingerprint"];
                if (!string.IsNullOrWhiteSpace(h))
                {
                    entryIdPorHuella[h] = eid;
                    huellaPorEntryId[eid] = h;
                }
            }
        }

        // Ordenar cronológicamente para que pokemon_entry termine con los datos de la etapa más reciente
        var snapsDelLocke = snapsObj
            .Where(kv => kv.Value is JsonObject o && string.Equals((string?)o["locke_id"], lockeId, StringComparison.Ordinal))
            .OrderBy(kv => (string?)kv.Value?["created_at"] ?? "", StringComparer.Ordinal)
            .ToList();

        var etapasReparadas = 0;
        var omitidas = 0;
        var entriesActualizados = new HashSet<string>(StringComparer.Ordinal);
        var ahora = DateTime.UtcNow.ToString("O");

        foreach (var (snapId, snapNode) in snapsDelLocke)
        {
            if (snapNode is not JsonObject sObj) continue;
            var fileId = (string?)sObj["file_id"];
            if (string.IsNullOrWhiteSpace(fileId))
            {
                omitidas++;
                continue;
            }

            var blobJson = await firebase.LeerJsonAsync($"hof/save_blob/{uid}/{fileId}", ct);
            if (string.IsNullOrWhiteSpace(blobJson) || blobJson == "null")
            {
                omitidas++;
                continue;
            }
            var blobObj = JsonNode.Parse(blobJson) as JsonObject;
            var b64 = (string?)blobObj?["data"];
            if (string.IsNullOrWhiteSpace(b64))
            {
                omitidas++;
                continue;
            }

            var tmpFile = Path.Combine(Path.GetTempPath(), $"hof_repair_{Guid.NewGuid():N}.sav");
            try
            {
                var rawSave = DescomprimirGzipBase64(b64);
                await File.WriteAllBytesAsync(tmpFile, rawSave, ct);
                var json = extractorJsonDesdeSave(tmpFile);
                if (string.IsNullOrWhiteSpace(json))
                {
                    omitidas++;
                    continue;
                }

                var mons = JsonSerializer.Deserialize<List<ExtraidoMonHof>>(json, JsonOpts);
                if (mons is null || mons.Count == 0)
                {
                    omitidas++;
                    continue;
                }

                var label = (string?)sObj["label"] ?? "Etapa";
                var teamArr = sObj["team"] as JsonArray;
                var entryIdsArr = sObj["entry_ids"] as JsonArray;
                var newTeam = new List<Dictionary<string, object?>>();

                for (var i = 0; i < mons.Count; i++)
                {
                    var mon = mons[i];
                    string? matchedEntryId = null;

                    if (entryIdPorHuella.TryGetValue(mon.Huella, out var eidByFp))
                    {
                        matchedEntryId = eidByFp;
                    }
                    else if (teamArr is not null && i < teamArr.Count && teamArr[i] is JsonObject oldT)
                    {
                        matchedEntryId = (string?)oldT["id"];
                    }
                    else if (entryIdsArr is not null && i < entryIdsArr.Count)
                    {
                        matchedEntryId = (string?)entryIdsArr[i];
                    }

                    var teamEntry = new Dictionary<string, object?>
                    {
                        ["id"] = matchedEntryId ?? Guid.NewGuid().ToString(),
                        ["locke_id"] = lockeId,
                        ["owner_id"] = uid,
                        ["form_id"] = mon.FormId,
                        ["form_index"] = mon.FormIndex,
                        ["form_name"] = mon.FormName,
                        ["types"] = mon.Types,
                        ["nickname"] = mon.Nickname,
                        ["level"] = mon.Level,
                        ["gender"] = mon.Gender,
                        ["nature"] = mon.Nature,
                        ["ability"] = mon.Ability,
                        ["held_item"] = mon.HeldItem,
                        ["moves"] = mon.Moves,
                        ["is_shiny"] = mon.IsShiny,
                        ["stats"] = mon.Stats,
                        ["ivs"] = mon.Ivs,
                        ["evs"] = mon.Evs,
                        ["status"] = "alive",
                        ["stage_label"] = label,
                        ["version"] = 1,
                    };
                    newTeam.Add(teamEntry);

                    if (!string.IsNullOrWhiteSpace(matchedEntryId))
                    {
                        var entryPatch = new Dictionary<string, object?>
                        {
                            ["form_id"] = mon.FormId,
                            ["form_index"] = mon.FormIndex,
                            ["form_name"] = mon.FormName,
                            ["types"] = mon.Types,
                            ["level"] = mon.Level,
                            ["gender"] = mon.Gender,
                            ["nature"] = mon.Nature,
                            ["ability"] = mon.Ability,
                            ["held_item"] = mon.HeldItem,
                            ["moves"] = mon.Moves,
                            ["is_shiny"] = mon.IsShiny,
                            ["stats"] = mon.Stats,
                            ["ivs"] = mon.Ivs,
                            ["evs"] = mon.Evs,
                            ["updated_at"] = ahora,
                        };
                        await firebase.ParchearJsonAsync($"hof/pokemon_entry/{uid}/{matchedEntryId}", entryPatch, ct);
                        entriesActualizados.Add(matchedEntryId);
                    }
                }

                await firebase.ParchearJsonAsync($"hof/stage_snapshot/{uid}/{snapId}", new Dictionary<string, object?>
                {
                    ["team"] = newTeam,
                }, ct);
                etapasReparadas++;
            }
            finally
            {
                try { if (File.Exists(tmpFile)) File.Delete(tmpFile); } catch { /* ignorar temporal */ }
            }
        }

        return new ResultadoReparacionHof(etapasReparadas, entriesActualizados.Count, omitidas);
    }

    public static (string Base64, int CompressedBytes) ComprimirGzipBase64(byte[] rawBytes)
    {
        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true))
        {
            gz.Write(rawBytes, 0, rawBytes.Length);
        }
        var compressed = ms.ToArray();
        return (Convert.ToBase64String(compressed), compressed.Length);
    }

    public static byte[] DescomprimirGzipBase64(string base64)
    {
        var compressed = Convert.FromBase64String(base64);
        using var input = new MemoryStream(compressed);
        using var gz = new GZipStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        gz.CopyTo(output);
        return output.ToArray();
    }

    public static string CalcularHuellaPokemon(string lockeId, PKM pkm)
    {
        var idUnico = pkm.EncryptionConstant != 0 ? pkm.EncryptionConstant : pkm.PID;
        var raw = Encoding.UTF8.GetBytes($"{lockeId}:{idUnico}:{pkm.TID16}:{pkm.SID16}");
        return "pkx:" + CalcularSha256Hex(raw);
    }

    public static string CalcularSha256Hex(byte[] data)
        => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    /// <summary>
    /// Solo dispara cuando el usuario envía manualmente (`forzar == true`) desde el botón Hall of Fame.
    /// </summary>
    public (bool DebeEnviar, string Etiqueta) EvaluarHito(
        string lockeId,
        string sha,
        int medallas,
        string firmaEquipo,
        bool forzar,
        string? etiquetaManual)
    {
        if (!forzar)
            return (false, "");

        var tag = string.IsNullOrWhiteSpace(etiquetaManual)
            ? $"Envío manual ({medallas} medallas)"
            : etiquetaManual.Trim();
        return (true, tag);
    }

    private void RegistrarEstadoEnviado(string lockeId, string sha, int medallas, string firmaEquipo)
    {
        lock (_gate)
        {
            _estados[lockeId] = new EstadoLocke
            {
                UltimoSha = sha,
                UltimasMedallas = medallas,
                UltimaFirmaEquipo = firmaEquipo,
            };
        }
    }

    private static async Task<(bool Subido, int BytesComprimidos, string? FileId)> SubirSaveSiNuevoAsync(
        FirebaseRtdbClient firebase,
        string uid,
        string lockeId,
        string rutaSave,
        byte[] rawBytes,
        string sha,
        string etiqueta,
        string ahora,
        CancellationToken ct)
    {
        if (rawBytes.Length > MaxSaveBytes)
            return (false, 0, null);

        var filesJson = await firebase.LeerJsonAsync($"hof/file_asset/{uid}", ct);
        var existingFileId = BuscarFileIdPorSha(filesJson, lockeId, sha);
        if (existingFileId is not null)
            return (false, 0, existingFileId);

        var fileId = Guid.NewGuid().ToString();
        var (b64, compBytes) = ComprimirGzipBase64(rawBytes);

        await firebase.GuardarJsonAsync($"hof/save_blob/{uid}/{fileId}", new
        {
            encoding = "gzip+base64",
            data = b64,
            compressed_bytes = compBytes,
            updated_at = ahora,
        }, ct);

        await firebase.GuardarJsonAsync($"hof/file_asset/{uid}/{fileId}", new
        {
            id = fileId,
            locke_id = lockeId,
            owner_id = uid,
            entry_id = (string?)null,
            kind = "save",
            storage_path = $"rtdb:hof/save_blob/{uid}/{fileId}",
            download_url = (string?)null,
            original_name = Path.GetFileName(rutaSave),
            size_bytes = rawBytes.Length,
            compressed_bytes = compBytes,
            sha256 = sha,
            description = $"Etapa: {etiqueta}",
            visibility = "private",
            created_at = ahora,
            version = 1,
        }, ct);

        return (true, compBytes, fileId);
    }

    private sealed record FichaExistente(string Id, string FormId, int Level, int Version);

    private static Dictionary<string, FichaExistente> IndexarPorHuella(string json, string lockeId)
    {
        var mapa = new Dictionary<string, FichaExistente>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(json) || json == "null") return mapa;
        var root = JsonNode.Parse(json) as JsonObject;
        if (root is null) return mapa;

        foreach (var (id, node) in root)
        {
            if (node is not JsonObject obj) continue;
            if (!string.Equals((string?)obj["locke_id"], lockeId, StringComparison.Ordinal)) continue;
            if (obj["deleted_at"] is not null) continue;
            var huella = (string?)obj["import_fingerprint"];
            if (string.IsNullOrWhiteSpace(huella)) continue;
            mapa[huella] = new FichaExistente(
                Id: (string?)obj["id"] ?? id,
                FormId: (string?)obj["form_id"] ?? "",
                Level: (int?)obj["level"] ?? 0,
                Version: (int?)obj["version"] ?? 1);
        }
        return mapa;
    }

    private static string? BuscarFileIdPorSha(string json, string lockeId, string sha)
    {
        if (string.IsNullOrWhiteSpace(json) || json == "null") return null;
        var root = JsonNode.Parse(json) as JsonObject;
        if (root is null) return null;

        foreach (var (id, node) in root)
        {
            if (node is not JsonObject obj) continue;
            if (obj["deleted_at"] is not null) continue;
            if (!string.Equals((string?)obj["locke_id"], lockeId, StringComparison.Ordinal)) continue;
            if (string.Equals((string?)obj["sha256"], sha, StringComparison.OrdinalIgnoreCase))
                return (string?)obj["id"] ?? id;
        }
        return null;
    }

    private static string ConstruirFirmaEquipo(List<PKM> equipo)
        => string.Join("|", equipo.Select(p => $"{p.Species}:{p.Form}:{(p.EncryptionConstant != 0 ? p.EncryptionConstant : p.PID)}"));

    private static string?[] TiposDe(PKM pkm)
    {
        var pi = pkm.PersonalInfo;
#if !USUM_GEN7_EXPANSION_ENGINE
        if (pi.HP == 0 && pkm.Species > 0)
        {
            var sv = PersonalTable.SV.GetFormEntry(pkm.Species, pkm.Form);
            if (sv.HP > 0) pi = sv;
            else
            {
                var swsh = PersonalTable.SWSH.GetFormEntry(pkm.Species, pkm.Form);
                if (swsh.HP > 0) pi = swsh;
            }
        }
#endif
        var t1 = pi.Type1 < TypeNamesEn.Length ? TypeNamesEn[pi.Type1] : "normal";
        var t2 = pi.Type2 != pi.Type1 && pi.Type2 < TypeNamesEn.Length ? TypeNamesEn[pi.Type2] : null;
        return [t1, t2];
    }

    private static string? NombreForma(PKM pkm, EntityContext context, GameStrings strings)
    {
        if (pkm.Form == 0) return null;
        try
        {
            var forms = FormConverter.GetFormList(pkm.Species, strings.Types, strings.forms, GameInfo.GenderSymbolASCII, context);
            if (pkm.Form < forms.Length && !string.IsNullOrWhiteSpace(forms[pkm.Form]))
                return forms[pkm.Form];
        }
        catch { /* fallback a índice numérico */ }
        return $"Forma {pkm.Form}";
    }

    private static string NombreHabilidad(PKM pkm, GameStrings strings)
    {
        var id = pkm.Ability;
        var personal = pkm.PersonalInfo;
        if (pkm.Format <= 6 && id >= 0 && id < personal.AbilityCount)
        {
            var idHabilidad = personal.GetAbilityAtIndex(id);
            if (idHabilidad >= 0) id = idHabilidad;
        }
        return NombreSeguro(strings.Ability, id);
    }

    private static string NombreSeguro(IReadOnlyList<string> lista, int indice)
        => indice >= 0 && indice < lista.Count ? lista[indice] : "";

    private static int ContarMedallas(SaveFile sav) => sav switch
    {
        SAV4 s4 => Popcount(s4.Badges),
        SAV3 s3 => Popcount(s3.Badges),
        SAV2 s2 => Popcount(s2.Badges),
        SAV1 s1 => Popcount(s1.Badges),
        SAV5 s5 => Popcount(s5.Misc.Badges),
        SAV6 s6 => Popcount(s6.Badges),
        SAV8SWSH s8 => Popcount(s8.Badges),
        _ => 0,
    };

    private static int Popcount(long valor)
    {
        var cuenta = 0;
        while (valor != 0)
        {
            cuenta += (int)(valor & 1);
            valor >>= 1;
        }
        return cuenta;
    }
}
