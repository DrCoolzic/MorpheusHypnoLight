// Ignore Spelling: Metadata

using System.ComponentModel;
using System.Runtime.CompilerServices;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace MPHCore.Models;


/// <summary>
/// Metadata for MPHSequence objects.
/// </summary>
public class SequenceMetadata : JsonBase
{
    public static readonly float MetadataVersion = 2.0F;

    /// <summary>
    /// the parent directory of the sequence.
    /// </summary>
    [JsonProperty("parent")]
    public string Parent { get; set; } = string.Empty;

    /// <summary>
    /// The name of the sequence.
    /// </summary>
    [JsonProperty("name")]
    [JsonConverter(typeof(SequenceNameConverter))]
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// A summary description of the sequence as a dictionary of language keys and values.
    /// </summary>
    [JsonProperty("summary")]
    public Dictionary<string, string> SummaryItems { get; set; } = new() { { "en", "" }, { "fr", "" } };

    /// <summary>
    /// the version number of the metadata format
    /// </summary>
    [JsonProperty("version")]
    public float Version { get; set; } = SequenceMetadata.MetadataVersion;

    /// <summary>
    /// Detailed description of the sequence in multiple languages.
    /// Keys are language codes (e.g., "en", "fr"), values are the descriptions.
    /// </summary>
    [JsonProperty("detail")]
    public Dictionary<string, string> DetailItems { get; set; } = new Dictionary<string, string> { { "en", "" }, { "fr", "" } };

    /// <summary>
    /// Duration of the sequence in seconds.
    /// </summary>
    [JsonProperty("duration")]
    public double DurationSeconds { get; set; } = 0;

}



public class Userdata : JsonBase, INotifyPropertyChanged
{
    private int _rating;

    /// <summary>
    /// User rating or quality score for the sequence.
    /// </summary>
    [JsonProperty("rating")]
    public int Rating
    {
        get => _rating;
        set
        {
            if (_rating == value)
                return;

            _rating = value;
            OnPropertyChanged();
        }
    }

    /// <summary>
    /// Occurs when a property value changes.
    /// </summary>
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// Raises the <see cref="PropertyChanged"/> event for the given property.
    /// </summary>
    protected virtual void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}

/// <summary>
/// JsonConverter that accepts a string or a legacy language dictionary for the sequence name.
/// Legacy dictionaries are ignored because the canonical name is read from sequence.json.
/// </summary>
public class SequenceNameConverter : JsonConverter<string>
{
    public override string? ReadJson(JsonReader reader, Type objectType, string? existingValue, bool hasExistingValue, JsonSerializer serializer)
    {
        var token = JToken.Load(reader);
        if (token.Type == JTokenType.String)
            return token.Value<string>() ?? string.Empty;
        return string.Empty;
    }

    public override void WriteJson(JsonWriter writer, string? value, JsonSerializer serializer)
    {
        if (value is null)
            writer.WriteNull();
        else
            writer.WriteValue(value);
    }
}
