using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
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
                "7º Dominante", "4º Kahuna", "4º Combate",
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

    /// <summary>Envía los Pokémon del equipo actual, el snapshot de etapa y el `.sav` comprimido a `/hof/...` en RTDB.</summary>
    public async Task<ResultadoEnvioHof> SincronizarAsync(
        FirebaseRtdbClient firebase,
        string lockeId,
        string rutaSave,
        bool forzar = false,
        string? etiquetaManual = null,
        string? sha256Conocido = null,
        CancellationToken ct = default)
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
        var equipo = sav.PartyData.Where(p => p.Species > 0).ToList();
        var firmaEquipo = ConstruirFirmaEquipo(equipo);

        var (debeEnviar, etiqueta) = EvaluarHito(lockeId, sha, medallas, firmaEquipo, forzar, etiquetaManual);
        if (!debeEnviar)
            return new ResultadoEnvioHof(false, "Sin hito nuevo de medalla.", 0, 0, false, 0);

        var uid = firebase.Uid!;
        var ahora = DateTime.UtcNow.ToString("O");
        var strings = GameInfo.GetStrings("es");

        var existentesJson = await firebase.LeerJsonAsync($"hof/pokemon_entry/{uid}", ct);
        var existentesPorHuella = IndexarPorHuella(existentesJson, lockeId);

        var creados = 0;
        var actualizados = 0;
        var snapshotEntryIds = new List<string>();
        var snapshotTeam = new List<Dictionary<string, object?>>();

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

            string entryId;
            if (existentesPorHuella.TryGetValue(huella, out var previa))
            {
                entryId = previa.Id;
                var patch = new Dictionary<string, object?>
                {
                    ["form_id"] = formId,
                    ["form_index"] = (int)pkm.Form,
                    ["form_name"] = formName,
                    ["types"] = types,
                    ["level"] = pkm.Stat_Level,
                    ["gender"] = genero,
                    ["nature"] = string.IsNullOrWhiteSpace(naturaleza) ? null : naturaleza,
                    ["ability"] = string.IsNullOrWhiteSpace(habilidad) ? null : habilidad,
                    ["held_item"] = string.IsNullOrWhiteSpace(objeto) ? null : objeto,
                    ["moves"] = moves,
                    ["is_shiny"] = pkm.IsShiny,
                    ["stats"] = stats,
                    ["ivs"] = ivs,
                    ["evs"] = evs,
                    ["stage_label"] = etiqueta,
                    ["updated_at"] = ahora,
                };
                await firebase.ParchearJsonAsync($"hof/pokemon_entry/{uid}/{entryId}", patch, ct);
                actualizados++;

                var evoluciono = !string.Equals(previa.FormId, formId, StringComparison.Ordinal);
                var cambioNivel = previa.Level != pkm.Stat_Level;
                if (evoluciono || cambioNivel || forzar)
                {
                    var nextSeq = previa.Version + 1;
                    await firebase.GuardarJsonAsync($"hof/entry_version/{uid}/{entryId}/{nextSeq}", new
                    {
                        id = $"{entryId}:{nextSeq}",
                        entry_id = entryId,
                        seq = nextSeq,
                        @event = evoluciono ? "evolved" : "edited",
                        form_id = formId,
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
                    ["form_id"] = formId,
                    ["form_index"] = (int)pkm.Form,
                    ["form_name"] = formName,
                    ["types"] = types,
                    ["nickname"] = apodo,
                    ["level"] = pkm.Stat_Level,
                    ["gender"] = genero,
                    ["nature"] = string.IsNullOrWhiteSpace(naturaleza) ? null : naturaleza,
                    ["ability"] = string.IsNullOrWhiteSpace(habilidad) ? null : habilidad,
                    ["held_item"] = string.IsNullOrWhiteSpace(objeto) ? null : objeto,
                    ["moves"] = moves,
                    ["is_shiny"] = pkm.IsShiny,
                    ["stats"] = stats,
                    ["ivs"] = ivs,
                    ["evs"] = evs,
                    ["status"] = "alive",
                    ["visibility"] = "friends",
                    ["source"] = "launcher",
                    ["import_fingerprint"] = huella,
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
                    form_id = formId,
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
                ["form_id"] = formId,
                ["form_index"] = (int)pkm.Form,
                ["form_name"] = formName,
                ["types"] = types,
                ["nickname"] = apodo,
                ["level"] = pkm.Stat_Level,
                ["gender"] = genero,
                ["nature"] = string.IsNullOrWhiteSpace(naturaleza) ? null : naturaleza,
                ["ability"] = string.IsNullOrWhiteSpace(habilidad) ? null : habilidad,
                ["held_item"] = string.IsNullOrWhiteSpace(objeto) ? null : objeto,
                ["moves"] = moves,
                ["is_shiny"] = pkm.IsShiny,
                ["stats"] = stats,
                ["ivs"] = ivs,
                ["evs"] = evs,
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
