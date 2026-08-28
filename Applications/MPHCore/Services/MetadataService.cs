using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web;
using HtmlAgilityPack;
using Microsoft.Extensions.Logging;
using MPHCore.Models;

namespace MPHCore.Services;

public class MetadataService(ILogger<MetadataService> logger)
{
    private readonly ILogger<MetadataService> _logger = logger;


    /// <summary>
    /// Reads sequence metadata files in a sequenceDir.
    /// If there is no metadata.json file, it will create one using the old metadata format.
    /// </summary>
    /// <param name="sequenceDir">Directory containing metadata.json file</param>
    /// <returns>metadata info for the sequence</returns>
    public async Task<SequenceMetadata> LoadSequenceMetadataAsync(string sequenceDir)
    {
        string metadataFile = Path.Combine(sequenceDir, "metadata.json");
        string sequenceFile = Path.Combine(sequenceDir, "sequence.json");
        SequenceMetadata? existingMetadata = null;

        if (File.Exists(metadataFile))
        {
            try
            {
                SequenceMetadata metadata = await JsonBase.LoadJsonFileAsync<SequenceMetadata>(metadataFile);
                existingMetadata = metadata;
                if (metadata.Version >= SequenceMetadata.MetadataVersion)
                    return metadata;

                _logger?.LogWarning("The metadata file {} uses an older version {}, rebuilding from sequence.json", metadataFile, metadata.Version);
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "The metadata file {} is invalid or uses an old format, rebuilding from sequence.json", metadataFile);
            }
        }
        else
        {
            _logger?.LogWarning("Need to create/update metadata for sequence {}", sequenceDir);
        }

        if (!File.Exists(sequenceFile))
            throw new FileNotFoundException($"sequence.json not found in {sequenceDir}");

        _logger?.LogInformation("Loading sequence from JSON: {Path}", sequenceFile);
        var sequence = await JsonBase.LoadJsonFileAsync<Sequence>(sequenceFile);
        string? parent = Directory.GetParent(sequenceDir)?.Name;

        var content = new SequenceMetadata
        {
            Parent = existingMetadata?.Parent ?? parent ?? string.Empty,
            Name = sequence.Name,
            SummaryItems = existingMetadata?.SummaryItems ?? new Dictionary<string, string>
            {
                { "en", "Sorry no description" },
                { "fr", "Désolé pas de description" }
            },
            DetailItems = existingMetadata?.DetailItems ?? new Dictionary<string, string>
            {
                { "en", "Sorry no description" },
                { "fr", "Désolé pas de description" }
            },
            DurationSeconds = sequence.DurationSeconds,
            Version = SequenceMetadata.MetadataVersion
        };

        await content.SaveJsonFileAsync(metadataFile);
        return content;
    }

    public async Task SaveSequenceMetadataAsync(SequenceMetadata metadata, string sequenceDir)
    {
        var metadataFile = Path.Combine(sequenceDir, "metadata.json");
        _logger?.LogInformation("Saving metadata for sequence {}", sequenceDir);
        await metadata.SaveJsonFileAsync(metadataFile);
    }



    public static async Task<SequenceMetadata> LoadPlaylistMetadataAsync(string fileName)
    {
        // playlist metadata are the same as SequenceMetadata
        if (File.Exists(fileName))
        {
            var content = await JsonBase.LoadJsonFileAsync<SequenceMetadata>(fileName);
            return content;
        }
        else
        {
            throw new FileNotFoundException($"Playlist metadata file not found: {fileName}");
        }
    }

}
