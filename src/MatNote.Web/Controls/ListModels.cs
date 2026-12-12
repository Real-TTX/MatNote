using System.Web;
using MatNote.Localization;

namespace MatNote.Controls;

public sealed record FilterOption(string Value, string Label);

/// <summary>One filter of the filter dialog: a select with an "All" option.</summary>
public sealed record FilterField(string Name, string Label, IReadOnlyList<FilterOption> Options, string? Selected);

public sealed record SortOption(string Value, string Label);

public sealed record ViewOption(string Value, string Label, string Icon);

/// <summary>
/// Everything the toolbar partial needs. Filter and sort are buttons that open a dialog, and so is the search, unless <see cref="SearchField"/> puts
/// the search into the toolbar as a field with the dialog buttons at the right end (rule LIST-03). All their fields
/// belong to ONE GET form, so every dialog sends the complete state and nothing the user set in another dialog is lost.
/// </summary>
public sealed class ToolbarModel
{
    public required string Id { get; init; }

    public required string Action { get; init; }

    /// <summary>Names the list for screen readers ("Rules tools").</summary>
    public string Label { get; init; } = Text.T("Common.Toolbar.List");

    public string? Search { get; init; }

    public string SearchPlaceholder { get; init; } = Text.T("Common.Search");

    /// <summary>The search is a field right in the toolbar (at its left) and Filter and Sort stand at its right end; without it the search is a button that opens a dialog.</summary>
    public bool SearchField { get; init; }

    public IReadOnlyList<FilterField> Filters { get; init; } = [];

    public IReadOnlyList<SortOption> SortOptions { get; init; } = [];

    public string? Sort { get; init; }

    public bool Descending { get; init; }

    public string DefaultSort { get; init; } = string.Empty;

    /// <summary>The direction the list has when nothing was chosen (a list of notes starts with the newest).</summary>
    public bool DefaultDescending { get; init; }

    public int Total { get; init; }

    public int Matching { get; init; }

    /// <summary>
    /// What the list counts: a plural noun ("users": "1 user", "3 users"), or a text with <c>{0}</c> from the catalog ("{0} notes" / "{0} Notizen") with
    /// <see cref="NounOne"/> for one ("{0} note" / "{0} Notiz").
    /// </summary>
    public string Noun { get; init; } = "items";

    /// <summary>The text for exactly one, with <c>{0}</c> (only with a <see cref="Noun"/> that has <c>{0}</c>).</summary>
    public string? NounOne { get; init; }

    /// <summary>The views a list can be shown in (list and gallery); empty for a list that has only one.</summary>
    public IReadOnlyList<ViewOption> Views { get; init; } = [];

    public string? View { get; init; }

    /// <summary>Query values that are neither search, filter nor sort (for example the id of an app) and must survive an "Apply".</summary>
    public IReadOnlyDictionary<string, string?> Keep { get; init; } = new Dictionary<string, string?>();

    /// <summary>"1 note", "3 notes": the noun is given in the plural.</summary>
    public string Counted(int n)
    {
        if (Noun.Contains("{0}", StringComparison.Ordinal))
        {
            return string.Format(System.Globalization.CultureInfo.InvariantCulture, n == 1 && NounOne is not null ? NounOne : Noun, n);
        }

        return n == 1 && Noun.EndsWith('s') ? $"1 {Noun[..^1]}" : $"{n} {Noun}";
    }

    /// <summary>What the toolbar says at its right: "12 notes" or "3 of 12 notes".</summary>
    public string CountText => Matching == Total ? Counted(Total) : Text.T("Common.Toolbar.Of", Matching, Counted(Total));

    public bool SearchActive => !string.IsNullOrWhiteSpace(Search);

    public int ActiveFilters => Filters.Count(f => !string.IsNullOrEmpty(f.Selected));

    public bool SortActive => !string.IsNullOrEmpty(Sort) && (Sort != DefaultSort || Descending != DefaultDescending);

    public string SortLabel => SortOptions.FirstOrDefault(o => o.Value == (Sort ?? DefaultSort))?.Label ?? string.Empty;

    /// <summary>The address of a page of the list, with every tool in effect.</summary>
    public string UrlWithPage(int page)
    {
        var url = UrlWithout(string.Empty);
        return page <= 1 ? url : url + (url.Contains('?') ? "&" : "?") + "page=" + page;
    }

    /// <summary>The address of the list with no tool in effect (search, filters, sort and view are dropped; what the list is about, <see cref="Keep"/>, stays).</summary>
    public string UrlReset()
    {
        var query = string.Join("&", Keep.Where(p => !string.IsNullOrEmpty(p.Value)).Select(p => $"{HttpUtility.UrlEncode(p.Key)}={HttpUtility.UrlEncode(p.Value)}"));
        return query.Length == 0 ? Action : $"{Action}?{query}";
    }

    /// <summary>The address of the list with every tool in effect except <paramref name="remove"/>.</summary>
    public string UrlWithout(string remove)
    {
        var pairs = new List<(string, string?)>();
        foreach (var (k, v) in Keep)
        {
            pairs.Add((k, v));
        }

        if (remove != "q" && SearchActive)
        {
            pairs.Add(("q", Search));
        }

        foreach (var f in Filters.Where(f => !string.IsNullOrEmpty(f.Selected) && f.Name != remove))
        {
            pairs.Add((f.Name, f.Selected));
        }

        if (remove != "sort" && SortActive)
        {
            pairs.Add(("sort", Sort));
            if (Descending != DefaultDescending)
            {
                pairs.Add(("dir", Descending ? "desc" : "asc"));
            }
        }

        if (View is not null && Views.Count > 0)
        {
            pairs.Add(("view", View));
        }

        var query = string.Join("&", pairs.Where(p => !string.IsNullOrEmpty(p.Item2)).Select(p => $"{HttpUtility.UrlEncode(p.Item1)}={HttpUtility.UrlEncode(p.Item2)}"));
        return query.Length == 0 ? Action : $"{Action}?{query}";
    }
}

/// <summary>Pagination. The page number is read from the query string by the page model; it is never a route value (rule LIST-06).</summary>
public sealed class PagerModel
{
    public required int Page { get; init; }

    public required int PageSize { get; init; }

    public required int Total { get; init; }

    /// <summary>Builds the address of a page; the query of the list (search, filters, sort) is already part of it.</summary>
    public required Func<int, string> Url { get; init; }

    public int Pages => Math.Max(1, (int)Math.Ceiling(Total / (double)PageSize));

    public int From => Total == 0 ? 0 : (Page - 1) * PageSize + 1;

    public int To => Math.Min(Total, Page * PageSize);

    /// <summary>The page numbers to show: first, last and two on each side of the current one; <c>0</c> stands for a gap.</summary>
    public IReadOnlyList<int> Window()
    {
        var shown = new SortedSet<int> { 1, Pages };
        for (var p = Page - 2; p <= Page + 2; p++)
        {
            if (p >= 1 && p <= Pages)
            {
                shown.Add(p);
            }
        }

        var result = new List<int>();
        var last = 0;
        foreach (var p in shown)
        {
            if (last != 0 && p - last > 1)
            {
                result.Add(0);
            }

            result.Add(p);
            last = p;
        }

        return result;
    }
}

/// <summary>Reading the common list parameters from a query string.</summary>
public static class ListQuery
{
    public static int Page(HttpRequest request)
        => int.TryParse(request.Query["page"], out var p) && p > 0 ? p : 1;

    public static string? Text(HttpRequest request, string name)
    {
        var value = request.Query[name].ToString().Trim();
        return value.Length == 0 ? null : value;
    }

    /// <summary>The direction asked for (<c>dir=desc</c> or <c>dir=asc</c>); without one, <paramref name="byDefault"/>.</summary>
    public static bool Descending(HttpRequest request, bool byDefault = false)
        => request.Query["dir"].ToString() switch
        {
            var d when string.Equals(d, "desc", StringComparison.OrdinalIgnoreCase) => true,
            var d when string.Equals(d, "asc", StringComparison.OrdinalIgnoreCase) => false,
            _ => byDefault,
        };

    public static IEnumerable<T> Slice<T>(IEnumerable<T> source, int page, int pageSize)
        => source.Skip((page - 1) * pageSize).Take(pageSize);
}
