using HtmlAgilityPack;
using LandScraper.Models;
using Newtonsoft.Json.Linq;
using System.Text.Json;

namespace LandScraper.Services;

public class LandWatchScraper
{
    private readonly HttpClient _httpClient;
    private readonly int _delayMs;

    // Base URL for LandWatch
    private const string BaseUrl = "https://www.landwatch.com";

    public LandWatchScraper(int delayBetweenRequestsMs = 1500)
    {
        _delayMs = delayBetweenRequestsMs;

        var handler = new HttpClientHandler
        {
            AutomaticDecompression = System.Net.DecompressionMethods.GZip
                                   | System.Net.DecompressionMethods.Deflate
                                   | System.Net.DecompressionMethods.Brotli
        };

        _httpClient = new HttpClient(handler);
        _httpClient.DefaultRequestHeaders.Add("User-Agent",
            "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36");
        _httpClient.DefaultRequestHeaders.Add("Accept",
            "text/html,application/xhtml+xml,application/xml;q=0.9,image/avif,image/webp,*/*;q=0.8");
        _httpClient.DefaultRequestHeaders.Add("Accept-Language", "en-US,en;q=0.5");
        _httpClient.DefaultRequestHeaders.Add("Connection", "keep-alive");
        _httpClient.DefaultRequestHeaders.Add("Upgrade-Insecure-Requests", "1");
        _httpClient.DefaultRequestHeaders.Add("Sec-Fetch-Dest", "document");
        _httpClient.DefaultRequestHeaders.Add("Sec-Fetch-Mode", "navigate");
        _httpClient.DefaultRequestHeaders.Add("Sec-Fetch-Site", "none");
        _httpClient.Timeout = TimeSpan.FromSeconds(30);
    }

    /// <summary>
    /// Scrapes property listings from a LandWatch search URL.
    /// Supports pagination automatically.
    /// </summary>
    /// <param name="searchUrl">The LandWatch search/listing URL to scrape</param>
    /// <param name="maxPages">Maximum number of pages to scrape (0 = all pages)</param>
    public async Task<List<PlacardInfo>> ScrapeAsync(string searchUrl, int maxPages = 0)
    {
        var allProperties = new List<PlacardInfo>();
        var currentUrl = searchUrl;
        var pageNumber = 1;

        while (!string.IsNullOrEmpty(currentUrl))
        {
            if (maxPages > 0 && pageNumber > maxPages)
                break;

            Console.WriteLine($"Scraping page {pageNumber}: {currentUrl}");

            var html = await FetchPageAsync(currentUrl);
            if (string.IsNullOrEmpty(html))
            {
                Console.WriteLine("  Failed to fetch page. Stopping pagination.");
                break;
            }

            var doc = new HtmlDocument();
            doc.LoadHtml(html);

            // Try Next.js __NEXT_DATA__ JSON first (most reliable for React/Next.js sites)
            //var properties = TryParseNextData(doc, html);
            var properties = TryParsePlacards(doc, html);
            // Fall back to HTML parsing if __NEXT_DATA__ didn't yield results
            // if (properties.Count == 0)
            //     properties = ParseHtmlListings(doc);

            if (properties.Count == 0)
            {
                Console.WriteLine("  No properties found on this page. Stopping pagination.");
                break;
            }

            Console.WriteLine($"  Found {properties.Count} properties.");
            allProperties.AddRange(properties);

            currentUrl = GetNextPageUrl(doc, currentUrl, pageNumber);
            pageNumber++;

            if (!string.IsNullOrEmpty(currentUrl))
                await Task.Delay(_delayMs);
        }

        return allProperties;
    }

    private async Task<string> FetchPageAsync(string url)
    {
        try
        {
            var response = await _httpClient.GetAsync(url);

            if (!response.IsSuccessStatusCode)
            {
                Console.WriteLine($"  HTTP {(int)response.StatusCode} {response.ReasonPhrase}");
                return string.Empty;
            }

            return await response.Content.ReadAsStringAsync();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"  Request error: {ex.Message}");
            return string.Empty;
        }
    }

    /// <summary>
    /// Attempts to extract listing data from the Next.js __NEXT_DATA__ script tag.
    /// LandWatch is built on Next.js, which embeds all page data as JSON in a script tag.
    /// </summary>
    private List<Property> TryParseNextData(HtmlDocument doc, string html)
    {
        var properties = new List<Property>();

        try
        {
            var nextDataNode = doc.DocumentNode
                .SelectSingleNode("//script[@id='__NEXT_DATA__']");

            if (nextDataNode == null)
                return properties;

            var json = JObject.Parse(nextDataNode.InnerText);

            // Navigate the Next.js data structure.
            // NOTE: LandWatch may change their internal JSON structure. If this stops working,
            // print json.ToString() to inspect the current structure and update the paths below.
            var pageProps = json["props"]?["pageProps"];

            // Try common paths where listings appear in Next.js real estate sites
            var listingsToken = pageProps?["listings"]
                ?? pageProps?["searchResults"]?["listings"]
                ?? pageProps?["data"]?["listings"]
                ?? pageProps?["initialData"]?["listings"]
                ?? pageProps?["results"];

            if (listingsToken is JArray listings)
            {
                foreach (var item in listings)
                    properties.Add(ParsePropertyFromJson(item));
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"  __NEXT_DATA__ parse error: {ex.Message}");
        }

        return properties;
    }

    public static List<PlacardInfo> TryParsePlacards(HtmlDocument doc, string html)
    {
        var results = new List<PlacardInfo>();

        // Find the script tag with id="collectionPageSchema"
        var scriptNode = doc.DocumentNode.SelectSingleNode("//script[@id='collectionPageSchema']");
        if (scriptNode == null)
        {
            Console.WriteLine("  collectionPageSchema script tag not found.");
            return results;
        }

        var json = scriptNode.InnerText.Trim();
        if (string.IsNullOrEmpty(json))
            return results;

        try
        {
            using var jsonDoc = JsonDocument.Parse(json);
            var root = jsonDoc.RootElement;

            // The schema is a CollectionPage — items live in mainEntity.itemListElement
            if (!root.TryGetProperty("mainEntity", out var mainEntity)
                || !mainEntity.TryGetProperty("itemListElement", out var items)
                || items.ValueKind != JsonValueKind.Array)
            {
                Console.WriteLine("  No 'itemListElement' array found in collectionPageSchema.");
                return results;
            }

            foreach (var item in items.EnumerateArray())
            {
                // Each element may wrap the actual listing under an "item" property
                var listing = item.TryGetProperty("item", out var inner) ? inner : item;
                
                Console.WriteLine("  item top-level keys:");
                foreach (var prop in listing.EnumerateObject())
                    Console.WriteLine($"    \"{prop.Name}\" ({prop.Value.ValueKind})");

                var info = new PlacardInfo
                {
                    Name = listing.GetPropertyOrDefault("name"),
                    Description = listing.GetPropertyOrDefault("description"),
                    url = listing.GetPropertyOrDefault("url"),
                    id = listing.GetPropertyOrDefault("@id")
                };

                //type = listing.GetPropertyOrDefault(@"@type")
                if (!listing.TryGetProperty("contentLocation", out var addresses))
                {
                    
                    Console.WriteLine("  No 'contentLocation' array found in collectionPageSchema.");
                    return results;
                };
                    
                foreach (var address in addresses.EnumerateArray())
                 {   
                    info.StreetAddress = address.GetPropertyOrDefault("streetAddress");
                    info.AddressLocality = address.GetPropertyOrDefault("addressLocality");
                    info.AddressRegion = address.GetPropertyOrDefault("addressRegion");
                    info.PostalCode = address.GetPropertyOrDefault("postalCode");
                }

                results.Add(info);
            }
        }
        catch (JsonException ex)
        {
            Console.WriteLine($"  Failed to parse collectionPageSchema JSON: {ex.Message}");
        }

        return results;
    }  


    private Property ParsePropertyFromJson(JToken item)
    {
        // NOTE: Property names in JSON may differ. Inspect the __NEXT_DATA__ output
        // and update these field names to match the actual JSON structure.
        return new Property
        {
            Name = item["title"]?.ToString()
                ?? item["name"]?.ToString()
                ?? item["propertyName"]?.ToString()
                ?? string.Empty,

            Description = item["description"]?.ToString()
                ?? item["shortDescription"]?.ToString()
                ?? string.Empty,

            StreetAddress = item["address"]?["street"]?.ToString()
                ?? item["streetAddress"]?.ToString()
                ?? item["address1"]?.ToString()
                ?? string.Empty,

            Locality = item["address"]?["city"]?.ToString()
                ?? item["city"]?.ToString()
                ?? item["locality"]?.ToString()
                ?? string.Empty,

            Region = item["address"]?["state"]?.ToString()
                ?? item["state"]?.ToString()
                ?? item["region"]?.ToString()
                ?? item["stateAbbreviation"]?.ToString()
                ?? string.Empty,

            PostalCode = item["address"]?["zip"]?.ToString()
                ?? item["zipCode"]?.ToString()
                ?? item["postalCode"]?.ToString()
                ?? string.Empty,

            PropertyUrl = BuildPropertyUrl(
                item["url"]?.ToString()
                ?? item["propertyUrl"]?.ToString()
                ?? item["slug"]?.ToString()
                ?? item["permalink"]?.ToString()
                ?? string.Empty)
        };
    }

    /// <summary>
    /// Fallback HTML parser for when __NEXT_DATA__ is unavailable or structured differently.
    /// Update the XPath selectors below to match LandWatch's current HTML structure.
    /// Tip: Open LandWatch in your browser, right-click a listing card, and choose "Inspect"
    /// to find the correct element classes and attributes.
    /// </summary>
    private List<Property> ParseHtmlListings(HtmlDocument doc)
    {
        var properties = new List<Property>();

        // --- SELECTOR CONFIGURATION ---
        // These XPath expressions target common LandWatch HTML patterns.
        // Update them if the site structure changes.

        // Each property card (update this selector to match the listing card container)
        var cardNodes = doc.DocumentNode.SelectNodes(
            "//div[contains(@class,'property-card')]" +
            " | //article[contains(@class,'listing')]" +
            " | //div[contains(@class,'result-item')]" +
            " | //div[contains(@data-testid,'property-card')]");

        if (cardNodes == null || cardNodes.Count == 0)
            return properties;

        foreach (var card in cardNodes)
        {
            var property = new Property();

            // Property URL (anchor tag href)
            var linkNode = card.SelectSingleNode(".//a[contains(@href,'/land/') or contains(@href,'/property/')]");
            if (linkNode != null)
                property.PropertyUrl = BuildPropertyUrl(linkNode.GetAttributeValue("href", string.Empty));

            // Name / Title
            var titleNode = card.SelectSingleNode(".//h2 | .//h3 | .//*[contains(@class,'title')] | .//*[contains(@class,'name')]");
            if (titleNode != null)
                property.Name = HtmlEntity.DeEntitize(titleNode.InnerText.Trim());

            // Description
            var descNode = card.SelectSingleNode(".//*[contains(@class,'description')] | .//*[contains(@class,'summary')]");
            if (descNode != null)
                property.Description = HtmlEntity.DeEntitize(descNode.InnerText.Trim());

            // Address fields — try schema.org microdata attributes first, then class names
            property.StreetAddress = GetText(card,
                ".//*[@itemprop='streetAddress']",
                ".//*[contains(@class,'street-address')]",
                ".//*[contains(@class,'address1')]");

            property.Locality = GetText(card,
                ".//*[@itemprop='addressLocality']",
                ".//*[contains(@class,'locality')]",
                ".//*[contains(@class,'city')]");

            property.Region = GetText(card,
                ".//*[@itemprop='addressRegion']",
                ".//*[contains(@class,'region')]",
                ".//*[contains(@class,'state')]");

            property.PostalCode = GetText(card,
                ".//*[@itemprop='postalCode']",
                ".//*[contains(@class,'postal-code')]",
                ".//*[contains(@class,'zip')]");

            if (!string.IsNullOrEmpty(property.Name) || !string.IsNullOrEmpty(property.PropertyUrl))
                properties.Add(property);
        }

        return properties;
    }

    /// <summary>
    /// Returns the trimmed inner text of the first matching XPath from the given list.
    /// </summary>
    private static string GetText(HtmlNode context, params string[] xpaths)
    {
        foreach (var xpath in xpaths)
        {
            var node = context.SelectSingleNode(xpath);
            if (node != null)
            {
                var text = HtmlEntity.DeEntitize(node.InnerText.Trim());
                if (!string.IsNullOrEmpty(text))
                    return text;
            }
        }
        return string.Empty;
    }

    /// <summary>
    /// Finds the URL for the next page of results.
    /// Update the XPath selector if LandWatch changes their pagination markup.
    /// </summary>
    private string? GetNextPageUrl(HtmlDocument doc, string currentUrl, int currentPage)
    {
        // Look for a "next page" link
        var nextLink = doc.DocumentNode.SelectSingleNode(
            "//a[@rel='next']" +
            " | //a[contains(@aria-label,'Next')]" +
            " | //a[contains(@class,'next')]" +
            " | //li[contains(@class,'next')]/a");

        if (nextLink != null)
        {
            var href = nextLink.GetAttributeValue("href", string.Empty);
            if (!string.IsNullOrEmpty(href))
                return BuildPropertyUrl(href);
        }

        // Fall back to appending/incrementing a page query parameter
        var uri = new Uri(currentUrl);
        var query = System.Web.HttpUtility.ParseQueryString(uri.Query);

        if (query["page"] != null && int.TryParse(query["page"], out var page))
        {
            query["page"] = (page + 1).ToString();
            return $"{uri.GetLeftPart(UriPartial.Path)}?{query}";
        }

        return null;
    }

    private static string BuildPropertyUrl(string href)
    {
        if (string.IsNullOrEmpty(href))
            return string.Empty;

        if (href.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            return href;

        return BaseUrl + (href.StartsWith('/') ? href : '/' + href);
    }
}
