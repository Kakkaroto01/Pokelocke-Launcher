using System.Linq;
using PKHeX.Core;
using PokeLobby.PokeLocke;
using Xunit;

namespace PokeLobby.Tests;

public class HallOfFameSyncTests
{
    [Fact]
    public void ComprimirYDescomprimirGzipBase64_EsLosslessYReduceTamano()
    {
        var original = new byte[128 * 1024];
        for (var i = 0; i < 2048; i++) original[i] = (byte)(i % 251);

        var (b64, compressedBytes) = HallOfFameSyncService.ComprimirGzipBase64(original);
        var restored = HallOfFameSyncService.DescomprimirGzipBase64(b64);

        Assert.Equal(original, restored);
        Assert.True(compressedBytes < original.Length / 10, $"Esperaba compresión alta, obtuvo {compressedBytes} bytes");
    }

    [Fact]
    public void EvaluarHito_SoloDisparaEnEnvioManual()
    {
        var svc = new HallOfFameSyncService();

        var (envAuto, _) = svc.EvaluarHito("locke-1", "sha-a", 0, "25:0:111", forzar: false, null);
        Assert.False(envAuto);

        var (envManual, etManual) = svc.EvaluarHito("locke-1", "sha-a", 0, "25:0:111", forzar: true, "1º Dominante");
        Assert.True(envManual);
        Assert.Equal("1º Dominante", etManual);
    }

    [Fact]
    public void CalcularHuellaPokemon_EsDeterministaPorLockeYEjemplar()
    {
        var p1 = new PK6 { Species = 25, PID = 0x12345678, EncryptionConstant = 0xAABBCCDD, TID16 = 12345, SID16 = 54321 };
        var p2 = new PK6 { Species = 26, PID = 0x12345678, EncryptionConstant = 0xAABBCCDD, TID16 = 12345, SID16 = 54321 };

        // Al evolucionar (Pikachu -> Raichu) conserva la misma huella estable
        var h1 = HallOfFameSyncService.CalcularHuellaPokemon("locke-abc", p1);
        var h2 = HallOfFameSyncService.CalcularHuellaPokemon("locke-abc", p2);
        var hOtroLocke = HallOfFameSyncService.CalcularHuellaPokemon("locke-xyz", p1);

        Assert.StartsWith("pkx:", h1);
        Assert.Equal(h1, h2);
        Assert.NotEqual(h1, hOtroLocke);
    }

    [Fact]
    public void EtapasSugeridas_RespetaOrdenCronologicoDeCombatesYGen7()
    {
        var sav7 = new SAV7SM();
        var sav3 = new SAV3E();

        var etapas7 = HallOfFameSyncService.EtapasSugeridas(sav7).ToList();
        var etapas3 = HallOfFameSyncService.EtapasSugeridas(sav3).ToList();

        // Gen 7: combate tras cada Kahuna
        Assert.True(etapas7.IndexOf("1º Kahuna") < etapas7.IndexOf("1º Combate"));
        Assert.True(etapas7.IndexOf("1º Combate") < etapas7.IndexOf("2º Dominante"));
        Assert.True(etapas7.IndexOf("2º Kahuna") < etapas7.IndexOf("2º Combate"));
        Assert.True(etapas7.IndexOf("4º Kahuna") < etapas7.IndexOf("4º Combate"));
        Assert.Equal("1º Dominante", HallOfFameSyncService.EtapaPorDefecto(sav7));

        // Resto: combate cada 2 medallas
        Assert.True(etapas3.IndexOf("2ª Medalla") < etapas3.IndexOf("1º Combate"));
        Assert.True(etapas3.IndexOf("1º Combate") < etapas3.IndexOf("3ª Medalla"));
        Assert.True(etapas3.IndexOf("4ª Medalla") < etapas3.IndexOf("2º Combate"));
        Assert.True(etapas3.IndexOf("8ª Medalla") < etapas3.IndexOf("4º Combate"));
        Assert.True(etapas3.IndexOf("4º Combate") < etapas3.IndexOf("Liga Pokémon"));
    }
}
