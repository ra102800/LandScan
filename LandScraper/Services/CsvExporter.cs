using LandScraper.Models;
using System.Text;

namespace LandScraper.Services;

public static class CsvExporter
{
    private static readonly string[] Headers =
    [
        "Name", "Description", "Street Address", "Locality", "Region", "Postal Code", "Property URL"
    ];

    public static void Export(IEnumerable<Property> properties, string filePath)
    {
        var sb = new StringBuilder();

        sb.AppendLine(string.Join(",", Headers.Select(EscapeCsv)));

        foreach (var p in properties)
        {
            sb.AppendLine(string.Join(",",
                EscapeCsv(p.Name),
                EscapeCsv(p.Description),
                EscapeCsv(p.StreetAddress),
                EscapeCsv(p.Locality),
                EscapeCsv(p.Region),
                EscapeCsv(p.PostalCode),
                EscapeCsv(p.PropertyUrl)));
        }

        File.WriteAllText(filePath, sb.ToString(), Encoding.UTF8);
    }

    private static string EscapeCsv(string value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;

        // Wrap in quotes if the value contains a comma, quote, or newline
        if (value.Contains(',') || value.Contains('"') || value.Contains('\n') || value.Contains('\r'))
            return $"\"{value.Replace("\"", "\"\"")}\"";

        return value;
    }
}
