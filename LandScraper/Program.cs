using LandScraper.Services;

// Default search URL — pass a different URL as a command-line argument to override.
// Examples:
//   dotnet run "https://www.landwatch.com/texas/land-for-sale"
//   dotnet run "https://www.landwatch.com/land?priceMin=50000&priceMax=200000"
var searchUrl = args.Length > 0
    ? args[0]
    : "https://www.land.com/Texas/all-land/no-house/";

// Maximum pages to scrape (0 = unlimited).
// Pass as second argument: dotnet run "<url>" 5
var maxPages = args.Length > 1 && int.TryParse(args[1], out var p) ? p : 0;

var outputPath = Path.Combine(Directory.GetCurrentDirectory(), "properties.csv");

Console.WriteLine("LandWatch Scraper");
Console.WriteLine($"URL      : {searchUrl}");
Console.WriteLine($"Max pages: {(maxPages == 0 ? "unlimited" : maxPages.ToString())}");
Console.WriteLine($"Output   : {outputPath}");
Console.WriteLine();

var scraper = new LandWatchScraper(delayBetweenRequestsMs: 1500);
var properties = await scraper.ScrapeAsync(searchUrl, maxPages);

if (properties.Count == 0)
{
    Console.WriteLine();
    Console.WriteLine("No properties were scraped.");
    Console.WriteLine();
    Console.WriteLine("Troubleshooting tips:");
    Console.WriteLine("  1. Open the search URL in your browser and view the page source.");
    Console.WriteLine("  2. Search for '__NEXT_DATA__' in the source. If found, the scraper");
    Console.WriteLine("     needs the JSON path updated in LandWatchScraper.TryParseNextData().");
    Console.WriteLine("  3. If no __NEXT_DATA__, inspect a listing card element and update");
    Console.WriteLine("     the XPath selectors in LandWatchScraper.ParseHtmlListings().");
    return;
}

//CsvExporter.Export(properties, outputPath);

Console.WriteLine();
Console.WriteLine($"Done. {properties.Count} properties saved to: {outputPath}");
