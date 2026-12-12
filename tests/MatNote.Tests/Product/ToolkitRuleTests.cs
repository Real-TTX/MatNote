using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace MatNote.Tests.Product;

/// <summary>
/// MatUi is taken, never copied (MatDesign docs/RAZOR.md, docs/CLOUD-MODULE.md D1): the controls (<c>&lt;mat-field&gt;</c>, <c>&lt;mat-buttons&gt;</c>,
/// <c>&lt;mat-table&gt;</c>, <c>&lt;mat-tabs&gt;</c>), the partials of lists and forms (<c>_MatToolbar</c>, <c>_MatPager</c>, <c>_MatEmpty</c>,
/// <c>_MatFormSummary</c>), their models and the toolkit's files come from the package <c>MatUi</c> – in the product, the shell and the adapter alike. A fault
/// or a missing feature of them is fixed in MatDesign and taken by raising <c>MatUiVersion</c>.
/// </summary>
public sealed partial class ToolkitRuleTests
{
    private static readonly string Src = Path.Combine(Repo.Root, "src");

    /// <summary>The names of MatUi.Razor's types: a type of the same name in MatNote is a copy (or a rival) of the toolkit's.</summary>
    private static readonly string[] KitTypes =
    [
        "ToolbarModel", "PagerModel", "FilterField", "FilterOption", "SortOption", "ViewOption", "EmptyStateModel", "Choice", "ListQuery",
        "UiAssets", "UiHtml", "UiDates", "UiTexts", "UiPageModel",
    ];

    [GeneratedRegex(@"\b(?:class|record|struct|interface)\s+(?<name>\w+)")]
    private static partial Regex TypeDeclaration();

    [GeneratedRegex(@":\s*(?:Microsoft\.AspNetCore\.Razor\.TagHelpers\.)?TagHelper\b")]
    private static partial Regex TagHelperClass();

    [GeneratedRegex(@"<mn-(?:field|buttons|table|tabs|tab)\b")]
    private static partial Regex OldControl();

    private static IEnumerable<string> Files(params string[] extensions)
        => Directory.GetFiles(Src, "*.*", SearchOption.AllDirectories)
            .Where(f => extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));

    private static string Rel(string file) => Path.GetRelativePath(Repo.Root, file);

    [Fact]
    public void No_project_declares_a_type_of_the_toolkit()
    {
        var copies = Files(".cs")
            .SelectMany(f => TypeDeclaration().Matches(File.ReadAllText(f)).Select(m => (File: f, Name: m.Groups["name"].Value)))
            .Where(t => KitTypes.Contains(t.Name))
            .Select(t => $"{Rel(t.File)}: {t.Name}")
            .ToList();
        Assert.Empty(copies);
    }

    [Fact]
    public void No_project_writes_a_tag_helper_of_its_own()
    {
        Assert.Empty(Files(".cs").Where(f => TagHelperClass().IsMatch(File.ReadAllText(f))).Select(Rel));
    }

    [Fact]
    public void No_project_has_a_partial_of_lists_or_forms_of_its_own()
    {
        var partials = Files(".cshtml")
            .Select(Path.GetFileNameWithoutExtension)
            .Where(n => n!.StartsWith('_') && (n.EndsWith("Toolbar") || n.EndsWith("Pager") || n.EndsWith("FormSummary") || n.EndsWith("Empty")))
            .ToList();
        Assert.Empty(partials);
    }

    [Fact]
    public void No_page_uses_a_control_that_is_gone()
    {
        Assert.Empty(Files(".cshtml").Where(f => OldControl().IsMatch(File.ReadAllText(f))).Select(Rel));
    }

    [Fact]
    public void No_project_carries_a_copy_of_the_toolkits_files()
    {
        Assert.Empty(Directory.GetDirectories(Src, "matui", SearchOption.AllDirectories).Where(d => !d.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")).Select(Rel));
        Assert.Empty(Files(".css", ".js", ".svg").Where(f => Path.GetFileName(f).StartsWith("matui", StringComparison.OrdinalIgnoreCase)).Select(Rel));
    }

    [Fact]
    public void The_product_takes_MatUi_as_a_package_and_its_pages_know_the_helpers()
    {
        var project = XDocument.Load(Path.Combine(Src, "MatNote.Web", "MatNote.Web.csproj"));
        var matUi = project.Descendants().Single(e => e.Name.LocalName == "PackageReference" && (string?)e.Attribute("Include") == "MatUi");
        Assert.Equal("$(MatUiVersion)", (string?)matUi.Attribute("Version"));
        foreach (var imports in new[] { "MatNote.Web", "MatNote" }.Select(p => Path.Combine(Src, p, "Pages", "_ViewImports.cshtml")))
        {
            Assert.Contains("@addTagHelper *, MatUi", File.ReadAllText(imports));
        }
    }
}
