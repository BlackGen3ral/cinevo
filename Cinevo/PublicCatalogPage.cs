using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Cinevo;

internal sealed record PublicCatalogPage(IReadOnlyList<Movie> Movies, string Next, int Total = 0, int TotalPages = 0)
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(400);
    private static readonly Regex Markup = new(
        """<script\b(?<script>[^>]*)>(?<json>.*?)</script\s*>|<!--.*?-->|<(?:a|link)\b(?<link>[^>]*)>""",
        RegexOptions.IgnoreCase | RegexOptions.Singleline, RegexTimeout);
    private static readonly Regex Attribute = new(
        """(?<name>[\w-]+)\s*=\s*(?:"(?<value>[^"]*)"|'(?<value>[^']*)'|(?<value>[^\s>]+))""",
        RegexOptions.IgnoreCase, RegexTimeout);
    private static readonly Regex YearPattern = new(@"\b(?:19|20)\d{2}\b", RegexOptions.None, RegexTimeout);
    private static readonly Regex PageSummary = new(
        @"(?:^|>)\s*P[áa]gina\s+\d+\s+de\s+(?<pages>[\d.]+)\s*\(\s*(?<titles>[\d.]+)\s+(?:itens|títulos|filmes)\s*\)",
        RegexOptions.IgnoreCase, RegexTimeout);

    internal static PublicCatalogPage Parse(string html, Uri page)
    {
        var list = new Dictionary<string, Movie>(StringComparer.Ordinal);
        Movie? detail = null;
        var next = "";
        foreach (Match tag in Markup.Matches(html))
        {
            if (tag.Groups["script"].Success)
            {
                var attributes = ReadAttributes(tag.Groups["script"].Value);
                if (!attributes.GetValueOrDefault("type", "").Equals("application/ld+json", StringComparison.OrdinalIgnoreCase))
                    continue;
                try
                {
                    using var document = JsonDocument.Parse(tag.Groups["json"].Value, new JsonDocumentOptions { MaxDepth = 32 });
                    ReadMetadata(document.RootElement, false, "", "", 0);
                }
                catch (JsonException) { }
            }
            else if (next.Length == 0 && tag.Groups["link"].Success)
            {
                var attributes = ReadAttributes(tag.Groups["link"].Value);
                var rel = attributes.GetValueOrDefault("rel", "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (rel.Contains("next", StringComparer.OrdinalIgnoreCase) ||
                    attributes.GetValueOrDefault("aria-label", "").Trim().Equals("Próxima página", StringComparison.OrdinalIgnoreCase))
                {
                    var href = PublicLink(page, attributes.GetValueOrDefault("href", ""), sameOrigin: true);
                    if (href != page.AbsoluteUri) next = href;
                }
            }
        }
        if (detail != null) return new([detail], "", 1, 1);
        if (list.Count == 0) return new([], "");
        var summary = PageSummary.Match(WebUtility.HtmlDecode(html));
        int.TryParse(summary.Groups["titles"].Value.Replace(".", ""), out var total);
        int.TryParse(summary.Groups["pages"].Value.Replace(".", ""), out var totalPages);
        return new(list.Values.ToArray(), next, total, totalPages);

        void ReadMetadata(JsonElement node, bool inList, string itemUrl, string itemTitle, int depth)
        {
            if (depth > 12 || list.Count >= 500) return;
            if (node.ValueKind == JsonValueKind.Array)
            {
                foreach (var entry in node.EnumerateArray()) ReadMetadata(entry, inList, itemUrl, itemTitle, depth + 1);
                return;
            }
            if (node.ValueKind != JsonValueKind.Object) return;
            var types = TextValues(Property(node, "@type")).ToArray();
            var mediaType = types.Contains("Movie") ? "movie" :
                types.Any(type => type is "TVSeries" or "TVSeason" or "TVEpisode") ? "series" : "";
            if (mediaType.Length > 0)
            {
                var title = CleanText(First(Text(node, "name"), itemTitle), 240);
                var source = PublicLink(page, First(Text(node, "url"), itemUrl, inList ? "" : page.AbsoluteUri), sameOrigin: true);
                if (title.Length == 0 || source.Length == 0 || (inList ? source == page.AbsoluteUri : source != page.AbsoluteUri)) return;
                var image = Property(node, "image");
                if (image.ValueKind == JsonValueKind.Array) image = image.EnumerateArray().FirstOrDefault();
                var cover = image.ValueKind == JsonValueKind.String ? image.GetString()! : First(Text(image, "url"), Text(image, "contentUrl"));
                var movie = new Movie
                {
                    Title = title, MediaType = mediaType, SourceUrl = source,
                    Description = CleanText(Text(node, "description"), 2000),
                    Genre = CleanText(string.Join(" · ", TextValues(Property(node, "genre")).Take(8)), 240),
                    Year = YearPattern.Match(First(Text(node, "datePublished"), Text(node, "copyrightYear"), title)).Value,
                    PortalCoverUrl = PublicLink(page, First(cover, Text(node, "thumbnailUrl")), sameOrigin: false),
                    SeriesTitle = CleanText(Text(Property(node, "partOfSeries"), "name"), 240),
                    Season = Number(node, "seasonNumber") ?? Number(Property(node, "partOfSeason"), "seasonNumber"),
                    Episode = Number(node, "episodeNumber")
                };
                if (inList) list.TryAdd(source, movie);
                else detail ??= movie;
                return;
            }
            if (types.Contains("ItemList"))
                ReadMetadata(Property(node, "itemListElement"), true, "", "", depth + 1);
            if (inList && types.Contains("ListItem"))
                ReadMetadata(Property(node, "item"), true, Text(node, "url"), Text(node, "name"), depth + 1);
            foreach (var key in new[] { "@graph", "mainEntity" })
                ReadMetadata(Property(node, key), inList, itemUrl, itemTitle, depth + 1);
        }
    }

    internal static string CleanText(string value, int limit)
    {
        var clean = WebUtility.HtmlDecode(Regex.Replace(value, "<[^>]*>", " ", RegexOptions.None, RegexTimeout));
        clean = Regex.Replace(clean, @"\s+", " ", RegexOptions.None, RegexTimeout).Trim();
        return clean[..Math.Min(limit, clean.Length)];
    }

    private static Dictionary<string, string> ReadAttributes(string tags) => Attribute.Matches(tags)
        .GroupBy(match => match.Groups["name"].Value, StringComparer.OrdinalIgnoreCase)
        .ToDictionary(group => group.Key, group => WebUtility.HtmlDecode(group.First().Groups["value"].Value), StringComparer.OrdinalIgnoreCase);

    private static string PublicLink(Uri page, string value, bool sameOrigin)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 4000 || !Uri.TryCreate(page, value, out var link) ||
            !RemoteFiles.IsPublicHttps(link.AbsoluteUri) || sameOrigin && link.Authority != page.Authority) return "";
        return new UriBuilder(link) { Fragment = "" }.Uri.AbsoluteUri;
    }

    private static JsonElement Property(JsonElement node, string key) =>
        node.ValueKind == JsonValueKind.Object && node.TryGetProperty(key, out var value) ? value : default;
    private static string Text(JsonElement node, string key) => TextValues(Property(node, key)).FirstOrDefault() ?? "";
    private static int? Number(JsonElement node, string key) => int.TryParse(Text(node, key), out var number) && number >= 0 ? number : null;
    private static string First(params string[] values) => values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? "";
    private static IEnumerable<string> TextValues(JsonElement node) => node.ValueKind switch
    {
        JsonValueKind.String => [node.GetString()!],
        JsonValueKind.Number => [node.GetRawText()],
        JsonValueKind.Array => node.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!),
        _ => []
    };
}
