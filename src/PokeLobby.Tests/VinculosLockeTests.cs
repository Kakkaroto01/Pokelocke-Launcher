using System;
using System.IO;
using PokeLobby.PokeLocke;
using Xunit;

namespace PokeLobby.Tests;

public class VinculosLockeTests
{
    [Fact]
    public void Asignar_EsUnoAUnoEntreRomYLocke()
    {
        var v = new VinculosLocke();
        var romA = @"C:\roms\HeartGold.nds";
        var romB = @"C:\roms\Platino.nds";

        v.Asignar("locke-1", romA);
        Assert.Equal("locke-1", v.LockeDeRom(romA));
        Assert.Equal(romA, v.RomDe("locke-1"));

        // Reasignar la misma ROM a otro locke quita el vínculo anterior
        v.Asignar("locke-2", romA);
        Assert.Null(v.RomDe("locke-1"));
        Assert.Equal("locke-2", v.LockeDeRom(romA));
        Assert.Equal(romA, v.RomDe("locke-2"));

        // Reasignar el mismo locke a otra ROM reemplaza la ROM anterior
        v.Asignar("locke-2", romB);
        Assert.Null(v.LockeDeRom(romA));
        Assert.Equal("locke-2", v.LockeDeRom(romB));
        Assert.Equal(romB, v.RomDe("locke-2"));
        Assert.Equal(1, v.Cuantos);
    }

    [Fact]
    public void MarcarSinLocke_PersisteYSeLimpiaAlAsignar()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pokelocke-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var rom = @"C:\roms\Esmeralda.gba";
            var v = new VinculosLocke();
            v.Asignar("locke-1", rom);
            v.MarcarSinLocke(rom);

            Assert.Null(v.LockeDeRom(rom));
            Assert.True(v.EsSinLocke(rom));

            v.Guardar(dir);
            var cargado = VinculosLocke.Cargar(dir);
            Assert.True(cargado.EsSinLocke(rom));
            Assert.Null(cargado.LockeDeRom(rom));

            // Asignar un locke limpia el marcador "sin locke"
            cargado.Asignar("locke-2", rom);
            Assert.False(cargado.EsSinLocke(rom));
            Assert.Equal("locke-2", cargado.LockeDeRom(rom));

            cargado.MarcarSinLocke(rom);
            cargado.QuitarSinLocke(rom);
            Assert.False(cargado.EsSinLocke(rom));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }
}
