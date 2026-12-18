using Skywin.Actuation;

namespace Skywin.Tests;

public class LaunchCommandTests
{
    [Theory]
    [InlineData("chrome --profile-directory=\"Profile 1\"", "chrome", "--profile-directory=\"Profile 1\"")]
    [InlineData("notepad", "notepad", "")]
    [InlineData("\"C:\\Some Folder\\app.exe\" --new-window", "C:\\Some Folder\\app.exe", "--new-window")]
    [InlineData("https://mail.google.com/mail/u/0/#inbox", "https://mail.google.com/mail/u/0/#inbox", "")]
    [InlineData("  msedge   https://example.com ", "msedge", "https://example.com")]
    public void Splits_a_program_from_its_arguments(string target, string file, string arguments)
    {
        Assert.Equal((file, arguments), WindowControl.SplitCommand(target));
    }

    [Fact]
    public void An_existing_path_with_spaces_stays_whole_and_its_arguments_split_off()
    {
        var dir = Directory.CreateTempSubdirectory("skywin test ");
        try
        {
            var exe = Path.Combine(dir.FullName, "my app.exe");
            File.WriteAllBytes(exe, []);
            Assert.Equal((exe, string.Empty), WindowControl.SplitCommand(exe));
            Assert.Equal((exe, "--flag x"), WindowControl.SplitCommand(exe + " --flag x"));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }
}
