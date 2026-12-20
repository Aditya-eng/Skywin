using Skywin.Agent;
using Skywin.Core;

namespace Skywin.Tests;

public sealed class SettingsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "skywin-set-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, true);
        }
    }

    [Fact]
    public void Round_trips_and_defaults_when_missing_or_corrupt()
    {
        var path = Path.Combine(_dir, "settings.json");
        var fresh = SkywinSettings.Load(path);
        Assert.Equal("gemini-3.5-flash-lite", fresh.Model);
        Assert.True(ProviderFactory.IsGemini(fresh));

        new SkywinSettings { Provider = "openai-compatible", BaseUrl = "http://localhost:11434/v1", DryRun = true }.Save(path);
        var back = SkywinSettings.Load(path);
        Assert.Equal("openai-compatible", back.Provider);
        Assert.True(back.DryRun);
        Assert.Contains("KeePass", back.BlockedApps);
        Assert.DoesNotContain("apiKey", File.ReadAllText(path), StringComparison.OrdinalIgnoreCase);

        File.WriteAllText(path, "{ not json");
        Assert.Equal("openai-compatible", SkywinSettings.Load(path).Provider);
    }

    [Fact]
    public void Provider_factory_rejects_missing_base_url()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => ProviderFactory.Create(new SkywinSettings { Provider = "openai-compatible", BaseUrl = null }));
        Assert.Contains("base URL", ex.Message, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => ProviderFactory.Create(new SkywinSettings { Provider = "nope" }));
    }

    [Fact]
    public void App_memory_dedupes_trims_and_caps()
    {
        var mem = new AppMemory(_dir);
        mem.Add("Code.exe", "Save is ctrl+s");
        mem.Add("code.exe", "save is CTRL+S");
        Assert.Single(mem.Notes("Code.exe"));
        for (var i = 0; i < 30; i++)
        {
            mem.Add("notepad", $"note {i}");
        }

        var notes = mem.Notes("notepad");
        Assert.Equal(AppMemory.MaxNotesPerApp, notes.Count);
        Assert.Equal("note 29", notes[^1]);
        mem.Add("x", new string('a', 500));
        Assert.Equal(AppMemory.MaxNoteLength, mem.Notes("x")[0].Length);
        mem.Clear();
        Assert.Empty(mem.Notes("notepad"));
    }
}

public class CredentialStoreTests
{
    [Fact]
    public void Writes_reads_and_deletes_a_secret()
    {
        var target = "Skywin:test-" + Guid.NewGuid().ToString("N");
        try
        {
            Assert.Null(CredentialStore.Read(target));
            CredentialStore.Write(target, "sk-test-ünïcode");
            Assert.Equal("sk-test-ünïcode", CredentialStore.Read(target));
            CredentialStore.Write(target, "replaced");
            Assert.Equal("replaced", CredentialStore.Read(target));
        }
        finally
        {
            CredentialStore.Delete(target);
        }

        Assert.Null(CredentialStore.Read(target));
    }
}
