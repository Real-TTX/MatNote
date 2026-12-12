using MatNote.Data;
using MatNote.Services;

namespace MatNote.Tests;

public class ListAndConfigTests
{
    [Theory]
    [InlineData("report.docx", NoteType.Docx, false)]
    [InlineData("Sheet.XLSX", NoteType.Xlsx, false)]
    [InlineData("a.pdf", NoteType.Pdf, false)]
    [InlineData("a.txt", NoteType.PlainText, true)]
    [InlineData("a.md", NoteType.Markdown, true)]
    [InlineData("a.html", NoteType.RichText, true)]
    [InlineData("archive.zip", NoteType.File, false)]
    [InlineData("noextension", NoteType.File, false)]
    public void A_file_becomes_the_note_type_of_its_extension(string name, NoteType type, bool textImport)
        => Assert.Equal((type, textImport), NoteService.TypeFor(name));

    [Fact]
    public void Sizes_are_written_for_people()
    {
        Assert.Equal("512 B", Ui.Size(512));
        Assert.Equal("1.5 KB", Ui.Size(1536));
        Assert.Equal("2 MB", Ui.Size(2 * 1024 * 1024));
    }

    [Theory]
    [InlineData("#c34f00", true)]
    [InlineData("#C34F00", true)]
    [InlineData("c34f00", false)]
    [InlineData("#fff", false)]
    [InlineData("red", false)]
    [InlineData("#c34f00;x", false)]
    [InlineData(null, false)]
    public void Only_a_full_hex_colour_is_a_colour(string? value, bool expected)
        => Assert.Equal(expected, Ui.IsColour(value));

    [Fact]
    public void Icons_with_a_bad_name_are_refused()
        => Assert.Throws<ArgumentException>(() => Ui.Icon("x\"><script>"));

    [Theory]
    [InlineData("short", false)]
    [InlineData("long-enough-password", true)]
    [InlineData("alexalexalexalex", false)]
    public void Passwords_need_length_and_must_not_contain_the_name(string password, bool ok)
        => Assert.Equal(ok, PasswordService.Check(password, "alex") is null);

    [Fact]
    public void Passwords_are_hashed_with_a_salt_and_verified()
    {
        var service = new PasswordService();
        var a = service.Hash("long-enough-password");
        var b = service.Hash("long-enough-password");
        Assert.NotEqual(a, b);
        Assert.True(service.Verify(a, "long-enough-password"));
        Assert.False(service.Verify(a, "long-enough-passworD"));
        Assert.False(service.Verify(null, "x"));
    }

    [Fact]
    public void Config_is_written_on_the_first_start_and_changes_are_saved()
    {
        var dir = Path.Combine(Path.GetTempPath(), "matnote-test-" + Guid.NewGuid());
        try
        {
            var paths = new AppPaths(dir);
            var store = new ConfigStore<AppConfig>(paths, "app.json");
            Assert.True(File.Exists(Path.Combine(paths.Config, "app.json")));
            Assert.False(store.Value.AllowRegistration);
            store.Update(c => c.AllowRegistration = true);
            Assert.True(new ConfigStore<AppConfig>(paths, "app.json").Value.AllowRegistration);
            Assert.Contains("allowRegistration", File.ReadAllText(Path.Combine(paths.Config, "app.json")));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void A_config_file_that_cannot_be_read_is_kept_and_replaced_by_the_defaults()
    {
        var dir = Path.Combine(Path.GetTempPath(), "matnote-test-" + Guid.NewGuid());
        try
        {
            var paths = new AppPaths(dir);
            File.WriteAllText(Path.Combine(paths.Config, "app.json"), "{ this is not json");
            var store = new ConfigStore<AppConfig>(paths, "app.json");
            Assert.Equal(14, store.Value.SessionDays);
            Assert.Single(Directory.GetFiles(paths.Config, "app.json.broken-*"));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
