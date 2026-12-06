using System.Globalization;
using System.Xml.Linq;

namespace YouTubeDigest.Services;

/// <summary>Czyta publiczny kanał RSS YouTube (ostatnie ~15 filmów). Bez klucza API.</summary>
public sealed class RssFeedReader(HttpClient http)
{
    private static readonly XNamespace Atom = "http://www.w3.org/2005/Atom";
    private static readonly XNamespace Yt = "http://www.youtube.com/xml/schemas/2015";

    public async Task<IReadOnlyList<VideoInfo>> GetLatestAsync(string channelId, CancellationToken ct)
    {
        var url = $"https://www.youtube.com/feeds/videos.xml?channel_id={Uri.EscapeDataString(channelId)}";
        var xml = await http.GetStringAsync(url, ct);
        var root = XDocument.Parse(xml).Root ?? throw new InvalidOperationException("Pusty RSS");

        var channelTitle = root.Element(Atom + "title")?.Value ?? channelId;

        return root.Elements(Atom + "entry")
            .Select(e =>
            {
                var videoId = e.Element(Yt + "videoId")!.Value;
                var link = e.Elements(Atom + "link")
                    .FirstOrDefault(l => (string?)l.Attribute("rel") == "alternate")
                    ?.Attribute("href")?.Value ?? "";

                return new VideoInfo(
                    VideoId: videoId,
                    ChannelId: channelId,
                    ChannelTitle: channelTitle,
                    Title: e.Element(Atom + "title")?.Value ?? "(bez tytułu)",
                    Published: DateTimeOffset.Parse(e.Element(Atom + "published")!.Value, CultureInfo.InvariantCulture),
                    Url: $"https://www.youtube.com/watch?v={videoId}",
                    IsShort: link.Contains("/shorts/", StringComparison.OrdinalIgnoreCase));
            })
            .ToList();
    }
}
