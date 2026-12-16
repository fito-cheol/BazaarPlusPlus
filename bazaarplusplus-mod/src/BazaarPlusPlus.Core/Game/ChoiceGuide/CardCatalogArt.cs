#nullable enable
using Newtonsoft.Json.Linq;

namespace BazaarPlusPlus.Game.ChoiceGuide;

/// <summary>
/// Resolves item names to embedded card art from the installer's card catalog
/// (%LOCALAPPDATA%\BazaarPlusPlusInstaller\card-catalog). index.json "names" maps template
/// UUID -> English name and "cards" maps template UUID -> webp file in the same folder.
/// </summary>
public sealed class CardCatalogArt
{
    private readonly string _directory;
    private readonly Dictionary<string, string> _fileByName;

    private CardCatalogArt(string directory, Dictionary<string, string> fileByName)
    {
        _directory = directory;
        _fileByName = fileByName;
    }

    public static string DefaultDirectory =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "BazaarPlusPlusInstaller",
            "card-catalog"
        );

    /// <summary>Null when the catalog folder or its index is missing or unreadable.</summary>
    public static CardCatalogArt? TryLoad(string? directory = null)
    {
        directory ??= DefaultDirectory;
        var indexPath = Path.Combine(directory, "index.json");
        if (!File.Exists(indexPath))
            return null;
        try
        {
            return FromIndexJson(directory, File.ReadAllText(indexPath));
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static CardCatalogArt FromIndexJson(string directory, string indexJson)
    {
        var index = JObject.Parse(indexJson);
        var names = index["names"] as JObject;
        var cards = index["cards"] as JObject;
        var fileByName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (names != null && cards != null)
            foreach (var pair in names.Properties())
            {
                var name = (pair.Value as JValue)?.Value as string;
                var file = (cards[pair.Name] as JValue)?.Value as string;
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(file))
                    continue;
                var key = name!.Trim();
                if (!fileByName.ContainsKey(key))
                    fileByName[key] = file!;
            }
        return new CardCatalogArt(directory, fileByName);
    }

    public string? FileFor(string itemName) =>
        _fileByName.TryGetValue(itemName.Trim(), out var file) ? file : null;

    /// <summary>data:image/webp;base64,... for the item, or null when there is no art file.</summary>
    public string? DataUri(string itemName)
    {
        var file = FileFor(itemName);
        if (file == null)
            return null;
        var path = Path.Combine(_directory, file);
        if (!File.Exists(path))
            return null;
        return "data:image/webp;base64," + Convert.ToBase64String(File.ReadAllBytes(path));
    }
}
