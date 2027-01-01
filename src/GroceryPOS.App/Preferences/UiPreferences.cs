using System.Text.Json;
using GroceryPOS.Presentation.Authentication;
using GroceryPOS.UI.Controls.Theming;
using Serilog;

namespace GroceryPOS.App.Preferences;

/// <summary>
/// Per-machine preferences kept in <c>ui-preferences.json</c> in the data folder (<c>AppDataLocation</c>): the light/dark
/// theme and the last account that signed in on this machine. Unlike the store settings they are not shared through the
/// database: the counter by the window may want the light theme while the back office prefers dark, and each counter
/// remembers its own cashier. Saved whenever one of them changes.
/// </summary>
internal static class UiPreferences
{
    private static string FilePath = string.Empty;
    private static Data Current = new(ThemeMode.Light.ToString());

    private sealed record Data(
        string Theme,
        string? LastUsername = null,
        string? LabelPaper = null,
        string? LabelPrinterA4 = null,
        string? LabelPrinterRoll = null);

    /// <summary>The account that last signed in on this machine (pre-filled on the sign-in window).</summary>
    public static string? LastUsername => Current.LastUsername;

    /// <summary>Applies the saved theme and starts saving later theme changes.</summary>
    public static void Initialize(string filePath)
    {
        FilePath = filePath;
        Current = new Data(ThemeManager.Current.Mode.ToString());
        try
        {
            if (File.Exists(FilePath)
                && JsonSerializer.Deserialize<Data>(File.ReadAllText(FilePath)) is { } data)
            {
                Current = data;
                if (Enum.TryParse<ThemeMode>(data.Theme, ignoreCase: true, out var mode))
                {
                    ThemeManager.SetMode(mode);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            Log.Warning(exception, "Không đọc được tùy chọn giao diện {Path}", FilePath);
        }

        ThemeManager.ThemeChanged += (_, e) => Save(Current with { Theme = e.Current.Mode.ToString() });
    }

    public static void RememberUsername(string username)
    {
        if (!string.Equals(Current.LastUsername, username, StringComparison.Ordinal))
        {
            Save(Current with { LastUsername = username });
        }
    }

    /// <summary>Paper last used for barcode labels on this machine (A4 by default).</summary>
    public static GroceryPOS.Application.Catalog.Labels.LabelPaper LabelPaper =>
        Enum.TryParse<GroceryPOS.Application.Catalog.Labels.LabelPaper>(Current.LabelPaper, out var paper)
            ? paper
            : GroceryPOS.Application.Catalog.Labels.LabelPaper.A4Sheet;

    /// <summary>The printer last chosen for <paramref name="paper"/> (the label printer is rarely the default printer).</summary>
    public static string? LabelPrinterFor(GroceryPOS.Application.Catalog.Labels.LabelPaper paper) =>
        paper == GroceryPOS.Application.Catalog.Labels.LabelPaper.Roll40x30 ? Current.LabelPrinterRoll : Current.LabelPrinterA4;

    public static void RememberLabelPaper(GroceryPOS.Application.Catalog.Labels.LabelPaper paper)
    {
        if (Current.LabelPaper != paper.ToString())
        {
            Save(Current with { LabelPaper = paper.ToString() });
        }
    }

    public static void RememberLabelPrinter(GroceryPOS.Application.Catalog.Labels.LabelPaper paper, string printerName) =>
        Save(paper == GroceryPOS.Application.Catalog.Labels.LabelPaper.Roll40x30
            ? Current with { LabelPrinterRoll = printerName }
            : Current with { LabelPrinterA4 = printerName });

    private static void Save(Data data)
    {
        Current = data;
        if (FilePath.Length == 0)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(data));
            File.Move(temp, FilePath, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Warning(exception, "Không lưu được tùy chọn giao diện {Path}", FilePath);
        }
    }
}

/// <summary><see cref="ILoginPreferences"/> over the per-machine <see cref="UiPreferences"/> file.</summary>
internal sealed class MachineLoginPreferences : ILoginPreferences
{
    public string? LastUsername => UiPreferences.LastUsername;

    public void RememberUsername(string username) => UiPreferences.RememberUsername(username);
}
