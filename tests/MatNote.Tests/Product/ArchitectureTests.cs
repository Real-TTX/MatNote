using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using MatNote.Data;
using MatNote.Hosting;

namespace MatNote.Tests.Product;

/// <summary>
/// The rules that keep the product, its seam and the standalone shell apart (MatDesign docs/PRODUCT-MODULES.md section 1a, MatNote docs/CLOUD-MODULE.md 1.6),
/// each as a test that fails, not only a sentence.
/// </summary>
public sealed partial class ArchitectureTests
{
    private static readonly Assembly Product = typeof(NoteDb).Assembly;
    private static readonly Assembly Shell = typeof(AppDbContext).Assembly;

    [GeneratedRegex(@"\b(HttpContext|HttpRequest|HttpResponse|IHttpContextAccessor)\b")]
    private static partial Regex RequestRegex();

    /// <summary>Rule 3: the product references nothing of MatCloud (not even the contract) and nothing of the standalone shell.</summary>
    [Fact]
    public void The_product_references_no_host()
    {
        Assert.Equal("MatNote.Web", Product.GetName().Name);
        Assert.DoesNotContain(Product.GetReferencedAssemblies(), a => a.Name!.StartsWith("MatCloud", StringComparison.OrdinalIgnoreCase) || a.Name == "MatNote");
        var project = XDocument.Load(Path.Combine(Repo.Root, "src", "MatNote.Web", "MatNote.Web.csproj"));
        Assert.DoesNotContain(project.Descendants().Where(e => e.Name.LocalName is "ProjectReference" or "PackageReference"),
            e => ((string)e.Attribute("Include")!).Contains("MatCloud", StringComparison.OrdinalIgnoreCase) || ((string)e.Attribute("Include")!).EndsWith(@"MatNote\MatNote.csproj", StringComparison.Ordinal));
    }

    /// <summary>Rule 5: the standalone MatNote takes MatNote.Web as a project (always the product of the same commit), never as a package.</summary>
    [Fact]
    public void The_standalone_MatNote_takes_the_product_as_a_project()
    {
        var project = XDocument.Load(Path.Combine(Repo.Root, "src", "MatNote", "MatNote.csproj"));
        var projects = project.Descendants().Where(e => e.Name.LocalName == "ProjectReference").Select(e => (string)e.Attribute("Include")!).ToList();
        var packages = project.Descendants().Where(e => e.Name.LocalName == "PackageReference").Select(e => (string)e.Attribute("Include")!).ToList();
        Assert.Contains(@"..\MatNote.Web\MatNote.Web.csproj", projects);
        Assert.DoesNotContain(packages, p => p.StartsWith("MatNote.", StringComparison.Ordinal));
        Assert.Contains(Shell.GetReferencedAssemblies(), a => a.Name == "MatNote.Web");
    }

    /// <summary>Rule 6: the standalone MatNote has no line for MatCloud – no reference, no word in its code, its pages, its settings or its project file.</summary>
    [Fact]
    public void The_standalone_MatNote_has_no_line_for_MatCloud()
    {
        Assert.DoesNotContain(Shell.GetReferencedAssemblies(), a => a.Name!.StartsWith("MatCloud", StringComparison.OrdinalIgnoreCase) || a.Name == "MatNote.CloudModule");
        var lines = SourceFiles(Path.Combine(Repo.Root, "src", "MatNote"), ".cs", ".cshtml", ".json", ".csproj", ".js")
            .SelectMany(f => File.ReadLines(f).Select((line, i) => (File: f, Line: i + 1, Text: line)))
            .Where(l => l.Text.Contains("MatCloud", StringComparison.OrdinalIgnoreCase))
            .Select(l => $"{Path.GetRelativePath(Repo.Root, l.File)}:{l.Line}")
            .ToList();
        Assert.Empty(lines);
    }

    /// <summary>
    /// Section 1a: the business layer, the data and the seam of MatNote.Web take who acts (NoteActor), their storage (NoteDb) and the host's answers (INoteHost) –
    /// never the request. Only the pages, their controls (Controls/: list models, addresses, the cookie of a link share) and the page filter read it.
    /// </summary>
    [Fact]
    public void Below_the_pages_nothing_touches_the_request()
    {
        var offenders = new[] { "Services", "Data" }
            .SelectMany(folder => SourceFiles(Path.Combine(Repo.Root, "src", "MatNote.Web", folder), ".cs"))
            .Concat(SourceFiles(Path.Combine(Repo.Root, "src", "MatNote.Web", "Hosting"), ".cs").Where(f => !f.EndsWith("MatNoteWeb.cs", StringComparison.Ordinal)))
            .SelectMany(f => File.ReadLines(f).Select((line, i) => (File: f, Line: i + 1, Text: line)))
            .Where(l => !l.Text.TrimStart().StartsWith("//", StringComparison.Ordinal) && RequestRegex().IsMatch(l.Text))
            .Select(l => $"{Path.GetRelativePath(Repo.Root, l.File)}:{l.Line}")
            .ToList();
        Assert.Empty(offenders);
    }

    /// <summary>The seam is MatNote's own: no service of the business layer is built from a type of a host (the shell, MatCloud) – only MatNote.Web's, the framework's and libraries'.</summary>
    [Fact]
    public void The_services_of_the_product_depend_only_on_the_product_and_the_framework()
    {
        var foreign = Product.GetTypes()
            .Where(t => t.Namespace?.StartsWith("MatNote.Services", StringComparison.Ordinal) == true && t.IsClass)
            .SelectMany(t => t.GetConstructors().SelectMany(c => c.GetParameters()).Select(p => (Type: t, p.ParameterType)))
            .Where(x => x.ParameterType.Assembly != Product
                        && (x.ParameterType.Assembly.GetName().Name!.StartsWith("MatNote", StringComparison.Ordinal)
                            || x.ParameterType.Assembly.GetName().Name!.StartsWith("MatCloud", StringComparison.Ordinal)))
            .Select(x => $"{x.Type.Name}({x.ParameterType.FullName})")
            .ToList();
        Assert.Empty(foreign);
    }

    /// <summary>
    /// A page or partial of the host at the path of one of the product's would silently win over the library's (rule 2 in MatCloud). The shell's pages and
    /// MatNote.Web's never share a name, and every shared partial of the product carries a name no host uses (<c>_Note…</c>).
    /// </summary>
    [Fact]
    public void The_shell_never_shadows_a_page_of_the_product()
    {
        var product = MatNoteWeb.PageNames;
        Assert.Contains("/Notes/View", product);
        Assert.Contains("/Public/Share", product);
        Assert.Contains("/Notes/Home", product);
        Assert.DoesNotContain("/Account/Login", product);
        Assert.DoesNotContain(product, p => p.StartsWith("/Admin", StringComparison.Ordinal));

        var shell = Directory.EnumerateFiles(Path.Combine(Repo.Root, "src", "MatNote", "Pages"), "*.cshtml", SearchOption.AllDirectories)
            .Select(f => "/" + Path.GetRelativePath(Path.Combine(Repo.Root, "src", "MatNote", "Pages"), f).Replace('\\', '/')[..^".cshtml".Length])
            .ToList();
        Assert.Empty(shell.Where(p => !Path.GetFileName(p).StartsWith('_')).Intersect(product));

        var shared = Directory.EnumerateFiles(Path.Combine(Repo.Root, "src", "MatNote.Web", "Pages", "Shared"), "*.cshtml").Select(Path.GetFileName).ToList();
        Assert.All(shared, name => Assert.StartsWith("_Note", name));
        Assert.False(File.Exists(Path.Combine(Repo.Root, "src", "MatNote.Web", "Pages", "_ViewStart.cshtml")), "a host's Pages/_ViewStart would win over the product's: each folder of the product has its own");
    }

    /// <summary>MatNote's data has its own schema and its own history (what MatCloud's host checks before it migrates a product's context).</summary>
    [Fact]
    public void The_product_keeps_its_data_in_its_own_schema_with_its_own_history()
    {
        using var db = new NoteDb((Microsoft.EntityFrameworkCore.DbContextOptions<NoteDb>)NoteDb.Use(new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<NoteDb>(), "Host=localhost;Database=none").Options);
        Assert.Equal("matnote", Microsoft.EntityFrameworkCore.RelationalModelExtensions.GetDefaultSchema(db.Model));
        Assert.All(db.Model.GetEntityTypes(), e => Assert.Equal("matnote", Microsoft.EntityFrameworkCore.RelationalEntityTypeExtensions.GetSchema(e)));
        var history = Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions.GetService<Microsoft.EntityFrameworkCore.Migrations.IHistoryRepository>(db);
        var script = history.GetCreateIfNotExistsScript();
        Assert.Matches("(?s)CREATE TABLE (IF NOT EXISTS )?\"?matnote\"?\\.\"__EFMigrationsHistory\"", script);
    }

    private static IEnumerable<string> SourceFiles(string root, params string[] extensions)
        => Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories)
            .Where(f => extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase)
                        && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}matui{Path.DirectorySeparatorChar}", StringComparison.Ordinal));
}

/// <summary>The checkout the tests run in.</summary>
internal static class Repo
{
    public static string Root { get; } = Find();

    private static string Find()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "MatNote.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("MatNote.slnx not found");
    }
}
