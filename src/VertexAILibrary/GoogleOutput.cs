using Google.Cloud.AIPlatform.V1;
using Microsoft.Extensions.Logging;
using OutSystems.ExternalLibraries.SDK.FileStorage;

namespace VertexAILibrary;

/// <summary>
/// A file returned inline by the model, before it is stored as an ODC file.
/// </summary>
internal readonly record struct ExtractedFile(string FileName, string MimeType, byte[] Content);

/// <summary>
/// Extracts the text and the files from a Gemini response.
/// </summary>
internal static class GoogleOutput {
    private static readonly Dictionary<string, string> _extensionsByMimeType = new(StringComparer.Ordinal) {
        ["image/png"] = ".png",
        ["image/jpeg"] = ".jpg",
        ["image/webp"] = ".webp",
        ["image/gif"] = ".gif",
        ["image/heic"] = ".heic",
        ["image/heif"] = ".heif",
        ["application/pdf"] = ".pdf",
        ["text/plain"] = ".txt",
        ["audio/wav"] = ".wav",
        ["audio/mpeg"] = ".mp3",
        ["audio/mp3"] = ".mp3",
        ["audio/ogg"] = ".ogg",
        ["audio/flac"] = ".flac",
        ["audio/aac"] = ".aac",
        ["video/mp4"] = ".mp4",
        ["video/webm"] = ".webm"
    };

    internal static string FileNameFor(int index, string mimeType) {
        var normalized = (mimeType ?? string.Empty).Split(';')[0].Trim().ToLowerInvariant();
        var extension = _extensionsByMimeType.TryGetValue(normalized, out var ext) ? ext : ".bin";

        return $"output-{index}{extension}";
    }

    /// <summary>
    /// Concatenates the text parts of the first candidate and collects its inline
    /// data parts as files. Throws when the response has neither text nor files.
    /// </summary>
    internal static (string Text, List<ExtractedFile> Files) Extract(GenerateContentResponse response) {
        if (response?.Candidates == null || response.Candidates.Count == 0) {
            throw new InvalidOperationException("Vertex AI returned no candidates.");
        }

        var candidate = response.Candidates[0];

        if (candidate.Content?.Parts == null || candidate.Content.Parts.Count == 0) {
            throw new InvalidOperationException(
                $"Vertex AI candidate has no content parts (finish reason: {candidate.FinishReason}). " +
                "If the finish reason is MaxTokens, the model's thinking consumed the output budget " +
                "before it could answer — increase MaxOutputTokens.");
        }

        var text = new System.Text.StringBuilder();
        var files = new List<ExtractedFile>();

        foreach (var part in candidate.Content.Parts) {
            if (part.InlineData != null && part.InlineData.Data.Length > 0) {
                files.Add(new ExtractedFile(
                    FileNameFor(files.Count + 1, part.InlineData.MimeType),
                    part.InlineData.MimeType,
                    part.InlineData.Data.ToByteArray()));
            } else if (!string.IsNullOrEmpty(part.Text)) {
                text.Append(part.Text);
            }
        }

        return (text.ToString(), files);
    }

    /// <summary>
    /// Stores each extracted file in ODC file storage and returns it as an OutputFile.
    /// The default storage is obtained only when there is at least one file.
    /// The model call has already been billed, so a storage failure is logged and does not throw:
    /// the files stored before the failure are returned and the remaining ones are dropped.
    /// </summary>
    internal static List<OutputFile> ToOutputFiles(
        IReadOnlyList<ExtractedFile> files, IFileStorage? storage = null, ILogger? logger = null) {
        var result = new List<OutputFile>(files.Count);
        if (files.Count == 0) {
            return result;
        }

        var current = files[0].FileName;
        try {
            storage ??= FileStorage.GetInstance();
            foreach (var file in files) {
                current = file.FileName;
                using var content = new MemoryStream(file.Content, writable: false);
                var stored = storage.CreateFileFromStreamAsync(file.FileName, file.MimeType, content).GetAwaiter().GetResult();
                result.Add(new OutputFile { FileName = file.FileName, MimeType = file.MimeType, Content = stored });
            }
        } catch (Exception ex) {
            logger?.LogError(ex,
                "Could not store model output file {FileName}; returning the response without it and any later files.",
                current);
        }

        return result;
    }
}
