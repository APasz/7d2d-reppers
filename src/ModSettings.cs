using System;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace Reppers;

internal static class ModSettings
{
    internal const string FileName = "Settings.xml";
    private const long MaxSettingsCharacters = 4096;

    internal static UpgradeBinding Load(string modDirectory)
    {
        string path = Path.Combine(modDirectory, FileName);
        try
        {
            using var stream = File.OpenRead(path);
            return Read(stream);
        }
        catch (FileNotFoundException)
        {
            Log.Out($"{ReppersMod.LogPrefix} {path} is missing; using the packaged default.");
            return LoadDefault();
        }
        catch (Exception exception) when (exception is XmlException || exception is FormatException)
        {
            throw new FormatException($"Invalid Reppers settings in '{path}': {exception.Message}", exception);
        }
    }

    internal static UpgradeBinding LoadDefault()
    {
        using Stream stream = typeof(ModSettings).Assembly.GetManifestResourceStream("Reppers.Settings.xml")
            ?? throw new InvalidOperationException("Reppers' embedded default settings are missing.");
        return Read(stream);
    }

    internal static UpgradeBinding Read(Stream stream)
    {
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaxSettingsCharacters,
        });
        XElement root = XDocument.Load(reader).Root ?? throw new FormatException("Expected a Reppers root element.");
        if (root.Name != "Reppers" || root.Attributes().Count() != 1 || root.Attribute("upgradeModifier") == null
            || root.Elements().Any() || !string.IsNullOrWhiteSpace(root.Value))
        {
            throw new FormatException("Expected <Reppers upgradeModifier=\"Shift\" /> with no additional attributes or elements.");
        }

        return UpgradeBinding.Parse(root.Attribute("upgradeModifier")!.Value);
    }
}
