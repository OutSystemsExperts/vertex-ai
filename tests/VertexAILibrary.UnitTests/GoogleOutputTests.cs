using Google.Cloud.AIPlatform.V1;
using Google.Protobuf;
using Microsoft.Extensions.Logging;
using Xunit;

namespace VertexAILibrary.UnitTests;

public class GoogleOutputTests {
    private static readonly string[] _expectedFileNames = { "output-1.png", "output-2.pdf" };

    private static Part Text(string text) => new() { Text = text };

    private static Part Blob(string mimeType, params byte[] data)
        => new() { InlineData = new Blob { MimeType = mimeType, Data = ByteString.CopyFrom(data) } };

    private static GenerateContentResponse Response(params Part[] parts) {
        var content = new Content { Role = "MODEL" };
        content.Parts.AddRange(parts);

        return new GenerateContentResponse { Candidates = { new Candidate { Content = content } } };
    }

    [Fact]
    public void TextOnly_ReturnsTextAndNoFiles() {
        var (text, files) = GoogleOutput.Extract(Response(Text("hello")));

        Assert.Equal("hello", text);
        Assert.Empty(files);
    }

    [Fact]
    public void TextAndInlineData_ReturnsBoth() {
        var (text, files) = GoogleOutput.Extract(Response(Text("here"), Blob("image/png", 1, 2, 3)));

        Assert.Equal("here", text);
        var file = Assert.Single(files);
        Assert.Equal("image/png", file.MimeType);
        Assert.Equal("output-1.png", file.FileName);
        Assert.Equal(new byte[] { 1, 2, 3 }, file.Content);

        var (storage, fake) = FakeFileStorage.Create();
        var output = Assert.Single(GoogleOutput.ToOutputFiles(files, storage));
        Assert.Equal("output-1.png", output.FileName);
        Assert.Equal("image/png", output.MimeType);
        Assert.Equal(3, output.Content.Size);
        Assert.Equal(new byte[] { 1, 2, 3 }, Assert.Single(fake.Created).Content);
    }

    [Fact]
    public void InlineDataOnly_ReturnsEmptyTextAndFile() {
        var (text, files) = GoogleOutput.Extract(Response(Blob("image/jpeg", 9)));

        Assert.Equal(string.Empty, text);
        Assert.Equal("output-1.jpg", Assert.Single(files).FileName);
    }

    [Fact]
    public void MultipleFiles_KeepOrderAndAreNumbered() {
        var (_, files) = GoogleOutput.Extract(
            Response(Blob("image/png", 1), Text("x"), Blob("application/pdf", 2)));

        Assert.Equal(_expectedFileNames, files.Select(f => f.FileName));
        Assert.Equal(new byte[] { 2 }, files[1].Content);
    }

    [Fact]
    public void MultipleTextParts_AreConcatenated() {
        var (text, _) = GoogleOutput.Extract(Response(Text("a"), Text("b")));

        Assert.Equal("ab", text);
    }

    [Theory]
    [InlineData("image/png", "output-3.png")]
    [InlineData("IMAGE/PNG; charset=x", "output-3.png")]
    [InlineData("application/x-unknown", "output-3.bin")]
    [InlineData("", "output-3.bin")]
    public void FileNameFor_UsesMimeTypeExtension(string mimeType, string expected)
        => Assert.Equal(expected, GoogleOutput.FileNameFor(3, mimeType));

    [Fact]
    public void NoCandidates_Throws() {
        var ex = Assert.Throws<InvalidOperationException>(() => GoogleOutput.Extract(new GenerateContentResponse()));

        Assert.Equal("Vertex AI returned no candidates.", ex.Message);
    }

    [Fact]
    public void NoParts_Throws() {
        var ex = Assert.Throws<InvalidOperationException>(() => GoogleOutput.Extract(Response()));

        Assert.StartsWith("Vertex AI candidate has no content parts (finish reason:", ex.Message);
        Assert.Contains("increase MaxOutputTokens", ex.Message);
    }

    [Fact]
    public void ToOutputFiles_NoFiles_DoesNotTouchStorage() {
        // No storage is passed and none is configured: it must not be requested.
        Assert.Empty(GoogleOutput.ToOutputFiles(new List<ExtractedFile>()));
    }

    [Fact]
    public void ToOutputFiles_StoresEveryFileInOrder() {
        var (storage, fake) = FakeFileStorage.Create();
        var (_, files) = GoogleOutput.Extract(Response(Blob("image/png", 1), Blob("application/pdf", 2)));

        var output = GoogleOutput.ToOutputFiles(files, storage);

        Assert.Equal(_expectedFileNames, output.Select(f => f.FileName));
        Assert.Equal(_expectedFileNames, fake.Created.Select(f => f.FileName));
    }

    [Fact]
    public void ToOutputFiles_StorageThrowsOnSecondFile_ReturnsFirstFileOnly() {
        var (storage, fake) = FakeFileStorage.Create();
        fake.FailOnCreateNumber = 2;
        var logger = new CapturingLogger();
        var (_, files) = GoogleOutput.Extract(Response(Blob("image/png", 1), Blob("application/pdf", 2)));

        var output = GoogleOutput.ToOutputFiles(files, storage, logger);

        Assert.Equal("output-1.png", Assert.Single(output).FileName);
        var entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.IsType<IOException>(entry.Exception);
        Assert.Contains("output-2.pdf", entry.Message);
    }

    [Fact]
    public void ToOutputFiles_StorageThrowsOnFirstFile_ReturnsEmptyList() {
        var (storage, fake) = FakeFileStorage.Create();
        fake.FailOnCreateNumber = 1;
        var (_, files) = GoogleOutput.Extract(Response(Blob("image/png", 1), Blob("application/pdf", 2)));

        Assert.Empty(GoogleOutput.ToOutputFiles(files, storage));
    }

    private sealed class CapturingLogger : ILogger {
        public List<(LogLevel Level, Exception? Exception, string Message)> Entries { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Entries.Add((logLevel, exception, formatter(state, exception)));
    }
}
