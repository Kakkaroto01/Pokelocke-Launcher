using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using PokeLobby.PokeLocke;
using PokeLobby.Watcher;

namespace PokeLobby.LauncherUi;

/// <summary>
/// Diálogo «Añadir ROM», equivalente al AddRomDialog del original (evidencia REA):
/// ruta de la ROM + carpeta de partidas + consola detectada por extensión (GBA/DS/3DS/Switch).
/// Añade: detección del juego por el nombre, carátula automática desde la carpeta de carátulas
/// y selección manual con carpeta recordada.
/// </summary>
public partial class AddRomDialog : Window
{
    private readonly Ajustes _ajustes;

    public RomEntry? Resultado { get; private set; }

    public AddRomDialog(Ajustes ajustes, string? romPrellenada = null)
    {
        InitializeComponent();
        _ajustes = ajustes;
        CmbConsola.SelectedIndex = 0;

        // Poblar la lista de juegos manuales desde JuegosApp
        CmbJuegoManual.ItemsSource = JuegosApp.Nombres.OrderBy(n => n).ToList();

        if (!string.IsNullOrEmpty(romPrellenada))
        {
            TxtRom.Text = romPrellenada;
            Autorrellenar(romPrellenada);
        }
    }

    /// <summary>Rellena nombre, consola, carpeta de partidas, juego detectado y carátula sugerida.</summary>
    private void Autorrellenar(string ruta)
    {
        TxtNombre.Text = Path.GetFileNameWithoutExtension(ruta);
        var consola = ConsolaDetector.Detectar(ruta);
        foreach (ComboBoxItem item in CmbConsola.Items)
            if (string.Equals(item.Content?.ToString(), consola, StringComparison.OrdinalIgnoreCase))
                CmbConsola.SelectedItem = item;
        if (string.IsNullOrEmpty(TxtSave.Text))
            TxtSave.Text = Path.GetDirectoryName(ruta) ?? "";

        var juegoDetectado = PokeLobby.PokeLocke.DetectorJuegoRom.Detectar(ruta);
        TxtJuego.Text = string.IsNullOrEmpty(juegoDetectado) ? "no detectado (puedes elegir manualmente abajo)" : juegoDetectado;

        // Si hay juego detectado, preseleccionarlo en el combo manual
        if (!string.IsNullOrEmpty(juegoDetectado))
        {
            CmbJuegoManual.SelectedItem = juegoDetectado;
        }

        ActualizarCaratulaSugerida(juegoDetectado, Path.GetFileNameWithoutExtension(ruta));
    }

    /// <summary>Actualiza la carátula sugerida basándose en el juego (detectado o manual) y el nombre de la ROM.</summary>
    private void ActualizarCaratulaSugerida(string? juego, string nombreRom)
    {
        var caratula = PokeLobby.PokeLocke.Caratulas.Buscar(_ajustes.DatosDir,
            [juego, nombreRom]);
        if (caratula is not null)
        {
            TxtCaratula.Text = caratula;
            TxtCaratulaEstado.Text = "Carátula encontrada automáticamente en la carpeta de carátulas.";
        }
        else
        {
            TxtCaratulaEstado.Text = "Sin carátula automática: puedes elegir una imagen o continuar sin carátula.";
        }
    }

    private void CmbJuegoManual_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CmbJuegoManual.SelectedItem is string juegoManual)
        {
            ActualizarCaratulaSugerida(juegoManual, TxtNombre.Text);
        }
    }

    private void ExaminarRom_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Selecciona la ROM",
            Filter = "ROMs|*.gba;*.gb;*.gbc;*.nds;*.3ds;*.cci;*.cia;*.cxi;*.xci;*.xcz;*.nsp;*.nsz;*.exe|Todos los archivos|*.*",
        };
        if (dlg.ShowDialog() == true)
        {
            TxtRom.Text = dlg.FileName;
            Autorrellenar(dlg.FileName);
        }
    }

    private void ElegirSaveArchivo_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Elige el archivo de partida (o el «main» de 3DS)",
            Filter = "Partidas|*.sav;*.dsv;*.srm;main;*.bin|Todos los archivos|*.*",
        };
        if (dlg.ShowDialog() != true) return;
        var archivo = dlg.FileName;
        var rom = TxtRom.Text.Trim();
        var es3ds = rom.Length > 0 &&
            Path.GetExtension(rom).ToLowerInvariant() is ".3ds" or ".cci" or ".cxi" or ".cia";

        if (es3ds)
        {
            var importado = PokeLobby.PokeLocke.Guardado3ds.ImportarPartida(rom, archivo);
            if (importado.Ok)
            {
                TxtSave.Text = Path.GetDirectoryName(importado.Destino!) ?? archivo;
                TxtCaratulaEstado.Text = "Partida importada a la carpeta de Azahar.";
            }
            else
            {
                Avisar("No se pudo importar la partida: " + importado.Mensaje);
            }
            return;
        }

        TxtSave.Text = archivo;   // 2D/DS: se acepta el archivo de partida tal cual
    }
    private void ElegirSave_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Carpeta donde el emulador guarda las partidas de esta ROM" };
        if (dlg.ShowDialog() == true) TxtSave.Text = dlg.FolderName;
    }

    private void ExaminarCaratula_Click(object sender, RoutedEventArgs e)
    {
        string? elegida = CaratulaDialogos.Elegir(this, _ajustes, TxtJuego.Text, TxtNombre.Text);
        if (elegida is null) return;
        TxtCaratula.Text = elegida;
        TxtCaratulaEstado.Text = elegida.Length == 0
            ? "Sin carátula."
            : "Carátula seleccionada manualmente.";
    }

    private void QuitarCaratula_Click(object sender, RoutedEventArgs e)
    {
        TxtCaratula.Text = "";
        TxtCaratulaEstado.Text = "Sin carátula.";
    }

    private void Cancelar_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void Anadir_Click(object sender, RoutedEventArgs e)
    {
        var rom = TxtRom.Text.Trim();
        if (rom.Length == 0 || !File.Exists(rom))
        {
            Avisar("Elige un archivo de ROM válido.");
            return;
        }

        var consola = (CmbConsola.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? ConsolaDetector.Detectar(rom);
        if (consola == "Switch" && !EmuladorSwitch.Configurado)
            Avisar("Esta ROM es de Switch y aún no has elegido el emulador en Ajustes: podrás añadirla, " +
                   "pero no se podrá jugar hasta que configures el ejecutable del emulador.");

        // Carpeta de partidas: si el jugador eligió una, debe existir y ser escribible.
        var carpetaSave = TxtSave.Text.Trim();
        if (carpetaSave.Length > 0)
        {
            if (!Directory.Exists(carpetaSave))
            {
                Avisar("La carpeta de partidas no existe:\n" + carpetaSave);
                return;
            }
            if (!PokeLobby.PokeLocke.PermisosCarpeta.PuedeEscribir(carpetaSave))
            {
                Avisar("No tengo permiso de escritura en la carpeta de partidas:\n" + carpetaSave +
                       "\n\nEl emulador no podría guardar la partida ahí.");
                return;
            }
        }

        // Prioridad: juego manual > juego detectado
        var juegoManual = CmbJuegoManual.SelectedItem as string ?? CmbJuegoManual.Text;
        var juegoDetectado = PokeLobby.PokeLocke.DetectorJuegoRom.Detectar(rom);
        var juegoFinal = !string.IsNullOrWhiteSpace(juegoManual) ? juegoManual.Trim() : juegoDetectado;

        // Si el usuario eligió un juego manual que no coincide con la consola detectada, avisar
        var consolaEsperada = ConsolaDeJuego(juegoFinal);
        if (consolaEsperada is not null && !string.Equals(consola, consolaEsperada, StringComparison.OrdinalIgnoreCase))
        {
            var resp = MessageBox.Show(this,
                $"El juego «{juegoFinal}» suele ser de {consolaEsperada}, pero la ROM tiene extensión de {consola}.\n" +
                $"¿Continuar anyway? (La consola se usará para elegir el emulador, el juego para la app/cartas).",
                "Consola y juego no coinciden", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (resp != MessageBoxResult.Yes) return;
        }

        Resultado = new RomEntry
        {
            Name = string.IsNullOrWhiteSpace(TxtNombre.Text) ? Path.GetFileNameWithoutExtension(rom) : TxtNombre.Text.Trim(),
            ConsoleName = consola,
            RomPath = rom,
            SavePath = carpetaSave,
            CoverPath = TxtCaratula.Text.Trim(),
            DetectedGame = juegoFinal,
            LastPlayed = "Never",
        };
        Resultado.PkhexVariant = PokeLobby.PokeLocke.PkhexVariants.ObtenerVarianteParaRom(Resultado);
        DialogResult = true;
        Close();
    }

    /// <summary>Consola esperada para un juego (para validar coherencia con la ROM).</summary>
    private static string? ConsolaDeJuego(string? juego)
    {
        var n = JuegosApp.Normalizar(juego ?? "");
        if (n.Length == 0) return null;
        if (n is "x" or "y" or "or" or "as" or "sol" or "lun" or "us" or "um" or "usumexpanded"
            || n.Contains("rubi omega") || n.Contains("zafiro alfa") || n.Contains("ultrasol") || n.Contains("ultraluna"))
            return "3DS";
        if (n is "negro" or "blanco" or "negro 2" or "blanco 2" or "diamante" or "perla" or "platino"
            || n.Contains("heartgold") || n.Contains("soulsilver") || n.Contains("oro heartgold") || n.Contains("plata alma"))
            return "DS";
        if (n is "rubi" or "zafiro" or "esmeralda" or "rojo fuego" or "verde hoja" or "amarillo" or "oro" or "plata" or "cristal" or "rojo" or "azul")
            return "GBA";
        if (n is "espada" or "escudo" or "escarlata" or "purpura")
            return "Switch";
        return null;
    }

    private void Avisar(string texto)
    {
        TxtAviso.Text = texto;
        TxtAviso.Visibility = Visibility.Visible;
    }
}
