using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;
using UmlModeler.Core;

namespace UmlModeler.Services;

/// <summary>A modell mentése és betöltése JSON formátumban (.umlm fájl).</summary>
public static class ModelSerializer
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
        Converters = { new JsonStringEnumConverter() }
    };

    public static string ToJson(UmlModel model) => JsonSerializer.Serialize(model, Options);

    public static UmlModel FromJson(string json)
    {
        var model = JsonSerializer.Deserialize<UmlModel>(json, Options) ?? new UmlModel();
        foreach (var fragment in model.SequenceDiagrams.SelectMany(d => d.Fragments))
            fragment.MigrateLegacyElse();
        model.HookEvents();
        return model;
    }

    public static void Save(UmlModel model, string path) => File.WriteAllText(path, ToJson(model));

    public static UmlModel Load(string path) => FromJson(File.ReadAllText(path));
}
