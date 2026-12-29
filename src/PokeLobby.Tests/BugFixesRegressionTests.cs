using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using PKHeX.Core;
using PokeLobby.Emulator;
using PokeLobby.PokeLocke;
using PokeLobby.Watcher;
using Xunit;

namespace PokeLobby.Tests;

public class BugFixesRegressionTests
{
    private sealed class StubHandler(Func<HttpRequestMessage, int, HttpResponseMessage> responder) : HttpMessageHandler
    {
        private int _calls;
        public List<string> Urls { get; } = [];
        public List<string?> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var idx = Interlocked.Increment(ref _calls);
            Urls.Add(request.RequestUri?.ToString() ?? "");
            Bodies.Add(request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken));
            return responder(request, idx);
        }
    }

    [Fact]
    public void EmulatorService_RutaExe3DS_HaceFallbackAVendorAzahar()
    {
        Emulador3DSConfig.CargarSesion("", "");
        var vendorDir = Path.Combine(Path.GetTempPath(), "vendor-test-" + Guid.NewGuid().ToString("N"));
        var svc = new EmulatorService(vendorDir);

        var exe = svc.RutaExe(ConsolaJuego.TresDs);

        Assert.Equal(Path.Combine(vendorDir, "azahar", "azahar.exe"), exe);
    }

    [Fact]
    public async Task FirebaseRtdbClient_Reintento401_NoLanzaObjectDisposedYPreservaEmail()
    {
        var handler = new StubHandler((req, call) =>
        {
            var url = req.RequestUri!.ToString();
            if (url.Contains("securetoken.googleapis.com"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"id_token":"tok2","refresh_token":"ref2","user_id":"uid-1","expires_in":"3600"}""", Encoding.UTF8, "application/json"),
                };
            }
            if (url.Contains("identitytoolkit.googleapis.com"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"idToken":"tok1","refreshToken":"ref1","localId":"uid-1","email":"ash@pallet.test","expiresIn":"3600"}""", Encoding.UTF8, "application/json"),
                };
            }
            // Primera llamada PUT -> 401; segunda llamada tras renovar -> 200 OK
            if (req.Method == HttpMethod.Put && url.Contains("tok1"))
                return new HttpResponseMessage(HttpStatusCode.Unauthorized);

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
        });

        using var client = new FirebaseRtdbClient("https://example-default-rtdb.europe-west1.firebasedatabase.app", apiKey: "test-key", handler: handler);
        await client.IniciarSesionAsync("ash@pallet.test", "pikachu123");
        Assert.Equal("ash@pallet.test", client.EmailSesion);

        var ok = await client.EscribirEquipoAsync("locke-1", "ash_0001", new { slots = Array.Empty<object>() });
        Assert.True(ok);
        Assert.Equal("ash@pallet.test", client.EmailSesion);
    }

    [Fact]
    public async Task HallOfFameSyncService_ActualizacionIncrementaVersionEnPatch()
    {
        var savPath = Ayuda.CopiaSaveReal(out var sav);
        InyectorEquipo.GuardarSave(sav, savPath);
        try
        {
            var pkm = new PK3 { Species = 25, PID = 0x11223344, TID16 = 100, SID16 = 200, CurrentLevel = 20 };
            var huella = HallOfFameSyncService.CalcularHuellaPokemon("locke-1", pkm);

            string? entryPatchBody = null;
            var existingEntry = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["entry-1"] = new Dictionary<string, object?>
                {
                    ["id"] = "entry-1",
                    ["locke_id"] = "locke-1",
                    ["form_id"] = "25:0",
                    ["level"] = 18,
                    ["version"] = 1,
                    ["import_fingerprint"] = huella,
                },
            });

            var handler = new StubHandler((req, _) =>
            {
                var url = req.RequestUri!.ToString();
                if (url.Contains("identitytoolkit.googleapis.com"))
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("""{"idToken":"tok","refreshToken":"ref","localId":"uid-1","email":"a@b.c","expiresIn":"3600"}""", Encoding.UTF8, "application/json"),
                    };
                }
                if (req.Method == HttpMethod.Get && url.Contains("hof/pokemon_entry/uid-1.json"))
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(existingEntry, Encoding.UTF8, "application/json"),
                    };
                }
                if (req.Method.Method == "PATCH" && url.Contains("hof/pokemon_entry/uid-1/entry-1.json"))
                {
                    entryPatchBody = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                }
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{}", Encoding.UTF8, "application/json"),
                };
            });

            using var client = new FirebaseRtdbClient("https://example-default-rtdb.europe-west1.firebasedatabase.app", apiKey: "test-key", handler: handler);
            await client.IniciarSesionAsync("a@b.c", "123456");

            var preExtracted = JsonSerializer.Serialize(new[]
            {
                new
                {
                    Huella = huella,
                    FormId = "25:0",
                    FormIndex = 0,
                    FormName = "Pikachu",
                    Types = new[] { "Electric" },
                    Nickname = "Pika",
                    Level = 20,
                    Gender = "M",
                    Nature = "Hardy",
                    Ability = "Static",
                    HeldItem = (string?)null,
                    Moves = new[] { "Thunderbolt" },
                    IsShiny = false,
                    Stats = new Dictionary<string, int> { ["hp"] = 50 },
                    Ivs = new Dictionary<string, int> { ["hp"] = 31 },
                    Evs = new Dictionary<string, int> { ["hp"] = 0 },
                },
            });

            var svc = new HallOfFameSyncService();
            var res = await svc.SincronizarAsync(client, "locke-1", savPath, forzar: true, etiquetaManual: "2ª Medalla", equipoPreextraidoJson: preExtracted);

            Assert.True(res.Enviado, res.Motivo);
            Assert.NotNull(entryPatchBody);
            using var doc = JsonDocument.Parse(entryPatchBody!);
            Assert.Equal(2, doc.RootElement.GetProperty("version").GetInt32());
        }
        finally
        {
            if (File.Exists(savPath)) File.Delete(savPath);
        }
    }

    [Fact]
    public void SaveWatcher_ArchivoInexistente_NoReprogramaInfinitamente()
    {
        var tmpDir = Directory.CreateTempSubdirectory("watcher-test-");
        try
        {
            var store = new HuellasStore(Path.Combine(tmpDir.FullName, "huellas.json"));
            using var watcher = new SaveWatcher(store, conResumen: false);
            var missingSave = Path.Combine(tmpDir.FullName, "missing.sav");

            watcher.ProcesarParaTest(missingSave);

            Assert.Equal(0, watcher.PendientesCountForTest());
        }
        finally
        {
            tmpDir.Delete(recursive: true);
        }
    }
}
