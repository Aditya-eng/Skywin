using Skywin.Core;

namespace Skywin.Tests;

public sealed class JsonlActionLogTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "skywin-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    [Fact]
    public void Appends_and_reads_back_entries()
    {
        var log = new JsonlActionLog(_dir);
        log.Append(ActionKind.Session, "start", "open notepad", "abc");
        log.Append(ActionKind.Safety, "stop", "Esc pressed twice", "abc");

        var entries = log.ReadDay(DateOnly.FromDateTime(DateTime.Now));
        Assert.Equal(2, entries.Count);
        Assert.Equal("start", entries[0].Name);
        Assert.Equal(ActionKind.Safety, entries[1].Kind);
        Assert.Equal("abc", entries[1].SessionId);
    }

    [Fact]
    public void Writes_enums_as_readable_strings()
    {
        var log = new JsonlActionLog(_dir);
        log.Append(ActionKind.Safety, "pause");

        var text = File.ReadAllText(Directory.GetFiles(_dir).Single());
        Assert.Contains("\"kind\":\"safety\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain("detail", text, StringComparison.Ordinal);
    }

    [Fact]
    public void DeleteAll_removes_log_files()
    {
        var log = new JsonlActionLog(_dir);
        log.Append(ActionKind.User, "x");
        Assert.Equal(1, log.DeleteAll());
        Assert.Empty(log.ReadDay(DateOnly.FromDateTime(DateTime.Now)));
    }

    [Fact]
    public void Missing_directory_reads_as_empty() =>
        Assert.Empty(new JsonlActionLog(_dir).ReadDay(new DateOnly(2026, 1, 1)));
}
