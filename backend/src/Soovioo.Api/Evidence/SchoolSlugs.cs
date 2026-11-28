using System.Text;
using System.Text.RegularExpressions;
using Soovioo.Api.Data;

namespace Soovioo.Api.Evidence;

/// <summary>A school's address: the subdomain (<c>zs-lesni.soovioo.cloud</c>)
/// or, in path mode, the first path segment (<c>/zs-lesni</c>).</summary>
public static partial class SchoolSlugs
{
    public const int MaxLength = 63;

    public const string ReservedMessage =
        "Tahle adresa je vyhrazená (ukázkové školy, testovací instance, části aplikace a domény).";

    public const string InvalidMessage =
        "Adresa školy smí obsahovat jen malá písmena bez diakritiky, číslice a pomlčky (ne na začátku a na konci), nejvýš 63 znaků.";

    /// <summary>Besides <see cref="Demo.DemoSlugs"/>: the test instance
    /// (test.{MainDomain}), the former operator area and subdomains we use or may use.</summary>
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "test", "superadmin", "admin", "www", "api", "app", "backoffice", "mail", "smtp", "static", "cdn",
        "status", "help", "docs", "podpora", "support",
    };

    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*$")]
    private static partial Regex Format();

    public static bool IsValid(string slug) => slug.Length <= MaxLength && Format().IsMatch(slug);

    public static bool IsReserved(string slug) => Demo.DemoSlugs.IsReserved(slug) || Reserved.Contains(slug);

    /// <summary>"ZŠ Lesní, Praha 4" → <c>zs-lesni-praha-4</c>.</summary>
    public static string FromName(string name)
    {
        var builder = new StringBuilder();
        foreach (var c in TextSearch.Fold(name))
        {
            if (char.IsAsciiLetterOrDigit(c))
            {
                builder.Append(c);
            }
            else if (builder.Length > 0 && builder[^1] != '-')
            {
                builder.Append('-');
            }
        }
        var slug = builder.ToString().Trim('-');
        if (slug.Length > MaxLength - 4)
        {
            slug = slug[..(MaxLength - 4)].TrimEnd('-');
        }
        return slug.Length == 0 ? "skola" : slug;
    }
}
