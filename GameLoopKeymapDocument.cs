using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace PUBG_Performance_Toolkit;

internal sealed class GameLoopKeymapDocument
{
    private const long MaximumCharacters = 20 * 1024 * 1024;
    private readonly XDocument _document;
    private readonly List<KeymapEntry> _entries;

    private GameLoopKeymapDocument(XDocument document)
    {
        _document = document;
        _entries = document.Descendants("KeyMapping")
            .Select(element => new KeymapEntry(element))
            .ToList();
    }

    public IReadOnlyList<KeymapEntry> Entries => _entries;

    public static GameLoopKeymapDocument Load(string path)
    {
        using var reader = XmlReader.Create(path, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaximumCharacters
        });
        XDocument document = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
        if (document.Root?.Name != "KeyMapFileData"
            || !document.Root.Elements("Item").Any())
            throw new InvalidDataException(
                "Desteklenen GameLoop tuş düzeni dosyası değil.");
        return new GameLoopKeymapDocument(document);
    }

    public void SaveCopy(string sourcePath, string destinationPath)
    {
        if (string.Equals(Path.GetFullPath(sourcePath), Path.GetFullPath(destinationPath),
                StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                "Orijinal dosyayı korumak için farklı bir dosya seçin.");

        using var stream = new FileStream(destinationPath, FileMode.CreateNew,
            FileAccess.Write, FileShare.None);
        using var writer = XmlWriter.Create(stream, new XmlWriterSettings
        {
            Encoding = new System.Text.UTF8Encoding(false),
            Indent = false,
            OmitXmlDeclaration = _document.Declaration is null
        });
        _document.Save(writer);
    }
}

internal sealed class KeymapEntry
{
    private readonly XElement _element;
    private readonly string _originalKey;

    public KeymapEntry(XElement element)
    {
        _element = element;
        _originalKey = (string?)element.Attribute("ItemName") ?? "";
        Description = (string?)element.Attribute("Description") ?? "";
        string code = (string?)element.Attribute("AsciiCode") ?? "";
        IsEditable = _originalKey.Length == 1
            && IsSupportedKey(_originalKey[0])
            && code == ((int)_originalKey[0]).ToString(
                System.Globalization.CultureInfo.InvariantCulture)
            && element.Attribute("KeyName") is null;
        Key = _originalKey;
    }

    public string Description { get; }
    public bool IsEditable { get; }
    public string Key { get; set; }
    public string DisplayName => $"{Key} — {Description}"
        + (IsEditable ? "" : " (yalnızca görüntüleme)");

    public void Apply()
    {
        if (!IsEditable)
            return;

        if (Key.Length != 1 || !IsSupportedKey(Key[0]))
            throw new InvalidDataException(
                "Tuş yalnızca büyük A-Z veya 0-9 olabilir.");

        _element.SetAttributeValue("ItemName", Key);
        _element.SetAttributeValue("AsciiCode", (int)Key[0]);
    }

    private static bool IsSupportedKey(char value) =>
        value is >= 'A' and <= 'Z' or >= '0' and <= '9';
}
