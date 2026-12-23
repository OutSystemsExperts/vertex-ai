using System.Reflection;
using OutSystems.ExternalLibraries.SDK;
using OutSystems.ExternalLibraries.SDK.FileStorage;

namespace VertexAILibrary.UnitTests;

/// <summary>
/// A file stored by <see cref="FakeFileStorage"/>.
/// </summary>
public sealed class FakeOSFile : IOSFile {
    public string Key { get; init; } = string.Empty;
    public string Version { get; init; } = "1";
    public string ContentType { get; init; } = string.Empty;
    public long Size { get; init; }
}

/// <summary>
/// In-memory IFileStorage for unit tests. It handles only CreateFileFromStreamAsync and ReadFileAsStreamAsync
/// (the calls the library makes) and fails loudly on anything else.
/// </summary>
public class FakeFileStorage : DispatchProxy {
    private readonly Dictionary<string, byte[]> _contents = new();

    public List<(string FileName, string ContentType, byte[] Content)> Created { get; } = new();

    public int Reads { get; private set; }

    /// <summary>When set, CreateFileFromStreamAsync throws on this 1-based call number.</summary>
    public int? FailOnCreateNumber { get; set; }

    private int _createCalls;

    public static (IFileStorage Storage, FakeFileStorage Fake) Create() {
        var storage = Create<IFileStorage, FakeFileStorage>();

        return (storage, (FakeFileStorage)(object)storage);
    }

    /// <summary>Stores content and returns the file reference, as ODC would pass it in.</summary>
    public IOSFile Add(string fileName, string contentType, byte[] content) {
        var file = new FakeOSFile { Key = $"key-{_contents.Count + 1}", ContentType = contentType, Size = content.Length };
        _contents[file.Key] = content;

        return file;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) {
        switch (targetMethod?.Name) {
            case "CreateFileFromStreamAsync": {
                if (++_createCalls == FailOnCreateNumber) {
                    throw new IOException("storage unavailable");
                }

                using var buffer = new MemoryStream();
                ((Stream)args![2]!).CopyTo(buffer);
                var content = buffer.ToArray();
                var file = Add((string)args[0]!, (string)args[1]!, content);
                Created.Add(((string)args[0]!, (string)args[1]!, content));

                return Task.FromResult(file);
            }
            case "ReadFileAsStreamAsync":
                Reads++;

                return Task.FromResult<Stream>(new MemoryStream(_contents[((IOSFile)args![0]!).Key]));
            default:
                throw new NotSupportedException($"FakeFileStorage does not support {targetMethod?.Name}.");
        }
    }
}
